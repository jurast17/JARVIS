using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace JARVIS.Core;

public sealed record SpatialChartPoint(
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("value")] double Value);

public sealed record SpatialChart(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("unit")] string Unit,
    [property: JsonPropertyName("points")] IReadOnlyList<SpatialChartPoint> Points);

public sealed record SpatialNode(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("body")] string Body,
    [property: JsonPropertyName("x")] double X,
    [property: JsonPropertyName("y")] double Y,
    [property: JsonPropertyName("accent")] string Accent,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("chart")] SpatialChart? Chart = null,
    [property: JsonPropertyName("url")] string? Url = null);

public sealed record SpatialEdge(
    [property: JsonPropertyName("from")] string From,
    [property: JsonPropertyName("to")] string To,
    [property: JsonPropertyName("label")] string? Label = null);

public sealed record SpatialGraph(
    [property: JsonPropertyName("nodes")] List<SpatialNode> Nodes,
    [property: JsonPropertyName("edges")] List<SpatialEdge> Edges);

/// <summary>
/// User-defined gesture macro or per-app override for one of the 8 built-in postures.
/// <para><paramref name="TargetApp"/> is <c>"*"</c> (all apps) or an executable name like <c>"chrome.exe"</c>.</para>
/// <para>Either <paramref name="BuiltinGesture"/> overrides a built-in pose, or <paramref name="PoseVector"/> (25 floats) matches a custom recorded pose.</para>
/// </summary>
public sealed record CustomGestureRule(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("targetApp")] string TargetApp,
    [property: JsonPropertyName("builtinGesture")] string? BuiltinGesture = null,
    [property: JsonPropertyName("poseVector")] double[]? PoseVector = null);

/// <summary>
/// Pure protocol, prompt builder, JSON/bullet parser, custom-gesture matcher, and self-contained HTML5/MediaPipe HUD generator
/// for the Stark Spatial Lab (dual 21-point hand tracking, Air-Dial volume ring, 8 built-in postures + custom pose recorder,
/// holographic Air-Guitar / Synth music mode, per-app shortcut overrides, liquid-glass Obsidian mind-map cards, interactive SVG charts, and optional FaceLandmarker attention tracking).
/// </summary>
public static class SpatialWorkspaceProtocol
{
    public const string GestureThumbsUp = "thumbs_up";
    public const string GestureThumbsDown = "thumbs_down";
    public const string GestureVictoryPeace = "victory_peace";
    public const string GestureOpenPalm = "open_palm";
    public const string GestureFist = "fist";
    public const string GestureOkSign = "ok_sign";
    public const string GestureRockOn = "rock_on";
    public const string GestureShakaCall = "shaka_call";

    public const int PoseVectorLength = 25;

    public static readonly IReadOnlyList<string> SupportedGestures = new[]
    {
        GestureThumbsUp,
        GestureThumbsDown,
        GestureVictoryPeace,
        GestureOpenPalm,
        GestureFist,
        GestureOkSign,
        GestureRockOn,
        GestureShakaCall,
    };

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static Dictionary<string, string> DefaultGestureBindings() => new(StringComparer.OrdinalIgnoreCase)
    {
        [GestureThumbsUp] = AcousticActions.ToggleMic,
        [GestureThumbsDown] = AcousticActions.VolMute,
        [GestureVictoryPeace] = AcousticActions.ToggleMuteOthers,
        [GestureOpenPalm] = AcousticActions.MediaPlayPause,
        [GestureFist] = AcousticActions.Snip,
        [GestureOkSign] = AcousticActions.Radial,
        [GestureRockOn] = AcousticActions.MediaNext,
        [GestureShakaCall] = AcousticActions.ToggleLive,
    };

    public static Dictionary<string, string> NormalizeBindings(IDictionary<string, string>? raw)
    {
        var defaults = DefaultGestureBindings();
        if (raw is null) return defaults;
        foreach (var g in SupportedGestures)
        {
            if (raw.TryGetValue(g, out var val) && !string.IsNullOrWhiteSpace(val))
                defaults[g] = AcousticActions.Normalize(val, defaults[g]);
        }
        return defaults;
    }

    public static string SerializeCustomGestures(IReadOnlyList<CustomGestureRule> rules) =>
        JsonSerializer.Serialize(rules, JsonOpts);

    public static List<CustomGestureRule> DeserializeCustomGestures(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new List<CustomGestureRule>();
        try
        {
            var raw = JsonSerializer.Deserialize<List<CustomGestureRule>>(json, JsonOpts);
            if (raw is null) return new List<CustomGestureRule>();
            var cleaned = new List<CustomGestureRule>();
            foreach (var r in raw)
            {
                if (string.IsNullOrWhiteSpace(r.Id) || string.IsNullOrWhiteSpace(r.Name)) continue;
                var action = AcousticActions.Normalize(r.Action, AcousticActions.Off);
                if (action == AcousticActions.Off) continue;
                var app = string.IsNullOrWhiteSpace(r.TargetApp) ? "*" : Desktop.FileName(r.TargetApp.Trim()).ToLowerInvariant();
                if (app.Length == 0) app = "*";
                var builtin = string.IsNullOrWhiteSpace(r.BuiltinGesture) ? null : r.BuiltinGesture.Trim().ToLowerInvariant();
                if (builtin is not null && !SupportedGestures.Contains(builtin))
                    builtin = null;
                double[]? vec = null;
                if (r.PoseVector is { Length: PoseVectorLength } && r.PoseVector.All(double.IsFinite))
                    vec = r.PoseVector;
                if (builtin is null && vec is null) continue;
                cleaned.Add(new CustomGestureRule(r.Id.Trim(), Text.Prefix(r.Name.Trim(), 40), action, app, builtin, vec));
                if (cleaned.Count >= 64) break;
            }
            return cleaned;
        }
        catch
        {
            return new List<CustomGestureRule>();
        }
    }

    /// <summary>
    /// Resolves the best action for a built-in gesture or custom recorded rule against the current foreground exe,
    /// always preferring an exact app-specific rule over a wildcard (<c>"*"</c>) rule.
    /// </summary>
    public static string? ResolveCustomGestureAction(
        IReadOnlyList<CustomGestureRule> rules,
        string? builtinGesture,
        string? customRuleId,
        string? foregroundExe)
    {
        if (rules.Count == 0) return null;
        var exe = string.IsNullOrWhiteSpace(foregroundExe) ? "" : Desktop.FileName(foregroundExe.Trim()).ToLowerInvariant();

        if (!string.IsNullOrWhiteSpace(customRuleId))
        {
            var byId = rules.FirstOrDefault(r =>
                string.Equals(r.Id, customRuleId.Trim(), StringComparison.OrdinalIgnoreCase)
                && (r.TargetApp == "*" || (exe.Length > 0 && string.Equals(r.TargetApp, exe, StringComparison.OrdinalIgnoreCase))));
            if (byId is not null) return byId.Action;
        }

        if (!string.IsNullOrWhiteSpace(builtinGesture))
        {
            var bg = builtinGesture.Trim().ToLowerInvariant();
            if (exe.Length > 0)
            {
                var exact = rules.FirstOrDefault(r =>
                    string.Equals(r.BuiltinGesture, bg, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(r.TargetApp, exe, StringComparison.OrdinalIgnoreCase));
                if (exact is not null) return exact.Action;
            }

            var wildcard = rules.FirstOrDefault(r =>
                string.Equals(r.BuiltinGesture, bg, StringComparison.OrdinalIgnoreCase)
                && r.TargetApp == "*");
            if (wildcard is not null) return wildcard.Action;
        }

        return null;
    }

    public static SpatialGraph DefaultStarterGraph(string uiLang)
    {
        var uk = string.Equals(uiLang, "uk", StringComparison.OrdinalIgnoreCase);
        var nodes = new List<SpatialNode>
        {
            new(
                "root-core",
                uk ? "J.A.R.V.I.S // ПРОСТОРОВЕ ЯДРО" : "J.A.R.V.I.S // SPATIAL CORE",
                uk
                    ? "Щипок — перетягнути картку.\nДві руки в сторони — розкрити через AI.\nОбертання пальцем — гучність (Air-Dial)."
                    : "Pinch to drag cards.\nPull apart with two hands to AI-expand.\nSpin index finger CW/CCW for Volume Air-Dial.",
                0,
                0,
                "cyan",
                "core"),
            new(
                "node-gestures",
                uk ? "8 ЖЕСТІВ + СВОЇ ПОЗИ" : "8 GESTURES + CUSTOM POSES",
                uk
                    ? "👍 Мікр · 👎 Без звуку · ✌ Тиша\n✋ Пауза · ✊ Знімок · 👌 Меню\n🤘 Далі · 🤙 Vision Live"
                    : "👍 Mic · 👎 Mute · ✌ Mute Others\n✋ Play/Pause · ✊ Snip · 👌 Wheel\n🤘 Next Track · 🤙 Vision Live",
                -330,
                -110,
                "gold",
                "note"),
            new(
                "node-telemetry",
                uk ? "ІНДЕКС ГОТОВНОСТІ СИСТЕМ" : "SYSTEM READINESS INDEX",
                uk
                    ? "Голос, зір, простір та MCP в єдиному голографічному полі."
                    : "Voice, Vision, Spatial Lab & MCP unified in one holographic workspace.",
                330,
                -90,
                "emerald",
                "chart",
                new SpatialChart("bar", "%", new[]
                {
                    new SpatialChartPoint(uk ? "Голос" : "Voice", 96),
                    new SpatialChartPoint(uk ? "Зір" : "Vision", 92),
                    new SpatialChartPoint(uk ? "Жести" : "Hands", 94),
                    new SpatialChartPoint("MCP", 95),
                })),
        };
        var edges = new List<SpatialEdge>
        {
            new("root-core", "node-gestures", uk ? "ВВІД" : "INPUT"),
            new("root-core", "node-telemetry", uk ? "МЕТРИКИ" : "METRICS"),
        };
        return new SpatialGraph(nodes, edges);
    }

    public static string BuildExpansionPrompt(string topic, string existingBody, string uiLang)
    {
        var lang = string.Equals(uiLang, "uk", StringComparison.OrdinalIgnoreCase) ? "Ukrainian" : "English";
        var ctx = string.IsNullOrWhiteSpace(existingBody) ? "(none)" : existingBody.Trim();
        return
            $"Expand the topic \"{topic.Trim()}\" into 3 to 4 concise spatial mind-map sub-nodes in {lang}.\n" +
            $"Parent context: {ctx}\n" +
            "Return STRICT JSON ONLY (no prose, no explanations):\n" +
            "{\"nodes\":[{\"title\":\"Short Title\",\"body\":\"1-2 crisp lines\",\"accent\":\"cyan|gold|emerald\",\"chart\":null|{\"type\":\"bar|line|radial\",\"unit\":\"%\",\"points\":[{\"label\":\"A\",\"value\":42},{\"label\":\"B\",\"value\":78}]}}]}\n" +
            "Include an illustrative numeric chart on at most 1 sub-node when genuinely helpful; otherwise set chart to null.";
    }

    public static (List<SpatialNode> Nodes, List<SpatialEdge> Edges) ParseExpansionResponse(
        string rawReply,
        string parentId,
        double parentX,
        double parentY)
    {
        var nodes = new List<SpatialNode>();
        var edges = new List<SpatialEdge>();
        var text = (rawReply ?? "").Trim();
        if (text.Length == 0) return (nodes, edges);

        var cleaned = StripMarkdownFences(text);
        var jsonStart = cleaned.IndexOf('{');
        var jsonEnd = cleaned.LastIndexOf('}');
        if (jsonStart >= 0 && jsonEnd > jsonStart)
        {
            var slice = cleaned[jsonStart..(jsonEnd + 1)];
            try
            {
                using var doc = JsonDocument.Parse(slice);
                if (doc.RootElement.TryGetProperty("nodes", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    var items = new List<(string Title, string Body, string Accent, SpatialChart? Chart)>();
                    foreach (var el in arr.EnumerateArray())
                    {
                        if (el.ValueKind != JsonValueKind.Object) continue;
                        var title = el.TryGetProperty("title", out var tEl) && tEl.ValueKind == JsonValueKind.String
                            ? (tEl.GetString() ?? "").Trim()
                            : "";
                        if (title.Length == 0) continue;
                        var body = el.TryGetProperty("body", out var bEl) && bEl.ValueKind == JsonValueKind.String
                            ? (bEl.GetString() ?? "").Trim()
                            : "";
                        var accentRaw = el.TryGetProperty("accent", out var aEl) && aEl.ValueKind == JsonValueKind.String
                            ? (aEl.GetString() ?? "").Trim().ToLowerInvariant()
                            : "cyan";
                        var accent = accentRaw is "cyan" or "gold" or "emerald" ? accentRaw : "cyan";
                        SpatialChart? chart = null;
                        if (el.TryGetProperty("chart", out var cEl) && cEl.ValueKind == JsonValueKind.Object)
                            chart = ParseChart(cEl);

                        items.Add((title, body, accent, chart));
                        if (items.Count >= 5) break;
                    }
                    if (items.Count > 0)
                    {
                        PlaceRadialChildren(items, parentId, parentX, parentY, nodes, edges);
                        return (nodes, edges);
                    }
                }
            }
            catch
            {
                // Fall back to line/bullet extraction below.
            }
        }

        // Fallback: extract up to 4 markdown bullet / numbered lines.
        var bullets = new List<(string Title, string Body, string Accent, SpatialChart? Chart)>();
        var palette = new[] { "cyan", "gold", "emerald", "cyan" };
        foreach (var rawLine in cleaned.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length < 4) continue;
            if (line.StartsWith("- ") || line.StartsWith("* ") || line.StartsWith("• "))
                line = line[2..].Trim();
            else if (line.Length > 3 && char.IsDigit(line[0]) && (line[1] == '.' || line[1] == ')'))
                line = line[2..].Trim();
            else if (bullets.Count == 0 && line.StartsWith('{'))
                continue;

            var colon = line.IndexOf(':');
            string title, body;
            if (colon > 2 && colon < 44)
            {
                title = line[..colon].Trim('*', ' ', '"');
                body = line[(colon + 1)..].Trim();
            }
            else
            {
                title = Text.Prefix(line.Trim('*', ' '), 40);
                body = line.Length > 40 ? line : "";
            }
            if (title.Length == 0) continue;
            bullets.Add((title, body, palette[bullets.Count % palette.Length], null));
            if (bullets.Count >= 4) break;
        }

        PlaceRadialChildren(bullets, parentId, parentX, parentY, nodes, edges);
        return (nodes, edges);
    }

    private static SpatialChart? ParseChart(JsonElement cEl)
    {
        var typeRaw = cEl.TryGetProperty("type", out var ty) && ty.ValueKind == JsonValueKind.String
            ? (ty.GetString() ?? "").Trim().ToLowerInvariant()
            : "bar";
        var type = typeRaw is "bar" or "line" or "radial" ? typeRaw : "bar";
        var unit = cEl.TryGetProperty("unit", out var u) && u.ValueKind == JsonValueKind.String
            ? (u.GetString() ?? "").Trim()
            : "";
        if (!cEl.TryGetProperty("points", out var ptsEl) || ptsEl.ValueKind != JsonValueKind.Array)
            return null;

        var pts = new List<SpatialChartPoint>();
        foreach (var p in ptsEl.EnumerateArray())
        {
            if (p.ValueKind != JsonValueKind.Object) continue;
            var lbl = p.TryGetProperty("label", out var lEl) && lEl.ValueKind == JsonValueKind.String
                ? (lEl.GetString() ?? "").Trim()
                : "";
            if (!p.TryGetProperty("value", out var vEl) || vEl.ValueKind != JsonValueKind.Number || !vEl.TryGetDouble(out var val))
                continue;
            if (!double.IsFinite(val)) continue;
            pts.Add(new SpatialChartPoint(lbl.Length == 0 ? $"P{pts.Count + 1}" : lbl, val));
            if (pts.Count >= 8) break;
        }
        return pts.Count >= 2 ? new SpatialChart(type, unit, pts) : null;
    }

    private static void PlaceRadialChildren(
        List<(string Title, string Body, string Accent, SpatialChart? Chart)> items,
        string parentId,
        double parentX,
        double parentY,
        List<SpatialNode> nodes,
        List<SpatialEdge> edges)
    {
        if (items.Count == 0) return;
        const double radius = 290.0;
        var baseId = $"n-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds():x}";
        var startAngle = -Math.PI * 0.72;
        var sweep = items.Count == 1 ? 0 : Math.PI * 1.44;

        for (int i = 0; i < items.Count; i++)
        {
            var angle = items.Count == 1 ? -Math.PI * 0.25 : startAngle + sweep * i / (items.Count - 1);
            var nx = Math.Round(parentX + Math.Cos(angle) * radius, 1);
            var ny = Math.Round(parentY + Math.Sin(angle) * radius * 0.78, 1);
            var id = $"{baseId}-{i}";
            var it = items[i];
            nodes.Add(new SpatialNode(id, it.Title, it.Body, nx, ny, it.Accent, it.Chart is not null ? "chart" : "note", it.Chart));
            edges.Add(new SpatialEdge(parentId, id));
        }
    }

    private static string StripMarkdownFences(string raw)
    {
        var s = raw.Trim();
        if (s.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNl = s.IndexOf('\n');
            if (firstNl > 0) s = s[(firstNl + 1)..];
            if (s.EndsWith("```", StringComparison.Ordinal)) s = s[..^3];
        }
        return s.Trim();
    }

    public static string SerializeGraph(SpatialGraph graph) => JsonSerializer.Serialize(graph, JsonOpts);

    public static SpatialGraph? DeserializeGraph(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var g = JsonSerializer.Deserialize<SpatialGraph>(json, JsonOpts);
            if (g is { Nodes.Count: > 0 })
                return g.Edges is null ? g with { Edges = new List<SpatialEdge>() } : g;
        }
        catch { }
        return null;
    }

    public static string BuildSpatialHtml(
        string uiLang,
        string hudTheme,
        bool osControlEnabled,
        bool eyeTrackingEnabled,
        string bindingsJson,
        string graphJson,
        string customGesturesJson = "[]")
    {
        var uk = string.Equals(uiLang, "uk", StringComparison.OrdinalIgnoreCase);
        var (accentHex, accentRgb) = (hudTheme ?? "stark").Trim().ToLowerInvariant() switch
        {
            "gold" => ("#FFD166", "255,209,102"),
            "emerald" => ("#2CE59B", "44,229,155"),
            "cyan" => ("#33F0FF", "51,240,255"),
            _ => ("#00E5FF", "0,229,255"),
        };

        var safeBindings = string.IsNullOrWhiteSpace(bindingsJson) ? "{}" : bindingsJson;
        var safeGraph = string.IsNullOrWhiteSpace(graphJson) ? "{\"nodes\":[],\"edges\":[]}" : graphJson;
        var safeCustom = string.IsNullOrWhiteSpace(customGesturesJson) ? "[]" : customGesturesJson;
        safeBindings = safeBindings.Replace("</", "<\\/", StringComparison.OrdinalIgnoreCase);
        safeGraph = safeGraph.Replace("</", "<\\/", StringComparison.OrdinalIgnoreCase);
        safeCustom = safeCustom.Replace("</", "<\\/", StringComparison.OrdinalIgnoreCase);

        var sb = new StringBuilder(34_000);
        sb.Append($$"""
<!DOCTYPE html>
<html lang="{{(uk ? "uk" : "en")}}">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width,initial-scale=1" />
<title>J.A.R.V.I.S // Spatial Lab</title>
<style>
  :root{
    --accent:{{accentHex}};
    --accent-rgb:{{accentRgb}};
    --gold:#FFD166;
    --emerald:#2CE59B;
    --magenta:#E879F9;
    --danger:#FF4D6D;
    --bg:#040811;
    --glass:rgba(8,19,34,0.72);
    --line:rgba({{accentRgb}},0.34);
    --ink:#E8F7FF;
    --soft:#8CB6CF;
    --mono:"Cascadia Mono","Consolas",monospace;
  }
  *{box-sizing:border-box;user-select:none;-webkit-user-select:none}
  html,body{margin:0;padding:0;width:100%;height:100%;overflow:hidden;background:radial-gradient(circle at 50% 42%,#0A1B30 0%,#040811 72%);color:var(--ink);font-family:"Segoe UI",system-ui,sans-serif}
  #camVideo{position:fixed;inset:0;width:100%;height:100%;object-fit:cover;transform:scaleX(-1);opacity:0.22;pointer-events:none;z-index:1;transition:opacity .2s}
  #gridBg{position:fixed;inset:0;background-image:linear-gradient(rgba(var(--accent-rgb),0.06) 1px,transparent 1px),linear-gradient(90deg,rgba(var(--accent-rgb),0.06) 1px,transparent 1px);background-size:46px 46px;pointer-events:none;z-index:2}
  #viewport{position:fixed;inset:0;overflow:hidden;z-index:3;cursor:grab}
  #viewport.panning{cursor:grabbing}
  #world{position:absolute;left:50%;top:50%;width:0;height:0;transform-origin:0 0;will-change:transform}
  #edgesSvg{position:absolute;left:-2400px;top:-1800px;width:4800px;height:3600px;pointer-events:none;overflow:visible}
  #handCanvas{position:fixed;inset:0;width:100%;height:100%;pointer-events:none;z-index:8}
  .node{position:absolute;width:236px;min-height:110px;padding:12px 14px;border-radius:14px;background:var(--glass);backdrop-filter:blur(16px);border:1px solid var(--line);box-shadow:0 8px 30px rgba(0,0,0,0.45),inset 0 0 18px rgba(var(--accent-rgb),0.08);transform:translate(-50%,-50%);cursor:grab;transition:border-color .16s,box-shadow .16s,transform .08s}
  .node.gold{border-color:rgba(255,209,102,0.52);box-shadow:0 8px 30px rgba(0,0,0,0.45),inset 0 0 16px rgba(255,209,102,0.08)}
  .node.emerald{border-color:rgba(44,229,155,0.52);box-shadow:0 8px 30px rgba(0,0,0,0.45),inset 0 0 16px rgba(44,229,155,0.08)}
  .node.active{border-color:var(--accent);box-shadow:0 0 26px rgba(var(--accent-rgb),0.45),inset 0 0 22px rgba(var(--accent-rgb),0.16);z-index:20}
  .node.expanding{border-style:dashed;border-color:var(--gold);box-shadow:0 0 28px rgba(255,209,102,0.55)}
  .nodeHdr{display:flex;justify-content:space-between;align-items:center;gap:6px;margin-bottom:6px}
  .nodeTitle{font-family:var(--mono);font-size:11px;font-weight:700;letter-spacing:.04em;color:var(--accent);line-height:1.25}
  .node.gold .nodeTitle{color:var(--gold)}
  .node.emerald .nodeTitle{color:var(--emerald)}
  .nodeBody{font-size:12px;line-height:1.4;color:var(--ink);white-space:pre-line;opacity:.92}
  .nodeActions{display:flex;gap:5px;margin-top:9px;flex-wrap:wrap}
  .miniBtn{background:rgba(var(--accent-rgb),0.1);border:1px solid rgba(var(--accent-rgb),0.32);color:var(--ink);border-radius:8px;padding:3px 7px;font-family:var(--mono);font-size:10px;cursor:pointer}
  .miniBtn:hover{background:rgba(var(--accent-rgb),0.24)}
  .miniBtn.del:hover{border-color:var(--danger);color:#FFD6DE}
  .chartWrap{margin-top:8px;padding:6px;border-radius:10px;background:rgba(2,8,16,0.55);border:1px solid rgba(var(--accent-rgb),0.18)}
  #hudTop{position:fixed;top:10px;left:10px;right:10px;display:flex;align-items:center;gap:6px;flex-wrap:wrap;padding:6px 10px;border-radius:12px;background:rgba(6,15,28,0.8);backdrop-filter:blur(18px);border:1px solid var(--line);z-index:20}
  .hudBtn{background:rgba(12,30,52,0.75);color:var(--ink);border:1px solid rgba(var(--accent-rgb),0.3);border-radius:9px;padding:4px 9px;font-family:var(--mono);font-size:10.5px;cursor:pointer;white-space:nowrap}
  .hudBtn:hover{border-color:var(--accent);background:rgba(var(--accent-rgb),0.18)}
  .hudBtn.on{border-color:var(--emerald);color:var(--emerald);background:rgba(44,229,155,0.14)}
  .hudBtn.accent{border-color:var(--accent);color:var(--accent)}
  .hudBtn.warn{border-color:var(--gold);color:var(--gold)}
  .hudBtn.danger{border-color:rgba(255,77,109,0.5);color:#FF9AB0}
  .hudSep{flex:1}
  #statusBadge{font-family:var(--mono);font-size:10px;color:var(--soft);padding:3px 8px;border-radius:8px;background:rgba(0,0,0,0.35);border:1px solid rgba(var(--accent-rgb),0.2);white-space:nowrap}
  #camOpacity{width:64px;accent-color:var(--accent);cursor:pointer}
  #trashVortex{position:fixed;bottom:16px;left:50%;transform:translateX(-50%);width:154px;height:44px;border-radius:999px;background:rgba(28,8,16,0.7);border:1.5px dashed rgba(255,77,109,0.52);display:flex;align-items:center;justify-content:center;gap:6px;font-family:var(--mono);font-size:10px;color:#FF8EA2;z-index:15;transition:transform .16s,background .16s,box-shadow .16s}
  #trashVortex.hot{transform:translateX(-50%) scale(1.18);background:rgba(255,77,109,0.28);box-shadow:0 0 28px rgba(255,77,109,0.65);border-style:solid;color:#FFF}
  #hudBottomLeft{position:fixed;bottom:14px;left:14px;padding:6px 10px;border-radius:10px;background:rgba(6,15,28,0.74);border:1px solid rgba(var(--accent-rgb),0.22);font-family:var(--mono);font-size:9.8px;color:var(--soft);z-index:14;max-width:360px;line-height:1.45}
  #miniStatusPill{position:fixed;bottom:8px;left:8px;right:8px;display:none;align-items:center;justify-content:space-between;gap:6px;padding:5px 10px;border-radius:10px;background:rgba(5,14,26,0.82);backdrop-filter:blur(12px);border:1px solid rgba(var(--accent-rgb),0.36);font-family:var(--mono);font-size:10px;color:var(--ink);z-index:22}
  .pillTag{padding:2px 6px;border-radius:6px;background:rgba(var(--accent-rgb),0.14);color:var(--accent);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;max-width:130px}
  .pillVol{padding:2px 6px;border-radius:6px;background:rgba(255,209,102,0.16);color:var(--gold);white-space:nowrap}
  .modal{position:fixed;inset:0;background:rgba(2,6,14,0.72);backdrop-filter:blur(8px);display:none;align-items:center;justify-content:center;z-index:40}
  .modal.open{display:flex}
  .modalCard{width:min(460px,92vw);max-height:86vh;overflow-y:auto;padding:16px;border-radius:16px;background:rgba(8,20,36,0.96);border:1px solid var(--accent);box-shadow:0 0 36px rgba(var(--accent-rgb),0.28)}
  .modalCard h3{margin:0 0 10px 0;font-family:var(--mono);font-size:12px;color:var(--accent);letter-spacing:.08em}
  .fieldLbl{display:block;font-family:var(--mono);font-size:10px;color:var(--soft);margin:8px 0 4px 0}
  .mInput,.mSelect{width:100%;padding:8px 10px;border-radius:9px;border:1px solid var(--line);background:#040B16;color:var(--ink);font-family:var(--mono);font-size:11.5px;outline:none;user-select:text;-webkit-user-select:text}
  .mInput:focus,.mSelect:focus{border-color:var(--accent)}
  .row2{display:flex;gap:6px;align-items:center}
  .modalBtns{display:flex;justify-content:flex-end;gap:8px;margin-top:12px}
  .recBox{margin-top:8px;padding:8px 10px;border-radius:10px;background:rgba(232,121,249,0.08);border:1px solid rgba(232,121,249,0.35);font-family:var(--mono);font-size:10.5px;color:#F5D0FE}
  .ruleList{margin-top:12px;border-top:1px solid rgba(var(--accent-rgb),0.2);padding-top:10px;display:flex;flex-direction:column;gap:6px}
  .ruleRow{display:flex;align-items:center;justify-content:space-between;gap:8px;padding:6px 9px;border-radius:9px;background:rgba(4,12,22,0.8);border:1px solid rgba(var(--accent-rgb),0.2);font-family:var(--mono);font-size:10px}
  .ruleMeta{color:var(--soft);font-size:9.5px}
  #toast{position:fixed;top:56px;left:50%;transform:translateX(-50%);padding:5px 13px;border-radius:999px;background:rgba(6,22,38,0.92);border:1px solid var(--accent);font-family:var(--mono);font-size:10.5px;color:var(--ink);opacity:0;pointer-events:none;transition:opacity .2s;z-index:35;max-width:92vw;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
  #toast.show{opacity:1}
  body.compact #hudTop,body.compact #hudBottomLeft,body.compact #trashVortex,body.compact #viewport,body.compact #gridBg,body.compact #musicBar{display:none}
  body.compact #camVideo{opacity:0.62}
  body.compact #miniStatusPill{display:flex}
  body.compact #toast{top:10px;font-size:9.5px;padding:4px 10px}
  #musicBar{position:fixed;top:54px;left:50%;transform:translateX(-50%);display:none;align-items:center;gap:6px;flex-wrap:wrap;padding:6px 10px;border-radius:12px;background:rgba(14,8,28,0.88);backdrop-filter:blur(16px);border:1px solid rgba(232,121,249,0.52);box-shadow:0 0 24px rgba(232,121,249,0.22);z-index:24}
  #musicBar.open{display:flex}
  body.music-on #viewport{opacity:0.18;pointer-events:none}
  body.music-on #handCanvas{pointer-events:auto}
</style>
</head>
<body>
<video id="camVideo" playsinline muted autoplay></video>
<div id="gridBg"></div>
<div id="viewport"><div id="world"><svg id="edgesSvg"></svg></div></div>
<canvas id="handCanvas"></canvas>

<div id="hudTop">
  <button class="hudBtn" id="btnAddTopic">{{(uk ? "+ Тема" : "+ Topic")}}</button>
  <button class="hudBtn" id="btnAddWeb">{{(uk ? "+ Веб" : "+ Web")}}</button>
  <button class="hudBtn accent" id="btnGestures">{{(uk ? "+ Жести" : "+ Gestures")}}</button>
  <button class="hudBtn" id="btnMusicMode">{{(uk ? "🎸 Музика" : "🎸 Music")}}</button>
  <button class="hudBtn" id="btnLayout">{{(uk ? "Авто" : "Auto-Layout")}}</button>
  <button class="hudBtn" id="btnFit">{{(uk ? "Фокус" : "Fit")}}</button>
  <button class="hudBtn" id="btnOsMode">{{(uk ? "ОС Жести" : "OS Control")}}</button>
  <button class="hudBtn" id="btnEyeTrack">{{(uk ? "Погляд" : "Eye Track")}}</button>
  <input id="camOpacity" type="range" min="0" max="65" value="22" title="{{(uk ? "Прозорість камери" : "Camera opacity")}}" />
  <button class="hudBtn warn" id="btnReset">{{(uk ? "Скинути" : "Reset")}}</button>
  <div class="hudSep"></div>
  <div id="statusBadge">{{(uk ? "Ініціалізація..." : "Initializing...")}}</div>
</div>

<div id="musicBar">
  <button class="hudBtn on" data-snd="1">1 Acoustic</button>
  <button class="hudBtn" data-snd="2">2 Electric</button>
  <button class="hudBtn" data-snd="3">3 Cyber Synth</button>
  <button class="hudBtn" data-snd="4">4 Sub Bass</button>
  <button class="hudBtn" data-snd="5">5 Heavy Metal</button>
  <button class="hudBtn accent" id="btnSpawnGuitar">{{(uk ? "+ 6 струн (EADGBE)" : "+ 6-String Guitar")}}</button>
  <button class="hudBtn danger" id="btnClearStrings">{{(uk ? "Очистити" : "Clear")}}</button>
</div>

<div id="trashVortex">⊗ {{(uk ? "КИНУТИ ДЛЯ ВИДАЛЕННЯ" : "DROP TO DELETE")}}</div>
<div id="hudBottomLeft">{{(uk ? "Щипок: тягнути • Дві руки: AI-розкриття / масштаб • Крутити палець (Air-Dial): гучність • Утримання пози (0.55с): макрос" : "Pinch: drag • Two hands: AI expand / zoom • Spin finger (Air-Dial): volume • Hold posture (0.55s): macro")}}</div>

<div id="miniStatusPill">
  <span class="pillTag" id="miniPose">{{(uk ? "Готово" : "Ready")}}</span>
  <span class="pillTag" id="miniApp">APP: *</span>
  <span class="pillVol" id="miniVol">VOL --%</span>
</div>

<div id="toast"></div>

<div class="modal" id="modal">
  <div class="modalCard">
    <h3 id="modalTitle">{{(uk ? "НОВА ТЕМА" : "NEW TOPIC")}}</h3>
    <input class="mInput" id="modalInput" type="text" placeholder="{{(uk ? "Введіть тему або URL..." : "Enter topic or URL...")}}" />
    <div class="modalBtns">
      <button class="hudBtn" id="modalCancel">{{(uk ? "Скасувати" : "Cancel")}}</button>
      <button class="hudBtn on" id="modalOk">{{(uk ? "Додати" : "Add")}}</button>
    </div>
  </div>
</div>

<div class="modal" id="gestModal">
  <div class="modalCard">
    <h3>{{(uk ? "КАСТОМНІ ЖЕСТИ ТА ШОРТКАТИ" : "CUSTOM GESTURES & APP SHORTCUTS")}}</h3>
    <div class="row2">
      <button class="hudBtn on" id="gModeRecord">{{(uk ? "Записати позу" : "Record New Pose")}}</button>
      <button class="hudBtn" id="gModeOverride">{{(uk ? "Перевизначити базовий" : "Override Built-In")}}</button>
    </div>
    <div id="gRecordSection">
      <div class="recBox" id="gRecStatus">{{(uk ? "Покажіть руку камері і натисніть Старт (3-2-1)." : "Hold your desired hand pose facing the camera, then click Capture (3-2-1).")}}</div>
      <div style="margin-top:6px"><button class="hudBtn accent" id="gBtnCapture">{{(uk ? "⏺ Записати (3-2-1)" : "⏺ Capture Pose (3-2-1)")}}</button></div>
    </div>
    <div id="gOverrideSection" style="display:none">
      <label class="fieldLbl">{{(uk ? "Вбудований жест" : "Built-in Gesture")}}</label>
      <select class="mSelect" id="gBuiltinPick">
        <option value="thumbs_up">👍 Thumbs Up</option>
        <option value="thumbs_down">👎 Thumbs Down</option>
        <option value="victory_peace">✌ Peace / Victory</option>
        <option value="open_palm">✋ Open Palm</option>
        <option value="fist">✊ Fist</option>
        <option value="ok_sign">👌 OK Sign</option>
        <option value="rock_on">🤘 Rock On</option>
        <option value="shaka_call">🤙 Shaka Call</option>
      </select>
    </div>
    <label class="fieldLbl">{{(uk ? "Назва" : "Rule Name")}}</label>
    <input class="mInput" id="gName" placeholder="{{(uk ? "напр. Відмінити у Photoshop" : "e.g. Undo in Photoshop")}}" />
    <label class="fieldLbl">{{(uk ? "Програма (* = усі)" : "Target App (* = all apps)")}}</label>
    <div class="row2">
      <input class="mInput" id="gApp" value="*" placeholder="chrome.exe" />
      <button class="hudBtn" id="gUseActive" style="flex-shrink:0">{{(uk ? "Активна" : "Active App")}}</button>
    </div>
    <label class="fieldLbl">{{(uk ? "Дія (вбудована, keys:ctrl+z або say:текст)" : "Action (built-in, keys:ctrl+z, or say:prompt)")}}</label>
    <select class="mSelect" id="gActionPreset" style="margin-bottom:5px">
      <option value="custom">{{(uk ? "-- Ввести вручну (keys:/say:) --" : "-- Custom (keys:... / say:...) --")}}</option>
      <option value="toggle_mic">toggle_mic</option>
      <option value="toggle_mute_others">toggle_mute_others</option>
      <option value="media_play_pause">media_play_pause</option>
      <option value="media_next">media_next</option>
      <option value="media_prev">media_prev</option>
      <option value="vol_up">vol_up</option>
      <option value="vol_down">vol_down</option>
      <option value="vol_mute">vol_mute</option>
      <option value="snip">snip</option>
      <option value="radial">radial</option>
      <option value="alt_tab">alt_tab</option>
      <option value="toggle_live">toggle_live</option>
      <option value="close_tab">close_tab</option>
      <option value="desktop_left">desktop_left</option>
      <option value="desktop_right">desktop_right</option>
    </select>
    <input class="mInput" id="gAction" value="keys:ctrl+z" placeholder="keys:ctrl+shift+t | say:summarize this" />
    <div class="modalBtns">
      <button class="hudBtn" id="gClose">{{(uk ? "Закрити" : "Close")}}</button>
      <button class="hudBtn on" id="gSave">{{(uk ? "Зберегти правило" : "Save Rule")}}</button>
    </div>
    <div class="ruleList" id="gRuleList"></div>
  </div>
</div>

<script>
const LANG = "{{(uk ? "uk" : "en")}}";
const T = LANG === 'uk' ? {
  mouseMode: 'Режим миші (камера/MediaPipe недоступні)',
  handReady: 'Трекінг рук активний (21 точка)',
  loadingMp: 'Завантаження MediaPipe...',
  camPaused: 'Камеру призупинено (0% ЦП)',
  osOn: 'ОС: УВІМК',
  osOff: 'ОС: ВИМК',
  eyeOn: 'Погляд: УВІМК',
  eyeOff: 'Погляд: ВИМК',
  expanding: 'AI розкриває тему...',
  deleted: 'Картку видалено',
  addTopic: 'ДОДАТИ ТЕМУ (AI)',
  addWeb: 'ДОДАТИ ВЕБ-КАРТКУ',
  expand: '⚡ Розкрити',
  open: '↗ Відкрити',
  del: '✕',
  lookingAway: 'Користувач відвернувся',
  lookingBack: 'Фокус відновлено',
  macroPrefix: 'Макрос: ',
  resetDone: 'Полотно скинуто',
  noRules: 'Кастомних правил ще немає.',
  needPose: 'Спершу запишіть позу або виберіть вбудовану.',
  recHold: 'Тримайте руку нерухомо... ',
  recDone: '✓ Позу записано! Вкажіть назву та дію.',
  recFail: 'Руку не знайдено. Спробуйте ще раз.',
} : {
  mouseMode: 'Mouse & Touch Mode (camera/MediaPipe unavailable)',
  handReady: 'Hand Tracking Active (21-point)',
  loadingMp: 'Loading MediaPipe...',
  camPaused: 'Camera paused (idle)',
  osOn: 'OS: ON',
  osOff: 'OS: OFF',
  eyeOn: 'Eye: ON',
  eyeOff: 'Eye: OFF',
  expanding: 'AI expanding topic...',
  deleted: 'Card deleted',
  addTopic: 'NEW TOPIC (AI)',
  addWeb: 'NEW WEB CARD',
  expand: '⚡ Expand',
  open: '↗ Open',
  del: '✕',
  lookingAway: 'Attention lost',
  lookingBack: 'Attention restored',
  macroPrefix: 'Macro: ',
  resetDone: 'Workspace reset',
  noRules: 'No custom rules saved yet.',
  needPose: 'Record a hand pose first or switch to Override mode.',
  recHold: 'Hold pose steady... ',
  recDone: '✓ Pose captured! Name it and pick an action.',
  recFail: 'No hand detected during capture. Try again.',
};

let osControlEnabled = {{(osControlEnabled ? "true" : "false")}};
let eyeTrackingEnabled = {{(eyeTrackingEnabled ? "true" : "false")}};
let gestureBindings = {{safeBindings}};
let customGestures = {{safeCustom}};
if (!Array.isArray(customGestures)) customGestures = [];
let graph = {{safeGraph}};
if (!graph || !Array.isArray(graph.nodes)) graph = { nodes: [], edges: [] };
if (!Array.isArray(graph.edges)) graph.edges = [];

let currentForegroundExe = '';
let lastVolumePct = null;
let camStream = null;
let camWanted = true;
let visionLoopRunning = false;

const ACCENT_HEX = "{{accentHex}}";
const viewport = document.getElementById('viewport');
const world = document.getElementById('world');
const edgesSvg = document.getElementById('edgesSvg');
const handCanvas = document.getElementById('handCanvas');
const hctx = handCanvas.getContext('2d');
const camVideo = document.getElementById('camVideo');
const trashEl = document.getElementById('trashVortex');
const statusBadge = document.getElementById('statusBadge');
const toastEl = document.getElementById('toast');
const miniPose = document.getElementById('miniPose');
const miniApp = document.getElementById('miniApp');
const miniVol = document.getElementById('miniVol');

let viewX = 0, viewY = 0, viewScale = 1.0;
let dragNode = null, dragStartClient = null, dragNodeOrig = null;
let panActive = false, panStart = null, panOrig = null;
let saveTimer = null, toastTimer = null;
let modalMode = 'topic';

function postHost(obj) {
  try {
    if (window.chrome && window.chrome.webview) window.chrome.webview.postMessage(JSON.stringify(obj));
  } catch {}
}
function showToast(msg) {
  toastEl.textContent = msg;
  toastEl.classList.add('show');
  if (toastTimer) clearTimeout(toastTimer);
  toastTimer = setTimeout(() => toastEl.classList.remove('show'), 2100);
}
function setStatus(msg) { statusBadge.textContent = msg; }
function scheduleSave() {
  if (saveTimer) clearTimeout(saveTimer);
  saveTimer = setTimeout(() => { saveTimer = null; postHost({ type: 'save_graph', graph }); }, 420);
}
function applyTransform() {
  world.style.transform = `translate(${viewX}px,${viewY}px) scale(${viewScale})`;
}
function screenToWorld(sx, sy) {
  const cx = window.innerWidth * 0.5, cy = window.innerHeight * 0.5;
  return { x: (sx - cx - viewX) / viewScale, y: (sy - cy - viewY) / viewScale };
}
function isOverTrash(sx, sy) {
  const r = trashEl.getBoundingClientRect();
  return sx >= r.left - 34 && sx <= r.right + 34 && sy >= r.top - 26 && sy <= r.bottom + 26;
}
function nodeColor(accent) {
  if (accent === 'gold') return '#FFD166';
  if (accent === 'emerald') return '#2CE59B';
  return ACCENT_HEX;
}
function esc(s) {
  return String(s ?? '').replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;').replace(/"/g,'&quot;');
}

function renderChartSvg(chart, accent) {
  if (!chart || !Array.isArray(chart.points) || chart.points.length < 2) return '';
  const pts = chart.points;
  const maxV = Math.max(1e-3, ...pts.map(p => Math.abs(Number(p.value) || 0)));
  const col = nodeColor(accent);
  const w = 196, h = 76;
  if (chart.type === 'line') {
    const coords = pts.map((p, i) => {
      const x = 10 + (i / (pts.length - 1)) * (w - 20);
      const y = h - 18 - ((Number(p.value) || 0) / maxV) * (h - 28);
      return `${x.toFixed(1)},${y.toFixed(1)}`;
    }).join(' ');
    const dots = pts.map((p, i) => {
      const x = 10 + (i / (pts.length - 1)) * (w - 20);
      const y = h - 18 - ((Number(p.value) || 0) / maxV) * (h - 28);
      return `<circle cx="${x.toFixed(1)}" cy="${y.toFixed(1)}" r="2.8" fill="${col}"/><text x="${x.toFixed(1)}" y="${h-4}" font-size="8" fill="#8CB6CF" text-anchor="middle">${esc(String(p.label).slice(0,5))}</text>`;
    }).join('');
    return `<svg viewBox="0 0 ${w} ${h}" width="100%" height="${h}"><polyline fill="none" stroke="${col}" stroke-width="2" points="${coords}"/>${dots}</svg>`;
  }
  if (chart.type === 'radial') {
    const cx = w * 0.5, cy = h * 0.5, r = 26;
    const pct = Math.max(0, Math.min(1, (Number(pts[0].value) || 0) / (chart.unit === '%' ? 100 : maxV)));
    const circ = 2 * Math.PI * r;
    return `<svg viewBox="0 0 ${w} ${h}" width="100%" height="${h}"><circle cx="${cx}" cy="${cy}" r="${r}" fill="none" stroke="rgba(255,255,255,0.12)" stroke-width="6"/><circle cx="${cx}" cy="${cy}" r="${r}" fill="none" stroke="${col}" stroke-width="6" stroke-dasharray="${(circ*pct).toFixed(1)} ${circ.toFixed(1)}" transform="rotate(-90 ${cx} ${cy})"/><text x="${cx}" y="${cy+4}" font-size="11" font-weight="bold" fill="#E8F7FF" text-anchor="middle">${esc(String(pts[0].value))}${esc(chart.unit||'')}</text></svg>`;
  }
  const bw = Math.max(12, Math.floor((w - 16) / pts.length) - 6);
  const bars = pts.map((p, i) => {
    const val = Number(p.value) || 0;
    const bh = Math.max(4, Math.round((Math.abs(val) / maxV) * (h - 28)));
    const x = 10 + i * (bw + 6);
    const y = h - 16 - bh;
    return `<rect x="${x}" y="${y}" width="${bw}" height="${bh}" rx="3" fill="${col}" fill-opacity="0.82"/><text x="${x+bw/2}" y="${y-2}" font-size="7.5" fill="#E8F7FF" text-anchor="middle">${esc(String(Math.round(val)))}</text><text x="${x+bw/2}" y="${h-4}" font-size="7.5" fill="#8CB6CF" text-anchor="middle">${esc(String(p.label).slice(0,5))}</text>`;
  }).join('');
  return `<svg viewBox="0 0 ${w} ${h}" width="100%" height="${h}">${bars}</svg>`;
}

function renderEdges() {
  const byId = new Map(graph.nodes.map(n => [n.id, n]));
  let out = '';
  for (const e of graph.edges) {
    const a = byId.get(e.from), b = byId.get(e.to);
    if (!a || !b) continue;
    const x1 = a.x + 2400, y1 = a.y + 1800, x2 = b.x + 2400, y2 = b.y + 1800;
    const mx = (x1 + x2) * 0.5, my = (y1 + y2) * 0.5 - 24;
    const col = nodeColor(b.accent);
    out += `<path d="M ${x1} ${y1} Q ${mx} ${my} ${x2} ${y2}" fill="none" stroke="${col}" stroke-opacity="0.46" stroke-width="1.6"/>`;
    if (e.label) out += `<text x="${mx}" y="${my-4}" font-family="Consolas,monospace" font-size="9.5" fill="${col}" fill-opacity="0.8" text-anchor="middle">${esc(e.label)}</text>`;
  }
  edgesSvg.innerHTML = out;
}

function renderNodes() {
  world.querySelectorAll('.node').forEach(el => el.remove());
  for (const n of graph.nodes) {
    const card = document.createElement('div');
    card.className = `node ${n.accent || 'cyan'}`;
    card.dataset.id = n.id;
    card.style.left = `${n.x}px`;
    card.style.top = `${n.y}px`;
    const chartHtml = n.chart ? `<div class="chartWrap">${renderChartSvg(n.chart, n.accent)}</div>` : '';
    const openBtn = n.url ? `<button class="miniBtn" data-act="open">${T.open}</button>` : '';
    card.innerHTML = `
      <div class="nodeHdr"><div class="nodeTitle">${esc(n.title)}</div></div>
      <div class="nodeBody">${esc(n.body)}</div>
      ${chartHtml}
      <div class="nodeActions">
        <button class="miniBtn" data-act="expand">${T.expand}</button>
        ${openBtn}
        <button class="miniBtn del" data-act="del">${T.del}</button>
      </div>`;
    card.addEventListener('pointerdown', ev => {
      if (ev.target.closest('button')) return;
      ev.stopPropagation();
      dragNode = n;
      dragStartClient = { x: ev.clientX, y: ev.clientY };
      dragNodeOrig = { x: n.x, y: n.y };
      card.classList.add('active');
      card.setPointerCapture(ev.pointerId);
    });
    card.addEventListener('pointermove', ev => {
      if (!dragNode || dragNode.id !== n.id) return;
      n.x = Math.round((dragNodeOrig.x + (ev.clientX - dragStartClient.x) / viewScale) * 10) / 10;
      n.y = Math.round((dragNodeOrig.y + (ev.clientY - dragStartClient.y) / viewScale) * 10) / 10;
      card.style.left = `${n.x}px`;
      card.style.top = `${n.y}px`;
      renderEdges();
      trashEl.classList.toggle('hot', isOverTrash(ev.clientX, ev.clientY));
    });
    card.addEventListener('pointerup', ev => {
      if (!dragNode || dragNode.id !== n.id) return;
      card.classList.remove('active');
      const dropTrash = isOverTrash(ev.clientX, ev.clientY);
      trashEl.classList.remove('hot');
      dragNode = null;
      if (dropTrash) deleteNode(n.id); else scheduleSave();
    });
    card.querySelectorAll('button').forEach(btn => {
      btn.addEventListener('click', ev => {
        ev.stopPropagation();
        const act = btn.dataset.act;
        if (act === 'del') deleteNode(n.id);
        else if (act === 'expand') triggerExpand(n);
        else if (act === 'open' && n.url) postHost({ type: 'open_url', url: n.url });
      });
    });
    world.appendChild(card);
  }
  renderEdges();
  applyTransform();
}

function deleteNode(id) {
  graph.nodes = graph.nodes.filter(n => n.id !== id);
  graph.edges = graph.edges.filter(e => e.from !== id && e.to !== id);
  renderNodes();
  scheduleSave();
  showToast(T.deleted);
}
function triggerExpand(n) {
  const el = world.querySelector(`.node[data-id="${CSS.escape(n.id)}"]`);
  if (el) el.classList.add('expanding');
  showToast(T.expanding);
  postHost({ type: 'expand_node', id: n.id, title: n.title, body: n.body || '', x: n.x, y: n.y });
}
function autoLayout() {
  if (!graph.nodes.length) return;
  graph.nodes[0].x = 0; graph.nodes[0].y = 0;
  const rest = graph.nodes.slice(1);
  const r = Math.max(260, Math.min(440, rest.length * 64));
  rest.forEach((n, i) => {
    const a = -Math.PI * 0.5 + (Math.PI * 2 * i) / rest.length;
    n.x = Math.round(Math.cos(a) * r);
    n.y = Math.round(Math.sin(a) * r * 0.72);
  });
  renderNodes();
  scheduleSave();
}
function fitView() { viewX = 0; viewY = 0; viewScale = 1.0; applyTransform(); }

viewport.addEventListener('pointerdown', ev => {
  if (ev.target.closest('.node')) return;
  panActive = true;
  panStart = { x: ev.clientX, y: ev.clientY };
  panOrig = { x: viewX, y: viewY };
  viewport.classList.add('panning');
});
window.addEventListener('pointermove', ev => {
  if (!panActive) return;
  viewX = panOrig.x + (ev.clientX - panStart.x);
  viewY = panOrig.y + (ev.clientY - panStart.y);
  applyTransform();
});
window.addEventListener('pointerup', () => { panActive = false; viewport.classList.remove('panning'); });
viewport.addEventListener('wheel', ev => {
  ev.preventDefault();
  const factor = ev.deltaY < 0 ? 1.1 : 0.91;
  viewScale = Math.max(0.35, Math.min(2.4, viewScale * factor));
  applyTransform();
}, { passive: false });

function syncHudButtons() {
  const bOs = document.getElementById('btnOsMode');
  bOs.textContent = osControlEnabled ? T.osOn : T.osOff;
  bOs.classList.toggle('on', osControlEnabled);
  const bEye = document.getElementById('btnEyeTrack');
  bEye.textContent = eyeTrackingEnabled ? T.eyeOn : T.eyeOff;
  bEye.classList.toggle('on', eyeTrackingEnabled);
}
document.getElementById('btnOsMode').onclick = () => {
  osControlEnabled = !osControlEnabled;
  syncHudButtons();
  postHost({ type: 'set_os_control', enabled: osControlEnabled });
};
document.getElementById('btnEyeTrack').onclick = () => {
  eyeTrackingEnabled = !eyeTrackingEnabled;
  syncHudButtons();
  postHost({ type: 'set_eye_tracking', enabled: eyeTrackingEnabled });
};
document.getElementById('btnLayout').onclick = autoLayout;
document.getElementById('btnFit').onclick = fitView;
document.getElementById('btnReset').onclick = () => { postHost({ type: 'reset_graph' }); showToast(T.resetDone); };
document.getElementById('camOpacity').oninput = e => { camVideo.style.opacity = (Number(e.target.value) / 100).toFixed(2); };

const modal = document.getElementById('modal');
const modalTitle = document.getElementById('modalTitle');
const modalInput = document.getElementById('modalInput');
function openModal(mode) {
  modalMode = mode;
  modalTitle.textContent = mode === 'web' ? T.addWeb : T.addTopic;
  modalInput.value = '';
  modal.classList.add('open');
  setTimeout(() => modalInput.focus(), 40);
}
document.getElementById('btnAddTopic').onclick = () => openModal('topic');
document.getElementById('btnAddWeb').onclick = () => openModal('web');
document.getElementById('modalCancel').onclick = () => modal.classList.remove('open');
document.getElementById('modalOk').onclick = () => {
  const val = modalInput.value.trim();
  modal.classList.remove('open');
  if (!val) return;
  if (modalMode === 'web') {
    const url = /^https?:\/\//i.test(val) ? val : 'https://' + val;
    const id = 'w-' + Date.now().toString(36);
    graph.nodes.push({ id, title: val.slice(0, 34).toUpperCase(), body: url, x: -viewX / viewScale, y: -viewY / viewScale, accent: 'cyan', kind: 'web', url });
    renderNodes(); scheduleSave();
  } else {
    showToast(T.expanding);
    postHost({ type: 'ask_topic', topic: val, x: -viewX / viewScale, y: -viewY / viewScale });
  }
};
modalInput.addEventListener('keydown', e => {
  if (e.key === 'Enter') document.getElementById('modalOk').click();
  else if (e.key === 'Escape') modal.classList.remove('open');
});

// ---- Custom Gesture Recorder & Per-App Shortcut Manager ----
const gestModal = document.getElementById('gestModal');
let gMode = 'record';
let capturedPoseVec = null;
let recCountdown = 0;
let recFrames = [];
let lastLiveLandmarks = null;

function setGestMode(mode) {
  gMode = mode;
  document.getElementById('gModeRecord').classList.toggle('on', mode === 'record');
  document.getElementById('gModeOverride').classList.toggle('on', mode === 'override');
  document.getElementById('gRecordSection').style.display = mode === 'record' ? 'block' : 'none';
  document.getElementById('gOverrideSection').style.display = mode === 'override' ? 'block' : 'none';
}
function renderCustomRuleList() {
  const host = document.getElementById('gRuleList');
  if (!customGestures.length) {
    host.innerHTML = `<div class="ruleMeta">${esc(T.noRules)}</div>`;
    return;
  }
  host.innerHTML = customGestures.map(r => {
    const tag = r.builtinGesture ? `[${esc(r.builtinGesture)}]` : '[custom pose]';
    return `<div class="ruleRow"><div><strong>${esc(r.name)}</strong> <span class="ruleMeta">${tag} · ${esc(r.targetApp)} → ${esc(r.action)}</span></div><button class="miniBtn del" data-rid="${esc(r.id)}">✕</button></div>`;
  }).join('');
  host.querySelectorAll('button[data-rid]').forEach(btn => {
    btn.onclick = () => {
      const id = btn.dataset.rid;
      customGestures = customGestures.filter(x => x.id !== id);
      postHost({ type: 'save_custom_gestures', rules: customGestures });
      renderCustomRuleList();
    };
  });
}
document.getElementById('btnGestures').onclick = () => {
  capturedPoseVec = null;
  recFrames = [];
  document.getElementById('gApp').value = currentForegroundExe || '*';
  renderCustomRuleList();
  gestModal.classList.add('open');
};
document.getElementById('gClose').onclick = () => gestModal.classList.remove('open');
document.getElementById('gModeRecord').onclick = () => setGestMode('record');
document.getElementById('gModeOverride').onclick = () => setGestMode('override');
document.getElementById('gUseActive').onclick = () => { document.getElementById('gApp').value = currentForegroundExe || '*'; };
document.getElementById('gActionPreset').onchange = e => {
  if (e.target.value !== 'custom') document.getElementById('gAction').value = e.target.value;
};
document.getElementById('gBtnCapture').onclick = () => {
  recFrames = [];
  capturedPoseVec = null;
  recCountdown = 3;
  const st = document.getElementById('gRecStatus');
  const tick = () => {
    if (recCountdown > 0) {
      st.textContent = T.recHold + recCountdown + '...';
      recCountdown--;
      setTimeout(tick, 650);
      return;
    }
    recFrames = [];
    const sample = () => {
      if (lastLiveLandmarks) recFrames.push(extractPoseVector(lastLiveLandmarks));
      if (recFrames.length < 14 && (sample.tries = (sample.tries || 0) + 1) < 34) {
        setTimeout(sample, 45);
        return;
      }
      if (recFrames.length < 4) { st.textContent = T.recFail; return; }
      const avg = new Array(25).fill(0);
      for (const v of recFrames) for (let i = 0; i < 25; i++) avg[i] += v[i];
      for (let i = 0; i < 25; i++) avg[i] = Math.round((avg[i] / recFrames.length) * 10000) / 10000;
      capturedPoseVec = avg;
      st.textContent = T.recDone;
    };
    sample();
  };
  tick();
};
document.getElementById('gSave').onclick = () => {
  const name = (document.getElementById('gName').value || '').trim();
  const action = (document.getElementById('gAction').value || '').trim();
  const targetApp = (document.getElementById('gApp').value || '*').trim().toLowerCase() || '*';
  if (!name || !action) { showToast(T.needPose); return; }
  if (gMode === 'record') {
    if (!capturedPoseVec || capturedPoseVec.length !== 25) { showToast(T.needPose); return; }
    customGestures.push({ id: 'cg-' + Date.now().toString(36), name, action, targetApp, builtinGesture: null, poseVector: capturedPoseVec });
  } else {
    const builtinGesture = document.getElementById('gBuiltinPick').value;
    customGestures.push({ id: 'cg-' + Date.now().toString(36), name, action, targetApp, builtinGesture, poseVector: null });
  }
  postHost({ type: 'save_custom_gestures', rules: customGestures });
  document.getElementById('gName').value = '';
  capturedPoseVec = null;
  renderCustomRuleList();
  showToast('✓ ' + name);
};

// ---- Host -> Spatial JS bridge ----
window.__jarvisSpatial = {
  applyExpansion(parentId, newNodes, newEdges) {
    const el = world.querySelector(`.node[data-id="${CSS.escape(parentId)}"]`);
    if (el) el.classList.remove('expanding');
    if (Array.isArray(newNodes)) graph.nodes.push(...newNodes);
    if (Array.isArray(newEdges)) graph.edges.push(...newEdges);
    renderNodes(); scheduleSave();
  },
  spawnTopicNodes(rootNode, childNodes, childEdges) {
    if (rootNode) graph.nodes.push(rootNode);
    if (Array.isArray(childNodes)) graph.nodes.push(...childNodes);
    if (Array.isArray(childEdges)) graph.edges.push(...childEdges);
    renderNodes(); scheduleSave();
  },
  setGraph(nextGraph) {
    if (nextGraph && Array.isArray(nextGraph.nodes)) { graph = nextGraph; renderNodes(); fitView(); }
  },
  setCompact(isCompact) {
    document.body.classList.toggle('compact', !!isCompact);
  },
  setConfig(cfg) {
    if (cfg && typeof cfg.osControlEnabled === 'boolean') osControlEnabled = cfg.osControlEnabled;
    if (cfg && typeof cfg.eyeTrackingEnabled === 'boolean') eyeTrackingEnabled = cfg.eyeTrackingEnabled;
    if (cfg && cfg.bindings) gestureBindings = cfg.bindings;
    if (cfg && Array.isArray(cfg.customGestures)) customGestures = cfg.customGestures;
    syncHudButtons();
  },
  setCustomGestures(rules) {
    if (Array.isArray(rules)) { customGestures = rules; renderCustomRuleList(); }
  },
  setActiveApp(exe) {
    currentForegroundExe = String(exe || '').trim().toLowerCase();
    miniApp.textContent = 'APP: ' + (currentForegroundExe || '*');
  },
  setVolumeFeedback(pct) {
    if (typeof pct !== 'number' || !Number.isFinite(pct)) return;
    lastVolumePct = Math.max(-1, Math.min(100, Math.round(pct)));
    miniVol.textContent = lastVolumePct < 0 ? 'VOL MUTED' : `VOL ${lastVolumePct}%`;
  },
  setCameraActive(on) {
    camWanted = !!on;
    if (!camWanted) {
      stopCameraStream();
      setStatus(T.camPaused);
    } else if (!camStream) {
      startCameraStream();
    }
  },
  notify(msg) { showToast(msg); }
};

function resizeHandCanvas() {
  handCanvas.width = window.innerWidth;
  handCanvas.height = window.innerHeight;
}
window.addEventListener('resize', resizeHandCanvas);
resizeHandCanvas();
syncHudButtons();
renderNodes();

// ---- MediaPipe Hand + Optional Face Attention Tracking + Air-Dial Volume ----
const HAND_CONNECTIONS = [[0,1],[1,2],[2,3],[3,4],[0,5],[5,6],[6,7],[7,8],[5,9],[9,10],[10,11],[11,12],[9,13],[13,14],[14,15],[15,16],[13,17],[17,18],[18,19],[19,20],[0,17]];
let handLandmarker = null, faceLandmarker = null;
let grabbedNodeId = null, pinchSmooth = null, lastTwoHandDist = null, pullApartCooldown = 0;
let macroKey = null, macroStartMs = 0, macroFired = false;
let lastWristX = null, lastWristT = 0, swipeCooldown = 0;
let lastPointY = null, scrollCooldown = 0, lastZoomSent = 0;
let lastFaceCheck = 0, wasLooking = true;

// Air-Dial ring buffer state
const airDialPts = [];
let dialAccumTheta = 0;
let dialEngagedUntil = 0;
let dialCenter = null;

// ---- Holographic Air-Guitar & Air-Synth Studio (Karplus-Strong + Web Audio Overdrive) ----
let musicMode = false;
let musicSound = 1; // 1=Acoustic, 2=Electric Clean, 3=Cyber Synth, 4=Sub Bass, 5=Heavy Metal
let audioOut = null, distCurve = null;
let holoStrings = []; // { id, x1, y1, x2, y2, freq, note, vib, phase, hue, lastHit }
let prevTips = new Map();
let previewString = null;
let draggingPeg = null; // { id, end: 1|2 }
let mouseStrumLast = null;
const SCALE_NOTES = [
  ['E2',82.41],['G2',98.00],['A2',110.00],['B2',123.47],['D3',146.83],
  ['E3',164.81],['G3',196.00],['A3',220.00],['B3',246.94],['D4',293.66],
  ['E4',329.63],['G4',392.00],['A4',440.00],['B4',493.88],['D5',587.33],['E5',659.25]
];
const SOUND_HUES = { 1:'#00E5FF', 2:'#38BDF8', 3:'#E879F9', 4:'#2CE59B', 5:'#FF4D6D' };

function ensureMusicAudio() {
  if (!audioOut) audioOut = new (window.AudioContext || window.webkitAudioContext)();
  if (audioOut.state === 'suspended') audioOut.resume().catch(() => {});
  if (!distCurve) {
    distCurve = new Float32Array(256);
    for (let i = 0; i < 256; i++) {
      const x = (i * 2) / 255 - 1;
      distCurve[i] = Math.tanh(x * 7.5);
    }
  }
  return audioOut;
}

function quantizeStringPitch(lenPx) {
  const norm = Math.max(0, Math.min(1, 1 - (lenPx - 110) / 560));
  const idx = Math.round(norm * (SCALE_NOTES.length - 1));
  return { note: SCALE_NOTES[idx][0], freq: SCALE_NOTES[idx][1] };
}

function synthesizeKarplusStrong(ctx, freq, decay, bright) {
  const sr = ctx.sampleRate;
  const n = Math.max(2, Math.round(sr / Math.max(45, freq)));
  const len = Math.floor(sr * 1.9);
  const buf = ctx.createBuffer(1, len, sr);
  const out = buf.getChannelData(0);
  const ring = new Float32Array(n);
  for (let i = 0; i < n; i++) ring[i] = (Math.random() * 2 - 1) * (bright ? 1.0 : 0.8);
  let pos = 0;
  const damp = bright ? 0.56 : 0.48;
  for (let i = 0; i < len; i++) {
    const next = (pos + 1) % n;
    const val = ring[pos];
    out[i] = val;
    ring[pos] = decay * ((1 - damp) * val + damp * ring[next]);
    pos = next;
  }
  return buf;
}

function playStringSound(freq, velocity = 0.8) {
  const ctx = ensureMusicAudio();
  const now = ctx.currentTime;
  const vel = Math.max(0.2, Math.min(1.0, velocity));
  const gain = ctx.createGain();
  gain.connect(ctx.destination);

  if (musicSound === 3) {
    const o1 = ctx.createOscillator(), o2 = ctx.createOscillator(), flt = ctx.createBiquadFilter();
    o1.type = 'sawtooth'; o2.type = 'sawtooth';
    o1.frequency.setValueAtTime(freq, now);
    o2.frequency.setValueAtTime(freq * 1.007, now);
    flt.type = 'lowpass';
    flt.frequency.setValueAtTime(freq * 6, now);
    flt.frequency.exponentialRampToValueAtTime(Math.max(180, freq * 1.5), now + 0.55);
    flt.Q.value = 6.5;
    gain.gain.setValueAtTime(0.001, now);
    gain.gain.linearRampToValueAtTime(0.22 * vel, now + 0.012);
    gain.gain.exponentialRampToValueAtTime(0.001, now + 0.72);
    o1.connect(flt); o2.connect(flt); flt.connect(gain);
    o1.start(now); o2.start(now); o1.stop(now + 0.75); o2.stop(now + 0.75);
    return;
  }
  if (musicSound === 4) {
    const o = ctx.createOscillator(), flt = ctx.createBiquadFilter();
    o.type = 'triangle';
    o.frequency.setValueAtTime(freq * 0.5, now);
    flt.type = 'lowpass'; flt.frequency.value = 420;
    gain.gain.setValueAtTime(0.36 * vel, now);
    gain.gain.exponentialRampToValueAtTime(0.001, now + 0.65);
    o.connect(flt); flt.connect(gain); o.start(now); o.stop(now + 0.68);
    return;
  }
  const bright = musicSound === 2 || musicSound === 5;
  const decay = musicSound === 5 ? 0.996 : 0.993;
  const src = ctx.createBufferSource();
  src.buffer = synthesizeKarplusStrong(ctx, freq, decay, bright);
  if (musicSound === 5) {
    const shaper = ctx.createWaveShaper();
    shaper.curve = distCurve;
    shaper.oversample = '2x';
    const cab = ctx.createBiquadFilter();
    cab.type = 'lowpass'; cab.frequency.value = 3400;
    const pre = ctx.createGain(); pre.gain.value = 2.6 * vel;
    gain.gain.setValueAtTime(0.24 * vel, now);
    gain.gain.exponentialRampToValueAtTime(0.001, now + 1.5);
    src.connect(pre); pre.connect(shaper); shaper.connect(cab); cab.connect(gain);
  } else {
    gain.gain.setValueAtTime((musicSound === 2 ? 0.30 : 0.34) * vel, now);
    gain.gain.exponentialRampToValueAtTime(0.001, now + 1.45);
    src.connect(gain);
  }
  src.start(now);
}

function spawnSixStringGuitar() {
  const W = window.innerWidth, H = window.innerHeight;
  const x1 = W * 0.14, x2 = W * 0.86;
  const top = H * 0.28, span = H * 0.48;
  const tuning = [['E4',329.63],['B3',246.94],['G3',196.00],['D3',146.83],['A2',110.00],['E2',82.41]];
  holoStrings = tuning.map((n, i) => ({
    id: 'str-' + i + '-' + Date.now().toString(36),
    x1, y1: top + (span * i) / 5,
    x2, y2: top + (span * i) / 5,
    note: n[0], freq: n[1], vib: 0, phase: 0, hue: SOUND_HUES[musicSound] || '#00E5FF', lastHit: 0
  }));
}

function segCross(ax, ay, bx, by, cx, cy, dx, dy) {
  const d = (bx - ax) * (dy - cy) - (by - ay) * (dx - cx);
  if (Math.abs(d) < 1e-4) return false;
  const u = ((cx - ax) * (dy - cy) - (cy - ay) * (dx - cx)) / d;
  const v = ((cx - ax) * (by - ay) - (cy - ay) * (bx - ax)) / d;
  return u >= 0 && u <= 1 && v >= 0 && v <= 1;
}

function setMusicSoundMode(n) {
  musicSound = Math.max(1, Math.min(5, n));
  document.querySelectorAll('#musicBar [data-snd]').forEach(b => b.classList.toggle('on', Number(b.dataset.snd) === musicSound));
  const col = SOUND_HUES[musicSound] || '#00E5FF';
  holoStrings.forEach(s => s.hue = col);
  showToast(['','Acoustic Guitar','Electric Clean','Cyber Synth','Sub Bass','Heavy Metal'][musicSound]);
}

function drawHoloStrings(nowMs) {
  if (!musicMode && !holoStrings.length) return;
  for (const s of holoStrings) {
    const mx = (s.x1 + s.x2) * 0.5, my = (s.y1 + s.y2) * 0.5;
    const dx = s.x2 - s.x1, dy = s.y2 - s.y1, len = Math.max(1, Math.hypot(dx, dy));
    const nx = -dy / len, ny = dx / len;
    const amp = s.vib * Math.sin(s.phase);
    if (s.vib > 0.2) { s.phase += 0.9; s.vib *= 0.92; } else { s.vib = 0; }
    hctx.save();
    hctx.strokeStyle = s.hue;
    hctx.lineWidth = s.vib > 2 ? 3.8 : 2.2;
    hctx.shadowColor = s.hue;
    hctx.shadowBlur = s.vib > 2 ? 22 : 10;
    hctx.beginPath();
    hctx.moveTo(s.x1, s.y1);
    hctx.quadraticCurveTo(mx + nx * amp, my + ny * amp, s.x2, s.y2);
    hctx.stroke();
    hctx.fillStyle = '#FFFFFF';
    hctx.beginPath(); hctx.arc(s.x1, s.y1, 5.5, 0, Math.PI * 2); hctx.arc(s.x2, s.y2, 5.5, 0, Math.PI * 2); hctx.fill();
    hctx.font = 'bold 10px Consolas, monospace';
    hctx.fillStyle = '#E8F7FF';
    hctx.fillText(s.note, s.x1 - 24, s.y1 + 4);
    hctx.restore();
  }
  if (previewString) {
    hctx.save();
    hctx.strokeStyle = SOUND_HUES[musicSound] || '#00E5FF';
    hctx.setLineDash([6, 6]);
    hctx.lineWidth = 2.5;
    hctx.beginPath();
    hctx.moveTo(previewString.x1, previewString.y1);
    hctx.lineTo(previewString.x2, previewString.y2);
    hctx.stroke();
    hctx.fillStyle = '#FFD166';
    hctx.font = 'bold 11px Consolas, monospace';
    hctx.fillText(previewString.note, (previewString.x1 + previewString.x2) * 0.5, (previewString.y1 + previewString.y2) * 0.5 - 10);
    hctx.restore();
  }
  if (musicMode) requestAnimationFrame(t => drawMusicFrame(t));
}
let musicRafId = 0;
function drawMusicFrame(nowMs) {
  if (!musicMode) { musicRafId = 0; return; }
  if (!camStream || !handLandmarker) {
    hctx.clearRect(0, 0, handCanvas.width, handCanvas.height);
  }
  for (const s of holoStrings) {
    if (s.vib > 0.2 || !camStream || !handLandmarker) { /* rendered below */ }
  }
  // Only self-loop when webcam vision loop is idle so frames never double-clear.
  if (!visionLoopRunning) {
    hctx.clearRect(0, 0, handCanvas.width, handCanvas.height);
    for (const s of holoStrings) {
      const mx = (s.x1 + s.x2) * 0.5, my = (s.y1 + s.y2) * 0.5;
      const dx = s.x2 - s.x1, dy = s.y2 - s.y1, len = Math.max(1, Math.hypot(dx, dy));
      const nx = -dy / len, ny = dx / len;
      const amp = s.vib * Math.sin(s.phase);
      if (s.vib > 0.2) { s.phase += 0.85; s.vib *= 0.92; } else s.vib = 0;
      hctx.save();
      hctx.strokeStyle = s.hue; hctx.lineWidth = s.vib > 2 ? 3.8 : 2.2;
      hctx.shadowColor = s.hue; hctx.shadowBlur = s.vib > 2 ? 22 : 10;
      hctx.beginPath(); hctx.moveTo(s.x1, s.y1); hctx.quadraticCurveTo(mx + nx * amp, my + ny * amp, s.x2, s.y2); hctx.stroke();
      hctx.fillStyle = '#FFF';
      hctx.beginPath(); hctx.arc(s.x1, s.y1, 5.5, 0, Math.PI * 2); hctx.arc(s.x2, s.y2, 5.5, 0, Math.PI * 2); hctx.fill();
      hctx.fillStyle = '#E8F7FF'; hctx.font = 'bold 10px Consolas, monospace'; hctx.fillText(s.note, s.x1 - 24, s.y1 + 4);
      hctx.restore();
    }
    musicRafId = requestAnimationFrame(drawMusicFrame);
  } else {
    musicRafId = 0;
  }
}

document.getElementById('btnMusicMode').onclick = () => {
  musicMode = !musicMode;
  document.body.classList.toggle('music-on', musicMode);
  document.getElementById('musicBar').classList.toggle('open', musicMode);
  document.getElementById('btnMusicMode').classList.toggle('on', musicMode);
  if (musicMode) {
    ensureMusicAudio();
    if (!holoStrings.length) spawnSixStringGuitar();
    if (!visionLoopRunning && !musicRafId) musicRafId = requestAnimationFrame(drawMusicFrame);
  } else {
    previewString = null;
    hctx.clearRect(0, 0, handCanvas.width, handCanvas.height);
  }
};
document.querySelectorAll('#musicBar [data-snd]').forEach(btn => {
  btn.onclick = () => setMusicSoundMode(Number(btn.dataset.snd));
});
document.getElementById('btnSpawnGuitar').onclick = () => { ensureMusicAudio(); spawnSixStringGuitar(); };
document.getElementById('btnClearStrings').onclick = () => { holoStrings = []; };
window.addEventListener('keydown', e => {
  if (musicMode && e.key >= '1' && e.key <= '5') setMusicSoundMode(Number(e.key));
});
handCanvas.addEventListener('pointerdown', e => {
  if (!musicMode) return;
  for (const s of holoStrings) {
    if (Math.hypot(e.clientX - s.x1, e.clientY - s.y1) < 16) { draggingPeg = { id: s.id, end: 1 }; return; }
    if (Math.hypot(e.clientX - s.x2, e.clientY - s.y2) < 16) { draggingPeg = { id: s.id, end: 2 }; return; }
  }
  mouseStrumLast = { x: e.clientX, y: e.clientY };
});
handCanvas.addEventListener('pointermove', e => {
  if (!musicMode) return;
  if (draggingPeg) {
    const s = holoStrings.find(x => x.id === draggingPeg.id);
    if (s) {
      if (draggingPeg.end === 1) { s.x1 = e.clientX; s.y1 = e.clientY; } else { s.x2 = e.clientX; s.y2 = e.clientY; }
      const q = quantizeStringPitch(Math.hypot(s.x2 - s.x1, s.y2 - s.y1));
      s.note = q.note; s.freq = q.freq;
      trashEl.classList.toggle('hot', isOverTrash(e.clientX, e.clientY));
    }
    return;
  }
  if (!mouseStrumLast) return;
  const now = performance.now();
  for (const s of holoStrings) {
    if (now - s.lastHit > 110 && segCross(mouseStrumLast.x, mouseStrumLast.y, e.clientX, e.clientY, s.x1, s.y1, s.x2, s.y2)) {
      s.lastHit = now; s.vib = 24; s.phase = 0;
      playStringSound(s.freq, 0.85);
    }
  }
  mouseStrumLast = { x: e.clientX, y: e.clientY };
});
window.addEventListener('pointerup', e => {
  if (draggingPeg) {
    if (isOverTrash(e.clientX, e.clientY)) holoStrings = holoStrings.filter(x => x.id !== draggingPeg.id);
    trashEl.classList.remove('hot');
    draggingPeg = null;
  }
  mouseStrumLast = null;
});

function dist2(a, b) { return Math.hypot(a.x - b.x, a.y - b.y); }
function dist3(a, b) { return Math.hypot(a.x - b.x, a.y - b.y, (a.z || 0) - (b.z || 0)); }

// Scale- & translation-invariant 25-float hand pose vector for custom gesture matching.
function extractPoseVector(lm) {
  const s = Math.max(0.02, dist3(lm[0], lm[9]));
  const tips = [4, 8, 12, 16, 20];
  const mcps = [2, 5, 9, 13, 17];
  const pc = {
    x: (lm[0].x + lm[5].x + lm[9].x + lm[13].x + lm[17].x) / 5,
    y: (lm[0].y + lm[5].y + lm[9].y + lm[13].y + lm[17].y) / 5,
    z: ((lm[0].z || 0) + (lm[5].z || 0) + (lm[9].z || 0) + (lm[13].z || 0) + (lm[17].z || 0)) / 5,
  };
  const v = [];
  for (const t of tips) v.push(dist3(lm[t], lm[0]) / s);
  for (const t of tips) v.push(dist3(lm[t], pc) / s);
  for (let i = 0; i < 5; i++) v.push(dist3(lm[tips[i]], lm[0]) / Math.max(0.02, dist3(lm[mcps[i]], lm[0])));
  v.push(dist3(lm[4], lm[8]) / s, dist3(lm[8], lm[12]) / s, dist3(lm[12], lm[16]) / s, dist3(lm[16], lm[20]) / s, dist3(lm[4], lm[20]) / s);
  for (const t of tips) v.push((lm[t].y - lm[0].y) / s);
  return v;
}

function matchCustomPose(lm) {
  if (!customGestures.length) return null;
  const live = extractPoseVector(lm);
  let best = null, bestScore = 0.23, bestSpecific = false;
  for (const r of customGestures) {
    if (!Array.isArray(r.poseVector) || r.poseVector.length !== 25) continue;
    const isWild = !r.targetApp || r.targetApp === '*';
    const isExact = !isWild && currentForegroundExe && r.targetApp === currentForegroundExe;
    if (!isWild && !isExact) continue;
    let sumSq = 0;
    for (let i = 0; i < 25; i++) { const d = live[i] - r.poseVector[i]; sumSq += d * d; }
    const rms = Math.sqrt(sumSq / 25);
    if (rms < bestScore || (isExact && !bestSpecific && rms < 0.26)) {
      bestScore = rms;
      best = r;
      bestSpecific = isExact;
    }
  }
  return best;
}

function resolveBuiltinOverride(posture) {
  if (!posture || !customGestures.length) return null;
  if (currentForegroundExe) {
    const exact = customGestures.find(r => r.builtinGesture === posture && r.targetApp === currentForegroundExe);
    if (exact) return exact;
  }
  return customGestures.find(r => r.builtinGesture === posture && (!r.targetApp || r.targetApp === '*')) || null;
}

function classifyPosture(lm) {
  const up = (tip, pip) => lm[tip].y < lm[pip].y - 0.02;
  const idx = up(8, 6), mid = up(12, 10), ring = up(16, 14), pnk = up(20, 18);
  const thumbUp = lm[4].y < lm[3].y - 0.03 && lm[4].y < lm[5].y - 0.03;
  const thumbDown = lm[4].y > lm[3].y + 0.03 && lm[4].y > lm[5].y + 0.03;
  const thumbOut = Math.abs(lm[4].x - lm[2].x) > 0.06;
  const okPinch = dist2(lm[4], lm[8]) < 0.055;

  if (okPinch && mid && ring && pnk) return 'ok_sign';
  if (thumbUp && !idx && !mid && !ring && !pnk) return 'thumbs_up';
  if (thumbDown && !idx && !mid && !ring && !pnk) return 'thumbs_down';
  if (idx && pnk && !mid && !ring) return 'rock_on';
  if (thumbOut && pnk && !idx && !mid && !ring) return 'shaka_call';
  if (idx && mid && !ring && !pnk) return 'victory_peace';
  if (idx && mid && ring && pnk) return 'open_palm';
  if (!idx && !mid && !ring && !pnk && !thumbUp && !thumbDown) return 'fist';
  if (idx && !mid && !ring && !pnk) return 'point_up';
  return null;
}

function drawSkeleton(lm, col) {
  const W = handCanvas.width, H = handCanvas.height;
  hctx.strokeStyle = col;
  hctx.lineWidth = 2;
  hctx.shadowColor = col;
  hctx.shadowBlur = 10;
  hctx.beginPath();
  for (const [a, b] of HAND_CONNECTIONS) {
    hctx.moveTo((1 - lm[a].x) * W, lm[a].y * H);
    hctx.lineTo((1 - lm[b].x) * W, lm[b].y * H);
  }
  hctx.stroke();
  hctx.fillStyle = '#FFFFFF';
  for (const p of lm) {
    hctx.beginPath();
    hctx.arc((1 - p.x) * W, p.y * H, 2.8, 0, Math.PI * 2);
    hctx.fill();
  }
  hctx.shadowBlur = 0;
}

function drawAirDialRing(cx, cy, rPx, volPct, deltaSign) {
  hctx.save();
  hctx.strokeStyle = 'rgba(0,229,255,0.28)';
  hctx.lineWidth = 4;
  hctx.beginPath();
  hctx.arc(cx, cy, rPx, 0, Math.PI * 2);
  hctx.stroke();

  const pct = volPct !== null && volPct >= 0 ? volPct / 100 : 0.5;
  hctx.strokeStyle = deltaSign > 0 ? '#2CE59B' : '#FFD166';
  hctx.lineWidth = 5;
  hctx.shadowColor = hctx.strokeStyle;
  hctx.shadowBlur = 14;
  hctx.beginPath();
  hctx.arc(cx, cy, rPx, -Math.PI * 0.5, -Math.PI * 0.5 + pct * Math.PI * 2);
  hctx.stroke();

  hctx.fillStyle = '#E8F7FF';
  hctx.font = 'bold 12px Consolas, monospace';
  hctx.textAlign = 'center';
  hctx.textBaseline = 'middle';
  const label = volPct === null ? 'AIR-DIAL' : volPct < 0 ? 'MUTED' : `VOL ${volPct}%`;
  hctx.fillText(label, cx, cy);
  hctx.restore();
}

function hitNodeAt(sx, sy) {
  const wpt = screenToWorld(sx, sy);
  for (let i = graph.nodes.length - 1; i >= 0; i--) {
    const n = graph.nodes[i];
    if (Math.abs(wpt.x - n.x) <= 126 && Math.abs(wpt.y - n.y) <= 78) return n;
  }
  return null;
}

function processAirDial(lm, nowMs, W, H) {
  // Normalized mirrored screen coordinates (Y increases downward => CW spin has positive atan2 delta).
  const pt = { x: 1 - lm[8].x, y: lm[8].y, t: nowMs };
  airDialPts.push(pt);
  while (airDialPts.length > 26 || (airDialPts.length > 0 && nowMs - airDialPts[0].t > 1200))
    airDialPts.shift();
  if (airDialPts.length < 9) return false;

  let minX = 1, maxX = 0, minY = 1, maxY = 0, cx = 0, cy = 0;
  for (const p of airDialPts) {
    if (p.x < minX) minX = p.x; if (p.x > maxX) maxX = p.x;
    if (p.y < minY) minY = p.y; if (p.y > maxY) maxY = p.y;
    cx += p.x; cy += p.y;
  }
  cx /= airDialPts.length; cy /= airDialPts.length;
  const xSpan = maxX - minX, ySpan = maxY - minY;
  let rSum = 0;
  for (const p of airDialPts) rSum += Math.hypot(p.x - cx, p.y - cy);
  const rMean = rSum / airDialPts.length;

  // Straight vertical swipe => scroll, not Air-Dial.
  if (xSpan < 0.042 || ySpan < 0.042 || rMean < 0.030 || ySpan > xSpan * 2.15) {
    dialAccumTheta *= 0.8;
    return nowMs < dialEngagedUntil;
  }

  const prev = airDialPts[airDialPts.length - 2];
  let dTheta = Math.atan2(pt.y - cy, pt.x - cx) - Math.atan2(prev.y - cy, prev.x - cx);
  if (dTheta > Math.PI) dTheta -= Math.PI * 2;
  if (dTheta < -Math.PI) dTheta += Math.PI * 2;
  dialAccumTheta += dTheta;
  dialCenter = { x: cx * W, y: cy * H, r: Math.max(38, Math.min(82, rMean * Math.min(W, H))) };

  if (Math.abs(dialAccumTheta) >= 0.52) {
    dialEngagedUntil = nowMs + 600;
    const step = dialAccumTheta > 0 ? 1 : -1;
    if (Math.abs(dialAccumTheta) >= 0.58) {
      dialAccumTheta -= step * 0.58;
      if (osControlEnabled) postHost({ type: 'os_volume', delta: step * 3 });
    }
    drawAirDialRing(dialCenter.x, dialCenter.y, dialCenter.r, lastVolumePct, step);
    miniPose.textContent = step > 0 ? 'AIR-DIAL +VOL' : 'AIR-DIAL -VOL';
    return true;
  }
  return nowMs < dialEngagedUntil;
}

function processHands(results, nowMs) {
  const W = handCanvas.width, H = handCanvas.height;
  hctx.clearRect(0, 0, W, H);
  const hands = results && results.landmarks ? results.landmarks : [];
  const compact = document.body.classList.contains('compact');
  hands.forEach((lm, idx) => drawSkeleton(lm, idx === 0 ? ACCENT_HEX : '#FFD166'));
  if (hands.length === 0) {
    lastLiveLandmarks = null;
    grabbedNodeId = null; pinchSmooth = null; lastTwoHandDist = null; macroKey = null; macroFired = false; lastPointY = null;
    airDialPts.length = 0; dialAccumTheta = 0;
    miniPose.textContent = 'Ready';
    trashEl.classList.remove('hot');
    return;
  }

  lastLiveLandmarks = hands[0];

  // Music Mode: two-hand pinch-stretch spawns a string; fingertip crossings strum; trash clears.
  if (musicMode && !compact) {
    if (hands.length >= 2) {
      const h0 = hands[0], h1 = hands[1];
      const p0 = { x: (1 - h0[8].x) * W, y: h0[8].y * H };
      const p1 = { x: (1 - h1[8].x) * W, y: h1[8].y * H };
      if (dist2(h0[4], h0[8]) < 0.06 && dist2(h1[4], h1[8]) < 0.06) {
        const len = Math.hypot(p1.x - p0.x, p1.y - p0.y);
        const q = quantizeStringPitch(len);
        previewString = { x1: p0.x, y1: p0.y, x2: p1.x, y2: p1.y, note: q.note, freq: q.freq };
      } else if (previewString) {
        if (Math.hypot(previewString.x2 - previewString.x1, previewString.y2 - previewString.y1) > 90) {
          holoStrings.push({ id: 'str-' + Date.now().toString(36), ...previewString, vib: 14, phase: 0, hue: SOUND_HUES[musicSound] || '#00E5FF', lastHit: 0 });
        }
        previewString = null;
      }
    }
    const fingerTips = [8, 12, 16, 20];
    hands.forEach((lm, hi) => {
      for (const fi of fingerTips) {
        const key = hi + ':' + fi;
        const cur = { x: (1 - lm[fi].x) * W, y: lm[fi].y * H };
        const prev = prevTips.get(key);
        if (prev) {
          const speed = Math.hypot(cur.x - prev.x, cur.y - prev.y);
          if (speed > 4) {
            for (const s of holoStrings) {
              if (nowMs - s.lastHit > 110 && segCross(prev.x, prev.y, cur.x, cur.y, s.x1, s.y1, s.x2, s.y2)) {
                s.lastHit = nowMs; s.vib = Math.min(30, 12 + speed * 0.55); s.phase = 0;
                playStringSound(s.freq, Math.min(1, speed / 34));
              }
            }
          }
        }
        prevTips.set(key, cur);
      }
    });
    for (const s of holoStrings) {
      const mx = (s.x1 + s.x2) * 0.5, my = (s.y1 + s.y2) * 0.5;
      const dx = s.x2 - s.x1, dy = s.y2 - s.y1, len = Math.max(1, Math.hypot(dx, dy));
      const nx = -dy / len, ny = dx / len;
      const amp = s.vib * Math.sin(s.phase);
      if (s.vib > 0.2) { s.phase += 0.85; s.vib *= 0.92; } else s.vib = 0;
      hctx.save();
      hctx.strokeStyle = s.hue; hctx.lineWidth = s.vib > 2 ? 3.8 : 2.2;
      hctx.shadowColor = s.hue; hctx.shadowBlur = s.vib > 2 ? 22 : 10;
      hctx.beginPath(); hctx.moveTo(s.x1, s.y1); hctx.quadraticCurveTo(mx + nx * amp, my + ny * amp, s.x2, s.y2); hctx.stroke();
      hctx.fillStyle = '#FFF';
      hctx.beginPath(); hctx.arc(s.x1, s.y1, 5.5, 0, Math.PI * 2); hctx.arc(s.x2, s.y2, 5.5, 0, Math.PI * 2); hctx.fill();
      hctx.fillStyle = '#E8F7FF'; hctx.font = 'bold 10px Consolas, monospace'; hctx.fillText(s.note, s.x1 - 24, s.y1 + 4);
      hctx.restore();
    }
    if (previewString) {
      hctx.save(); hctx.strokeStyle = SOUND_HUES[musicSound] || '#00E5FF'; hctx.setLineDash([6, 6]); hctx.lineWidth = 2.5;
      hctx.beginPath(); hctx.moveTo(previewString.x1, previewString.y1); hctx.lineTo(previewString.x2, previewString.y2); hctx.stroke();
      hctx.fillStyle = '#FFD166'; hctx.font = 'bold 11px Consolas, monospace';
      hctx.fillText(previewString.note, (previewString.x1 + previewString.x2) * 0.5, (previewString.y1 + previewString.y2) * 0.5 - 10);
      hctx.restore();
    }
    return;
  }

  // Two-hand pull-apart (expand node or zoom canvas / OS zoom)
  if (hands.length >= 2) {
    const h0 = hands[0], h1 = hands[1];
    const p0 = { x: (1 - h0[8].x) * W, y: h0[8].y * H };
    const p1 = { x: (1 - h1[8].x) * W, y: h1[8].y * H };
    const d = Math.hypot(p0.x - p1.x, p0.y - p1.y);
    const pinch0 = dist2(h0[4], h0[8]) < 0.058;
    const pinch1 = dist2(h1[4], h1[8]) < 0.058;
    if (pinch0 && pinch1) {
      if (lastTwoHandDist !== null) {
        const delta = d - lastTwoHandDist;
        if (compact && osControlEnabled && nowMs - lastZoomSent > 140 && Math.abs(delta) > 14) {
          postHost({ type: 'os_zoom', delta: delta > 0 ? 1 : -1 });
          lastZoomSent = nowMs;
          miniPose.textContent = delta > 0 ? 'ZOOM IN' : 'ZOOM OUT';
        } else if (!compact) {
          const midX = (p0.x + p1.x) * 0.5, midY = (p0.y + p1.y) * 0.5;
          const target = hitNodeAt(midX, midY);
          if (target && delta > 34 && nowMs > pullApartCooldown) {
            pullApartCooldown = nowMs + 2200;
            triggerExpand(target);
          } else if (Math.abs(delta) > 4) {
            viewScale = Math.max(0.35, Math.min(2.4, viewScale * (1 + delta / 520)));
            applyTransform();
          }
        }
      }
      lastTwoHandDist = d;
      return;
    }
  }
  lastTwoHandDist = null;

  const lm = hands[0];
  const tipX = (1 - lm[8].x) * W, tipY = lm[8].y * H;
  const pinch = dist2(lm[4], lm[8]) < 0.055;
  const posture = classifyPosture(lm);
  const customHit = matchCustomPose(lm);
  const wx = (1 - lm[0].x) * W;

  if (customHit) miniPose.textContent = customHit.name;
  else if (posture) miniPose.textContent = posture.replace('_', ' ');

  // Horizontal wrist swipe navigation
  if (lastWristX !== null && nowMs > swipeCooldown) {
    const dt = Math.max(16, nowMs - lastWristT);
    const vx = (wx - lastWristX) / dt;
    if (Math.abs(vx) > 1.35 && (posture === 'open_palm' || posture === 'victory_peace')) {
      swipeCooldown = nowMs + 750;
      const dir = vx > 0 ? 'right' : 'left';
      if (compact && osControlEnabled) postHost({ type: 'os_swipe', dir });
      else if (!compact) { viewX += vx > 0 ? 220 : -220; applyTransform(); }
    }
  }
  lastWristX = wx; lastWristT = nowMs;

  // Air-Dial Volume (CW = +, CCW = -) OR OS point-up vertical scroll
  if (posture === 'point_up' && !pinch) {
    const dialActive = processAirDial(lm, nowMs, W, H);
    if (!dialActive && osControlEnabled && (compact || !hitNodeAt(tipX, tipY))) {
      if (lastPointY !== null && nowMs - scrollCooldown > 65) {
        const dy = tipY - lastPointY;
        if (Math.abs(dy) > 7) {
          postHost({ type: 'os_scroll', lines: Math.max(-6, Math.min(6, Math.round(-dy / 8))) });
          scrollCooldown = nowMs;
        }
      }
      lastPointY = tipY;
    } else {
      lastPointY = null;
    }
    macroKey = null; macroFired = false;
    return;
  } else {
    airDialPts.length = 0; dialAccumTheta = 0; lastPointY = null;
  }

  // Pinch-drag cards inside Spatial Lab
  if (!compact && pinch && posture !== 'ok_sign') {
    pinchSmooth = pinchSmooth ? { x: pinchSmooth.x * 0.55 + tipX * 0.45, y: pinchSmooth.y * 0.55 + tipY * 0.45 } : { x: tipX, y: tipY };
    hctx.strokeStyle = '#FFD166';
    hctx.lineWidth = 2.5;
    hctx.beginPath(); hctx.arc(pinchSmooth.x, pinchSmooth.y, 14, 0, Math.PI * 2); hctx.stroke();

    if (!grabbedNodeId) {
      const hit = hitNodeAt(pinchSmooth.x, pinchSmooth.y);
      if (hit) grabbedNodeId = hit.id;
    }
    if (grabbedNodeId) {
      const n = graph.nodes.find(x => x.id === grabbedNodeId);
      if (n) {
        const wpt = screenToWorld(pinchSmooth.x, pinchSmooth.y);
        n.x = Math.round(wpt.x * 10) / 10; n.y = Math.round(wpt.y * 10) / 10;
        const el = world.querySelector(`.node[data-id="${CSS.escape(n.id)}"]`);
        if (el) { el.style.left = `${n.x}px`; el.style.top = `${n.y}px`; el.classList.add('active'); }
        renderEdges();
        trashEl.classList.toggle('hot', isOverTrash(pinchSmooth.x, pinchSmooth.y));
      }
    }
    macroKey = null; macroFired = false;
    return;
  } else if (grabbedNodeId) {
    const dropped = pinchSmooth && isOverTrash(pinchSmooth.x, pinchSmooth.y);
    const gid = grabbedNodeId;
    grabbedNodeId = null;
    trashEl.classList.remove('hot');
    if (dropped) deleteNode(gid); else { renderNodes(); scheduleSave(); }
    pinchSmooth = null;
  }

  // Charge ring (550 ms) for custom recorded poses OR built-in postures (with per-app overrides).
  const activeKey = customHit ? 'custom:' + customHit.id
    : (posture && (resolveBuiltinOverride(posture) || (gestureBindings[posture] && gestureBindings[posture] !== 'off')))
      ? 'builtin:' + posture
      : null;

  if (activeKey && !gestModal.classList.contains('open')) {
    if (macroKey !== activeKey) { macroKey = activeKey; macroStartMs = nowMs; macroFired = false; }
    const progress = Math.min(1, (nowMs - macroStartMs) / 550);
    hctx.strokeStyle = progress >= 1 ? '#2CE59B' : (customHit ? '#E879F9' : ACCENT_HEX);
    hctx.lineWidth = 4;
    hctx.beginPath();
    hctx.arc(wx, tipY, 26, -Math.PI * 0.5, -Math.PI * 0.5 + progress * Math.PI * 2);
    hctx.stroke();
    if (progress >= 1 && !macroFired) {
      macroFired = true;
      if (customHit) {
        showToast(T.macroPrefix + customHit.name);
        postHost({ type: 'custom_gesture_macro', id: customHit.id, action: customHit.action, name: customHit.name });
      } else {
        const ov = resolveBuiltinOverride(posture);
        if (ov) {
          showToast(T.macroPrefix + ov.name);
          postHost({ type: 'custom_gesture_macro', id: ov.id, action: ov.action, name: ov.name });
        } else {
          showToast(T.macroPrefix + posture);
          postHost({ type: 'gesture_macro', gesture: posture });
        }
      }
    }
  } else {
    macroKey = null; macroFired = false;
  }
}

function stopCameraStream() {
  if (camStream) {
    try { camStream.getTracks().forEach(tr => tr.stop()); } catch {}
    camStream = null;
  }
  camVideo.srcObject = null;
  hctx.clearRect(0, 0, handCanvas.width, handCanvas.height);
}

async function startCameraStream() {
  if (!camWanted || !navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) {
    setStatus(T.mouseMode);
    return false;
  }
  try {
    camStream = await navigator.mediaDevices.getUserMedia({ video: { width: { ideal: 640 }, height: { ideal: 480 }, facingMode: 'user' } });
    if (!camWanted) { stopCameraStream(); return false; }
    camVideo.srcObject = camStream;
    await camVideo.play();
    if (handLandmarker) {
      setStatus(T.handReady);
      startVisionLoop();
    }
    return true;
  } catch {
    setStatus(T.mouseMode);
    return false;
  }
}

let lastVidTime = -1;
function startVisionLoop() {
  if (visionLoopRunning || !handLandmarker) return;
  visionLoopRunning = true;
  const loop = () => {
    if (!camWanted || !camStream) { visionLoopRunning = false; return; }
    const nowMs = performance.now();
    if (camVideo.readyState >= 2 && camVideo.currentTime !== lastVidTime) {
      lastVidTime = camVideo.currentTime;
      try {
        const hr = handLandmarker.detectForVideo(camVideo, nowMs);
        processHands(hr, nowMs);
      } catch {}
      if (eyeTrackingEnabled && faceLandmarker && nowMs - lastFaceCheck > 260) {
        lastFaceCheck = nowMs;
        try {
          const fr = faceLandmarker.detectForVideo(camVideo, nowMs);
          const hasFace = fr && fr.faceLandmarks && fr.faceLandmarks.length > 0;
          let looking = false;
          if (hasFace) {
            const fl = fr.faceLandmarks[0];
            const nose = fl[1], lEar = fl[234], rEar = fl[454];
            const yawRatio = Math.abs((nose.x - lEar.x) / Math.max(0.01, rEar.x - lEar.x) - 0.5);
            looking = yawRatio < 0.28;
          }
          if (looking !== wasLooking) {
            wasLooking = looking;
            postHost({ type: 'attention_state', looking });
            showToast(looking ? T.lookingBack : T.lookingAway);
          }
        } catch {}
      }
    }
    requestAnimationFrame(loop);
  };
  requestAnimationFrame(loop);
}

async function bootVision() {
  if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) {
    setStatus(T.mouseMode);
    return;
  }
  setStatus(T.loadingMp);
  const ok = await startCameraStream();
  if (!ok) return;
  try {
    const vision = await import('https://cdn.jsdelivr.net/npm/@mediapipe/tasks-vision@0.10.18/vision_bundle.mjs');
    const fileset = await vision.FilesetResolver.forVisionTasks('https://cdn.jsdelivr.net/npm/@mediapipe/tasks-vision@0.10.18/wasm');
    handLandmarker = await vision.HandLandmarker.createFromOptions(fileset, {
      baseOptions: { modelAssetPath: 'https://storage.googleapis.com/mediapipe-models/hand_landmarker/hand_landmarker/float16/1/hand_landmarker.task' },
      runningMode: 'VIDEO',
      numHands: 2,
      minHandDetectionConfidence: 0.55,
      minHandPresenceConfidence: 0.5,
      minTrackingConfidence: 0.5,
    });
    if (eyeTrackingEnabled) {
      try {
        faceLandmarker = await vision.FaceLandmarker.createFromOptions(fileset, {
          baseOptions: { modelAssetPath: 'https://storage.googleapis.com/mediapipe-models/face_landmarker/face_landmarker/float16/1/face_landmarker.task' },
          runningMode: 'VIDEO',
          numFaces: 1,
        });
      } catch {}
    }
    setStatus(T.handReady);
    startVisionLoop();
  } catch {
    setStatus(T.mouseMode);
  }
}
bootVision();
</script>
</body>
</html>
""");
        return sb.ToString();
    }
}
