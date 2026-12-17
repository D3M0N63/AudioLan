using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace AudioLan;

// Inicio automático con la sesión (estándar XDG: ~/.config/autostart).
public static class Autostart
{
    static string FilePath => Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x ? x : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"), "autostart", "audiolan.desktop");
    public static bool Enabled => File.Exists(FilePath);

    public static void Set(bool on)
    {
        try
        {
            if (!on) { File.Delete(FilePath); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var exe = Environment.ProcessPath ?? "audiolan";
            File.WriteAllText(FilePath, $"[Desktop Entry]\nType=Application\nName=AudioLan\nComment=Audio, música y volumen de tus PCs\nExec=\"{exe}\" --minimized\nIcon=audiolan\nTerminal=false\nX-GNOME-Autostart-enabled=true\n");
        }
        catch { }
    }
}

public class SettingsWindow : Window
{
    readonly ApiClient api;
    string latency = "normal"; double gain = 1.0; bool muteSource = true;
    readonly Dictionary<string, Button> latBtns = new(), gainBtns = new(), muteBtns = new(), autoBtns = new();
    readonly TextBlock latHint = T.Label("", 12, FontWeight.Normal, T.Muted);

    public SettingsWindow(ApiClient api)
    {
        this.api = api;
        Title = "Ajustes"; Icon = new WindowIcon(T.Logo); Width = 480; SizeToContent = SizeToContent.Height; CanResize = false;
        Background = T.Bg; WindowStartupLocation = WindowStartupLocation.CenterOwner;

        latHint.TextWrapping = TextWrapping.Wrap; latHint.TextTrimming = TextTrimming.None;
        var audio = T.CardBox(new StackPanel { Spacing = 6, Children =
        {
            T.Label("Latencia", 14, FontWeight.Bold),
            Seg(latBtns, new[] { ("low", "Baja"), ("normal", "Normal"), ("stable", "Estable") }, v => { latency = v; Save(); Paint(); }),
            latHint,
            Gap(), T.Label("Potenciar volumen", 14, FontWeight.Bold),
            Seg(gainBtns, new[] { ("1", "100 %"), ("1.5", "150 %"), ("2", "200 %") }, v => { gain = double.Parse(v, System.Globalization.CultureInfo.InvariantCulture); Save(); Paint(); }),
            Note("Sube lo que se recibe por encima del 100 % sin que distorsione. Solo afecta a este equipo."),
            Gap(), T.Label("Silenciar el otro equipo", 14, FontWeight.Bold),
            Seg(muteBtns, new[] { ("1", "Sí"), ("0", "No") }, v => { muteSource = v == "1"; Save(); Paint(); }),
            Note("Mientras escuchas su audio aquí, ese equipo no suena por sus altavoces. Recupera su volumen al dejar de escuchar."),
        } });

        var sys = T.CardBox(new StackPanel { Spacing = 6, Children =
        {
            T.Label("Iniciar con la sesión", 14, FontWeight.Bold),
            Seg(autoBtns, new[] { ("1", "Sí"), ("0", "No") }, v => { Autostart.Set(v == "1"); Paint(); }),
            Note("AudioLan arranca minimizado en la bandeja."),
        } });

        var tokenBox = T.Input(""); tokenBox.Text = UiBridge.Token; tokenBox.IsReadOnly = true; tokenBox.FontFamily = new FontFamily("monospace");
        var copy = T.Btn("Copiar token", false, 38);
        copy.Click += async (_, _) => { await (GetTopLevel(this)?.Clipboard?.SetTextAsync(UiBridge.Token) ?? Task.CompletedTask); copy.Content = "Copiado ✓"; await Task.Delay(1500); copy.Content = "Copiar token"; };
        var me = T.CardBox(new StackPanel { Spacing = 8, Children =
        {
            T.Label(Environment.MachineName, 15, FontWeight.Bold),
            Note($"AudioLan {AppInfo.Version.ToString(3)} para Linux · puerto 5055. Pega este token en los otros equipos para vincularlos."),
            tokenBox, copy
        } });

        var close = T.Btn("Cerrar", false, 38); close.Click += (_, _) => Close();
        Content = new StackPanel { Margin = new Thickness(20), Spacing = 12, Children =
        {
            Head("AUDIO RECIBIDO DE OTRA PC"), audio, Head("SESIÓN"), sys, Head("ESTE EQUIPO"), me, close
        } };

        Opened += async (_, _) =>
        {
            var s = await api.GetSettingsAsync();
            if (s is not null) { latency = s.Latency; gain = s.Gain; muteSource = s.MuteSource; }
            Paint();
        };
        Paint();
    }

    static TextBlock Head(string t) { var b = T.Label(t, 11, FontWeight.Bold, T.Muted); b.Margin = new Thickness(2, 6, 0, -4); return b; }
    static TextBlock Note(string t) { var b = T.Label(t, 12, FontWeight.Normal, T.Muted); b.TextWrapping = TextWrapping.Wrap; b.TextTrimming = TextTrimming.None; return b; }
    static Control Gap() => new Border { Height = 8 };

    static Control Seg(Dictionary<string, Button> store, (string Key, string Text)[] items, Action<string> pick)
    {
        var g = new UniformGrid { Columns = items.Length };
        foreach (var (k, t) in items)
        {
            var b = T.Btn(t, false, 38); b.Margin = new Thickness(0, 0, 6, 0); b.Click += (_, _) => pick(k);
            store[k] = b; g.Children.Add(b);
        }
        return g;
    }

    void Paint()
    {
        foreach (var (k, b) in latBtns) T.Style(b, k == latency);
        foreach (var (k, b) in gainBtns) T.Style(b, Math.Abs(double.Parse(k, System.Globalization.CultureInfo.InvariantCulture) - gain) < 0.01);
        foreach (var (k, b) in muteBtns) T.Style(b, (k == "1") == muteSource);
        foreach (var (k, b) in autoBtns) T.Style(b, (k == "1") == Autostart.Enabled);
        latHint.Text = latency switch { "low" => "Poco retraso (unos 60 ms); puede cortarse si la red va justa.", "stable" => "Más margen (unos 250 ms): sonido continuo aunque la red falle un poco.", _ => "Equilibrado (unos 120 ms). Recomendado." };
    }

    void Save() => _ = api.SetSettingsAsync(new AudioSettings(latency, gain, muteSource));
}
