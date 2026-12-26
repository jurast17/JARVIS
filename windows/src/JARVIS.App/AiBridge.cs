using System.IO;
using System.Net.Http;
using System.Text;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Native Track 6 AI Creative Tools Bridge:
/// Unified routing, prompt crafting, credit-safe dry-run/generation dispatch via <see cref="ConnectorBridge"/>,
/// SSRF-guarded media downloads, and local JARVIS Studio asset vault tracking across
/// Google Flow (Nano Banana / Veo / Omni), Higgsfield, ElevenLabs, Kling AI, Cardboard, and Tripo 3D.
/// </summary>
internal static class AiBridge
{
    private static readonly string[] CreativeIds =
    {
        "google-flow", "higgsfield", "elevenlabs", "kling-ai", "cardboard", "tripo", "canva",
    };

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(120) };
    private const long MaxDownloadBytes = 250L * 1024 * 1024;

    public static Task<string> RunAsync(string action, string args, Front front, string? fastModelId, CancellationToken ct)
    {
        var act = (action ?? "").Trim().ToLowerInvariant();
        return act switch
        {
            "presets" => Task.FromResult("AI Creative Actions: presets, status, route, craft_prompt, studio_dir, recent, download, generate\nProviders: google-flow (nano-banana-pro/2/2-lite, veo-3.1-fast/quality/lite, omni-flash), higgsfield (auto, hf_mult_motion_control, hf_mult_replace_object), elevenlabs (eleven_v4), kling-ai, cardboard, tripo"),
            "status" => Task.FromResult(RunStatus()),
            "route" => Task.FromResult(RunRoute(args)),
            "craft_prompt" => Task.FromResult(RunCraftPrompt(args)),
            "studio_dir" => Task.FromResult(RunStudioDir(args)),
            "recent" => Task.FromResult(RunRecent()),
            "download" => RunDownloadAsync(args, ct),
            "generate" => RunGenerateAsync(args, fastModelId, ct),
            _ => throw new Miss($"Unknown ai action '{act}'. Use presets, status, route, craft_prompt, studio_dir, recent, download, or generate."),
        };
    }

    private static string RunStatus()
    {
        var connectors = ConnectorCatalog.Discover();
        var lines = new List<string> { $"JARVIS Studio root: {AiOutputVault.DefaultStudioRoot()}" };
        foreach (var id in CreativeIds)
        {
            var c = connectors.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            var status = c is null ? "Available" : c.Status.ToString();
            var tools = c is not null && c.ToolCount > 0 ? $" ({c.ToolCount} tools)" : "";
            lines.Add($"- {id}: {status}{tools}");
        }
        return string.Join("\n", lines);
    }

    private static string RunRoute(string args)
    {
        var map = ParseMap(args);
        var modality = map.TryGetValue("modality", out var m) ? m : (map.TryGetValue("kind", out var k) ? k : (map.TryGetValue("value", out var v) ? v : "video"));
        map.TryGetValue("provider", out var pref);
        var rec = AiRouter.Recommend(modality, ConnectorCatalog.Discover(), pref);
        return $"Route: connector={rec.ConnectorId} ({(rec.IsConnected ? "CONNECTED" : "NOT CONNECTED")}) | tool={rec.ToolHint} | model={rec.ModelId} | {rec.Notes}";
    }

    private static string RunCraftPrompt(string args)
    {
        var map = ParseMap(args);
        var kind = map.TryGetValue("kind", out var k) ? k : "video";
        var subject = map.TryGetValue("subject", out var s) ? s : (map.TryGetValue("prompt", out var p) ? p : "");
        if (string.IsNullOrWhiteSpace(subject))
            throw new Miss("craft_prompt requires subject=\"...\".");
        return CreativePromptBuilder.Build(
            kind, subject,
            map.GetValueOrDefault("style"),
            map.GetValueOrDefault("camera"),
            map.GetValueOrDefault("lighting"),
            map.GetValueOrDefault("aspect"),
            map.GetValueOrDefault("duration"),
            map.GetValueOrDefault("emotion"),
            map.GetValueOrDefault("genre"));
    }

    private static string RunStudioDir(string args)
    {
        var map = ParseMap(args);
        var kind = map.TryGetValue("kind", out var k) ? k : "video";
        var dir = AiOutputVault.EnsureSubfolder(kind);
        AiOutputVault.EnsureSubfolder("image");
        AiOutputVault.EnsureSubfolder("video");
        AiOutputVault.EnsureSubfolder("audio");
        var recentFiles = Directory.EnumerateFiles(dir)
            .Select(f => new FileInfo(f))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Take(8)
            .Select(f => $"{f.Name} ({f.Length / 1024.0:F0} KB)")
            .ToList();
        return $"Studio dir: {dir}" + (recentFiles.Count > 0 ? "\nRecent: " + string.Join(", ", recentFiles) : " (empty)");
    }

    private static string RunRecent()
    {
        var items = AiOutputVault.Recent(15);
        if (items.Count == 0) return "No AI generations recorded yet in JARVIS Studio.";
        return "Recent AI Generations:\n" + string.Join("\n", items.Select(r =>
            $"- [{r.CreatedUtc.ToLocalTime():MM-dd HH:mm}] {r.Provider} ({r.Kind}/{r.ModelId}): {Native.Prefix(r.Prompt, 60)} -> {Native.Prefix(r.OutputPathOrSummary, 90)}"));
    }

    private static async Task<string> RunDownloadAsync(string args, CancellationToken ct)
    {
        var map = ParseMap(args);
        if (!map.TryGetValue("url", out var url) || string.IsNullOrWhiteSpace(url))
            throw new Miss("download requires url=<https://...>.");
        if (!BackgroundBrowser.IsSafePublicUrl(url, out var uri) || uri is null)
            throw new Miss("Blocked non-public or invalid URL (only public http/https allowed).");

        var kind = map.TryGetValue("kind", out var k) ? k : "video";
        var dir = AiOutputVault.EnsureSubfolder(kind);
        var fileName = map.TryGetValue("name", out var n) && !string.IsNullOrWhiteSpace(n)
            ? Path.GetFileName(n.Trim())
            : Path.GetFileName(uri.LocalPath);
        if (string.IsNullOrWhiteSpace(fileName) || !fileName.Contains('.'))
            fileName = $"jarvis_{kind}_{DateTime.Now:yyyyMMdd_HHmmss}" + (kind == "image" ? ".png" : kind is "audio" or "voice" or "music" ? ".mp3" : ".mp4");
        var outPath = Path.Combine(dir, fileName);

        using var req = new HttpRequestMessage(HttpMethod.Get, uri);
        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        if (resp.Content.Headers.ContentLength is { } len && len > MaxDownloadBytes)
            throw new Miss($"File exceeds 250 MB download limit ({len / (1024 * 1024)} MB).");

        await using (var src = await resp.Content.ReadAsStreamAsync(ct))
        await using (var dst = File.Create(outPath))
        {
            var buf = new byte[81920];
            long total = 0;
            int read;
            while ((read = await src.ReadAsync(buf, ct)) > 0)
            {
                total += read;
                if (total > MaxDownloadBytes)
                    throw new Miss("Download exceeded 250 MB safety cap.");
                await dst.WriteAsync(buf.AsMemory(0, read), ct);
            }
        }
        var fi = new FileInfo(outPath);
        AiOutputVault.Record(new AiGenerationRecord(DateTimeOffset.UtcNow, "download", kind, "direct", uri.ToString(), outPath));
        return $"Downloaded {fi.Length / (1024.0 * 1024.0):F2} MB -> {outPath}";
    }

    private static async Task<string> RunGenerateAsync(string args, string? fastModelId, CancellationToken ct)
    {
        var map = ParseMap(args);
        if (!map.TryGetValue("prompt", out var prompt) || string.IsNullOrWhiteSpace(prompt))
            throw new Miss("generate requires prompt=\"...\".");

        var kind = (map.TryGetValue("kind", out var k) ? k : "video").Trim().ToLowerInvariant();
        map.TryGetValue("provider", out var pref);
        var rec = AiRouter.Recommend(kind, ConnectorCatalog.Discover(), pref);
        if (!rec.IsConnected)
            throw new Miss(rec.Notes + " Connect the MCP server in Settings -> 06 Connectors & Live.");

        var model = map.TryGetValue("model", out var m) && !string.IsNullOrWhiteSpace(m) ? m : rec.ModelId;
        var outDir = map.TryGetValue("out_dir", out var od) && !string.IsNullOrWhiteSpace(od)
            ? Path.GetFullPath(Environment.ExpandEnvironmentVariables(od))
            : AiOutputVault.EnsureSubfolder(kind);
        Directory.CreateDirectory(outDir);

        bool dryRun = map.TryGetValue("dry_run", out var dr) && dr.Equals("true", StringComparison.OrdinalIgnoreCase)
            || map.TryGetValue("estimate_only", out var eo) && eo.Equals("true", StringComparison.OrdinalIgnoreCase);

        var sb = new StringBuilder();
        sb.Append($"Generate {kind} using {rec.ToolHint}");
        if (!string.IsNullOrWhiteSpace(model)) sb.Append($" (model={model})");
        if (map.TryGetValue("ratio", out var ratio) && !string.IsNullOrWhiteSpace(ratio)) sb.Append($" ratio={ratio}");
        if (map.TryGetValue("duration", out var dur) && !string.IsNullOrWhiteSpace(dur)) sb.Append($" duration={dur}s");
        if (map.TryGetValue("voice", out var voice) && !string.IsNullOrWhiteSpace(voice)) sb.Append($" voice={voice}");
        if (map.TryGetValue("ref", out var refPath) && !string.IsNullOrWhiteSpace(refPath)) sb.Append($" reference=\"{refPath}\"");
        sb.Append($" output_dir=\"{outDir}\"");
        if (dryRun) sb.Append(" DRY RUN ONLY (auto_confirm=false / estimate_only=true, spend 0 credits).");
        sb.Append($" Prompt: {prompt}");

        var result = await ConnectorBridge.RunAsync(rec.ConnectorId, sb.ToString(), fastModelId, ct);
        if (!dryRun)
            AiOutputVault.Record(new AiGenerationRecord(DateTimeOffset.UtcNow, rec.ConnectorId, kind, model, prompt, result));
        return $"[{rec.ConnectorId}/{model}] {result}";
    }

    private static Dictionary<string, string> ParseMap(string args)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tok in PhotoGradeSpec.Tokenize(args ?? ""))
        {
            var eq = tok.IndexOf('=');
            if (eq <= 0) { map.TryAdd("value", tok.Trim('"', '\'')); continue; }
            map[tok[..eq].Trim().ToLowerInvariant()] = tok[(eq + 1)..].Trim().Trim('"', '\'');
        }
        return map;
    }
}
