using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;

namespace AudioLan;

// Muestra el QR para vincular un celular: la app de Android lo escanea y queda vinculado sin escribir nada.
public class PairWindow : Window
{
    public PairWindow()
    {
        Title = "Vincular un celular"; Icon = new WindowIcon(T.Logo); Width = 440; SizeToContent = SizeToContent.Height; CanResize = false;
        Background = T.Bg; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var ips = PairQr.LocalIps();
        var info = T.Label("Abre AudioLan en el celular, toca «Escanear QR» y apunta la cámara a este código.", 13, FontWeight.Normal, T.Muted); info.TextWrapping = TextWrapping.Wrap; info.TextTrimming = TextTrimming.None;
        Control body;
        if (ips.Length == 0)
        {
            var none = T.Label("No se detectó ninguna red. Conecta esta PC a la red Wi-Fi o Ethernet y vuelve a abrir esta ventana.", 13, FontWeight.Normal, T.Bad); none.TextWrapping = TextWrapping.Wrap; none.TextTrimming = TextTrimming.None; body = none;
        }
        else body = Qr(PairQr.Payload(UiBridge.Token, Environment.MachineName, UiBridge.Port, ips), 300);
        var addr = T.Label(ips.Length == 0 ? "" : $"{Environment.MachineName} · {string.Join(" / ", ips)}:{UiBridge.Port}", 12, FontWeight.Normal, T.Muted); addr.HorizontalAlignment = HorizontalAlignment.Center;
        var warn = T.Label("El código contiene el token de esta PC: no lo compartas ni lo captures en pantalla.", 11.5, FontWeight.Normal, T.Muted); warn.TextWrapping = TextWrapping.Wrap; warn.TextTrimming = TextTrimming.None; warn.TextAlignment = TextAlignment.Center;
        var close = T.Btn("Cerrar", false, 38); close.Click += (_, _) => Close();
        Content = new StackPanel { Margin = new Thickness(22), Spacing = 14, Children = { T.Label("Vincular un celular", 20, FontWeight.Bold), info, new Border { HorizontalAlignment = HorizontalAlignment.Center, Child = body }, addr, warn, close } };
    }

    static Control Qr(string text, int size)
    {
        var m = PairQr.Modules(text); int n = m.GetLength(0), quiet = 3, total = n + quiet * 2, cell = Math.Max(1, size / total);
        var c = new Canvas { Width = total * cell, Height = total * cell, Background = Brushes.White };
        for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
            if (m[x, y]) { var r = new Rectangle { Width = cell, Height = cell, Fill = Brushes.Black }; Canvas.SetLeft(r, (x + quiet) * cell); Canvas.SetTop(r, (y + quiet) * cell); c.Children.Add(r); }
        return c;
    }
}
