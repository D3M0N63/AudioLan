namespace AudioLan;

// `audiolan --selftest`: comprueba los lectores de la salida de pactl/playerctl con muestras reales, sin tocar el sonido.
static class SelfTest
{
    static int fails;
    static void Check(string name, bool ok) { Console.WriteLine((ok ? "  ok   " : "  FALLA ") + name); if (!ok) fails++; }

    public static int Run()
    {
        Check("volumen 65 %", Pulse.ParseVolume("Volume: front-left: 42598 /  65% / -11.23 dB,   front-right: 42598 /  65% / -11.23 dB\n        balance 0.00") == 65);
        Check("volumen 100 %", Pulse.ParseVolume("Volume: mono: 65536 / 100% / 0.00 dB") == 100);
        Check("volumen sin dato", Pulse.ParseVolume("nada") is null);
        Check("silencio sí", Pulse.ParseMute("Mute: yes"));
        Check("silencio no", !Pulse.ParseMute("Mute: no"));

        const string inputs = """
        [
          {"index": 12, "mute": false, "corked": false, "volume": {"front-left": {"value": 39321, "value_percent": "60%", "db": "-13.3 dB"}, "front-right": {"value": 39321, "value_percent": "60%", "db": "-13.3 dB"}},
           "properties": {"application.name": "Firefox", "application.process.binary": "firefox", "media.name": "Audio Stream"}},
          {"index": 15, "mute": true, "corked": true, "volume": {"mono": {"value": 65536, "value_percent": "100%", "db": "0.00 dB"}},
           "properties": {"application.name": "Spotify", "application.process.binary": "spotify"}},
          {"index": 16, "mute": false, "corked": false, "volume": {"mono": {"value": 32768, "value_percent": "50%", "db": "-18 dB"}},
           "properties": {"application.name": "Firefox", "application.process.binary": "firefox"}}
        ]
        """;
        var apps = Pulse.ParseApps(inputs);
        Check("2 programas (Firefox agrupa 2 entradas)", apps.Count == 2);
        var ff = apps.FirstOrDefault(a => a.Id == "firefox");
        Check("Firefox: nombre, volumen máximo 60, suena", ff is { Name: "Firefox", Volume: 60, Muted: false, Playing: true });
        var sp = apps.FirstOrDefault(a => a.Id == "spotify");
        Check("Spotify: silenciado y en pausa", sp is { Volume: 100, Muted: true, Playing: false });
        Check("JSON roto no falla", Pulse.ParseApps("esto no es json").Count == 0);

        var m = Pulse.ParseMedia("spotify\tPlaying\tM83\tHurry Up, We're Dreaming\t83000000\t243000000\tMidnight City\n");
        Check("música: Spotify / Playing / M83 / Midnight City", m is { App: "Spotify", Status: "Playing", Artist: "M83", Title: "Midnight City", Album: "Hurry Up, We're Dreaming", Position: 83, Duration: 243 });
        var m2 = Pulse.ParseMedia("firefox.instance123\tPaused\t\t\t\t\tVídeo con\ttabulador\n");
        Check("música: título con tabulador y sin artista", m2 is { App: "Firefox", Status: "Paused", Artist: null, Album: null, Duration: null, Title: "Vídeo con\ttabulador" });
        Check("música: sin reproductor", Pulse.ParseMedia("") is null);

        var pcm = new byte[] { 0x00, 0x40, 0x00, 0xC0 };           // +16384, -16384
        Pcm.ApplyGain(pcm, 4, 1f);
        Check("ganancia 1x no cambia", pcm[0] == 0x00 && pcm[1] == 0x40);
        Pcm.ApplyGain(pcm, 4, 1.5f);
        int a = (short)(pcm[0] | pcm[1] << 8), b = (short)(pcm[2] | pcm[3] << 8);
        Check("ganancia 1.5x sube, simétrica y sin desbordar", a > 16384 && a <= 32767 && b < -16384 && a == -b);
        var loud = new byte[] { 0xFF, 0x7F };
        Pcm.ApplyGain(loud, 2, 3f);
        Check("ganancia fuerte no desborda", (short)(loud[0] | loud[1] << 8) is > 28000 and <= 32767);

        // atajos
        Check("combo Ctrl+Alt+PageUp", Combo.TryParse("Ctrl+Alt+PageUp", out var m1, out var k1) && m1 == (Combo.Ctrl | Combo.Alt) && k1 == "Prior");
        Check("combo D5 y F12", Combo.TryParse("Alt+D5", out _, out var k2) && k2 == "5" && Combo.TryParse("Ctrl+f12", out _, out var k3) && k3 == "F12");
        Check("combo sin Ctrl/Alt se rechaza", !Combo.TryParse("Shift+A", out _, out _) && !Combo.TryParse("A", out _, out _) && !Combo.TryParse("Ctrl+Raro", out _, out _));
        Check("todos los atajos por defecto son válidos", HotkeyService.Defs.All(d => Combo.TryParse(d.Default, out _, out _)));

        // teclas virtuales de Windows -> keysym
        Check("VK letras/números/F/flechas", X.KeysymName('A', false) == "a" && X.KeysymName(0x35, false) == "5" && X.KeysymName(0x7B, false) == "F12" && X.KeysymName(0x25, true) == "Left");
        Check("VK Ctrl derecho y Enter numérico", X.KeysymName(0xA2, true) == "Control_R" && X.KeysymName(0x0D, true) == "KP_Enter" && X.KeysymName(0xFF, false) is null);

        // monitores (xrandr --listmonitors)
        var mon = CaptureTarget.ParseXrandr("Monitors: 2\n 0: +HDMI-1 1280/340x1024/270+1920+0  HDMI-1\n 1: +*eDP-1 1920/344x1080/194+0+0  eDP-1\n");
        Check("xrandr: principal primero y geometría", mon.Count == 2 && mon[0] == new Rect(0, 0, 1920, 1080) && mon[1] == new Rect(1920, 0, 1280, 1024));
        Check("xrandr: texto vacío", CaptureTarget.ParseXrandr("").Count == 0);

        // JPEG por bloques: codifica un trozo de un búfer BGRA y se decodifica con el color y tamaño correctos
        var px = new byte[64 * 64 * 4]; for (int i = 0; i < px.Length; i += 4) { px[i] = 0; px[i + 1] = 0; px[i + 2] = 255; px[i + 3] = 255; }   // rojo
        var jpg = ScreenGrab.EncodeJpeg(px, 64 * 4, 16, 8, 32, 40, 72);
        using (var dec = SkiaSharp.SKBitmap.Decode(jpg))
        { var c = dec.GetPixel(10, 10); Check("JPEG de bloque: 32x40 y rojo", dec.Width == 32 && dec.Height == 40 && c.Red > 220 && c.Green < 40 && c.Blue < 40); }

        // actualizaciones
        using (var doc = System.Text.Json.JsonDocument.Parse("""{"draft":false,"prerelease":false,"tag_name":"v9.9.9","assets":[{"name":"audiolan_9.9.9_amd64.deb","browser_download_url":"https://github.com/D3M0N63/AudioLan/releases/download/v9.9.9/audiolan_9.9.9_amd64.deb"},{"name":"audiolan_9.9.9_amd64.deb.sha256","browser_download_url":"https://github.com/D3M0N63/AudioLan/releases/download/v9.9.9/audiolan_9.9.9_amd64.deb.sha256"}]}"""))
            Check("release válida con .deb y .sha256", LinuxUpdate.Parse(doc.RootElement) is { } l && l.V == new Version(9, 9, 9));
        using (var doc = System.Text.Json.JsonDocument.Parse("""{"draft":false,"prerelease":false,"tag_name":"v9.9.9","assets":[{"name":"audiolan_9.9.9_amd64.deb","browser_download_url":"https://evil.example/audiolan_9.9.9_amd64.deb"},{"name":"audiolan_9.9.9_amd64.deb.sha256","browser_download_url":"https://evil.example/x.sha256"}]}"""))
            Check("release con URL ajena se rechaza", LinuxUpdate.Parse(doc.RootElement) is null);

        Console.WriteLine(fails == 0 ? "Todo correcto." : $"{fails} comprobación(es) fallaron.");
        return fails == 0 ? 0 : 1;
    }
}
