using System.Net.NetworkInformation;
using System.Net.Sockets;
using Net.Codecrete.QrCodeGenerator;

// Enlace de vinculación para el celular: audiolan://pair?h=<ips>&p=<puerto>&t=<token>&n=<nombre>
// Lo muestra un QR; la app de Android lo escanea (o lo abre la cámara del sistema) y vincula sin escribir nada.
namespace AudioLan { static class PairQr
{
    // Direcciones IPv4 de la red local, primero la de la interfaz con puerta de enlace (la que usa la red real).
    public static string[] LocalIps()
    {
        var withGw = new List<string>(); var other = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var props = ni.GetIPProperties(); bool gw = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(System.Net.IPAddress.Any));
                foreach (var ua in props.UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var s = ua.Address.ToString(); if (s.StartsWith("169.254.") || s.StartsWith("127.")) continue;
                    (gw ? withGw : other).Add(s);
                }
            }
        }
        catch { }
        return withGw.Concat(other).Distinct().Take(3).ToArray();
    }

    public static string Payload(string token, string name, int port, string[]? ips = null)
    {
        ips ??= LocalIps();
        return "audiolan://pair?h=" + string.Join(",", ips) + "&p=" + port + "&t=" + Uri.EscapeDataString(token) + "&n=" + Uri.EscapeDataString(name);
    }

    // Matriz de módulos del QR (true = oscuro), sin zona de silencio.
    public static bool[,] Modules(string text)
    {
        var qr = QrCode.EncodeText(text, QrCode.Ecc.Medium); int n = qr.Size; var m = new bool[n, n];
        for (int y = 0; y < n; y++) for (int x = 0; x < n; x++) m[x, y] = qr.GetModule(x, y);
        return m;
    }
}
}
