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

        var m = Pulse.ParseMedia("spotify\tPlaying\tM83\tMidnight City\n");
        Check("música: Spotify / Playing / M83 / Midnight City", m is { App: "Spotify", Status: "Playing", Artist: "M83", Title: "Midnight City" });
        var m2 = Pulse.ParseMedia("firefox.instance123\tPaused\t\tVídeo con\ttabulador\n");
        Check("música: título con tabulador y sin artista", m2 is { App: "Firefox", Status: "Paused", Artist: null, Title: "Vídeo con\ttabulador" });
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

        Console.WriteLine(fails == 0 ? "Todo correcto." : $"{fails} comprobación(es) fallaron.");
        return fails == 0 ? 0 : 1;
    }
}
