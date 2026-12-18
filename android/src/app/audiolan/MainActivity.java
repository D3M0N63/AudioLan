package app.audiolan;

import android.Manifest;
import android.app.Activity;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.graphics.drawable.GradientDrawable;
import android.media.projection.MediaProjectionManager;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.*;
import java.util.*;
import org.json.JSONObject;

// Panel de todas las PCs + compartir el audio de este celular.
public class MainActivity extends Activity {
    private static final int REQ_PERM = 1, REQ_PROJECTION = 2, REQ_SCAN = 3;
    private final Handler ui = new Handler(Looper.getMainLooper());
    private final Map<String, PcCard> cards = new LinkedHashMap<>();
    private LinearLayout pcList, foundList, linkBox; private TextView statusTitle, statusSub, addr, errorView, pcHead, foundHead, emptyHint; private View dot;
    private Button toggle, serverBtn, linkToggle; private boolean polling;

    @Override protected void onCreate(Bundle b) {
        super.onCreate(b);
        getWindow().setStatusBarColor(Ui.BG); getWindow().setNavigationBarColor(Ui.BG);
        ScrollView scroll = new ScrollView(this); scroll.setBackgroundColor(Ui.BG); scroll.setFillViewport(true);
        LinearLayout root = Ui.col(this); root.setPadding(Ui.dp(this, 16), Ui.dp(this, 20), Ui.dp(this, 16), Ui.dp(this, 24));
        scroll.addView(root, new ViewGroup.LayoutParams(-1, -2));
        scroll.setOnApplyWindowInsetsListener((v, i) -> { v.setPadding(0, i.getSystemWindowInsetTop(), 0, i.getSystemWindowInsetBottom()); return i; });

        LinearLayout head = Ui.row(this);
        ImageView logo = new ImageView(this); logo.setImageResource(R.drawable.ic_launcher); head.addView(logo, new LinearLayout.LayoutParams(Ui.dp(this, 48), Ui.dp(this, 48)));
        LinearLayout titles = Ui.col(this); titles.setPadding(Ui.dp(this, 12), 0, 0, 0);
        titles.addView(Ui.text(this, "AudioLan", 22, Ui.TEXT, true)); titles.addView(Ui.text(this, Config.deviceName(this), 12.5f, Ui.MUTED, false));
        head.addView(titles, new LinearLayout.LayoutParams(0, -2, 1));
        ImageButton gear = Ui.icon(this, R.drawable.ic_settings, Ui.TEXT, 44, false); gear.setOnClickListener(v -> startActivity(new Intent(this, SettingsActivity.class)));
        head.addView(gear, new LinearLayout.LayoutParams(Ui.dp(this, 44), Ui.dp(this, 44)));
        root.addView(head);

        // Este celular
        LinearLayout me = Ui.card(this); root.addView(me, Ui.mt(this, 16));
        LinearLayout meRow = Ui.row(this);
        dot = new View(this); meRow.addView(dot, new LinearLayout.LayoutParams(Ui.dp(this, 10), Ui.dp(this, 10)));
        LinearLayout tcol = Ui.col(this); tcol.setPadding(Ui.dp(this, 12), 0, 0, 0);
        statusTitle = Ui.text(this, "", 16, Ui.TEXT, true); statusSub = Ui.text(this, "", 12.5f, Ui.MUTED, false); tcol.addView(statusTitle); tcol.addView(statusSub);
        meRow.addView(tcol); me.addView(meRow);
        toggle = Ui.button(this, "", true); toggle.setMinHeight(Ui.dp(this, 46)); me.addView(toggle, Ui.mt(this, 12));
        toggle.setOnClickListener(v -> { if (ShareService.running) stopSharing(); else startSharing(); });
        serverBtn = Ui.button(this, "", false); me.addView(serverBtn, Ui.mt(this, 8));
        serverBtn.setOnClickListener(v -> setLocalServer(!Store.audioServer(this)));
        errorView = Ui.text(this, "", 12.5f, Ui.BAD, false); errorView.setVisibility(View.GONE); me.addView(errorView, Ui.mt(this, 8));
        me.addView(Ui.text(this, "YouTube, TikTok, Facebook y la mayoría de apps se capturan; las que lo prohíben (algunas con DRM) suenan solo en el celular.", 12, Ui.MUTED, false), Ui.mt(this, 10));
        linkToggle = Ui.ghost(this, "Dirección y token de este celular  ▾"); me.addView(linkToggle, Ui.mt(this, 4));
        linkBox = Ui.col(this); linkBox.setVisibility(View.GONE); me.addView(linkBox);
        linkBox.addView(Ui.text(this, "Dirección", 12.5f, Ui.MUTED, false)); addr = Ui.field(this); linkBox.addView(addr, Ui.mt(this, 4));
        linkBox.addView(Ui.text(this, "Token", 12.5f, Ui.MUTED, false), Ui.mt(this, 10)); TextView tok = Ui.field(this); tok.setText(Config.token(this)); linkBox.addView(tok, Ui.mt(this, 4));
        Button copyTok = Ui.button(this, "Copiar token", false); linkBox.addView(copyTok, Ui.mt(this, 8));
        copyTok.setOnClickListener(v -> { ((ClipboardManager) getSystemService(CLIPBOARD_SERVICE)).setPrimaryClip(ClipData.newPlainText("token", Config.token(this))); copyTok.setText("Copiado ✓"); ui.postDelayed(() -> copyTok.setText("Copiar token"), 1500); });
        linkToggle.setOnClickListener(v -> { boolean open = linkBox.getVisibility() != View.VISIBLE; linkBox.setVisibility(open ? View.VISIBLE : View.GONE); linkToggle.setText(open ? "Dirección y token de este celular  ▴" : "Dirección y token de este celular  ▾"); });

        pcHead = section("TUS PCS"); root.addView(pcHead, Ui.lp(this, -1, -2, 2, 20, 0, 8));
        pcList = Ui.col(this); root.addView(pcList);
        emptyHint = Ui.text(this, "Aún no hay equipos vinculados. Abre AudioLan en una PC de tu red Wi-Fi: aparecerá abajo para vincularla.", 13, Ui.MUTED, false); emptyHint.setPadding(Ui.dp(this, 2), 0, Ui.dp(this, 2), 0);
        root.addView(emptyHint);
        foundHead = section("EQUIPOS ENCONTRADOS"); root.addView(foundHead, Ui.lp(this, -1, -2, 2, 18, 0, 8));
        foundList = Ui.col(this); root.addView(foundList);
        Button scan = Ui.button(this, "Escanear QR de una PC", true); root.addView(scan, Ui.mt(this, 14));
        scan.setOnClickListener(v -> startActivityForResult(new Intent(this, ScannerActivity.class), REQ_SCAN));
        Button manual = Ui.button(this, "Vincular manualmente", false); root.addView(manual, Ui.mt(this, 8));
        manual.setOnClickListener(v -> pairDialog(null, null));
        root.addView(Ui.text(this, "AudioLan para Android " + Config.VERSION, 11.5f, Ui.MUTED, false), Ui.lp(this, -2, -2, 2, 18, 0, 0));
        setContentView(scroll);
        handleLink(getIntent(), true);
    }

    @Override protected void onNewIntent(Intent i) { super.onNewIntent(i); setIntent(i); handleLink(i, true); }

    // Enlace audiolan://pair... abierto desde otra app (p. ej. la cámara del sistema): se pide confirmación antes de vincular.
    private void handleLink(Intent i, boolean confirm) {
        if (i == null || i.getData() == null || !"audiolan".equals(i.getData().getScheme())) return;
        String text = i.getData().toString(); i.setData(null);
        Pairing.Link l = Pairing.parse(text);
        if (l == null) { Ui.toast(this, "Ese enlace de vinculación no es válido."); return; }
        if (!confirm) { Pairing.pair(this, l); return; }
        Ui.dialog(this, "Vincular con " + l.name, "Se vinculará este celular con " + l.name + " (" + l.hosts.get(0) + "). Hazlo solo si el código lo mostró tu propia PC.", null, "Vincular", () -> Pairing.pair(this, l));
    }

    private TextView section(String s) { return Ui.text(this, s, 11, Ui.MUTED, true); }

    @Override protected void onResume() { super.onResume(); Discovery.start(this); polling = true; tick.run(); }
    @Override protected void onPause() { polling = false; ui.removeCallbacks(tick); super.onPause(); }

    private final Runnable tick = new Runnable() { @Override public void run() {
        if (!polling) return;
        renderSelf(); syncCards(); renderFound();
        for (PcCard c : cards.values()) { final PcCard card = c; Net.POOL.execute(() -> {
            JSONObject s = null; String err = null;
            try { s = new JSONObject(Net.call("GET", card.peer.url + "/api/state", card.peer.token, null, 2500)); }
            catch (Net.HttpError e) { err = e.code == 401 ? "token" : "offline"; } catch (Exception e) { err = "offline"; }
            final JSONObject fs = s; final String fe = err; Net.UI.post(() -> card.update(fs, fe));
        }); }
        ui.postDelayed(this, 2000);
    } };

    private void renderSelf() {
        boolean on = ShareService.running; int n = ShareService.listeners.get();
        statusTitle.setText(on ? "Compartiendo audio" : "Audio de este celular detenido");
        statusSub.setText(on ? (n == 0 ? "Esperando a que una PC lo escuche" : n == 1 ? "1 PC escuchando" : n + " PCs escuchando") : "Las PCs no pueden escuchar este celular");
        dot.setBackground(Ui.round(on ? Ui.GOOD : Ui.MUTED, 0, 5, this));
        toggle.setText(on ? "Dejar de compartir" : "Compartir audio"); Ui.style(toggle, !on);
        boolean srv = Store.audioServer(this);
        serverBtn.setText(srv ? "Este celular es el servidor de audio" : "Usar este celular como servidor de audio"); Ui.style(serverBtn, srv);
        String ip = Config.localIp(); addr.setText(ip == null ? "Sin conexión Wi-Fi" : "http://" + ip + ":" + Config.HTTP_PORT);
        String err = ShareService.error; errorView.setText(err); errorView.setVisibility(err.isEmpty() || on ? View.GONE : View.VISIBLE);
    }

    private void syncCards() {
        List<Store.Peer> peers = Store.peers(this); Set<String> names = new HashSet<>();
        for (Store.Peer p : peers) {
            names.add(p.host);
            if (!cards.containsKey(p.host)) {
                PcCard c = new PcCard(this, p, new PcCard.Actions() {
                    @Override public void remove(Store.Peer x) { confirmRemove(x); }
                    @Override public void setServer(Store.Peer x, boolean on) { applyServer(x, on); }
                });
                cards.put(p.host, c); pcList.addView(c, Ui.mt(this, 12));
            }
        }
        for (Iterator<Map.Entry<String, PcCard>> it = cards.entrySet().iterator(); it.hasNext(); ) { Map.Entry<String, PcCard> e = it.next(); if (!names.contains(e.getKey())) { pcList.removeView(e.getValue()); it.remove(); } }
        emptyHint.setVisibility(peers.isEmpty() ? View.VISIBLE : View.GONE); pcHead.setVisibility(View.VISIBLE);
        for (PcCard c : cards.values()) c.refreshButtons();
    }

    private void renderFound() {
        List<Discovery.Found> found = Discovery.active(this); foundList.removeAllViews();
        foundHead.setVisibility(found.isEmpty() ? View.GONE : View.VISIBLE);
        for (Discovery.Found f : found) {
            LinearLayout r = Ui.row(this); r.setPadding(Ui.dp(this, 16), Ui.dp(this, 10), Ui.dp(this, 10), Ui.dp(this, 10)); r.setBackground(Ui.round(Ui.CARD, Ui.EDGE, 14, this));
            LinearLayout t = Ui.col(this); t.addView(Ui.text(this, f.host, 15, Ui.TEXT, true)); t.addView(Ui.text(this, f.url.replace("http://", ""), 12, Ui.MUTED, false));
            r.addView(t, new LinearLayout.LayoutParams(0, -2, 1));
            Button go = Ui.button(this, "Vincular", true); go.setOnClickListener(v -> pairDialog(f.host, f.url)); r.addView(go);
            foundList.addView(r, Ui.mt(this, 8));
        }
    }

    // ---- vincular ----
    private void pairDialog(String host, String url) {
        LinearLayout body = Ui.col(this);
        EditText addrIn = Ui.input(this, "Dirección (ej. 192.168.1.20)"); EditText tokIn = Ui.input(this, "Token del otro equipo");
        if (url == null) body.addView(addrIn); else addrIn.setText(url);
        body.addView(tokIn, Ui.mt(this, 8));
        Ui.dialog(this, host == null ? "Vincular un equipo" : "Vincular " + host, host == null ? "En el otro equipo, pulsa «Copiar mi token» (o cópialo en Ajustes) y pégalo aquí." : "Pega el token de ese equipo (botón «Copiar mi token» allí).", body, "Vincular", () -> {
            String u = addrIn.getText().toString().trim().replaceAll("/+$", ""), t = tokIn.getText().toString().replaceAll("[\\s\"']", "");
            if (!u.contains("://")) u = "http://" + u; if (u.matches("http://[^:/]+")) u += ":" + Config.HTTP_PORT;
            final String fu = u, ft = t;
            Net.async(() -> new JSONObject(Net.call("GET", fu + "/api/state", ft, null, 4000)).getString("host"), (h, err) -> {
                if (h != null) { Store.upsert(this, new Store.Peer(h, fu, ft)); Ui.toast(this, "Vinculado con " + h); return; }
                if (err instanceof Net.HttpError && ((Net.HttpError) err).code == 401) Ui.toast(this, "El token es incorrecto. Copia el token del equipo que quieres vincular, no el de este celular.");
                else Ui.toast(this, "No se pudo conectar con " + fu.replace("http://", "") + ". Comprueba la dirección, que AudioLan esté abierto allí y el cortafuegos (5055, 5058, 5059 TCP; 5056 UDP).");
            });
        });
    }

    private void confirmRemove(Store.Peer p) {
        Ui.dialog(this, "Desvincular " + p.host, "Este celular dejará de ver y controlar ese equipo. Podrás vincularlo otra vez cuando quieras.", null, "Desvincular", () -> { ListenService.stopListening(this, p.host); Store.remove(this, p.host); });
    }

    // Un solo servidor de audio a la vez: elegirlo apaga los demás (incluido este celular).
    private void applyServer(Store.Peer target, boolean on) {
        if (on && Store.audioServer(this)) ListenService.setServerMode(this, false);
        Net.async(() -> {
            for (Store.Peer p : Store.peers(this)) {
                boolean want = on && p.host.equals(target.host); if (!on && !p.host.equals(target.host)) continue;
                try {
                    JSONObject st = new JSONObject(Net.get(p, "/api/settings")); st.put("audioServer", want);
                    Net.post(p, "/api/settings", st.toString());
                } catch (Exception ignored) { }
            }
            return true;
        }, null);
    }

    private void setLocalServer(boolean on) {
        if (on) {
            Net.async(() -> { for (Store.Peer p : Store.peers(this)) try { JSONObject st = new JSONObject(Net.get(p, "/api/settings")); if (st.optBoolean("audioServer")) { st.put("audioServer", false); Net.post(p, "/api/settings", st.toString()); } } catch (Exception ignored) { } return true; }, null);
        }
        ListenService.setServerMode(this, on); renderSelf();
    }

    // ---- compartir el audio de este celular ----
    private void startSharing() {
        ShareService.error = "";
        ArrayList<String> need = new ArrayList<>();
        if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) need.add(Manifest.permission.RECORD_AUDIO);
        if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) need.add(Manifest.permission.POST_NOTIFICATIONS);
        // Bluetooth es opcional: se pide una sola vez y, si se rechaza, se comparte igual por la red.
        android.content.SharedPreferences sp = getSharedPreferences("audiolan", MODE_PRIVATE);
        if (Build.VERSION.SDK_INT >= 31 && !BtBridge.allowed(this) && !sp.getBoolean("btAsked", false)) { need.add(Manifest.permission.BLUETOOTH_CONNECT); sp.edit().putBoolean("btAsked", true).apply(); }
        if (!need.isEmpty()) { requestPermissions(need.toArray(new String[0]), REQ_PERM); return; }
        MediaProjectionManager mpm = (MediaProjectionManager) getSystemService(Context.MEDIA_PROJECTION_SERVICE);
        Intent ask = Build.VERSION.SDK_INT >= 34 ? mpm.createScreenCaptureIntent(android.media.projection.MediaProjectionConfig.createConfigForDefaultDisplay()) : mpm.createScreenCaptureIntent();
        startActivityForResult(ask, REQ_PROJECTION);
    }

    @Override public void onRequestPermissionsResult(int code, String[] perms, int[] res) {
        if (code != REQ_PERM) return;
        if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) { ShareService.error = "Sin el permiso de audio no se puede capturar lo que suena. Actívalo en Ajustes de Android > Apps > AudioLan."; return; }
        startSharing();
    }

    @Override protected void onActivityResult(int req, int result, Intent data) {
        if (req == REQ_SCAN) {
            if (result == RESULT_OK && data != null) { Pairing.Link l = Pairing.parse(data.getStringExtra("link")); if (l != null) Pairing.pair(this, l); }
            return;
        }
        if (req != REQ_PROJECTION) return;
        if (result != RESULT_OK || data == null) { ShareService.error = "Android necesita que aceptes el aviso para poder capturar el audio."; return; }
        startForegroundService(new Intent(this, ShareService.class).putExtra("code", result).putExtra("data", data));
    }

    private void stopSharing() { startService(new Intent(this, ShareService.class).setAction(ShareService.STOP)); }
}
