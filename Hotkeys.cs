using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AudioLan;

// Aviso breve en pantalla (no roba el foco) que confirma lo que hizo un atajo.
public class OsdForm : Form
{
    string head = "", line = ""; int? bar;
    readonly System.Windows.Forms.Timer hide = new() { Interval = 1600 };

    public OsdForm()
    {
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; TopMost = true; ShowInTaskbar = false;
        Text = "AudioLan OSD"; BackColor = Theme.Card; Size = new Size(360, 92); DoubleBuffered = true;
        hide.Tick += (_, _) => { hide.Stop(); Hide(); };
    }
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x08000000 | 0x80; return cp; } }   // sin activar, fuera de Alt+Tab

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        using var p = Theme.Round(new RectangleF(0, 0, Width, Height), 16); Region = new Region(p);
    }

    public void Display(string head, string line, int? bar = null)
    {
        this.head = head; this.line = line; this.bar = bar;
        var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        Location = new Point(wa.X + (wa.Width - Width) / 2, wa.Bottom - Height - 70);
        if (!Visible) Show();
        Invalidate(); hide.Stop(); hide.Start();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var pen = new Pen(Theme.Edge, 2)) using (var p = Theme.Round(new RectangleF(1, 1, Width - 2, Height - 2), 15)) g.DrawPath(pen, p);
        TextRenderer.DrawText(g, head.ToUpper(), Theme.F(8, FontStyle.Bold), new Rectangle(22, 14, Width - 44, 18), Theme.Muted, TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, line, Theme.F(14, FontStyle.Bold), new Rectangle(22, 34, Width - 44, 28), Theme.Text, TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        if (bar is int v)
        {
            using var track = Theme.Round(new RectangleF(22, 70, Width - 44, 6), 3); using var tb = new SolidBrush(Theme.Edge); g.FillPath(tb, track);
            if (v > 0) { using var fill = Theme.Round(new RectangleF(22, 70, (Width - 44) * v / 100f, 6), 3); using var fb = new SolidBrush(Theme.Accent); g.FillPath(fb, fill); }
        }
    }
}

// Atajos globales que funcionan aunque la ventana esté cerrada. Actúan sobre el equipo "objetivo".
public class HotkeyManager
{
    public record Info(string Id, string Keys, string Desc, bool Ok);
    public static List<Info> Status { get; } = new();
    public static HotkeyManager? Current { get; private set; }

    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);

    readonly Form owner; readonly ApiClient api; readonly OsdForm osd = new();
    readonly Dictionary<int, Func<Task>> actions = new();
    readonly (int N, string Id, string Default, string Desc, Func<Task> Act)[] defs;
    string? target;          // null = esta PC
    bool busy;

    public HotkeyManager(Form owner, ApiClient api)
    {
        this.owner = owner; this.api = api; Current = this;
        // Por defecto no se usan las flechas con Ctrl+Alt: muchos drivers gráficos las usan para girar la pantalla.
        defs = new (int, string, string, string, Func<Task>)[]
        {
            (1, "volup",     "Ctrl+Alt+PageUp",   "Subir volumen",                          () => Vol(+5)),
            (2, "voldown",   "Ctrl+Alt+PageDown", "Bajar volumen",                          () => Vol(-5)),
            (3, "mute",      "Ctrl+Alt+M",        "Silenciar o activar sonido",          Mute),
            (4, "playpause", "Ctrl+Alt+Space",    "Reproducir o pausar",                    () => Media("toggle")),
            (5, "next",      "Ctrl+Alt+N",        "Siguiente canción",                      () => Media("next")),
            (6, "prev",      "Ctrl+Alt+B",        "Canción anterior",                       () => Media("prev")),
            (7, "target",    "Ctrl+Alt+T",        "Cambiar de equipo",      CycleTarget),
            (8, "listen",    "Ctrl+Alt+L",        "Escuchar su audio",  ToggleListen),
        };
    }

    public void Register()
    {
        Unregister(); Status.Clear();
        var custom = SettingsStore.Current.Keys;
        foreach (var d in defs)
        {
            var combo = custom is not null && custom.TryGetValue(d.Id, out var c) && !string.IsNullOrWhiteSpace(c) ? c : d.Default;
            bool ok = HotkeyCombo.TryParse(combo, out var mods, out var vk) && RegisterHotKey(owner.Handle, d.N, mods, vk);
            Status.Add(new Info(d.Id, combo, d.Desc, ok));
            if (ok) actions[d.N] = d.Act; else Log($"atajo {d.Id} ({combo}) no disponible");
        }
    }

    public void Unregister() { foreach (var id in actions.Keys) UnregisterHotKey(owner.Handle, id); actions.Clear(); }

    public bool Handle(int id)
    {
        if (!actions.TryGetValue(id, out var a)) return false;
        _ = Run(a); return true;
    }

    async Task Run(Func<Task> a)
    {
        if (busy) return;
        busy = true;
        try { await a(); } catch (Exception e) { Log("acción: " + e); } finally { busy = false; }
    }

    string Name => target ?? Environment.MachineName;

    // El aviso siempre se muestra desde el hilo de la interfaz.
    void Say(string head, string line, int? bar = null)
    {
        if (owner.IsDisposed) return;
        owner.BeginInvoke(() => { try { osd.Display(head, line, bar); } catch (Exception e) { Log("osd: " + e); } });
    }

    static void Log(string m)
    {
        try { File.AppendAllText(Path.Combine(Environment.GetEnvironmentVariable("AUDIOLAN_DATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AudioLan"), "hotkeys.log"), $"{DateTime.Now:HH:mm:ss} {m}\n"); } catch { }
    }

    async Task<AudioState?> State()
    {
        var s = await api.StateAsync(target);
        if (s is null) Say(Name, "Sin respuesta");
        return s;
    }

    async Task Vol(int delta)
    {
        if (await State() is not { } s) return;
        int v = Math.Clamp(s.Volume + delta, 0, 100);
        await api.PostAsync(target, "volume", new { value = v });
        Say(Name, $"Volumen {v}", v);
    }

    async Task Mute()
    {
        if (await State() is not { } s) return;
        await api.PostAsync(target, "mute", new { muted = !s.Muted });
        Say(Name, s.Muted ? "Sonido activado" : "Silenciado");
    }

    async Task Media(string cmd)
    {
        await api.PostAsync(target, "media/" + cmd);
        await Task.Delay(400);
        var m = (await api.StateAsync(target))?.Media;
        string label = cmd switch { "next" => "Siguiente", "prev" => "Anterior", _ => m?.Status == "Playing" ? "Reproduciendo" : "En pausa" };
        Say(Name, string.IsNullOrWhiteSpace(m?.Title) ? label : $"{label} · {m!.Title}");
    }

    async Task CycleTarget()
    {
        var d = await api.PeersAsync();
        var list = new List<string?> { null };
        if (d is not null) list.AddRange(d.Paired.Where(p => p.Online).Select(p => (string?)p.Host));
        int i = list.FindIndex(h => string.Equals(h, target, StringComparison.OrdinalIgnoreCase));
        target = list[(Math.Max(i, 0) + 1) % list.Count];
        Say("Controlando ahora", Name);
    }

    async Task ToggleListen()
    {
        if (target is null) { Say(Name, "Elige otro equipo con Ctrl+Alt+T"); return; }
        var d = await api.PeersAsync();
        if (d?.Listening?.Any(l => string.Equals(l.Host, target, StringComparison.OrdinalIgnoreCase)) == true) { await api.StopListenAsync(target); Say(target, "Dejaste de escuchar"); }
        else { await api.ListenAsync(target); Say(target, "Escuchando aquí"); }
    }
}
