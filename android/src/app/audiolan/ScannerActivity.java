package app.audiolan;

import android.Manifest;
import android.app.Activity;
import android.content.Intent;
import android.content.pm.ActivityInfo;
import android.content.pm.PackageManager;
import android.graphics.*;
import android.hardware.camera2.*;
import android.hardware.camera2.params.StreamConfigurationMap;
import android.media.Image;
import android.media.ImageReader;
import android.os.Bundle;
import android.os.Handler;
import android.os.HandlerThread;
import android.util.Size;
import android.view.*;
import android.widget.*;
import com.google.zxing.*;
import com.google.zxing.common.HybridBinarizer;
import java.nio.ByteBuffer;
import java.util.Arrays;
import java.util.Collections;
import java.util.EnumMap;
import java.util.Map;

// Lector de QR: abre la cámara trasera y devuelve el enlace de vinculación (audiolan://pair?...) a quien lo llamó.
public class ScannerActivity extends Activity implements SurfaceHolder.Callback {
    private SurfaceView sv; private FrameLayout root; private TextView hint;
    private CameraDevice cam; private CameraCaptureSession session; private ImageReader reader; private HandlerThread thread; private Handler bg;
    private volatile boolean finished; private boolean surfaceReady, permitted; private long lastTry, lastWarn; private Size size;
    private final MultiFormatReader decoder = new MultiFormatReader();

    @Override protected void onCreate(Bundle b) {
        super.onCreate(b);
        setRequestedOrientation(ActivityInfo.SCREEN_ORIENTATION_PORTRAIT);
        Map<DecodeHintType, Object> hints = new EnumMap<>(DecodeHintType.class);
        hints.put(DecodeHintType.POSSIBLE_FORMATS, Collections.singletonList(BarcodeFormat.QR_CODE)); hints.put(DecodeHintType.TRY_HARDER, Boolean.TRUE); decoder.setHints(hints);
        root = new FrameLayout(this); root.setBackgroundColor(Color.BLACK);
        sv = new SurfaceView(this); root.addView(sv, new FrameLayout.LayoutParams(-1, -1)); sv.getHolder().addCallback(this);
        root.addView(new Frame(this), new FrameLayout.LayoutParams(-1, -1));
        hint = Ui.text(this, "Apunta la cámara al código QR que muestra AudioLan en la PC", 15, Ui.TEXT, true); hint.setGravity(Gravity.CENTER); hint.setShadowLayer(8, 0, 0, Color.BLACK);
        FrameLayout.LayoutParams hp = new FrameLayout.LayoutParams(-1, -2, Gravity.TOP); hp.setMargins(Ui.dp(this, 28), Ui.dp(this, 96), Ui.dp(this, 28), 0); root.addView(hint, hp);
        Button close = Ui.button(this, "Cancelar", false); close.setOnClickListener(v -> finish());
        FrameLayout.LayoutParams cp = new FrameLayout.LayoutParams(Ui.dp(this, 200), -2, Gravity.BOTTOM | Gravity.CENTER_HORIZONTAL); cp.bottomMargin = Ui.dp(this, 56); root.addView(close, cp);
        setContentView(root);
        if (checkSelfPermission(Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED) permitted = true; else requestPermissions(new String[]{Manifest.permission.CAMERA}, 1);
    }

    @Override public void onRequestPermissionsResult(int code, String[] perms, int[] res) {
        permitted = res.length > 0 && res[0] == PackageManager.PERMISSION_GRANTED;
        if (!permitted) { hint.setText("Sin el permiso de la cámara no se puede escanear. Actívalo en Ajustes de Android > Apps > AudioLan, o vincula con la dirección y el token."); return; }
        open();
    }

    // Marco cuadrado de ayuda en el centro.
    static final class Frame extends View {
        private final Paint p = new Paint(Paint.ANTI_ALIAS_FLAG);
        Frame(Activity a) { super(a); p.setStyle(Paint.Style.STROKE); p.setStrokeWidth(Ui.dp(a, 4)); p.setColor(Ui.ACCENT); p.setStrokeCap(Paint.Cap.ROUND); }
        @Override protected void onDraw(Canvas c) {
            float s = Math.min(getWidth(), getHeight()) * 0.66f, l = (getWidth() - s) / 2, t = (getHeight() - s) / 2 - s * 0.05f, r = l + s, bt = t + s, k = s * 0.14f;
            c.drawLine(l, t + k, l, t, p); c.drawLine(l, t, l + k, t, p); c.drawLine(r - k, t, r, t, p); c.drawLine(r, t, r, t + k, p);
            c.drawLine(l, bt - k, l, bt, p); c.drawLine(l, bt, l + k, bt, p); c.drawLine(r - k, bt, r, bt, p); c.drawLine(r, bt, r, bt - k, p);
        }
    }

    @Override public void surfaceCreated(SurfaceHolder h) { surfaceReady = true; open(); }
    @Override public void surfaceChanged(SurfaceHolder h, int f, int w, int hh) { }
    @Override public void surfaceDestroyed(SurfaceHolder h) { surfaceReady = false; closeCamera(); }

    private void open() {
        if (!permitted || !surfaceReady || cam != null || finished) return;
        try {
            CameraManager m = (CameraManager) getSystemService(CAMERA_SERVICE); String id = null;
            for (String s : m.getCameraIdList()) { Integer f = m.getCameraCharacteristics(s).get(CameraCharacteristics.LENS_FACING); if (f != null && f == CameraCharacteristics.LENS_FACING_BACK) { id = s; break; } }
            if (id == null && m.getCameraIdList().length > 0) id = m.getCameraIdList()[0];
            if (id == null) { hint.setText("Este dispositivo no tiene cámara. Vincula con la dirección y el token."); return; }
            StreamConfigurationMap map = m.getCameraCharacteristics(id).get(CameraCharacteristics.SCALER_STREAM_CONFIGURATION_MAP);
            size = pick(map.getOutputSizes(ImageFormat.YUV_420_888), map.getOutputSizes(SurfaceHolder.class));
            // La cámara entrega la imagen girada para que se vea derecha en vertical: la vista tiene la proporción invertida y se recorta al llenar la pantalla.
            int vw = root.getWidth(), vh = root.getHeight(); float ar = (float) size.getHeight() / size.getWidth(); int w = vw, h = Math.round(vw / ar); if (h < vh) { h = vh; w = Math.round(vh * ar); }
            FrameLayout.LayoutParams lp = new FrameLayout.LayoutParams(w, h, Gravity.CENTER); sv.setLayoutParams(lp); sv.getHolder().setFixedSize(size.getWidth(), size.getHeight());
            thread = new HandlerThread("scan"); thread.start(); bg = new Handler(thread.getLooper());
            reader = ImageReader.newInstance(size.getWidth(), size.getHeight(), ImageFormat.YUV_420_888, 2); reader.setOnImageAvailableListener(this::onImage, bg);
            m.openCamera(id, new CameraDevice.StateCallback() {
                @Override public void onOpened(CameraDevice c) { cam = c; start(c); }
                @Override public void onDisconnected(CameraDevice c) { c.close(); cam = null; }
                @Override public void onError(CameraDevice c, int e) { c.close(); cam = null; runOnUiThread(() -> hint.setText("No se pudo abrir la cámara. Vincula con la dirección y el token.")); }
            }, bg);
        } catch (SecurityException | CameraAccessException e) { hint.setText("No se pudo abrir la cámara. Vincula con la dirección y el token."); }
    }

    // Tamaño YUV de unos 1280×720 que también acepte la vista previa.
    private static Size pick(Size[] yuv, Size[] prev) {
        Size best = null;
        for (Size s : yuv) {
            if (s.getWidth() > 1920 || s.getWidth() < 640 || Math.abs((double) s.getWidth() / s.getHeight() - 16.0 / 9) > 0.3 && Math.abs((double) s.getWidth() / s.getHeight() - 4.0 / 3) > 0.1) continue;
            boolean ok = false; for (Size p : prev) if (p.equals(s)) { ok = true; break; }
            if (!ok) continue; if (best == null || Math.abs(s.getWidth() - 1280) < Math.abs(best.getWidth() - 1280)) best = s;
        }
        return best != null ? best : yuv[0];
    }

    private void start(CameraDevice c) {
        try {
            Surface a = sv.getHolder().getSurface(), b = reader.getSurface();
            CaptureRequest.Builder rb = c.createCaptureRequest(CameraDevice.TEMPLATE_PREVIEW); rb.addTarget(a); rb.addTarget(b);
            rb.set(CaptureRequest.CONTROL_AF_MODE, CaptureRequest.CONTROL_AF_MODE_CONTINUOUS_PICTURE);
            c.createCaptureSession(Arrays.asList(a, b), new CameraCaptureSession.StateCallback() {
                @Override public void onConfigured(CameraCaptureSession s) { session = s; try { s.setRepeatingRequest(rb.build(), null, bg); } catch (Exception ignored) { } }
                @Override public void onConfigureFailed(CameraCaptureSession s) { runOnUiThread(() -> hint.setText("No se pudo iniciar la cámara.")); }
            }, bg);
        } catch (Exception e) { runOnUiThread(() -> hint.setText("No se pudo iniciar la cámara.")); }
    }

    // Se analiza un fotograma cada ~200 ms usando solo la capa de brillo (Y).
    private void onImage(ImageReader r) {
        Image img = r.acquireLatestImage(); if (img == null) return;
        try {
            long now = System.currentTimeMillis(); if (finished || now - lastTry < 200) return; lastTry = now;
            int w = img.getWidth(), h = img.getHeight(); Image.Plane pl = img.getPlanes()[0]; ByteBuffer buf = pl.getBuffer(); int rs = pl.getRowStride();
            byte[] y = new byte[w * h]; for (int row = 0; row < h; row++) { buf.position(row * rs); buf.get(y, row * w, w); }
            Result res = null;
            try { res = decoder.decodeWithState(new BinaryBitmap(new HybridBinarizer(new PlanarYUVLuminanceSource(y, w, h, 0, 0, w, h, false)))); } catch (NotFoundException ignored) { } finally { decoder.reset(); }
            if (res == null) return;
            String text = res.getText();
            if (Pairing.parse(text) != null) { finished = true; runOnUiThread(() -> { setResult(RESULT_OK, new Intent().putExtra("link", text)); finish(); }); }
            else if (now - lastWarn > 3000) { lastWarn = now; runOnUiThread(() -> Ui.toast(this, "Ese código no es de AudioLan. Usa el QR de «Vincular un celular» en la PC.")); }
        } finally { img.close(); }
    }

    private void closeCamera() {
        try { if (session != null) session.close(); } catch (Exception ignored) { } session = null;
        try { if (cam != null) cam.close(); } catch (Exception ignored) { } cam = null;
        try { if (reader != null) reader.close(); } catch (Exception ignored) { } reader = null;
        if (thread != null) { thread.quitSafely(); thread = null; }
    }

    @Override protected void onDestroy() { finished = true; closeCamera(); super.onDestroy(); }
}
