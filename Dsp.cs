using System.Reflection;
using NAudio.Wave;

namespace AudioLan;

public static class Dsp
{
    // Limitador suave: deja pasar hasta 0.8 sin tocar y comprime con suavidad lo que lo supera, sin pasar de 1.0.
    public static float Soft(float x)
    {
        float a = Math.Abs(x);
        if (a <= 0.8f) return x;
        float y = 0.8f + 0.2f * MathF.Tanh((a - 0.8f) / 0.2f);
        return x < 0 ? -y : y;
    }

    // Máscara de canales de un formato de varios canales (orden de bits de WAVE). 0 = desconocida.
    public static int ChannelMask(WaveFormat wf)
    {
        if (wf is WaveFormatExtensible ext)
        {
            try
            {
                var f = typeof(WaveFormatExtensible).GetField("dwChannelMask", BindingFlags.NonPublic | BindingFlags.Instance);
                if (f?.GetValue(ext) is int m && m != 0) return m;
            }
            catch { }
        }
        return 0;
    }

    public static int DefaultMask(int channels) => channels switch
    {
        3 => 0x7, 4 => 0x33, 5 => 0x37, 6 => 0x3F, 7 => 0x13F, 8 => 0x63F, _ => 0
    };

    // Coeficientes (izquierda, derecha) de cada canal, en el orden en que llegan en el flujo.
    public static (float L, float R)[] Coefficients(int channels, int mask)
    {
        if (channels == 1) return new[] { (1f, 1f) };
        if (mask == 0 || System.Numerics.BitOperations.PopCount((uint)mask) != channels) mask = DefaultMask(channels);
        var list = new List<(float, float)>();
        if (mask == 0)                                      // formato raro: los dos primeros son L/R y el resto se mezcla suave
        {
            for (int i = 0; i < channels; i++) list.Add(i == 0 ? (1f, 0f) : i == 1 ? (0f, 1f) : (0.4f, 0.4f));
            return list.ToArray();
        }
        for (int bit = 0; bit < 32 && list.Count < channels; bit++)
        {
            if ((mask & (1 << bit)) == 0) continue;
            list.Add((1 << bit) switch
            {
                0x1 => (1f, 0f),            // frontal izquierdo
                0x2 => (0f, 1f),            // frontal derecho
                0x4 => (0.707f, 0.707f),    // central (diálogos)
                0x8 => (0.35f, 0.35f),      // graves (LFE)
                0x10 or 0x200 => (0.6f, 0f),   // trasero / lateral izquierdo
                0x20 or 0x400 => (0f, 0.6f),   // trasero / lateral derecho
                0x40 => (0.7f, 0f),
                0x80 => (0f, 0.7f),
                0x100 => (0.5f, 0.5f),
                _ => (0.4f, 0.4f)
            });
        }
        return list.ToArray();
    }
}

// Convierte N canales a estéreo conservando el central y los traseros (sin perder diálogos).
public class DownmixProvider : ISampleProvider
{
    readonly ISampleProvider src; readonly int ch; readonly (float L, float R)[] k; float[] tmp = new float[0];
    public WaveFormat WaveFormat { get; }
    public DownmixProvider(ISampleProvider src, int channelMask)
    {
        this.src = src; ch = src.WaveFormat.Channels; k = Dsp.Coefficients(ch, channelMask);
        WaveFormat = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(src.WaveFormat.SampleRate, 2);
    }
    public int Read(float[] buffer, int offset, int count)
    {
        int frames = count / 2;
        if (tmp.Length < frames * ch) tmp = new float[frames * ch];
        int got = src.Read(tmp, 0, frames * ch) / ch;
        for (int i = 0; i < got; i++)
        {
            float l = 0, r = 0;
            for (int c = 0; c < ch; c++) { float v = tmp[i * ch + c]; l += v * k[c].L; r += v * k[c].R; }
            buffer[offset + 2 * i] = l; buffer[offset + 2 * i + 1] = r;
        }
        return got * 2;
    }
}

public class GainLimiterProvider : ISampleProvider
{
    readonly ISampleProvider src;
    public volatile float Gain = 1f;
    public WaveFormat WaveFormat => src.WaveFormat;
    public GainLimiterProvider(ISampleProvider src) { this.src = src; }
    public int Read(float[] buffer, int offset, int count)
    {
        int n = src.Read(buffer, offset, count); float g = Gain;
        for (int i = 0; i < n; i++) buffer[offset + i] = Dsp.Soft(buffer[offset + i] * g);
        return n;
    }
}

// Espera a tener un colchón de audio antes de reproducir y vuelve a esperarlo si se vacía:
// evita los chasquidos al empezar y con los tirones de la red.
public class JitterBufferProvider : IWaveProvider
{
    readonly BufferedWaveProvider buf; readonly int preBytes; bool playing;
    public int Underruns;                                   // veces que se vació el colchón y hubo que volver a llenarlo (cada una es un corte)
    public WaveFormat WaveFormat => buf.WaveFormat;
    public JitterBufferProvider(BufferedWaveProvider buf, int preBytes) { this.buf = buf; this.preBytes = preBytes; }
    public int Read(byte[] b, int off, int count)
    {
        if (!playing)
        {
            if (buf.BufferedBytes >= preBytes) playing = true;
            else { Array.Clear(b, off, count); return count; }
        }
        int n = buf.Read(b, off, count);
        if (n < count) { Array.Clear(b, off + n, count - n); playing = false; Underruns++; }
        return count;
    }
}
