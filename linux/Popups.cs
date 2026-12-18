using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace AudioLan;

// Petición de permiso en la PC que será controlada (se rechaza sola a los 30 s).
public class ConsentWindow : Window
{
    readonly TaskCompletionSource<bool> done = new();
    readonly TextBlock count; readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    int left = 30;

    public ConsentWindow(string viewer)
    {
        Title = "AudioLan · Solicitud de control"; Icon = new WindowIcon(T.Logo); Width = 460; SizeToContent = SizeToContent.Height; CanResize = false;
        Topmost = true; Background = T.Bg; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var msg = T.Label($"{viewer} quiere ver y controlar esta PC.", 17, FontWeight.Bold); msg.TextWrapping = TextWrapping.Wrap; msg.TextTrimming = TextTrimming.None;
        count = T.Label("", 12.5, FontWeight.Normal, T.Muted);
        var allow = T.Btn("Permitir", true, 42); var deny = T.Btn("Rechazar", false, 42);
        allow.Click += (_, _) => Finish(true); deny.Click += (_, _) => Finish(false);
        allow.Margin = new Thickness(0, 0, 6, 0); deny.Margin = new Thickness(6, 0, 0, 0);
        var row = new UniformGrid { Columns = 2, Margin = new Thickness(0, 18, 0, 0), Children = { allow, deny } };
        Content = new StackPanel { Margin = new Thickness(22), Children = { T.CardBox(new StackPanel { Spacing = 10, Children = { T.Label("CONTROL REMOTO", 11, FontWeight.Bold, T.Muted), msg, count, row } }, 22) } };
        timer.Tick += (_, _) => { if (--left <= 0) Finish(false); else Tick(); };
        Tick();
        Opened += (_, _) => { timer.Start(); Activate(); };
        Closing += (_, _) => done.TrySetResult(false);
    }

    void Tick() => count.Text = $"Si no respondes, se rechazará en {left} s.";
    void Finish(bool ok) { timer.Stop(); done.TrySetResult(ok); Close(); }
    public Task<bool> Ask() { Show(); return done.Task; }
}

// Aviso permanente mientras alguien controla esta PC.
public class BannerWindow : Window, IDisposable
{
    public BannerWindow(string viewer, Action stop)
    {
        SystemDecorations = SystemDecorations.None; ShowInTaskbar = false; Topmost = true; ShowActivated = false; CanResize = false;
        Width = 440; Height = 48; Background = Brushes.Transparent; TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        var btn = T.Btn("Detener", true, 32); btn.Width = 96; btn.Click += (_, _) => stop();
        var text = T.Label($"{viewer} está controlando esta PC", 13.5, FontWeight.Bold); text.VerticalAlignment = VerticalAlignment.Center;
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var dot = T.Dot(T.Bad, 12); dot.Margin = new Thickness(0, 0, 12, 0);
        Grid.SetColumn(dot, 0); Grid.SetColumn(text, 1); Grid.SetColumn(btn, 2); row.Children.Add(dot); row.Children.Add(text); row.Children.Add(btn);
        Content = new Border { Background = T.Card, BorderBrush = T.Bad, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 0, 8, 0), Child = row };
        Opened += (_, _) =>
        {
            var sc = Screens.Primary; if (sc is null) return;
            Position = new PixelPoint(sc.WorkingArea.X + (int)((sc.WorkingArea.Width - Width * sc.Scaling) / 2), sc.WorkingArea.Y + 8);
        };
    }

    public void Dispose() => Dispatcher.UIThread.Post(Close);
}

// Aviso breve en pantalla que confirma lo que hizo un atajo.
public class OsdWindow : Window
{
    readonly TextBlock head, line; readonly Border track, fill; readonly DispatcherTimer hide = new() { Interval = TimeSpan.FromMilliseconds(1600) };

    public OsdWindow()
    {
        SystemDecorations = SystemDecorations.None; ShowInTaskbar = false; Topmost = true; ShowActivated = false; CanResize = false; Focusable = false;
        Width = 360; Height = 96; Background = Brushes.Transparent; TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        head = T.Label("", 11, FontWeight.Bold, T.Muted); line = T.Label("", 17, FontWeight.Bold);
        fill = new Border { Background = T.Accent, CornerRadius = new CornerRadius(3), Height = 6, HorizontalAlignment = HorizontalAlignment.Left };
        track = new Border { Background = T.Edge, CornerRadius = new CornerRadius(3), Height = 6, Margin = new Thickness(0, 6, 0, 0), Child = fill };
        Content = new Border { Background = T.Card, BorderBrush = T.Edge, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(16), Padding = new Thickness(22, 14), Child = new StackPanel { Children = { head, line, track } } };
        hide.Tick += (_, _) => { hide.Stop(); Hide(); };
    }

    public void Display(string h, string l, int? bar)
    {
        head.Text = h.ToUpperInvariant(); line.Text = l;
        track.IsVisible = bar is not null; if (bar is int v) fill.Width = Math.Max(0, (Width - 44 - 4) * v / 100.0);
        var sc = Screens.Primary;
        if (sc is not null) Position = new PixelPoint(sc.WorkingArea.X + (int)((sc.WorkingArea.Width - Width * sc.Scaling) / 2), sc.WorkingArea.Bottom - (int)((Height + 70) * sc.Scaling));
        if (!IsVisible) Show();
        hide.Stop(); hide.Start();
    }
}
