namespace JARVIS.Core;

public enum AcousticTriggerKind
{
    None = 0,
    DoubleClap = 1,
    FingerSnap = 2,
}

/// <summary>Canonical action IDs shared by acoustic triggers (double-clap / finger-snap) and hand-posture macros.</summary>
public static class AcousticActions
{
    public const string Off = "off";
    public const string ToggleMic = "toggle_mic";
    public const string ToggleSpatial = "toggle_spatial";
    public const string ToggleMuteOthers = "toggle_mute_others";
    public const string MediaPlayPause = "media_play_pause";
    public const string MediaNext = "media_next";
    public const string MediaPrev = "media_prev";
    public const string VolUp = "vol_up";
    public const string VolDown = "vol_down";
    public const string VolMute = "vol_mute";
    public const string Snip = "snip";
    public const string Radial = "radial";
    public const string AltTab = "alt_tab";
    public const string ToggleLive = "toggle_live";
    public const string CloseTab = "close_tab";
    public const string DesktopLeft = "desktop_left";
    public const string DesktopRight = "desktop_right";

    public static readonly IReadOnlyList<string> All = new[]
    {
        Off,
        ToggleMic,
        ToggleSpatial,
        ToggleMuteOthers,
        MediaPlayPause,
        MediaNext,
        MediaPrev,
        VolUp,
        VolDown,
        VolMute,
        Snip,
        Radial,
        AltTab,
        ToggleLive,
        CloseTab,
        DesktopLeft,
        DesktopRight,
    };

    private static readonly HashSet<string> BlockedCombos = new(StringComparer.OrdinalIgnoreCase)
    {
        "win+r",
        "win+x",
        "ctrl+alt+delete",
        "ctrl+shift+escape",
    };

    /// <summary>
    /// Validates a <c>keys:&lt;combo&gt;</c> binding (e.g. <c>keys:ctrl+shift+t</c> or <c>ctrl+z</c>).
    /// Enforces 1..4 keys and blocks dangerous OS combos.
    /// </summary>
    public static bool TryParseKeyCombo(string? spec, out IReadOnlyList<string> keys)
    {
        keys = Array.Empty<string>();
        if (string.IsNullOrWhiteSpace(spec)) return false;

        var raw = spec.Trim();
        if (raw.StartsWith("keys:", StringComparison.OrdinalIgnoreCase))
            raw = raw[5..].Trim();
        if (raw.Length == 0 || raw.Length > 64) return false;

        var parts = raw.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.ToLowerInvariant())
            .ToArray();
        if (parts.Length is < 1 or > 4) return false;
        if (parts.Any(p => p.Length == 0 || p.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch))))
            return false;

        var normalized = string.Join("+", parts);
        if (BlockedCombos.Contains(normalized)) return false;

        keys = parts;
        return true;
    }

    public static string Normalize(string? raw, string fallback = Off)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        var trimmed = raw.Trim();

        if (trimmed.StartsWith("keys:", StringComparison.OrdinalIgnoreCase))
        {
            if (TryParseKeyCombo(trimmed, out var keys))
                return "keys:" + string.Join("+", keys);
            return fallback;
        }

        if (trimmed.StartsWith("say:", StringComparison.OrdinalIgnoreCase))
        {
            var directive = trimmed[4..].Trim();
            if (directive.Length == 0) return fallback;
            if (directive.Length > 160) directive = directive[..160].Trim();
            return "say:" + directive;
        }

        var key = trimmed.ToLowerInvariant();
        return All.Contains(key) ? key : fallback;
    }
}

/// <summary>
/// Pure, allocation-free DSP impulse classifier for hands-free Double-Clap and Finger-Snap detection.
/// Processes mono float audio at any sample rate using ~10 ms sub-frames, an adaptive background RMS
/// floor (updated only outside bursts), crest/duration rejection, and first-difference high-frequency ratio.
/// </summary>
public sealed class AcousticTriggerDetector
{
    private const float FloorAlpha = 0.06f;
    private const float MinFloorRms = 0.004f;
    private const float MaxFloorRms = 0.14f;
    private const float BurstEnterPeak = 0.36f;
    private const float BurstFloorMultiplier = 9.0f;
    private const float BurstEndMinPeak = 0.08f;
    private const float BurstEndPeakFraction = 0.28f;
    private const float ValidBurstMinPeak = 0.40f;
    private const float ValidBurstMinHf = 0.28f;
    private const float MinCrestFactor = 2.2f;
    private const float MinDoubleClapSymmetry = 0.40f;
    private const double MaxClapDurationMs = 65.0;
    private const double MaxSnapDurationMs = 34.0;
    private const float MinSnapHf = 0.55f;
    private const float MinSnapPeak = 0.42f;
    private const long DoubleClapMinGapMs = 130;
    private const long DoubleClapMaxGapMs = 520;
    private const long SnapSettleMs = 540;
    public const long RefractoryMs = 1800;

    private float floorRms = 0.012f;
    private bool inBurst;
    private double burstMs;
    private float burstPeak;
    private float burstMaxRms;
    private float burstMaxHf;
    private float lastImpulsePeak;
    private long lastImpulseMs = long.MinValue / 4;
    private bool pendingSnap;
    private long refractoryUntilMs = long.MinValue / 4;

    public void Reset()
    {
        floorRms = 0.012f;
        inBurst = false;
        burstMs = 0;
        burstPeak = 0;
        burstMaxRms = 0;
        burstMaxHf = 0;
        lastImpulsePeak = 0;
        lastImpulseMs = long.MinValue / 4;
        pendingSnap = false;
        refractoryUntilMs = long.MinValue / 4;
    }

    public AcousticTriggerKind Process(ReadOnlySpan<float> samples, int sampleRate, long nowMs)
    {
        if (sampleRate <= 0) return AcousticTriggerKind.None;

        var triggered = AcousticTriggerKind.None;

        // Fire pending finger-snap once the double-clap window expires cleanly.
        if (pendingSnap && nowMs >= refractoryUntilMs && (nowMs - lastImpulseMs) >= SnapSettleMs)
        {
            pendingSnap = false;
            lastImpulseMs = long.MinValue / 4;
            refractoryUntilMs = nowMs + RefractoryMs;
            triggered = AcousticTriggerKind.FingerSnap;
        }

        if (samples.IsEmpty) return triggered;

        var frameSamples = Math.Max(64, sampleRate / 100); // ~10 ms sub-frame
        var frameMs = frameSamples * 1000.0 / sampleRate;
        var chunkMs = samples.Length * 1000.0 / sampleRate;
        var chunkStartMs = nowMs - (long)Math.Round(chunkMs);

        var offset = 0;
        while (offset < samples.Length)
        {
            var len = Math.Min(frameSamples, samples.Length - offset);
            var frame = samples.Slice(offset, len);
            var frameTimeMs = chunkStartMs + (long)Math.Round((offset + len) * 1000.0 / sampleRate);
            offset += len;

            float peak = 0;
            double sumSq = 0;
            double sumAbs = 0;
            double sumAbsDiff = 0;
            float prev = frame[0];

            for (int i = 0; i < frame.Length; i++)
            {
                var v = frame[i];
                var a = MathF.Abs(v);
                if (a > peak) peak = a;
                sumSq += v * v;
                sumAbs += a;
                if (i > 0) sumAbsDiff += MathF.Abs(v - prev);
                prev = v;
            }

            var rms = (float)Math.Sqrt(sumSq / frame.Length);
            var meanAbs = sumAbs / frame.Length;
            var meanAbsDiff = frame.Length > 1 ? sumAbsDiff / (frame.Length - 1) : 0.0;
            var hfRatio = (float)(meanAbsDiff / (meanAbs + 1e-6));

            if (frameTimeMs < refractoryUntilMs)
            {
                // Still track non-spike background energy quietly during cooldown.
                if (peak < BurstEnterPeak)
                    floorRms = Math.Clamp(floorRms * (1f - FloorAlpha) + rms * FloorAlpha, MinFloorRms, MaxFloorRms);
                inBurst = false;
                burstMs = 0;
                burstPeak = 0;
                burstMaxHf = 0;
                continue;
            }

            var enterThreshold = MathF.Max(BurstEnterPeak, floorRms * BurstFloorMultiplier);
            if (!inBurst)
            {
                if (peak >= enterThreshold)
                {
                    inBurst = true;
                    burstMs = len * 1000.0 / sampleRate;
                    burstPeak = peak;
                    burstMaxRms = rms;
                    burstMaxHf = hfRatio;
                }
                else
                {
                    floorRms = Math.Clamp(floorRms * (1f - FloorAlpha) + rms * FloorAlpha, MinFloorRms, MaxFloorRms);
                }
            }
            else
            {
                burstMs += len * 1000.0 / sampleRate;
                if (peak > burstPeak) burstPeak = peak;
                if (rms > burstMaxRms) burstMaxRms = rms;
                if (hfRatio > burstMaxHf) burstMaxHf = hfRatio;

                var endThreshold = MathF.Max(BurstEndMinPeak, burstPeak * BurstEndPeakFraction);
                if (peak < endThreshold)
                {
                    var dur = burstMs;
                    var pk = burstPeak;
                    var maxRms = burstMaxRms;
                    var hf = burstMaxHf;
                    var crest = pk / MathF.Max(0.01f, maxRms);
                    inBurst = false;
                    burstMs = 0;
                    burstPeak = 0;
                    burstMaxRms = 0;
                    burstMaxHf = 0;

                    if (dur <= MaxClapDurationMs && pk >= ValidBurstMinPeak && hf >= ValidBurstMinHf && crest >= MinCrestFactor)
                    {
                        var gap = frameTimeMs - lastImpulseMs;
                        var symOk = lastImpulsePeak <= 0f
                            || (MathF.Min(lastImpulsePeak, pk) / MathF.Max(lastImpulsePeak, pk)) >= MinDoubleClapSymmetry;
                        if (gap >= DoubleClapMinGapMs && gap <= DoubleClapMaxGapMs && symOk)
                        {
                            pendingSnap = false;
                            lastImpulsePeak = 0;
                            lastImpulseMs = long.MinValue / 4;
                            refractoryUntilMs = frameTimeMs + RefractoryMs;
                            triggered = AcousticTriggerKind.DoubleClap;
                        }
                        else
                        {
                            lastImpulseMs = frameTimeMs;
                            lastImpulsePeak = pk;
                            pendingSnap = dur <= MaxSnapDurationMs && hf >= MinSnapHf && pk >= MinSnapPeak;
                        }
                    }
                    else if (dur > MaxClapDurationMs)
                    {
                        // Sustained speech/music/cough clears any pending snap so it cannot false-fire.
                        if (pendingSnap && frameTimeMs - lastImpulseMs < SnapSettleMs)
                            pendingSnap = false;
                    }
                }
            }

            // Also check snap settlement mid-chunk when the caller feeds a long buffer.
            if (triggered == AcousticTriggerKind.None
                && pendingSnap
                && !inBurst
                && frameTimeMs >= refractoryUntilMs
                && (frameTimeMs - lastImpulseMs) >= SnapSettleMs)
            {
                pendingSnap = false;
                lastImpulseMs = long.MinValue / 4;
                refractoryUntilMs = frameTimeMs + RefractoryMs;
                triggered = AcousticTriggerKind.FingerSnap;
            }

            _ = frameMs;
        }

        // Final settlement check at chunk end timestamp.
        if (triggered == AcousticTriggerKind.None
            && pendingSnap
            && !inBurst
            && nowMs >= refractoryUntilMs
            && (nowMs - lastImpulseMs) >= SnapSettleMs)
        {
            pendingSnap = false;
            lastImpulseMs = long.MinValue / 4;
            refractoryUntilMs = nowMs + RefractoryMs;
            triggered = AcousticTriggerKind.FingerSnap;
        }

        return triggered;
    }
}
