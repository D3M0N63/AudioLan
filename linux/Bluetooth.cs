using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Tmds.DBus;

namespace AudioLan;

public record BtDevice(string Name, string Address);       // Address: dirección Bluetooth en hexadecimal (12 dígitos)

// Túnel TCP sobre Bluetooth (RFCOMM), compatible con el de Windows y Android: los mismos UUID y el mismo protocolo encima.
//  · Servidor: se registra un perfil en BlueZ (D-Bus) por servicio (control, audio y escritorio). BlueZ publica el registro SDP y nos
//    entrega cada conexión entrante como un descriptor de archivo, que se enlaza con el puerto TCP local.
//  · Cliente: por cada PC vinculada por Bluetooth hay un puerto local (127.0.0.1:N). Cada conexión a ese puerto busca el canal RFCOMM
//    del servicio con una consulta SDP, abre el socket RFCOMM (enlace emparejado y cifrado) y reenvía los datos.
// Hay que emparejar antes los equipos (bluetoothctl o los ajustes de Bluetooth del escritorio).
public static class BtTunnel
{
    public static readonly Guid ControlUuid = new("6f1f5a10-7a0c-4c1e-9d3a-a0d10a1a0001");
    public static readonly Guid AudioUuid = new("6f1f5a10-7a0c-4c1e-9d3a-a0d10a1a0002");
    public static readonly Guid DesktopUuid = new("6f1f5a10-7a0c-4c1e-9d3a-a0d10a1a0003");

    public static volatile List<BtDevice> Nearby = new();
    // Mientras hay un enlace Bluetooth en uso, la búsqueda se pausa: preguntar por SDP compite con el audio en la misma radio y lo corta.
    static int active;
    public static bool Busy => Volatile.Read(ref active) > 0;
    static readonly ConcurrentDictionary<string, int> local = new();          // "dirección|uuid" -> puerto local
    static readonly ConcurrentDictionary<string, int> channels = new();       // "dirección|uuid" -> canal RFCOMM
    static readonly ConcurrentDictionary<string, (BtDevice Dev, DateTime Seen)> lastSeen = new();
    static string lastScan = "";

    // ---------- Servidor: perfil de BlueZ ----------
    [DBusInterface("org.bluez.ProfileManager1")]
    public interface IProfileManager1 : IDBusObject
    {
        Task RegisterProfileAsync(ObjectPath profile, string uuid, IDictionary<string, object> options);
    }

    [DBusInterface("org.bluez.Profile1")]
    public interface IProfile1 : IDBusObject
    {
        Task ReleaseAsync();
        Task NewConnectionAsync(ObjectPath device, CloseSafeHandle fd, IDictionary<string, object> fdProperties);
        Task RequestDisconnectionAsync(ObjectPath device);
    }

    sealed class Profile : IProfile1
    {
        readonly int port;
        public Profile(string path, int port) { ObjectPath = new ObjectPath(path); this.port = port; }
        public ObjectPath ObjectPath { get; }
        public Task ReleaseAsync() => Task.CompletedTask;
        public Task RequestDisconnectionAsync(ObjectPath device) => Task.CompletedTask;
        public Task NewConnectionAsync(ObjectPath device, CloseSafeHandle fd, IDictionary<string, object> fdProperties)
        {
            int raw = Sys.dup((int)fd.DangerousGetHandle());       // el descriptor original lo cierra Tmds.DBus al terminar la llamada
            if (raw < 0) return Task.CompletedTask;
            _ = Task.Run(() => Bridge(new FdStream(raw), port));
            return Task.CompletedTask;
        }
    }

    public static async Task Serve(Guid uuid, int port, string what, CancellationToken ct)
    {
        bool failedBefore = false;
        while (!ct.IsCancellationRequested)
        {
            Connection? conn = null;
            try
            {
                conn = new Connection(Address.System!);
                await conn.ConnectAsync();
                var prof = new Profile("/app/audiolan/" + what, port);
                await conn.RegisterObjectAsync(prof);
                var pm = conn.CreateProxy<IProfileManager1>("org.bluez", "/org/bluez");
                await pm.RegisterProfileAsync(prof.ObjectPath, uuid.ToString(), new Dictionary<string, object>
                {
                    ["Name"] = "AudioLan " + what, ["Role"] = "server", ["RequireAuthentication"] = true, ["RequireAuthorization"] = false, ["AutoConnect"] = false
                });
                if (failedBefore) Diag.Log($"bluetooth {what}: publicado de nuevo");
                failedBefore = false;
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception e)
            {
                if (!failedBefore) Diag.Log($"bluetooth {what}: no se pudo publicar ({e.GetType().Name}: {e.Message}); se reintenta cada 30 s");
                failedBefore = true;
            }
            finally { try { conn?.Dispose(); } catch { } }
            try { await Task.Delay(30000, ct); } catch { break; }
        }
    }

    static async Task Bridge(Stream bt, int port)
    {
        Interlocked.Increment(ref active);
        try
        {
            using var tcp = new TcpClient { NoDelay = true };
            if (port == AudioSender.Port) tcp.ReceiveBufferSize = 8192;      // audio: sin colas largas entre el emisor y el enlace Bluetooth
            await tcp.ConnectAsync(IPAddress.Loopback, port);
            await Join(bt, tcp.GetStream());
        }
        catch { }
        finally { bt.Dispose(); Interlocked.Decrement(ref active); }
    }

    // ---------- Cliente: puerto local por PC y servicio ----------
    public static int Ensure(string address, Guid uuid)
    {
        address = address.ToUpperInvariant();
        return local.GetOrAdd(address + "|" + uuid, key =>
        {
            var l = new TcpListener(IPAddress.Loopback, 0); l.Start();
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    TcpClient c;
                    try { c = await l.AcceptTcpClientAsync(); } catch { return; }
                    _ = Task.Run(() => Forward(c, address, uuid));
                }
            });
            return ((IPEndPoint)l.LocalEndpoint).Port;
        });
    }

    static async Task Forward(TcpClient c, string address, Guid uuid)
    {
        using var _c = c;
        c.NoDelay = true;
        FdStream? bt = null;
        Interlocked.Increment(ref active);
        try
        {
            string key = address + "|" + uuid;
            for (int attempt = 0; attempt < 2 && bt is null; attempt++)
            {
                if (!channels.TryGetValue(key, out int ch)) { ch = await FindChannel(address, uuid); if (ch <= 0) return; channels[key] = ch; }
                bt = await Task.Run(() => Rfcomm(address, ch));
                if (bt is null) channels.TryRemove(key, out _);          // el canal pudo cambiar: se consulta de nuevo
            }
            if (bt is null) return;
            await Join(bt, c.GetStream());
        }
        catch { }
        finally { bt?.Dispose(); Interlocked.Decrement(ref active); }
    }

    static byte[] BdAddr(string hex12)
    {
        var b = new byte[6];
        for (int i = 0; i < 6; i++) b[5 - i] = Convert.ToByte(hex12.Substring(i * 2, 2), 16);       // BlueZ las guarda al revés
        return b;
    }

    const int AF_BLUETOOTH = 31;

    static FdStream? Rfcomm(string address, int channel)
    {
        int fd = Sys.socket(AF_BLUETOOTH, 1 /* SOCK_STREAM */, 3 /* BTPROTO_RFCOMM */);
        if (fd < 0) return null;
        // Exige enlace cifrado y autenticado (nivel MEDIUM): solo funciona con equipos emparejados.
        Sys.setsockopt(fd, 274 /* SOL_BLUETOOTH */, 4 /* BT_SECURITY */, new byte[] { 2, 0 }, 2);
        var sa = new byte[10]; sa[0] = AF_BLUETOOTH; BdAddr(address).CopyTo(sa, 2); sa[8] = (byte)channel;
        if (Sys.connect(fd, sa, sa.Length) < 0) { Sys.close(fd); return null; }
        return new FdStream(fd);
    }

    // Consulta SDP (L2CAP, PSM 1): ¿en qué canal RFCOMM ofrece el equipo este servicio? 0 si no lo ofrece o no responde.
    static async Task<int> FindChannel(string address, Guid uuid)
    {
        FdStream? s = null;
        try
        {
            s = await Task.Run(() =>
            {
                int fd = Sys.socket(AF_BLUETOOTH, 5 /* SOCK_SEQPACKET */, 0 /* BTPROTO_L2CAP */);
                if (fd < 0) return null;
                var sa = new byte[14]; sa[0] = AF_BLUETOOTH; sa[2] = 1; /* PSM 1 = SDP */ BdAddr(address).CopyTo(sa, 4);
                if (Sys.connect(fd, sa, sa.Length) < 0) { Sys.close(fd); return null; }
                return new FdStream(fd);
            });
            if (s is null) return 0;

            // ServiceSearchAttributeRequest: servicios con este UUID, atributo ProtocolDescriptorList (0x0004).
            var u = Convert.FromHexString(uuid.ToString("N"));
            var param = new List<byte> { 0x35, 0x11, 0x1C }; param.AddRange(u);
            param.AddRange(new byte[] { 0xFF, 0xFF, 0x35, 0x03, 0x09, 0x00, 0x04, 0x00 });
            var req = new List<byte> { 0x06, 0x00, 0x01, (byte)(param.Count >> 8), (byte)param.Count }; req.AddRange(param);
            await s.WriteAsync(req.ToArray());

            var buf = new byte[4096];
            var read = s.ReadAsync(buf, 0, buf.Length);
            if (await Task.WhenAny(read, Task.Delay(8000)) != read) return 0;
            int n = await read;
            if (n < 8 || buf[0] != 0x07) return 0;
            for (int i = 0; i + 4 < n; i++)                         // UUID16 0x0003 (RFCOMM) seguido de un entero de 8 bits: el canal
                if (buf[i] == 0x19 && buf[i + 1] == 0x00 && buf[i + 2] == 0x03 && buf[i + 3] == 0x08) return buf[i + 4];
            return 0;
        }
        catch { return 0; }
        finally { s?.Dispose(); }
    }

    // Copia en ambos sentidos hasta que uno de los dos lados se cierra.
    static async Task Join(Stream a, Stream b)
    {
        using var cts = new CancellationTokenSource();
        var x = Copy(a, b, cts.Token); var y = Copy(b, a, cts.Token);
        await Task.WhenAny(x, y);
        cts.Cancel();
        try { a.Dispose(); b.Dispose(); } catch { }
        try { await Task.WhenAll(x, y); } catch { }
    }

    static async Task Copy(Stream from, Stream to, CancellationToken ct)
    {
        var buf = new byte[8192]; int n;
        while ((n = await from.ReadAsync(buf, ct)) > 0) { await to.WriteAsync(buf.AsMemory(0, n), ct); await to.FlushAsync(ct); }
    }

    // ---------- Búsqueda: equipos emparejados que tienen AudioLan abierto ----------
    [DBusInterface("org.freedesktop.DBus.ObjectManager")]
    public interface IObjectManager : IDBusObject
    {
        Task<IDictionary<ObjectPath, IDictionary<string, IDictionary<string, object>>>> GetManagedObjectsAsync();
    }

    public static async Task Scan(Guid uuid)
    {
        if (Busy) return;
        var report = new ConcurrentBag<string>();
        string note;
        try
        {
            using var conn = new Connection(Address.System!);
            await conn.ConnectAsync();
            var all = await conn.CreateProxy<IObjectManager>("org.bluez", ObjectPath.Root).GetManagedObjectsAsync();
            var devices = all.Values.Select(i => i.TryGetValue("org.bluez.Device1", out var d) ? d : null).Where(d => d is not null).Select(d => d!)
                .Where(d => d.TryGetValue("Paired", out var p) && p is true).ToList();
            var checks = devices.Select(async d =>
            {
                string name = d.TryGetValue("Alias", out var a) ? a?.ToString() ?? "?" : "?";
                try
                {
                    string addr = (d["Address"]?.ToString() ?? "").Replace(":", "").ToUpperInvariant();
                    uint cls = d.TryGetValue("Class", out var c) && c is uint cu ? cu : 0;
                    int major = (int)((cls >> 8) & 0x1F);
                    if (major is not (0 or 1 or 2)) { report.Add($"{name}: ignorado (clase {major})"); return; }      // 0 sin clase, 1 ordenador, 2 teléfono
                    if (addr.Length != 12) return;
                    int ch = await FindChannel(addr, uuid);
                    if (ch <= 0) { report.Add($"{name}: sin AudioLan"); return; }
                    channels[addr + "|" + uuid] = ch;
                    lastSeen[addr] = (new BtDevice(name, addr), DateTime.UtcNow);
                    report.Add($"{name}: AudioLan abierto");
                }
                catch (Exception e) { report.Add($"{name}: error ({e.GetType().Name})"); }
            }).ToList();
            await Task.WhenAll(checks);
            note = $"{devices.Count} emparejados · " + string.Join(" · ", report.OrderBy(x => x));
        }
        catch (Exception e) { note = $"la búsqueda falló ({e.GetType().Name}: {e.Message})"; }
        if (note != lastScan) { lastScan = note; Diag.Log("bluetooth: " + note); }
        var now = DateTime.UtcNow;
        Nearby = lastSeen.Values.Where(v => now - v.Seen < TimeSpan.FromSeconds(90)).Select(v => v.Dev).OrderBy(d => d.Name).ToList();
    }

    // ---------- Descriptores de archivo ----------
    static class Sys
    {
        [DllImport("libc", SetLastError = true)] public static extern int socket(int domain, int type, int protocol);
        [DllImport("libc", SetLastError = true)] public static extern int connect(int fd, byte[] addr, int len);
        [DllImport("libc", SetLastError = true)] public static extern int close(int fd);
        [DllImport("libc", SetLastError = true)] public static extern int dup(int fd);
        [DllImport("libc", SetLastError = true)] public static extern int shutdown(int fd, int how);
        [DllImport("libc", SetLastError = true)] public static extern int setsockopt(int fd, int level, int opt, byte[] val, int len);
        [DllImport("libc", SetLastError = true)] public static extern unsafe nint read(int fd, byte* buf, nint n);
        [DllImport("libc", SetLastError = true)] public static extern unsafe nint write(int fd, byte* buf, nint n);
    }

    // Flujo sobre un descriptor de archivo de socket (lecturas y escrituras bloqueantes en hilos del grupo).
    sealed unsafe class FdStream : Stream
    {
        int fd; readonly object gate = new();
        public FdStream(int fd) { this.fd = fd; }
        public override bool CanRead => true; public override bool CanWrite => true; public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            int f = fd; if (f < 0) return 0;
            fixed (byte* p = &buffer[offset])
            {
                nint n = Sys.read(f, p, count);
                return n < 0 ? 0 : (int)n;                      // un error al leer equivale a «conexión cerrada»
            }
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            int f = fd;
            while (count > 0)
            {
                if (f < 0) throw new IOException("cerrado");
                nint n;
                fixed (byte* p = &buffer[offset]) n = Sys.write(f, p, count);
                if (n <= 0) throw new IOException("escritura fallida");
                offset += (int)n; count -= (int)n;
            }
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => Task.Run(() => Read(buffer, offset, count), CancellationToken.None);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            var arr = new byte[buffer.Length];
            return new ValueTask<int>(Task.Run(() => { int n = Read(arr, 0, arr.Length); arr.AsSpan(0, n).CopyTo(buffer.Span); return n; }));
        }
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => Task.Run(() => Write(buffer, offset, count), CancellationToken.None);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            var arr = buffer.ToArray();
            return new ValueTask(Task.Run(() => Write(arr, 0, arr.Length)));
        }

        protected override void Dispose(bool disposing)
        {
            int f;
            lock (gate) { f = fd; fd = -1; }
            if (f >= 0) { Sys.shutdown(f, 2); Sys.close(f); }       // shutdown despierta las lecturas bloqueadas
            base.Dispose(disposing);
        }
    }
}

// Publica el control, el audio y el escritorio por Bluetooth y mantiene al día la lista de equipos cercanos.
public class BtService : BackgroundService
{
    readonly int port;
    public BtService(int port) { this.port = port; }

    protected override Task ExecuteAsync(CancellationToken ct)
    {
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                await BtTunnel.Scan(BtTunnel.ControlUuid);
                try { await Task.Delay(20000, ct); } catch { break; }
            }
        }, ct);
        return Task.WhenAll(
            BtTunnel.Serve(BtTunnel.ControlUuid, port, "control", ct),
            BtTunnel.Serve(BtTunnel.AudioUuid, AudioSender.Port, "audio", ct),
            BtTunnel.Serve(BtTunnel.DesktopUuid, DesktopServer.Port, "escritorio", ct));
    }
}
