using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Devices.Enumeration;
using Windows.Networking.Sockets;

namespace AudioLan;

public record BtDevice(string Name, string Address);       // Address: dirección Bluetooth en hexadecimal (12 dígitos)

// Túnel TCP sobre Bluetooth (RFCOMM). El protocolo de AudioLan no cambia: cada servicio TCP local (control, y más adelante
// audio y escritorio) se publica como un servicio Bluetooth con su propio UUID, y cada PC vinculada por Bluetooth aparece
// como un puerto local (127.0.0.1:N) que reenvía al servicio Bluetooth de la otra PC. El token sigue siendo obligatorio.
// Se exige un enlace emparejado y cifrado (el emparejamiento se hace una vez en Configuración de Windows).
public static class BtTunnel
{
    public static readonly Guid ControlUuid = new("6f1f5a10-7a0c-4c1e-9d3a-a0d10a1a0001");
    public static readonly Guid AudioUuid = new("6f1f5a10-7a0c-4c1e-9d3a-a0d10a1a0002");
    public static readonly Guid DesktopUuid = new("6f1f5a10-7a0c-4c1e-9d3a-a0d10a1a0003");
    const SocketProtectionLevel Level = SocketProtectionLevel.BluetoothEncryptionWithAuthentication;

    static readonly ConcurrentDictionary<string, int> local = new();      // "dirección|uuid" -> puerto local
    public static volatile List<BtDevice> Nearby = new();
    // Mientras hay un enlace Bluetooth en uso, la búsqueda se pausa: preguntar por SDP a un equipo con el que se está transmitiendo
    // compite con el audio en la misma radio y lo corta. Tampoco hace falta buscar a los equipos que ya están vinculados.
    static int active;
    public static bool Busy => Volatile.Read(ref active) > 0;
    public static volatile HashSet<string> Linked = new();

    // ---------- Lado servidor: publica el servicio y lo enlaza con el puerto TCP local ----------
    public static async Task Serve(Guid uuid, int port, string what, CancellationToken ct)
    {
        bool failedBefore = false;
        while (!ct.IsCancellationRequested)
        {
            RfcommServiceProvider? prov = null; StreamSocketListener? l = null;
            try
            {
                prov = await RfcommServiceProvider.CreateAsync(RfcommServiceId.FromUuid(uuid));
                l = new StreamSocketListener();
                l.ConnectionReceived += (s, e) => { _ = Task.Run(() => Bridge(e.Socket, port)); };
                await l.BindServiceNameAsync(prov.ServiceId.AsString(), Level);
                prov.StartAdvertising(l, true);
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
            finally { try { prov?.StopAdvertising(); } catch { } l?.Dispose(); }
            try { await Task.Delay(30000, ct); } catch { break; }
        }
    }

    static async Task Bridge(StreamSocket s, int port)
    {
        using var sock = s;
        Interlocked.Increment(ref active);
        try
        {
            using var tcp = new TcpClient { NoDelay = true };
            if (port == AudioSender.Port) tcp.ReceiveBufferSize = 8192;      // audio: sin colas largas entre el emisor y el enlace Bluetooth
            await tcp.ConnectAsync(IPAddress.Loopback, port);
            await Join(sock.InputStream.AsStreamForRead(), sock.OutputStream.AsStreamForWrite(), tcp.GetStream());
        }
        catch { }
        finally { Interlocked.Decrement(ref active); }
    }

    // ---------- Lado cliente: un puerto local por PC y servicio que reenvía al Bluetooth de la otra ----------
    public static int Ensure(string address, Guid uuid)
    {
        return local.GetOrAdd(address.ToUpperInvariant() + "|" + uuid, key =>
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
        BluetoothDevice? dev = null; StreamSocket? sock = null;
        Interlocked.Increment(ref active);
        try
        {
            dev = await BluetoothDevice.FromBluetoothAddressAsync(Convert.ToUInt64(address, 16));
            if (dev is null) return;
            var r = await dev.GetRfcommServicesForIdAsync(RfcommServiceId.FromUuid(uuid), BluetoothCacheMode.Uncached);
            var svc = r.Services.FirstOrDefault();
            if (svc is null) return;
            sock = new StreamSocket();
            await sock.ConnectAsync(svc.ConnectionHostName, svc.ConnectionServiceName, Level);
            await Join(sock.InputStream.AsStreamForRead(), sock.OutputStream.AsStreamForWrite(), c.GetStream());
        }
        catch { }
        finally { sock?.Dispose(); dev?.Dispose(); Interlocked.Decrement(ref active); }
    }

    // Copia en ambos sentidos hasta que uno de los dos lados se cierra.
    static async Task Join(Stream btIn, Stream btOut, Stream tcp)
    {
        using var cts = new CancellationTokenSource();
        var up = Copy(tcp, btOut, cts.Token);
        var down = Copy(btIn, tcp, cts.Token);
        await Task.WhenAny(up, down);
        cts.Cancel();
        try { tcp.Dispose(); btOut.Dispose(); btIn.Dispose(); } catch { }
        try { await Task.WhenAll(up, down); } catch { }
    }

    static async Task Copy(Stream from, Stream to, CancellationToken ct)
    {
        var buf = new byte[8192]; int n;
        while ((n = await from.ReadAsync(buf, ct)) > 0) { await to.WriteAsync(buf.AsMemory(0, n), ct); await to.FlushAsync(ct); }
    }

    // ---------- Búsqueda: PCs y celulares emparejados que tienen AudioLan abierto ----------
    // Se recorren los equipos emparejados que son ordenadores o celulares (no auriculares ni teclados) y a cada uno se le pregunta
    // si ofrece el servicio de AudioLan: primero a la caché de Windows (instantáneo) y, si no, en directo (hasta 20 s, porque
    // Windows tiene que abrir antes el enlace con ese equipo). El filtro de servicios de Windows no sirve: no devuelve nada hasta
    // que ya conoce el servicio. Un equipo visto hace menos de 90 s no desaparece por un fallo puntual de una búsqueda.
    static string lastScan = "";
    static readonly ConcurrentDictionary<string, (BtDevice Dev, DateTime Seen)> lastSeen = new();

    public static async Task<List<BtDevice>> Scan(Guid uuid)
    {
        var report = new System.Collections.Concurrent.ConcurrentBag<string>();
        string note;
        if (Busy) return lastSeen.Values.Where(v => DateTime.UtcNow - v.Seen < TimeSpan.FromSeconds(90)).Select(v => v.Dev).OrderBy(d => d.Name).ToList();
        try
        {
            var sid = RfcommServiceId.FromUuid(uuid);
            var infos = await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true));
            var checks = infos.Select(async info =>
            {
                string name = info.Name;
                try
                {
                    using var dev = await BluetoothDevice.FromIdAsync(info.Id);
                    if (dev is null) { report.Add($"{name}: no se pudo abrir"); return; }
                    if (Linked.Contains(dev.BluetoothAddress.ToString("X12"))) { report.Add($"{dev.Name}: ya vinculado"); return; }
                    name = dev.Name;
                    var cls = dev.ClassOfDevice.MajorClass;
                    if (cls is not (BluetoothMajorClass.Computer or BluetoothMajorClass.Phone or BluetoothMajorClass.Miscellaneous)) { report.Add($"{name}: ignorado ({cls})"); return; }
                    var r = await dev.GetRfcommServicesForIdAsync(sid, BluetoothCacheMode.Cached);
                    if (r.Services.Count == 0)
                    {
                        var q = dev.GetRfcommServicesForIdAsync(sid, BluetoothCacheMode.Uncached).AsTask();
                        if (await Task.WhenAny(q, Task.Delay(20000)) != q) { report.Add($"{name}: sin respuesta en 20 s"); return; }
                        r = await q;
                    }
                    if (r.Services.Count == 0) { report.Add($"{name}: sin AudioLan"); return; }
                    var d = new BtDevice(name, dev.BluetoothAddress.ToString("X12"));
                    lastSeen[d.Address] = (d, DateTime.UtcNow);
                    report.Add($"{name}: AudioLan abierto");
                }
                catch (Exception e) { report.Add($"{name}: error ({e.GetType().Name})"); }
            }).ToList();
            await Task.WhenAll(checks);
            note = $"{infos.Count} emparejados · " + string.Join(" · ", report.OrderBy(x => x));
        }
        catch (Exception e) { note = $"la búsqueda falló ({e.GetType().Name}: {e.Message})"; }
        if (note != lastScan) { lastScan = note; Diag.Log("bluetooth: " + note); }
        var now = DateTime.UtcNow;
        return lastSeen.Values.Where(v => now - v.Seen < TimeSpan.FromSeconds(90)).Select(v => v.Dev).OrderBy(d => d.Name).ToList();
    }
}

// Publica el control por Bluetooth y mantiene al día la lista de PCs cercanas.
public class BtService : BackgroundService
{
    readonly int port; readonly PeerStore store;
    public BtService(int port, PeerStore store) { this.port = port; this.store = store; }

    protected override Task ExecuteAsync(CancellationToken ct)
    {
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                BtTunnel.Linked = store.All().Where(p => p.Bt is not null).Select(p => p.Bt!.ToUpperInvariant()).ToHashSet();
                BtTunnel.Nearby = await BtTunnel.Scan(BtTunnel.ControlUuid);
                try { await Task.Delay(20000, ct); } catch { break; }
            }
        }, ct);
        return Task.WhenAll(BtTunnel.Serve(BtTunnel.ControlUuid, port, "control", ct), BtTunnel.Serve(BtTunnel.AudioUuid, AudioSender.Port, "audio", ct), BtTunnel.Serve(BtTunnel.DesktopUuid, DesktopServer.Port, "escritorio", ct));
    }
}
