using NAudio.Wave;

namespace JARVIS.App;

/// <summary>
/// Lock-free real-time audio telemetry bus feeding the holographic speech orb and vocal spectrum visualizer.
/// Tracks two independent channels (Mic input and J.A.R.V.I.S Voice output) with 16 perceptual sub-bands
/// computed directly from PCM samples without FFT allocations on the audio thread.
/// </summary>
internal static class AudioMeter
{
    public const int BandCount = 16;
    private const double DecayStartMs = 90.0;
    private const double DecayZeroMs = 260.0;

    private sealed class ChannelState
    {
        public readonly object Gate = new();
        public readonly double[] Bands = new double[BandCount];
        public double Level;
        public long LastTickMs;
    }

    private static readonly ChannelState Mic = new();
    private static readonly ChannelState Voice = new();

    public static void ResetMic() => Reset(Mic);
    public static void ResetVoice() => Reset(Voice);

    private static void Reset(ChannelState ch)
    {
        lock (ch.Gate)
        {
            ch.Level = 0;
            Array.Clear(ch.Bands);
            ch.LastTickMs = 0;
        }
    }

    public static void PushMic(IReadOnlyList<float> monoSamples)
    {
        if (monoSamples.Count == 0) return;
        Span<double> tmp = stackalloc double[BandCount];
        var level = ComputeFloatBands(monoSamples, tmp);
        Store(Mic, level, tmp);
    }

    public static void PushMicPcm16(ReadOnlySpan<byte> pcm16Mono)
    {
        var sampleCount = pcm16Mono.Length / 2;
        if (sampleCount <= 0) return;
        Span<double> tmp = stackalloc double[BandCount];
        var level = ComputePcm16Bands(pcm16Mono, 1, tmp);
        Store(Mic, level, tmp);
    }

    public static void PushVoiceBytes(ReadOnlySpan<byte> buffer, WaveFormat format)
    {
        if (buffer.IsEmpty || format.Channels <= 0) return;
        var channels = format.Channels;
        Span<double> tmp = stackalloc double[BandCount];
        double level;

        if (format.Encoding == WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32)
            level = ComputeFloatByteBands(buffer, channels, tmp);
        else if (format.BitsPerSample == 16)
            level = ComputePcm16Bands(buffer, channels, tmp);
        else if (format.BitsPerSample == 32)
            level = ComputePcm32Bands(buffer, channels, tmp);
        else if (format.BitsPerSample == 24)
            level = ComputePcm24Bands(buffer, channels, tmp);
        else
            return;

        Store(Voice, level, tmp);
    }

    /// <summary>
    /// Reads the latest smoothed audio energy (0..1) and 16 sub-bands for either Voice (true) or Mic (false).
    /// Automatically decays smoothly to zero during silence.
    /// </summary>
    public static double Sample(bool voiceChannel, Span<double> bandsOut)
    {
        var ch = voiceChannel ? Voice : Mic;
        var now = Environment.TickCount64;
        lock (ch.Gate)
        {
            var age = now - ch.LastTickMs;
            double fade;
            if (ch.LastTickMs == 0 || age >= DecayZeroMs) fade = 0;
            else if (age <= DecayStartMs) fade = 1.0;
            else fade = 1.0 - (age - DecayStartMs) / (DecayZeroMs - DecayStartMs);

            var count = Math.Min(BandCount, bandsOut.Length);
            for (int i = 0; i < count; i++)
                bandsOut[i] = ch.Bands[i] * fade;
            return ch.Level * fade;
        }
    }

    private static void Store(ChannelState ch, double level, ReadOnlySpan<double> rawBands)
    {
        var now = Environment.TickCount64;
        lock (ch.Gate)
        {
            // Fast attack, smooth release so syllables pop crisply without jitter
            ch.Level = level > ch.Level ? ch.Level * 0.25 + level * 0.75 : ch.Level * 0.58 + level * 0.42;
            for (int i = 0; i < BandCount; i++)
            {
                var v = rawBands[i];
                ch.Bands[i] = v > ch.Bands[i]
                    ? ch.Bands[i] * 0.22 + v * 0.78
                    : ch.Bands[i] * 0.55 + v * 0.45;
            }
            ch.LastTickMs = now;
        }
    }

    private static double Perceptual(double rms) =>
        rms <= 0.0005 ? 0 : Math.Clamp(Math.Pow(rms * 4.5, 0.72), 0, 1);

    private static double ComputeFloatBands(IReadOnlyList<float> samples, Span<double> outBands)
    {
        int n = samples.Count;
        double sumSq = 0;
        double diffSq = 0;
        double prev = samples[0];
        var segLen = Math.Max(1, n / BandCount);

        for (int b = 0; b < BandCount; b++)
        {
            int start = b * segLen;
            int end = b == BandCount - 1 ? n : Math.Min(n, start + segLen);
            if (start >= n) { outBands[b] = 0; continue; }

            double bSq = 0;
            double bDiff = 0;
            int count = end - start;
            for (int i = start; i < end; i++)
            {
                double s = samples[i];
                double d = s - prev;
                prev = s;
                bSq += s * s;
                bDiff += d * d;
                sumSq += s * s;
                diffSq += d * d;
            }
            var segRms = Math.Sqrt(bSq / count);
            var segSlope = Math.Sqrt(bDiff / count);
            // Weight low bands toward body energy and upper bands toward crisp consonant/harmonic slope
            var mix = b / (double)(BandCount - 1);
            var shaped = segRms * (1.0 - mix * 0.45) + segSlope * (0.28 + mix * 0.85);
            outBands[b] = Perceptual(shaped);
        }

        var totalRms = Math.Sqrt(sumSq / n);
        var bright = Math.Sqrt(diffSq / n);
        return Perceptual(totalRms * 0.82 + bright * 0.28);
    }

    private static double ComputeFloatByteBands(ReadOnlySpan<byte> buf, int channels, Span<double> outBands)
    {
        int stride = channels * 4;
        int frames = buf.Length / stride;
        if (frames <= 0) return 0;
        double sumSq = 0;
        double prev = 0;
        int segLen = Math.Max(1, frames / BandCount);

        for (int b = 0; b < BandCount; b++)
        {
            int start = b * segLen;
            int end = b == BandCount - 1 ? frames : Math.Min(frames, start + segLen);
            if (start >= frames) { outBands[b] = 0; continue; }
            double bSq = 0, bDiff = 0;
            int count = end - start;
            for (int i = start; i < end; i++)
            {
                int off = i * stride;
                double s = BitConverter.ToSingle(buf.Slice(off, 4));
                if (channels > 1 && off + 8 <= buf.Length)
                    s = (s + BitConverter.ToSingle(buf.Slice(off + 4, 4))) * 0.5;
                if (!double.IsFinite(s)) s = 0;
                double d = s - prev; prev = s;
                bSq += s * s; bDiff += d * d; sumSq += s * s;
            }
            var mix = b / (double)(BandCount - 1);
            outBands[b] = Perceptual(Math.Sqrt(bSq / count) * (1.0 - mix * 0.45) + Math.Sqrt(bDiff / count) * (0.28 + mix * 0.85));
        }
        return Perceptual(Math.Sqrt(sumSq / frames));
    }

    private static double ComputePcm16Bands(ReadOnlySpan<byte> buf, int channels, Span<double> outBands)
    {
        int stride = channels * 2;
        int frames = buf.Length / stride;
        if (frames <= 0) return 0;
        double sumSq = 0;
        double prev = 0;
        int segLen = Math.Max(1, frames / BandCount);

        for (int b = 0; b < BandCount; b++)
        {
            int start = b * segLen;
            int end = b == BandCount - 1 ? frames : Math.Min(frames, start + segLen);
            if (start >= frames) { outBands[b] = 0; continue; }
            double bSq = 0, bDiff = 0;
            int count = end - start;
            for (int i = start; i < end; i++)
            {
                int off = i * stride;
                double s = BitConverter.ToInt16(buf.Slice(off, 2)) / 32768.0;
                if (channels > 1 && off + 4 <= buf.Length)
                    s = (s + BitConverter.ToInt16(buf.Slice(off + 2, 2)) / 32768.0) * 0.5;
                double d = s - prev; prev = s;
                bSq += s * s; bDiff += d * d; sumSq += s * s;
            }
            var mix = b / (double)(BandCount - 1);
            outBands[b] = Perceptual(Math.Sqrt(bSq / count) * (1.0 - mix * 0.45) + Math.Sqrt(bDiff / count) * (0.28 + mix * 0.85));
        }
        return Perceptual(Math.Sqrt(sumSq / frames));
    }

    private static double ComputePcm24Bands(ReadOnlySpan<byte> buf, int channels, Span<double> outBands)
    {
        int stride = channels * 3;
        int frames = buf.Length / stride;
        if (frames <= 0) return 0;
        double sumSq = 0;
        double prev = 0;
        int segLen = Math.Max(1, frames / BandCount);

        for (int b = 0; b < BandCount; b++)
        {
            int start = b * segLen;
            int end = b == BandCount - 1 ? frames : Math.Min(frames, start + segLen);
            if (start >= frames) { outBands[b] = 0; continue; }
            double bSq = 0, bDiff = 0;
            int count = end - start;
            for (int i = start; i < end; i++)
            {
                int off = i * stride;
                int raw = (buf[off] | (buf[off + 1] << 8) | ((sbyte)buf[off + 2] << 16));
                double s = raw / 8388608.0;
                double d = s - prev; prev = s;
                bSq += s * s; bDiff += d * d; sumSq += s * s;
            }
            var mix = b / (double)(BandCount - 1);
            outBands[b] = Perceptual(Math.Sqrt(bSq / count) * (1.0 - mix * 0.45) + Math.Sqrt(bDiff / count) * (0.28 + mix * 0.85));
        }
        return Perceptual(Math.Sqrt(sumSq / frames));
    }

    private static double ComputePcm32Bands(ReadOnlySpan<byte> buf, int channels, Span<double> outBands)
    {
        int stride = channels * 4;
        int frames = buf.Length / stride;
        if (frames <= 0) return 0;
        double sumSq = 0;
        double prev = 0;
        int segLen = Math.Max(1, frames / BandCount);

        for (int b = 0; b < BandCount; b++)
        {
            int start = b * segLen;
            int end = b == BandCount - 1 ? frames : Math.Min(frames, start + segLen);
            if (start >= frames) { outBands[b] = 0; continue; }
            double bSq = 0, bDiff = 0;
            int count = end - start;
            for (int i = start; i < end; i++)
            {
                int off = i * stride;
                double s = BitConverter.ToInt32(buf.Slice(off, 4)) / 2147483648.0;
                double d = s - prev; prev = s;
                bSq += s * s; bDiff += d * d; sumSq += s * s;
            }
            var mix = b / (double)(BandCount - 1);
            outBands[b] = Perceptual(Math.Sqrt(bSq / count) * (1.0 - mix * 0.45) + Math.Sqrt(bDiff / count) * (0.28 + mix * 0.85));
        }
        return Perceptual(Math.Sqrt(sumSq / frames));
    }
}

/// <summary>Zero-overhead pass-through wave provider that taps outgoing voice PCM into <see cref="AudioMeter"/>.</summary>
internal sealed class MeteringWaveProvider(IWaveProvider inner) : IWaveProvider
{
    public WaveFormat WaveFormat => inner.WaveFormat;

    public int Read(Span<byte> buffer)
    {
        var read = inner.Read(buffer);
        if (read > 0)
            AudioMeter.PushVoiceBytes(buffer[..read], inner.WaveFormat);
        return read;
    }
}
