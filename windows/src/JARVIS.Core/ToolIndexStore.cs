using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace JARVIS.Core;

/// <summary>Cached schema record for one MCP tool exposed by a connected server.</summary>
public sealed record IndexedTool(
    string ServerId,
    string ToolName,
    string Description,
    string ParamsSchema,
    DateTimeOffset UpdatedUtc = default);

/// <summary>
/// Persistent zero-dependency MCP tool schema index (<c>%LOCALAPPDATA%\JARVIS\tool-index.json</c>)
/// with an in-memory BM25 + bilingual EN↔UA token index for sub-millisecond direct-call schema injection.
/// </summary>
public sealed class ToolIndexStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly Regex TokenRx = new(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex CamelSplitRx = new(@"(?<=[a-z0-9])(?=[A-Z])", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // Lightweight Ukrainian -> English expansion so UA voice requests match English MCP tool names/descriptions cleanly.
    private static readonly Dictionary<string, string[]> BilingualSynonyms = new(StringComparer.OrdinalIgnoreCase)
    {
        ["пошта"] = new[] { "mail", "email", "gmail", "inbox", "message" },
        ["пошту"] = new[] { "mail", "email", "gmail", "inbox", "message" },
        ["пошті"] = new[] { "mail", "email", "gmail", "inbox", "message" },
        ["лист"] = new[] { "email", "mail", "message", "gmail" },
        ["листи"] = new[] { "email", "mail", "messages", "gmail", "list" },
        ["листів"] = new[] { "email", "mail", "messages", "gmail", "list" },
        ["непрочитані"] = new[] { "unread", "list", "messages", "inbox" },
        ["відправ"] = new[] { "send", "reply", "post", "message" },
        ["надішли"] = new[] { "send", "reply", "post", "message" },
        ["календар"] = new[] { "calendar", "gcalendar", "event", "schedule" },
        ["календарі"] = new[] { "calendar", "gcalendar", "event", "schedule" },
        ["зустріч"] = new[] { "meeting", "event", "calendar" },
        ["зустрічі"] = new[] { "meeting", "events", "calendar", "list" },
        ["телеграм"] = new[] { "telegram", "chat", "message" },
        ["телеграмі"] = new[] { "telegram", "chat", "message" },
        ["повідомлення"] = new[] { "message", "messages", "chat", "send", "list" },
        ["чат"] = new[] { "chat", "message", "telegram", "slack", "discord" },
        ["файл"] = new[] { "file", "drive", "gdrive", "read", "search" },
        ["файли"] = new[] { "files", "drive", "gdrive", "list", "search" },
        ["диск"] = new[] { "drive", "gdrive", "file" },
        ["документ"] = new[] { "doc", "docs", "gdocs", "document", "page", "notion" },
        ["таблиця"] = new[] { "sheet", "sheets", "gsheets", "spreadsheet", "table" },
        ["таблицю"] = new[] { "sheet", "sheets", "gsheets", "spreadsheet", "table" },
        ["презентація"] = new[] { "slides", "gslides", "presentation", "slide" },
        ["нотатка"] = new[] { "note", "page", "notion", "obsidian" },
        ["нотатки"] = new[] { "notes", "pages", "notion", "obsidian" },
        ["відео"] = new[] { "video", "youtube", "capcut", "premiere", "clip" },
        ["ютуб"] = new[] { "youtube", "video", "transcript", "search" },
        ["транскрипт"] = new[] { "transcript", "captions", "youtube" },
        ["фото"] = new[] { "photo", "photoshop", "image", "layer" },
        ["фотошоп"] = new[] { "photoshop", "layer", "document", "export" },
        ["шар"] = new[] { "layer", "layers", "photoshop" },
        ["шари"] = new[] { "layers", "photoshop", "list" },
        ["дизайн"] = new[] { "design", "canva", "figma", "export" },
        ["канва"] = new[] { "canva", "design", "create", "export" },
        ["фігма"] = new[] { "figma", "frame", "component", "design" },
        ["блендер"] = new[] { "blender", "scene", "object", "mesh", "render" },
        ["гітхаб"] = new[] { "github", "repo", "issue", "pull", "pr" },
        ["репозиторій"] = new[] { "repo", "repository", "github" },
        ["озвучка"] = new[] { "voice", "speech", "tts", "elevenlabs", "audio" },
        ["голос"] = new[] { "voice", "speech", "tts", "elevenlabs" },
        ["музика"] = new[] { "music", "audio", "cardboard", "generate" },
        ["пошук"] = new[] { "search", "find", "query", "list" },
        ["знайди"] = new[] { "search", "find", "query", "get" },
        ["перевір"] = new[] { "list", "get", "search", "check", "status" },
        ["створи"] = new[] { "create", "add", "new", "generate" },
        ["видали"] = new[] { "delete", "remove" },
    };

    private sealed record DocEntry(
        IndexedTool Tool,
        Dictionary<string, double> WeightedTf,
        double DocLength,
        string LowerBlob);

    private readonly object gate = new();
    private readonly string path;
    private readonly Dictionary<string, List<IndexedTool>> byServer = new(StringComparer.OrdinalIgnoreCase);
    private List<DocEntry> docs = new();
    private Dictionary<string, int> docFreq = new(StringComparer.OrdinalIgnoreCase);
    private double avgDocLen = 1.0;

    public string FilePath => path;

    public int Count
    {
        get { lock (gate) return docs.Count; }
    }

    public int ServerCount
    {
        get { lock (gate) return byServer.Count; }
    }

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JARVIS", "tool-index.json");

    public ToolIndexStore(string? filePath = null)
    {
        path = string.IsNullOrWhiteSpace(filePath) ? DefaultPath : filePath;
        LoadFromDisk();
    }

    public static ToolIndexStore Load(string? filePath = null) => new(filePath);

    /// <summary>Replaces all indexed tools for <paramref name="serverId"/> and persists atomically.</summary>
    public void UpsertServerTools(string serverId, IReadOnlyList<IndexedTool> tools)
    {
        if (string.IsNullOrWhiteSpace(serverId)) return;
        var sid = serverId.Trim();
        var now = DateTimeOffset.UtcNow;

        var normalized = new List<IndexedTool>(tools?.Count ?? 0);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (tools is not null)
        {
            foreach (var t in tools)
            {
                var name = (t.ToolName ?? "").Trim();
                if (name.Length == 0 || !seen.Add(name)) continue;
                var desc = Core.Text.Prefix((t.Description ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim(), 160);
                var schema = Core.Text.Prefix((t.ParamsSchema ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim(), 220);
                var stamp = t.UpdatedUtc == default ? now : t.UpdatedUtc;
                normalized.Add(new IndexedTool(sid, name, desc, schema, stamp));
            }
        }

        lock (gate)
        {
            if (normalized.Count == 0)
                byServer.Remove(sid);
            else
                byServer[sid] = normalized;
            RebuildIndexLocked();
            SaveLocked();
        }
    }

    /// <summary>Convenience overload ingesting <see cref="McpProtocol.ParseToolsList"/> specs directly.</summary>
    public void UpsertServerTools(string serverId, IReadOnlyList<McpToolSpec> specs)
    {
        if (string.IsNullOrWhiteSpace(serverId)) return;
        var now = DateTimeOffset.UtcNow;
        var items = (specs ?? Array.Empty<McpToolSpec>())
            .Select(s => new IndexedTool(serverId.Trim(), s.Name, s.Description, s.InputSchemaSummary, now))
            .ToList();
        UpsertServerTools(serverId, items);
    }

    public IReadOnlyList<IndexedTool> GetServerTools(string serverId)
    {
        if (string.IsNullOrWhiteSpace(serverId)) return Array.Empty<IndexedTool>();
        lock (gate)
            return byServer.TryGetValue(serverId.Trim(), out var list) ? list.ToList() : Array.Empty<IndexedTool>();
    }

    public DateTimeOffset? LastUpdatedUtc(string serverId)
    {
        if (string.IsNullOrWhiteSpace(serverId)) return null;
        lock (gate)
        {
            if (!byServer.TryGetValue(serverId.Trim(), out var list) || list.Count == 0) return null;
            return list.Max(t => t.UpdatedUtc);
        }
    }

    public void RemoveServer(string serverId)
    {
        if (string.IsNullOrWhiteSpace(serverId)) return;
        lock (gate)
        {
            if (!byServer.Remove(serverId.Trim())) return;
            RebuildIndexLocked();
            SaveLocked();
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            if (byServer.Count == 0) return;
            byServer.Clear();
            RebuildIndexLocked();
            SaveLocked();
        }
    }

    /// <summary>Zero-latency local BM25 + bilingual token search across indexed MCP tools.</summary>
    public IReadOnlyList<IndexedTool> SearchTools(string query, int limit = 8) =>
        SearchTools(query, limit, null);

    /// <summary>Zero-latency local BM25 + bilingual token search optionally restricted to <paramref name="allowedServers"/>.</summary>
    public IReadOnlyList<IndexedTool> SearchTools(string query, int limit, IReadOnlyCollection<string>? allowedServers)
    {
        limit = Math.Clamp(limit, 1, 32);
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<IndexedTool>();

        HashSet<string>? serverFilter = allowedServers is { Count: > 0 }
            ? new HashSet<string>(allowedServers.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()), StringComparer.OrdinalIgnoreCase)
            : null;

        var rawTokens = TokenizeQuery(query);
        if (rawTokens.Count == 0) return Array.Empty<IndexedTool>();

        var expandedTokens = ExpandTokens(rawTokens);
        var lowerQuery = query.Trim().ToLowerInvariant();

        lock (gate)
        {
            if (docs.Count == 0) return Array.Empty<IndexedTool>();

            const double k1 = 1.4;
            const double b = 0.55;
            int totalDocs = docs.Count;

            var scored = new List<(IndexedTool Tool, double Score)>();
            foreach (var doc in docs)
            {
                if (serverFilter is not null && !serverFilter.Contains(doc.Tool.ServerId))
                    continue;

                double score = 0.0;
                double normDenom = k1 * (1.0 - b + b * (doc.DocLength / avgDocLen));

                foreach (var (tok, qWeight) in expandedTokens)
                {
                    double tf = 0.0;
                    if (doc.WeightedTf.TryGetValue(tok, out var exactTf))
                    {
                        tf = exactTf;
                    }
                    else if (tok.Length >= 3)
                    {
                        // Prefix match (e.g. "messag" -> "messages", "calend" -> "calendar").
                        foreach (var kv in doc.WeightedTf)
                        {
                            if (kv.Key.StartsWith(tok, StringComparison.OrdinalIgnoreCase))
                            {
                                tf += kv.Value * 0.72;
                                break;
                            }
                        }
                    }

                    if (tf <= 0) continue;
                    int df = docFreq.TryGetValue(tok, out var f) ? f : 1;
                    double idf = Math.Log(1.0 + (totalDocs - df + 0.5) / (df + 0.5));
                    score += qWeight * idf * ((tf * (k1 + 1.0)) / (tf + normDenom));
                }

                // Direct server name mention in user query strongly anchors that server's tools.
                if (doc.Tool.ServerId.Length >= 2 && lowerQuery.Contains(doc.Tool.ServerId.ToLowerInvariant(), StringComparison.Ordinal))
                    score += 2.2;

                // Exact tool-name substring match fallback.
                if (doc.Tool.ToolName.Length >= 3 && lowerQuery.Contains(doc.Tool.ToolName.ToLowerInvariant(), StringComparison.Ordinal))
                    score += 6.0;

                if (score > 0.0)
                    scored.Add((doc.Tool, score));
            }

            // Last-resort substring fallback if BM25 scored zero.
            if (scored.Count == 0)
            {
                foreach (var doc in docs)
                {
                    if (serverFilter is not null && !serverFilter.Contains(doc.Tool.ServerId))
                        continue;
                    int hits = 0;
                    foreach (var (tok, _) in expandedTokens)
                        if (tok.Length >= 2 && doc.LowerBlob.Contains(tok, StringComparison.Ordinal)) hits++;
                    if (hits > 0)
                        scored.Add((doc.Tool, hits * 0.5));
                }
            }

            return scored
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Tool.ServerId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.Tool.ToolName, StringComparer.OrdinalIgnoreCase)
                .Take(limit)
                .Select(x => x.Tool)
                .ToList();
        }
    }

    /// <summary>
    /// Auto-injects compact direct-call MCP tool schemas (<c>mcp "&lt;server&gt;" "tool=&lt;name&gt; {required_args}"</c>)
    /// for top matching tools on connected servers so the model hits <c>DirectMcpClient</c>'s 50–300 ms fast path.
    /// </summary>
    public string FormatCompactSchemas(string userRequest, IReadOnlyList<string> connectedServers, int maxTools = 6)
    {
        if (string.IsNullOrWhiteSpace(userRequest) || connectedServers is null || connectedServers.Count == 0 || maxTools <= 0)
            return "";

        var hits = SearchTools(userRequest, maxTools, connectedServers);
        if (hits.Count == 0) return "";

        var sb = new StringBuilder();
        foreach (var tool in hits)
        {
            if (sb.Length > 0) sb.Append('\n');
            sb.Append("- ").Append(FormatCompactToolLine(tool));
        }
        return sb.ToString();
    }

    /// <summary>Formats one indexed tool as a compact direct-call line with types/enums/required* markers.</summary>
    public static string FormatCompactToolLine(IndexedTool tool)
    {
        var argsStub = BuildRequiredArgsStub(tool.ParamsSchema);
        var escapedArgs = argsStub.Replace("\\", "\\\\").Replace("\"", "\\\"");
        var sb = new StringBuilder();
        sb.Append("mcp \"")
          .Append(tool.ServerId)
          .Append("\" \"tool=")
          .Append(tool.ToolName)
          .Append(' ')
          .Append(escapedArgs)
          .Append('"');

        if (!string.IsNullOrWhiteSpace(tool.ParamsSchema))
            sb.Append(" (").Append(tool.ParamsSchema).Append(')');

        if (!string.IsNullOrWhiteSpace(tool.Description))
            sb.Append(" — ").Append(Core.Text.Prefix(tool.Description, 90));

        return sb.ToString();
    }

    /// <summary>
    /// Extracts a compact typed parameter summary (preserving <c>required*</c>, types, and enums)
    /// from an MCP tool object (containing <c>inputSchema</c>) or directly from an <c>inputSchema</c> object.
    /// </summary>
    public static string BuildParamsSchema(JsonElement toolOrSchema, int maxParams = 8)
    {
        if (toolOrSchema.ValueKind != JsonValueKind.Object) return "";
        var schema = toolOrSchema.TryGetProperty("inputSchema", out var inner) && inner.ValueKind == JsonValueKind.Object
            ? inner
            : toolOrSchema;

        var required = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (schema.TryGetProperty("required", out var reqEl) && reqEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var r in reqEl.EnumerateArray())
                if (r.ValueKind == JsonValueKind.String && r.GetString() is { Length: > 0 } s)
                    required.Add(s);
        }

        if (!schema.TryGetProperty("properties", out var props) || props.ValueKind != JsonValueKind.Object)
            return "";

        // Required parameters come first so truncation never drops mandatory fields.
        var ordered = props.EnumerateObject()
            .OrderByDescending(p => required.Contains(p.Name))
            .Take(Math.Clamp(maxParams, 1, 16));

        var items = new List<string>();
        foreach (var p in ordered)
        {
            var marker = required.Contains(p.Name) ? "*" : "";
            var typeTag = DescribeParamType(p.Value);
            items.Add(typeTag.Length > 0 ? $"{p.Name}{marker}:{typeTag}" : $"{p.Name}{marker}");
        }
        return string.Join(", ", items);
    }

    /// <summary>Builds a minimal valid JSON object stub containing required parameters from <paramref name="paramsSchema"/>.</summary>
    public static string BuildRequiredArgsStub(string? paramsSchema)
    {
        if (string.IsNullOrWhiteSpace(paramsSchema)) return "{}";
        var parts = new List<string>();
        foreach (var raw in paramsSchema.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var token = raw.Trim();
            if (token.Length == 0) continue;
            var colon = token.IndexOf(':');
            var namePart = colon >= 0 ? token[..colon].Trim() : token;
            var typePart = colon >= 0 ? token[(colon + 1)..].Trim().ToLowerInvariant() : "string";
            if (!namePart.EndsWith('*')) continue;

            var name = namePart.TrimEnd('*').Trim();
            if (name.Length == 0) continue;

            string val = typePart switch
            {
                "int" or "integer" or "number" => "0",
                "bool" or "boolean" => "true",
                "array" => "[]",
                "object" => "{}",
                _ when typePart.StartsWith("enum[", StringComparison.Ordinal) => FirstEnumLiteral(typePart),
                _ => "\"...\"",
            };
            parts.Add($"\"{EscapeJsonKey(name)}\":{val}");
            if (parts.Count >= 4) break;
        }
        return parts.Count == 0 ? "{}" : "{" + string.Join(",", parts) + "}";
    }

    private static string FirstEnumLiteral(string enumTag)
    {
        var open = enumTag.IndexOf('[');
        var close = enumTag.IndexOf(']');
        if (open < 0 || close <= open + 1) return "\"...\"";
        var first = enumTag[(open + 1)..close].Split('|', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
        return string.IsNullOrEmpty(first) ? "\"...\"" : $"\"{EscapeJsonKey(first)}\"";
    }

    private static string DescribeParamType(JsonElement propSchema)
    {
        if (propSchema.ValueKind != JsonValueKind.Object) return "";
        if (propSchema.TryGetProperty("enum", out var enumEl) && enumEl.ValueKind == JsonValueKind.Array)
        {
            var vals = new List<string>();
            foreach (var e in enumEl.EnumerateArray())
            {
                var v = e.ValueKind == JsonValueKind.String ? e.GetString() : e.GetRawText();
                if (!string.IsNullOrWhiteSpace(v)) vals.Add(v.Trim());
                if (vals.Count >= 4) break;
            }
            if (vals.Count > 0) return "enum[" + string.Join("|", vals) + "]";
        }
        if (propSchema.TryGetProperty("type", out var typeEl))
        {
            var raw = typeEl.ValueKind == JsonValueKind.String
                ? typeEl.GetString()
                : (typeEl.ValueKind == JsonValueKind.Array
                    ? typeEl.EnumerateArray().FirstOrDefault(x => x.ValueKind == JsonValueKind.String && x.GetString() != "null").GetString()
                    : null);
            return (raw ?? "").ToLowerInvariant() switch
            {
                "integer" => "int",
                "boolean" => "bool",
                "string" => "string",
                "number" => "number",
                "array" => "array",
                "object" => "object",
                _ => "",
            };
        }
        return "";
    }

    private static string EscapeJsonKey(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private void RebuildIndexLocked()
    {
        var newDocs = new List<DocEntry>();
        var newDf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        double totalLen = 0.0;

        foreach (var list in byServer.Values)
        {
            foreach (var tool in list)
            {
                var tf = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                AddFieldTokens(tf, tool.ServerId, 2.5);
                AddFieldTokens(tf, tool.ToolName, 4.0);
                AddFieldTokens(tf, tool.Description, 1.8);
                AddFieldTokens(tf, tool.ParamsSchema, 1.2);

                double len = 0.0;
                foreach (var kv in tf)
                {
                    len += kv.Value;
                    newDf[kv.Key] = newDf.TryGetValue(kv.Key, out var c) ? c + 1 : 1;
                }
                if (len <= 0) len = 1.0;
                totalLen += len;

                var blob = $"{tool.ServerId} {tool.ToolName} {tool.Description} {tool.ParamsSchema}".ToLowerInvariant();
                newDocs.Add(new DocEntry(tool, tf, len, blob));
            }
        }

        docs = newDocs;
        docFreq = newDf;
        avgDocLen = newDocs.Count > 0 ? Math.Max(1.0, totalLen / newDocs.Count) : 1.0;
    }

    private static void AddFieldTokens(Dictionary<string, double> tf, string text, double weight)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var splitCamel = CamelSplitRx.Replace(text.Replace('_', ' ').Replace('-', ' '), " ");
        foreach (Match m in TokenRx.Matches(splitCamel))
        {
            var tok = m.Value.ToLowerInvariant();
            if (tok.Length < 2) continue;
            tf[tok] = tf.TryGetValue(tok, out var cur) ? cur + weight : weight;
        }
    }

    private static List<string> TokenizeQuery(string query)
    {
        var split = CamelSplitRx.Replace(query.Replace('_', ' ').Replace('-', ' '), " ");
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in TokenRx.Matches(split))
        {
            var tok = m.Value.ToLowerInvariant();
            if (tok.Length >= 2 && seen.Add(tok))
                result.Add(tok);
            if (result.Count >= 18) break;
        }
        return result;
    }

    private static List<(string Token, double Weight)> ExpandTokens(List<string> rawTokens)
    {
        var weights = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var tok in rawTokens)
        {
            weights[tok] = 1.0;
            if (BilingualSynonyms.TryGetValue(tok, out var syns))
            {
                foreach (var syn in syns)
                {
                    if (!weights.ContainsKey(syn))
                        weights[syn] = 0.85;
                }
            }
        }
        return weights.Select(kv => (kv.Key, kv.Value)).ToList();
    }

    private void LoadFromDisk()
    {
        try
        {
            if (!File.Exists(path)) return;
            var loaded = JsonSerializer.Deserialize<List<IndexedTool>>(File.ReadAllText(path), JsonOpts);
            if (loaded is null || loaded.Count == 0) return;

            lock (gate)
            {
                byServer.Clear();
                foreach (var t in loaded)
                {
                    if (string.IsNullOrWhiteSpace(t.ServerId) || string.IsNullOrWhiteSpace(t.ToolName)) continue;
                    var sid = t.ServerId.Trim();
                    if (!byServer.TryGetValue(sid, out var list))
                    {
                        list = new List<IndexedTool>();
                        byServer[sid] = list;
                    }
                    list.Add(t);
                }
                RebuildIndexLocked();
            }
        }
        catch { }
    }

    private void SaveLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var flat = byServer.Values.SelectMany(x => x).ToList();
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(flat, JsonOpts), new UTF8Encoding(false));
            File.Move(tmp, path, true);
        }
        catch { }
    }
}
