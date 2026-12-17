using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AudioLan;

// Paleta: neutros azulados + ámbar (aguja de VU) como único acento. Verde/rojo solo para estado.
public static class Theme
{
    public static readonly Color Bg = Color.FromArgb(20, 22, 26), Card = Color.FromArgb(28, 31, 37), Edge = Color.FromArgb(42, 46, 54),
        FieldBg = Color.FromArgb(21, 23, 28), Text = Color.FromArgb(232, 234, 237), Muted = Color.FromArgb(138, 145, 156),
        Hover = Color.FromArgb(46, 50, 59), Accent = Color.FromArgb(242, 163, 60), AccentHover = Color.FromArgb(247, 184, 98),
        AccentText = Color.FromArgb(32, 22, 8), Good = Color.FromArgb(76, 175, 122), Bad = Color.FromArgb(229, 100, 90);

    static string Pick(params string[] names)
    {
        var have = new InstalledFontCollection().Families.Select(f => f.Name).ToHashSet();
        return names.FirstOrDefault(have.Contains) ?? names[^1];
    }
    public static readonly string UI = Pick("Segoe UI Variable Text", "Segoe UI");
    public static readonly string Display = Pick("Segoe UI Variable Display", "Segoe UI");
    public static readonly string Icons = Pick("Segoe Fluent Icons", "Segoe MDL2 Assets");

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);
    public static void DarkTitle(IntPtr h)
    {
        int on = 1; DwmSetWindowAttribute(h, 20, ref on, 4);
        int cap = Bg.R | Bg.G << 8 | Bg.B << 16; DwmSetWindowAttribute(h, 35, ref cap, 4);
    }

    public static Font F(float size, FontStyle st = FontStyle.Regular) => new(UI, size, st);

    public static GraphicsPath Round(RectangleF r, float rad)
    {
        var p = new GraphicsPath(); float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }

    public static Label Lbl(string text, Font font, Color color, Color back, int x, int y, int w, int h) =>
        new() { Text = text, Font = font, ForeColor = color, BackColor = back, Left = x, Top = y, Width = w, Height = h, AutoEllipsis = true, UseMnemonic = false };
}

public class RoundPanel : Panel
{
    public int Radius = 14;
    public Color Fill = Theme.Card, EdgeColor = Theme.Edge;
    public RoundPanel() { DoubleBuffered = true; ResizeRedraw = true; BackColor = Fill; }
    protected override void OnPaintBackground(PaintEventArgs e) => e.Graphics.Clear(Parent?.BackColor ?? Theme.Bg);
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        using var p = Theme.Round(new RectangleF(.5f, .5f, Width - 1, Height - 1), Radius);
        using var b = new SolidBrush(Fill); g.FillPath(b, p);
        using var pen = new Pen(EdgeColor); g.DrawPath(pen, p);
    }
}

public class IconButton : Control
{
    public string Glyph = ""; public bool Primary; public int GlyphSize = 12; public Color? Tint;
    bool hover;
    public IconButton(int size = 36)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.Selectable | ControlStyles.StandardClick, true);
        Size = new Size(size, size); Cursor = Cursors.Hand; TabStop = true;
    }
    protected override void OnPaintBackground(PaintEventArgs e) => e.Graphics.Clear(Parent?.BackColor ?? Theme.Bg);
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode is Keys.Space or Keys.Enter) { OnClick(EventArgs.Empty); e.Handled = true; } base.OnKeyDown(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        if (Primary) { using var b = new SolidBrush(hover ? Theme.AccentHover : Theme.Accent); g.FillEllipse(b, r); }
        else if (hover) { using var b = new SolidBrush(Theme.Hover); g.FillEllipse(b, r); }
        var fg = Primary ? Theme.AccentText : Tint ?? Theme.Text;
        using var f = new Font(Theme.Icons, GlyphSize);
        TextRenderer.DrawText(g, Glyph, f, ClientRectangle, fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        if (Focused && ShowFocusCues) { using var pen = new Pen(Theme.Accent, 2); g.DrawEllipse(pen, 1, 1, Width - 3, Height - 3); }
    }
}

public class TextButton : Control
{
    public bool Primary; bool hover;
    public TextButton(string text, int w, bool primary = false)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.Selectable | ControlStyles.StandardClick, true);
        Text = text; Primary = primary; Size = new Size(w, 34); Cursor = Cursors.Hand; TabStop = true; Font = Theme.F(9.5f, FontStyle.Bold);
    }
    protected override void OnPaintBackground(PaintEventArgs e) => e.Graphics.Clear(Parent?.BackColor ?? Theme.Bg);
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode is Keys.Space or Keys.Enter) { OnClick(EventArgs.Empty); e.Handled = true; } base.OnKeyDown(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using var p = Theme.Round(new RectangleF(.5f, .5f, Width - 1, Height - 1), 8);
        using var b = new SolidBrush(Primary ? (hover ? Theme.AccentHover : Theme.Accent) : (hover ? Theme.Hover : Theme.Card));
        g.FillPath(b, p);
        if (!Primary) { using var pen = new Pen(Theme.Edge); g.DrawPath(pen, p); }
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, Primary ? Theme.AccentText : Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        if (Focused && ShowFocusCues) { using var pen = new Pen(Theme.Accent, 2); using var fp = Theme.Round(new RectangleF(1, 1, Width - 3, Height - 3), 8); g.DrawPath(pen, fp); }
    }
}

public class Slider : Control
{
    int val; bool drag, hover;
    public bool Dim;
    public event EventHandler? UserChanged, Committed;
    public int Value { get => val; set { var v = Math.Clamp(value, 0, 100); if (v != val) { val = v; Invalidate(); } } }
    public Slider()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.Selectable, true);
        Height = 24; Cursor = Cursors.Hand; TabStop = true;
    }
    protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(k);
    protected override void OnPaintBackground(PaintEventArgs e) => e.Graphics.Clear(Parent?.BackColor ?? Theme.Bg);
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    void SetFromX(int x)
    {
        var v = (int)Math.Round((x - 9) / (double)Math.Max(1, Width - 18) * 100);
        v = Math.Clamp(v, 0, 100);
        if (v != val) { val = v; Invalidate(); UserChanged?.Invoke(this, EventArgs.Empty); }
    }
    protected override void OnMouseDown(MouseEventArgs e) { Focus(); drag = true; SetFromX(e.X); base.OnMouseDown(e); }
    protected override void OnMouseMove(MouseEventArgs e) { if (drag) SetFromX(e.X); base.OnMouseMove(e); }
    protected override void OnMouseUp(MouseEventArgs e) { if (drag) { drag = false; Committed?.Invoke(this, EventArgs.Empty); } base.OnMouseUp(e); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        int d = e.KeyCode is Keys.Right or Keys.Up ? 2 : e.KeyCode is Keys.Left or Keys.Down ? -2 : 0;
        if (d != 0) { Value += d; UserChanged?.Invoke(this, EventArgs.Empty); Committed?.Invoke(this, EventArgs.Empty); e.Handled = true; }
        base.OnKeyDown(e);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        float cy = Height / 2f, x0 = 9, x1 = Width - 9, tx = x0 + (x1 - x0) * val / 100f;
        using (var p = Theme.Round(new RectangleF(x0, cy - 2, x1 - x0, 4), 2)) using (var b = new SolidBrush(Theme.Edge)) g.FillPath(b, p);
        if (tx > x0) using (var p = Theme.Round(new RectangleF(x0, cy - 2, tx - x0, 4), 2)) using (var b = new SolidBrush(Dim ? Theme.Muted : Theme.Accent)) g.FillPath(b, p);
        float r = drag || hover ? 8 : 7;
        using (var b = new SolidBrush(Dim ? Theme.Muted : Theme.Accent)) g.FillEllipse(b, tx - r, cy - r, r * 2, r * 2);
        if (Focused && ShowFocusCues) { using var pen = new Pen(Theme.Text, 1.5f); g.DrawEllipse(pen, tx - r - 2, cy - r - 2, r * 2 + 4, r * 2 + 4); }
    }
}

public class Pill : Control
{
    public Color Dot = Theme.Muted; string label = "";
    public Pill() { SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true); Size = new Size(112, 24); Font = Theme.F(8.5f); }
    public void Set(string text, Color dot) { label = text; Dot = dot; Invalidate(); }
    protected override void OnPaintBackground(PaintEventArgs e) => e.Graphics.Clear(Parent?.BackColor ?? Theme.Bg);
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var p = Theme.Round(new RectangleF(.5f, .5f, Width - 1, Height - 1), 11.5f)) using (var b = new SolidBrush(Theme.FieldBg)) g.FillPath(b, p);
        using (var b = new SolidBrush(Dot)) g.FillEllipse(b, 10, Height / 2f - 3.5f, 7, 7);
        TextRenderer.DrawText(g, label, Font, new Rectangle(23, 0, Width - 27, Height), Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }
}

public class Field : RoundPanel
{
    public readonly TextBox Box;
    public Field(string placeholder, int width)
    {
        Radius = 8; Fill = BackColor = Theme.FieldBg; Width = width; Height = 36;
        Box = new TextBox { BorderStyle = BorderStyle.None, BackColor = Theme.FieldBg, ForeColor = Theme.Text, PlaceholderText = placeholder,
            Font = Theme.F(10), Left = 12, Top = 9, Width = width - 24, Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top };
        Controls.Add(Box);
    }
}


// Icono de la aplicación (incrustado): se pide al tamaño que corresponde para que se vea nítido.
public static class AppIcon
{
    public static Icon Get(Size size) { using var s = typeof(AppIcon).Assembly.GetManifestResourceStream("AudioLan.ico")!; return new Icon(s, size); }
    public static Icon Small => Get(SystemInformation.SmallIconSize);
    public static Icon Window => Get(SystemInformation.IconSize);
    public static Bitmap Logo(int px)
    {
        using var ic = Get(new Size(256, 256)); using var src = ic.ToBitmap();
        var bmp = new Bitmap(px, px);
        using var g = Graphics.FromImage(bmp);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.SmoothingMode = SmoothingMode.AntiAlias;
        g.DrawImage(src, 0, 0, px, px);
        return bmp;
    }
}

// Panel con desplazamiento sin barra visible: se mueve con la rueda del ratón.
public class QuietFlow : FlowLayoutPanel
{
    [DllImport("user32.dll")] static extern bool ShowScrollBar(IntPtr h, int bar, bool show);
    protected override void WndProc(ref Message m)
    {
        if (IsHandleCreated) ShowScrollBar(Handle, 3, false);
        base.WndProc(ref m);
    }
}
