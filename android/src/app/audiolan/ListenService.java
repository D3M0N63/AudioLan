package app.audiolan;

import android.app.*;
import android.content.Context;
import android.content.Intent;
import android.media.*;
import android.os.IBinder;
import android.os.PowerManager;
import android.net.wifi.WifiManager;
import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.util.*;
import java.util.concurrent.ConcurrentHashMap;

// Reproduce en este celular (o en sus auriculares) el audio de una o varias PCs, y hace de «servidor de audio» si se activa.
public class ListenService extends Service {
    static final String ACTION_STOP = "app.audiolan.LISTEN_STOP";
    // Estado visible desde la interfaz: host -> "connecting" | "connected".
    static final ConcurrentHashMap<String, String> state = new ConcurrentHashMap<>();
    private static final Set<String> wanted = Collections.newSetFromMap(new ConcurrentHashMap<>());
    private static final ConcurrentHashMap<String, Thread> threads = new ConcurrentHashMap<>();
    private static volatile boolean serverMode;
    private static ListenService instance;
    private PowerManager.WakeLock wake; private WifiManager.WifiLock wifi; private Thread watcher;

    @Override public IBinder onBind(Intent i) { return null; }

    static void listen(Context c, String host) { wanted.add(host); ensure(c); }
    static void stopListening(Context c, String host) { wanted.remove(host); Thread t = threads.get(host); if (t != null) t.interrupt(); state.remove(host); }
    static void stopAll(Context c) { wanted.clear(); for (Thread t : threads.values()) t.interrupt(); state.clear(); c.startService(new Intent(c, ListenService.class).setAction(ACTION_STOP)); }
    static boolean isListening(String host) { return wanted.contains(host); }
    static void setServerMode(Context c, boolean on) { serverMode = on; Store.set(c, "audioServer", on); if (on) ensure(c); else if (!on) { wanted.clear(); for (Thread t : threads.values()) t.interrupt(); } }
    private static void ensure(Context c) { c.startForegroundService(new Intent(c, ListenService.class)); }

    @Override public int onStartCommand(Intent intent, int flags, int startId) {
        if (intent != null && ACTION_STOP.equals(intent.getAction())) { stopSelf(); return START_NOT_STICKY; }
        instance = this;
        String ch = "listen";
        NotificationManager nm = (NotificationManager) getSystemService(NOTIFICATION_SERVICE);
        nm.createNotificationChannel(new NotificationChannel(ch, "Escuchando PCs", NotificationManager.IMPORTANCE_LOW));
        PendingIntent open = PendingIntent.getActivity(this, 0, new Intent(this, MainActivity.class), PendingIntent.FLAG_IMMUTABLE);
        PendingIntent stop = PendingIntent.getService(this, 2, new Intent(this, ListenService.class).setAction(ACTION_STOP), PendingIntent.FLAG_IMMUTABLE);
        Notification n = new Notification.Builder(this, ch).setSmallIcon(R.drawable.ic_stat).setContentTitle("AudioLan está reproduciendo el audio de una PC")
                .setContentText("Toca para abrir").setContentIntent(open).setOngoing(true).addAction(new Notification.Action.Builder(null, "Detener", stop).build()).build();
        startForeground(2, n, android.content.pm.ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PLAYBACK);
        if (wake == null) {
            wake = ((PowerManager) getSystemService(POWER_SERVICE)).newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "audiolan:listen"); wake.acquire();
            wifi = ((WifiManager) getApplicationContext().getSystemService(WIFI_SERVICE)).createWifiLock(WifiManager.WIFI_MODE_FULL_LOW_LATENCY, "audiolan:listenwifi"); wifi.acquire();
        }
        if (watcher == null) { watcher = new Thread(this::watch, "listen-watch"); watcher.setDaemon(true); watcher.start(); }
        return START_NOT_STICKY;
    }

    // Mantiene un hilo por cada PC que se quiere escuchar y apaga el servicio cuando no queda ninguna.
    private void watch() {
        int idle = 0;
        try {
            while (true) {
                if (serverMode = Store.audioServer(this)) for (Store.Peer p : Store.peers(this)) wanted.add(p.host);
                for (String h : wanted) {
                    Thread t = threads.get(h);
                    if (t == null || !t.isAlive()) { Thread nt = new Thread(() -> run(h), "listen-" + h); nt.setDaemon(true); threads.put(h, nt); nt.start(); }
                }
                idle = wanted.isEmpty() ? idle + 1 : 0;
                if (idle >= 2) break;
                Thread.sleep(2000);
            }
        } catch (InterruptedException ignored) { }
        stopSelf();
    }

    @Override public void onDestroy() {
        wanted.clear(); for (Thread t : threads.values()) t.interrupt(); threads.clear(); state.clear();
        if (watcher != null) watcher.interrupt(); watcher = null;
        try { if (wake != null && wake.isHeld()) wake.release(); } catch (Exception ignored) { } wake = null;
        try { if (wifi != null && wifi.isHeld()) wifi.release(); } catch (Exception ignored) { } wifi = null;
        instance = null; super.onDestroy();
    }

    // Una conexión de audio con reconexión automática mientras se quiera escuchar.
    private void run(String host) {
        int backoff = 1000;
        while (wanted.contains(host) && !Thread.currentThread().isInterrupted()) {
            Store.Peer p = Store.get(this, host);
            if (p == null) break;
            state.put(host, "connecting");
            try { stream(p); backoff = 1000; } catch (InterruptedIOException e) { break; } catch (Exception ignored) { }
            state.put(host, "connecting");
            try { Thread.sleep(backoff); } catch (InterruptedException e) { break; }
            backoff = Math.min(backoff * 2, 8000);
        }
        state.remove(host); threads.remove(host);
    }

    private void stream(Store.Peer p) throws Exception {
        AudioTrack track = null;
        try (Socket s = new Socket()) {
            s.connect(new InetSocketAddress(p.ip(), Config.AUDIO_PORT), 4000); s.setTcpNoDelay(true); s.setSoTimeout(5000);
            InputStream in = s.getInputStream(); OutputStream out = s.getOutputStream();
            out.write(("AUDIOLAN-STREAM2\n" + p.token + "\n" + (Store.muteSource(this) ? "1" : "0") + "\n").getBytes(StandardCharsets.UTF_8)); out.flush();
            StringBuilder sb = new StringBuilder(); for (int c; (c = in.read()) != -1 && c != '\n'; ) sb.append((char) c);
            if (!sb.toString().trim().equals("AUDIOLAN-OK")) throw new IOException("rechazado");
            int bytesPerMs = 48 * 4, keep = Store.bufferMs(this) * bytesPerMs;
            int min = AudioTrack.getMinBufferSize(48000, AudioFormat.CHANNEL_OUT_STEREO, AudioFormat.ENCODING_PCM_16BIT);
            track = new AudioTrack.Builder().setAudioAttributes(new AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_MEDIA).setContentType(AudioAttributes.CONTENT_TYPE_MUSIC).build())
                    .setAudioFormat(new AudioFormat.Builder().setEncoding(AudioFormat.ENCODING_PCM_16BIT).setSampleRate(48000).setChannelMask(AudioFormat.CHANNEL_OUT_STEREO).build())
                    .setBufferSizeInBytes(Math.max(min, keep * 2)).setPerformanceMode(AudioTrack.PERFORMANCE_MODE_LOW_LATENCY).build();
            track.play(); state.put(p.host, "connected");
            byte[] buf = new byte[3840 * 2]; float gain = (float) Store.gain(this);
            while (wanted.contains(p.host) && !Thread.currentThread().isInterrupted()) {
                int n = in.read(buf); if (n < 0) throw new EOFException();
                // Si el retraso acumulado supera el margen elegido, se descarta lo antiguo para no ir cada vez más atrasado.
                int extra = in.available() - keep;
                while (extra > 0) { int d = in.read(buf, 0, Math.min(buf.length, extra)); if (d <= 0) break; extra -= d; }
                if (gain != 1f) gain(buf, n, gain);
                track.write(buf, 0, n);
            }
        } finally { if (track != null) { try { track.stop(); } catch (Exception ignored) { } track.release(); } }
    }

    // Potenciar el volumen sin que distorsione: por encima de 0,8 se comprime suavemente.
    static void gain(byte[] b, int n, float g) {
        for (int i = 0; i + 1 < n; i += 2) {
            float x = (short) ((b[i] & 0xFF) | (b[i + 1] << 8)) / 32768f * g, a = Math.abs(x);
            if (a > 0.8f) { float o = 0.8f + (float) Math.tanh((a - 0.8f) / 0.2f) * 0.2f; x = x < 0 ? -o : o; }
            short v = (short) Math.round(Math.max(-1f, Math.min(1f, x)) * 32767f); b[i] = (byte) v; b[i + 1] = (byte) (v >> 8);
        }
    }
}
