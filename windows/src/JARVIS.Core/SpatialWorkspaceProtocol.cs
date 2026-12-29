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
/// Pure protocol, prompt builder, JSON/bullet parser, and self-contained HTML5/MediaPipe HUD generator
/// for the Stark Spatial Lab (dual 21-point hand tracking, floating Obsidian-style liquid-glass mind maps,
/// interactive SVG charts, pull-apart AI expansion, vortex trash, posture macros, OS scroll/zoom, and eye tracking).
/// </summary>
public static class SpatialWorkspaceProtocol
{
    public const string GestureThumbsUp = "thumbs_up";
    public const string GestureVictoryPeace = "victory_peace";
    public const string GestureOpenPalm = "open_palm";
    public const string GestureFist = "fist";

    public static readonly IReadOnlyList<string> SupportedGestures = new[]
    {
        GestureThumbsUp,
        GestureVictoryPeace,
        GestureOpenPalm,
        GestureFist,
    };

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static Dictionary<string, string> DefaultGestureBindings() => new(StringComparer.OrdinalIgnoreCase)
    {
        [GestureThumbsUp] = AcousticActions.ToggleMic,
        [GestureVictoryPeace] = AcousticActions.ToggleMuteOthers,
        [GestureOpenPalm] = AcousticActions.MediaPlayPause,
        [GestureFist] = AcousticActions.Snip,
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

    public static SpatialGraph DefaultStarterGraph(string uiLang)
    {
        var uk = string.Equals(uiLang, "uk", StringComparison.OrdinalIgnoreCase);
        var nodes = new List<SpatialNode>
        {
            new(
                "root-core",
                uk ? "J.A.R.V.I.S // ПРОСТОРОВЕ ЯДРО" : "J.A.R.V.I.S // SPATIAL CORE",
                uk
                    ? "Щипок — перетягнути картку.\nДві руки в сторони — розкрити тему через AI.\nКинути вниз у вир — видалити."
                    : "Pinch to grab & drag cards.\nPull apart with two hands to AI-expand.\nDrop into bottom vortex to delete.",
                0,
                0,
                "cyan",
                "core"),
            new(
                "node-gestures",
                uk ? "КЕРУВАННЯ ЖЕСТАМИ" : "GESTURE CONTROLS",
                uk
                    ? "Утримуйте позу 0.55с для макросу:\n👍 Мікрофон · ✌ Тиша\n✋ Пауза · ✊ Знімок"
                    : "Hold posture 0.55s to trigger:\n👍 Mic · ✌ Mute Others\n✋ Play/Pause · ✊ Snip",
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
                    new SpatialChartPoint(uk ? "Жести" : "Hands", 88),
                    new SpatialChartPoint("MCP", 94),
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
        string graphJson)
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
        // Neutralize </script> inside embedded JSON payloads.
        safeBindings = safeBindings.Replace("</", "<\\/", StringComparison.OrdinalIgnoreCase);
        safeGraph = safeGraph.Replace("</", "<\\/", StringComparison.OrdinalIgnoreCase);

        var sb = new StringBuilder(22_000);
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
  #hudTop{position:fixed;top:12px;left:12px;right:12px;display:flex;align-items:center;gap:8px;flex-wrap:wrap;padding:8px 12px;border-radius:14px;background:rgba(6,15,28,0.8);backdrop-filter:blur(18px);border:1px solid var(--line);z-index:20}
  .brand{font-family:var(--mono);font-size:12px;font-weight:700;color:var(--accent);letter-spacing:.12em;margin-right:4px;white-space:nowrap}
  .hudBtn{background:rgba(12,30,52,0.75);color:var(--ink);border:1px solid rgba(var(--accent-rgb),0.3);border-radius:9px;padding:5px 10px;font-family:var(--mono);font-size:10.5px;cursor:pointer;white-space:nowrap}
  .hudBtn:hover{border-color:var(--accent);background:rgba(var(--accent-rgb),0.18)}
  .hudBtn.on{border-color:var(--emerald);color:var(--emerald);background:rgba(44,229,155,0.14)}
  .hudBtn.warn{border-color:var(--gold);color:var(--gold)}
  .hudSep{flex:1}
  #statusBadge{font-family:var(--mono);font-size:10px;color:var(--soft);padding:3px 8px;border-radius:8px;background:rgba(0,0,0,0.35);border:1px solid rgba(var(--accent-rgb),0.2);white-space:nowrap}
  #camOpacity{width:68px;accent-color:var(--accent);cursor:pointer}
  #trashVortex{position:fixed;bottom:18px;left:50%;transform:translateX(-50%);width:154px;height:48px;border-radius:999px;background:rgba(28,8,16,0.7);border:1.5px dashed rgba(255,77,109,0.52);display:flex;align-items:center;justify-content:center;gap:6px;font-family:var(--mono);font-size:10.5px;color:#FF8EA2;z-index:15;transition:transform .16s,background .16s,box-shadow .16s}
  #trashVortex.hot{transform:translateX(-50%) scale(1.18);background:rgba(255,77,109,0.28);box-shadow:0 0 28px rgba(255,77,109,0.65);border-style:solid;color:#FFF}
  #hudBottomLeft{position:fixed;bottom:14px;left:14px;padding:7px 11px;border-radius:11px;background:rgba(6,15,28,0.74);border:1px solid rgba(var(--accent-rgb),0.22);font-family:var(--mono);font-size:10px;color:var(--soft);z-index:14;max-width:340px;line-height:1.45}
  #modal{position:fixed;inset:0;background:rgba(2,6,14,0.65);backdrop-filter:blur(6px);display:none;align-items:center;justify-content:center;z-index:40}
  #modal.open{display:flex}
  #modalCard{width:min(420px,90vw);padding:16px;border-radius:16px;background:rgba(8,20,36,0.95);border:1px solid var(--accent);box-shadow:0 0 36px rgba(var(--accent-rgb),0.28)}
  #modalCard h3{margin:0 0 10px 0;font-family:var(--mono);font-size:12px;color:var(--accent);letter-spacing:.08em}
  #modalInput{width:100%;padding:9px 11px;border-radius:10px;border:1px solid var(--line);background:#040B16;color:var(--ink);font-size:13px;outline:none;user-select:text;-webkit-user-select:text}
  #modalInput:focus{border-color:var(--accent)}
  .modalBtns{display:flex;justify-content:flex-end;gap:8px;margin-top:12px}
  #toast{position:fixed;top:64px;left:50%;transform:translateX(-50%);padding:6px 14px;border-radius:999px;background:rgba(6,22,38,0.92);border:1px solid var(--accent);font-family:var(--mono);font-size:11px;color:var(--ink);opacity:0;pointer-events:none;transition:opacity .2s;z-index:35}
  #toast.show{opacity:1}
  body.compact #hudBottomLeft,body.compact #trashVortex,body.compact #viewport{opacity:0.15;pointer-events:none}
  body.compact #camVideo{opacity:0.55}
  body.compact #hudTop{top:6px;left:6px;right:6px;padding:5px 8px;gap:5px}
  body.compact .hideCompact{display:none}
</style>
</head>
<body>
<video id="camVideo" playsinline muted autoplay></video>
<div id="gridBg"></div>
<div id="viewport"><div id="world"><svg id="edgesSvg"></svg></div></div>
<canvas id="handCanvas"></canvas>

<div id="hudTop">
  <div class="brand">J.A.R.V.I.S // SPATIAL LAB</div>
  <button class="hudBtn hideCompact" id="btnAddTopic">{{(uk ? "+ Тема" : "+ Topic")}}</button>
  <button class="hudBtn hideCompact" id="btnAddWeb">{{(uk ? "+ Веб" : "+ Web")}}</button>
  <button class="hudBtn hideCompact" id="btnLayout">{{(uk ? "Авто" : "Auto-Layout")}}</button>
  <button class="hudBtn hideCompact" id="btnFit">{{(uk ? "Фокус" : "Fit")}}</button>
  <button class="hudBtn" id="btnOsMode">{{(uk ? "ОС Жести" : "OS Control")}}</button>
  <button class="hudBtn hideCompact" id="btnEyeTrack">{{(uk ? "Погляд" : "Eye Track")}}</button>
  <button class="hudBtn" id="btnMiniHud">{{(uk ? "Міні HUD" : "Mini HUD")}}</button>
  <input id="camOpacity" type="range" min="0" max="65" value="22" title="{{(uk ? "Прозорість камери" : "Camera opacity")}}" />
  <button class="hudBtn hideCompact warn" id="btnReset">{{(uk ? "Скинути" : "Reset")}}</button>
  <div class="hudSep"></div>
  <div id="statusBadge">{{(uk ? "Ініціалізація..." : "Initializing...")}}</div>
  <button class="hudBtn" id="btnClose">✕</button>
</div>

<div id="trashVortex">⊗ {{(uk ? "КИНУТИ ДЛЯ ВИДАЛЕННЯ" : "DROP TO DELETE")}}</div>
<div id="hudBottomLeft">{{(uk ? "Щипок: тягнути • Дві руки врізнобіч: AI-розширення • Коліщатко/дві руки: масштаб • Утримання пози (0.55с): макрос" : "Pinch: drag • Two-hand pull-apart: AI expand • Wheel/two-hand: zoom • Hold posture (0.55s): macro")}}</div>
<div id="toast"></div>

<div id="modal">
  <div id="modalCard">
    <h3 id="modalTitle">{{(uk ? "НОВА ТЕМА" : "NEW TOPIC")}}</h3>
    <input id="modalInput" type="text" placeholder="{{(uk ? "Введіть тему або URL..." : "Enter topic or URL...")}}" />
    <div class="modalBtns">
      <button class="hudBtn" id="modalCancel">{{(uk ? "Скасувати" : "Cancel")}}</button>
      <button class="hudBtn on" id="modalOk">{{(uk ? "Додати" : "Add")}}</button>
    </div>
  </div>
</div>

<script>
const LANG = "{{(uk ? "uk" : "en")}}";
const T = LANG === 'uk' ? {
  mouseMode: 'Режим миші (камера/MediaPipe недоступні)',
  handReady: 'Трекінг рук активний (21 точка)',
  loadingMp: 'Завантаження MediaPipe...',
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
  saveHint: 'Збережено',
} : {
  mouseMode: 'Mouse & Touch Mode (camera/MediaPipe unavailable)',
  handReady: 'Hand Tracking Active (21-point)',
  loadingMp: 'Loading MediaPipe...',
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
  saveHint: 'Saved',
};

let osControlEnabled = {{(osControlEnabled ? "true" : "false")}};
let eyeTrackingEnabled = {{(eyeTrackingEnabled ? "true" : "false")}};
let gestureBindings = {{safeBindings}};
let graph = {{safeGraph}};
if (!graph || !Array.isArray(graph.nodes)) graph = { nodes: [], edges: [] };
if (!Array.isArray(graph.edges)) graph.edges = [];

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
function worldToScreen(wx, wy) {
  const cx = window.innerWidth * 0.5, cy = window.innerHeight * 0.5;
  return { x: cx + viewX + wx * viewScale, y: cy + viewY + wy * viewScale };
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
function esc(s) {
  return String(s ?? '').replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;').replace(/"/g,'&quot;');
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
  const cx = 0, cy = 0;
  graph.nodes[0].x = cx; graph.nodes[0].y = cy;
  const rest = graph.nodes.slice(1);
  const r = Math.max(260, Math.min(440, rest.length * 64));
  rest.forEach((n, i) => {
    const a = -Math.PI * 0.5 + (Math.PI * 2 * i) / rest.length;
    n.x = Math.round(cx + Math.cos(a) * r);
    n.y = Math.round(cy + Math.sin(a) * r * 0.72);
  });
  renderNodes();
  scheduleSave();
}
function fitView() {
  viewX = 0; viewY = 0; viewScale = 1.0; applyTransform();
}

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
document.getElementById('btnMiniHud').onclick = () => postHost({ type: 'toggle_mini_hud' });
document.getElementById('btnLayout').onclick = autoLayout;
document.getElementById('btnFit').onclick = fitView;
document.getElementById('btnReset').onclick = () => { postHost({ type: 'reset_graph' }); showToast(T.resetDone); };
document.getElementById('btnClose').onclick = () => postHost({ type: 'close_window' });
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

// Host -> Spatial JS bridge
window.__jarvisSpatial = {
  applyExpansion(parentId, newNodes, newEdges) {
    const el = world.querySelector(`.node[data-id="${CSS.escape(parentId)}"]`);
    if (el) el.classList.remove('expanding');
    if (Array.isArray(newNodes)) graph.nodes.push(...newNodes);
    if (Array.isArray(newEdges)) graph.edges.push(...newEdges);
    renderNodes();
    scheduleSave();
  },
  spawnTopicNodes(rootNode, childNodes, childEdges) {
    if (rootNode) graph.nodes.push(rootNode);
    if (Array.isArray(childNodes)) graph.nodes.push(...childNodes);
    if (Array.isArray(childEdges)) graph.edges.push(...childEdges);
    renderNodes();
    scheduleSave();
  },
  setGraph(nextGraph) {
    if (nextGraph && Array.isArray(nextGraph.nodes)) {
      graph = nextGraph;
      renderNodes();
      fitView();
    }
  },
  setCompact(isCompact) {
    document.body.classList.toggle('compact', !!isCompact);
  },
  setConfig(cfg) {
    if (cfg && typeof cfg.osControlEnabled === 'boolean') osControlEnabled = cfg.osControlEnabled;
    if (cfg && typeof cfg.eyeTrackingEnabled === 'boolean') eyeTrackingEnabled = cfg.eyeTrackingEnabled;
    if (cfg && cfg.bindings) gestureBindings = cfg.bindings;
    syncHudButtons();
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

// ---- MediaPipe Hand + Optional Face Attention Tracking (graceful offline/no-camera fallback) ----
const HAND_CONNECTIONS = [[0,1],[1,2],[2,3],[3,4],[0,5],[5,6],[6,7],[7,8],[5,9],[9,10],[10,11],[11,12],[9,13],[13,14],[14,15],[15,16],[13,17],[17,18],[18,19],[19,20],[0,17]];
let handLandmarker = null, faceLandmarker = null;
let grabbedNodeId = null, pinchSmooth = null, lastTwoHandDist = null, pullApartCooldown = 0;
let macroGesture = null, macroStartMs = 0, macroFired = false;
let lastWristX = null, lastWristT = 0, swipeCooldown = 0;
let lastPointY = null, scrollCooldown = 0, lastZoomSent = 0;
let lastFaceCheck = 0, wasLooking = true;

function dist2(a, b) { return Math.hypot(a.x - b.x, a.y - b.y); }
function classifyPosture(lm) {
  const up = (tip, pip) => lm[tip].y < lm[pip].y - 0.02;
  const idx = up(8, 6), mid = up(12, 10), ring = up(16, 14), pnk = up(20, 18);
  const thumbUp = lm[4].y < lm[3].y - 0.03 && lm[4].y < lm[5].y - 0.03;
  if (thumbUp && !idx && !mid && !ring && !pnk) return 'thumbs_up';
  if (idx && mid && !ring && !pnk) return 'victory_peace';
  if (idx && mid && ring && pnk) return 'open_palm';
  if (!idx && !mid && !ring && !pnk && !thumbUp) return 'fist';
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

function hitNodeAt(sx, sy) {
  const wpt = screenToWorld(sx, sy);
  for (let i = graph.nodes.length - 1; i >= 0; i--) {
    const n = graph.nodes[i];
    if (Math.abs(wpt.x - n.x) <= 126 && Math.abs(wpt.y - n.y) <= 78) return n;
  }
  return null;
}

function processHands(results, nowMs) {
  const W = handCanvas.width, H = handCanvas.height;
  hctx.clearRect(0, 0, W, H);
  const hands = results && results.landmarks ? results.landmarks : [];
  const compact = document.body.classList.contains('compact');
  hands.forEach((lm, idx) => drawSkeleton(lm, idx === 0 ? ACCENT_HEX : '#FFD166'));
  if (hands.length === 0) {
    grabbedNodeId = null; pinchSmooth = null; lastTwoHandDist = null; macroGesture = null; macroFired = false; lastPointY = null;
    trashEl.classList.remove('hot');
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

  // Horizontal wrist swipe navigation
  const wx = (1 - lm[0].x) * W;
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

  // OS point-up vertical scroll
  if (osControlEnabled && posture === 'point_up' && !pinch && (compact || !hitNodeAt(tipX, tipY))) {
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

  // Pinch-drag cards inside Spatial Lab
  if (!compact && pinch) {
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
    macroGesture = null; macroFired = false;
    return;
  } else if (grabbedNodeId) {
    const dropped = pinchSmooth && isOverTrash(pinchSmooth.x, pinchSmooth.y);
    const gid = grabbedNodeId;
    grabbedNodeId = null;
    trashEl.classList.remove('hot');
    if (dropped) deleteNode(gid); else { renderNodes(); scheduleSave(); }
    pinchSmooth = null;
  }

  // Posture macro hold ring (550 ms)
  if (posture && posture !== 'point_up' && gestureBindings[posture] && gestureBindings[posture] !== 'off') {
    if (macroGesture !== posture) { macroGesture = posture; macroStartMs = nowMs; macroFired = false; }
    const progress = Math.min(1, (nowMs - macroStartMs) / 550);
    hctx.strokeStyle = progress >= 1 ? '#2CE59B' : ACCENT_HEX;
    hctx.lineWidth = 4;
    hctx.beginPath();
    hctx.arc(wx, tipY, 26, -Math.PI * 0.5, -Math.PI * 0.5 + progress * Math.PI * 2);
    hctx.stroke();
    if (progress >= 1 && !macroFired) {
      macroFired = true;
      showToast(T.macroPrefix + posture);
      postHost({ type: 'gesture_macro', gesture: posture });
    }
  } else {
    macroGesture = null; macroFired = false;
  }
}

async function bootVision() {
  if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) {
    setStatus(T.mouseMode);
    return;
  }
  setStatus(T.loadingMp);
  try {
    const stream = await navigator.mediaDevices.getUserMedia({ video: { width: { ideal: 640 }, height: { ideal: 480 }, facingMode: 'user' } });
    camVideo.srcObject = stream;
    await camVideo.play();
  } catch {
    setStatus(T.mouseMode);
    return;
  }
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
    let lastVidTime = -1;
    const loop = () => {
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
