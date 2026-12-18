package app.audiolan;

import android.app.Activity;
import android.os.Bundle;
import android.widget.*;

public class SettingsActivity extends Activity {
    @Override protected void onCreate(Bundle b) {
        super.onCreate(b);
        getWindow().setStatusBarColor(Ui.BG); getWindow().setNavigationBarColor(Ui.BG);
        ScrollView scroll = new ScrollView(this); scroll.setBackgroundColor(Ui.BG);
        LinearLayout root = Ui.col(this); root.setPadding(Ui.dp(this, 16), Ui.dp(this, 20), Ui.dp(this, 16), Ui.dp(this, 24));
        scroll.addView(root); scroll.setOnApplyWindowInsetsListener((v, i) -> { v.setPadding(0, i.getSystemWindowInsetTop(), 0, i.getSystemWindowInsetBottom()); return i; });
        root.addView(Ui.text(this, "Ajustes", 22, Ui.TEXT, true));

        LinearLayout audio = Ui.card(this); root.addView(audio, Ui.mt(this, 16));
        audio.addView(Ui.text(this, "AUDIO RECIBIDO DE OTRA PC", 11, Ui.MUTED, true));
        audio.addView(Ui.text(this, "Latencia", 14, Ui.TEXT, true), Ui.mt(this, 12));
        Ui.Seg lat = new Ui.Seg(this, new String[][]{{"low", "Baja"}, {"normal", "Normal"}, {"stable", "Estable"}}, k -> { Store.set(this, "latency", k); paint(); });
        audio.addView(lat.box, Ui.mt(this, 6)); TextView latHint = Ui.text(this, "", 12, Ui.MUTED, false); audio.addView(latHint, Ui.mt(this, 6));
        audio.addView(Ui.text(this, "Potenciar volumen", 14, Ui.TEXT, true), Ui.mt(this, 14));
        Ui.Seg gain = new Ui.Seg(this, new String[][]{{"1.0", "100 %"}, {"1.5", "150 %"}, {"2.0", "200 %"}}, k -> { Store.set(this, "gain", Double.parseDouble(k)); paint(); });
        audio.addView(gain.box, Ui.mt(this, 6));
        audio.addView(Ui.text(this, "Silenciar el otro equipo", 14, Ui.TEXT, true), Ui.mt(this, 14));
        Ui.Seg mute = new Ui.Seg(this, new String[][]{{"1", "Sí"}, {"0", "No"}}, k -> { Store.set(this, "muteSource", k.equals("1")); paint(); });
        audio.addView(mute.box, Ui.mt(this, 6));
        audio.addView(Ui.text(this, "Mientras escuchas su audio aquí, ese equipo no suena por sus altavoces. Los cambios se aplican al volver a escuchar.", 12, Ui.MUTED, false), Ui.mt(this, 6));

        LinearLayout rem = Ui.card(this); root.addView(rem, Ui.mt(this, 12));
        rem.addView(Ui.text(this, "CONTROL REMOTO DE ESTE CELULAR", 11, Ui.MUTED, true));
        rem.addView(Ui.text(this, "Aceptar control sin preguntar", 14, Ui.TEXT, true), Ui.mt(this, 12));
        Ui.Seg un = new Ui.Seg(this, new String[][]{{"1", "Sí"}, {"0", "No"}}, k -> { Store.set(this, "unattended", k.equals("1")); paint(); });
        rem.addView(un.box, Ui.mt(this, 6));
        rem.addView(Ui.text(this, "Si está en «No», cada petición de una PC pide permiso en una notificación. En «Sí» se acepta sola: cualquiera con el token podría ver y controlar este celular mientras comparte.", 12, Ui.MUTED, false), Ui.mt(this, 6));
        TextView accState = Ui.text(this, "", 12.5f, Ui.MUTED, false); rem.addView(accState, Ui.mt(this, 12));
        Button acc = Ui.button(this, "Activar el servicio de accesibilidad", false); rem.addView(acc, Ui.mt(this, 6));
        acc.setOnClickListener(v -> startActivity(new android.content.Intent(android.provider.Settings.ACTION_ACCESSIBILITY_SETTINGS)));
        rem.addView(Ui.text(this, "Sin ese servicio, las PCs solo pueden ver la pantalla del celular; con él también pueden tocar, deslizar y escribir.", 12, Ui.MUTED, false), Ui.mt(this, 6));

        LinearLayout upd = Ui.card(this); root.addView(upd, Ui.mt(this, 12));
        upd.addView(Ui.text(this, "ACTUALIZACIONES", 11, Ui.MUTED, true));
        TextView updMsg = Ui.text(this, "Se descargan de GitHub y se comprueba su suma SHA-256 antes de instalar. Tienes la versión " + Config.VERSION + ".", 12.5f, Ui.MUTED, false); upd.addView(updMsg, Ui.mt(this, 8));
        Button chk = Ui.button(this, "Buscar actualizaciones", false), inst = Ui.button(this, "Instalar", true); inst.setVisibility(android.view.View.GONE);
        upd.addView(chk, Ui.mt(this, 10)); upd.addView(inst, Ui.mt(this, 8));
        final Updater.Latest[] found = {null};
        chk.setOnClickListener(v -> { chk.setEnabled(false); updMsg.setText("Buscando…");
            Net.async(Updater::latest, (l, err) -> { chk.setEnabled(true);
                if (l == null) { updMsg.setText("No se pudo consultar GitHub, o la última versión no incluye la APK."); return; }
                if (!Updater.newer(l.version)) { updMsg.setText("Estás al día (" + Config.VERSION + ")."); return; }
                found[0] = l; updMsg.setText("Hay una versión nueva: " + l.version + " (tienes " + Config.VERSION + ")."); inst.setText("Instalar " + l.version); inst.setVisibility(android.view.View.VISIBLE); }); });
        inst.setOnClickListener(v -> { inst.setEnabled(false); chk.setEnabled(false); updMsg.setText("Descargando…");
            Net.async(() -> Updater.download(this, found[0]), (ok, err) -> { inst.setEnabled(true); chk.setEnabled(true);
                if (ok == null) { updMsg.setText(err == null ? "No se pudo descargar." : String.valueOf(err.getMessage())); return; }
                updMsg.setText("Android pedirá confirmar la instalación."); Updater.install(this, ok); }); });

        Button back = Ui.button(this, "Volver", false); root.addView(back, Ui.mt(this, 16)); back.setOnClickListener(v -> finish());
        setContentView(scroll);
        this.paintAll = () -> {
            lat.select(Store.latency(this)); gain.select(Store.gain(this) >= 1.9 ? "2.0" : Store.gain(this) >= 1.4 ? "1.5" : "1.0"); mute.select(Store.muteSource(this) ? "1" : "0"); un.select(Store.unattended(this) ? "1" : "0");
            String l = Store.latency(this); latHint.setText(l.equals("low") ? "Poco retraso (unos 60 ms); puede cortarse si la red va justa." : l.equals("stable") ? "Más margen (unos 250 ms): sonido continuo aunque la red falle un poco." : "Equilibrado (unos 120 ms). Recomendado.");
            accState.setText(ControlService.enabled() ? "Servicio de accesibilidad: activado ✓" : "Servicio de accesibilidad: desactivado");
        };
        paint();
    }
    private Runnable paintAll;
    private void paint() { if (paintAll != null) paintAll.run(); }
    @Override protected void onResume() { super.onResume(); paint(); }
}
