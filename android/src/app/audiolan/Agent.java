package app.audiolan;

import android.content.Context;
import android.media.AudioManager;
import android.os.SystemClock;
import android.view.KeyEvent;
import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import org.json.JSONArray;
import org.json.JSONObject;

// Agente HTTP mínimo (puerto 5055): lo justo para que las PCs vean este celular, lo vinculen y controlen su volumen y música.
final class Agent {
    private final Context ctx; private final String token, name; private final AudioManager am;
    private ServerSocket server; private volatile boolean stop;

    Agent(Context c) { ctx = c; token = Config.token(c); name = Config.deviceName(c); am = (AudioManager) c.getSystemService(Context.AUDIO_SERVICE); }

    void start() throws IOException {
        server = new ServerSocket(); server.setReuseAddress(true); server.bind(new InetSocketAddress(Config.HTTP_PORT));
        Thread t = new Thread(() -> {
            while (!stop) {
                try { Socket s = server.accept(); new Thread(() -> handle(s), "http").start(); } catch (IOException e) { break; }
            }
        }, "http-accept");
        t.setDaemon(true); t.start();
    }

    void stop() { stop = true; try { if (server != null) server.close(); } catch (IOException ignored) { } }

    private void handle(Socket s) {
        try (Socket sock = s) {
            sock.setSoTimeout(20000); sock.setTcpNoDelay(true);
            InputStream in = new BufferedInputStream(sock.getInputStream()); OutputStream out = sock.getOutputStream();
            while (true) {                                           // conexión persistente: varias peticiones seguidas
                String line = readLine(in); if (line == null || line.isEmpty()) return;
                String[] rl = line.split(" "); if (rl.length < 2) return;
                String method = rl[0], path = rl[1]; int len = 0; String tok = "";
                for (String h; (h = readLine(in)) != null && !h.isEmpty(); ) {
                    int i = h.indexOf(':'); if (i < 0) continue;
                    String k = h.substring(0, i).trim().toLowerCase(), v = h.substring(i + 1).trim();
                    if (k.equals("content-length")) { try { len = Integer.parseInt(v); } catch (Exception ignored) { } }
                    else if (k.equals("x-token")) tok = v;
                }
                if (len < 0 || len > 100_000) return;
                byte[] body = new byte[len]; int got = 0; while (got < len) { int r = in.read(body, got, len - got); if (r < 0) return; got += r; }
                int q = path.indexOf('?'); if (q >= 0) path = path.substring(0, q);
                int status = 200; String json = "{}";
                if (!MessageDigest.isEqual(tok.getBytes(StandardCharsets.UTF_8), token.getBytes(StandardCharsets.UTF_8))) { status = 401; json = "\"token\""; }
                else {
                    try { Object[] r = route(method, path, new String(body, StandardCharsets.UTF_8)); status = (Integer) r[0]; json = (String) r[1]; }
                    catch (Exception e) { status = 400; json = JSONObject.quote(String.valueOf(e.getMessage())); }
                }
                byte[] payload = json.getBytes(StandardCharsets.UTF_8);
                String head = "HTTP/1.1 " + status + (status == 200 ? " OK" : status == 401 ? " Unauthorized" : status == 404 ? " Not Found" : " Bad Request")
                        + "\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: " + payload.length + "\r\nConnection: keep-alive\r\n\r\n";
                out.write(head.getBytes(StandardCharsets.ISO_8859_1)); out.write(payload); out.flush();
            }
        } catch (Exception ignored) { }
    }

    private static String readLine(InputStream in) throws IOException {
        StringBuilder sb = new StringBuilder();
        for (int c; (c = in.read()) != -1; ) { if (c == '\n') return sb.toString().replace("\r", ""); if (sb.length() > 4000) return null; sb.append((char) c); }
        return null;
    }

    private int volumePercent() { int max = am.getStreamMaxVolume(AudioManager.STREAM_MUSIC); return max == 0 ? 0 : Math.round(am.getStreamVolume(AudioManager.STREAM_MUSIC) * 100f / max); }

    private String state() throws Exception {
        JSONObject media = new JSONObject().put("app", "Celular").put("title", JSONObject.NULL).put("artist", JSONObject.NULL).put("status", am.isMusicActive() ? "Playing" : "Paused");
        return new JSONObject().put("host", name).put("volume", volumePercent()).put("muted", am.isStreamMute(AudioManager.STREAM_MUSIC))
                .put("media", media).put("audioServer", Store.audioServer(ctx)).put("alias", Store.ownAlias(ctx).isEmpty() ? JSONObject.NULL : Store.ownAlias(ctx)).toString();
    }

    private String settings() throws Exception {
        return new JSONObject().put("latency", Store.latency(ctx)).put("gain", Store.gain(ctx)).put("muteSource", Store.muteSource(ctx)).put("keys", JSONObject.NULL)
                .put("unattended", Store.unattended(ctx)).put("audioServer", Store.audioServer(ctx)).toString();
    }

    private void mediaKey(int code) {
        long t = SystemClock.uptimeMillis();
        am.dispatchMediaKeyEvent(new KeyEvent(t, t, KeyEvent.ACTION_DOWN, code, 0));
        am.dispatchMediaKeyEvent(new KeyEvent(t, t, KeyEvent.ACTION_UP, code, 0));
    }

    private Object[] route(String method, String path, String body) throws Exception {
        if (!path.startsWith("/api/")) return new Object[]{404, "{}"};
        String p = path.substring(5);
        boolean get = method.equals("GET"), post = method.equals("POST");
        if (get && p.equals("state")) return new Object[]{200, state()};
        if (get && p.equals("version")) return new Object[]{200, "{\"version\":\"0.0.0.0\",\"sha256\":null}"};          // nunca se ofrece actualizar desde aquí
        if (get && p.equals("about")) return new Object[]{200, "{\"version\":\"" + Config.VERSION + "\",\"platform\":\"android\"}"};
        if (get && p.equals("apps")) return new Object[]{200, new JSONArray().toString()};
        if (get && (p.equals("settings") || p.equals("peers"))) {
            if (p.equals("peers")) return new Object[]{200, new JSONObject().put("local", new JSONObject(state())).put("paired", new JSONArray()).put("found", new JSONArray()).put("listening", new JSONArray()).toString()};
            return new Object[]{200, settings()};
        }
        if (post && p.equals("settings")) {
            JSONObject o = new JSONObject(body);
            if (o.has("audioServer") && !o.isNull("audioServer")) ListenService.setServerMode(ctx, o.getBoolean("audioServer"));
            if (o.has("latency")) { String l = o.optString("latency"); if (l.equals("low") || l.equals("normal") || l.equals("stable")) Store.set(ctx, "latency", l); }
            if (o.has("gain")) Store.set(ctx, "gain", Math.max(1.0, Math.min(2.0, o.optDouble("gain", 1.0))));
            if (o.has("muteSource")) Store.set(ctx, "muteSource", o.optBoolean("muteSource", true));
            return new Object[]{200, settings()};
        }
        if (post && p.equals("alias")) { Store.setOwnAlias(ctx, new JSONObject(body).optString("name", "")); return new Object[]{200, "{}"}; }
        if (post && p.equals("volume")) {
            int v = Math.max(0, Math.min(100, new JSONObject(body).getInt("value")));
            am.setStreamVolume(AudioManager.STREAM_MUSIC, Math.round(v * am.getStreamMaxVolume(AudioManager.STREAM_MUSIC) / 100f), 0);
            return new Object[]{200, "{}"};
        }
        if (post && p.equals("mute")) {
            boolean m = new JSONObject(body).getBoolean("muted");
            am.adjustStreamVolume(AudioManager.STREAM_MUSIC, m ? AudioManager.ADJUST_MUTE : AudioManager.ADJUST_UNMUTE, 0);
            return new Object[]{200, "{}"};
        }
        if (post && p.startsWith("media/")) {
            String c = p.substring(6);
            int key = c.equals("next") ? KeyEvent.KEYCODE_MEDIA_NEXT : c.equals("prev") ? KeyEvent.KEYCODE_MEDIA_PREVIOUS : c.equals("toggle") ? KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE : c.equals("play") ? KeyEvent.KEYCODE_MEDIA_PLAY : c.equals("pause") ? KeyEvent.KEYCODE_MEDIA_PAUSE : 0;
            if (key == 0) return new Object[]{404, "{}"};
            mediaKey(key); return new Object[]{200, "{}"};
        }
        return new Object[]{404, "{}"};
    }
}
