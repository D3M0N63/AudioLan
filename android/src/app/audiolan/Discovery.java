package app.audiolan;

import android.content.Context;
import android.net.wifi.WifiManager;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.util.*;
import java.util.concurrent.ConcurrentHashMap;

// Escucha los anuncios UDP (puerto 5056) de las PCs: «AUDIOLAN1|nombre|puerto».
final class Discovery {
    static final class Found { final String host, url; final long seen; Found(String h, String u, long s) { host = h; url = u; seen = s; } }

    private static final ConcurrentHashMap<String, Found> seen = new ConcurrentHashMap<>();
    private static Thread thread; private static volatile DatagramSocket sock; private static WifiManager.MulticastLock lock;

    static synchronized void start(Context app) {
        if (thread != null) return;
        final Context ctx = app.getApplicationContext();
        thread = new Thread(() -> {
            try {
                WifiManager wm = (WifiManager) ctx.getSystemService(Context.WIFI_SERVICE);
                lock = wm.createMulticastLock("audiolan"); lock.setReferenceCounted(false); lock.acquire();
                DatagramSocket s = new DatagramSocket(null); s.setReuseAddress(true); s.bind(new InetSocketAddress(Config.UDP_PORT)); sock = s;
                byte[] buf = new byte[512];
                while (!s.isClosed()) {
                    DatagramPacket pk = new DatagramPacket(buf, buf.length); s.receive(pk);
                    String[] parts = new String(pk.getData(), 0, pk.getLength(), StandardCharsets.UTF_8).split("\\|");
                    if (parts.length != 3 || !parts[0].equals("AUDIOLAN1")) continue;
                    int port; try { port = Integer.parseInt(parts[2]); } catch (Exception e) { continue; }
                    if (parts[1].equalsIgnoreCase(Config.deviceName(ctx))) continue;
                    String url = "http://" + pk.getAddress().getHostAddress() + ":" + port;
                    seen.put(parts[1], new Found(parts[1], url, System.currentTimeMillis()));
                    Store.updateUrl(ctx, parts[1], url);
                }
            } catch (Exception ignored) {
            } finally { synchronized (Discovery.class) { thread = null; } if (lock != null && lock.isHeld()) lock.release(); }
        }, "discovery");
        thread.setDaemon(true); thread.start();
    }

    static synchronized void stop() { if (sock != null) sock.close(); }

    // Equipos vistos en los últimos 15 s que aún no están vinculados.
    static List<Found> active(Context c) {
        List<Found> l = new ArrayList<>(); long now = System.currentTimeMillis();
        for (Found f : seen.values()) if (now - f.seen < 15000 && Store.get(c, f.host) == null) l.add(f);
        Collections.sort(l, (a, b) -> a.host.compareToIgnoreCase(b.host));
        return l;
    }
}
