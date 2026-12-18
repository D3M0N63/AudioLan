package app.audiolan;

import android.app.Activity;
import android.app.PendingIntent;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageInstaller;
import android.net.Uri;
import android.provider.Settings;
import java.io.*;
import java.net.HttpURLConnection;
import java.net.URL;
import java.security.MessageDigest;
import org.json.JSONArray;
import org.json.JSONObject;

// Actualización desde GitHub Releases: solo de este repositorio y con la suma SHA-256 publicada junto a la APK.
final class Updater {
    static final String REPO = "D3M0N63/AudioLan", PREFIX = "https://github.com/" + REPO + "/releases/download/";
    static final class Latest { String version, apkUrl, shaUrl; }

    private static HttpURLConnection open(String url) throws IOException {
        HttpURLConnection c = (HttpURLConnection) new URL(url).openConnection();
        c.setConnectTimeout(8000); c.setReadTimeout(30000); c.setRequestProperty("User-Agent", "AudioLan-updater"); c.setInstanceFollowRedirects(true); return c;
    }

    private static String readAll(InputStream in) throws IOException { ByteArrayOutputStream o = new ByteArrayOutputStream(); byte[] b = new byte[8192]; for (int n; (n = in.read(b)) > 0; ) o.write(b, 0, n); return o.toString("UTF-8"); }

    static Latest latest() throws Exception {
        HttpURLConnection c = open("https://api.github.com/repos/" + REPO + "/releases/latest"); c.setRequestProperty("Accept", "application/vnd.github+json");
        if (c.getResponseCode() != 200) return null;
        JSONObject r = new JSONObject(readAll(c.getInputStream()));
        if (r.optBoolean("draft") || r.optBoolean("prerelease")) return null;
        Latest l = new Latest(); l.version = r.getString("tag_name").replaceFirst("^[vV]", "");
        JSONArray assets = r.getJSONArray("assets");
        for (int i = 0; i < assets.length(); i++) {
            JSONObject a = assets.getJSONObject(i); String name = a.getString("name"), url = a.getString("browser_download_url");
            if (!url.startsWith(PREFIX)) continue;
            if (name.equals("AudioLan.apk")) l.apkUrl = url; else if (name.equals("AudioLan.apk.sha256")) l.shaUrl = url;
        }
        return l.apkUrl == null || l.shaUrl == null ? null : l;
    }

    static boolean newer(String v) { return compare(v, Config.VERSION) > 0; }

    static int compare(String a, String b) {
        String[] x = a.split("\\."), y = b.split("\\.");
        for (int i = 0; i < Math.max(x.length, y.length); i++) {
            int p = i < x.length ? num(x[i]) : 0, q = i < y.length ? num(y[i]) : 0;
            if (p != q) return p > q ? 1 : -1;
        }
        return 0;
    }
    private static int num(String s) { try { return Integer.parseInt(s.replaceAll("\\D.*$", "")); } catch (Exception e) { return 0; } }

    static File download(Context c, Latest l) throws Exception {
        HttpURLConnection s = open(l.shaUrl); String want = readAll(s.getInputStream()).trim().split("\\s+")[0].toLowerCase();
        File f = new File(c.getCacheDir(), "AudioLan-" + l.version + ".apk");
        MessageDigest md = MessageDigest.getInstance("SHA-256");
        HttpURLConnection d = open(l.apkUrl);
        try (InputStream in = d.getInputStream(); OutputStream out = new FileOutputStream(f)) { byte[] b = new byte[16384]; for (int n; (n = in.read(b)) > 0; ) { out.write(b, 0, n); md.update(b, 0, n); } }
        StringBuilder sb = new StringBuilder(); for (byte x : md.digest()) sb.append(String.format("%02x", x));
        if (!sb.toString().equals(want)) { f.delete(); throw new IOException("La descarga llegó dañada. Inténtalo de nuevo."); }
        return f;
    }

    static void install(Activity a, File apk) {
        if (!a.getPackageManager().canRequestPackageInstalls()) {
            Ui.toast(a, "Permite a AudioLan instalar apps y vuelve a pulsar «Instalar».");
            a.startActivity(new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:" + a.getPackageName()))); return;
        }
        try {
            PackageInstaller pi = a.getPackageManager().getPackageInstaller();
            PackageInstaller.Session ses = pi.openSession(pi.createSession(new PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL)));
            try (InputStream in = new FileInputStream(apk); OutputStream out = ses.openWrite("AudioLan", 0, apk.length())) { byte[] b = new byte[16384]; for (int n; (n = in.read(b)) > 0; ) out.write(b, 0, n); ses.fsync(out); }
            ses.commit(PendingIntent.getBroadcast(a, 0, new Intent(a, InstallReceiver.class), PendingIntent.FLAG_MUTABLE | PendingIntent.FLAG_UPDATE_CURRENT).getIntentSender());
        } catch (Exception e) { Ui.toast(a, "No se pudo instalar: " + e.getMessage()); }
    }

    // Recibe el resultado del instalador: pide la confirmación al usuario cuando Android lo exige.
    public static class InstallReceiver extends BroadcastReceiver {
        @Override public void onReceive(Context c, Intent i) {
            int status = i.getIntExtra(PackageInstaller.EXTRA_STATUS, -1);
            if (status == PackageInstaller.STATUS_PENDING_USER_ACTION) { Intent confirm = i.getParcelableExtra(Intent.EXTRA_INTENT); if (confirm != null) c.startActivity(confirm.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)); }
            else if (status != PackageInstaller.STATUS_SUCCESS) Ui.toast(c, "No se pudo instalar la actualización: " + i.getStringExtra(PackageInstaller.EXTRA_STATUS_MESSAGE));
        }
    }
}
