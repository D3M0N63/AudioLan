package app.audiolan;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Context;
import android.content.Intent;
import android.graphics.Bitmap;
import android.graphics.PixelFormat;
import android.hardware.display.DisplayManager;
import android.hardware.display.VirtualDisplay;
import android.media.Image;
import android.media.ImageReader;
import android.media.projection.MediaProjection;
import android.os.Handler;
import android.os.Looper;
import android.util.DisplayMetrics;
import android.view.WindowManager;
import java.io.*;
import java.net.*;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicBoolean;

// Permite que una PC vea (y, con accesibilidad, controle) la pantalla de este celular. Mismo protocolo que las PCs (TCP 5059).
final class DesktopHost {
    static final int PORT = 5059;
    static final String ACT_ALLOW = "app.audiolan.DESK_ALLOW", ACT_DENY = "app.audiolan.DESK_DENY", ACT_STOP = "app.audiolan.DESK_STOP";
    private static volatile CompletableFuture<Boolean> pending; private static volatile Socket current;

    private final Context ctx; private final MediaProjection projection; private ServerSocket server; private volatile boolean stop;
    private final AtomicBoolean active = new AtomicBoolean(); private ImageReader reader; private VirtualDisplay display; private int cw, ch, rw, rh;
    private final Handler main = new Handler(Looper.getMainLooper());

    DesktopHost(Context c, MediaProjection p) { ctx = c; projection = p; }

    void start() throws IOException {
        server = new ServerSocket(); server.setReuseAddress(true); server.bind(new InetSocketAddress(PORT));
        Thread t = new Thread(() -> { while (!stop) { try { Socket s = server.accept(); Thread w = new Thread(() -> serve(s), "desk"); w.setDaemon(true); w.start(); } catch (IOException e) { break; } } }, "desk-accept");
        t.setDaemon(true); t.start();
    }

    void stop() {
        stop = true; try { if (server != null) server.close(); } catch (IOException ignored) { }
        Socket s = current; if (s != null) try { s.close(); } catch (IOException ignored) { }
        try { if (display != null) display.release(); } catch (Exception ignored) { } try { if (reader != null) reader.close(); } catch (Exception ignored) { }
    }

    // Respuestas de los botones de las notificaciones (las recibe ShareService).
    static void onAction(Context c, String action) {
        if (ACT_STOP.equals(action)) { Socket s = current; if (s != null) try { s.close(); } catch (IOException ignored) { } return; }
        CompletableFuture<Boolean> f = pending; if (f != null) f.complete(ACT_ALLOW.equals(action));
    }

    private static String line(InputStream in) throws IOException { StringBuilder sb = new StringBuilder(); for (int c; (c = in.read()) != -1; ) { if (c == '\n') return sb.toString().replace("\r", ""); if (sb.length() > 200) break; sb.append((char) c); } return null; }
    private static void send(OutputStream o, int type, byte[] d) throws IOException { ByteBuffer h = ByteBuffer.allocate(5).order(ByteOrder.LITTLE_ENDIAN); h.put((byte) type).putInt(d.length); synchronized (o) { o.write(h.array()); o.write(d); o.flush(); } }

    private void serve(Socket s) {
        boolean mine = false;
        try (Socket sock = s) {
            sock.setTcpNoDelay(true); sock.setSoTimeout(4000);
            InputStream in = new BufferedInputStream(sock.getInputStream()); OutputStream out = sock.getOutputStream();
            if (!"AUDIOLAN-DESK1".equals(line(in))) return;
            String given = line(in); if (given == null || !MessageDigest.isEqual(given.getBytes(StandardCharsets.UTF_8), Config.token(ctx).getBytes(StandardCharsets.UTF_8))) return;
            String viewer = line(in); viewer = viewer == null || viewer.trim().isEmpty() ? "otro equipo" : viewer.replaceAll("\\p{Cntrl}", "").trim(); if (viewer.length() > 40) viewer = viewer.substring(0, 40);
            if (!active.compareAndSet(false, true)) { out.write("DESK-BUSY\n".getBytes()); return; }
            mine = true;
            // Nada se comparte hasta que el dueño del celular acepta (salvo que haya activado «aceptar sin preguntar»).
            if (!Store.unattended(ctx) && !ask(viewer)) { out.write("DESK-DENIED\n".getBytes()); return; }
            if (!ensureDisplay()) { out.write("DESK-NOSCREEN\n".getBytes()); return; }
            current = sock; sock.setSoTimeout(0);
            out.write(("DESK-OK " + cw + " " + ch + "\n").getBytes()); out.flush();
            send(out, 4, ("0;0,0," + rw + "," + rh + ",1").getBytes(StandardCharsets.UTF_8));
            if (!ControlService.enabled()) send(out, 8, "Solo puedes ver esta pantalla: para controlarla, activa el servicio de accesibilidad de AudioLan en los ajustes de Android.".getBytes(StandardCharsets.UTF_8));
            showBanner(viewer);
            final Thread stream = Thread.currentThread();
            Thread input = new Thread(() -> { try { readInput(in, out); } catch (Exception ignored) { } try { sock.close(); } catch (IOException ignored) { } }, "desk-input"); input.setDaemon(true); input.start();
            try { frames(out); } catch (Exception ignored) { }
        } catch (Exception ignored) {
        } finally { if (mine) { current = null; active.set(false); hideBanner(); } }
    }

    // ---- permiso en el celular ----
    private boolean ask(String viewer) {
        NotificationManager nm = (NotificationManager) ctx.getSystemService(Context.NOTIFICATION_SERVICE);
        nm.createNotificationChannel(new NotificationChannel("ask", "Solicitudes de control", NotificationManager.IMPORTANCE_HIGH));
        pending = new CompletableFuture<>();
        Notification n = new Notification.Builder(ctx, "ask").setSmallIcon(R.drawable.ic_stat).setContentTitle("Control remoto").setContentText(viewer + " quiere ver y controlar este celular")
                .setCategory(Notification.CATEGORY_CALL).setOngoing(true).setTimeoutAfter(30000)
                .addAction(new Notification.Action.Builder(null, "Permitir", action(ACT_ALLOW, 10)).build()).addAction(new Notification.Action.Builder(null, "Rechazar", action(ACT_DENY, 11)).build()).build();
        nm.notify(4, n);
        try { return pending.get(30, TimeUnit.SECONDS); } catch (Exception e) { return false; } finally { nm.cancel(4); pending = null; }
    }

    private PendingIntent action(String a, int code) { return PendingIntent.getService(ctx, code, new Intent(ctx, ShareService.class).setAction(a), PendingIntent.FLAG_IMMUTABLE); }

    private void showBanner(String viewer) {
        NotificationManager nm = (NotificationManager) ctx.getSystemService(Context.NOTIFICATION_SERVICE);
        nm.createNotificationChannel(new NotificationChannel("control", "Control remoto en curso", NotificationManager.IMPORTANCE_DEFAULT));
        nm.notify(3, new Notification.Builder(ctx, "control").setSmallIcon(R.drawable.ic_stat).setColor(0xFFF26D6D).setContentTitle(viewer + " está controlando este celular").setOngoing(true)
                .addAction(new Notification.Action.Builder(null, "Detener", action(ACT_STOP, 12)).build()).build());
    }
    private void hideBanner() { ((NotificationManager) ctx.getSystemService(Context.NOTIFICATION_SERVICE)).cancel(3); }

    // ---- captura de pantalla ----
    // Solo se crea un VirtualDisplay por proyección (Android 14+ no permite más): se conserva mientras dure el servicio.
    private synchronized boolean ensureDisplay() {
        try {
            if (display != null) return true;
            DisplayMetrics m = new DisplayMetrics(); ((WindowManager) ctx.getSystemService(Context.WINDOW_SERVICE)).getDefaultDisplay().getRealMetrics(m);
            rw = m.widthPixels; rh = m.heightPixels; float k = Math.min(1f, 1600f / Math.max(rw, rh)); cw = Math.max(64, Math.round(rw * k) & ~1); ch = Math.max(64, Math.round(rh * k) & ~1);
            reader = ImageReader.newInstance(cw, ch, PixelFormat.RGBA_8888, 3);
            display = projection.createVirtualDisplay("AudioLan", cw, ch, m.densityDpi, DisplayManager.VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR, reader.getSurface(), null, null);
            return display != null;
        } catch (Exception e) { return false; }
    }

    private void frames(OutputStream out) throws Exception {
        final int T = 128, stride = cw * 4; byte[] prev = new byte[stride * ch], now = new byte[stride * ch]; boolean first = true;
        Bitmap frame = Bitmap.createBitmap(cw, ch, Bitmap.Config.ARGB_8888); int tx = (cw + T - 1) / T, ty = (ch + T - 1) / T;
        long lastSent = 0;
        while (!stop && current != null) {
            long t0 = System.currentTimeMillis();
            Image img = reader.acquireLatestImage();
            if (img == null) { if (t0 - lastSent > 1000 && !first) { lastSent = t0; } Thread.sleep(15); continue; }
            try {
                Image.Plane pl = img.getPlanes()[0]; ByteBuffer bb = pl.getBuffer(); int rs = pl.getRowStride();
                for (int y = 0; y < ch; y++) { bb.position(y * rs); bb.get(now, y * stride, stride); }
            } finally { img.close(); }
            List<int[]> changed = new ArrayList<>();
            if (!first) {
                for (int j = 0; j < ty; j++) for (int i = 0; i < tx; i++) {
                    int x0 = i * T, y0 = j * T, tw = Math.min(T, cw - x0), th = Math.min(T, ch - y0);
                    for (int r = y0; r < y0 + th; r++) { int o = r * stride + x0 * 4; if (!java.util.Arrays.equals(now, o, o + tw * 4, prev, o, o + tw * 4)) { changed.add(new int[]{x0, y0, tw, th}); break; } }
                }
            }
            if (first || changed.size() > tx * ty * 0.45) {
                frame.copyPixelsFromBuffer(ByteBuffer.wrap(now)); send(out, 1, jpeg(frame, 60)); first = false;
            } else if (!changed.isEmpty()) {
                frame.copyPixelsFromBuffer(ByteBuffer.wrap(now));
                ByteArrayOutputStream bo = new ByteArrayOutputStream(); ByteBuffer hd = ByteBuffer.allocate(2).order(ByteOrder.LITTLE_ENDIAN); hd.putShort((short) changed.size()); bo.write(hd.array());
                for (int[] r : changed) {
                    Bitmap t = Bitmap.createBitmap(frame, r[0], r[1], r[2], r[3]); byte[] j = jpeg(t, 70); t.recycle();
                    ByteBuffer e = ByteBuffer.allocate(8).order(ByteOrder.LITTLE_ENDIAN); e.putShort((short) r[0]).putShort((short) r[1]).putInt(j.length); bo.write(e.array()); bo.write(j);
                }
                send(out, 2, bo.toByteArray());
            }
            byte[] sw = prev; prev = now; now = sw;
            long spent = System.currentTimeMillis() - t0; if (spent < 66) Thread.sleep(66 - spent);     // unos 15 fotogramas por segundo
        }
    }

    private static byte[] jpeg(Bitmap b, int q) { ByteArrayOutputStream o = new ByteArrayOutputStream(); b.compress(Bitmap.CompressFormat.JPEG, q, o); return o.toByteArray(); }

    // ---- entrada de la PC ----
    private int px = 0, py = 0, downX, downY; private long downAt; private boolean pressed, shift, ctrl;

    private void readInput(InputStream in, OutputStream out) throws IOException {
        byte[] b = new byte[8];
        while (true) {
            int op = in.read(); if (op < 0) return;
            if (op == 5) { rf(in, b, 4); int len = ByteBuffer.wrap(b, 0, 4).order(ByteOrder.LITTLE_ENDIAN).getInt(); if (len < 0 || len > 1_000_000) return; byte[] d = new byte[len]; rf(in, d, len); final String t = new String(d, StandardCharsets.UTF_8); main.post(() -> { try { ((ClipboardManager) ctx.getSystemService(Context.CLIPBOARD_SERVICE)).setPrimaryClip(ClipData.newPlainText("AudioLan", t)); } catch (Exception ignored) { } }); continue; }
            int n = op == 1 ? 4 : op == 2 ? 2 : op == 3 ? 2 : op == 4 ? 4 : op == 6 ? 1 : op == 7 ? 0 : -1;
            if (n < 0) return; rf(in, b, n); ByteBuffer bb = ByteBuffer.wrap(b).order(ByteOrder.LITTLE_ENDIAN);
            ControlService cs = ControlService.instance;
            switch (op) {
                case 1: px = (int) ((bb.getShort() & 0xFFFF) / 65535.0 * (rw - 1)); py = (int) ((bb.getShort() & 0xFFFF) / 65535.0 * (rh - 1)); break;
                case 2: { int btn = b[0], down = b[1]; if (cs == null) break;
                    if (btn == 0) {
                        if (down == 1) { pressed = true; downX = px; downY = py; downAt = System.currentTimeMillis(); }
                        else if (pressed) { pressed = false; long ms = System.currentTimeMillis() - downAt; double dist = Math.hypot(px - downX, py - downY);
                            if (dist < 24) { if (ms > 450) cs.longPress(downX, downY); else cs.tap(downX, downY); } else cs.swipe(downX, downY, px, py, Math.max(80, Math.min(1500, ms))); }
                    } else if (down == 1 && btn == 1) cs.back(); else if (down == 1 && btn == 2) cs.home();
                    break; }
                case 3: { if (cs == null) break; short d = bb.getShort(); float cx = rw / 2f, h = rh; if (d > 0) cs.swipe(cx, h * 0.35f, cx, h * 0.65f, 250); else if (d < 0) cs.swipe(cx, h * 0.65f, cx, h * 0.35f, 250); break; }
                case 4: key(cs, b[0] != 0, bb.getShort(1) & 0xFFFF); break;
                case 6: break;
                case 7: send(out, 4, ("0;0,0," + rw + "," + rh + ",1").getBytes(StandardCharsets.UTF_8)); break;
            }
        }
    }

    private void key(ControlService cs, boolean down, int vk) {
        if (vk == 0xA0 || vk == 0xA1 || vk == 0x10) { shift = down; return; }
        if (vk == 0xA2 || vk == 0xA3 || vk == 0x11) { ctrl = down; return; }
        if (!down || cs == null) return;
        if (vk == 0x1B) cs.back(); else if (vk == 0x24 || vk == 0x5B || vk == 0x5C) cs.home(); else if (vk == 0x09 && false) cs.recents();
        else if (vk == 0x08) cs.backspace(); else if (vk == 0x0D) { if (!cs.enter()) cs.typeChar('\n'); }
        else if (vk == 0x20) cs.typeChar(' ');
        else if (ctrl && vk == 'V') cs.paste();
        else if (!ctrl && (vk >= 'A' && vk <= 'Z')) cs.typeChar(shift ? (char) vk : Character.toLowerCase((char) vk));
        else if (!ctrl && vk >= '0' && vk <= '9') cs.typeChar((char) vk);
    }

    private static void rf(InputStream in, byte[] b, int n) throws IOException { int got = 0; while (got < n) { int r = in.read(b, got, n - got); if (r < 0) throw new EOFException(); got += r; } }
    private static void rf2(InputStream in, byte[] b, int n) throws IOException { rf(in, b, n); }
}
