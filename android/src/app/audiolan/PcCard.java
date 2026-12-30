package app.audiolan;

import android.app.Activity;
import android.content.Intent;
import android.graphics.Color;
import android.view.Gravity;
import android.view.View;
import android.widget.*;
import java.util.HashMap;
import java.util.Map;
import org.json.JSONArray;
import org.json.JSONObject;

// Tarjeta de una PC vinculada: estado, música, volumen, escuchar su audio, escritorio remoto y volumen por aplicación.
final class PcCard extends LinearLayout {
    interface Actions { void remove(Store.Peer p); void setServer(Store.Peer p, boolean on); }

    final Store.Peer peer; private final Activity act; private final Actions actions;
    private final TextView title, sub, meta, vv, pillText, appsMsg, nameView; private String alias; private final View pillDot;
    private final ImageButton play, mute; private final SeekBar vol;
    private final Button listenBtn, srvBtn, deskBtn, appsBtn; private final LinearLayout controls, appsPanel, actionRow;
    private boolean muted, playing, online, isServer, expanded, appsLoading; private long touched, lastSend;
    private final Map<String, View[]> appRows = new HashMap<>();   // id -> {fila, barra, silencio}

    PcCard(Activity a, Store.Peer p, Actions actions) {
        super(a); act = a; peer = p; this.actions = actions;
        setOrientation(VERTICAL); setPadding(Ui.dp(a, 18), Ui.dp(a, 16), Ui.dp(a, 18), Ui.dp(a, 12)); setBackground(Ui.round(Ui.CARD, Ui.EDGE, 16, a));

        LinearLayout head = Ui.row(a);
        nameView = Ui.text(a, p.host, 17, Ui.TEXT, true); nameView.setSingleLine(true); nameView.setEllipsize(android.text.TextUtils.TruncateAt.END);
        nameView.setOnClickListener(v -> rename());      // tocar el nombre lo cambia (solo en esta app)
        head.addView(nameView, new LayoutParams(0, -2, 1));
        LinearLayout pill = Ui.row(a); pill.setBackground(Ui.round(Ui.FIELD, Ui.EDGE, 14, a)); pill.setPadding(Ui.dp(a, 10), Ui.dp(a, 5), Ui.dp(a, 12), Ui.dp(a, 5));
        pillDot = new View(a); pill.addView(pillDot, new LayoutParams(Ui.dp(a, 8), Ui.dp(a, 8)));
        pillText = Ui.text(a, "", 12, Ui.MUTED, false); pillText.setPadding(Ui.dp(a, 7), 0, 0, 0); pill.addView(pillText);
        head.addView(pill);
        ImageButton close = Ui.icon(a, R.drawable.ic_close, Ui.MUTED, 34, false); close.setOnClickListener(v -> actions.remove(peer)); head.addView(close, new LayoutParams(Ui.dp(a, 34), Ui.dp(a, 34)));
        addView(head);

        LinearLayout np = Ui.row(a); np.setPadding(0, Ui.dp(a, 12), 0, 0);
        FrameLayout cover = new FrameLayout(a); cover.setBackground(Ui.round(Ui.FIELD, Ui.EDGE, 12, a));
        ImageView note = new ImageView(a); note.setImageResource(R.drawable.ic_note); Ui.tint(note, Ui.ACCENT); note.setPadding(Ui.dp(a, 12), Ui.dp(a, 12), Ui.dp(a, 12), Ui.dp(a, 12)); cover.addView(note);
        np.addView(cover, new LayoutParams(Ui.dp(a, 52), Ui.dp(a, 52)));
        LinearLayout tx = Ui.col(a); tx.setPadding(Ui.dp(a, 14), 0, 0, 0);
        title = Ui.text(a, "", 15, Ui.TEXT, true); title.setSingleLine(true); title.setEllipsize(android.text.TextUtils.TruncateAt.END);
        sub = Ui.text(a, "", 12.5f, Ui.MUTED, false); sub.setSingleLine(true); sub.setEllipsize(android.text.TextUtils.TruncateAt.END);
        meta = Ui.text(a, "", 11.5f, Ui.MUTED, false); meta.setSingleLine(true); meta.setEllipsize(android.text.TextUtils.TruncateAt.END);
        tx.addView(title); tx.addView(sub); tx.addView(meta); np.addView(tx, new LayoutParams(0, -2, 1));
        addView(np);

        controls = Ui.row(a); controls.setPadding(0, Ui.dp(a, 10), 0, 0);
        ImageButton prev = Ui.icon(a, R.drawable.ic_prev, Ui.TEXT, 42, false), next = Ui.icon(a, R.drawable.ic_next, Ui.TEXT, 42, false);
        play = Ui.icon(a, R.drawable.ic_play, Ui.ON, 50, true); mute = Ui.icon(a, R.drawable.ic_vol, Ui.TEXT, 42, false);
        vol = Ui.slider(a); vv = Ui.text(a, "0", 13, Ui.MUTED, true); vv.setMinWidth(Ui.dp(a, 30)); vv.setGravity(Gravity.END);
        prev.setOnClickListener(v -> cmd("media/prev")); next.setOnClickListener(v -> cmd("media/next"));
        play.setOnClickListener(v -> cmd("media/toggle")); mute.setOnClickListener(v -> post("/api/mute", "{\"muted\":" + !muted + "}"));
        vol.setOnSeekBarChangeListener(new SeekBar.OnSeekBarChangeListener() {
            @Override public void onProgressChanged(SeekBar s, int v, boolean user) {
                if (!user) return; touched = System.currentTimeMillis(); vv.setText(String.valueOf(v));
                if (System.currentTimeMillis() - lastSend > 80) { lastSend = System.currentTimeMillis(); post("/api/volume", "{\"value\":" + v + "}"); }
            }
            @Override public void onStartTrackingTouch(SeekBar s) { touched = System.currentTimeMillis(); }
            @Override public void onStopTrackingTouch(SeekBar s) { touched = System.currentTimeMillis(); post("/api/volume", "{\"value\":" + s.getProgress() + "}"); }
        });
        controls.addView(prev, new LayoutParams(Ui.dp(a, 42), Ui.dp(a, 42))); controls.addView(play, Ui.lp(a, Ui.dp(a, 50), Ui.dp(a, 50), 2, 0, 2, 0)); controls.addView(next, new LayoutParams(Ui.dp(a, 42), Ui.dp(a, 42)));
        controls.addView(mute, Ui.lp(a, Ui.dp(a, 42), Ui.dp(a, 42), 6, 0, 0, 0)); controls.addView(vol, new LayoutParams(0, -2, 1)); controls.addView(vv);
        addView(controls);

        actionRow = Ui.row(a); actionRow.setPadding(0, Ui.dp(a, 10), 0, 0);
        listenBtn = Ui.button(a, "Escuchar su audio aquí", false); srvBtn = Ui.button(a, "Usar como servidor", false);
        actionRow.addView(listenBtn, new LayoutParams(0, -2, 1)); actionRow.addView(srvBtn, Ui.lp(a, 0, -2, 8, 0, 0, 0)); ((LayoutParams) srvBtn.getLayoutParams()).weight = 1;
        listenBtn.setOnClickListener(v -> {
            if (ListenService.isListening(peer.host)) ListenService.stopListening(act, peer.host);
            else if (peer.url.startsWith("https://")) Ui.toast(act, "El audio por túnel (otra red) aún no está disponible en Android. Desde una PC sí funciona.");
            else ListenService.listen(act, peer.host);
            refreshButtons();
        });
        srvBtn.setOnClickListener(v -> actions.setServer(peer, !isServer));
        addView(actionRow);

        appsPanel = Ui.col(a); appsPanel.setVisibility(GONE); appsMsg = Ui.text(a, "Cargando…", 12.5f, Ui.MUTED, false); appsMsg.setPadding(Ui.dp(a, 2), Ui.dp(a, 6), 0, Ui.dp(a, 6)); appsPanel.addView(appsMsg);
        LinearLayout extras = Ui.row(a); extras.setPadding(0, Ui.dp(a, 4), 0, 0);
        deskBtn = Ui.ghost(a, "Escritorio remoto"); appsBtn = Ui.ghost(a, "Volumen por app  ▾");
        extras.addView(deskBtn, new LayoutParams(0, -2, 1)); extras.addView(appsBtn, new LayoutParams(0, -2, 1));
        deskBtn.setOnClickListener(v -> { if (peer.url.startsWith("https://")) Ui.toast(act, "El escritorio por túnel (otra red) aún no está disponible en Android. Desde una PC sí funciona."); else act.startActivity(new Intent(act, DesktopActivity.class).putExtra("host", peer.host)); });
        appsBtn.setOnClickListener(v -> { expanded = !expanded; appsBtn.setText(expanded ? "Ocultar apps  ▴" : "Volumen por app  ▾"); appsPanel.setVisibility(expanded ? VISIBLE : GONE); if (expanded) loadApps(); });
        addView(extras);
        addView(appsPanel);

        update(null, "offline");
    }

    private void cmd(String path) { post("/api/" + path, ""); }
    private void post(String path, String body) { Net.async(() -> Net.post(peer, path, body), null); }

    boolean isExpanded() { return expanded; }

    private void rename() {
        EditText in = Ui.input(act, peer.host); in.setFilters(new android.text.InputFilter[]{new android.text.InputFilter.LengthFilter(40)});
        String cur = alias == null ? "" : alias; in.setText(cur); in.setSelection(cur.length());
        Ui.dialog(act, "Nombre de esta PC", "Se verá igual en todas las PCs y celulares vinculados; su nombre real sigue siendo «" + peer.host + "». Déjalo vacío para volver al nombre real.", in, "Guardar",
                () -> { String n = in.getText().toString().trim(); post("/api/alias", "{\"name\":" + JSONObject.quote(n) + "}"); alias = n.isEmpty() ? null : n; nameView.setText(alias == null ? peer.host : alias); });
    }

    private static String clock(double sec) { long s = Math.max(0, Math.round(sec)); return s >= 3600 ? String.format(java.util.Locale.ROOT, "%d:%02d:%02d", s / 3600, s / 60 % 60, s % 60) : String.format(java.util.Locale.ROOT, "%d:%02d", s / 60, s % 60); }
    private static String clean(String x) { return x == null || x.isEmpty() || x.equals("null") ? null : x; }

    // Estado recibido de /api/state (o error: "offline" / "token").
    void update(JSONObject s, String error) {
        online = s != null;
        if (s != null) { alias = clean(s.optString("alias", "")); }       // sin conexión se conserva el último nombre conocido
        nameView.setText(alias == null ? peer.host : alias);
        setAlpha(online ? 1f : 0.7f);
        if (!online) {
            pillText.setText(error != null && error.equals("token") ? "Token distinto" : "Sin conexión"); pillText.setTextColor(Ui.MUTED); pillDot.setBackground(Ui.round(error != null && error.equals("token") ? Ui.BAD : Ui.MUTED, 0, 4, act));
            meta.setText(""); title.setText("No se puede acceder"); sub.setText(error != null && error.equals("token") ? "Vuelve a vincularlo con su token actual" : "Comprueba que AudioLan esté abierto en ese equipo");
            controls.setVisibility(GONE); actionRow.setVisibility(GONE); deskBtn.setVisibility(GONE); appsBtn.setVisibility(GONE); appsPanel.setVisibility(GONE);
            return;
        }
        pillText.setText("En línea"); pillText.setTextColor(Ui.TEXT); pillDot.setBackground(Ui.round(Ui.GOOD, 0, 4, act));
        controls.setVisibility(VISIBLE); actionRow.setVisibility(VISIBLE); deskBtn.setVisibility(VISIBLE); appsBtn.setVisibility(VISIBLE); appsPanel.setVisibility(expanded ? VISIBLE : GONE);
        JSONObject m = s.optJSONObject("media");
        String t = m == null ? null : m.optString("title", ""), ar = m == null ? null : m.optString("artist", ""), app = m == null ? null : m.optString("app", "");
        playing = m != null && "Playing".equals(m.optString("status"));
        if (m != null && t != null && !t.isEmpty() && !t.equals("null")) {
            title.setText(t);
            String al = clean(m.optString("album", "")), a1 = clean(ar), src = clean(app);
            sub.setText(a1 != null && al != null ? a1 + "  ·  " + al : a1 != null ? a1 : al != null ? al : "");
            double dur = m.optDouble("duration", 0), pos = m.optDouble("position", 0);
            String time = dur > 0 && !Double.isNaN(dur) ? clock(Double.isNaN(pos) ? 0 : pos) + " / " + clock(dur) : null;
            meta.setText(src != null && time != null ? src + "  ·  " + time : src != null ? src : time != null ? time : "");
        }
        else { title.setText(m != null && app != null && !app.equals("null") && !app.isEmpty() ? app : "Nada reproduciéndose"); sub.setText(playing ? "Reproduciendo" : "En pausa"); meta.setText(""); }
        play.setImageResource(playing ? R.drawable.ic_pause : R.drawable.ic_play);
        muted = s.optBoolean("muted"); mute.setImageResource(muted ? R.drawable.ic_mute : R.drawable.ic_vol); Ui.tint(mute, muted ? Ui.BAD : Ui.TEXT);
        int v = s.optInt("volume");
        if (System.currentTimeMillis() - touched > 1500) { vol.setProgress(v); vv.setText(String.valueOf(v)); }
        isServer = s.optBoolean("audioServer"); refreshButtons();
        if (expanded) loadApps();
    }

    void refreshButtons() {
        String st = ListenService.state.get(peer.host); boolean wantsIt = ListenService.isListening(peer.host), localServer = Store.audioServer(act);
        if (isServer) { listenBtn.setVisibility(GONE); }
        else { listenBtn.setVisibility(VISIBLE); }
        listenBtn.setEnabled(!localServer);
        listenBtn.setText(localServer ? ("connected".equals(st) ? "Escuchada por este celular" : "Conectando…") : wantsIt ? ("connected".equals(st) ? "Escuchando · Detener" : "Conectando… · Detener") : "Escuchar su audio aquí");
        Ui.style(listenBtn, wantsIt || localServer);
        srvBtn.setText(isServer ? "Es el servidor de audio" : "Usar como servidor"); Ui.style(srvBtn, isServer);
    }

    // ---- volumen por aplicación ----
    private void loadApps() {
        if (appsLoading) return; appsLoading = true;
        Net.async(() -> new JSONArray(Net.get(peer, "/api/apps")), (arr, err) -> {
            appsLoading = false;
            if (arr == null) { appsMsg.setText("No se pudo leer la lista de aplicaciones."); appsMsg.setVisibility(VISIBLE); return; }
            appsMsg.setText("No hay aplicaciones con sonido ahora."); appsMsg.setVisibility(arr.length() == 0 ? VISIBLE : GONE);
            java.util.Set<String> keep = new java.util.HashSet<>();
            for (int i = 0; i < arr.length(); i++) { JSONObject o = arr.optJSONObject(i); if (o == null) continue; keep.add(o.optString("id")); appRow(o); }
            for (java.util.Iterator<Map.Entry<String, View[]>> it = appRows.entrySet().iterator(); it.hasNext(); ) { Map.Entry<String, View[]> e = it.next(); if (!keep.contains(e.getKey())) { appsPanel.removeView(e.getValue()[0]); it.remove(); } }
        });
    }

    private void appRow(JSONObject o) {
        String id = o.optString("id"); boolean mu = o.optBoolean("muted"); int v = o.optInt("volume");
        View[] r = appRows.get(id);
        if (r == null) {
            LinearLayout row = Ui.row(act); row.setPadding(0, Ui.dp(act, 4), 0, Ui.dp(act, 4));
            TextView nm = Ui.text(act, o.optString("name", id), 13, Ui.TEXT, false); nm.setSingleLine(true); nm.setEllipsize(android.text.TextUtils.TruncateAt.END);
            row.addView(nm, new LayoutParams(Ui.dp(act, 92), -2));
            SeekBar sb = Ui.slider(act); row.addView(sb, new LayoutParams(0, -2, 1));
            ImageButton mb = Ui.icon(act, R.drawable.ic_vol, Ui.TEXT, 36, false); row.addView(mb, new LayoutParams(Ui.dp(act, 36), Ui.dp(act, 36)));
            final long[] last = {0, 0};
            sb.setOnSeekBarChangeListener(new SeekBar.OnSeekBarChangeListener() {
                @Override public void onProgressChanged(SeekBar s, int p, boolean user) { if (!user) return; last[1] = System.currentTimeMillis(); if (System.currentTimeMillis() - last[0] > 80) { last[0] = last[1]; post("/api/apps/volume", "{\"id\":" + JSONObject.quote(id) + ",\"value\":" + p + "}"); } }
                @Override public void onStartTrackingTouch(SeekBar s) { last[1] = System.currentTimeMillis(); }
                @Override public void onStopTrackingTouch(SeekBar s) { last[1] = System.currentTimeMillis(); post("/api/apps/volume", "{\"id\":" + JSONObject.quote(id) + ",\"value\":" + s.getProgress() + "}"); }
            });
            mb.setOnClickListener(x -> { boolean now = mb.getTag() != null && (Boolean) mb.getTag(); post("/api/apps/mute", "{\"id\":" + JSONObject.quote(id) + ",\"muted\":" + !now + "}"); });
            sb.setTag(last); appsPanel.addView(row); r = new View[]{row, sb, mb}; appRows.put(id, r);
        }
        SeekBar sb = (SeekBar) r[1]; ImageButton mb = (ImageButton) r[2]; long[] last = (long[]) sb.getTag();
        if (System.currentTimeMillis() - last[1] > 1500) sb.setProgress(v);
        mb.setTag(mu); mb.setImageResource(mu ? R.drawable.ic_mute : R.drawable.ic_vol); Ui.tint(mb, mu ? Ui.BAD : Ui.TEXT);
        r[0].setAlpha(o.optBoolean("playing", true) ? 1f : 0.55f);
    }
}
