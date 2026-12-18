using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace AudioLan;

// Puente entre el agente (que corre sin ventana) y la interfaz.
public static class UiBridge
{
    public static int Port; public static string Token = ""; public static bool StartMinimized;
    public static Func<string, Task<bool>>? AskConsent;                 // pide permiso en esta PC antes de ceder el escritorio
    public static Func<string, Action, IDisposable?>? ShowBanner;       // aviso permanente mientras alguien controla esta PC
    public static Action<string, string, int?>? Osd;                    // aviso breve en pantalla (atajos)
    public static PeerStore? Peers;
    public static Action Quit = () => Environment.Exit(0);
    public static event Action? ShowRequested;
    public static void RequestShow() => ShowRequested?.Invoke();
}

// Misma paleta que la versión de Windows: neutros azulados + ámbar como único acento.
public static class T
{
    static IBrush B(string hex) => new SolidColorBrush(Color.Parse(hex));
    // Paleta de «rack de estudio»: la misma que la de Windows (chasis grafito con matiz verdoso; verde, ámbar y rojo como los LED de un medidor).
    public static readonly IBrush Bg = B("#0E1215"), Card = B("#151B1F"), Edge = B("#252E34"), Field = B("#0B0F12"), Text = B("#E4E9EB"),
        Muted = B("#86949C"), Hover = B("#1F2930"), Accent = B("#F2A33C"), AccentHover = B("#F7B862"), AccentText = B("#201608"),
        Good = B("#5CC98B"), Bad = B("#E5645A"), Transparent = Brushes.Transparent;

    public const string Play = "M8,5 L19,12 L8,19 Z", Pause = "M7,5 H11 V19 H7 Z M13,5 H17 V19 H13 Z",
        Prev = "M6,5 H8 V19 H6 Z M20,5 V19 L9,12 Z", Next = "M16,5 H18 V19 H16 Z M4,5 L15,12 L4,19 Z",
        Speaker = "M3,9 H7 L12,5 V19 L7,15 H3 Z", Waves = "M15,9 Q17.5,12 15,15 M17.5,6.5 Q22,12 17.5,17.5",
        SpeakerOn = "M3,9 H7 L12,5 V19 L7,15 H3 Z M15.5,9 Q18,12 15.5,15 M18.5,6.5 Q22.5,12 18.5,17.5", SpeakerOff = "M3,9 H7 L12,5 V19 L7,15 H3 Z M16,9.5 L22,14.5 M22,9.5 L16,14.5", Cross = "M15,9 L21,15 M21,9 L15,15", Close = "M6,6 L18,18 M18,6 L6,18";

    public static TextBlock Label(string text, double size = 13, FontWeight? weight = null, IBrush? brush = null) =>
        new() { Text = text, FontSize = size, FontWeight = weight ?? FontWeight.Normal, Foreground = brush ?? Text, TextTrimming = TextTrimming.CharacterEllipsis };

    public static Avalonia.Controls.Shapes.Path Icon(string data, IBrush brush, double size = 16, bool stroke = false) => new()
    {
        Data = Geometry.Parse(data), Width = size, Height = size, Stretch = Stretch.Uniform,
        Fill = stroke ? null : brush, Stroke = brush, StrokeThickness = stroke ? 1.8 : 1, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round
    };

    public static Button Btn(string text, bool primary = false, double height = 38)
    {
        var b = new Button
        {
            Content = text, Height = height, CornerRadius = new CornerRadius(6), FontSize = 13, FontWeight = FontWeight.SemiBold,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch, BorderThickness = new Thickness(1), Cursor = new Cursor(StandardCursorType.Hand)
        };
        Style(b, primary); return b;
    }

    public static void Style(Button b, bool primary)
    {
        b.Background = primary ? Accent : Field; b.Foreground = primary ? AccentText : Text; b.BorderBrush = primary ? Accent : Edge;
        b.Resources["ButtonBackgroundPointerOver"] = primary ? AccentHover : Hover; b.Resources["ButtonForegroundPointerOver"] = primary ? AccentText : Text;
        b.Resources["ButtonBorderBrushPointerOver"] = primary ? AccentHover : Edge;
        b.Resources["ButtonBackgroundPressed"] = primary ? AccentHover : Hover; b.Resources["ButtonForegroundPressed"] = primary ? AccentText : Text;
        b.Resources["ButtonBorderBrushPressed"] = primary ? AccentHover : Edge;
    }

    // Botón redondo con un icono dentro.
    public static Button IconBtn(string data, double box = 36, bool primary = false, bool stroke = false)
    {
        var b = new Button
        {
            Width = box, Height = box, CornerRadius = new CornerRadius(box / 2), Padding = new Thickness(0), BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Cursor = new Cursor(StandardCursorType.Hand),
            Content = Icon(data, primary ? AccentText : Text, box * 0.45, stroke)
        };
        b.Background = primary ? Accent : Transparent;
        b.Resources["ButtonBackgroundPointerOver"] = primary ? AccentHover : Hover; b.Resources["ButtonBackgroundPressed"] = primary ? AccentHover : Hover;
        return b;
    }

    public static void SetIcon(Button b, string data, IBrush brush, double box, bool stroke = false) => b.Content = Icon(data, brush, box * 0.45, stroke);

    public static Border CardBox(Control content, double pad = 20) => new()
    {
        Background = Card, BorderBrush = Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(pad), Child = content
    };

    // Control de volumen: pista gruesa con relleno ámbar y tirador completo (el alto mínimo evita que se corte).
    public static Slider Slide(double max = 100) => new()
    {
        Minimum = 0, Maximum = max, MinHeight = 34, Height = 34, VerticalAlignment = VerticalAlignment.Center, Foreground = Accent,
        Resources =
        {
            ["SliderTrackThemeHeight"] = 6.0, ["SliderHorizontalThumbWidth"] = 18.0, ["SliderHorizontalThumbHeight"] = 18.0,
            ["SliderTrackValueFill"] = Accent, ["SliderTrackValueFillPointerOver"] = AccentHover, ["SliderTrackValueFillPressed"] = AccentHover,
            ["SliderTrackValueFillDisabled"] = Accent,
            ["SliderTrackFill"] = B("#252E34"), ["SliderTrackFillPointerOver"] = B("#252E34"), ["SliderTrackFillPressed"] = B("#252E34"),
            ["SliderThumbBackground"] = B("#F5F6F8"), ["SliderThumbBackgroundPointerOver"] = Brushes.White, ["SliderThumbBackgroundPressed"] = Brushes.White,
            ["SliderContainerBackground"] = Brushes.Transparent, ["SliderContainerBackgroundPointerOver"] = Brushes.Transparent, ["SliderContainerBackgroundPressed"] = Brushes.Transparent
        }
    };

    // Botón de un control segmentado: el elegido va en ámbar, el resto transparente.
    public static void SegStyle(Button b, bool on)
    {
        b.Background = on ? Accent : Transparent; b.Foreground = on ? AccentText : Muted; b.BorderThickness = new Thickness(0);
        b.Resources["ButtonBackgroundPointerOver"] = on ? AccentHover : Hover; b.Resources["ButtonForegroundPointerOver"] = on ? AccentText : Text;
        b.Resources["ButtonBackgroundPressed"] = on ? AccentHover : Hover; b.Resources["ButtonForegroundPressed"] = on ? AccentText : Text;
    }

    public static Button SegBtn(string text) => new()
    {
        Content = text, Height = 34, CornerRadius = new CornerRadius(8), FontSize = 13, FontWeight = FontWeight.SemiBold, Margin = new Thickness(2),
        HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        Cursor = new Cursor(StandardCursorType.Hand), Background = Transparent, BorderThickness = new Thickness(0)
    };

    public static Border SegBox(Control inner) => new() { Background = Field, BorderBrush = Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(2), Child = inner };

    // Botón de texto sin marco, para acciones secundarias.
    public static void Ghost(Button b)
    {
        b.Background = Transparent; b.Foreground = Muted; b.BorderThickness = new Thickness(0);
        b.Resources["ButtonBackgroundPointerOver"] = Field; b.Resources["ButtonForegroundPointerOver"] = Text;
        b.Resources["ButtonBackgroundPressed"] = Field; b.Resources["ButtonForegroundPressed"] = Text;
    }

    public static Border Dot(IBrush b, double size = 8) => new() { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = b, VerticalAlignment = VerticalAlignment.Center };

    public static TextBox Input(string hint) => new()
    {
        Watermark = hint, Height = 40, Background = Field, BorderBrush = Edge, Foreground = Text, CornerRadius = new CornerRadius(10),
        Padding = new Thickness(12, 9), VerticalContentAlignment = VerticalAlignment.Center, FontSize = 13
    };

    public static Bitmap Logo { get; } = new(AssetLoader.Open(new Uri("avares://audiolan/Assets/icon.png")));
}
