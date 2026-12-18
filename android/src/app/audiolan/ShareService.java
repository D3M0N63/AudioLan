package app.audiolan;

import android.app.*;
import android.content.Context;
import android.content.Intent;
import android.media.*;
import android.media.projection.MediaProjection;
import android.media.projection.MediaProjectionManager;
import android.net.wifi.WifiManager;
import android.os.IBinder;
import android.os.PowerManager;
import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.util.concurrent.atomic.AtomicInteger;

// Servicio en primer plano: captura el audio que suena en el celular (YouTube, TikTok, Facebook...) y lo envía a las PCs que se conecten.
// Formato igual al de las PCs: PCM 16 bits, 48000 Hz, estéreo, sin compresión (STREAM1/2). Por Bluetooth (STREAM3) va comprimido con Opus:
// paquetes de 20 ms, cada uno precedido por su longitud (2 bytes, little-endian).
public class ShareService extends Service {
    static final String STOP = "app.audiolan.STOP";
    static volatile boolean running; static volatile String error = ""; static final AtomicInteger listeners = new AtomicInteger();

    private MediaProjection projection; private Agent agent; private DesktopHost desktop; private ServerSocket audioServer; private DatagramSocket udp; private BtBridge bt;
    private PowerManager.WakeLock wake; private WifiManager.WifiLock wifi; private volatile boolean stop;

    @Override public IBinder onBind(Intent i) { return null; }

    @Override public int onStartCommand(Intent intent, int flags, int startId) {
        if (intent != null && intent.getAction() != null && intent.getAction().startsWith("app.audiolan.DESK_")) { DesktopHost.onAction(this, intent.getAction()); return START_NOT_STICKY; }
        if (intent == null || STOP.equals(intent.getAction())) { shutdown(); stopSelf(); return START_NOT_STICKY; }
        if (running) return START_NOT_STICKY;
        try {
            startForeground(1, notification(), android.content.pm.ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION);      // antes de pedir la proyección (Android 14+)
            MediaProjectionManager mpm = (MediaProjectionManager) getSystemService(Context.MEDIA_PROJECTION_SERVICE);
            projection = mpm.getMediaProjection(intent.getIntExtra("code", 0), intent.getParcelableExtra("data"));
            projection.registerCallback(new MediaProjection.Callback() { @Override public void onStop() { shutdown(); stopSelf(); } }, null);
            PowerManager pm = (PowerManager) getSystemService(POWER_SERVICE);
            wake = pm.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "audiolan:share"); wake.acquire();
            WifiManager wm = (WifiManager) getApplicationContext().getSystemService(WIFI_SERVICE);
            wifi = wm.createWifiLock(WifiManager.WIFI_MODE_FULL_LOW_LATENCY, "audiolan:wifi"); wifi.acquire();
            agent = new Agent(this); agent.start();
            desktop = new DesktopHost(this, projection); desktop.start();
            audioServer = new ServerSocket(); audioServer.setReuseAddress(true); audioServer.bind(new InetSocketAddress(Config.AUDIO_PORT));
            bt = new BtBridge(this); bt.start();
            Thread a = new Thread(this::acceptAudio, "audio-accept"); a.setDaemon(true); a.start();
            Thread d = new Thread(this::announce, "announce"); d.setDaemon(true); d.start();
            running = true; error = "";
        } catch (Throwable e) {
            error = e.getMessage() == null ? e.toString() : e.getMessage();
            shutdown(); stopSelf();
        }
        return START_NOT_STICKY;
    }

    private Notification notification() {
        String ch = "share";
        NotificationManager nm = (NotificationManager) getSystemService(NOTIFICATION_SERVICE);
        nm.createNotificationChannel(new NotificationChannel(ch, "Compartiendo audio", NotificationManager.IMPORTANCE_LOW));
        PendingIntent open = PendingIntent.getActivity(this, 0, new Intent(this, MainActivity.class), PendingIntent.FLAG_IMMUTABLE);
        PendingIntent stopI = PendingIntent.getService(this, 1, new Intent(this, ShareService.class).setAction(STOP), PendingIntent.FLAG_IMMUTABLE);
        return new Notification.Builder(this, ch).setSmallIcon(R.drawable.ic_stat).setContentTitle("AudioLan comparte el audio de este celular")
                .setContentText("Las PCs vinculadas pueden escucharlo").setContentIntent(open).setOngoing(true)
                .addAction(new Notification.Action.Builder(null, "Detener", stopI).build()).build();
    }

    private void shutdown() {
        stop = true; running = false;
        try { if (audioServer != null) audioServer.close(); } catch (IOException ignored) { }
        try { if (udp != null) udp.close(); } catch (Exception ignored) { }
        if (bt != null) bt.stop(); bt = null;
        if (agent != null) agent.stop();
        if (desktop != null) desktop.stop(); desktop = null;
        try { if (projection != null) projection.stop(); } catch (Exception ignored) { }
        try { if (wake != null && wake.isHeld()) wake.release(); } catch (Exception ignored) { }
        try { if (wifi != null && wifi.isHeld()) wifi.release(); } catch (Exception ignored) { }
        agent = null; projection = null; listeners.set(0);
    }

    @Override public void onDestroy() { shutdown(); super.onDestroy(); }

    // ---- anuncio en la red: así las PCs lo ven en «Equipos encontrados» ----
    private void announce() {
        try {
            udp = new DatagramSocket(); udp.setBroadcast(true);
            byte[] msg = ("AUDIOLAN1|" + Config.deviceName(this) + "|" + Config.HTTP_PORT).getBytes(StandardCharsets.UTF_8);
            while (!stop) {
                try {
                    udp.send(new DatagramPacket(msg, msg.length, InetAddress.getByName("255.255.255.255"), Config.UDP_PORT));
                    InetAddress b = subnetBroadcast(); if (b != null) udp.send(new DatagramPacket(msg, msg.length, b, Config.UDP_PORT));
                } catch (IOException ignored) { }
                Thread.sleep(3000);
            }
        } catch (Exception ignored) { }
    }

    private InetAddress subnetBroadcast() {
        try {
            for (NetworkInterface ni : java.util.Collections.list(NetworkInterface.getNetworkInterfaces()))
                for (InterfaceAddress ia : ni.getInterfaceAddresses())
                    if (ia.getAddress() instanceof Inet4Address && ia.getAddress().isSiteLocalAddress() && ia.getBroadcast() != null) return ia.getBroadcast();
        } catch (Exception ignored) { }
        return null;
    }

    // ---- audio ----
    private void acceptAudio() {
        while (!stop) {
            try { Socket s = audioServer.accept(); Thread t = new Thread(() -> serve(s), "audio"); t.setDaemon(true); t.start(); } catch (IOException e) { break; }
        }
    }

    private static String line(InputStream in) throws IOException {
        StringBuilder sb = new StringBuilder();
        for (int c; (c = in.read()) != -1; ) { if (c == '\n') return sb.toString().replace("\r", ""); if (sb.length() > 200) return null; sb.append((char) c); }
        return null;
    }

    @SuppressWarnings("MissingPermission")
    private void serve(Socket s) {
        AudioRecord rec = null; boolean counted = false;
        try (Socket sock = s) {
            sock.setTcpNoDelay(true); sock.setSoTimeout(3000);
            InputStream in = sock.getInputStream(); OutputStream out = sock.getOutputStream();
            String hello = line(in);
            if (!"AUDIOLAN-STREAM1".equals(hello) && !"AUDIOLAN-STREAM2".equals(hello) && !"AUDIOLAN-STREAM3".equals(hello)) return;
            boolean opus = "AUDIOLAN-STREAM3".equals(hello);
            if (opus) sock.setSendBufferSize(8192);        // por Bluetooth, un búfer grande guardaría segundos de audio y el retraso crecería
            String given = line(in); if (given == null) return;
            if (!"AUDIOLAN-STREAM1".equals(hello)) line(in);       // «silenciar el otro equipo»: en el celular no se aplica
            if (!MessageDigest.isEqual(given.getBytes(StandardCharsets.UTF_8), Config.token(this).getBytes(StandardCharsets.UTF_8))) return;
            out.write("AUDIOLAN-OK\n".getBytes(StandardCharsets.US_ASCII)); out.flush();
            sock.setSoTimeout(0);

            AudioPlaybackCaptureConfiguration cfg = new AudioPlaybackCaptureConfiguration.Builder(projection)
                    .addMatchingUsage(AudioAttributes.USAGE_MEDIA).addMatchingUsage(AudioAttributes.USAGE_GAME).addMatchingUsage(AudioAttributes.USAGE_UNKNOWN).excludeUid(android.os.Process.myUid()).build();
            AudioFormat fmt = new AudioFormat.Builder().setEncoding(AudioFormat.ENCODING_PCM_16BIT).setSampleRate(48000).setChannelMask(AudioFormat.CHANNEL_IN_STEREO).build();
            int min = AudioRecord.getMinBufferSize(48000, AudioFormat.CHANNEL_IN_STEREO, AudioFormat.ENCODING_PCM_16BIT);
            rec = new AudioRecord.Builder().setAudioPlaybackCaptureConfig(cfg).setAudioFormat(fmt).setBufferSizeInBytes(Math.max(min, 3840 * 8)).build();
            if (rec.getState() != AudioRecord.STATE_INITIALIZED) throw new IllegalStateException("No se pudo iniciar la captura de audio");
            rec.startRecording(); listeners.incrementAndGet(); counted = true;

            final Socket fs = sock; final AudioRecord fr = rec;
            Thread gone = new Thread(() -> { try { while (in.read() >= 0) { } } catch (IOException ignored) { } try { fr.stop(); } catch (Exception ignored) { } try { fs.close(); } catch (IOException ignored) { } });
            gone.setDaemon(true); gone.start();

            byte[] buf = new byte[3840];                          // 20 ms
            if (!opus) {
                while (!stop) {
                    int n = rec.read(buf, 0, buf.length);
                    if (n < 0) break;
                    if (n > 0) out.write(buf, 0, n);
                }
            } else {
                io.github.jaredmdobson.concentus.OpusEncoder enc = new io.github.jaredmdobson.concentus.OpusEncoder(48000, 2, io.github.jaredmdobson.concentus.OpusApplication.OPUS_APPLICATION_AUDIO);
                enc.setBitrate(160000); enc.setComplexity(8);         // la codificación cuesta ~10 % de tiempo real en un PC; complejidad 8 deja margen a un celular modesto
                short[] pcm = new short[1920]; int fill = 0;
                // La escritura por Bluetooth va en otro hilo y con cola acotada: si el enlace se atasca se descartan los paquetes más viejos
                // en vez de bloquear la captura (cortes) o acumular retraso.
                final java.util.concurrent.ArrayBlockingQueue<byte[]> q = new java.util.concurrent.ArrayBlockingQueue<>(25);
                final boolean[] dead = {false};
                Thread w = new Thread(() -> {
                    try { while (!dead[0]) { byte[] p = q.poll(200, java.util.concurrent.TimeUnit.MILLISECONDS); if (p != null) out.write(p); } }
                    catch (Exception e) { dead[0] = true; }
                }, "bt-audio-write");
                w.setDaemon(true); w.start();
                while (!stop && !dead[0]) {
                    int n = rec.read(buf, fill, buf.length - fill);
                    if (n < 0) break;
                    fill += n;
                    if (fill < buf.length) continue;
                    fill = 0;
                    java.nio.ByteBuffer.wrap(buf).order(java.nio.ByteOrder.LITTLE_ENDIAN).asShortBuffer().get(pcm);
                    byte[] pkt = new byte[1502];
                    int len = enc.encode(pcm, 0, 960, pkt, 2, 1500);
                    pkt[0] = (byte) len; pkt[1] = (byte) (len >> 8);
                    byte[] one = java.util.Arrays.copyOf(pkt, len + 2);
                    if (!q.offer(one)) { q.poll(); q.offer(one); }
                }
                dead[0] = true;
            }
        } catch (Exception ignored) {
        } finally {
            if (rec != null) { try { rec.release(); } catch (Exception ignored) { } }
            if (counted) listeners.decrementAndGet();
        }
    }
}
