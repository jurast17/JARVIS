namespace JARVIS.Core;

/// <summary>Per-hop latency telemetry captured for a single JARVIS voice or typed turn.</summary>
public sealed record TurnLatencySample(
    DateTimeOffset AtUtc,
    string Lane,
    int VadEndMs,
    int SttMs,
    int ContextMs,
    int LlmTtftMs,
    int TtsTtfbMs,
    int TotalMs,
    bool PreemptiveHit);

/// <summary>Aggregate statistics over the recent latency ring buffer.</summary>
public sealed record VoiceLatencyStats(
    int Count,
    int P50TotalMs,
    int P95TotalMs,
    int AvgSttMs,
    int AvgTtftMs,
    int AvgTtfbMs,
    int PreemptiveHits,
    int PreemptiveHitRatePct);

/// <summary>
/// Thread-safe fixed-capacity ring buffer tracking per-hop voice/action turn latency
/// (VAD endpointing -> STT -> context scan -> LLM TTFT -> TTS TTFB -> total).
/// Zero dependencies, safe to read from the WPF UI thread and diagnostics bridge.
/// </summary>
public sealed class VoiceLatencyTracker
{
    public const int Capacity = 20;

    private readonly object gate = new();
    private readonly TurnLatencySample?[] ring = new TurnLatencySample?[Capacity];
    private int head;
    private int count;

    public int Version { get; private set; }

    public TurnLatencySample? Latest
    {
        get
        {
            lock (gate)
            {
                if (count == 0) return null;
                var idx = (head - 1 + Capacity) % Capacity;
                return ring[idx];
            }
        }
    }

    public void Record(TurnLatencySample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        var sanitized = sample with
        {
            Lane = string.IsNullOrWhiteSpace(sample.Lane) ? "unknown" : sample.Lane.Trim(),
            VadEndMs = Math.Max(0, sample.VadEndMs),
            SttMs = Math.Max(0, sample.SttMs),
            ContextMs = Math.Max(0, sample.ContextMs),
            LlmTtftMs = Math.Max(0, sample.LlmTtftMs),
            TtsTtfbMs = Math.Max(0, sample.TtsTtfbMs),
            TotalMs = Math.Max(0, sample.TotalMs),
        };
        lock (gate)
        {
            ring[head] = sanitized;
            head = (head + 1) % Capacity;
            if (count < Capacity) count++;
            Version++;
        }
    }

    /// <summary>Updates TTS time-to-first-audio on the latest recorded sample if it has not been populated yet.</summary>
    public bool UpdateLatestTtsTtfb(int ttsTtfbMs)
    {
        if (ttsTtfbMs < 0) return false;
        lock (gate)
        {
            if (count == 0) return false;
            var idx = (head - 1 + Capacity) % Capacity;
            var current = ring[idx];
            if (current is null || current.TtsTtfbMs > 0) return false;
            ring[idx] = current with { TtsTtfbMs = ttsTtfbMs };
            Version++;
            return true;
        }
    }

    /// <summary>Returns samples ordered oldest-to-newest.</summary>
    public IReadOnlyList<TurnLatencySample> Snapshot()
    {
        lock (gate)
        {
            if (count == 0) return Array.Empty<TurnLatencySample>();
            var list = new List<TurnLatencySample>(count);
            var start = (head - count + Capacity) % Capacity;
            for (int i = 0; i < count; i++)
            {
                var s = ring[(start + i) % Capacity];
                if (s is not null) list.Add(s);
            }
            return list;
        }
    }

    public VoiceLatencyStats ComputeStats()
    {
        var items = Snapshot();
        if (items.Count == 0)
            return new VoiceLatencyStats(0, 0, 0, 0, 0, 0, 0, 0);

        var totals = items.Select(x => x.TotalMs).OrderBy(x => x).ToArray();
        var p50 = Percentile(totals, 0.50);
        var p95 = Percentile(totals, 0.95);
        var avgStt = (int)Math.Round(items.Average(x => x.SttMs));
        var avgTtft = (int)Math.Round(items.Average(x => x.LlmTtftMs));
        var avgTtfb = (int)Math.Round(items.Average(x => x.TtsTtfbMs));
        var hits = items.Count(x => x.PreemptiveHit);
        var hitPct = (int)Math.Round(100.0 * hits / items.Count);
        return new VoiceLatencyStats(items.Count, p50, p95, avgStt, avgTtft, avgTtfb, hits, hitPct);
    }

    public string FormatLatestLine(bool uk)
    {
        var last = Latest;
        if (last is null)
            return uk ? "ЗАТРИМКА: очікування першого запиту" : "LATENCY: awaiting first turn";

        var preTag = last.PreemptiveHit ? " · ⚡" : "";
        var prefix = uk ? "ЗАТРИМКА" : "LATENCY";
        return $"{prefix} [{last.Lane}]: TOTAL {last.TotalMs}ms · VAD {last.VadEndMs} · STT {last.SttMs} · CTX {last.ContextMs} · TTFT {last.LlmTtftMs} · TTS {last.TtsTtfbMs}ms{preTag}";
    }

    public string FormatDiagnosticsSummary()
    {
        var stats = ComputeStats();
        if (stats.Count == 0)
            return "no turns recorded yet";
        return $"n={stats.Count} p50={stats.P50TotalMs}ms p95={stats.P95TotalMs}ms stt={stats.AvgSttMs}ms ttft={stats.AvgTtftMs}ms ttfb={stats.AvgTtfbMs}ms prewarm={stats.PreemptiveHitRatePct}%";
    }

    private static int Percentile(int[] sorted, double p)
    {
        if (sorted.Length == 0) return 0;
        if (sorted.Length == 1) return sorted[0];
        var rank = (int)Math.Ceiling(p * sorted.Length) - 1;
        return sorted[Math.Clamp(rank, 0, sorted.Length - 1)];
    }
}
