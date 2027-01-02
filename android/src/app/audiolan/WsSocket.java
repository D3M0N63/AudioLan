package app.audiolan;

import java.io.ByteArrayOutputStream;
import java.io.EOFException;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.Socket;
import java.net.URI;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.SecureRandom;
import java.util.Base64;
import javax.net.ssl.SSLSocket;
import javax.net.ssl.SSLSocketFactory;

// Un «Socket» cuyos bytes viajan dentro de un WebSocket sobre TLS (RFC 6455): así el audio y el escritorio de un equipo de otra red
// pasan por un túnel HTTPS (Cloudflare Tunnel), que no deja pasar TCP crudo. El servidor (/tunnel/audio, /tunnel/desktop) los une al puerto local.
final class WsSocket extends Socket {
    private static final SecureRandom RND = new SecureRandom();
    private SSLSocket ssl; private Socket under; private InputStream rawIn; private OutputStream rawOut;
    private final Object writeLock = new Object();
    private final In in = new In(); private final Out out = new Out();

    // base: dirección pública del equipo (https://…); svc: "audio" o "desktop".
    static WsSocket open(String base, String token, String svc, int timeoutMs) throws IOException {
        WsSocket w = new WsSocket();
        try { w.connectWs(base, token, svc, timeoutMs); } catch (IOException | RuntimeException e) { w.closeQuietly(); throw e instanceof IOException ? (IOException) e : new IOException(e); }
        return w;
    }

    private void connectWs(String base, String token, String svc, int timeoutMs) throws IOException {
        URI u = URI.create(base.replaceAll("/+$", ""));
        String host = u.getHost(); boolean local = "127.0.0.1".equals(host);          // solo para pruebas en la misma máquina: sin TLS
        if (host == null || !("https".equalsIgnoreCase(u.getScheme()) || (local && "http".equalsIgnoreCase(u.getScheme())))) throw new IOException("Dirección no válida: hace falta https://");
        boolean tls = "https".equalsIgnoreCase(u.getScheme()); int port = u.getPort() > 0 ? u.getPort() : 443;
        Socket plain = new Socket(); plain.setReceiveBufferSize(65536);          // sin una cola grande de imagen atrasada en el celular
        plain.connect(new java.net.InetSocketAddress(host, port), timeoutMs); plain.setTcpNoDelay(true);
        if (tls) {
            ssl = (SSLSocket) ((SSLSocketFactory) SSLSocketFactory.getDefault()).createSocket(plain, host, port, true);
            // SSLSocket no comprueba por sí solo que el certificado sea del equipo al que se llama: se pide la verificación del nombre (HTTPS) en el propio saludo TLS.
            javax.net.ssl.SSLParameters sp = ssl.getSSLParameters(); sp.setEndpointIdentificationAlgorithm("HTTPS"); ssl.setSSLParameters(sp);
            ssl.setSoTimeout(timeoutMs); ssl.startHandshake();
            rawIn = ssl.getInputStream(); rawOut = ssl.getOutputStream();
        } else { under = plain; plain.setSoTimeout(timeoutMs); rawIn = plain.getInputStream(); rawOut = plain.getOutputStream(); }

        byte[] k = new byte[16]; RND.nextBytes(k); String key = Base64.getEncoder().encodeToString(k);
        String req = "GET " + (u.getPath() == null ? "" : u.getPath().replaceAll("/+$", "")) + "/tunnel/" + svc + " HTTP/1.1\r\nHost: " + host + "\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n"
                + "Sec-WebSocket-Key: " + key + "\r\nSec-WebSocket-Version: 13\r\nX-Token: " + token + "\r\nUser-Agent: AudioLan-Android\r\n\r\n";
        rawOut.write(req.getBytes(StandardCharsets.UTF_8)); rawOut.flush();

        String status = readLine(); if (status == null || !status.startsWith("HTTP/1.1 101")) throw new IOException(status != null && status.contains("401") ? "Token incorrecto (401)" : "El túnel no aceptó la conexión: " + status);
        String accept = null;
        for (String l; (l = readLine()) != null && !l.isEmpty(); ) if (l.toLowerCase().startsWith("sec-websocket-accept:")) accept = l.substring(l.indexOf(':') + 1).trim();
        try {
            String want = Base64.getEncoder().encodeToString(MessageDigest.getInstance("SHA-1").digest((key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11").getBytes(StandardCharsets.US_ASCII)));
            if (!want.equals(accept)) throw new IOException("Respuesta de WebSocket no válida");
        } catch (java.security.NoSuchAlgorithmException e) { throw new IOException(e); }
        (ssl != null ? (Socket) ssl : under).setSoTimeout(0);
    }

    private String readLine() throws IOException {
        StringBuilder sb = new StringBuilder();
        for (int c; (c = rawIn.read()) != -1; ) { if (c == '\n') return sb.toString().replace("\r", ""); if (sb.length() > 4000) throw new IOException("Cabecera demasiado larga"); sb.append((char) c); }
        return null;
    }

    private void writeFrame(int opcode, byte[] data, int off, int len) throws IOException {
        byte[] mask = new byte[4]; RND.nextBytes(mask);
        ByteArrayOutputStream f = new ByteArrayOutputStream(len + 14);
        f.write(0x80 | opcode);
        if (len < 126) f.write(0x80 | len);
        else if (len < 65536) { f.write(0x80 | 126); f.write(len >> 8); f.write(len); }
        else { f.write(0x80 | 127); for (int s = 56; s >= 0; s -= 8) f.write((int) (((long) len) >> s)); }
        f.write(mask, 0, 4);
        byte[] m = new byte[len]; for (int i = 0; i < len; i++) m[i] = (byte) (data[off + i] ^ mask[i & 3]);
        f.write(m, 0, len);
        synchronized (writeLock) { rawOut.write(f.toByteArray()); rawOut.flush(); }
    }

    private final class In extends InputStream {
        private byte[] cur = new byte[0]; private int pos;
        @Override public int read() throws IOException { byte[] b = new byte[1]; int n = read(b, 0, 1); return n < 0 ? -1 : b[0] & 0xFF; }
        @Override public int read(byte[] b, int off, int len) throws IOException {
            if (len == 0) return 0;
            while (pos >= cur.length) { if (!nextMessage()) return -1; }
            int n = Math.min(len, cur.length - pos); System.arraycopy(cur, pos, b, off, n); pos += n; return n;
        }
        // Lee tramas hasta tener datos; responde a los ping del servidor y termina con el cierre.
        private boolean nextMessage() throws IOException {
            while (true) {
                int b0 = rawIn.read(), b1 = rawIn.read(); if (b0 < 0 || b1 < 0) return false;
                int op = b0 & 0x0F; long len = b1 & 0x7F; boolean masked = (b1 & 0x80) != 0;
                if (len == 126) len = ((long) rd() << 8) | rd(); else if (len == 127) { len = 0; for (int i = 0; i < 8; i++) len = (len << 8) | rd(); }
                if (len < 0 || len > 64_000_000) throw new IOException("Trama no válida");
                byte[] mk = new byte[4]; if (masked) for (int i = 0; i < 4; i++) mk[i] = (byte) rd();
                byte[] d = new byte[(int) len]; int got = 0; while (got < len) { int r = rawIn.read(d, got, (int) len - got); if (r < 0) throw new EOFException(); got += r; }
                if (masked) for (int i = 0; i < d.length; i++) d[i] ^= mk[i & 3];
                if (op == 8) return false;
                if (op == 9) { writeFrame(10, d, 0, d.length); continue; }
                if (op == 10) continue;
                if (d.length == 0) continue;
                cur = d; pos = 0; return true;                       // binario (2), texto (1) o continuación (0): el contenido son bytes del flujo
            }
        }
        private int rd() throws IOException { int c = rawIn.read(); if (c < 0) throw new EOFException(); return c; }
    }

    private final class Out extends OutputStream {
        @Override public void write(int b) throws IOException { write(new byte[]{(byte) b}, 0, 1); }
        @Override public void write(byte[] b, int off, int len) throws IOException { for (int o = 0; o < len; o += 16384) writeFrame(2, b, off + o, Math.min(16384, len - o)); }
        @Override public void flush() { }
    }

    @Override public InputStream getInputStream() { return in; }
    @Override public OutputStream getOutputStream() { return out; }
    @Override public void setSoTimeout(int t) throws java.net.SocketException { if (ssl != null) ssl.setSoTimeout(t); else if (under != null) under.setSoTimeout(t); }
    @Override public void setTcpNoDelay(boolean on) { }
    @Override public synchronized void close() throws IOException { closeQuietly(); }
    private void closeQuietly() {
        try { if (rawOut != null) writeFrame(8, new byte[]{0x03, (byte) 0xE8}, 0, 2); } catch (Exception ignored) { }
        try { if (ssl != null) ssl.close(); } catch (IOException ignored) { }
        try { if (under != null) under.close(); } catch (IOException ignored) { }
        try { super.close(); } catch (IOException ignored) { }
    }
}
