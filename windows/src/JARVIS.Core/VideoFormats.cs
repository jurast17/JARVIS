using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace JARVIS.Core;

public sealed record VideoTimeRange(double StartSec, double EndSec)
{
    public double DurationSec => Math.Max(0, EndSec - StartSec);
}

public sealed record SubtitleCue(int Index, double StartSec, double EndSec, string Text);

/// <summary>
/// Zero-dependency SRT / WebVTT subtitle parser, generator, shifter, and transcript chunker.
/// </summary>
public static class SubtitleEngine
{
    private static readonly Regex TimeLineRx = new(
        @"^\s*(\d{1,2}):(\d{2}):(\d{2})[,.](\d{1,3})\s*-->\s*(\d{1,2}):(\d{2}):(\d{2})[,.](\d{1,3})",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static string FormatSrtTime(double seconds) => FormatTime(seconds, ',');
    public static string FormatVttTime(double seconds) => FormatTime(seconds, '.');

    private static string FormatTime(double seconds, char msSep)
    {
        var clamped = Math.Max(0, seconds);
        var totalMs = (long)Math.Round(clamped * 1000.0);
        var ms = totalMs % 1000;
        var totalSec = totalMs / 1000;
        var s = totalSec % 60;
        var totalMin = totalSec / 60;
        var m = totalMin % 60;
        var h = totalMin / 60;
        return string.Create(CultureInfo.InvariantCulture, $"{h:D2}:{m:D2}:{s:D2}{msSep}{ms:D3}");
    }

    public static IReadOnlyList<SubtitleCue> ParseSrt(string content)
    {
        if (string.IsNullOrWhiteSpace(content)) return Array.Empty<SubtitleCue>();
        var cues = new List<SubtitleCue>();
        var normalized = content.Replace("\r\n", "\n").Replace('\r', '\n');
        var blocks = Regex.Split(normalized, @"\n{2,}");
        int nextIdx = 1;
        foreach (var block in blocks)
        {
            var lines = block.Split('\n').Where(l => l.Trim().Length > 0).ToList();
            if (lines.Count < 2) continue;
            int linePos = 0;
            if (int.TryParse(lines[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedIdx))
                linePos = 1;
            else
                parsedIdx = nextIdx;

            if (linePos >= lines.Count) continue;
            var match = TimeLineRx.Match(lines[linePos]);
            if (!match.Success) continue;

            var start = ParseParts(match, 1);
            var end = ParseParts(match, 5);
            if (end < start) end = start + 0.1;

            var textLines = lines.Skip(linePos + 1).Select(l => l.TrimEnd());
            var text = string.Join("\n", textLines).Trim();
            if (text.Length == 0) continue;

            cues.Add(new SubtitleCue(parsedIdx, start, end, text));
            nextIdx = parsedIdx + 1;
        }
        return cues;
    }

    private static double ParseParts(Match m, int groupStart)
    {
        int h = int.Parse(m.Groups[groupStart].Value, CultureInfo.InvariantCulture);
        int min = int.Parse(m.Groups[groupStart + 1].Value, CultureInfo.InvariantCulture);
        int s = int.Parse(m.Groups[groupStart + 2].Value, CultureInfo.InvariantCulture);
        var msRaw = m.Groups[groupStart + 3].Value.PadRight(3, '0');
        int ms = int.Parse(msRaw[..3], CultureInfo.InvariantCulture);
        return h * 3600.0 + min * 60.0 + s + ms / 1000.0;
    }

    public static string ToSrt(IReadOnlyList<SubtitleCue> cues)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < cues.Count; i++)
        {
            var c = cues[i];
            if (i > 0) sb.AppendLine();
            sb.AppendLine((i + 1).ToString(CultureInfo.InvariantCulture));
            sb.AppendLine($"{FormatSrtTime(c.StartSec)} --> {FormatSrtTime(c.EndSec)}");
            sb.AppendLine(c.Text.Replace("\r\n", "\n").Replace('\n', Environment.NewLine[0] == '\r' ? '\n' : '\n'));
        }
        return sb.ToString();
    }

    public static string ToVtt(IReadOnlyList<SubtitleCue> cues)
    {
        var sb = new StringBuilder();
        sb.AppendLine("WEBVTT");
        sb.AppendLine();
        for (int i = 0; i < cues.Count; i++)
        {
            var c = cues[i];
            if (i > 0) sb.AppendLine();
            sb.AppendLine($"{FormatVttTime(c.StartSec)} --> {FormatVttTime(c.EndSec)}");
            sb.AppendLine(c.Text.Replace("\r\n", "\n"));
        }
        return sb.ToString();
    }

    public static IReadOnlyList<SubtitleCue> Shift(IReadOnlyList<SubtitleCue> cues, double offsetSeconds)
    {
        var result = new List<SubtitleCue>(cues.Count);
        foreach (var c in cues)
        {
            var start = Math.Max(0, c.StartSec + offsetSeconds);
            var end = Math.Max(start + 0.1, c.EndSec + offsetSeconds);
            result.Add(c with { StartSec = start, EndSec = end });
        }
        return result;
    }

    public static IReadOnlyList<SubtitleCue> FromTranscript(string text, double totalDurationSec, int maxCharsPerCue = 42)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<SubtitleCue>();
        var duration = Math.Max(0.5, totalDurationSec);
        var maxChars = Math.Clamp(maxCharsPerCue, 16, 120);

        var words = Regex.Split(text.Trim(), @"\s+").Where(w => w.Length > 0).ToList();
        if (words.Count == 0) return Array.Empty<SubtitleCue>();

        var chunks = new List<string>();
        var current = new StringBuilder();
        foreach (var word in words)
        {
            var wouldLen = current.Length == 0 ? word.Length : current.Length + 1 + word.Length;
            if (current.Length > 0 && wouldLen > maxChars)
            {
                chunks.Add(current.ToString());
                current.Clear();
            }
            if (current.Length > 0) current.Append(' ');
            current.Append(word);

            // Prefer natural breaks on sentence-ending punctuation once chunk is substantial.
            if (current.Length >= maxChars * 0.55 && word[^1] is '.' or '!' or '?')
            {
                chunks.Add(current.ToString());
                current.Clear();
            }
        }
        if (current.Length > 0) chunks.Add(current.ToString());

        var weights = chunks.Select(ch => Math.Max(1, ch.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length)).ToList();
        var totalWeight = (double)weights.Sum();
        var cues = new List<SubtitleCue>(chunks.Count);
        double cursor = 0;
        for (int i = 0; i < chunks.Count; i++)
        {
            var slice = duration * (weights[i] / totalWeight);
            var end = i == chunks.Count - 1 ? duration : Math.Min(duration, cursor + slice);
            cues.Add(new SubtitleCue(i + 1, cursor, Math.Max(cursor + 0.1, end), chunks[i]));
            cursor = end;
        }
        return cues;
    }
}

/// <summary>
/// Frame-accurate timeline exchange helpers: CMX 3600 EDL, FCP7 XML (xmeml v4),
/// silence-interval inversion, and range parsing. Works natively in Premiere Pro and DaVinci Resolve (Free &amp; Studio).
/// </summary>
public static class TimelineExchange
{
    public static string FormatTimecode(double seconds, double fps)
    {
        var safeFps = Math.Max(1.0, fps);
        var tb = (int)Math.Round(safeFps);
        var totalFrames = (long)Math.Max(0, Math.Round(Math.Max(0, seconds) * tb));
        var frames = totalFrames % tb;
        var totalSec = totalFrames / tb;
        var s = totalSec % 60;
        var totalMin = totalSec / 60;
        var m = totalMin % 60;
        var h = totalMin / 60;
        return string.Create(CultureInfo.InvariantCulture, $"{h:D2}:{m:D2}:{s:D2}:{frames:D2}");
    }

    public static string BuildCmx3600Edl(
        string title,
        string reelName,
        string sourceFileName,
        IReadOnlyList<VideoTimeRange> keptRanges,
        double fps = 30.0)
    {
        var safeTitle = string.IsNullOrWhiteSpace(title) ? "JARVIS_EDIT" : title.Trim();
        var reel = Regex.Replace(string.IsNullOrWhiteSpace(reelName) ? "AX" : reelName.Trim().ToUpperInvariant(), @"[^A-Z0-9_]", "");
        if (reel.Length == 0) reel = "AX";
        if (reel.Length > 8) reel = reel[..8];

        var sb = new StringBuilder();
        sb.AppendLine($"TITLE: {safeTitle}");
        sb.AppendLine("FCM: NON-DROP FRAME");
        sb.AppendLine();

        double recCursor = 0;
        for (int i = 0; i < keptRanges.Count; i++)
        {
            var r = keptRanges[i];
            if (r.DurationSec <= 0.01) continue;
            var recEnd = recCursor + r.DurationSec;
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"{i + 1:D3}  {reel,-8} V     C        {FormatTimecode(r.StartSec, fps)} {FormatTimecode(r.EndSec, fps)} {FormatTimecode(recCursor, fps)} {FormatTimecode(recEnd, fps)}"));
            sb.AppendLine($"* FROM CLIP NAME: {sourceFileName}");
            sb.AppendLine();
            recCursor = recEnd;
        }
        return sb.ToString();
    }

    public static string BuildFcp7Xml(
        string sequenceName,
        string mediaFilePath,
        IReadOnlyList<VideoTimeRange> keptRanges,
        double fps = 30.0,
        int width = 1920,
        int height = 1080)
    {
        var timebase = Math.Max(1, (int)Math.Round(fps));
        var isNtsc = Math.Abs(fps - 29.97) < 0.05 || Math.Abs(fps - 23.976) < 0.05 || Math.Abs(fps - 59.94) < 0.05;
        var fileName = Path.GetFileName(mediaFilePath);
        var fileUrl = Uri.TryCreate(mediaFilePath, UriKind.Absolute, out var uri) && uri.IsFile
            ? uri.AbsoluteUri
            : new Uri(Path.GetFullPath(mediaFilePath)).AbsoluteUri;

        long ToFrames(double sec) => (long)Math.Max(0, Math.Round(Math.Max(0, sec) * timebase));

        var totalFrames = keptRanges.Sum(r => Math.Max(0L, ToFrames(r.EndSec) - ToFrames(r.StartSec)));
        var maxSourceFrame = keptRanges.Count == 0 ? totalFrames : keptRanges.Max(r => ToFrames(r.EndSec));

        XElement MakeRate() => new("rate",
            new XElement("timebase", timebase),
            new XElement("ntsc", isNtsc ? "TRUE" : "FALSE"));

        var fileId = "file-1";
        var videoItems = new List<XElement>();
        var audioItems = new List<XElement>();
        long cursor = 0;
        bool emittedFileDef = false;

        for (int i = 0; i < keptRanges.Count; i++)
        {
            var r = keptRanges[i];
            var inF = ToFrames(r.StartSec);
            var outF = ToFrames(r.EndSec);
            var durF = outF - inF;
            if (durF <= 0) continue;

            var fileEl = emittedFileDef
                ? new XElement("file", new XAttribute("id", fileId))
                : new XElement("file",
                    new XAttribute("id", fileId),
                    new XElement("name", fileName),
                    new XElement("pathurl", fileUrl),
                    MakeRate(),
                    new XElement("duration", Math.Max(maxSourceFrame, outF)));
            emittedFileDef = true;

            videoItems.Add(new XElement("clipitem",
                new XAttribute("id", $"clipitem-v-{i + 1}"),
                new XElement("name", fileName),
                new XElement("duration", Math.Max(maxSourceFrame, outF)),
                MakeRate(),
                new XElement("start", cursor),
                new XElement("end", cursor + durF),
                new XElement("in", inF),
                new XElement("out", outF),
                fileEl));

            audioItems.Add(new XElement("clipitem",
                new XAttribute("id", $"clipitem-a-{i + 1}"),
                new XElement("name", fileName),
                new XElement("duration", Math.Max(maxSourceFrame, outF)),
                MakeRate(),
                new XElement("start", cursor),
                new XElement("end", cursor + durF),
                new XElement("in", inF),
                new XElement("out", outF),
                new XElement("file", new XAttribute("id", fileId))));

            cursor += durF;
        }

        var doc = new XDocument(
            new XDeclaration("1.0", "UTF-8", null),
            new XDocumentType("xmeml", null, null, null),
            new XElement("xmeml",
                new XAttribute("version", "4"),
                new XElement("sequence",
                    new XElement("name", string.IsNullOrWhiteSpace(sequenceName) ? "JARVIS Sequence" : sequenceName),
                    new XElement("duration", totalFrames),
                    MakeRate(),
                    new XElement("media",
                        new XElement("video",
                            new XElement("format",
                                new XElement("samplecharacteristics",
                                    MakeRate(),
                                    new XElement("width", Math.Max(2, width)),
                                    new XElement("height", Math.Max(2, height)))),
                            new XElement("track", videoItems)),
                        new XElement("audio",
                            new XElement("track", audioItems))))));

        return doc.ToString();
    }

    public static IReadOnlyList<VideoTimeRange> InvertSilences(
        IReadOnlyList<VideoTimeRange> silences,
        double totalDurationSec,
        double paddingSec = 0.12,
        double minKeepSec = 0.25)
    {
        if (totalDurationSec <= 0) return Array.Empty<VideoTimeRange>();
        var pad = Math.Max(0, paddingSec);

        // Trim padding off each silence so speech has natural breath room on both sides.
        var trimmed = silences
            .Select(s => new VideoTimeRange(
                Math.Clamp(s.StartSec + pad, 0, totalDurationSec),
                Math.Clamp(s.EndSec - pad, 0, totalDurationSec)))
            .Where(s => s.EndSec > s.StartSec)
            .OrderBy(s => s.StartSec)
            .ToList();

        // Merge overlapping/adjacent silences.
        var merged = new List<VideoTimeRange>();
        foreach (var s in trimmed)
        {
            if (merged.Count > 0 && s.StartSec <= merged[^1].EndSec + 0.01)
                merged[^1] = merged[^1] with { EndSec = Math.Max(merged[^1].EndSec, s.EndSec) };
            else
                merged.Add(s);
        }

        // Invert into keep intervals.
        var keeps = new List<VideoTimeRange>();
        double cursor = 0;
        foreach (var s in merged)
        {
            if (s.StartSec - cursor >= minKeepSec)
                keeps.Add(new VideoTimeRange(cursor, s.StartSec));
            cursor = Math.Max(cursor, s.EndSec);
        }
        if (totalDurationSec - cursor >= minKeepSec)
            keeps.Add(new VideoTimeRange(cursor, totalDurationSec));

        return keeps;
    }

    public static IReadOnlyList<VideoTimeRange> ParseCutRanges(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Array.Empty<VideoTimeRange>();
        var result = new List<VideoTimeRange>();
        foreach (var part in raw.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var tok = part.Trim();
            var dash = tok.IndexOf('-');
            if (dash <= 0 || dash >= tok.Length - 1) continue;
            if (TryParseTimestamp(tok[..dash].Trim(), out var start)
                && TryParseTimestamp(tok[(dash + 1)..].Trim(), out var end)
                && end > start)
            {
                result.Add(new VideoTimeRange(start, end));
            }
        }
        return result;
    }

    public static bool TryParseTimestamp(string? text, out double seconds)
    {
        seconds = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim().Replace(',', '.');
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var direct) && double.IsFinite(direct) && direct >= 0)
        {
            seconds = direct;
            return true;
        }
        var parts = s.Split(':');
        if (parts.Length is 2 or 3)
        {
            double total = 0;
            foreach (var p in parts)
            {
                if (!double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v < 0) return false;
                total = total * 60.0 + v;
            }
            seconds = total;
            return true;
        }
        return false;
    }
}

public sealed record CapCutDraftSummary(
    string Name,
    string FolderPath,
    DateTime ModifiedUtc,
    double DurationSec,
    double Fps,
    int Width,
    int Height,
    int VideoTracks,
    int AudioTracks,
    int TextTracks,
    int TotalSegments,
    bool HasLockOrEditing,
    IReadOnlyList<string> SampleCaptions);

/// <summary>
/// Read-only inspector for local CapCut Desktop drafts (<c>draft_content.json</c>).
/// Handles microsecond timestamps and JSON-in-JSON text caption entries safely.
/// </summary>
public static class CapCutDraftInspector
{
    public static string DefaultDraftsRoot() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CapCut", "User Data", "Projects", "com.lveditor.draft");

    public static IReadOnlyList<CapCutDraftSummary> ListDrafts(string? draftsRoot = null, int max = 12)
    {
        var root = string.IsNullOrWhiteSpace(draftsRoot) ? DefaultDraftsRoot() : draftsRoot;
        if (!Directory.Exists(root)) return Array.Empty<CapCutDraftSummary>();

        var dirs = new List<DirectoryInfo>();
        try
        {
            foreach (var d in Directory.EnumerateDirectories(root))
            {
                var info = new DirectoryInfo(d);
                if (File.Exists(Path.Combine(d, "draft_content.json")))
                    dirs.Add(info);
            }
        }
        catch { return Array.Empty<CapCutDraftSummary>(); }

        return dirs
            .OrderByDescending(d => d.LastWriteTimeUtc)
            .Take(Math.Max(1, max))
            .Select(d => ReadDraft(d.FullName))
            .Where(s => s is not null)
            .Cast<CapCutDraftSummary>()
            .ToList();
    }

    public static CapCutDraftSummary? ReadDraft(string draftFolder)
    {
        try
        {
            var jsonPath = Path.Combine(draftFolder, "draft_content.json");
            if (!File.Exists(jsonPath)) return null;
            var fi = new FileInfo(jsonPath);
            using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
            var root = doc.RootElement;

            var name = Path.GetFileName(draftFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            double durationUs = root.TryGetProperty("duration", out var dEl) && dEl.ValueKind == JsonValueKind.Number ? dEl.GetDouble() : 0;
            double fps = root.TryGetProperty("fps", out var fEl) && fEl.ValueKind == JsonValueKind.Number ? fEl.GetDouble() : 30.0;
            int width = 0, height = 0;
            if (root.TryGetProperty("canvas_config", out var cc) && cc.ValueKind == JsonValueKind.Object)
            {
                if (cc.TryGetProperty("width", out var wEl) && wEl.ValueKind == JsonValueKind.Number) width = wEl.GetInt32();
                if (cc.TryGetProperty("height", out var hEl) && hEl.ValueKind == JsonValueKind.Number) height = hEl.GetInt32();
            }

            int videoTracks = 0, audioTracks = 0, textTracks = 0, totalSegments = 0;
            if (root.TryGetProperty("tracks", out var tracks) && tracks.ValueKind == JsonValueKind.Array)
            {
                foreach (var tr in tracks.EnumerateArray())
                {
                    var type = tr.TryGetProperty("type", out var tEl) ? (tEl.GetString() ?? "").ToLowerInvariant() : "";
                    if (type == "video") videoTracks++;
                    else if (type == "audio") audioTracks++;
                    else if (type == "text") textTracks++;
                    if (tr.TryGetProperty("segments", out var segs) && segs.ValueKind == JsonValueKind.Array)
                        totalSegments += segs.GetArrayLength();
                }
            }

            var captions = new List<string>();
            if (root.TryGetProperty("materials", out var mats) && mats.ValueKind == JsonValueKind.Object
                && mats.TryGetProperty("texts", out var texts) && texts.ValueKind == JsonValueKind.Array)
            {
                foreach (var txt in texts.EnumerateArray())
                {
                    if (captions.Count >= 6) break;
                    if (!txt.TryGetProperty("content", out var cEl)) continue;
                    var raw = cEl.ValueKind == JsonValueKind.String ? cEl.GetString() : cEl.GetRawText();
                    var extracted = ExtractCaptionText(raw);
                    if (!string.IsNullOrWhiteSpace(extracted))
                        captions.Add(extracted.Length > 60 ? extracted[..60] + "..." : extracted);
                }
            }

            bool hasLock = File.Exists(Path.Combine(draftFolder, "draft.lock"))
                || File.Exists(Path.Combine(draftFolder, ".lock"));

            return new CapCutDraftSummary(
                name, draftFolder, fi.LastWriteTimeUtc,
                durationUs / 1_000_000.0, fps, width, height,
                videoTracks, audioTracks, textTracks, totalSegments, hasLock, captions);
        }
        catch
        {
            return null;
        }
    }

    private static string ExtractCaptionText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var trimmed = raw.Trim();
        if (trimmed.StartsWith('{'))
        {
            try
            {
                using var inner = JsonDocument.Parse(trimmed);
                if (inner.RootElement.TryGetProperty("text", out var tEl) && tEl.ValueKind == JsonValueKind.String)
                    return (tEl.GetString() ?? "").Trim();
            }
            catch { }
        }
        return trimmed;
    }
}

/// <summary>
/// Curated library of verified Adobe After Effects motion graphics expressions.
/// </summary>
public static class AeExpressionLib
{
    private static readonly Dictionary<string, (string Description, string Code)> Expressions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["bounce"] = (
            "Overshoot / elastic bounce after the last keyframe (apply to Position, Scale, or Rotation).",
            "amp = 0.06; freq = 3.0; decay = 5.0; n = 0; if (numKeys > 0) { n = nearestKey(time).index; if (key(n).time > time) n--; } if (n == 0) { t = 0; } else { t = time - key(n).time; } if (n > 0 && t < 1.5) { v = velocityAtTime(key(n).time - thisComp.frameDuration/10); value + v * amp * Math.sin(freq * t * 2 * Math.PI) / Math.exp(decay * t); } else { value; }"),
        ["inertia"] = (
            "Smooth damped inertial settle on any keyframed transform property.",
            "n = 0; if (numKeys > 0) { n = nearestKey(time).index; if (key(n).time > time) n--; } if (n > 0) { t = time - key(n).time; amp = 0.04; freq = 2.0; decay = 4.0; v = velocityAtTime(key(n).time - 0.001); value + v * amp * Math.sin(freq * t * 2 * Math.PI) / Math.exp(decay * t); } else { value; }"),
        ["wiggle"] = (
            "Organic handheld camera or subtle drift motion (frequency=2/s, amplitude=12).",
            "wiggle(2, 12);"),
        ["loop_cycle"] = (
            "Infinite repeating cycle of existing keyframes.",
            "loopOut('cycle');"),
        ["loop_pingpong"] = (
            "Infinite back-and-forth ping-pong loop of existing keyframes.",
            "loopOut('pingpong');"),
        ["typewriter"] = (
            "Clean typewriter text reveal over 2 seconds (apply to Source Text).",
            "s = 0; e = 2; p = linear(time, s, e, 0, value.length); value.substr(0, Math.round(p));"),
        ["counter"] = (
            "Animated numeric counter with commas (apply to Source Text; adjust target/duration).",
            "startVal = 0; endVal = 10000; dur = 2; n = Math.round(easeOut(time, 0, dur, startVal, endVal)); n.toString().replace(/\\B(?=(\\d{3})+(?!\\d))/g, ',');"),
        ["parallax"] = (
            "Subtle Z-depth parallax driven by a control null named 'CameraControl'.",
            "ctrl = thisComp.layer('CameraControl').transform.position; depth = 0.25; value + (ctrl - [thisComp.width/2, thisComp.height/2]) * depth;"),
        ["audio_react"] = (
            "Scale pulse reacting to 'Audio Amplitude' layer ('Both Channels' slider).",
            "amp = thisComp.layer('Audio Amplitude').effect('Both Channels')('Slider'); s = linear(amp, 10, 40, 100, 118); [s, s];"),
    };

    public static IReadOnlyList<string> Names => Expressions.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();

    public static (string Description, string Code)? Get(string? name) =>
        !string.IsNullOrWhiteSpace(name) && Expressions.TryGetValue(name.Trim().Replace('-', '_'), out var entry)
            ? entry
            : null;

    public static string DescribeAll() =>
        string.Join("\n", Expressions.OrderBy(k => k.Key, StringComparer.Ordinal)
            .Select(kv => $"- {kv.Key}: {kv.Value.Description}"));
}
