package app.audiolan;

import android.annotation.SuppressLint;
import android.bluetooth.BluetoothAdapter;
import android.bluetooth.BluetoothServerSocket;
import android.bluetooth.BluetoothSocket;
import android.content.Context;
import android.content.pm.PackageManager;
import android.os.Build;
import java.io.*;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.util.List;
import java.util.UUID;
import java.util.concurrent.CopyOnWriteArrayList;

// Túnel TCP sobre Bluetooth (RFCOMM), el mismo que usan las PCs con Windows: el control (5055) y el audio (5058) de este celular
// se publican como servicios Bluetooth con UUID propio, y cada conexión se enlaza con el puerto local. El protocolo y el token no
// cambian. Se exige un enlace emparejado y cifrado: hay que emparejar antes el celular con la PC en los ajustes de Bluetooth.
final class BtBridge {
    static final UUID CONTROL = UUID.fromString("6f1f5a10-7a0c-4c1e-9d3a-a0d10a1a0001");
    static final UUID AUDIO = UUID.fromString("6f1f5a10-7a0c-4c1e-9d3a-a0d10a1a0002");

    private final Context ctx;
    private volatile boolean stop;
    private final List<BluetoothServerSocket> servers = new CopyOnWriteArrayList<>();

    BtBridge(Context c) { ctx = c.getApplicationContext(); }

    static boolean allowed(Context c) {
        return Build.VERSION.SDK_INT < 31 || c.checkSelfPermission(android.Manifest.permission.BLUETOOTH_CONNECT) == PackageManager.PERMISSION_GRANTED;
    }

    void start() {
        serve("AudioLan control", CONTROL, Config.HTTP_PORT);
        serve("AudioLan audio", AUDIO, Config.AUDIO_PORT);
    }

    void stop() {
        stop = true;
        for (BluetoothServerSocket s : servers) { try { s.close(); } catch (IOException ignored) { } }
        servers.clear();
    }

    @SuppressLint("MissingPermission")
    private void serve(String name, UUID uuid, int port) {
        Thread t = new Thread(() -> {
            while (!stop) {
                BluetoothServerSocket ss = null;
                try {
                    BluetoothAdapter ad = BluetoothAdapter.getDefaultAdapter();
                    if (ad != null && ad.isEnabled() && allowed(ctx)) {
                        ss = ad.listenUsingRfcommWithServiceRecord(name, uuid);
                        servers.add(ss);
                        while (!stop) {
                            BluetoothSocket s = ss.accept();
                            Thread b = new Thread(() -> bridge(s, port), "bt-bridge"); b.setDaemon(true); b.start();
                        }
                    }
                } catch (Exception ignored) {
                } finally {
                    if (ss != null) { servers.remove(ss); try { ss.close(); } catch (IOException ignored) { } }
                }
                try { Thread.sleep(8000); } catch (InterruptedException e) { return; }      // sin Bluetooth o sin permiso: se reintenta
            }
        }, "bt-" + port);
        t.setDaemon(true); t.start();
    }

    private static void bridge(BluetoothSocket bt, int port) {
        Socket tcp = new Socket();
        try {
            if (port == Config.AUDIO_PORT) tcp.setReceiveBufferSize(8192);        // audio: sin colas largas entre el emisor y el enlace Bluetooth
            tcp.connect(new InetSocketAddress("127.0.0.1", port), 3000); tcp.setTcpNoDelay(true);
            Thread up = copy(bt.getInputStream(), tcp.getOutputStream(), bt, tcp);
            Thread down = copy(tcp.getInputStream(), bt.getOutputStream(), bt, tcp);
            up.join(); down.join();
        } catch (Exception ignored) {
        } finally { close(bt, tcp); }
    }

    private static Thread copy(InputStream in, OutputStream out, BluetoothSocket bt, Socket tcp) {
        Thread t = new Thread(() -> {
            byte[] buf = new byte[8192];
            try { for (int n; (n = in.read(buf)) > 0; ) { out.write(buf, 0, n); out.flush(); } } catch (IOException ignored) { }
            close(bt, tcp);
        }, "bt-copy");
        t.setDaemon(true); t.start(); return t;
    }

    private static void close(BluetoothSocket bt, Socket tcp) {
        try { bt.close(); } catch (IOException ignored) { }
        try { tcp.close(); } catch (IOException ignored) { }
    }
}
