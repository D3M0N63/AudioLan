package app.audiolan;

import android.app.Activity;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Context;
import android.graphics.*;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.text.InputType;
import android.view.*;
import android.view.inputmethod.BaseInputConnection;
import android.view.inputmethod.EditorInfo;
import android.view.inputmethod.InputConnection;
import android.view.inputmethod.InputMethodManager;
import android.widget.*;
import java.io.*;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Set;

// Visor del escritorio de otra PC: mismo protocolo que la versión de escritorio (puerto 5059).
public class DesktopActivity extends Activity {
    private RemoteView view; private TextView status, notice; private LinearLayout bar, keys;
    private Button monBtn, kbBtn; private Store.Peer peer; private Socket sock; private OutputStream out; private volatile boolean live, closed;
    private final Object sendLock = new Object(), frameLock = new Object(); private Bitmap back;
    private final Handler ui = new Handler(Looper.getMainLooper()); private long barShown;
    private final List<int[]> mons = new ArrayList<>(); private int monCur; private String lastClip; private boolean full;
    private final Set<Integer> held = new HashSet<>(); private boolean stickyCtrl, stickyAlt, stickyShift;
    private ClipboardManager clip;

    @Override protected void onCreate(Bundle b) {
        super.onCreate(b);
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        peer = Store.get(this, getIntent().getStringExtra("host"));
        FrameLayout root = new FrameLayout(this); root.setBackgroundColor(Color.BLACK);
        view = new RemoteView(this); root.addView(view, new FrameLayout.LayoutParams(-1, -1));
        status = Ui.text(this, "Conectando…", 15, Ui.MUTED, false); status.setGravity(Gravity.CENTER); status.setPadding(Ui.dp(this, 32), 0, Ui.dp(this, 32), 0);
        root.addView(status, new FrameLayout.LayoutParams(-1, -1));
        notice = Ui.text(this, "", 13, Ui.TEXT, false); notice.setBackground(Ui.round(Ui.CARD, Ui.ACCENT, 12, this)); notice.setPadding(Ui.dp(this, 16), Ui.dp(this, 10), Ui.dp(this, 16), Ui.dp(this, 10)); notice.setVisibility(View.GONE);
        FrameLayout.LayoutParams np = new FrameLayout.LayoutParams(-2, -2, Gravity.BOTTOM | Gravity.CENTER_HORIZONTAL); np.setMargins(Ui.dp(this, 16), 0, Ui.dp(this, 16), Ui.dp(this, 80)); root.addView(notice, np);

        bar = Ui.row(this); bar.setBackground(Ui.round(Ui.CARD, Ui.EDGE, 14, this)); bar.setPadding(Ui.dp(this, 6), Ui.dp(this, 6), Ui.dp(this, 6), Ui.dp(this, 6)); bar.setVisibility(View.GONE);
        monBtn = Ui.button(this, "Monitor ▾", false); monBtn.setVisibility(View.GONE); kbBtn = Ui.button(this, "Teclado", false);
        for (Button x : new Button[]{monBtn, kbBtn}) bar.addView(x, Ui.lp(this, -2, -2, 3, 0, 3, 0));
        FrameLayout.LayoutParams bp = new FrameLayout.LayoutParams(-2, -2, Gravity.TOP | Gravity.CENTER_HORIZONTAL); bp.topMargin = Ui.dp(this, 10); root.addView(bar, bp);
        monBtn.setOnClickListener(v -> monitorMenu()); kbBtn.setOnClickListener(v -> toggleKeyboard());

        keys = Ui.row(this); keys.setBackground(Ui.round(Ui.CARD, Ui.EDGE, 12, this)); keys.setPadding(Ui.dp(this, 4), Ui.dp(this, 4), Ui.dp(this, 4), Ui.dp(this, 4)); keys.setVisibility(View.GONE);
        HorizontalScrollView hs = new HorizontalScrollView(this); hs.setHorizontalScrollBarEnabled(false); hs.addView(keys);
        FrameLayout.LayoutParams kp = new FrameLayout.LayoutParams(-2, -2, Gravity.BOTTOM | Gravity.CENTER_HORIZONTAL); root.addView(hs, kp);
        addKey("Esc", () -> tap(0x1B)); addKey("Tab", () -> tap(0x09));
        Button ctrl = addKey("Ctrl", null), alt = addKey("Alt", null), sh = addKey("Mayús", null);
        ctrl.setOnClickListener(v -> { stickyCtrl = !stickyCtrl; Ui.style(ctrl, stickyCtrl); }); alt.setOnClickListener(v -> { stickyAlt = !stickyAlt; Ui.style(alt, stickyAlt); }); sh.setOnClickListener(v -> { stickyShift = !stickyShift; Ui.style(sh, stickyShift); });
        addKey("Win", () -> tap(0x5B)); addKey("Supr", () -> tap(0x2E)); addKey("←", () -> tap(0x25)); addKey("↑", () -> tap(0x26)); addKey("↓", () -> tap(0x28)); addKey("→", () -> tap(0x27));
        setContentView(root);
        setSystemBars(false);

        clip = (ClipboardManager) getSystemService(CLIPBOARD_SERVICE);
        clip.addPrimaryClipChangedListener(this::onLocalClip);
        ui.post(barTick);
        if (peer == null) { status.setText("Ese equipo ya no está vinculado."); return; }
        Net.POOL.execute(this::connect);
    }

    private Button addKey(String t, Runnable r) { Button b = Ui.button(this, t, false); if (r != null) b.setOnClickListener(v -> r.run()); keys.addView(b, Ui.lp(this, -2, -2, 3, 0, 3, 0)); return b; }

    // ---- conexión ----
    private void setStatus(String s) { ui.post(() -> { status.setText(s); status.setVisibility(s.isEmpty() ? View.GONE : View.VISIBLE); }); }

    private static String line(InputStream in) throws IOException { StringBuilder sb = new StringBuilder(); for (int c; (c = in.read()) != -1; ) { if (c == '\n') return sb.toString().replace("\r", ""); if (sb.length() > 200) break; sb.append((char) c); } return ""; }

    private void connect() {
        try {
            // Un equipo de otra red (dirección https://, túnel de Cloudflare) se alcanza por WebSocket y con poco ancho de banda (DESK2); uno de la red local, por TCP directo.
            boolean web = peer.url.startsWith("https://");
            if (web) sock = WsSocket.open(peer.url, peer.token, "desktop", 15000); else { sock = new Socket(); sock.connect(new InetSocketAddress(peer.ip(), 5059), 5000); sock.setTcpNoDelay(true); }
            out = sock.getOutputStream(); InputStream in = new BufferedInputStream(sock.getInputStream(), 1 << 16);
            out.write((web ? "AUDIOLAN-DESK2\n" + peer.token + "\n" + Config.deviceName(this) + "\n1\n" : "AUDIOLAN-DESK1\n" + peer.token + "\n" + Config.deviceName(this) + "\n").getBytes(StandardCharsets.UTF_8)); out.flush();
            setStatus("Esperando a que acepten en " + peer.host + "…");
            sock.setSoTimeout(45000); String reply = line(in); sock.setSoTimeout(0);
            String[] p = reply.split(" ");
            if (p[0].equals("DESK-DENIED")) { setStatus(peer.host + " rechazó la solicitud."); return; }
            if (p[0].equals("DESK-BUSY")) { setStatus(peer.host + " ya está siendo controlado desde otro equipo."); return; }
            if (p[0].equals("DESK-NOSCREEN")) { setStatus(peer.host + " no tiene ninguna pantalla que capturar (Windows sin monitor necesita un adaptador «dummy HDMI»; en Linux hace falta una sesión Xorg)."); return; }
            if (!p[0].equals("DESK-OK") || p.length < 3) { setStatus("Ese equipo no respondió bien. ¿Tiene una versión con control de escritorio?"); return; }
            synchronized (frameLock) { back = Bitmap.createBitmap(Integer.parseInt(p[1]), Integer.parseInt(p[2]), Bitmap.Config.ARGB_8888); }
            live = true; setStatus("");
            ui.post(() -> { lastClip = readClip(); view.requestFocus(); showBar(); });
            byte[] hdr = new byte[5];
            while (!closed) {
                readFully(in, hdr, 5); ByteBuffer hb = ByteBuffer.wrap(hdr).order(ByteOrder.LITTLE_ENDIAN); int type = hdr[0], len = hb.getInt(1);
                if (len < 0 || len > 64_000_000) throw new IOException();
                byte[] data = new byte[len]; readFully(in, data, len);
                switch (type) {
                    case 8: { String t = new String(data, StandardCharsets.UTF_8); ui.post(() -> { notice.setText(t); notice.setVisibility(t.isEmpty() ? View.GONE : View.VISIBLE); }); break; }
                    case 3: { String t = new String(data, StandardCharsets.UTF_8); ui.post(() -> setClip(t)); break; }
                    case 4: { String t = new String(data, StandardCharsets.UTF_8); ui.post(() -> setMonitors(t)); break; }
                    case 1: draw(data, null); break;
                    case 2: draw(null, data); break;
                }
            }
        } catch (Exception e) { if (!closed) setStatus(live ? "Se perdió la conexión." : "No se pudo conectar con " + peer.host + (peer.url.startsWith("https://") ? ": " + e.getMessage() + ". Comprueba que el túnel esté activo en ese equipo y que tenga AudioLan 1.26 o posterior." : ". Comprueba que tenga una versión con control de escritorio y el puerto 5059 permitido.")); }
        finally { live = false; ui.post(() -> view.postInvalidate()); }
    }

    private static void readFully(InputStream in, byte[] b, int n) throws IOException { int got = 0; while (got < n) { int r = in.read(b, got, n - got); if (r < 0) throw new EOFException(); got += r; } }

    private void draw(byte[] full, byte[] tiles) {
        synchronized (frameLock) {
            if (back == null) return;
            if (full != null) {
                Bitmap img = BitmapFactory.decodeByteArray(full, 0, full.length); if (img == null) return;
                if (img.getWidth() != back.getWidth() || img.getHeight() != back.getHeight()) { back.recycle(); back = Bitmap.createBitmap(img.getWidth(), img.getHeight(), Bitmap.Config.ARGB_8888); }
                new Canvas(back).drawBitmap(img, 0, 0, null); img.recycle();
            } else if (tiles != null) {
                ByteBuffer bb = ByteBuffer.wrap(tiles).order(ByteOrder.LITTLE_ENDIAN); Canvas cv = new Canvas(back);
                int n = bb.getShort() & 0xFFFF;
                for (int i = 0; i < n; i++) {
                    int x = bb.getShort() & 0xFFFF, y = bb.getShort() & 0xFFFF, l = bb.getInt();
                    Bitmap t = BitmapFactory.decodeByteArray(tiles, bb.position(), l); bb.position(bb.position() + l);
                    if (t != null) { cv.drawBitmap(t, x, y, null); t.recycle(); }
                }
            }
        }
        view.postInvalidate();
    }

    // ---- envío ----
    private void send(byte[] pkt) { if (!live || out == null) return; Net.POOL.execute(() -> { try { synchronized (sendLock) { out.write(pkt); out.flush(); } } catch (IOException ignored) { } }); }
    private static byte[] pk(int n) { return new byte[n]; }
    private void move(int x, int y) { ByteBuffer b = ByteBuffer.allocate(5).order(ByteOrder.LITTLE_ENDIAN); b.put((byte) 1).putShort((short) x).putShort((short) y); send(b.array()); }
    private void button(int btn, boolean down) { send(new byte[]{2, (byte) btn, (byte) (down ? 1 : 0)}); }
    private void wheel(int delta) { ByteBuffer b = ByteBuffer.allocate(3).order(ByteOrder.LITTLE_ENDIAN); b.put((byte) 3).putShort((short) delta); send(b.array()); }
    private void key(boolean down, int vk, boolean ext) { ByteBuffer b = ByteBuffer.allocate(5).order(ByteOrder.LITTLE_ENDIAN); b.put((byte) 4).put((byte) (down ? 1 : 0)).putShort((short) vk).put((byte) (ext ? 1 : 0)); send(b.array()); }
    private static boolean isExt(int vk) { return vk == 0x2D || vk == 0x2E || vk == 0x24 || vk == 0x23 || vk == 0x21 || vk == 0x22 || (vk >= 0x25 && vk <= 0x28) || vk == 0x5B || vk == 0x5C; }

    // Pulsa y suelta una tecla, aplicando los modificadores «pegajosos» de la barra.
    private void tap(int vk) {
        if (stickyCtrl) key(true, 0xA2, false); if (stickyAlt) key(true, 0xA4, false); if (stickyShift) key(true, 0xA0, false);
        key(true, vk, isExt(vk)); key(false, vk, isExt(vk));
        if (stickyShift) key(false, 0xA0, false); if (stickyAlt) key(false, 0xA4, false); if (stickyCtrl) key(false, 0xA2, false);
    }

    // Texto escrito con el teclado del celular: letras y números como teclas; el resto (símbolos, ñ, tildes) por el portapapeles, para no depender de la distribución del teclado de la PC.
    void typeChar(char c) {
        if (c == '\n') { tap(0x0D); return; }
        if (c == ' ') { tap(0x20); return; }
        boolean letter = c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z', digit = c >= '0' && c <= '9';
        if (letter || digit) {
            boolean shift = Character.isUpperCase(c);
            if (shift && !stickyShift) key(true, 0xA0, false);
            tap(Character.toUpperCase(c));
            if (shift && !stickyShift) key(false, 0xA0, false);
            return;
        }
        String s = String.valueOf(c); byte[] t = s.getBytes(StandardCharsets.UTF_8);
        lastClip = s; ByteBuffer b = ByteBuffer.allocate(5 + t.length).order(ByteOrder.LITTLE_ENDIAN); b.put((byte) 5).putInt(t.length).put(t); send(b.array());
        key(true, 0xA2, false); key(true, 0x56, false); key(false, 0x56, false); key(false, 0xA2, false);
    }

    // ---- portapapeles ----
    private String readClip() { try { ClipData d = clip.getPrimaryClip(); if (d != null && d.getItemCount() > 0 && d.getItemAt(0).getText() != null) return d.getItemAt(0).getText().toString(); } catch (Exception ignored) { } return null; }
    private void onLocalClip() {
        if (!live) return; String t = readClip(); if (t == null || t.isEmpty() || t.equals(lastClip)) return;
        byte[] bytes = t.getBytes(StandardCharsets.UTF_8); if (bytes.length > 1_000_000) return; lastClip = t;
        ByteBuffer b = ByteBuffer.allocate(5 + bytes.length).order(ByteOrder.LITTLE_ENDIAN); b.put((byte) 5).putInt(bytes.length).put(bytes); send(b.array());
    }
    private void setClip(String t) { lastClip = t; try { clip.setPrimaryClip(ClipData.newPlainText("AudioLan", t)); } catch (Exception ignored) { } }

    // ---- monitores, teclado y pantalla completa ----
    private void setMonitors(String info) {
        String[] parts = info.split(";", 2); if (parts.length < 2) return;
        try { monCur = Integer.parseInt(parts[0].trim()); } catch (Exception ignored) { }
        mons.clear();
        for (String m : parts[1].split("\\|")) { String[] f = m.split(","); if (f.length >= 4) try { mons.add(new int[]{Integer.parseInt(f[0]), Integer.parseInt(f[1]), Integer.parseInt(f[2]), Integer.parseInt(f[3])}); } catch (Exception ignored) { } }
        monBtn.setVisibility(mons.size() > 1 ? View.VISIBLE : View.GONE); monBtn.setText(monCur >= mons.size() ? "Todos ▾" : "Monitor " + (monCur + 1) + " ▾");
    }

    private void monitorMenu() {
        send(new byte[]{7}); PopupMenu m = new PopupMenu(this, monBtn);
        for (int i = 0; i < mons.size(); i++) m.getMenu().add(0, i, i, "Monitor " + (i + 1) + " · " + mons.get(i)[2] + "×" + mons.get(i)[3] + (i == 0 ? " · principal" : ""));
        m.getMenu().add(0, mons.size(), mons.size(), "Todos los monitores juntos");
        m.setOnMenuItemClickListener(it -> { int idx = it.getItemId(); if (idx != monCur) { monCur = idx; send(new byte[]{6, (byte) idx}); monBtn.setText(idx >= mons.size() ? "Todos ▾" : "Monitor " + (idx + 1) + " ▾"); } return true; });
        m.show();
    }

    private void toggleKeyboard() {
        InputMethodManager imm = (InputMethodManager) getSystemService(Context.INPUT_METHOD_SERVICE);
        boolean show = keys.getVisibility() != View.VISIBLE; keys.setVisibility(show ? View.VISIBLE : View.GONE); ((View) keys.getParent()).setVisibility(show ? View.VISIBLE : View.GONE);
        view.requestFocus(); if (show) imm.showSoftInput(view, 0); else imm.hideSoftInputFromWindow(view.getWindowToken(), 0);
    }

    private void setSystemBars(boolean visible) {
        WindowInsetsController c = getWindow().getInsetsController(); if (c == null) return;
        if (visible) c.show(WindowInsets.Type.systemBars()); else { c.hide(WindowInsets.Type.systemBars()); c.setSystemBarsBehavior(WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE); }
    }

    private void toggleFull() {
        full = !full; setRequestedOrientation(full ? android.content.pm.ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE : android.content.pm.ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED);
        showBar();
    }

    void showBar() { bar.setVisibility(View.VISIBLE); barShown = System.currentTimeMillis(); }
    private final Runnable barTick = new Runnable() { @Override public void run() { if (bar.getVisibility() == View.VISIBLE && System.currentTimeMillis() - barShown > 3500) bar.setVisibility(View.GONE); ui.postDelayed(this, 500); } };

    @Override public void onWindowFocusChanged(boolean f) { super.onWindowFocusChanged(f); if (f) setSystemBars(false); else releaseAll(); }
    private void releaseAll() { for (int h : new HashSet<>(held)) key(false, h & 0xFFFF, (h & 0x10000) != 0); held.clear(); view.releaseButtons(); }

    @Override protected void onDestroy() {
        closed = true; try { releaseAll(); } catch (Exception ignored) { } live = false;
        try { if (sock != null) sock.close(); } catch (IOException ignored) { }
        ui.removeCallbacksAndMessages(null); synchronized (frameLock) { if (back != null) { back.recycle(); back = null; } } super.onDestroy();
    }

    // Teclado físico.
    @Override public boolean onKeyDown(int code, KeyEvent e) {
        if (code == KeyEvent.KEYCODE_BACK) return super.onKeyDown(code, e);
        int vk = vkFor(code);
        if (vk != 0) { held.add(vk | (isExt(vk) ? 0x10000 : 0)); key(true, vk, isExt(vk)); return true; }
        int u = e.getUnicodeChar(); if (u > 0 && !e.isCtrlPressed()) { typeChar((char) u); return true; }
        return super.onKeyDown(code, e);
    }
    @Override public boolean onKeyUp(int code, KeyEvent e) {
        if (code == KeyEvent.KEYCODE_BACK) return super.onKeyUp(code, e);
        int vk = vkFor(code); if (vk != 0) { held.remove(vk | (isExt(vk) ? 0x10000 : 0)); key(false, vk, isExt(vk)); return true; }
        return super.onKeyUp(code, e);
    }

    static int vkFor(int k) {
        if (k >= KeyEvent.KEYCODE_A && k <= KeyEvent.KEYCODE_Z) return 'A' + (k - KeyEvent.KEYCODE_A);
        if (k >= KeyEvent.KEYCODE_0 && k <= KeyEvent.KEYCODE_9) return '0' + (k - KeyEvent.KEYCODE_0);
        if (k >= KeyEvent.KEYCODE_F1 && k <= KeyEvent.KEYCODE_F12) return 0x70 + (k - KeyEvent.KEYCODE_F1);
        switch (k) {
            case KeyEvent.KEYCODE_ENTER: return 0x0D; case KeyEvent.KEYCODE_DEL: return 0x08; case KeyEvent.KEYCODE_FORWARD_DEL: return 0x2E; case KeyEvent.KEYCODE_TAB: return 0x09;
            case KeyEvent.KEYCODE_ESCAPE: return 0x1B; case KeyEvent.KEYCODE_SPACE: return 0x20; case KeyEvent.KEYCODE_DPAD_LEFT: return 0x25; case KeyEvent.KEYCODE_DPAD_UP: return 0x26;
            case KeyEvent.KEYCODE_DPAD_RIGHT: return 0x27; case KeyEvent.KEYCODE_DPAD_DOWN: return 0x28; case KeyEvent.KEYCODE_MOVE_HOME: return 0x24; case KeyEvent.KEYCODE_MOVE_END: return 0x23;
            case KeyEvent.KEYCODE_PAGE_UP: return 0x21; case KeyEvent.KEYCODE_PAGE_DOWN: return 0x22; case KeyEvent.KEYCODE_SHIFT_LEFT: return 0xA0; case KeyEvent.KEYCODE_SHIFT_RIGHT: return 0xA1;
            case KeyEvent.KEYCODE_CTRL_LEFT: return 0xA2; case KeyEvent.KEYCODE_CTRL_RIGHT: return 0xA3; case KeyEvent.KEYCODE_ALT_LEFT: return 0xA4; case KeyEvent.KEYCODE_ALT_RIGHT: return 0xA5;
            case KeyEvent.KEYCODE_META_LEFT: return 0x5B; case KeyEvent.KEYCODE_META_RIGHT: return 0x5C; case KeyEvent.KEYCODE_INSERT: return 0x2D; default: return 0;
        }
    }

    // ---- vista del escritorio remoto y gestos ----
    final class RemoteView extends View {
        private final Paint paint = new Paint(Paint.FILTER_BITMAP_FLAG); private final RectF dst = new RectF();
        private float sx, sy, lastY; private long downAt; private boolean dragging, consumed, twoFingers; private int leftDown; private float scrollAcc;
        private final int slop = ViewConfiguration.get(getContext()).getScaledTouchSlop();
        private final Runnable longPress = () -> { if (!dragging && live) { consumed = true; mouse(sx, sy, true); button(1, true); button(1, false); } };

        RemoteView(Context c) { super(c); setFocusable(true); setFocusableInTouchMode(true); }

        private boolean rect() {
            Bitmap b = back; if (b == null) return false;
            float k = Math.min((float) getWidth() / b.getWidth(), (float) getHeight() / b.getHeight()), w = b.getWidth() * k, h = b.getHeight() * k;
            dst.set((getWidth() - w) / 2, (getHeight() - h) / 2, (getWidth() + w) / 2, (getHeight() + h) / 2); return true;
        }

        @Override protected void onDraw(Canvas c) { c.drawColor(Color.BLACK); if (!live) return; synchronized (frameLock) { if (back != null && rect()) c.drawBitmap(back, null, dst, paint); } }

        private void mouse(float x, float y, boolean moveOnly) {
            if (!rect()) return;
            int nx = (int) Math.max(0, Math.min(65535, (x - dst.left) * 65535 / Math.max(1, dst.width()))), ny = (int) Math.max(0, Math.min(65535, (y - dst.top) * 65535 / Math.max(1, dst.height())));
            move(nx, ny);
        }

        void releaseButtons() { if (dragging) { button(0, false); dragging = false; } removeCallbacks(longPress); }

        @Override public boolean onTouchEvent(MotionEvent e) {
            if (!live) return true;
            if (e.getY() < Ui.dp(getContext(), 24)) showBar();
            switch (e.getActionMasked()) {
                case MotionEvent.ACTION_DOWN: sx = e.getX(); sy = e.getY(); downAt = e.getEventTime(); dragging = false; consumed = false; twoFingers = false; postDelayed(longPress, 550); break;
                case MotionEvent.ACTION_POINTER_DOWN:
                    removeCallbacks(longPress); if (dragging) { button(0, false); dragging = false; } twoFingers = true; consumed = true; lastY = (e.getY(0) + e.getY(1)) / 2; scrollAcc = 0;
                    if (e.getPointerCount() == 3) toggleFull();      // tres dedos: pantalla completa
                    break;
                case MotionEvent.ACTION_MOVE:
                    if (e.getPointerCount() >= 2) {
                        float y = (e.getY(0) + e.getY(1)) / 2; scrollAcc += y - lastY; lastY = y;
                        float step = Ui.dp(getContext(), 28);
                        while (scrollAcc > step) { wheel(120); scrollAcc -= step; } while (scrollAcc < -step) { wheel(-120); scrollAcc += step; }
                    } else if (!consumed) {
                        if (!dragging && Math.hypot(e.getX() - sx, e.getY() - sy) > slop) { removeCallbacks(longPress); dragging = true; mouse(sx, sy, true); button(0, true); }
                        if (dragging) mouse(e.getX(), e.getY(), true);
                    }
                    break;
                case MotionEvent.ACTION_UP:
                    removeCallbacks(longPress);
                    if (dragging) { mouse(e.getX(), e.getY(), true); button(0, false); dragging = false; }
                    else if (!consumed && !twoFingers) { mouse(e.getX(), e.getY(), true); button(0, true); button(0, false); }
                    break;
                case MotionEvent.ACTION_CANCEL: removeCallbacks(longPress); if (dragging) { button(0, false); dragging = false; } break;
            }
            return true;
        }

        // Ratón físico conectado al celular.
        @Override public boolean onGenericMotionEvent(MotionEvent e) {
            if (!live) return false;
            if (e.getAction() == MotionEvent.ACTION_SCROLL) { wheel((int) (e.getAxisValue(MotionEvent.AXIS_VSCROLL) * 120)); return true; }
            if (e.getAction() == MotionEvent.ACTION_HOVER_MOVE) { mouse(e.getX(), e.getY(), true); return true; }
            return false;
        }

        // ---- teclado en pantalla ----
        @Override public boolean onCheckIsTextEditor() { return true; }

        @Override public InputConnection onCreateInputConnection(EditorInfo ei) {
            ei.inputType = InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS | InputType.TYPE_TEXT_VARIATION_VISIBLE_PASSWORD; ei.imeOptions = EditorInfo.IME_FLAG_NO_FULLSCREEN | EditorInfo.IME_ACTION_NONE;
            return new BaseInputConnection(this, false) {
                private String composing = "";
                @Override public boolean commitText(CharSequence t, int pos) { for (int i = 0; i < composing.length(); i++) tap(0x08); composing = ""; for (int i = 0; i < t.length(); i++) typeChar(t.charAt(i)); return true; }
                @Override public boolean setComposingText(CharSequence t, int pos) { for (int i = 0; i < composing.length(); i++) tap(0x08); composing = t.toString(); for (int i = 0; i < t.length(); i++) typeChar(t.charAt(i)); return true; }
                @Override public boolean finishComposingText() { composing = ""; return true; }
                @Override public boolean deleteSurroundingText(int before, int after) { for (int i = 0; i < Math.max(1, before); i++) tap(0x08); composing = ""; return true; }
                @Override public boolean sendKeyEvent(KeyEvent ev) {
                    int vk = vkFor(ev.getKeyCode());
                    if (vk != 0) { if (ev.getAction() == KeyEvent.ACTION_DOWN) tap(vk); return true; }
                    if (ev.getAction() == KeyEvent.ACTION_DOWN && ev.getUnicodeChar() > 0) typeChar((char) ev.getUnicodeChar());
                    return true;
                }
            };
        }
    }
}
