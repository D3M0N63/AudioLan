package app.audiolan;

import android.app.Activity;
import android.net.Uri;
import java.util.ArrayList;
import java.util.List;
import java.util.regex.Pattern;
import org.json.JSONObject;

// Vinculación con el enlace del QR de una PC: audiolan://pair?h=<ips>&p=<puerto>&t=<token>&n=<nombre>
final class Pairing {
    static final class Link { List<String> hosts = new ArrayList<>(); int port; String token, name; }

    private static final Pattern IPV4 = Pattern.compile("(\\d{1,3}\\.){3}\\d{1,3}"), TOKEN = Pattern.compile("[A-Za-z0-9]{8,128}");

    // Devuelve null si el texto no es un enlace de vinculación válido de AudioLan.
    static Link parse(String text) {
        try {
            Uri u = Uri.parse(text.trim());
            if (!"audiolan".equals(u.getScheme()) || !"pair".equals(u.getHost())) return null;
            Link l = new Link(); String h = u.getQueryParameter("h"), p = u.getQueryParameter("p"), t = u.getQueryParameter("t"), n = u.getQueryParameter("n");
            if (h == null || t == null || !TOKEN.matcher(t).matches()) return null;
            for (String s : h.split(",")) { s = s.trim(); if (IPV4.matcher(s).matches()) l.hosts.add(s); }
            if (l.hosts.isEmpty()) return null;
            l.port = p == null ? Config.HTTP_PORT : Integer.parseInt(p); if (l.port < 1 || l.port > 65535) return null;
            l.token = t; l.name = n == null || n.trim().isEmpty() ? l.hosts.get(0) : n.replaceAll("\\p{Cntrl}", "").trim();
            if (l.name.length() > 40) l.name = l.name.substring(0, 40);
            return l;
        } catch (Exception e) { return null; }
    }

    // Prueba cada dirección del QR hasta que una responda con el token; si funciona, guarda el equipo.
    static void pair(Activity a, Link l) {
        Net.async(() -> {
            Exception last = null;
            for (String ip : l.hosts) {
                String url = "http://" + ip + ":" + l.port;
                try { String host = new JSONObject(Net.call("GET", url + "/api/state", l.token, null, 3500)).getString("host"); Store.upsert(a, new Store.Peer(host, url, l.token)); return host; }
                catch (Net.HttpError e) { throw e; }
                catch (Exception e) { last = e; }
            }
            throw last == null ? new java.io.IOException() : last;
        }, (host, err) -> {
            if (host != null) { Ui.toast(a, "Vinculado con " + host); return; }
            if (err instanceof Net.HttpError && ((Net.HttpError) err).code == 401) Ui.toast(a, "La PC rechazó el código: puede que su token haya cambiado. Vuelve a abrir el QR en esa PC.");
            else Ui.toast(a, "No se pudo conectar con " + l.name + " (" + String.join(", ", l.hosts) + "): " + (err == null ? "sin respuesta" : err.getClass().getSimpleName() + (err.getMessage() == null ? "" : " · " + err.getMessage()))
                    + ". El celular y la PC deben estar en la misma red Wi-Fi y el cortafuegos de la PC permitir 5055/tcp.");
        });
    }
}
