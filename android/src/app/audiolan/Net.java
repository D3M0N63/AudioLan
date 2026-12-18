package app.audiolan;

import android.os.Handler;
import android.os.Looper;
import java.io.*;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

// Llamadas a la API de otro equipo (cabecera X-Token) fuera del hilo de la interfaz.
final class Net {
    static final ExecutorService POOL = Executors.newCachedThreadPool(r -> { Thread t = new Thread(r, "net"); t.setDaemon(true); return t; });
    static final Handler UI = new Handler(Looper.getMainLooper());

    static final class HttpError extends IOException { final int code; HttpError(int code, String msg) { super(msg); this.code = code; } }

    static String call(String method, String url, String token, String body, int timeoutMs) throws IOException {
        HttpURLConnection c = (HttpURLConnection) new URL(url).openConnection();
        try {
            c.setConnectTimeout(timeoutMs); c.setReadTimeout(timeoutMs); c.setRequestMethod(method); c.setRequestProperty("X-Token", token);
            if (body != null) { c.setDoOutput(true); c.setRequestProperty("Content-Type", "application/json"); try (OutputStream o = c.getOutputStream()) { o.write(body.getBytes(StandardCharsets.UTF_8)); } }
            int code = c.getResponseCode();
            InputStream in = code >= 400 ? c.getErrorStream() : c.getInputStream();
            String txt = "";
            if (in != null) { ByteArrayOutputStream bo = new ByteArrayOutputStream(); byte[] b = new byte[4096]; for (int n; (n = in.read(b)) > 0; ) bo.write(b, 0, n); txt = bo.toString("UTF-8"); }
            if (code >= 400) throw new HttpError(code, txt);
            return txt;
        } finally { c.disconnect(); }
    }

    static String get(Store.Peer p, String path) throws IOException { return call("GET", p.url + path, p.token, null, 3000); }
    static String post(Store.Peer p, String path, String json) throws IOException { return call("POST", p.url + path, p.token, json == null ? "" : json, 4000); }

    interface Task<T> { T run() throws Exception; }
    interface Done<T> { void done(T value, Exception error); }

    // Ejecuta en segundo plano y entrega el resultado en el hilo de la interfaz.
    static <T> void async(Task<T> t, Done<T> d) {
        POOL.execute(() -> {
            T v = null; Exception err = null;
            try { v = t.run(); } catch (Exception e) { err = e; }
            final T fv = v; final Exception fe = err;
            if (d != null) UI.post(() -> d.done(fv, fe));
        });
    }
}
