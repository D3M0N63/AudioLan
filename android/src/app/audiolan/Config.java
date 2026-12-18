package app.audiolan;

import android.content.Context;
import android.content.SharedPreferences;
import android.provider.Settings;
import java.net.Inet4Address;
import java.net.InetAddress;
import java.net.NetworkInterface;
import java.security.SecureRandom;
import java.util.Collections;

// Token, nombre del equipo y dirección en la red. Los puertos son los mismos que usa AudioLan en las PCs.
final class Config {
    static final int HTTP_PORT = 5055, UDP_PORT = 5056, AUDIO_PORT = 5058;
    static final String VERSION = "1.21.1";

    static String token(Context c) {
        SharedPreferences p = c.getSharedPreferences("audiolan", Context.MODE_PRIVATE);
        String t = p.getString("token", null);
        if (t == null) {
            byte[] b = new byte[16]; new SecureRandom().nextBytes(b);
            StringBuilder sb = new StringBuilder(); for (byte x : b) sb.append(String.format("%02x", x));
            t = sb.toString(); p.edit().putString("token", t).apply();
        }
        return t;
    }

    // Nombre con el que se ve en las PCs; sin «|» ni espacios raros porque va en el anuncio de red.
    static String deviceName(Context c) {
        String n = null;
        try { n = Settings.Global.getString(c.getContentResolver(), "device_name"); } catch (Exception ignored) { }
        if (n == null || n.trim().isEmpty()) n = android.os.Build.MODEL;
        n = n.replaceAll("[|\\p{Cntrl}]", "").trim();
        return n.isEmpty() ? "Celular" : (n.length() > 40 ? n.substring(0, 40) : n);
    }

    // Primera dirección IPv4 privada (Wi-Fi o hotspot); null si no hay red.
    static String localIp() {
        try {
            String best = null;
            for (NetworkInterface ni : Collections.list(NetworkInterface.getNetworkInterfaces())) {
                if (!ni.isUp() || ni.isLoopback()) continue;
                for (InetAddress a : Collections.list(ni.getInetAddresses())) {
                    if (a instanceof Inet4Address && a.isSiteLocalAddress()) {
                        if (ni.getName().startsWith("wlan") || ni.getName().startsWith("ap")) return a.getHostAddress();
                        if (best == null) best = a.getHostAddress();
                    }
                }
            }
            return best;
        } catch (Exception e) { return null; }
    }
}
