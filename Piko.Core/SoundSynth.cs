using System.Text;

namespace Piko.Core;

public enum SoundPack { Off, Red, Brown, Blue, Black, Pop, Typewriter, Arcade }
public enum SoundEvent { Key, Release, Click }

/// Makes the typing sounds from scratch. Port of SoundSynth.swift.
public static class SoundSynth
{
    const double Rate = 44100;
    public const int Variants = 8;

    public static bool IsKeyboard(SoundPack pack) => pack is SoundPack.Red or SoundPack.Brown or SoundPack.Blue or SoundPack.Black;

    readonly record struct Ring(double At, double Hz, double Decay, double Gain);
    readonly record struct Hit(double At, double Bright, double Decay, double Gain);
    sealed record Recipe(double Length, double Level, Ring[] Rings, Hit[] Hits);

    static Recipe? For(SoundPack pack, SoundEvent sound)
    {
        var down = sound == SoundEvent.Key;
        double t;
        switch (pack, sound == SoundEvent.Release)
        {
            case (SoundPack.Red, false):
                t = down ? 0.006 : 0;
                return new(0.09, 0.40, [new(t, 132, 62, 1), new(t, 292, 95, 0.45), new(t, 655, 230, 0.1)], [new(t, 0.07, 300, 1.4)]);
            case (SoundPack.Red, true):
                return new(0.045, 0.17, [new(0, 350, 180, 0.6)], [new(0, 0.1, 260, 1)]);
            case (SoundPack.Brown, false):
                t = down ? 0.017 : 0;
                Ring[] bump = down ? [new(0, 540, 260, 0.55)] : [];
                Hit[] tick = down ? [new(0, 0.2, 520, 0.8)] : [];
                return new(0.11, 0.52, [.. bump, new(t, 218, 58, 0.9), new(t, 505, 115, 0.65), new(t, 1390, 270, 0.28)], [.. tick, new(t, 0.24, 230, 1.1)]);
            case (SoundPack.Brown, true):
                return new(0.055, 0.24, [new(0, 640, 150, 0.7), new(0, 1500, 260, 0.25)], [new(0, 0.25, 320, 0.8)]);
            case (SoundPack.Blue, false):
                t = down ? 0.024 : 0;
                Ring[] click = down ? [new(0, 4150, 300, 0.85), new(0, 6850, 430, 0.5)] : [];
                Hit[] snap = down ? [new(0, 0.95, 700, 0.9)] : [];
                return new(0.12, 0.55, [.. click, new(t, 2750, 210, 0.55), new(t, 1580, 140, 0.3), new(t, 240, 90, 0.35)], [.. snap, new(t, 0.7, 420, 0.7)]);
            case (SoundPack.Blue, true):
                return new(0.07, 0.38, [new(0.004, 3650, 330, 0.8), new(0.004, 5900, 440, 0.35), new(0.004, 700, 190, 0.2)], [new(0.004, 0.85, 620, 0.7)]);
            case (SoundPack.Black, false):
                t = down ? 0.007 : 0;
                return new(0.18, 0.66, [new(t, 74, 28, 1.15), new(t, 151, 40, 0.75), new(t, 338, 120, 0.2)], [new(t, 0.035, 150, 1.7)]);
            case (SoundPack.Black, true):
                return new(0.07, 0.26, [new(0, 168, 85, 0.9)], [new(0, 0.06, 200, 1.1)]);
            case (SoundPack.Pop, false):
                return new(0.08, 0.5, [], []);
            case (SoundPack.Typewriter, false):
                return new(0.14, 0.6, [new(0, 1870, 85, 0.35), new(0, 3140, 110, 0.25), new(0.012, 158, 55, 0.8)], [new(0, 0.65, 330, 1.1), new(0.012, 0.2, 180, 0.9)]);
            case (SoundPack.Arcade, false):
                return new(0.07, 0.32, [], []);
            default:
                return null;
        }
    }

    /// A 16-bit mono WAV.
    public static byte[] Wav(SoundPack pack, SoundEvent sound, int variant = 0) => Encode(Samples(pack, sound, variant));

    static double[] Samples(SoundPack pack, SoundEvent sound, int variant)
    {
        if (For(pack, sound) is not { } r) return [];
        var seed = unchecked(0x9E3779B97F4A7C15UL + (ulong)(variant * 7919 + 1));
        double Noise()
        {
            seed ^= seed << 13;
            seed ^= seed >> 7;
            seed ^= seed << 17;
            return (double)(seed % 20001) / 10000 - 1;
        }
        for (var i = 0; i < 8; i++) Noise();
        var tune = 1 + Noise() * 0.075;
        var weight = 1 + Noise() * 0.18;
        var late = Math.Abs(Noise()) * 0.0015;
        var count = (int)(r.Length * Rate);
        var output = new double[count];
        var click = sound == SoundEvent.Click;
        if (pack is SoundPack.Pop or SoundPack.Arcade)
        {
            var phase = 0.0;
            for (var i = 0; i < count; i++)
            {
                var k = i / Rate / r.Length;
                phase += (pack == SoundPack.Pop ? 2 * Math.PI * ((click ? 430 : 620) + 760 * k) : (click ? 1320 : 880) * (k < 0.5 ? 1 : 1.5)) * tune / Rate;
                output[i] = pack == SoundPack.Pop
                    ? Math.Sin(phase) * Math.Sin(Math.PI * Math.Min(1, k)) * Math.Exp(-k * 1.4)
                    : (phase % 1 < 0.5 ? 1 : -1) * (1 - k);
            }
        }
        else
        {
            int Start(double at) => (int)((click ? 0 : at + (at > 0 ? late : 0)) * Rate);
            foreach (var ring in r.Rings)
                for (int from = Start(ring.At), i = from; i < count; i++)
                {
                    var t = (i - from) / Rate;
                    output[i] += Math.Sin(2 * Math.PI * ring.Hz * tune * t) * Math.Exp(-t * ring.Decay) * ring.Gain * weight * Math.Min(1, t * 3500);
                }
            foreach (var hit in r.Hits)
            {
                var low = 0.0;
                for (int from = Start(hit.At), i = from; i < count; i++)
                {
                    var t = (i - from) / Rate;
                    low += (Noise() - low) * hit.Bright;
                    output[i] += low * Math.Exp(-t * hit.Decay) * hit.Gain;
                }
            }
        }
        var dry = (double[])output.Clone();
        foreach (var (delay, gain) in new[] { (0.0061, 0.2), (0.0137, 0.12), (0.0233, 0.07) })
            for (int shift = (int)(delay * Rate), i = shift; i < count; i++) output[i] += dry[i - shift] * gain;
        var peak = Math.Max(output.Length == 0 ? 0 : output.Max(Math.Abs), 0.001);
        var level = r.Level * (click ? 0.8 : 1);
        return output.Select((s, i) => s / peak * level * Math.Min(1, (count - i) / 200.0)).ToArray();
    }

    static byte[] Encode(double[] samples)
    {
        var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write(Encoding.ASCII.GetBytes("RIFF"));
        w.Write((uint)(36 + samples.Length * 2));
        w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        w.Write(16u);
        w.Write((ushort)1);
        w.Write((ushort)1);
        w.Write((uint)Rate);
        w.Write((uint)(Rate * 2));
        w.Write((ushort)2);
        w.Write((ushort)16);
        w.Write(Encoding.ASCII.GetBytes("data"));
        w.Write((uint)(samples.Length * 2));
        foreach (var s in samples) w.Write((short)(Math.Max(-1, Math.Min(1, s)) * 32000));
        w.Flush();
        return stream.ToArray();
    }
}
