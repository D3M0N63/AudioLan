using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace AudioLan;

// Con dos o más audífonos conectados, lo que suena en la salida predeterminada se copia a los demás.
public class HeadphoneService : BackgroundService
{
    readonly AudioReceiver receiver;
    public HeadphoneService(AudioReceiver receiver) { this.receiver = receiver; }

    // Nombres de los audífonos detectados (para mostrarlos en Ajustes).
    public static List<string> Detected()
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            var names = new List<string>();
            foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                using (d) if (IsHeadphone(d)) names.Add(d.FriendlyName);
            return names;
        }
        catch { return new(); }
    }

    static object? Prop(MMDevice d, string guid, int pid)
    {
        var key = new PropertyKey(new Guid(guid), pid);
        return d.Properties.Contains(key) ? d.Properties[key].Value : null;
    }

    static bool IsHeadphone(MMDevice d)
    {
        try
        {
            var bus = Prop(d, "a45c254e-df1c-4efd-8020-67d146a850e0", 24) as string;
            if (string.Equals(bus, "BTHHFENUM", StringComparison.OrdinalIgnoreCase)) return false;   // canal de llamadas Bluetooth: es el mismo audífono otra vez
            var form = Convert.ToInt32(Prop(d, "1da5d803-d492-4edd-8c23-e0c0ffee7f0e", 0) ?? -1);
            // 3 = audífonos, 5 = audífonos con micrófono. Muchos audífonos USB se anuncian como «altavoces» (1).
            return form is 3 or 5 || form == 1 && string.Equals(bus, "USB", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        Mirror? mirror = null;
        string? lastDefault = null, lastError = null;
        using var en = new MMDeviceEnumerator();
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var def = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                // Al conectar un audífono, Windows suele cambiar la salida predeterminada: lo que se recibe de otras PCs debe seguirla.
                if (lastDefault is not null && lastDefault != def.ID) receiver.Restart();
                lastDefault = def.ID;

                var ids = new List<string>();
                if (SettingsStore.Current.AllHeadphones != false)
                    foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                        using (d) if (IsHeadphone(d)) ids.Add(d.ID);
                var targets = ids.Count >= 2 ? ids.Where(i => i != def.ID).OrderBy(i => i).ToList() : new();
                var plan = targets.Count == 0 ? "" : def.ID + "|" + string.Join("|", targets);

                if (mirror is not null && (mirror.Plan != plan || mirror.Failed)) { mirror.Dispose(); mirror = null; }
                if (mirror is null && plan != "")
                {
                    mirror = new Mirror(plan, def.ID, targets);
                    Diag.Log($"audífonos: {ids.Count} conectados, el sonido sale por todos");
                    lastError = null;
                }
                mirror?.Follow(def);
            }
            catch (Exception e)
            {
                mirror?.Dispose(); mirror = null;
                var msg = $"audífonos: {e.GetType().Name}: {e.Message}";
                if (msg != lastError) { lastError = msg; Diag.Log(msg); }
            }
            try { await Task.Delay(1000, ct); } catch { break; }
        }
        mirror?.Dispose();
    }

    // Captura la salida 'source' y la reproduce en cada salida de 'targets'.
    public sealed class Mirror : IDisposable
    {
        class Out { public MMDevice Device = null!; public BufferedWaveProvider Buf = null!; public WasapiOut Player = null!; }

        readonly MMDeviceEnumerator en = new();
        readonly List<Out> outs = new();
        readonly MMDevice src;
        readonly WasapiLoopbackCapture cap;
        float? volume; volatile bool muted;
        public string Plan { get; }
        public volatile bool Failed;

        public Mirror(string plan, string source, IReadOnlyList<string> targets)
        {
            Plan = plan;
            src = en.GetDevice(source);
            cap = new WasapiLoopbackCapture(src);
            try
            {
                var wf = cap.WaveFormat;
                foreach (var id in targets)
                {
                    var o = new Out { Device = en.GetDevice(id) };
                    o.Buf = new BufferedWaveProvider(wf) { BufferDuration = TimeSpan.FromSeconds(1), DiscardOnBufferOverflow = true };   // si no llega nada, silencio
                    ISampleProvider sp = o.Buf.ToSampleProvider();
                    if (wf.Channels != 2) sp = new DownmixProvider(sp, Dsp.ChannelMask(wf));
                    int rate = o.Device.AudioClient.MixFormat.SampleRate;
                    if (wf.SampleRate != rate) sp = new WdlResamplingSampleProvider(sp, rate);
                    o.Player = new WasapiOut(o.Device, AudioClientShareMode.Shared, true, 50);
                    o.Player.PlaybackStopped += (_, e) => { if (e.Exception is not null) Failed = true; };
                    outs.Add(o);
                    o.Player.Init(sp.ToWaveProvider());
                    o.Player.Play();
                }
                var trash = new byte[wf.AverageBytesPerSecond];
                cap.DataAvailable += (_, e) =>
                {
                    if (muted) return;
                    foreach (var o in outs)
                    {
                        // Cada salida tiene su propio reloj: si una se atrasa, se recorta para no acumular retraso.
                        if (o.Buf.BufferedDuration.TotalMilliseconds > 180)
                        {
                            int drop = (o.Buf.BufferedBytes - wf.AverageBytesPerSecond / 20) / wf.BlockAlign * wf.BlockAlign;
                            if (drop > 0) o.Buf.Read(trash, 0, Math.Min(drop, trash.Length));
                        }
                        o.Buf.AddSamples(e.Buffer, 0, e.BytesRecorded);
                    }
                };
                cap.RecordingStopped += (_, e) => { if (e.Exception is not null) Failed = true; };
                cap.StartRecording();
            }
            catch { Dispose(); throw; }
        }

        // El silencio de la salida principal se aplica a todos; el volumen se copia solo cuando se mueve, para respetar el de cada audífono.
        public void Follow(MMDevice source)
        {
            muted = source.AudioEndpointVolume.Mute;
            float v = source.AudioEndpointVolume.MasterVolumeLevelScalar;
            if (volume is { } old && Math.Abs(old - v) > 0.005f)
                foreach (var o in outs) o.Device.AudioEndpointVolume.MasterVolumeLevelScalar = v;
            volume = v;
        }

        public void Dispose()
        {
            try { cap.StopRecording(); } catch { }
            try { cap.Dispose(); } catch { }
            foreach (var o in outs)
            {
                try { o.Player.Dispose(); } catch { }
                o.Device.Dispose();
            }
            outs.Clear();
            src.Dispose(); en.Dispose();
        }
    }
}
