package app.audiolan;

import android.app.Activity;
import android.app.Dialog;
import android.content.Context;
import android.graphics.Color;
import android.graphics.PorterDuff;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.view.Window;
import android.widget.*;

// Piezas de interfaz con la misma paleta de «rack de estudio» de la versión de escritorio.
final class Ui {
    static final int BG = Color.parseColor("#0E1215"), CARD = Color.parseColor("#151B1F"), EDGE = Color.parseColor("#252E34"), FIELD = Color.parseColor("#0B0F12"),
            TEXT = Color.parseColor("#E4E9EB"), MUTED = Color.parseColor("#93A1A9"), ACCENT = Color.parseColor("#F5A53A"), GOOD = Color.parseColor("#5CC98B"),
            BAD = Color.parseColor("#F26D6D"), ON = Color.parseColor("#1B1206");

    static int dp(Context c, float v) { return Math.round(v * c.getResources().getDisplayMetrics().density); }

    static LinearLayout.LayoutParams lp(Context c, int w, int h, int l, int t, int r, int b) { LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(w, h); p.setMargins(dp(c, l), dp(c, t), dp(c, r), dp(c, b)); return p; }
    static LinearLayout.LayoutParams mt(Context c, int top) { return lp(c, -1, -2, 0, top, 0, 0); }

    static LinearLayout row(Context c) { LinearLayout l = new LinearLayout(c); l.setOrientation(LinearLayout.HORIZONTAL); l.setGravity(Gravity.CENTER_VERTICAL); return l; }
    static LinearLayout col(Context c) { LinearLayout l = new LinearLayout(c); l.setOrientation(LinearLayout.VERTICAL); return l; }

    static GradientDrawable round(int fill, int stroke, float radiusDp, Context c) {
        GradientDrawable g = new GradientDrawable(); g.setColor(fill); g.setCornerRadius(dp(c, radiusDp)); if (stroke != 0) g.setStroke(dp(c, 1), stroke); return g;
    }

    static LinearLayout card(Context c) { LinearLayout l = col(c); l.setPadding(dp(c, 18), dp(c, 16), dp(c, 18), dp(c, 16)); l.setBackground(round(CARD, EDGE, 16, c)); return l; }

    static TextView text(Context c, String s, float sp, int color, boolean bold) {
        TextView t = new TextView(c); t.setText(s); t.setTextSize(sp); t.setTextColor(color); if (bold) t.setTypeface(Typeface.DEFAULT_BOLD); return t;
    }

    static TextView field(Context c) {
        TextView t = text(c, "", 14, TEXT, false); t.setTypeface(Typeface.MONOSPACE); t.setTextIsSelectable(true); t.setPadding(dp(c, 14), dp(c, 12), dp(c, 14), dp(c, 12)); t.setBackground(round(FIELD, EDGE, 10, c)); return t;
    }

    static EditText input(Context c, String hint) {
        EditText e = new EditText(c); e.setHint(hint); e.setHintTextColor(MUTED); e.setTextColor(TEXT); e.setTextSize(14); e.setSingleLine(true);
        e.setPadding(dp(c, 14), dp(c, 12), dp(c, 14), dp(c, 12)); e.setBackground(round(FIELD, EDGE, 10, c)); return e;
    }

    static Button button(Context c, String s, boolean primary) {
        Button b = new Button(c); b.setAllCaps(false); b.setText(s); b.setTextSize(14); b.setTypeface(Typeface.DEFAULT_BOLD); b.setMinHeight(0); b.setMinimumHeight(0);
        b.setPadding(dp(c, 12), dp(c, 10), dp(c, 12), dp(c, 10)); b.setStateListAnimator(null); style(b, primary); return b;
    }

    static void style(Button b, boolean primary) {
        Context c = b.getContext();
        if (primary) { b.setBackground(round(ACCENT, 0, 12, c)); b.setTextColor(ON); } else { b.setBackground(round(FIELD, EDGE, 12, c)); b.setTextColor(TEXT); }
    }

    // Botón de texto discreto (el equivalente de «ghost» en la versión de escritorio).
    static Button ghost(Context c, String s) {
        Button b = button(c, s, false); b.setBackground(null); b.setTextColor(MUTED); b.setTypeface(Typeface.DEFAULT); return b;
    }

    static ImageButton icon(Context c, int res, int tint, int sizeDp, boolean filled) {
        ImageButton b = new ImageButton(c); b.setImageResource(res); b.setColorFilter(tint, PorterDuff.Mode.SRC_IN); b.setScaleType(ImageView.ScaleType.CENTER_INSIDE);
        int pad = dp(c, sizeDp * 0.25f); b.setPadding(pad, pad, pad, pad);
        b.setBackground(filled ? round(ACCENT, 0, sizeDp / 2f, c) : null); return b;
    }

    static void tint(ImageView v, int color) { v.setColorFilter(color, PorterDuff.Mode.SRC_IN); }

    // Control segmentado: devuelve el contenedor; `pick` recibe la clave elegida.
    static final class Seg {
        final LinearLayout box; private final java.util.LinkedHashMap<String, Button> btns = new java.util.LinkedHashMap<>();
        Seg(Context c, String[][] items, java.util.function.Consumer<String> pick) {
            box = row(c); box.setBackground(round(FIELD, EDGE, 12, c)); box.setPadding(dp(c, 3), dp(c, 3), dp(c, 3), dp(c, 3));
            for (String[] it : items) {
                Button b = button(c, it[1], false); b.setBackground(null); b.setTextColor(MUTED);
                b.setOnClickListener(v -> pick.accept(it[0])); btns.put(it[0], b); box.addView(b, new LinearLayout.LayoutParams(0, -2, 1));
            }
        }
        void select(String key) {
            for (java.util.Map.Entry<String, Button> e : btns.entrySet()) {
                boolean on = e.getKey().equals(key); Context c = e.getValue().getContext();
                e.getValue().setBackground(on ? round(ACCENT, 0, 10, c) : null); e.getValue().setTextColor(on ? ON : MUTED);
            }
        }
    }

    static SeekBar slider(Context c) {
        SeekBar s = new SeekBar(c); s.setMax(100); s.getProgressDrawable().setColorFilter(ACCENT, PorterDuff.Mode.SRC_ATOP); s.getThumb().setColorFilter(Color.WHITE, PorterDuff.Mode.SRC_ATOP); return s;
    }

    // Diálogo oscuro con contenido propio. `ok == null` -> solo «Cerrar».
    static Dialog dialog(Activity a, String title, String message, View body, String okText, Runnable ok) {
        Dialog d = new Dialog(a); d.requestWindowFeature(Window.FEATURE_NO_TITLE);
        LinearLayout l = col(a); l.setPadding(dp(a, 22), dp(a, 20), dp(a, 22), dp(a, 18)); l.setBackground(round(CARD, EDGE, 18, a));
        l.addView(text(a, title, 18, TEXT, true));
        if (message != null) { TextView m = text(a, message, 13.5f, MUTED, false); l.addView(m, mt(a, 8)); }
        if (body != null) l.addView(body, mt(a, 12));
        LinearLayout btns = row(a); btns.setGravity(Gravity.END); l.addView(btns, mt(a, 16));
        Button cancel = ghost(a, ok == null ? "Cerrar" : "Cancelar"); cancel.setOnClickListener(v -> d.dismiss()); btns.addView(cancel);
        if (ok != null) { Button go = button(a, okText, true); go.setOnClickListener(v -> { d.dismiss(); ok.run(); }); btns.addView(go, lp(a, -2, -2, 8, 0, 0, 0)); }
        d.setContentView(l);
        d.getWindow().setBackgroundDrawable(new android.graphics.drawable.ColorDrawable(Color.TRANSPARENT));
        d.getWindow().setLayout((int) (a.getResources().getDisplayMetrics().widthPixels * 0.92), ViewGroup.LayoutParams.WRAP_CONTENT);
        d.show(); return d;
    }

    static void toast(Context c, String s) { Toast.makeText(c, s, Toast.LENGTH_LONG).show(); }
}
