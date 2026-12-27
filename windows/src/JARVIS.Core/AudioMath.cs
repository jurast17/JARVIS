using System.Buffers;
using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace JARVIS.Core;

/// <summary>Sample layouts a Windows capture device can hand over.</summary>
public enum SampleKind { Float32, Int16, Int24, Int32 }

/// <summary>
/// High-performance audio decoding, SIMD vector math, and cached polyphase Blackman-sinc resampling
/// turning capture buffers into 16 kHz mono float audio for speech models. Pure Core (zero Windows calls).
/// </summary>
public static class AudioMath
{
    public const int SpeechRate = 16000;
    private const int MaxCachedPhases = 4096;
    private const int MaxCachedTables = 32;

    private sealed class PolyphaseTable
    {
        public readonly long Up;
        public readonly long Down;
        public readonly int Reach;
        public readonly int Taps;
        public readonly float[][] RawPhases;
        public readonly float[][] NormalizedPhases;

        public PolyphaseTable(int fromRate, int toRate, int zeroCrossings)
        {
            var g = Gcd(fromRate, toRate);
            Up = toRate / g;
            Down = fromRate / g;
            var cutoff = Math.Min(1.0, (double)toRate / fromRate) * 0.95;
            var half = zeroCrossings / cutoff;
            Reach = (int)Math.Ceiling(half);
            Taps = 2 * Reach + 1;
            RawPhases = new float[Up][];
            NormalizedPhases = new float[Up][];

            for (long phase = 0; phase < Up; phase++)
            {
                var frac = (double)phase / Up;
                var raw = new float[Taps];
                var norm = new float[Taps];
                double weightSum = 0;
                for (int t = 0; t < Taps; t++)
                {
                    var x = t - Reach - frac;
                    var w = cutoff * Sinc(cutoff * x) * Blackman(x / half);
                    raw[t] = (float)w;
                    weightSum += w;
                }
                var inv = weightSum > 1e-9 ? 1.0 / weightSum : 0.0;
                for (int t = 0; t < Taps; t++)
                    norm[t] = (float)(raw[t] * inv);
                RawPhases[phase] = raw;
                NormalizedPhases[phase] = norm;
            }
        }
    }

    private static readonly ConcurrentDictionary<(int FromRate, int ToRate, int ZeroCrossings), PolyphaseTable> TableCache = new();

    static AudioMath()
    {
        // Pre-warm filter tables for standard Windows capture sample rates -> 16 kHz speech rate.
        GetOrCreateTable(48000, SpeechRate, 16);
        GetOrCreateTable(44100, SpeechRate, 16);
        GetOrCreateTable(32000, SpeechRate, 16);
        GetOrCreateTable(24000, SpeechRate, 16);
        GetOrCreateTable(8000, SpeechRate, 16);
    }

    public static int BytesPerSample(SampleKind k) => k switch { SampleKind.Int16 => 2, SampleKind.Int24 => 3, _ => 4 };

    /// <summary>Averages the channels of each frame into one sample in -1..1 and appends it. A partial frame at the end is dropped.</summary>
    /// <returns>The loudest absolute sample appended.</returns>
    public static float AppendMono(ReadOnlySpan<byte> data, SampleKind kind, int channels, List<float> into)
    {
        channels = Math.Max(1, channels);
        var size = BytesPerSample(kind);
        var frame = size * channels;
        var frameCount = data.Length / frame;
        if (frameCount <= 0) return 0f;

        if (into.Capacity < into.Count + frameCount)
            into.Capacity = Math.Max(into.Capacity * 2, into.Count + frameCount);

        float loudest = 0;
        var invCh = 1f / channels;
        for (int at = 0; at + frame <= data.Length; at += frame)
        {
            float sum = 0;
            for (int c = 0; c < channels; c++) sum += Sample(data.Slice(at + c * size, size), kind);
            var v = Math.Clamp(sum * invCh, -1f, 1f);
            if (float.IsNaN(v)) v = 0;
            into.Add(v);
            var abs = MathF.Abs(v);
            if (abs > loudest) loudest = abs;
        }
        return loudest;
    }

    /// <summary>
    /// Zero-allocation mono decode into a pre-allocated destination span.
    /// Returns the number of mono frames written and outputs the loudest absolute sample.
    /// </summary>
    public static int DecodeMono(ReadOnlySpan<byte> data, SampleKind kind, int channels, Span<float> destination, out float loudest)
    {
        channels = Math.Max(1, channels);
        var size = BytesPerSample(kind);
        var frame = size * channels;
        var frameCount = Math.Min(data.Length / frame, destination.Length);
        loudest = 0f;
        if (frameCount <= 0) return 0;

        var invCh = 1f / channels;
        if (kind == SampleKind.Float32 && channels == 1)
        {
            var src = MemoryMarshal.Cast<byte, float>(data[..(frameCount * 4)]);
            for (int i = 0; i < frameCount; i++)
            {
                var v = src[i];
                if (!float.IsFinite(v)) v = 0f;
                else if (v > 1f) v = 1f;
                else if (v < -1f) v = -1f;
                destination[i] = v;
                var abs = MathF.Abs(v);
                if (abs > loudest) loudest = abs;
            }
            return frameCount;
        }

        for (int i = 0; i < frameCount; i++)
        {
            int at = i * frame;
            float sum = 0;
            for (int c = 0; c < channels; c++) sum += Sample(data.Slice(at + c * size, size), kind);
            var v = Math.Clamp(sum * invCh, -1f, 1f);
            if (float.IsNaN(v)) v = 0;
            destination[i] = v;
            var abs = MathF.Abs(v);
            if (abs > loudest) loudest = abs;
        }
        return frameCount;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Sample(ReadOnlySpan<byte> b, SampleKind kind) => kind switch
    {
        SampleKind.Float32 => BitConverter.ToSingle(b),
        SampleKind.Int16 => BitConverter.ToInt16(b) / 32768f,
        SampleKind.Int24 => ((b[0] | (b[1] << 8) | (b[2] << 16)) << 8 >> 8) / 8388608f,
        _ => BitConverter.ToInt32(b) / 2147483648f,
    };

    /// <summary>Hardware-accelerated SIMD dot product over two equal-length float spans (AVX2 / AVX-512 / NEON).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float DotProduct(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        int len = Math.Min(a.Length, b.Length);
        int i = 0;
        float sum = 0f;

        if (Vector.IsHardwareAccelerated && len >= Vector<float>.Count)
        {
            int width = Vector<float>.Count;
            int stride2 = width * 2;
            var acc0 = Vector<float>.Zero;
            var acc1 = Vector<float>.Zero;

            for (; i <= len - stride2; i += stride2)
            {
                acc0 += new Vector<float>(a.Slice(i, width)) * new Vector<float>(b.Slice(i, width));
                acc1 += new Vector<float>(a.Slice(i + width, width)) * new Vector<float>(b.Slice(i + width, width));
            }
            for (; i <= len - width; i += width)
            {
                acc0 += new Vector<float>(a.Slice(i, width)) * new Vector<float>(b.Slice(i, width));
            }
            sum = Vector.Sum(acc0 + acc1);
        }

        for (; i < len; i++)
            sum += a[i] * b[i];
        return sum;
    }

    /// <summary>Hardware-accelerated SIMD RMS level over a float sample span.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float ComputeRms(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty) return 0f;
        var sumSq = DotProduct(samples, samples);
        return sumSq > 0f ? MathF.Sqrt(sumSq / samples.Length) : 0f;
    }

    /// <summary>Hardware-accelerated SIMD cosine similarity in [-1, 1] between two float vectors.</summary>
    public static float CosineSimilarity(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        int len = Math.Min(a.Length, b.Length);
        if (len == 0) return 0f;
        var aSlice = a[..len];
        var bSlice = b[..len];
        var dot = DotProduct(aSlice, bSlice);
        var normA = DotProduct(aSlice, aSlice);
        var normB = DotProduct(bSlice, bSlice);
        var denom = MathF.Sqrt(normA * normB);
        return denom > 1e-12f ? Math.Clamp(dot / denom, -1f, 1f) : 0f;
    }

    /// <summary>Returns the exact output sample count produced by resampling <paramref name="inputLength"/> samples.</summary>
    public static int ResampledLength(int inputLength, int fromRate, int toRate = SpeechRate)
    {
        if (fromRate <= 0 || toRate <= 0) throw new ArgumentOutOfRangeException(nameof(fromRate));
        if (inputLength <= 0) return 0;
        if (fromRate == toRate) return inputLength;
        return (int)Math.Round(inputLength * (double)toRate / fromRate);
    }

    /// <summary>
    /// Band-limited polyphase resampling with a Blackman-windowed sinc accelerated by SIMD <see cref="Vector{T}"/>.
    /// Zero heap allocations when using cached common ratios.
    /// </summary>
    public static int Resample(ReadOnlySpan<float> input, Span<float> destination, int fromRate, int toRate = SpeechRate, int zeroCrossings = 16)
    {
        if (fromRate <= 0 || toRate <= 0) throw new ArgumentOutOfRangeException(nameof(fromRate));
        if (zeroCrossings <= 0) throw new ArgumentOutOfRangeException(nameof(zeroCrossings));
        if (input.IsEmpty) return 0;

        if (fromRate == toRate)
        {
            if (destination.Length < input.Length)
                throw new ArgumentException("Destination span is too small for resampled audio.", nameof(destination));
            input.CopyTo(destination);
            return input.Length;
        }

        var outCount = ResampledLength(input.Length, fromRate, toRate);
        if (destination.Length < outCount)
            throw new ArgumentException("Destination span is too small for resampled audio.", nameof(destination));

        var g = Gcd(fromRate, toRate);
        long up = toRate / g;
        if (up <= MaxCachedPhases)
        {
            var table = GetOrCreateTable(fromRate, toRate, zeroCrossings);
            ResampleWithTable(input, destination[..outCount], table);
            return outCount;
        }

        ResampleUncached(input, destination[..outCount], fromRate, toRate, zeroCrossings);
        return outCount;
    }

    /// <summary>Band-limited SIMD polyphase resampling returning a new array.</summary>
    public static float[] Resample(ReadOnlySpan<float> input, int fromRate, int toRate = SpeechRate, int zeroCrossings = 16)
    {
        if (fromRate <= 0 || toRate <= 0) throw new ArgumentOutOfRangeException(nameof(fromRate));
        if (input.IsEmpty) return Array.Empty<float>();
        var outCount = ResampledLength(input.Length, fromRate, toRate);
        var output = new float[outCount];
        Resample(input, output, fromRate, toRate, zeroCrossings);
        return output;
    }

    /// <summary>
    /// Band-limited resampling with a Blackman-windowed sinc. When going down in rate the filter cuts at 0.95 of the new
    /// Nyquist frequency, so sound above 8 kHz in a 48 kHz recording does not fold back into the speech band.
    /// </summary>
    public static float[] Resample(IReadOnlyList<float> input, int fromRate, int toRate = SpeechRate, int zeroCrossings = 16)
    {
        if (fromRate <= 0 || toRate <= 0) throw new ArgumentOutOfRangeException(nameof(fromRate));
        if (input.Count == 0) return Array.Empty<float>();
        if (fromRate == toRate) return input.ToArray();

        if (input is float[] arr)
            return Resample(arr.AsSpan(), fromRate, toRate, zeroCrossings);
        if (input is List<float> list)
            return Resample(CollectionsMarshal.AsSpan(list), fromRate, toRate, zeroCrossings);

        var rented = ArrayPool<float>.Shared.Rent(input.Count);
        try
        {
            for (int i = 0; i < input.Count; i++) rented[i] = input[i];
            return Resample(rented.AsSpan(0, input.Count), fromRate, toRate, zeroCrossings);
        }
        finally
        {
            ArrayPool<float>.Shared.Return(rented);
        }
    }

    private static PolyphaseTable GetOrCreateTable(int fromRate, int toRate, int zeroCrossings)
    {
        var key = (fromRate, toRate, zeroCrossings);
        if (TableCache.TryGetValue(key, out var existing)) return existing;
        var created = new PolyphaseTable(fromRate, toRate, zeroCrossings);
        if (TableCache.Count < MaxCachedTables)
            TableCache.TryAdd(key, created);
        return created;
    }

    private static void ResampleWithTable(ReadOnlySpan<float> input, Span<float> output, PolyphaseTable table)
    {
        long up = table.Up;
        long down = table.Down;
        int reach = table.Reach;
        int taps = table.Taps;
        int inLen = input.Length;
        int outCount = output.Length;

        for (int i = 0; i < outCount; i++)
        {
            long pos = (long)i * down;
            long whole = pos / up;
            int phase = (int)(pos % up);
            long start = whole - reach;

            if (start >= 0 && start + taps <= inLen)
            {
                // Hot interior path: pre-normalized float32 taps -> single SIMD dot product.
                output[i] = DotProduct(input.Slice((int)start, taps), table.NormalizedPhases[phase]);
            }
            else
            {
                // Boundary path: normalize over the subset of taps inside the buffer so edges stay level.
                var raw = table.RawPhases[phase];
                int tStart = start < 0 ? (int)(-start) : 0;
                int tEnd = start + taps > inLen ? (int)(inLen - start) : taps;
                if (tEnd <= tStart) { output[i] = 0f; continue; }
                int count = tEnd - tStart;
                var inSlice = input.Slice((int)(start + tStart), count);
                var wSlice = raw.AsSpan(tStart, count);
                float sum = DotProduct(inSlice, wSlice);
                float weight = 0f;
                for (int t = 0; t < count; t++) weight += wSlice[t];
                output[i] = weight > 1e-9f ? sum / weight : 0f;
            }
        }
    }

    private static void ResampleUncached(ReadOnlySpan<float> input, Span<float> output, int fromRate, int toRate, int zeroCrossings)
    {
        var g = Gcd(fromRate, toRate);
        long up = toRate / g, down = fromRate / g;
        var cutoff = Math.Min(1.0, (double)toRate / fromRate) * 0.95;
        var half = zeroCrossings / cutoff;
        var reach = (int)Math.Ceiling(half);
        var taps = 2 * reach + 1;
        int inLen = input.Length;
        var weights = ArrayPool<float>.Shared.Rent(taps);
        try
        {
            var wSpan = weights.AsSpan(0, taps);
            for (int i = 0; i < output.Length; i++)
            {
                long pos = (long)i * down;
                long whole = pos / up;
                long phase = pos % up;
                var frac = (double)phase / up;
                for (int t = 0; t < taps; t++)
                {
                    var x = t - reach - frac;
                    wSpan[t] = (float)(cutoff * Sinc(cutoff * x) * Blackman(x / half));
                }

                long start = whole - reach;
                int tStart = start < 0 ? (int)(-start) : 0;
                int tEnd = start + taps > inLen ? (int)(inLen - start) : taps;
                if (tEnd <= tStart) { output[i] = 0f; continue; }
                int count = tEnd - tStart;
                var inSlice = input.Slice((int)(start + tStart), count);
                var activeW = wSpan.Slice(tStart, count);
                float sum = DotProduct(inSlice, activeW);
                float weight = 0f;
                for (int t = 0; t < count; t++) weight += activeW[t];
                output[i] = weight > 1e-9f ? sum / weight : 0f;
            }
        }
        finally
        {
            ArrayPool<float>.Shared.Return(weights);
        }
    }

    private static int Gcd(int a, int b) { while (b != 0) (a, b) = (b, a % b); return a; }

    private static double Sinc(double x) => Math.Abs(x) < 1e-12 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x);

    /// <summary>t runs from -1 to 1 across the window.</summary>
    private static double Blackman(double t) => Math.Abs(t) >= 1 ? 0 : 0.42 + 0.5 * Math.Cos(Math.PI * t) + 0.08 * Math.Cos(2 * Math.PI * t);

    /// <summary>Speech thread count: all cores but one, at least 2 and at most 8.</summary>
    public static int Threads(int processors) => Math.Clamp(processors - 1, 2, 8);

    /// <summary>Parakeet ONNX thread count clamped to 2..4 to prevent L3 cache bandwidth thrashing on high-core CPUs.</summary>
    public static int ParakeetThreads(int processors) => Math.Clamp(processors / 2, 2, 4);
}
