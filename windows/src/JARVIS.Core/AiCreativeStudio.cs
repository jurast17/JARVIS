using System.Text;
using System.Text.Json;

namespace JARVIS.Core;

public sealed record AiRouteRecommendation(
    string ConnectorId,
    string ToolHint,
    string ModelId,
    string Notes,
    bool IsConnected);

public sealed record AiGenerationRecord(
    DateTimeOffset CreatedUtc,
    string Provider,
    string Kind,
    string ModelId,
    string Prompt,
    string OutputPathOrSummary);

/// <summary>
/// Smart router selecting the best connected creative AI MCP connector and verified model ID
/// across Google Flow (Nano Banana / Veo / Omni), Higgsfield, ElevenLabs, Kling AI, Cardboard, and Tripo 3D.
/// </summary>
public static class AiRouter
{
    public static AiRouteRecommendation Recommend(
        string modalityOrHint,
        IReadOnlyList<ConnectorInfo> connectors,
        string? preferProvider = null)
    {
        bool IsConnected(string id) =>
            connectors.Any(c => c.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && c.Status == ConnectorStatus.Connected);

        var hint = (modalityOrHint ?? "video").Trim().ToLowerInvariant();
        var pref = (preferProvider ?? "").Trim().ToLowerInvariant();
        if (pref == "auto") pref = "";

        string target = pref.Length > 0 ? pref : hint;

        // Explicit provider mentions first.
        if (target.Contains("eleven") || target.Contains("11labs") || hint is "voice" or "speech" or "voiceover" or "tts" or "dub" or "transcribe")
        {
            if (IsConnected("elevenlabs"))
                return new("elevenlabs", "creative_generate_speech", "eleven_v4", "Supports inline emotion/direction tags like [whispering] or [laughs softly]. Call creative_list_voices first.", true);
            if (IsConnected("cardboard"))
                return new("cardboard", "generate_voice", "default", "ElevenLabs not connected; falling back to Cardboard voice generation.", true);
            return new("elevenlabs", "creative_generate_speech", "eleven_v4", "ElevenLabs connector is not connected.", false);
        }

        if (target.Contains("kling"))
        {
            if (IsConnected("kling-ai"))
                return new("kling-ai", "text_to_video / image_to_video", "who_am_i default", "Call who_am_i first to discover live models & arguments; poll query_tasks for output URL.", true);
            if (IsConnected("google-flow"))
                return new("google-flow", "flow_generate_video", "veo-3.1-fast", "Kling AI not connected; falling back to Google Flow Veo 3.1.", true);
            return new("kling-ai", "text_to_video", "who_am_i default", "Kling AI connector is not connected.", false);
        }

        if (target.Contains("higgsfield") || target.Contains("genjutsu") || hint is "motion_transfer" or "replace_object" or "lipsync" or "lip_sync" or "upscale" or "stem_separate")
        {
            var tool = hint switch
            {
                "upscale" => "upscale_video",
                "stem_separate" => "separate_stems",
                "image" => "generate_image",
                "audio" or "sfx" => "generate_audio",
                _ => "generate_video",
            };
            var model = hint switch
            {
                "motion_transfer" => "hf_mult_motion_control",
                "replace_object" => "hf_mult_replace_object",
                _ => "auto",
            };
            if (IsConnected("higgsfield"))
                return new("higgsfield", tool, model, "Use model=\"auto\" unless a Genjutsu or specialized model is requested; never auto-resubmit on timeout.", true);
            if (IsConnected("google-flow") && hint is "video" or "image")
                return new("google-flow", hint == "image" ? "flow_generate_image" : "flow_generate_video", hint == "image" ? "nano-banana-pro" : "veo-3.1-fast", "Higgsfield not connected; falling back to Google Flow.", true);
            return new("higgsfield", tool, model, "Higgsfield connector is not connected.", false);
        }

        if (hint is "3d" or "mesh" or "model3d" || target.Contains("tripo"))
        {
            if (IsConnected("tripo"))
                return new("tripo", "tripo_text_to_3d / tripo_image_to_3d", "P2-20260801", "Run tripo_plan or dry_run=true to verify credits first.", true);
            return new("tripo", "tripo_text_to_3d", "P2-20260801", "Tripo 3D connector is not connected.", false);
        }

        if (hint is "music" or "soundtrack" or "lyria" or "sfx" || target.Contains("lyria") || target.Contains("cardboard"))
        {
            var tool = hint == "sfx" ? "add_sfx" : "generate_music";
            if (IsConnected("cardboard"))
                return new("cardboard", tool, "auto", "Cardboard handles AI music, SFX, and voice timelines natively.", true);
            if (IsConnected("higgsfield"))
                return new("higgsfield", hint == "sfx" ? "search_sound_effects" : "generate_audio", "auto", "Falling back to Higgsfield audio generation.", true);
            return new("cardboard", tool, "auto", "No music MCP connector is currently connected (Cardboard/Higgsfield).", false);
        }

        if (target.Contains("flow") || target.Contains("nano") || target.Contains("veo") || target.Contains("omni") || hint == "image")
        {
            if (hint == "image" || target.Contains("nano"))
            {
                var imgModel = target.Contains("lite") ? "nano-banana-2-lite" : target.Contains("2") ? "nano-banana-2" : "nano-banana-pro";
                if (IsConnected("google-flow"))
                    return new("google-flow", "flow_generate_image", imgModel, "Pass auto_confirm=false first to dry-run/verify prompt & ratio without spending credits.", true);
                if (IsConnected("higgsfield"))
                    return new("higgsfield", "generate_image", "auto", "Google Flow not connected; falling back to Higgsfield.", true);
                return new("google-flow", "flow_generate_image", imgModel, "Google Flow connector is not connected.", false);
            }
            var vidModel = target.Contains("omni") ? "omni-flash"
                : target.Contains("quality") ? "veo-3.1-quality"
                : target.Contains("lite") ? "veo-3.1-lite"
                : "veo-3.1-fast";
            if (IsConnected("google-flow"))
                return new("google-flow", "flow_generate_video", vidModel, "Durations: 4, 6, 8s (10s is omni-flash only). Use resume=true if waiting on an in-flight job.", true);
        }

        // Default video routing.
        if (IsConnected("google-flow"))
            return new("google-flow", "flow_generate_video", "veo-3.1-fast", "Default fast high-quality video generation via Google Flow Veo 3.1.", true);
        if (IsConnected("higgsfield"))
            return new("higgsfield", "generate_video", "auto", "Default video generation via Higgsfield.", true);
        if (IsConnected("kling-ai"))
            return new("kling-ai", "text_to_video", "who_am_i default", "Default video generation via Kling AI.", true);
        if (IsConnected("cardboard"))
            return new("cardboard", "generate_video", "auto", "Default video generation via Cardboard.", true);

        return new("google-flow", "flow_generate_video", "veo-3.1-fast", "No video generation MCP connector is currently connected.", false);
    }
}

/// <summary>
/// Builds structured, studio-grade prompts tailored to video (Veo/Omni/Kling/Higgsfield),
/// image (Nano Banana), voice (ElevenLabs v4), music (Lyria/Cardboard), and SFX.
/// </summary>
public static class CreativePromptBuilder
{
    public static string Build(
        string kind,
        string subject,
        string? style = null,
        string? camera = null,
        string? lighting = null,
        string? aspect = null,
        string? duration = null,
        string? emotion = null,
        string? genre = null)
    {
        var subj = (subject ?? "").Trim();
        var k = (kind ?? "video").Trim().ToLowerInvariant();
        var parts = new List<string>();

        switch (k)
        {
            case "voice" or "speech" or "tts":
                if (!string.IsNullOrWhiteSpace(emotion)) parts.Add($"[{emotion.Trim().Trim('[', ']')}]");
                parts.Add(subj);
                return string.Join(" ", parts).Trim();

            case "music" or "lyria":
                if (!string.IsNullOrWhiteSpace(genre)) parts.Add($"{genre.Trim()} soundtrack");
                if (subj.Length > 0) parts.Add(subj);
                if (!string.IsNullOrWhiteSpace(style)) parts.Add($"mood: {style.Trim()}");
                if (!string.IsNullOrWhiteSpace(duration)) parts.Add($"duration {duration.Trim()}");
                parts.Add("clean studio mix, crisp stereo separation, smooth ending");
                return string.Join(", ", parts);

            case "sfx" or "foley":
                if (subj.Length > 0) parts.Add($"high-detail sound effect: {subj}");
                if (!string.IsNullOrWhiteSpace(style)) parts.Add($"texture: {style.Trim()}");
                if (!string.IsNullOrWhiteSpace(duration)) parts.Add($"length {duration.Trim()}");
                parts.Add("isolated clean recording, no background music");
                return string.Join(", ", parts);

            case "image":
                if (subj.Length > 0) parts.Add(subj);
                if (!string.IsNullOrWhiteSpace(style)) parts.Add(style.Trim());
                parts.Add(!string.IsNullOrWhiteSpace(camera) ? camera.Trim() : "sharp 50mm lens composition, crisp focus");
                if (!string.IsNullOrWhiteSpace(lighting)) parts.Add(lighting.Trim());
                if (!string.IsNullOrWhiteSpace(aspect)) parts.Add($"aspect ratio {aspect.Trim()}");
                parts.Add("natural textures, rich micro-detail, balanced exposure");
                return string.Join(", ", parts);

            default: // video
                if (subj.Length > 0) parts.Add(subj);
                if (!string.IsNullOrWhiteSpace(style)) parts.Add(style.Trim());
                parts.Add(!string.IsNullOrWhiteSpace(camera) ? camera.Trim() : "smooth cinematic dolly camera movement, subtle parallax");
                parts.Add(!string.IsNullOrWhiteSpace(lighting) ? lighting.Trim() : "volumetric cinematic lighting, natural skin and surface tones");
                if (!string.IsNullOrWhiteSpace(duration)) parts.Add($"{duration.Trim()} continuous shot");
                if (!string.IsNullOrWhiteSpace(aspect)) parts.Add($"aspect ratio {aspect.Trim()}");
                parts.Add("coherent motion physics, crisp detail");
                return string.Join(", ", parts);
        }
    }
}

/// <summary>
/// Manages local JARVIS Studio asset folders and recent AI generation history (<c>generations.json</c>).
/// </summary>
public static class AiOutputVault
{
    public static string DefaultStudioRoot() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "JARVIS Studio");

    public static string EnsureSubfolder(string kind, string? studioRoot = null)
    {
        var root = string.IsNullOrWhiteSpace(studioRoot) ? DefaultStudioRoot() : studioRoot;
        var sub = (kind ?? "misc").Trim().ToLowerInvariant() switch
        {
            "image" or "images" or "photo" => "images",
            "video" or "videos" => "videos",
            "audio" or "voice" or "speech" or "music" or "sfx" => "audio",
            _ => "assets",
        };
        var full = Path.Combine(root, sub);
        Directory.CreateDirectory(full);
        return full;
    }

    private static string LogPath(string? studioRoot) =>
        Path.Combine(string.IsNullOrWhiteSpace(studioRoot) ? DefaultStudioRoot() : studioRoot, "generations.json");

    public static void Record(AiGenerationRecord rec, string? studioRoot = null)
    {
        try
        {
            var path = LogPath(studioRoot);
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var list = LoadAll(path);
            list.Insert(0, rec);
            if (list.Count > 200) list.RemoveRange(200, list.Count - 200);
            var json = JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(path, json, new UTF8Encoding(false));
        }
        catch { }
    }

    public static IReadOnlyList<AiGenerationRecord> Recent(int max = 15, string? studioRoot = null)
    {
        var list = LoadAll(LogPath(studioRoot));
        return list.Take(Math.Max(1, max)).ToList();
    }

    private static List<AiGenerationRecord> LoadAll(string path)
    {
        try
        {
            if (!File.Exists(path)) return new List<AiGenerationRecord>();
            return JsonSerializer.Deserialize<List<AiGenerationRecord>>(File.ReadAllText(path)) ?? new List<AiGenerationRecord>();
        }
        catch { return new List<AiGenerationRecord>(); }
    }
}

/// <summary>
/// Per-connector schema guidance and adaptive timeout classification shared by <c>ConnectorBridge</c>.
/// </summary>
public static class ConnectorGuidance
{
    private static readonly HashSet<string> LongRunning = new(StringComparer.OrdinalIgnoreCase)
    {
        "google-flow", "higgsfield", "elevenlabs", "kling-ai", "cardboard",
        "tripo", "after-effects", "premiere-pro", "blender", "cad",
    };

    public static bool IsLongRunningConnector(string? connector) =>
        !string.IsNullOrWhiteSpace(connector) && LongRunning.Contains(connector.Trim());

    public static string? PromptHintFor(string? connector) =>
        connector?.Trim().ToLowerInvariant() switch
        {
            "google-flow" => "Google Flow rules: use flow_generate_image (nano-banana-pro/2/2-lite) for images and flow_generate_video (veo-3.1-fast/quality/lite or omni-flash; duration 4/6/8, 10=omni-flash only) for videos. Use auto_confirm=false to prepare/verify without spending credits. On timeout use resume=true with the job_id instead of re-submitting.",
            "higgsfield" => "Higgsfield rules: pass model=\"auto\" when no specific model is requested; use hf_mult_motion_control for motion transfer and hf_mult_replace_object for object replacement. Return job_id and asset URLs/paths. Never auto-resubmit on timeout.",
            "elevenlabs" => "ElevenLabs rules: call creative_list_voices first to obtain a real voice_id (never invent one). Use model_id=\"eleven_v4\" for inline direction tags like [whispering]/[laughs softly]. Support estimate_only=true to price without spending credits. Poll creative_get_flow_run_status if async.",
            "kling-ai" => "Kling AI rules: call who_am_i first to discover available models and exact argument specs, then text_to_video/image_to_video/omni_ref_video/motion_control, and poll query_tasks. Never submit duplicate trial jobs on timeout.",
            "cardboard" => "Cardboard rules: use generate_music/add_sfx/generate_voice/generate_video for AI media assets and return generated paths/URLs.",
            "tripo" => "Tripo 3D rules: use dry_run=true or tripo_plan before spending credits when requested; poll tripo_task_wait until complete and return output model paths.",
            "photoshop" => "Photoshop rules: prefer non-destructive Smart Objects and Adjustment Layers; return active doc name and layer summary.",
            "after-effects" => "After Effects rules: inspect active comp first with get_active_composition; return comp name, layer names, and render queue status.",
            "premiere-pro" => "Premiere Pro rules: check active sequence first with get_active_sequence; return clip/track summaries cleanly.",
            "capcut" => "CapCut rules: call capcut_list_drafts first; warn if a draft is locked before modifying it.",
            "blender" => "Blender rules: use execute_blender_code with bpy and return a concise JSON-serializable result dict.",
            "cad" => "CAD rules: inspect live sessions first and never kill running CAD apps.",
            _ => null,
        };
}
