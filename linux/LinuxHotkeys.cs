using System.Text.RegularExpressions;

namespace AudioLan;

// Combinaciones como texto ("Ctrl+Alt+PageUp"), con los mismos nombres que usa la versión de Windows
// para que los atajos guardados valgan en los dos sistemas.
public static class Combo
{
    public const uint Shift = 1, Ctrl = 4, Alt = 8;

    static readonly Dictionary<string, string> special = new(StringComparer.OrdinalIgnoreCase)
    {
        ["PageUp"] = "Prior", ["Prior"] = "Prior", ["PageDown"] = "Next", ["Next"] = "Next", ["Space"] = "space", ["Return"] = "Return", ["Enter"] = "Return",
        ["Back"] = "BackSpace", ["Tab"] = "Tab", ["Escape"] = "Escape", ["Home"] = "Home", ["End"] = "End", ["Insert"] = "Insert", ["Delete"] = "Delete",
        ["Left"] = "Left", ["Right"] = "Right", ["Up"] = "Up", ["Down"] = "Down", ["Oemcomma"] = "comma", ["OemPeriod"] = "period", ["Oemplus"] = "equal",
        ["OemMinus"] = "minus", ["Multiply"] = "KP_Multiply", ["Add"] = "KP_Add", ["Subtract"] = "KP_Subtract", ["Divide"] = "KP_Divide", ["Decimal"] = "KP_Decimal"
    };

    // Nombre de tecla de Windows/Avalonia -> nombre de keysym de X.
    public static string? Keysym(string key)
    {
        if (special.TryGetValue(key, out var s)) return s;
        if (Regex.IsMatch(key, @"^[A-Za-z]$")) return key.ToLowerInvariant();
        if (Regex.IsMatch(key, @"^D\d$")) return key[1..];
        if (Regex.IsMatch(key, @"^NumPad\d$", RegexOptions.IgnoreCase)) return "KP_" + key[^1];
        if (Regex.IsMatch(key, @"^F([1-9]|1\d|2[0-4])$", RegexOptions.IgnoreCase)) return key.ToUpperInvariant();
        return null;
    }

    public static bool TryParse(string combo, out uint mods, out string keysym)
    {
        mods = 0; keysym = "";
        var parts = combo.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return false;
        foreach (var p in parts[..^1])
            switch (p.ToLowerInvariant()) { case "ctrl": mods |= Ctrl; break; case "alt": mods |= Alt; break; case "shift": mods |= Shift; break; default: return false; }
        var k = Keysym(parts[^1]); if (k is null) return false;
        keysym = k;
        return (mods & (Ctrl | Alt)) != 0;       // exige Ctrl o Alt para no robar teclas normales
    }

    public static string Format(bool ctrl, bool alt, bool shift, string key)
    {
        var parts = new List<string>(); if (ctrl) parts.Add("Ctrl"); if (alt) parts.Add("Alt"); if (shift) parts.Add("Shift"); parts.Add(key);
        return string.Join("+", parts);
    }

    public static string Pretty(string combo) => string.Join(" + ", combo.Split('+').Select(p => p switch
    {
        "PageUp" or "Prior" => "RePág", "PageDown" or "Next" => "AvPág", "Space" => "Espacio", "Return" => "Enter", "Back" => "Retroceso",
        "OemComma" or "Oemcomma" => ",", "OemPeriod" => ".", "OemPlus" or "Oemplus" => "+", "OemMinus" => "-",
        "Up" => "↑", "Down" => "↓", "Left" => "←", "Right" => "→",
        _ when Regex.IsMatch(p, @"^D\d$") => p[1..],
        _ => p
    }));
}

// Atajos globales (Xorg): XGrabKey en la ventana raíz, así funcionan con la ventana cerrada. Actúan sobre el equipo «objetivo».
public sealed class HotkeyService
{
    public record Info(string Id, string Keys, string Desc, bool Ok);
    public static List<Info> Status { get; } = new();
    public static readonly (string Id, string Default, string Desc)[] Defs =
    {
        ("volup", "Ctrl+Alt+PageUp", "Subir volumen"), ("voldown", "Ctrl+Alt+PageDown", "Bajar volumen"), ("mute", "Ctrl+Alt+M", "Silenciar o activar sonido"),
        ("playpause", "Ctrl+Alt+Space", "Reproducir o pausar"), ("next", "Ctrl+Alt+N", "Siguiente canción"), ("prev", "Ctrl+Alt+B", "Canción anterior"),
        ("target", "Ctrl+Alt+T", "Cambiar de equipo"), ("listen", "Ctrl+Alt+L", "Escuchar su audio"),
    };

    readonly ApiClient api; readonly Dictionary<string, Func<Task>> acts = new();
    readonly Dictionary<(uint Code, uint Mods), string> byKey = new();
    volatile bool reload = true, stop; string? target; bool busy;
    static readonly uint[] LockVariants = { 0, 2 /* Bloq Mayús */, 16 /* Bloq Num */, 18 };

    public HotkeyService(ApiClient api)
    {
        this.api = api;
        acts["volup"] = () => Vol(+5); acts["voldown"] = () => Vol(-5); acts["mute"] = Mute; acts["playpause"] = () => Media("toggle");
        acts["next"] = () => Media("next"); acts["prev"] = () => Media("prev"); acts["target"] = CycleTarget; acts["listen"] = ToggleListen;
        SettingsStore.Changed += () => reload = true;
    }

    public static bool Supported => X.Available();

    public void Start() { var t = new Thread(Loop) { IsBackground = true, Name = "atajos" }; t.Start(); }
    public void Stop() => stop = true;

    unsafe void Loop()
    {
        IntPtr dpy = IntPtr.Zero;
        try
        {
            X.InstallQuietHandler();
            dpy = X.XOpenDisplay(null); if (dpy == IntPtr.Zero) return;
            var root = X.XDefaultRootWindow(dpy);
            var ev = stackalloc byte[256];
            while (!stop)
            {
                if (reload) { reload = false; Register(dpy, root); }
                while (X.XPending(dpy) > 0)
                {
                    X.XNextEvent(dpy, ev);
                    if (*(int*)ev != 2) continue;                                  // KeyPress
                    uint state = *(uint*)(ev + 80) & (Combo.Shift | Combo.Ctrl | Combo.Alt), code = *(uint*)(ev + 84);
                    if (byKey.TryGetValue((code, state), out var id)) _ = Run(acts[id]);
                }
                Thread.Sleep(30);
            }
        }
        catch (Exception e) { Diag.Log("atajos: " + e.Message); }
        finally { if (dpy != IntPtr.Zero) X.XCloseDisplay(dpy); }
    }

    void Register(IntPtr dpy, IntPtr root)
    {
        foreach (var (code, mods) in byKey.Keys) foreach (var v in LockVariants) X.XUngrabKey(dpy, (int)code, mods | v, root);
        byKey.Clear(); Status.Clear();
        var custom = SettingsStore.Current.Keys;
        foreach (var (id, def, desc) in Defs)
        {
            var combo = custom is not null && custom.TryGetValue(id, out var c) && !string.IsNullOrWhiteSpace(c) ? c : def;
            bool ok = false;
            if (Combo.TryParse(combo, out var mods, out var sym))
            {
                var code = X.XKeysymToKeycode(dpy, X.XStringToKeysym(sym));
                if (code != 0 && !byKey.ContainsKey((code, mods)))
                {
                    X.LastError = false;
                    foreach (var v in LockVariants) X.XGrabKey(dpy, (int)code, mods | v, root, 1, 1, 1);
                    X.XSync(dpy, 0);
                    ok = !X.LastError;                                                // otro programa ya usa esa combinación
                    if (ok) byKey[(code, mods)] = id; else foreach (var v in LockVariants) X.XUngrabKey(dpy, (int)code, mods | v, root);
                }
            }
            Status.Add(new Info(id, combo, desc, ok));
            if (!ok) Diag.Log($"atajo {id} ({combo}) no disponible");
        }
    }

    async Task Run(Func<Task> a)
    {
        if (busy) return;
        busy = true;
        try { await a(); } catch (Exception e) { Diag.Log("acción: " + e.Message); } finally { busy = false; }
    }

    string Name => target ?? Environment.MachineName;
    void Say(string head, string line, int? bar = null) => UiBridge.Osd?.Invoke(head, line, bar);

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
