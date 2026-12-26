using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Native Track 2 Video Editing &amp; Motion Graphics Bridge:
/// 1. Zero-setup FFmpeg/ffprobe auto-discovery (including CapCut's bundled binaries).
/// 2. Lossless/accurate trim, silence auto-cut (video / CMX 3600 EDL / FCP7 XML), scene detection,
///    9:16/1:1/4:5 reframe (crop or blur-pad), editing proxy, EBU R128 loudness normalize,
///    audio extract, thumbnail, palette GIF, concat, SRT/WebVTT generation &amp; shifting.
/// 3. CapCut local draft inspector, After Effects expression library &amp; headless aerender.exe runner.
/// 4. DaVinci Resolve external Python scripting bridge (Studio API + honest Free-tier guidance).
/// </summary>
internal static class VideoBridge
{
    private static readonly Regex SilenceStartRx = new(@"silence_start:\s*([0-9.]+)", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex SilenceEndRx = new(@"silence_end:\s*([0-9.]+)", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex PtsTimeRx = new(@"pts_time:\s*([0-9.]+)", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex DurationRx = new(@"Duration:\s*(\d{2}):(\d{2}):(\d{2})\.(\d{1,3})", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static string? _cachedFfmpeg;
    private static string? _cachedFfprobe;

    public static Task<string> RunAsync(string action, string args, Front front, CancellationToken ct)
    {
        var act = (action ?? "").Trim().ToLowerInvariant();
        return act switch
        {
            "probe" => RunProbeAsync(args, ct),
            "trim" => RunTrimAsync(args, ct),
            "cut_silence" => RunCutSilenceAsync(args, ct),
            "scene_detect" => RunSceneDetectAsync(args, ct),
            "reframe" => RunReframeAsync(args, ct),
            "proxy" => RunProxyAsync(args, ct),
            "normalize" => RunNormalizeAsync(args, ct),
            "extract_audio" => RunExtractAudioAsync(args, ct),
            "thumbnail" => RunThumbnailAsync(args, ct),
            "gif" => RunGifAsync(args, ct),
            "concat" => RunConcatAsync(args, ct),
            "srt" => Task.FromResult(RunSrt(args)),
            "edl" => Task.FromResult(RunEdl(args)),
            "capcut_drafts" => Task.FromResult(RunCapCutDrafts()),
            "capcut_info" => Task.FromResult(RunCapCutInfo(args)),
            "ae_expr" => Task.FromResult(RunAeExpression(args)),
            "ae_render" => RunAeRenderAsync(args, ct),
            "resolve_info" => RunResolveInfoAsync(ct),
            "resolve_markers" => RunResolveMarkersAsync(args, ct),
            "resolve_render" => RunResolveRenderAsync(ct),
            _ => throw new Miss($"Unknown video action '{act}'. Use probe, trim, cut_silence, scene_detect, reframe, proxy, normalize, extract_audio, thumbnail, gif, concat, srt, edl, capcut_drafts, capcut_info, ae_expr, ae_render, resolve_info, resolve_markers, or resolve_render."),
        };
    }

    // -------------------------------------------------------------------------
    // Tool Discovery (Zero manual PATH setup required)
    // -------------------------------------------------------------------------

    public static string? FindFfmpeg() => _cachedFfmpeg ??= FindBinary("ffmpeg.exe");
    public static string? FindFfprobe() => _cachedFfprobe ??= FindBinary("ffprobe.exe");

    private static string? FindBinary(string exeName)
    {
        // 1. Check PATH.
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim(), exeName);
                if (File.Exists(candidate)) return candidate;
            }
            catch { }
        }

        // 2. Check newest CapCut bundled version folder (great zero-install fallback!).
        try
        {
            var capCutApps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CapCut", "Apps");
            if (Directory.Exists(capCutApps))
            {
                foreach (var dir in Directory.EnumerateDirectories(capCutApps).OrderByDescending(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))
                {
                    var candidate = Path.Combine(dir, exeName);
                    if (File.Exists(candidate)) return candidate;
                }
            }
        }
        catch { }

        // 3. Common Windows package locations.
        var knownDirs = new[]
        {
            @"C:\ffmpeg\bin",
            @"C:\ProgramData\chocolatey\bin",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "scoop", "shims"),
        };
        foreach (var dir in knownDirs)
        {
            var candidate = Path.Combine(dir, exeName);
            if (File.Exists(candidate)) return candidate;
        }

        try
        {
            var wingetPkgs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(wingetPkgs))
            {
                var hit = Directory.EnumerateFiles(wingetPkgs, exeName, SearchOption.AllDirectories).FirstOrDefault();
                if (hit is not null) return hit;
            }
        }
        catch { }

        return null;
    }

    public static string? FindAeRender()
    {
        try
        {
            const string adobeRoot = @"C:\Program Files\Adobe";
            if (!Directory.Exists(adobeRoot)) return null;
            foreach (var dir in Directory.EnumerateDirectories(adobeRoot, "Adobe After Effects*")
                .OrderByDescending(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))
            {
                var candidate = Path.Combine(dir, "Support Files", "aerender.exe");
                if (File.Exists(candidate)) return candidate;
            }
        }
        catch { }
        return null;
    }

    private static string? FindPython()
    {
        foreach (var name in new[] { "python.exe", "python3.exe" })
        {
            var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var p = Path.Combine(dir.Trim(), name);
                    if (File.Exists(p) && !p.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase))
                        return p;
                }
                catch { }
            }
        }
        try
        {
            var pyRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Python");
            if (Directory.Exists(pyRoot))
            {
                foreach (var dir in Directory.EnumerateDirectories(pyRoot, "Python*").OrderByDescending(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))
                {
                    var p = Path.Combine(dir, "python.exe");
                    if (File.Exists(p)) return p;
                }
            }
        }
        catch { }
        return null;
    }

    // -------------------------------------------------------------------------
    // Safe Subprocess Execution (ArgumentList + Concurrent Stdout/Stderr Drain)
    // -------------------------------------------------------------------------

    private sealed record ProcResult(int ExitCode, string StdOut, string StdErr);

    private static async Task<ProcResult> RunProcessAsync(
        string exePath,
        IReadOnlyList<string> argList,
        TimeSpan timeout,
        CancellationToken ct,
        IDictionary<string, string>? envVars = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in argList) psi.ArgumentList.Add(a);
        if (envVars is not null)
        {
            foreach (var (k, v) in envVars) psi.Environment[k] = v;
        }

        using var proc = Process.Start(psi) ?? throw new Miss($"Could not start {Path.GetFileName(exePath)}.");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeout);

        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();

        try
        {
            await proc.WaitForExitAsync(linked.Token);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            if (ct.IsCancellationRequested) throw;
            throw new Miss($"{Path.GetFileName(exePath)} timed out after {timeout.TotalSeconds:F0}s.");
        }

        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        return new ProcResult(proc.ExitCode, stdout, stderr);
    }

    // -------------------------------------------------------------------------
    // FFmpeg / ffprobe Media Actions
    // -------------------------------------------------------------------------

    private static string RequireFfmpeg() =>
        FindFfmpeg() ?? throw new Miss("FFmpeg was not found (checked PATH, CapCut Apps, and WinGet).");

    private static Dictionary<string, string> ParseMap(string args)
    {
        var _ = PhotoGradeSpec.ParseArgs(args, out var map);
        // Also capture any bare tokens and preserve known keys that PhotoGradeSpec doesn't consume.
        foreach (var tok in PhotoGradeSpec.Tokenize(args ?? ""))
        {
            var eq = tok.IndexOf('=');
            if (eq <= 0) continue;
            var k = tok[..eq].Trim().ToLowerInvariant();
            var v = tok[(eq + 1)..].Trim().Trim('"', '\'');
            map[k] = v;
        }
        return map;
    }

    private static string RequireInputPath(Dictionary<string, string> map, string action)
    {
        if (!map.TryGetValue("path", out var p) || string.IsNullOrWhiteSpace(p))
            throw new Miss($"{action} requires path=<file>.");
        p = Path.GetFullPath(Environment.ExpandEnvironmentVariables(p));
        if (!File.Exists(p))
            throw new Miss($"File not found: {p}");
        return p;
    }

    private static string BuildOutputPath(Dictionary<string, string> map, string inputPath, string suffix, string? forcedExt = null)
    {
        if (map.TryGetValue("out", out var custom) && !string.IsNullOrWhiteSpace(custom))
            return Path.GetFullPath(Environment.ExpandEnvironmentVariables(custom));
        if (map.TryGetValue("overwrite", out var ov) && ov.Equals("true", StringComparison.OrdinalIgnoreCase))
            return inputPath;
        var dir = Path.GetDirectoryName(inputPath) ?? "";
        var stem = Path.GetFileNameWithoutExtension(inputPath);
        var ext = forcedExt ?? Path.GetExtension(inputPath);
        if (string.IsNullOrEmpty(ext)) ext = ".mp4";
        return Path.Combine(dir, $"{stem}{suffix}{ext}");
    }

    private static async Task<string> RunProbeAsync(string args, CancellationToken ct)
    {
        var map = ParseMap(args);
        var path = RequireInputPath(map, "probe");
        var ffprobe = FindFfprobe();
        if (ffprobe is not null)
        {
            var res = await RunProcessAsync(ffprobe, new[] { "-v", "error", "-show_format", "-show_streams", "-of", "json", path }, TimeSpan.FromSeconds(30), ct);
            if (res.ExitCode == 0 && !string.IsNullOrWhiteSpace(res.StdOut))
            {
                using var doc = JsonDocument.Parse(res.StdOut);
                var root = doc.RootElement;
                double dur = 0;
                long size = 0, bitrate = 0;
                if (root.TryGetProperty("format", out var fmt))
                {
                    if (fmt.TryGetProperty("duration", out var dEl) && double.TryParse(dEl.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) dur = d;
                    if (fmt.TryGetProperty("size", out var sEl) && long.TryParse(sEl.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var sz)) size = sz;
                    if (fmt.TryGetProperty("bit_rate", out var bEl) && long.TryParse(bEl.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var br)) bitrate = br;
                }
                string vInfo = "no video", aInfo = "no audio";
                if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
                {
                    foreach (var st in streams.EnumerateArray())
                    {
                        var type = st.TryGetProperty("codec_type", out var ctEl) ? ctEl.GetString() : "";
                        var codec = st.TryGetProperty("codec_name", out var cnEl) ? cnEl.GetString() ?? "?" : "?";
                        if (type == "video" && vInfo == "no video")
                        {
                            int w = st.TryGetProperty("width", out var wEl) ? wEl.GetInt32() : 0;
                            int h = st.TryGetProperty("height", out var hEl) ? hEl.GetInt32() : 0;
                            var fps = ParseRatio(st.TryGetProperty("r_frame_rate", out var rEl) ? rEl.GetString() : null);
                            vInfo = $"{codec} {w}x{h} @ {fps:0.##}fps";
                        }
                        else if (type == "audio" && aInfo == "no audio")
                        {
                            var sr = st.TryGetProperty("sample_rate", out var srEl) ? srEl.GetString() ?? "?" : "?";
                            int ch = st.TryGetProperty("channels", out var chEl) ? chEl.GetInt32() : 0;
                            aInfo = $"{codec} {sr}Hz {ch}ch";
                        }
                    }
                }
                return $"Media: {Path.GetFileName(path)} | {dur:0.##}s | {vInfo} | {aInfo} | {size / (1024.0 * 1024.0):F2} MB ({bitrate / 1000.0:F0} kbps)";
            }
        }

        // Fallback to ffmpeg -i stderr parsing.
        var ffmpeg = RequireFfmpeg();
        var fRes = await RunProcessAsync(ffmpeg, new[] { "-hide_banner", "-i", path }, TimeSpan.FromSeconds(20), ct);
        var durLine = fRes.StdErr.Split('\n').FirstOrDefault(l => l.Contains("Duration:", StringComparison.OrdinalIgnoreCase))?.Trim() ?? "unknown";
        var vLine = fRes.StdErr.Split('\n').FirstOrDefault(l => l.Contains("Video:", StringComparison.OrdinalIgnoreCase))?.Trim() ?? "";
        return $"Media: {Path.GetFileName(path)} | {durLine} {vLine}".Trim();
    }

    private static async Task<double> ProbeDurationSecondsAsync(string path, CancellationToken ct)
    {
        var ffprobe = FindFfprobe();
        if (ffprobe is not null)
        {
            var res = await RunProcessAsync(ffprobe, new[] { "-v", "error", "-show_entries", "format=duration", "-of", "default=noprint_wrappers=1:nokey=1", path }, TimeSpan.FromSeconds(20), ct);
            if (res.ExitCode == 0 && double.TryParse(res.StdOut.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d > 0)
                return d;
        }
        var ffmpeg = RequireFfmpeg();
        var fRes = await RunProcessAsync(ffmpeg, new[] { "-hide_banner", "-i", path }, TimeSpan.FromSeconds(20), ct);
        var m = DurationRx.Match(fRes.StdErr);
        if (m.Success)
        {
            int hh = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            int mm = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            int ss = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            var frac = int.Parse(m.Groups[4].Value.PadRight(3, '0')[..3], CultureInfo.InvariantCulture);
            return hh * 3600 + mm * 60 + ss + frac / 1000.0;
        }
        return 0;
    }

    private static async Task<string> RunTrimAsync(string args, CancellationToken ct)
    {
        var map = ParseMap(args);
        var path = RequireInputPath(map, "trim");
        var ffmpeg = RequireFfmpeg();

        double startSec = 0;
        if (map.TryGetValue("start", out var sStr) && TimelineExchange.TryParseTimestamp(sStr, out var s)) startSec = s;

        double? endSec = null;
        if (map.TryGetValue("end", out var eStr) && TimelineExchange.TryParseTimestamp(eStr, out var e)) endSec = e;
        double? durSec = null;
        if (map.TryGetValue("duration", out var dStr) && TimelineExchange.TryParseTimestamp(dStr, out var d)) durSec = d;

        bool accurate = map.TryGetValue("accurate", out var acc) && acc.Equals("true", StringComparison.OrdinalIgnoreCase);
        var outPath = BuildOutputPath(map, path, "_trimmed");

        var cmd = new List<string> { "-y", "-ss", startSec.ToString("0.###", CultureInfo.InvariantCulture), "-i", path };
        if (durSec is { } dv && dv > 0)
            cmd.AddRange(new[] { "-t", dv.ToString("0.###", CultureInfo.InvariantCulture) });
        else if (endSec is { } ev && ev > startSec)
            cmd.AddRange(new[] { "-t", (ev - startSec).ToString("0.###", CultureInfo.InvariantCulture) });

        if (accurate)
            cmd.AddRange(new[] { "-c:v", "libx264", "-preset", "veryfast", "-crf", "18", "-c:a", "aac", "-b:a", "192k" });
        else
            cmd.AddRange(new[] { "-c", "copy", "-avoid_negative_ts", "make_zero" });

        cmd.Add(outPath);
        var res = await RunProcessAsync(ffmpeg, cmd, TimeSpan.FromMinutes(5), ct);
        if (res.ExitCode != 0) throw new Miss($"FFmpeg trim failed: {Tail(res.StdErr)}");
        return $"Trimmed ({(accurate ? "frame-accurate H.264" : "lossless copy")}) -> {outPath}";
    }

    private static async Task<string> RunCutSilenceAsync(string args, CancellationToken ct)
    {
        var map = ParseMap(args);
        var path = RequireInputPath(map, "cut_silence");
        var ffmpeg = RequireFfmpeg();

        double noiseDb = GetDouble(map, "noise_db", -32);
        double minSilence = Math.Clamp(GetDouble(map, "min_silence", 0.45), 0.15, 10.0);
        double padding = Math.Clamp(GetDouble(map, "padding", 0.12), 0.0, 1.0);
        var mode = (map.TryGetValue("mode", out var m) ? m : "video").Trim().ToLowerInvariant();
        double fps = Math.Clamp(GetDouble(map, "fps", 30.0), 1.0, 120.0);

        var totalDur = await ProbeDurationSecondsAsync(path, ct);
        if (totalDur <= 0.1) throw new Miss("Could not determine video duration for silence detection.");

        // Pass 1: silencedetect.
        var detectArgs = new[]
        {
            "-hide_banner", "-i", path,
            "-af", string.Create(CultureInfo.InvariantCulture, $"silencedetect=noise={noiseDb:0.#}dB:d={minSilence:0.##}"),
            "-f", "null", "-",
        };
        var dRes = await RunProcessAsync(ffmpeg, detectArgs, TimeSpan.FromMinutes(3), ct);
        var silences = ParseSilences(dRes.StdErr, totalDur);
        var keeps = TimelineExchange.InvertSilences(silences, totalDur, paddingSec: padding, minKeepSec: 0.25);

        if (keeps.Count == 0)
            return $"No speech segments found above {noiseDb}dB (detected {silences.Count} silent span(s) across {totalDur:0.#}s). Try lowering noise_db (e.g. -40).";

        double keptDur = keeps.Sum(k => k.DurationSec);
        double saved = Math.Max(0, totalDur - keptDur);
        var dir = Path.GetDirectoryName(path) ?? "";
        var stem = Path.GetFileNameWithoutExtension(path);

        if (mode is "edl" or "xml" || keeps.Count > 80)
        {
            var edlPath = Path.Combine(dir, $"{stem}_nosilence.edl");
            var xmlPath = Path.Combine(dir, $"{stem}_nosilence.xml");
            await File.WriteAllTextAsync(edlPath, TimelineExchange.BuildCmx3600Edl(stem, "AX", Path.GetFileName(path), keeps, fps), Encoding.UTF8, ct);
            await File.WriteAllTextAsync(xmlPath, TimelineExchange.BuildFcp7Xml(stem + "_nosilence", path, keeps, fps), Encoding.UTF8, ct);
            var reason = keeps.Count > 80 && mode == "video"
                ? $" ({keeps.Count} segments exceeds 80-segment FFmpeg filter limit; exported timeline XML/EDL instead)"
                : "";
            return $"Exported {keeps.Count} kept segment(s) (cuts {saved:0.#}s of silence){reason}: {edlPath} & {xmlPath}. Import via File -> Import -> Timeline in Premiere Pro or DaVinci Resolve.";
        }

        // Pass 2: FFmpeg filter_complex trim+concat.
        var outPath = BuildOutputPath(map, path, "_nosilence", ".mp4");
        var fc = new StringBuilder();
        var concatInputs = new StringBuilder();
        for (int i = 0; i < keeps.Count; i++)
        {
            var k = keeps[i];
            fc.Append(CultureInfo.InvariantCulture, $"[0:v]trim=start={k.StartSec:0.###}:end={k.EndSec:0.###},setpts=PTS-STARTPTS[v{i}];");
            fc.Append(CultureInfo.InvariantCulture, $"[0:a]atrim=start={k.StartSec:0.###}:end={k.EndSec:0.###},asetpts=PTS-STARTPTS[a{i}];");
            concatInputs.Append($"[v{i}][a{i}]");
        }
        fc.Append($"{concatInputs}concat=n={keeps.Count}:v=1:a=1[outv][outa]");

        var cutArgs = new[]
        {
            "-y", "-i", path,
            "-filter_complex", fc.ToString(),
            "-map", "[outv]", "-map", "[outa]",
            "-c:v", "libx264", "-preset", "veryfast", "-crf", "19",
            "-c:a", "aac", "-b:a", "192k",
            outPath,
        };
        var cRes = await RunProcessAsync(ffmpeg, cutArgs, TimeSpan.FromMinutes(5), ct);
        if (cRes.ExitCode != 0) throw new Miss($"FFmpeg cut_silence failed: {Tail(cRes.StdErr)}");
        return $"Removed {saved:0.#}s of silence ({keeps.Count} kept clips, {totalDur:0.#}s -> {keptDur:0.#}s) -> {outPath}";
    }

    private static List<VideoTimeRange> ParseSilences(string stderr, double totalDur)
    {
        var list = new List<VideoTimeRange>();
        double? start = null;
        foreach (var line in stderr.Split('\n'))
        {
            var sm = SilenceStartRx.Match(line);
            if (sm.Success && double.TryParse(sm.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var sv))
            {
                start = sv;
                continue;
            }
            var em = SilenceEndRx.Match(line);
            if (em.Success && double.TryParse(em.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var ev))
            {
                var s = start ?? 0;
                if (ev > s) list.Add(new VideoTimeRange(s, ev));
                start = null;
            }
        }
        if (start is { } open && totalDur > open)
            list.Add(new VideoTimeRange(open, totalDur));
        return list;
    }

    private static async Task<string> RunSceneDetectAsync(string args, CancellationToken ct)
    {
        var map = ParseMap(args);
        var path = RequireInputPath(map, "scene_detect");
        var ffmpeg = RequireFfmpeg();
        double thresh = Math.Clamp(GetDouble(map, "thresh", 0.35), 0.05, 0.95);
        bool writeEdl = map.TryGetValue("edl", out var ed) && ed.Equals("true", StringComparison.OrdinalIgnoreCase);

        var cmd = new[]
        {
            "-hide_banner", "-i", path,
            "-vf", string.Create(CultureInfo.InvariantCulture, $"select='gt(scene,{thresh:0.##})',showinfo"),
            "-f", "null", "-",
        };
        var res = await RunProcessAsync(ffmpeg, cmd, TimeSpan.FromMinutes(3), ct);
        var cuts = new List<double>();
        foreach (Match m in PtsTimeRx.Matches(res.StdErr))
        {
            if (cuts.Count >= 100) break;
            if (double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var t))
                cuts.Add(t);
        }

        string edlNote = "";
        if (writeEdl && cuts.Count > 0)
        {
            var dur = await ProbeDurationSecondsAsync(path, ct);
            var ranges = new List<VideoTimeRange>();
            double prev = 0;
            foreach (var c in cuts)
            {
                if (c > prev + 0.1) ranges.Add(new VideoTimeRange(prev, c));
                prev = c;
            }
            if (dur > prev + 0.1) ranges.Add(new VideoTimeRange(prev, dur));
            var edlPath = Path.Combine(Path.GetDirectoryName(path) ?? "", Path.GetFileNameWithoutExtension(path) + "_scenes.edl");
            await File.WriteAllTextAsync(edlPath, TimelineExchange.BuildCmx3600Edl("SCENES", "AX", Path.GetFileName(path), ranges, 30), Encoding.UTF8, ct);
            edlNote = $" | Saved EDL: {edlPath}";
        }

        var sample = string.Join(", ", cuts.Take(20).Select(t => $"{t:0.##}s"));
        return $"Detected {cuts.Count} scene cut(s) (thresh={thresh:0.##}): {(sample.Length > 0 ? sample : "(none)")}{(cuts.Count > 20 ? " ..." : "")}{edlNote}";
    }

    private static async Task<string> RunReframeAsync(string args, CancellationToken ct)
    {
        var map = ParseMap(args);
        var path = RequireInputPath(map, "reframe");
        var ffmpeg = RequireFfmpeg();

        var aspect = (map.TryGetValue("aspect", out var a) ? a : "9:16").Trim();
        var mode = (map.TryGetValue("mode", out var m) ? m : "crop").Trim().ToLowerInvariant();
        var (w, h, tag) = aspect switch
        {
            "9:16" => (1080, 1920, "9x16"),
            "1:1" => (1080, 1080, "1x1"),
            "4:5" => (1080, 1350, "4x5"),
            "16:9" => (1920, 1080, "16x9"),
            _ => throw new Miss("aspect must be 9:16, 1:1, 4:5, or 16:9."),
        };

        var outPath = BuildOutputPath(map, path, $"_{tag}", ".mp4");
        var cmd = new List<string> { "-y", "-i", path };
        if (mode == "blurpad")
        {
            var fc = $"[0:v]scale={w}:{h}:force_original_aspect_ratio=increase,crop={w}:{h},boxblur=20:5[bg];"
                   + $"[0:v]scale={w}:{h}:force_original_aspect_ratio=decrease[fg];"
                   + "[bg][fg]overlay=(W-w)/2:(H-h)/2[outv]";
            cmd.AddRange(new[] { "-filter_complex", fc, "-map", "[outv]", "-map", "0:a?" });
        }
        else
        {
            cmd.AddRange(new[] { "-vf", $"scale={w}:{h}:force_original_aspect_ratio=increase,crop={w}:{h}" });
        }
        cmd.AddRange(new[] { "-c:v", "libx264", "-preset", "veryfast", "-crf", "19", "-c:a", "aac", "-b:a", "192k", outPath });

        var res = await RunProcessAsync(ffmpeg, cmd, TimeSpan.FromMinutes(5), ct);
        if (res.ExitCode != 0) throw new Miss($"FFmpeg reframe failed: {Tail(res.StdErr)}");
        return $"Reframed to {aspect} ({w}x{h}, {mode}) -> {outPath}";
    }

    private static async Task<string> RunProxyAsync(string args, CancellationToken ct)
    {
        var map = ParseMap(args);
        var path = RequireInputPath(map, "proxy");
        var ffmpeg = RequireFfmpeg();
        int height = Math.Clamp((int)Math.Round(GetDouble(map, "height", 720)), 360, 1080);
        var outPath = BuildOutputPath(map, path, "_proxy", ".mp4");

        var cmd = new[]
        {
            "-y", "-i", path,
            "-vf", $"scale=-2:{height}",
            "-c:v", "libx264", "-preset", "ultrafast", "-crf", "22", "-g", "15", "-tune", "fastdecode",
            "-c:a", "aac", "-b:a", "128k",
            outPath,
        };
        var res = await RunProcessAsync(ffmpeg, cmd, TimeSpan.FromMinutes(5), ct);
        if (res.ExitCode != 0) throw new Miss($"FFmpeg proxy failed: {Tail(res.StdErr)}");
        return $"Created {height}p editing proxy -> {outPath}";
    }

    private static async Task<string> RunNormalizeAsync(string args, CancellationToken ct)
    {
        var map = ParseMap(args);
        var path = RequireInputPath(map, "normalize");
        var ffmpeg = RequireFfmpeg();
        double lufs = Math.Clamp(GetDouble(map, "lufs", -14), -30, -8);
        double tp = Math.Clamp(GetDouble(map, "tp", -1.5), -6, 0);
        var outPath = BuildOutputPath(map, path, "_norm");

        var cmd = new[]
        {
            "-y", "-i", path,
            "-c:v", "copy",
            "-af", string.Create(CultureInfo.InvariantCulture, $"loudnorm=I={lufs:0.#}:TP={tp:0.#}:LRA=11"),
            "-c:a", "aac", "-b:a", "192k",
            outPath,
        };
        var res = await RunProcessAsync(ffmpeg, cmd, TimeSpan.FromMinutes(5), ct);
        if (res.ExitCode != 0) throw new Miss($"FFmpeg normalize failed: {Tail(res.StdErr)}");
        return $"Normalized loudness to {lufs:0.#} LUFS (TP {tp:0.#} dB) -> {outPath}";
    }

    private static async Task<string> RunExtractAudioAsync(string args, CancellationToken ct)
    {
        var map = ParseMap(args);
        var path = RequireInputPath(map, "extract_audio");
        var ffmpeg = RequireFfmpeg();
        var fmt = (map.TryGetValue("format", out var f) ? f : "wav").Trim().ToLowerInvariant().TrimStart('.');
        if (fmt is not ("wav" or "mp3")) throw new Miss("format must be wav or mp3.");
        var outPath = BuildOutputPath(map, path, "", "." + fmt);

        var cmd = fmt == "wav"
            ? new[] { "-y", "-i", path, "-vn", "-acodec", "pcm_s16le", "-ar", "48000", "-ac", "2", outPath }
            : new[] { "-y", "-i", path, "-vn", "-c:a", "libmp3lame", "-b:a", "320k", outPath };
        var res = await RunProcessAsync(ffmpeg, cmd, TimeSpan.FromMinutes(3), ct);
        if (res.ExitCode != 0) throw new Miss($"FFmpeg extract_audio failed: {Tail(res.StdErr)}");
        return $"Extracted audio ({fmt}) -> {outPath}";
    }

    private static async Task<string> RunThumbnailAsync(string args, CancellationToken ct)
    {
        var map = ParseMap(args);
        var path = RequireInputPath(map, "thumbnail");
        var ffmpeg = RequireFfmpeg();
        var outPath = BuildOutputPath(map, path, "_thumb", ".jpg");

        var cmd = new List<string> { "-y" };
        if (map.TryGetValue("time", out var tStr) && TimelineExchange.TryParseTimestamp(tStr, out var ts))
            cmd.AddRange(new[] { "-ss", ts.ToString("0.###", CultureInfo.InvariantCulture), "-i", path, "-frames:v", "1" });
        else
            cmd.AddRange(new[] { "-i", path, "-vf", "thumbnail=60", "-frames:v", "1" });
        cmd.AddRange(new[] { "-q:v", "2", outPath });

        var res = await RunProcessAsync(ffmpeg, cmd, TimeSpan.FromMinutes(1), ct);
        if (res.ExitCode != 0) throw new Miss($"FFmpeg thumbnail failed: {Tail(res.StdErr)}");
        return $"Saved thumbnail -> {outPath}";
    }

    private static async Task<string> RunGifAsync(string args, CancellationToken ct)
    {
        var map = ParseMap(args);
        var path = RequireInputPath(map, "gif");
        var ffmpeg = RequireFfmpeg();
        double start = Math.Max(0, GetDouble(map, "start", 0));
        double dur = Math.Clamp(GetDouble(map, "duration", 5), 0.5, 30);
        int fps = Math.Clamp((int)Math.Round(GetDouble(map, "fps", 15)), 5, 30);
        int width = Math.Clamp((int)Math.Round(GetDouble(map, "width", 480)), 160, 1280);
        var outPath = BuildOutputPath(map, path, "", ".gif");

        var vf = $"fps={fps},scale={width}:-1:flags=lanczos,split[s0][s1];[s0]palettegen[p];[s1][p]paletteuse";
        var cmd = new[]
        {
            "-y",
            "-ss", start.ToString("0.###", CultureInfo.InvariantCulture),
            "-t", dur.ToString("0.###", CultureInfo.InvariantCulture),
            "-i", path, "-vf", vf, outPath,
        };
        var res = await RunProcessAsync(ffmpeg, cmd, TimeSpan.FromMinutes(2), ct);
        if (res.ExitCode != 0) throw new Miss($"FFmpeg gif failed: {Tail(res.StdErr)}");
        return $"Created palette-optimized GIF ({width}px, {fps}fps, {dur:0.#}s) -> {outPath}";
    }

    private static async Task<string> RunConcatAsync(string args, CancellationToken ct)
    {
        var map = ParseMap(args);
        if (!map.TryGetValue("paths", out var raw) || string.IsNullOrWhiteSpace(raw))
            throw new Miss("concat requires paths=\"a.mp4;b.mp4;...\".");
        var files = raw.Split(new[] { ';', '|' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(p => Path.GetFullPath(Environment.ExpandEnvironmentVariables(p.Trim().Trim('"', '\''))))
            .ToList();
        if (files.Count < 2) throw new Miss("concat requires at least 2 input files.");
        foreach (var f in files) if (!File.Exists(f)) throw new Miss($"File not found: {f}");

        var ffmpeg = RequireFfmpeg();
        var outPath = BuildOutputPath(map, files[0], "_joined", ".mp4");
        var tempList = Path.Combine(Path.GetTempPath(), $"jarvis_concat_{Guid.NewGuid():N}.txt");
        try
        {
            var lines = files.Select(f => $"file '{f.Replace("'", "'\\''")}'");
            await File.WriteAllLinesAsync(tempList, lines, new UTF8Encoding(false), ct);
            var res = await RunProcessAsync(ffmpeg, new[] { "-y", "-f", "concat", "-safe", "0", "-i", tempList, "-c", "copy", outPath }, TimeSpan.FromMinutes(5), ct);
            if (res.ExitCode != 0) throw new Miss($"FFmpeg concat failed: {Tail(res.StdErr)}");
            return $"Joined {files.Count} clip(s) -> {outPath}";
        }
        finally
        {
            try { if (File.Exists(tempList)) File.Delete(tempList); } catch { }
        }
    }

    // -------------------------------------------------------------------------
    // Subtitles, Timeline Exchange, CapCut, After Effects & DaVinci Resolve
    // -------------------------------------------------------------------------

    private static string RunSrt(string args)
    {
        var map = ParseMap(args);
        if (map.TryGetValue("shift", out var shiftStr) && double.TryParse(shiftStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var shiftSec))
        {
            var path = RequireInputPath(map, "srt");
            var cues = SubtitleEngine.ParseSrt(File.ReadAllText(path));
            if (cues.Count == 0) throw new Miss($"No subtitle cues found in {path}.");
            var shifted = SubtitleEngine.Shift(cues, shiftSec);
            var outPath = BuildOutputPath(map, path, "_shifted", Path.GetExtension(path));
            File.WriteAllText(outPath, outPath.EndsWith(".vtt", StringComparison.OrdinalIgnoreCase) ? SubtitleEngine.ToVtt(shifted) : SubtitleEngine.ToSrt(shifted), new UTF8Encoding(false));
            return $"Shifted {shifted.Count} cue(s) by {shiftSec:+0.##;-0.##;0}s -> {outPath}";
        }

        if (map.TryGetValue("text", out var text) && !string.IsNullOrWhiteSpace(text))
        {
            double dur = Math.Max(1.0, GetDouble(map, "duration", 10.0));
            var cues = SubtitleEngine.FromTranscript(text, dur);
            var outPath = map.TryGetValue("out", out var custom) && !string.IsNullOrWhiteSpace(custom)
                ? Path.GetFullPath(Environment.ExpandEnvironmentVariables(custom))
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "jarvis_captions.srt");
            var dir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var content = outPath.EndsWith(".vtt", StringComparison.OrdinalIgnoreCase) ? SubtitleEngine.ToVtt(cues) : SubtitleEngine.ToSrt(cues);
            File.WriteAllText(outPath, content, new UTF8Encoding(false));
            return $"Generated {cues.Count} subtitle cue(s) ({dur:0.#}s) -> {outPath}";
        }

        throw new Miss("srt requires either (path=<file.srt> shift=<seconds>) or (text=\"...\" duration=<seconds> out=<file.srt>).");
    }

    private static string RunEdl(string args)
    {
        var map = ParseMap(args);
        var path = RequireInputPath(map, "edl");
        if (!map.TryGetValue("cuts", out var cutsRaw) || string.IsNullOrWhiteSpace(cutsRaw))
            throw new Miss("edl requires cuts=\"0-5.2,8.1-14.0\".");
        var ranges = TimelineExchange.ParseCutRanges(cutsRaw);
        if (ranges.Count == 0) throw new Miss("Could not parse any valid start-end ranges from cuts.");

        double fps = Math.Clamp(GetDouble(map, "fps", 30.0), 1, 120);
        int w = Math.Max(2, (int)Math.Round(GetDouble(map, "width", 1920)));
        int h = Math.Max(2, (int)Math.Round(GetDouble(map, "height", 1080)));
        var dir = Path.GetDirectoryName(path) ?? "";
        var stem = Path.GetFileNameWithoutExtension(path);
        var edlPath = Path.Combine(dir, $"{stem}_edit.edl");
        var xmlPath = Path.Combine(dir, $"{stem}_edit.xml");
        File.WriteAllText(edlPath, TimelineExchange.BuildCmx3600Edl(stem, "AX", Path.GetFileName(path), ranges, fps), new UTF8Encoding(false));
        File.WriteAllText(xmlPath, TimelineExchange.BuildFcp7Xml(stem + "_edit", path, ranges, fps, w, h), new UTF8Encoding(false));
        return $"Exported {ranges.Count} cut(s) at {fps:0.##}fps -> {edlPath} & {xmlPath}. Import via File -> Import -> Timeline in Premiere Pro or DaVinci Resolve.";
    }

    private static string RunCapCutDrafts()
    {
        var drafts = CapCutDraftInspector.ListDrafts(max: 12);
        if (drafts.Count == 0) return "No local CapCut drafts found.";
        var lines = drafts.Select(d =>
            $"- {d.Name}: {d.DurationSec:0.#}s | {d.Width}x{d.Height} @ {d.Fps:0.#}fps | V:{d.VideoTracks} A:{d.AudioTracks} T:{d.TextTracks} ({d.TotalSegments} segs){(d.HasLockOrEditing ? " [LOCKED]" : "")}");
        return "CapCut Drafts:\n" + string.Join("\n", lines);
    }

    private static string RunCapCutInfo(string args)
    {
        var map = ParseMap(args);
        var drafts = CapCutDraftInspector.ListDrafts(max: 40);
        if (drafts.Count == 0) return "No local CapCut drafts found.";
        var targetName = map.TryGetValue("draft", out var dn) ? dn : map.TryGetValue("value", out var v) ? v : "";
        var draft = string.IsNullOrWhiteSpace(targetName)
            ? drafts[0]
            : drafts.FirstOrDefault(d => d.Name.Equals(targetName, StringComparison.OrdinalIgnoreCase)
                || d.Name.Contains(targetName, StringComparison.OrdinalIgnoreCase));
        if (draft is null) throw new Miss($"CapCut draft '{targetName}' not found.");

        var caps = draft.SampleCaptions.Count > 0
            ? " | Captions: " + string.Join(" / ", draft.SampleCaptions.Select(c => $"\"{c}\""))
            : "";
        return $"Draft '{draft.Name}' ({draft.FolderPath}): {draft.DurationSec:0.##}s | {draft.Width}x{draft.Height} @ {draft.Fps:0.#}fps | Tracks V:{draft.VideoTracks} A:{draft.AudioTracks} T:{draft.TextTracks} | Segments: {draft.TotalSegments} | Locked: {draft.HasLockOrEditing}{caps}";
    }

    private static string RunAeExpression(string args)
    {
        var map = ParseMap(args);
        var name = map.TryGetValue("name", out var n) ? n : map.TryGetValue("value", out var v) ? v : "list";
        if (string.IsNullOrWhiteSpace(name) || name.Equals("list", StringComparison.OrdinalIgnoreCase))
            return "After Effects Expressions:\n" + AeExpressionLib.DescribeAll();
        var expr = AeExpressionLib.Get(name)
            ?? throw new Miss($"Unknown expression '{name}'. Available: {string.Join(", ", AeExpressionLib.Names)}");
        return $"AE Expression '{name}': {expr.Description}\nCode:\n{expr.Code}";
    }

    private static async Task<string> RunAeRenderAsync(string args, CancellationToken ct)
    {
        var aeRender = FindAeRender()
            ?? throw new Miss("aerender.exe not found under C:\\Program Files\\Adobe\\Adobe After Effects*.");
        var map = ParseMap(args);
        if (!map.TryGetValue("project", out var proj) || string.IsNullOrWhiteSpace(proj))
            throw new Miss("ae_render requires project=<file.aep> comp=<compName> out=<outputFile>.");
        proj = Path.GetFullPath(Environment.ExpandEnvironmentVariables(proj));
        if (!File.Exists(proj)) throw new Miss($"After Effects project not found: {proj}");
        if (!map.TryGetValue("comp", out var comp) || string.IsNullOrWhiteSpace(comp))
            throw new Miss("ae_render requires comp=<compName>.");
        if (!map.TryGetValue("out", out var outFile) || string.IsNullOrWhiteSpace(outFile))
            throw new Miss("ae_render requires out=<outputFile>.");
        outFile = Path.GetFullPath(Environment.ExpandEnvironmentVariables(outFile));

        var cmd = new List<string> { "-project", proj, "-comp", comp, "-output", outFile };
        if (map.TryGetValue("start", out var st) && !string.IsNullOrWhiteSpace(st)) cmd.AddRange(new[] { "-s", st });
        if (map.TryGetValue("end", out var en) && !string.IsNullOrWhiteSpace(en)) cmd.AddRange(new[] { "-e", en });

        var res = await RunProcessAsync(aeRender, cmd, TimeSpan.FromMinutes(10), ct);
        if (res.ExitCode != 0) throw new Miss($"aerender failed (exit {res.ExitCode}): {Tail(res.StdOut + "\n" + res.StdErr)}");
        return $"After Effects rendered '{comp}' -> {outFile}";
    }

    private static async Task<string> RunResolveInfoAsync(CancellationToken ct)
    {
        const string py = """
            import sys
            import DaVinciResolveScript as dvr
            resolve = dvr.scriptapp("Resolve")
            if resolve is None:
                print("FREE_OR_DISABLED")
                sys.exit(0)
            pm = resolve.GetProjectManager()
            proj = pm.GetCurrentProject()
            if proj is None:
                print("Resolve connected (no project open)")
                sys.exit(0)
            tl = proj.GetCurrentTimeline()
            if tl is None:
                print(f"Project: {proj.GetName()} (no active timeline)")
                sys.exit(0)
            markers = tl.GetMarkers() or {}
            print(f"Project: {proj.GetName()} | Timeline: {tl.GetName()} | {tl.GetSetting('timelineFrameRate')}fps | V:{tl.GetTrackCount('video')} A:{tl.GetTrackCount('audio')} | Frames: {tl.GetStartFrame()}-{tl.GetEndFrame()} | Markers: {len(markers)}")
            """;
        return await RunResolvePythonAsync(py, ct);
    }

    private static async Task<string> RunResolveMarkersAsync(string args, CancellationToken ct)
    {
        var map = ParseMap(args);
        if (!map.TryGetValue("markers", out var raw) || string.IsNullOrWhiteSpace(raw))
            throw new Miss("resolve_markers requires markers=\"10.5:Intro;45.0:Highlight\".");
        var color = map.TryGetValue("color", out var c) && !string.IsNullOrWhiteSpace(c) ? c : "Blue";

        var items = new List<object>();
        foreach (var part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = part.IndexOf(':');
            if (idx <= 0) continue;
            if (TimelineExchange.TryParseTimestamp(part[..idx].Trim(), out var sec))
                items.Add(new { sec, name = part[(idx + 1)..].Trim() });
        }
        if (items.Count == 0) throw new Miss("No valid time:label markers found.");

        var json = JsonSerializer.Serialize(items);
        var py = $$"""
            import json, sys
            import DaVinciResolveScript as dvr
            resolve = dvr.scriptapp("Resolve")
            if resolve is None:
                print("FREE_OR_DISABLED")
                sys.exit(0)
            tl = resolve.GetProjectManager().GetCurrentProject().GetCurrentTimeline()
            if tl is None:
                print("No active timeline in DaVinci Resolve.")
                sys.exit(0)
            fps = float(tl.GetSetting('timelineFrameRate') or 30.0)
            added = 0
            for m in json.loads({{JsonSerializer.Serialize(json)}}):
                frame = int(round(m['sec'] * fps))
                if tl.AddMarker(frame, {{JsonSerializer.Serialize(color)}}, m['name'], '', 1):
                    added += 1
            print(f"Added {added} marker(s) to timeline '{tl.GetName()}'")
            """;
        return await RunResolvePythonAsync(py, ct);
    }

    private static async Task<string> RunResolveRenderAsync(CancellationToken ct)
    {
        const string py = """
            import sys
            import DaVinciResolveScript as dvr
            resolve = dvr.scriptapp("Resolve")
            if resolve is None:
                print("FREE_OR_DISABLED")
                sys.exit(0)
            proj = resolve.GetProjectManager().GetCurrentProject()
            if proj is None:
                print("No open project in DaVinci Resolve.")
                sys.exit(0)
            ok = proj.StartRendering()
            print("Started DaVinci Resolve render queue." if ok else "Could not start render queue (check Deliver jobs).")
            """;
        return await RunResolvePythonAsync(py, ct);
    }

    private static async Task<string> RunResolvePythonAsync(string script, CancellationToken ct)
    {
        if (Process.GetProcessesByName("Resolve").Length == 0)
            throw new Miss("DaVinci Resolve is not running. Open Resolve first, or use apptool video edl/srt/cut_silence to prepare a timeline.");

        var apiDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Blackmagic Design", "DaVinci Resolve", "Support", "Developer", "Scripting");
        var libPath = @"C:\Program Files\Blackmagic Design\DaVinci Resolve\fusionscript.dll";
        var python = FindPython() ?? throw new Miss("Python 3 was not found for DaVinci Resolve scripting.");
        if (!Directory.Exists(apiDir))
            throw new Miss($"DaVinci Resolve scripting API directory not found: {apiDir}");

        var env = new Dictionary<string, string>
        {
            ["RESOLVE_SCRIPT_API"] = apiDir,
            ["RESOLVE_SCRIPT_LIB"] = libPath,
            ["PYTHONPATH"] = Path.Combine(apiDir, "Modules"),
        };

        var res = await RunProcessAsync(python, new[] { "-c", script }, TimeSpan.FromSeconds(20), ct, env);
        var output = (res.StdOut ?? "").Trim();
        if (output == "FREE_OR_DISABLED")
            return "DaVinci Resolve is running, but external scripting returned None (DaVinci Resolve Free restricts external Python scripting; Studio is required, or enable Local scripting in Preferences). Workaround: use apptool video cut_silence/edl/srt and File -> Import -> Timeline in Resolve.";
        if (res.ExitCode != 0)
            throw new Miss($"DaVinci Resolve scripting error: {Tail(res.StdErr + "\n" + res.StdOut)}");
        return string.IsNullOrWhiteSpace(output) ? "ok" : output;
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static double GetDouble(Dictionary<string, string> map, string key, double fallback) =>
        map.TryGetValue(key, out var val) && double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d)
            ? d
            : fallback;

    private static double ParseRatio(string? ratio)
    {
        if (string.IsNullOrWhiteSpace(ratio)) return 0;
        var parts = ratio.Split('/');
        if (parts.Length == 2
            && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var num)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var den)
            && den > 0)
            return num / den;
        return double.TryParse(ratio, NumberStyles.Float, CultureInfo.InvariantCulture, out var direct) ? direct : 0;
    }

    private static string Tail(string s, int max = 260)
    {
        var clean = (s ?? "").Trim();
        return clean.Length <= max ? clean : clean[^max..];
    }
}
