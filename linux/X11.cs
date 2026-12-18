using System.Runtime.InteropServices;

namespace AudioLan;

// Acceso a X11 (libX11, libXtst) para capturar la pantalla, inyectar ratón/teclado y registrar atajos globales.
// Solo existe en sesiones Xorg; en Wayland puro no hay equivalente estándar (XWayland no ve el escritorio completo).
static unsafe class X
{
    const string X11 = "libX11.so.6", Xtst = "libXtst.so.6";

    [StructLayout(LayoutKind.Sequential)]
    public struct XImage
    {
        public int width, height, xoffset, format;
        public IntPtr data;
        public int byte_order, bitmap_unit, bitmap_bit_order, bitmap_pad, depth, bytes_per_line, bits_per_pixel;
    }

    public delegate int ErrorHandler(IntPtr display, IntPtr ev);

    [DllImport(X11)] public static extern IntPtr XOpenDisplay(string? name);
    [DllImport(X11)] public static extern int XCloseDisplay(IntPtr d);
    [DllImport(X11)] public static extern IntPtr XDefaultRootWindow(IntPtr d);
    [DllImport(X11)] public static extern int XDefaultScreen(IntPtr d);
    [DllImport(X11)] public static extern int XDisplayWidth(IntPtr d, int screen);
    [DllImport(X11)] public static extern int XDisplayHeight(IntPtr d, int screen);
    [DllImport(X11)] public static extern IntPtr XGetImage(IntPtr d, IntPtr drawable, int x, int y, uint w, uint h, ulong planeMask, int format);
    [DllImport(X11)] public static extern int XDestroyImage(IntPtr image);
    [DllImport(X11)] public static extern uint XKeysymToKeycode(IntPtr d, ulong keysym);
    [DllImport(X11)] public static extern ulong XStringToKeysym(string name);
    [DllImport(X11)] public static extern int XGrabKey(IntPtr d, int keycode, uint modifiers, IntPtr grabWindow, int ownerEvents, int pointerMode, int keyboardMode);
    [DllImport(X11)] public static extern int XUngrabKey(IntPtr d, int keycode, uint modifiers, IntPtr grabWindow);
    [DllImport(X11)] public static extern int XSelectInput(IntPtr d, IntPtr w, long mask);
    [DllImport(X11)] public static extern int XPending(IntPtr d);
    [DllImport(X11)] public static extern int XNextEvent(IntPtr d, byte* ev);
    [DllImport(X11)] public static extern int XFlush(IntPtr d);
    [DllImport(X11)] public static extern int XSync(IntPtr d, int discard);
    [DllImport(X11)] public static extern IntPtr XSetErrorHandler(ErrorHandler? h);
    [DllImport(Xtst)] public static extern int XTestFakeKeyEvent(IntPtr d, uint keycode, int press, ulong delay);
    [DllImport(Xtst)] public static extern int XTestFakeButtonEvent(IntPtr d, uint button, int press, ulong delay);
    [DllImport(Xtst)] public static extern int XTestFakeMotionEvent(IntPtr d, int screen, int x, int y, ulong delay);

    public static bool Available()
    {
        try
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) return false;
            var d = XOpenDisplay(null);
            if (d == IntPtr.Zero) return false;
            XCloseDisplay(d); return true;
        }
        catch { return false; }          // sin libX11 (Windows, servidor sin gráficos)
    }

    public static string SessionType() => Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") ?? "";

    // Los errores de X (p. ej. atajo ya ocupado) no deben cerrar el programa.
    static readonly ErrorHandler quiet = (_, _) => { LastError = true; return 0; };
    public static volatile bool LastError;
    static bool handlerSet;
    public static void InstallQuietHandler() { if (handlerSet) return; handlerSet = true; XSetErrorHandler(quiet); }

    // ---- Teclas: código de tecla virtual de Windows (lo que envía el visor) -> nombre de keysym de X ----
    static readonly Dictionary<int, string> vkNames = Build();
    static Dictionary<int, string> Build()
    {
        var m = new Dictionary<int, string>
        {
            [0x08] = "BackSpace", [0x09] = "Tab", [0x0D] = "Return", [0x10] = "Shift_L", [0x11] = "Control_L", [0x12] = "Alt_L", [0x13] = "Pause",
            [0x14] = "Caps_Lock", [0x1B] = "Escape", [0x20] = "space", [0x21] = "Prior", [0x22] = "Next", [0x23] = "End", [0x24] = "Home",
            [0x25] = "Left", [0x26] = "Up", [0x27] = "Right", [0x28] = "Down", [0x2C] = "Print", [0x2D] = "Insert", [0x2E] = "Delete",
            [0x5B] = "Super_L", [0x5C] = "Super_R", [0x5D] = "Menu", [0x6A] = "KP_Multiply", [0x6B] = "KP_Add", [0x6D] = "KP_Subtract",
            [0x6E] = "KP_Decimal", [0x6F] = "KP_Divide", [0x90] = "Num_Lock", [0x91] = "Scroll_Lock",
            [0xA0] = "Shift_L", [0xA1] = "Shift_R", [0xA2] = "Control_L", [0xA3] = "Control_R", [0xA4] = "Alt_L", [0xA5] = "Alt_R",
            [0xBA] = "semicolon", [0xBB] = "equal", [0xBC] = "comma", [0xBD] = "minus", [0xBE] = "period", [0xBF] = "slash", [0xC0] = "grave",
            [0xDB] = "bracketleft", [0xDC] = "backslash", [0xDD] = "bracketright", [0xDE] = "apostrophe", [0xE2] = "less"
        };
        for (int i = 0; i <= 9; i++) { m[0x30 + i] = i.ToString(); m[0x60 + i] = "KP_" + i; }
        for (char c = 'A'; c <= 'Z'; c++) m[c] = char.ToLowerInvariant(c).ToString();
        for (int i = 1; i <= 24; i++) m[0x6F + i] = "F" + i;
        return m;
    }

    // ext = tecla de la parte derecha o del bloque de navegación (Ctrl/Alt derechos, Enter del teclado numérico)
    public static string? KeysymName(int vk, bool ext)
    {
        if (!vkNames.TryGetValue(vk, out var n)) return null;
        if (ext) n = n switch { "Control_L" => "Control_R", "Alt_L" => "ISO_Level3_Shift", "Return" => "KP_Enter", "Shift_L" => "Shift_R", _ => n };
        return n;
    }

    public static IEnumerable<int> KnownVks => vkNames.Keys;
}

// Inyección de ratón y teclado con la extensión XTest (no necesita permisos especiales en Xorg).
public sealed class X11Injector : IDisposable
{
    readonly IntPtr dpy; readonly int screen; readonly object gate = new();
    readonly HashSet<uint> down = new(); readonly bool[] buttons = new bool[3];
    public Func<(int X, int Y, int W, int H)>? Monitor;     // monitor compartido, en coordenadas del escritorio

    public X11Injector()
    {
        dpy = X.XOpenDisplay(null);
        if (dpy == IntPtr.Zero) throw new InvalidOperationException("No se pudo abrir la pantalla X11");
        screen = X.XDefaultScreen(dpy);
    }

    // Posición normalizada (0..65535) dentro del monitor compartido.
    public void Move(int nx, int ny)
    {
        var (mx, my, mw, mh) = Monitor?.Invoke() ?? (0, 0, X.XDisplayWidth(dpy, screen), X.XDisplayHeight(dpy, screen));
        int x = mx + (int)Math.Round(nx / 65535.0 * Math.Max(0, mw - 1)), y = my + (int)Math.Round(ny / 65535.0 * Math.Max(0, mh - 1));
        lock (gate) { X.XTestFakeMotionEvent(dpy, screen, x, y, 0); X.XFlush(dpy); }
    }

    public void Button(int b, bool pressed)
    {
        if (b is < 0 or > 2) return;
        uint xb = b switch { 0 => 1u, 1 => 3u, _ => 2u };
        lock (gate) { buttons[b] = pressed; X.XTestFakeButtonEvent(dpy, xb, pressed ? 1 : 0, 0); X.XFlush(dpy); }
    }

    public void Wheel(int delta)
    {
        int steps = Math.Max(1, Math.Abs(delta) / 120); uint xb = delta > 0 ? 4u : 5u;
        lock (gate) { for (int i = 0; i < Math.Min(steps, 10); i++) { X.XTestFakeButtonEvent(dpy, xb, 1, 0); X.XTestFakeButtonEvent(dpy, xb, 0, 0); } X.XFlush(dpy); }
    }

    public void Key(bool pressed, int vk, bool ext)
    {
        var name = X.KeysymName(vk, ext); if (name is null) return;
        var sym = X.XStringToKeysym(name); if (sym == 0) return;
        lock (gate)
        {
            var code = X.XKeysymToKeycode(dpy, sym); if (code == 0) return;
            if (pressed) down.Add(code); else down.Remove(code);
            X.XTestFakeKeyEvent(dpy, code, pressed ? 1 : 0, 0); X.XFlush(dpy);
        }
    }

    // Al terminar la sesión no puede quedar ninguna tecla ni botón pulsado.
    public void ReleaseAll()
    {
        lock (gate)
        {
            foreach (var c in down) X.XTestFakeKeyEvent(dpy, c, 0, 0);
            down.Clear();
            for (int i = 0; i < 3; i++) if (buttons[i]) { X.XTestFakeButtonEvent(dpy, i switch { 0 => 1u, 1 => 3u, _ => 2u }, 0, 0); buttons[i] = false; }
            X.XFlush(dpy);
        }
    }

    public void Dispose() { try { ReleaseAll(); } catch { } X.XCloseDisplay(dpy); }
}
