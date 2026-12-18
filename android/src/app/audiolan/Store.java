package app.audiolan;

import android.content.Context;
import android.content.SharedPreferences;
import java.util.ArrayList;
import java.util.List;
import org.json.JSONArray;
import org.json.JSONObject;

// Equipos vinculados y ajustes de este celular.
final class Store {
    static final class Peer {
        final String host, url, token;
        Peer(String host, String url, String token) { this.host = host; this.url = url; this.token = token; }
        String ip() { try { return new java.net.URI(url).getHost(); } catch (Exception e) { return url; } }
    }

    private static SharedPreferences p(Context c) { return c.getSharedPreferences("audiolan", Context.MODE_PRIVATE); }

    static synchronized List<Peer> peers(Context c) {
        List<Peer> l = new ArrayList<>();
        try {
            JSONArray a = new JSONArray(p(c).getString("peers", "[]"));
            for (int i = 0; i < a.length(); i++) { JSONObject o = a.getJSONObject(i); l.add(new Peer(o.getString("host"), o.getString("url"), o.getString("token"))); }
        } catch (Exception ignored) { }
        return l;
    }

    static synchronized Peer get(Context c, String host) { for (Peer x : peers(c)) if (x.host.equalsIgnoreCase(host)) return x; return null; }

    private static void save(Context c, List<Peer> l) {
        JSONArray a = new JSONArray();
        try { for (Peer x : l) a.put(new JSONObject().put("host", x.host).put("url", x.url).put("token", x.token)); } catch (Exception ignored) { }
        p(c).edit().putString("peers", a.toString()).apply();
    }

    static synchronized void upsert(Context c, Peer n) {
        List<Peer> l = peers(c); boolean done = false;
        for (int i = 0; i < l.size(); i++) if (l.get(i).host.equalsIgnoreCase(n.host)) { l.set(i, n); done = true; }
        if (!done) l.add(n);
        save(c, l);
    }

    // La IP de un equipo cambia a veces: se actualiza con lo que anuncia por la red.
    static synchronized void updateUrl(Context c, String host, String url) {
        List<Peer> l = peers(c); boolean ch = false;
        for (int i = 0; i < l.size(); i++) { Peer x = l.get(i); if (x.host.equalsIgnoreCase(host) && !x.url.equals(url)) { l.set(i, new Peer(x.host, url, x.token)); ch = true; } }
        if (ch) save(c, l);
    }

    static synchronized void remove(Context c, String host) {
        List<Peer> l = peers(c); l.removeIf(x -> x.host.equalsIgnoreCase(host)); save(c, l);
    }

    // ---- nombres personalizados: solo cambian cómo se ve la PC en esta app ----
    static synchronized String alias(Context c, String host) {
        try { return new JSONObject(p(c).getString("aliases", "{}")).optString(host.toLowerCase(java.util.Locale.ROOT), "").trim(); } catch (Exception e) { return ""; }
    }
    static String display(Context c, String host) { String a = alias(c, host); return a.isEmpty() ? host : a; }
    static synchronized void setAlias(Context c, String host, String alias) {
        alias = alias == null ? "" : alias.trim(); if (alias.length() > 40) alias = alias.substring(0, 40);
        try {
            JSONObject o = new JSONObject(p(c).getString("aliases", "{}")); String k = host.toLowerCase(java.util.Locale.ROOT);
            if (alias.isEmpty() || alias.equals(host)) o.remove(k); else o.put(k, alias);
            p(c).edit().putString("aliases", o.toString()).apply();
        } catch (Exception ignored) { }
    }

    // ---- ajustes ----
    static String latency(Context c) { return p(c).getString("latency", "normal"); }
    static double gain(Context c) { return Double.longBitsToDouble(p(c).getLong("gain", Double.doubleToLongBits(1.0))); }
    static boolean muteSource(Context c) { return p(c).getBoolean("muteSource", true); }
    static boolean unattended(Context c) { return p(c).getBoolean("unattended", false); }
    static boolean audioServer(Context c) { return p(c).getBoolean("audioServer", false); }
    static void set(Context c, String k, Object v) {
        SharedPreferences.Editor e = p(c).edit();
        if (v instanceof Boolean) e.putBoolean(k, (Boolean) v); else if (v instanceof Double) e.putLong(k, Double.doubleToLongBits((Double) v)); else e.putString(k, String.valueOf(v));
        e.apply();
    }

    // Latencia -> milisegundos de margen antes de descartar audio atrasado.
    static int bufferMs(Context c) { String l = latency(c); return l.equals("low") ? 60 : l.equals("stable") ? 250 : 120; }
}
