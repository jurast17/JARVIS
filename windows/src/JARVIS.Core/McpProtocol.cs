using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace JARVIS.Core;

public sealed record McpServerConfig(
    string Id,
    string Transport,
    string Command,
    IReadOnlyList<string> Args,
    string Url,
    IReadOnlyDictionary<string, string> Env,
    IReadOnlyDictionary<string, string> Headers,
    bool Disabled);

public sealed record McpToolSpec(string Name, string Description, string InputSchemaSummary);

/// <summary>
/// Pure JSON-RPC 2.0 MCP protocol framing, config parsing, tool-schema summarizing, and direct-call parsing.
/// </summary>
public static class McpProtocol
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly Regex DirectToolKvRx = new(
        @"^tool\s*=\s*([a-zA-Z0-9_.:/-]+)(?:\s+([\s\S]+))?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex BareToolJsonRx = new(
        @"^([a-zA-Z0-9_.-]+)\s+(\{[\s\S]*\})$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static IReadOnlyList<McpServerConfig> ParseConfigJson(string json)
    {
        var list = new List<McpServerConfig>();
        if (string.IsNullOrWhiteSpace(json)) return list;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("mcpServers", out var servers) || servers.ValueKind != JsonValueKind.Object)
                return list;

            foreach (var prop in servers.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                var obj = prop.Value;
                var disabled = obj.TryGetProperty("disabled", out var dEl) && dEl.ValueKind == JsonValueKind.True;

                var command = GetString(obj, "command");
                var url = FirstNonEmpty(GetString(obj, "url"), GetString(obj, "serverUrl"), GetString(obj, "httpUrl"));
                var transport = command.Length > 0 ? "stdio" : (url.Length > 0 ? "http" : "");
                if (transport.Length == 0) continue;

                var args = new List<string>();
                if (obj.TryGetProperty("args", out var argsEl) && argsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in argsEl.EnumerateArray())
                        if (a.ValueKind == JsonValueKind.String && a.GetString() is { } s)
                            args.Add(s);
                }

                var env = ReadStringMap(obj, "env");
                var headers = ReadStringMap(obj, "headers");

                list.Add(new McpServerConfig(prop.Name, transport, command, args, url, env, headers, disabled));
            }
        }
        catch { }
        return list;
    }

    public static string BuildRequest(int id, string method, object? @params)
    {
        var node = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
        };
        if (@params is not null)
            node["params"] = JsonSerializer.SerializeToNode(@params, JsonOpts);
        return node.ToJsonString(JsonOpts);
    }

    public static string BuildNotification(string method, object? @params = null)
    {
        var node = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["method"] = method,
        };
        if (@params is not null)
            node["params"] = JsonSerializer.SerializeToNode(@params, JsonOpts);
        return node.ToJsonString(JsonOpts);
    }

    public static IReadOnlyList<McpToolSpec> ParseToolsList(JsonElement result)
    {
        var list = new List<McpToolSpec>();
        if (result.ValueKind != JsonValueKind.Object) return list;
        if (!result.TryGetProperty("tools", out var tools) || tools.ValueKind != JsonValueKind.Array) return list;

        foreach (var t in tools.EnumerateArray())
        {
            if (t.ValueKind != JsonValueKind.Object) continue;
            var name = GetString(t, "name");
            if (name.Length == 0) continue;
            var desc = Core.Text.Prefix(GetString(t, "description").Replace('\r', ' ').Replace('\n', ' ').Trim(), 120);
            var schema = SummarizeSchema(t);
            list.Add(new McpToolSpec(name, desc, schema));
        }
        return list;
    }

    public static string ExtractCallText(JsonElement result)
    {
        if (result.ValueKind == JsonValueKind.Null || result.ValueKind == JsonValueKind.Undefined)
            return "OK (empty result).";

        bool isError = result.ValueKind == JsonValueKind.Object
            && result.TryGetProperty("isError", out var errEl)
            && errEl.ValueKind == JsonValueKind.True;

        var parts = new List<string>();
        if (result.ValueKind == JsonValueKind.Object
            && result.TryGetProperty("content", out var content)
            && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in content.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var type = GetString(item, "type");
                if (type == "text")
                {
                    var txt = GetString(item, "text").Trim();
                    if (txt.Length > 0) parts.Add(txt);
                }
                else if (type == "resource" && item.TryGetProperty("resource", out var res) && res.ValueKind == JsonValueKind.Object)
                {
                    var txt = GetString(res, "text").Trim();
                    var uri = GetString(res, "uri");
                    if (txt.Length > 0) parts.Add(txt);
                    else if (uri.Length > 0) parts.Add($"[resource: {uri}]");
                }
                else if (type == "image")
                {
                    parts.Add("[image content returned]");
                }
            }
        }

        string body = parts.Count > 0 ? string.Join("\n", parts) : result.GetRawText();
        return isError ? "MCP error: " + body : body;
    }

    public static bool TryParseDirectCall(string? task, out string toolName, out string argsJson)
    {
        toolName = "";
        argsJson = "{}";
        var trimmed = (task ?? "").Trim();
        if (trimmed.Length == 0) return false;

        if (trimmed.Equals("tools", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("list_tools", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("list tools", StringComparison.OrdinalIgnoreCase))
        {
            toolName = "__list_tools__";
            argsJson = "{}";
            return true;
        }

        var kv = DirectToolKvRx.Match(trimmed);
        if (kv.Success)
        {
            var name = kv.Groups[1].Value.Trim();
            var rawArgs = kv.Groups[2].Success ? kv.Groups[2].Value.Trim() : "{}";
            if (!TryValidateJsonObject(rawArgs, out var normalized)) return false;
            toolName = name;
            argsJson = normalized;
            return true;
        }

        var bare = BareToolJsonRx.Match(trimmed);
        if (bare.Success)
        {
            var name = bare.Groups[1].Value.Trim();
            var rawArgs = bare.Groups[2].Value.Trim();
            if (!TryValidateJsonObject(rawArgs, out var normalized)) return false;
            toolName = name;
            argsJson = normalized;
            return true;
        }

        return false;
    }

    public static string? ExtractSseOrJsonPayload(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        var trimmed = body.Trim();
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
            return trimmed;

        string? lastData = null;
        foreach (var rawLine in trimmed.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                var payload = line[5..].Trim();
                if (payload.Length > 0 && payload != "[DONE]" && payload.StartsWith('{'))
                    lastData = payload;
            }
        }
        return lastData;
    }

    public static string FormatToolsSummary(IReadOnlyList<McpToolSpec> tools, int max = 40)
    {
        if (tools.Count == 0) return "(no tools reported)";
        var sb = new StringBuilder();
        foreach (var t in tools.Take(max))
        {
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(t.Name);
            if (t.InputSchemaSummary.Length > 0) sb.Append('(').Append(t.InputSchemaSummary).Append(')');
            if (t.Description.Length > 0) sb.Append(" — ").Append(t.Description);
        }
        if (tools.Count > max)
            sb.Append($"\n... (+{tools.Count - max} more tools)");
        return sb.ToString();
    }

    private static bool TryValidateJsonObject(string raw, out string normalized)
    {
        normalized = "{}";
        if (string.IsNullOrWhiteSpace(raw)) return true;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            normalized = doc.RootElement.GetRawText();
            return true;
        }
        catch { return false; }
    }

    private static string SummarizeSchema(JsonElement toolEl)
    {
        if (!toolEl.TryGetProperty("inputSchema", out var schema) || schema.ValueKind != JsonValueKind.Object)
            return "";
        var required = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (schema.TryGetProperty("required", out var reqEl) && reqEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var r in reqEl.EnumerateArray())
                if (r.ValueKind == JsonValueKind.String && r.GetString() is { } s) required.Add(s);
        }
        if (!schema.TryGetProperty("properties", out var props) || props.ValueKind != JsonValueKind.Object)
            return "";
        var names = new List<string>();
        foreach (var p in props.EnumerateObject())
        {
            names.Add(required.Contains(p.Name) ? p.Name + "*" : p.Name);
            if (names.Count >= 8) break;
        }
        return string.Join(", ", names);
    }

    private static Dictionary<string, string> ReadStringMap(JsonElement obj, string key)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!obj.TryGetProperty(key, out var el) || el.ValueKind != JsonValueKind.Object) return map;
        foreach (var p in el.EnumerateObject())
        {
            if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { } v)
                map[p.Name] = v;
        }
        return map;
    }

    private static string GetString(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String
            ? (el.GetString() ?? "")
            : "";

    private static string FirstNonEmpty(params string[] values)
    {
        foreach (var v in values)
            if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
        return "";
    }
}
