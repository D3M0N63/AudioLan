using System.Drawing;
using System.Windows.Forms;

namespace AudioLan;

using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

// Muestra el QR para vincular un celular: el celular escanea y queda vinculado sin escribir dirección ni token.
public class PairForm : Form
{
    public PairForm(string token, int port)
    {
        Icon = AppIcon.Window; Text = "Vincular un celular";
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent; ClientSize = new Size(400, 520);
        BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.F(9.5f);

        var ips = PairQr.LocalIps();
        var title = Theme.Lbl("Vincular un celular", Theme.F(14, FontStyle.Bold), Theme.Text, Theme.Bg, 20, 18, 360, 28);
        var info = Theme.Lbl("Abre AudioLan en el celular, toca «Escanear QR» y apunta la cámara a este código.", Theme.F(9.5f), Theme.Muted, Theme.Bg, 20, 50, 360, 40);
        var card = new RoundPanel { Left = 20, Top = 100, Width = 360, Height = 320 };
        Control body;
        if (ips.Length == 0)
            body = Theme.Lbl("No se detectó ninguna red. Conecta esta PC a la red Wi-Fi o Ethernet y vuelve a abrir esta ventana.", Theme.F(10), Theme.Bad, card.Fill, 20, 40, 320, 80);
        else
            body = new PictureBox { Left = 20, Top = 20, Width = 320, Height = 280, SizeMode = PictureBoxSizeMode.CenterImage, BackColor = card.Fill, Image = Render(PairQr.Payload(token, Environment.MachineName, port, ips), 280) };
        card.Controls.Add(body);
        var addr = Theme.Lbl(ips.Length == 0 ? "" : $"{Environment.MachineName} · {string.Join(" / ", ips)}:{port}", Theme.F(9), Theme.Muted, Theme.Bg, 20, 432, 360, 20);
        addr.TextAlign = ContentAlignment.MiddleCenter;
        var warn = Theme.Lbl("El código contiene el token de esta PC: no lo compartas ni lo captures en pantalla.", Theme.F(8.5f), Theme.Muted, Theme.Bg, 20, 456, 360, 32);
        warn.TextAlign = ContentAlignment.MiddleCenter;
        Controls.AddRange(new Control[] { title, info, card, addr, warn });
    }

    static Bitmap Render(string text, int size)
    {
        var m = PairQr.Modules(text); int n = m.GetLength(0), quiet = 3, total = n + quiet * 2, cell = Math.Max(1, size / total);
        var bmp = new Bitmap(total * cell, total * cell, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bmp); g.Clear(Color.White);
        using var dark = new SolidBrush(Color.Black);
        for (int y = 0; y < n; y++) for (int x = 0; x < n; x++) if (m[x, y]) g.FillRectangle(dark, (x + quiet) * cell, (y + quiet) * cell, cell, cell);
        return bmp;
    }
}
