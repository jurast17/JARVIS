using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Track 9 Audio Mastering (FFmpeg) &amp; Live OBS Studio WebSocket v5 Bridge.
/// Zero extra NuGet dependencies — reuses <see cref="VideoBridge.FindFfmpeg"/> and built-in <see cref="ClientWebSocket"/>.
/// </summary>
internal static class AudioObsBridge
{
    private static readonly Regex DurationRx = new(@"Duration:\s*(\d{2}):(\d{2}):(\d{2})\.(\d{1,3})", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex KvRx = new(@"([a-zA-Z_][a-zA-Z0-9_]*)\s*=\s*(?:""([^""]*)""|'([^']*)'|(\S+))", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static Task<string> RunAsync(string action, string args, Front front, CancellationToken ct)
    {
        var act = (action ?? "").Trim().ToLowerInvariant();
        var map = ParseArgs(args);
        return act switch
        {
            "presets" => Task.FromResult(RunPresets()),
            "probe" => RunProbeAsync(map, ct),
            "clean" => RunCleanAsync(map, ct),
            "normalize" => RunNormalizeAsync(map, ct),
            "convert" => RunConvertAsync(map, ct),
            "trim" => RunTrimAsync(map, ct),
            "fade" => RunFadeAsync(map, ct),
            "tempo" => RunTempoAsync(map, ct),
            "obs_status" => RunObsStatusAsync(map, ct),
            "obs_scene" => RunObsSceneAsync(map, ct),
            "obs_record" => RunObsRecordAsync(map, ct),
            "obs_stream" => RunObsStreamAsync(map, ct),
            _ => throw new Miss($"Unknown audio action '{act}'. Use presets, probe, clean, normalize, convert, trim, fade, tempo, obs_status, obs_scene, obs_record, or obs_stream."),
        };
    }

    private static string RunPresets()
    {
        var ffmpeg = VideoBridge.FindFfmpeg();
        var ffprobe = VideoBridge.FindFfprobe();
        var obsOpen = ProbeTcp("127.0.0.1", 4455, 150);
        return string.Join("\n", new[]
        {
            "Audio/OBS Bridge (Track 9):",
            $"  FFmpeg: {(ffmpeg is not null ? ffmpeg : "not found (install FFmpeg or CapCut)")}",
            $"  FFprobe: {(ffprobe is not null ? ffprobe : "not found (fallback to ffmpeg stderr)")}",
            $"  OBS WebSocket v5 (127.0.0.1:4455): {(obsOpen ? "REACHABLE" : "not listening")}",
            "  Audio actions: probe, clean (highpass+denoise+compressor+-16 LUFS), normalize, convert (mp3|wav|flac|ogg|m4a), trim, fade, tempo (0.25..4.0).",
            "  OBS actions: obs_status, obs_scene (name=...), obs_record (mode=start|stop|toggle|pause|resume), obs_stream (mode=start|stop|toggle).",
        });
    }

    private static bool ProbeTcp(string host, int port, int timeoutMs)
    {
        try
        {
            using var tcp = new TcpClient();
            var ar = tcp.BeginConnect(host, port, null, null);
            if (ar.AsyncWaitHandle.WaitOne(timeoutMs) && tcp.Connected)
            {
                tcp.EndConnect(ar);
                return true;
            }
        }
        catch { }
        return false;
    }

    // -------------------------------------------------------------------------
    // FFmpeg Audio Processing
    // -------------------------------------------------------------------------

    private static async Task<string> RunProbeAsync(Dictionary<string, string> map, CancellationToken ct)
    {
        var path = RequireExistingFile(map, "path");
        var ffprobe = VideoBridge.FindFfprobe();
        if (ffprobe is not null)
        {
            var res = await RunProcessAsync(ffprobe, new[]
            {
                "-v", "error", "-select_streams", "a:0",
                "-show_entries", "stream=codec_name,sample_rate,channels,channel_layout,bit_rate:format=duration,size,bit_rate",
                "-of", "json", path,
            }, TimeSpan.FromSeconds(15), ct);
            if (res.ExitCode == 0 && !string.IsNullOrWhiteSpace(res.StdOut))
            {
                using var doc = JsonDocument.Parse(res.StdOut);
                var sb = new StringBuilder();
                sb.AppendLine($"Audio probe: {Path.GetFileName(path)}");
                if (doc.RootElement.TryGetProperty("streams", out var streams) && streams.GetArrayLength() > 0)
                {
                    var s = streams[0];
                    var codec = s.TryGetProperty("codec_name", out var c) ? c.GetString() : "unknown";
                    var sr = s.TryGetProperty("sample_rate", out var r) ? r.GetString() : "?";
                    var ch = s.TryGetProperty("channels", out var chEl) ? chEl.ToString() : "?";
                    var layout = s.TryGetProperty("channel_layout", out var lEl) ? lEl.GetString() : "";
                    var br = s.TryGetProperty("bit_rate", out var brEl) ? brEl.GetString() : "";
                    sb.AppendLine($"  Stream: codec={codec} rate={sr}Hz channels={ch}{(string.IsNullOrEmpty(layout) ? "" : $" ({layout})")}{(string.IsNullOrEmpty(br) ? "" : $" bitrate={br}bps")}");
                }
                else
                {
                    sb.AppendLine("  Stream: no audio stream found.");
                }
                if (doc.RootElement.TryGetProperty("format", out var fmt))
                {
                    var dur = fmt.TryGetProperty("duration", out var dEl) && double.TryParse(dEl.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var ds) ? $"{ds:0.00}s" : "?";
                    var size = fmt.TryGetProperty("size", out var szEl) && long.TryParse(szEl.GetString(), out var sz) ? FileAutomation.FormatBytes(sz) : "?";
                    sb.Append($"  Duration: {dur} | Size: {size}");
                }
                return sb.ToString().TrimEnd();
            }
        }

        var ffmpeg = RequireFfmpeg();
        var probeRes = await RunProcessAsync(ffmpeg, new[] { "-hide_banner", "-i", path }, TimeSpan.FromSeconds(15), ct);
        var durMatch = DurationRx.Match(probeRes.StdErr);
        var audioLine = probeRes.StdErr.Split('\n').FirstOrDefault(l => l.Contains("Audio:", StringComparison.Ordinal))?.Trim() ?? "No audio stream line found";
        var durText = durMatch.Success ? $"{durMatch.Groups[1].Value}:{durMatch.Groups[2].Value}:{durMatch.Groups[3].Value}.{durMatch.Groups[4].Value}" : "unknown";
        return $"Audio probe: {Path.GetFileName(path)}\n  {audioLine}\n  Duration: {durText}";
    }

    private static async Task<string> RunCleanAsync(Dictionary<string, string> map, CancellationToken ct)
    {
        var ffmpeg = RequireFfmpeg();
        var path = RequireExistingFile(map, "path");
        var outPath = ResolveOutputPath(path, GetArg(map, "out"), "_clean", Path.GetExtension(path));
        const string filter = "highpass=f=80,afftdn=nf=-25,acompressor=threshold=-20dB:ratio=3:attack=5:release=60,loudnorm=I=-16:TP=-1.5:LRA=11";
        var res = await RunProcessAsync(ffmpeg, BuildAudioFilterArgs(path, outPath, filter), TimeSpan.FromMinutes(3), ct);
        if (res.ExitCode != 0) throw new Miss($"FFmpeg audio clean failed: {Tail(res.StdErr)}");
        return $"Audio mastered (highpass 80Hz + denoise + compressor + -16 LUFS): {outPath}";
    }

    private static async Task<string> RunNormalizeAsync(Dictionary<string, string> map, CancellationToken ct)
    {
        var ffmpeg = RequireFfmpeg();
        var path = RequireExistingFile(map, "path");
        var target = ParseDouble(map, "target", -16.0);
        target = Math.Clamp(target, -30.0, -5.0);
        var outPath = ResolveOutputPath(path, GetArg(map, "out"), "_norm", Path.GetExtension(path));
        var filter = string.Create(CultureInfo.InvariantCulture, $"loudnorm=I={target:0.0}:TP=-1.5:LRA=11");
        var res = await RunProcessAsync(ffmpeg, BuildAudioFilterArgs(path, outPath, filter), TimeSpan.FromMinutes(3), ct);
        if (res.ExitCode != 0) throw new Miss($"FFmpeg normalize failed: {Tail(res.StdErr)}");
        return string.Create(CultureInfo.InvariantCulture, $"Audio normalized to {target:0.0} LUFS: {outPath}");
    }

    private static async Task<string> RunConvertAsync(Dictionary<string, string> map, CancellationToken ct)
    {
        var ffmpeg = RequireFfmpeg();
        var path = RequireExistingFile(map, "path");
        var to = (GetArg(map, "to") ?? "wav").Trim().TrimStart('.').ToLowerInvariant();
        if (to is not ("mp3" or "wav" or "flac" or "ogg" or "m4a"))
            throw new Miss("Unsupported audio target format. Use mp3, wav, flac, ogg, or m4a.");

        var bitrate = GetArg(map, "bitrate") ?? "192k";
        if (!Regex.IsMatch(bitrate, @"^\d{2,4}k$", RegexOptions.CultureInvariant))
            bitrate = "192k";

        var outPath = ResolveOutputPath(path, GetArg(map, "out"), "_converted", "." + to);
        var args = new List<string> { "-y", "-i", path, "-vn" };
        switch (to)
        {
            case "mp3": args.AddRange(new[] { "-c:a", "libmp3lame", "-b:a", bitrate }); break;
            case "wav": args.AddRange(new[] { "-c:a", "pcm_s16le" }); break;
            case "flac": args.AddRange(new[] { "-c:a", "flac" }); break;
            case "ogg": args.AddRange(new[] { "-c:a", "libvorbis", "-q:a", "5" }); break;
            case "m4a": args.AddRange(new[] { "-c:a", "aac", "-b:a", bitrate }); break;
        }
        args.Add(outPath);

        var res = await RunProcessAsync(ffmpeg, args, TimeSpan.FromMinutes(3), ct);
        if (res.ExitCode != 0) throw new Miss($"FFmpeg convert failed: {Tail(res.StdErr)}");
        return $"Audio converted to {to.ToUpperInvariant()}: {outPath}";
    }

    private static async Task<string> RunTrimAsync(Dictionary<string, string> map, CancellationToken ct)
    {
        var ffmpeg = RequireFfmpeg();
        var path = RequireExistingFile(map, "path");
        var start = GetArg(map, "start") ?? "0";
        var end = GetArg(map, "end");
        var duration = GetArg(map, "duration");
        var outPath = ResolveOutputPath(path, GetArg(map, "out"), "_trim", Path.GetExtension(path));

        var args = new List<string> { "-y", "-ss", start, "-i", path, "-vn" };
        if (!string.IsNullOrWhiteSpace(duration))
            args.AddRange(new[] { "-t", duration });
        else if (!string.IsNullOrWhiteSpace(end))
            args.AddRange(new[] { "-to", end });
        args.AddRange(CodecArgsForExtension(Path.GetExtension(outPath)));
        args.Add(outPath);

        var res = await RunProcessAsync(ffmpeg, args, TimeSpan.FromMinutes(2), ct);
        if (res.ExitCode != 0) throw new Miss($"FFmpeg trim failed: {Tail(res.StdErr)}");
        return $"Audio trimmed: {outPath}";
    }

    private static async Task<string> RunFadeAsync(Dictionary<string, string> map, CancellationToken ct)
    {
        var ffmpeg = RequireFfmpeg();
        var path = RequireExistingFile(map, "path");
        var fadeIn = Math.Clamp(ParseDouble(map, "in", 1.0), 0.0, 60.0);
        var fadeOut = Math.Clamp(ParseDouble(map, "out_sec", 1.5), 0.0, 60.0);
        var totalSec = await GetDurationSecondsAsync(ffmpeg, path, ct);
        var filters = new List<string>();
        if (fadeIn > 0)
            filters.Add(string.Create(CultureInfo.InvariantCulture, $"afade=t=in:st=0:d={fadeIn:0.###}"));
        if (fadeOut > 0 && totalSec > fadeOut)
            filters.Add(string.Create(CultureInfo.InvariantCulture, $"afade=t=out:st={Math.Max(0, totalSec - fadeOut):0.###}:d={fadeOut:0.###}"));
        if (filters.Count == 0)
            throw new Miss("No valid fade durations (in / out_sec) for this file length.");

        var outPath = ResolveOutputPath(path, GetArg(map, "out"), "_fade", Path.GetExtension(path));
        var res = await RunProcessAsync(ffmpeg, BuildAudioFilterArgs(path, outPath, string.Join(",", filters)), TimeSpan.FromMinutes(3), ct);
        if (res.ExitCode != 0) throw new Miss($"FFmpeg fade failed: {Tail(res.StdErr)}");
        return string.Create(CultureInfo.InvariantCulture, $"Audio faded (in={fadeIn:0.#}s, out={fadeOut:0.#}s): {outPath}");
    }

    private static async Task<string> RunTempoAsync(Dictionary<string, string> map, CancellationToken ct)
    {
        var ffmpeg = RequireFfmpeg();
        var path = RequireExistingFile(map, "path");
        var speed = Math.Clamp(ParseDouble(map, "speed", 1.0), 0.25, 4.0);
        var filter = BuildAtempoChain(speed);
        var outPath = ResolveOutputPath(path, GetArg(map, "out"), $"_x{speed:0.##}".Replace('.', '_'), Path.GetExtension(path));
        var res = await RunProcessAsync(ffmpeg, BuildAudioFilterArgs(path, outPath, filter), TimeSpan.FromMinutes(3), ct);
        if (res.ExitCode != 0) throw new Miss($"FFmpeg tempo shift failed: {Tail(res.StdErr)}");
        return string.Create(CultureInfo.InvariantCulture, $"Audio tempo shifted ({speed:0.##}x pitch-preserved): {outPath}");
    }

    private static string BuildAtempoChain(double speed)
    {
        var parts = new List<string>();
        var remaining = speed;
        while (remaining > 2.0)
        {
            parts.Add("atempo=2.0");
            remaining /= 2.0;
        }
        while (remaining < 0.5)
        {
            parts.Add("atempo=0.5");
            remaining /= 0.5;
        }
        parts.Add(string.Create(CultureInfo.InvariantCulture, $"atempo={remaining:0.####}"));
        return string.Join(",", parts);
    }

    private static List<string> BuildAudioFilterArgs(string input, string output, string filter)
    {
        var args = new List<string> { "-y", "-i", input, "-vn", "-af", filter };
        args.AddRange(CodecArgsForExtension(Path.GetExtension(output)));
        args.Add(output);
        return args;
    }

    private static IEnumerable<string> CodecArgsForExtension(string ext) => ext.ToLowerInvariant() switch
    {
        ".wav" => new[] { "-c:a", "pcm_s16le" },
        ".flac" => new[] { "-c:a", "flac" },
        ".mp3" => new[] { "-c:a", "libmp3lame", "-b:a", "192k" },
        ".ogg" => new[] { "-c:a", "libvorbis", "-q:a", "5" },
        ".m4a" => new[] { "-c:a", "aac", "-b:a", "192k" },
        _ => new[] { "-c:a", "aac", "-b:a", "192k" },
    };

    private static async Task<double> GetDurationSecondsAsync(string ffmpeg, string path, CancellationToken ct)
    {
        var ffprobe = VideoBridge.FindFfprobe();
        if (ffprobe is not null)
        {
            var p = await RunProcessAsync(ffprobe, new[]
            {
                "-v", "error", "-show_entries", "format=duration",
                "-of", "default=noprint_wrappers=1:nokey=1", path,
            }, TimeSpan.FromSeconds(10), ct);
            if (p.ExitCode == 0 && double.TryParse(p.StdOut.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                return d;
        }
        var res = await RunProcessAsync(ffmpeg, new[] { "-hide_banner", "-i", path }, TimeSpan.FromSeconds(10), ct);
        var m = DurationRx.Match(res.StdErr);
        if (!m.Success) return 0;
        var h = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        var min = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        var sec = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        var frac = double.Parse("0." + m.Groups[4].Value, CultureInfo.InvariantCulture);
        return h * 3600 + min * 60 + sec + frac;
    }

    // -------------------------------------------------------------------------
    // Live OBS Studio WebSocket v5 (Loopback-only ClientWebSocket)
    // -------------------------------------------------------------------------

    private static async Task<string> RunObsStatusAsync(Dictionary<string, string> map, CancellationToken ct)
    {
        return await WithObsSessionAsync(map, async (ws, token) =>
        {
            var ver = await ObsRequestAsync(ws, "GetVersion", "v1", null, token);
            var scenes = await ObsRequestAsync(ws, "GetSceneList", "s1", null, token);
            var rec = await ObsRequestAsync(ws, "GetRecordStatus", "r1", null, token);
            var stream = await ObsRequestAsync(ws, "GetStreamStatus", "st1", null, token);

            var sb = new StringBuilder();
            sb.AppendLine("OBS Studio (WebSocket v5 connected):");
            if (ver.Ok && ver.DataJson is not null)
            {
                using var d = JsonDocument.Parse(ver.DataJson);
                var obsVer = d.RootElement.TryGetProperty("obsVersion", out var ov) ? ov.GetString() : "?";
                var wsVer = d.RootElement.TryGetProperty("obsWebSocketVersion", out var wv) ? wv.GetString() : "?";
                sb.AppendLine($"  Version: OBS {obsVer} (ws {wsVer})");
            }
            if (scenes.Ok && scenes.DataJson is not null)
            {
                using var d = JsonDocument.Parse(scenes.DataJson);
                var active = d.RootElement.TryGetProperty("currentProgramSceneName", out var a) ? a.GetString() : "?";
                var names = new List<string>();
                if (d.RootElement.TryGetProperty("scenes", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in arr.EnumerateArray().Take(12))
                        if (el.TryGetProperty("sceneName", out var sn) && sn.GetString() is { } s) names.Add(s);
                }
                sb.AppendLine($"  Active scene: {active}");
                if (names.Count > 0) sb.AppendLine($"  Scenes ({names.Count}): {string.Join(", ", names)}");
            }
            if (rec.Ok && rec.DataJson is not null)
            {
                using var d = JsonDocument.Parse(rec.DataJson);
                var isRec = d.RootElement.TryGetProperty("outputActive", out var r) && r.GetBoolean();
                var paused = d.RootElement.TryGetProperty("outputPaused", out var p) && p.GetBoolean();
                var tc = d.RootElement.TryGetProperty("outputTimecode", out var t) ? t.GetString() : "";
                sb.AppendLine($"  Recording: {(isRec ? (paused ? "PAUSED" : "ON") : "off")}{(isRec && !string.IsNullOrEmpty(tc) ? $" ({tc})" : "")}");
            }
            if (stream.Ok && stream.DataJson is not null)
            {
                using var d = JsonDocument.Parse(stream.DataJson);
                var isLive = d.RootElement.TryGetProperty("outputActive", out var s) && s.GetBoolean();
                var tc = d.RootElement.TryGetProperty("outputTimecode", out var t) ? t.GetString() : "";
                sb.Append($"  Streaming: {(isLive ? "LIVE" : "off")}{(isLive && !string.IsNullOrEmpty(tc) ? $" ({tc})" : "")}");
            }
            return sb.ToString().TrimEnd();
        }, ct);
    }

    private static async Task<string> RunObsSceneAsync(Dictionary<string, string> map, CancellationToken ct)
    {
        var name = GetArg(map, "name") ?? throw new Miss("Missing scene name (e.g. name=\"Main Camera\").");
        var data = JsonSerializer.Serialize(new { sceneName = name });
        return await WithObsSessionAsync(map, async (ws, token) =>
        {
            var res = await ObsRequestAsync(ws, "SetCurrentProgramScene", "sc1", data, token);
            if (!res.Ok) throw new Miss($"OBS refused scene switch to '{name}': {res.Comment ?? $"code {res.Code}"}");
            return $"OBS switched active scene to '{name}'.";
        }, ct);
    }

    private static async Task<string> RunObsRecordAsync(Dictionary<string, string> map, CancellationToken ct)
    {
        var mode = (GetArg(map, "mode") ?? "toggle").Trim().ToLowerInvariant();
        var req = mode switch
        {
            "start" => "StartRecord",
            "stop" => "StopRecord",
            "toggle" => "ToggleRecord",
            "pause" => "PauseRecord",
            "resume" => "ResumeRecord",
            _ => throw new Miss("Invalid OBS record mode. Use start, stop, toggle, pause, or resume."),
        };
        return await WithObsSessionAsync(map, async (ws, token) =>
        {
            var res = await ObsRequestAsync(ws, req, "rec1", null, token);
            if (!res.Ok) throw new Miss($"OBS {req} failed: {res.Comment ?? $"code {res.Code}"}");
            return $"OBS recording command sent: {mode}.";
        }, ct);
    }

    private static async Task<string> RunObsStreamAsync(Dictionary<string, string> map, CancellationToken ct)
    {
        var mode = (GetArg(map, "mode") ?? "toggle").Trim().ToLowerInvariant();
        var req = mode switch
        {
            "start" => "StartStream",
            "stop" => "StopStream",
            "toggle" => "ToggleStream",
            _ => throw new Miss("Invalid OBS stream mode. Use start, stop, or toggle."),
        };
        return await WithObsSessionAsync(map, async (ws, token) =>
        {
            var res = await ObsRequestAsync(ws, req, "str1", null, token);
            if (!res.Ok) throw new Miss($"OBS {req} failed: {res.Comment ?? $"code {res.Code}"}");
            return $"OBS stream command sent: {mode}.";
        }, ct);
    }

    private static async Task<string> WithObsSessionAsync(
        Dictionary<string, string> map,
        Func<ClientWebSocket, CancellationToken, Task<string>> body,
        CancellationToken ct)
    {
        var port = (int)Math.Clamp(ParseDouble(map, "port", 4455), 1, 65535);
        var host = (GetArg(map, "host") ?? "127.0.0.1").Trim();
        if (host is not ("127.0.0.1" or "localhost"))
            throw new Miss("OBS WebSocket only connects to loopback (127.0.0.1 or localhost) for safety.");

        var password = GetArg(map, "password") ?? Environment.GetEnvironmentVariable("OBS_WEBSOCKET_PASSWORD");
        var uri = new Uri($"ws://{host}:{port}");

        using var ws = new ClientWebSocket();
        using var connCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        connCts.CancelAfter(TimeSpan.FromMilliseconds(2500));
        try
        {
            await ws.ConnectAsync(uri, connCts.Token);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or SocketException)
        {
            throw new Miss($"Could not reach OBS WebSocket v5 at {uri}. In OBS open Tools -> WebSocket Server Settings and enable the server (port {port}).");
        }

        using var opCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        opCts.CancelAfter(TimeSpan.FromSeconds(5));

        var helloRaw = await ReceiveTextAsync(ws, opCts.Token);
        var hello = ObsWebSocketProtocol.ParseHello(helloRaw);
        string? authResponse = null;
        if (hello.RequiresAuth)
        {
            if (string.IsNullOrEmpty(password))
                throw new Miss("OBS WebSocket requires a password. Pass password=... or set OBS_WEBSOCKET_PASSWORD environment variable.");
            authResponse = ObsWebSocketProtocol.ComputeAuthResponse(password, hello.Salt!, hello.Challenge!);
        }

        await SendTextAsync(ws, ObsWebSocketProtocol.BuildIdentifyJson(authResponse), opCts.Token);
        var identifiedRaw = await ReceiveTextAsync(ws, opCts.Token);
        using (var idDoc = JsonDocument.Parse(identifiedRaw))
        {
            if (!idDoc.RootElement.TryGetProperty("op", out var opEl) || opEl.GetInt32() != 2)
                throw new Miss("OBS WebSocket authentication/identify failed. Check OBS WebSocket password.");
        }

        var result = await body(ws, opCts.Token);
        try
        {
            if (ws.State == WebSocketState.Open)
                await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
        }
        catch { }
        return result;
    }

    private static async Task<ObsWebSocketProtocol.RequestResponse> ObsRequestAsync(
        ClientWebSocket ws,
        string requestType,
        string requestId,
        string? requestDataJson,
        CancellationToken ct)
    {
        await SendTextAsync(ws, ObsWebSocketProtocol.BuildRequestJson(requestType, requestId, requestDataJson), ct);
        for (int i = 0; i < 6; i++)
        {
            var raw = await ReceiveTextAsync(ws, ct);
            using var doc = JsonDocument.Parse(raw);
            if (!doc.RootElement.TryGetProperty("op", out var opEl) || opEl.GetInt32() != 7) continue;
            if (doc.RootElement.TryGetProperty("d", out var d)
                && d.TryGetProperty("requestId", out var rid)
                && rid.GetString() == requestId)
                return ObsWebSocketProtocol.ParseRequestResponse(raw);
        }
        return new ObsWebSocketProtocol.RequestResponse(false, -1, "Timed out waiting for OBS response", null);
    }

    private static async Task SendTextAsync(ClientWebSocket ws, string text, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        await ws.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct);
    }

    private static async Task<string> ReceiveTextAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buf = new byte[8192];
        using var ms = new MemoryStream();
        while (true)
        {
            var res = await ws.ReceiveAsync(buf, ct);
            if (res.MessageType == WebSocketMessageType.Close)
                throw new Miss("OBS WebSocket closed the connection.");
            ms.Write(buf, 0, res.Count);
            if (res.EndOfMessage)
                return Encoding.UTF8.GetString(ms.ToArray());
        }
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static string RequireFfmpeg() =>
        VideoBridge.FindFfmpeg() ?? throw new Miss("FFmpeg not found. Install FFmpeg (winget install Gyan.FFmpeg) or CapCut.");

    private static string RequireExistingFile(Dictionary<string, string> map, string key)
    {
        var p = GetArg(map, key) ?? throw new Miss($"Missing required argument '{key}'.");
        p = Environment.ExpandEnvironmentVariables(p.Trim().Trim('"'));
        if (!File.Exists(p)) throw new Miss($"File not found: {p}");
        return Path.GetFullPath(p);
    }

    private static string ResolveOutputPath(string inputPath, string? requestedOut, string suffix, string ext)
    {
        if (!string.IsNullOrWhiteSpace(requestedOut))
        {
            var full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(requestedOut.Trim().Trim('"')));
            var dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            return full;
        }
        var inDir = Path.GetDirectoryName(inputPath) ?? ".";
        var stem = Path.GetFileNameWithoutExtension(inputPath);
        var cleanExt = string.IsNullOrEmpty(ext) ? ".wav" : (ext.StartsWith('.') ? ext : "." + ext);
        return Path.Combine(inDir, stem + suffix + cleanExt);
    }

    private static Dictionary<string, string> ParseArgs(string? raw)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw)) return map;
        foreach (Match m in KvRx.Matches(raw))
        {
            var val = m.Groups[2].Success ? m.Groups[2].Value
                : m.Groups[3].Success ? m.Groups[3].Value
                : m.Groups[4].Value;
            map[m.Groups[1].Value] = val;
        }
        return map;
    }

    private static string? GetArg(Dictionary<string, string> map, string key) =>
        map.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;

    private static double ParseDouble(Dictionary<string, string> map, string key, double fallback) =>
        GetArg(map, key) is { } s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : fallback;

    private static string Tail(string s, int max = 260)
    {
        var t = (s ?? "").Trim();
        return t.Length <= max ? t : t[^max..];
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunProcessAsync(
        string exe,
        IReadOnlyList<string> args,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi) ?? throw new Miss($"Could not start {Path.GetFileName(exe)}.");
        var outTask = proc.StandardOutput.ReadToEndAsync(ct);
        var errTask = proc.StandardError.ReadToEndAsync(ct);
        using var tCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        tCts.CancelAfter(timeout);
        try
        {
            await proc.WaitForExitAsync(tCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw new Miss($"{Path.GetFileName(exe)} timed out after {timeout.TotalSeconds:0}s.");
        }
        return (proc.ExitCode, await outTask, await errTask);
    }
}
