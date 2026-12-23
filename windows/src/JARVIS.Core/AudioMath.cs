namespace JARVIS.Core;

/// <summary>Sample layouts a Windows capture device can hand over.</summary>
public enum SampleKind { Float32, Int16, Int24, Int32 }

/// <summary>Turns capture buffers into 16 kHz mono float audio for the speech models. No Windows calls, so it is tested anywhere.</summary>
public static class AudioMath
{
    public const int SpeechRate = 16000;

    public static int BytesPerSample(SampleKind k) => k switch { SampleKind.Int16 => 2, SampleKind.Int24 => 3, _ => 4 };

    /// <summary>Averages the channels of each frame into one sample in -1..1 and appends it. A partial frame at the end is dropped.</summary>
    /// <returns>The loudest absolute sample appended.</returns>
    public static float AppendMono(ReadOnlySpan<byte> data, SampleKind kind, int channels, List<float> into)
    {
        channels = Math.Max(1, channels);
        var size = BytesPerSample(kind);
        var frame = size * channels;
        float loudest = 0;
        for (int at = 0; at + frame <= data.Length; at += frame)
        {
            float sum = 0;
            for (int c = 0; c < channels; c++) sum += Sample(data.Slice(at + c * size, size), kind);
            var v = Math.Clamp(sum / channels, -1f, 1f);
            if (float.IsNaN(v)) v = 0;
            into.Add(v);
            var abs = Math.Abs(v);
            if (abs > loudest) loudest = abs;
        }
        return loudest;
    }

    private static float Sample(ReadOnlySpan<byte> b, SampleKind kind) => kind switch
    {
        SampleKind.Float32 => BitConverter.ToSingle(b),
        SampleKind.Int16 => BitConverter.ToInt16(b) / 32768f,
        SampleKind.Int24 => ((b[0] | (b[1] << 8) | (b[2] << 16)) << 8 >> 8) / 8388608f,
        _ => BitConverter.ToInt32(b) / 2147483648f,
    };

    /// <summary>
    /// Band-limited resampling with a Blackman-windowed sinc. When going down in rate the filter cuts at 0.95 of the new
    /// Nyquist frequency, so sound above 8 kHz in a 48 kHz recording does not fold back into the speech band.
    /// </summary>
    public static float[] Resample(IReadOnlyList<float> input, int fromRate, int toRate = SpeechRate, int zeroCrossings = 16)
    {
        if (fromRate <= 0 || toRate <= 0) throw new ArgumentOutOfRangeException(nameof(fromRate));
        if (input.Count == 0) return Array.Empty<float>();
        if (fromRate == toRate) return input.ToArray();
        var g = Gcd(fromRate, toRate);
        long up = toRate / g, down = fromRate / g;          // output i sits at input position i * down / up
        var cutoff = Math.Min(1.0, (double)toRate / fromRate) * 0.95;   // as a share of the input Nyquist frequency
        var half = zeroCrossings / cutoff;                  // filter half width in input samples
        var reach = (int)Math.Ceiling(half);
        var taps = 2 * reach + 1;
        var outCount = (int)Math.Round(input.Count * (double)toRate / fromRate);
        var output = new float[outCount];
        // The fractional position repeats every "up" outputs (once for 48 to 16 kHz, 160 times for 44.1 kHz), so the
        // weights are worked out once per phase instead of once per sample.
        var phases = up <= 4096 ? new double[up][] : null;
        for (int i = 0; i < outCount; i++)
        {
            var whole = i * down / up;
            var phase = i * down % up;
            var frac = (double)phase / up;
            double[]? w = phases?[phase];
            if (w is null)
            {
                w = new double[taps];
                for (int t = 0; t < taps; t++)
                {
                    var x = t - reach - frac;
                    w[t] = cutoff * Sinc(cutoff * x) * Blackman(x / half);
                }
                if (phases is not null) phases[phase] = w;
            }
            double sum = 0, weight = 0;
            for (int t = 0; t < taps; t++)
            {
                var k = whole - reach + t;
                if (k < 0 || k >= input.Count) continue;
                sum += input[(int)k] * w[t];
                weight += w[t];
            }
            // Normalising by the taps used keeps the level right at the start and end, where the filter is cut short.
            output[i] = weight > 1e-9 ? (float)(sum / weight) : 0f;
        }
        return output;
    }

    private static int Gcd(int a, int b) { while (b != 0) (a, b) = (b, a % b); return a; }

    private static double Sinc(double x) => Math.Abs(x) < 1e-12 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x);

    /// <summary>t runs from -1 to 1 across the window.</summary>
    private static double Blackman(double t) => Math.Abs(t) >= 1 ? 0 : 0.42 + 0.5 * Math.Cos(Math.PI * t) + 0.08 * Math.Cos(2 * Math.PI * t);

    /// <summary>Speech thread count: all cores but one, at least 2 and at most 8.</summary>
    public static int Threads(int processors) => Math.Clamp(processors - 1, 2, 8);
}
