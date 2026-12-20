using System.IO;
using System.Runtime.InteropServices;

namespace CleanDock;

/// <summary>
/// CleanDock's own sounds, made here from numbers (no recordings, nobody else's sounds).
/// </summary>
internal static class Sounds
{
    private const int Rate = 44100;
    private static byte[]? _crumple;

    /// <summary>Paper being crumpled, for files dropped on the Trash.</summary>
    public static void Crumple()
    {
        _crumple ??= MakeCrumple();
        // SND_MEMORY plays straight from the array, which stays alive in the field above.
        PlaySound(_crumple, IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT);
    }

    private static byte[]? _shutter;

    /// <summary>A camera's click, for screenshots.</summary>
    public static void Shutter()
    {
        _shutter ??= MakeShutter();
        PlaySound(_shutter, IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT);
    }

    private static byte[]? _chime;

    /// <summary>A soft bell, two notes, for the end of a pomodoro.</summary>
    public static void Chime()
    {
        _chime ??= MakeChime();
        PlaySound(_chime, IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT);
    }

    /// <summary>Two soft bell notes (a fifth apart), each with a few fading overtones, about 1.4 seconds.</summary>
    private static byte[] MakeChime()
    {
        var length = (int)(Rate * 1.4);
        var samples = new double[length];
        void Bell(double at, double pitch)
        {
            var start = (int)(at * Rate);
            for (var i = 0; start + i < length; i++)
            {
                var t = i / (double)Rate;
                var attack = Math.Min(1, t / 0.004);
                samples[start + i] += attack * (Math.Sin(2 * Math.PI * pitch * t) * Math.Exp(-t / 0.45)
                    + 0.35 * Math.Sin(2 * Math.PI * pitch * 2.01 * t) * Math.Exp(-t / 0.22)
                    + 0.12 * Math.Sin(2 * Math.PI * pitch * 3.02 * t) * Math.Exp(-t / 0.1));
            }
        }
        Bell(0.0, 880);
        Bell(0.28, 1318.5);
        var peak = samples.Max(Math.Abs);
        for (var i = 0; i < length; i++)
        {
            var edge = Math.Min(1, (length - i) / (Rate * 0.05));
            samples[i] = samples[i] / peak * 0.45 * edge;
        }
        return Wave(samples);
    }

    /// <summary>
    /// A small mechanical shutter, about a sixth of a second: the curtain opening and, a moment later, closing.
    /// Each is a short, bright tick (a burst of noise and a quickly fading ring) with a soft clack under it.
    /// </summary>
    private static byte[] MakeShutter()
    {
        var random = new Random(11);
        var length = (int)(Rate * 0.17);
        var samples = new double[length];

        void Tick(double at, double loudness, double ring)
        {
            var start = (int)(at * Rate);
            for (var i = 0; start + i < length; i++)
            {
                var t = i / (double)Rate;
                var noise = (random.NextDouble() * 2 - 1) * Math.Exp(-t / 0.0035);
                var tone = Math.Sin(2 * Math.PI * ring * t) * Math.Exp(-t / 0.006);
                var clack = Math.Sin(2 * Math.PI * 420 * t) * Math.Exp(-t / 0.012) * 0.5;
                samples[start + i] += loudness * (noise * 0.8 + tone * 0.55 + clack);
            }
        }

        Tick(0.004, 1.0, 2600);
        Tick(0.072, 0.75, 2100);

        var peak = samples.Max(Math.Abs);
        for (var i = 0; i < length; i++)
        {
            var edge = Math.Min(1, (length - i) / (Rate * 0.03));
            samples[i] = samples[i] / peak * 0.5 * edge;
        }
        return Wave(samples);
    }

    /// <summary>
    /// Two squeezes of a sheet of paper, about half a second: many short, bright crackles of noise, thicker in
    /// the middle of each squeeze, over a soft rustle. A fixed seed makes it sound the same every time.
    /// </summary>
    private static byte[] MakeCrumple()
    {
        var random = new Random(7);
        var length = (int)(Rate * 0.6);
        var samples = new double[length];

        // The rustle: quiet noise that swells with each squeeze.
        for (var i = 0; i < length; i++)
            samples[i] = (random.NextDouble() * 2 - 1) * 0.06 * Squeezes(i / (double)Rate);

        // The crackles: a few hundred tiny bursts, most of them soft, a few loud.
        for (var n = 0; n < 260; n++)
        {
            double t;
            do t = random.NextDouble() * 0.56; while (random.NextDouble() > Squeezes(t));
            var start = (int)(t * Rate);
            var size = (int)(Rate * (0.0015 + random.NextDouble() * 0.009));
            var loudness = Math.Pow(random.NextDouble(), 2.2) * (0.35 + 0.65 * Squeezes(t));
            for (var i = 0; i < size && start + i < length; i++)
            {
                var decay = Math.Exp(-5.0 * i / size);
                samples[start + i] += (random.NextDouble() * 2 - 1) * loudness * decay;
            }
        }

        // Paper is bright: keep the crisp middle and top (a band around 2–7 kHz), lose the rumble.
        samples = BandPass(samples, 3800, 0.6);

        // A gentle start and end, and not too loud.
        var peak = samples.Max(Math.Abs);
        for (var i = 0; i < length; i++)
        {
            var edge = Math.Min(1, Math.Min(i / (Rate * 0.004), (length - i) / (Rate * 0.06)));
            samples[i] = samples[i] / peak * 0.45 * edge;
        }
        return Wave(samples);
    }

    /// <summary>How busy the paper is at time t: two squeezes, the second a little shorter.</summary>
    private static double Squeezes(double t) =>
        Math.Max(Bump(t, 0.13, 0.085), 0.85 * Bump(t, 0.38, 0.07));

    private static double Bump(double t, double center, double width) =>
        Math.Exp(-Math.Pow((t - center) / width, 2));

    /// <summary>A plain band-pass filter (the usual "biquad" recipe).</summary>
    private static double[] BandPass(double[] input, double frequency, double q)
    {
        var w = 2 * Math.PI * frequency / Rate;
        var alpha = Math.Sin(w) / (2 * q);
        var a0 = 1 + alpha;
        double b0 = alpha / a0, b2 = -alpha / a0, a1 = -2 * Math.Cos(w) / a0, a2 = (1 - alpha) / a0;
        var output = new double[input.Length];
        double x1 = 0, x2 = 0, y1 = 0, y2 = 0;
        for (var i = 0; i < input.Length; i++)
        {
            var y = b0 * input[i] + b2 * x2 - a1 * y1 - a2 * y2;
            x2 = x1; x1 = input[i];
            y2 = y1; y1 = y;
            output[i] = y;
        }
        return output;
    }

    /// <summary>16-bit mono WAV, as Windows plays it.</summary>
    private static byte[] Wave(double[] samples)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var dataBytes = samples.Length * 2;
        writer.Write("RIFF"u8);
        writer.Write(36 + dataBytes);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);       // PCM
        writer.Write((short)1);       // mono
        writer.Write(Rate);
        writer.Write(Rate * 2);       // bytes per second
        writer.Write((short)2);       // bytes per sample
        writer.Write((short)16);      // bits
        writer.Write("data"u8);
        writer.Write(dataBytes);
        foreach (var s in samples) writer.Write((short)Math.Clamp(Math.Round(s * short.MaxValue), short.MinValue, short.MaxValue));
        writer.Flush();
        return stream.ToArray();
    }

    private const uint SND_ASYNC = 0x0001;
    private const uint SND_NODEFAULT = 0x0002;
    private const uint SND_MEMORY = 0x0004;

    [DllImport("winmm.dll")]
    private static extern bool PlaySound(byte[] sound, IntPtr module, uint flags);
}
