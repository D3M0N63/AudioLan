using System.Net;
using System.Net.Sockets;

namespace AudioLan;

// Escucha en un puerto TCP y atiende a cada conexión. Si no se puede abrir el puerto o el socket falla, lo anota y reintenta:
// antes un solo error dejaba el servicio sin escuchar para siempre y sin avisar.
static class TcpServe
{
    public static async Task Run(int port, string what, Func<TcpClient, Task> handle, CancellationToken ct)
    {
        bool failedBefore = false;
        while (!ct.IsCancellationRequested)
        {
            TcpListener? l = null;
            try
            {
                l = new TcpListener(IPAddress.Any, port);
                l.Start();
                if (failedBefore) Diag.Log($"{what}: escuchando de nuevo en el puerto {port}");
                failedBefore = false;
                using var reg = ct.Register(l.Stop);
                while (!ct.IsCancellationRequested)
                {
                    var c = await l.AcceptTcpClientAsync(ct);
                    _ = Task.Run(() => handle(c), ct);
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception e)
            {
                if (!failedBefore) Diag.Log($"{what}: el puerto {port} dejó de escuchar ({e.GetType().Name}: {e.Message}); se reintenta cada 3 s");
                failedBefore = true;
            }
            finally { try { l?.Stop(); } catch { } }
            try { await Task.Delay(3000, ct); } catch { break; }
        }
    }
}
