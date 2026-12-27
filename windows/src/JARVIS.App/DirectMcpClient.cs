using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Direct native JSON-RPC 2.0 MCP client with pooled warm stdio/HTTP server connections
/// and cached <c>tools/list</c> schemas (~50-300 ms per call vs 12-19 s cold agy -p spawn).
/// </summary>
internal static class DirectMcpClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(45) };
    private static readonly ConcurrentDictionary<string, StdioMcpSession> StdioPool = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, HttpMcpSession> HttpPool = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object ConfigGate = new();
    private static IReadOnlyList<McpServerConfig> cachedConfigs = Array.Empty<McpServerConfig>();
    private static long configLoadedAtMs;
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(10);

    private static readonly Dictionary<string, string[]> AliasMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["after-effects"] = new[] { "after-effects", "after_effects" },
        ["premiere-pro"] = new[] { "premiere-pro", "premiere_pro" },
        ["google-flow"] = new[] { "google-flow", "google_flow" },
        ["elevenlabs"] = new[] { "elevenlabs", "eleven_labs" },
        ["kling-ai"] = new[] { "kling-ai", "kling-ai_kling-ai", "kling" },
        ["blender"] = new[] { "blender", "blender_blender" },
        ["cad"] = new[] { "cad", "cad_cad" },
        ["canva"] = new[] { "canva", "canva_canva" },
        ["tripo"] = new[] { "tripo", "tripo-3d", "tripo-3d_tripo" },
        ["tavily"] = new[] { "tavily", "tavily_tavily" },
        ["figma"] = new[] { "figma", "figma_figma" },
        ["stripe"] = new[] { "stripe", "stripe_stripe" },
        ["supabase"] = new[] { "supabase", "supabase_mcp" },
        ["vercel"] = new[] { "vercel", "vercel-plugin" },
    };

    private static IReadOnlyList<McpServerConfig> LoadConfigs()
    {
        lock (ConfigGate)
        {
            var now = Environment.TickCount64;
            if (cachedConfigs.Count > 0 && now - configLoadedAtMs < 30_000)
                return cachedConfigs;
            try
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                var path = Path.Combine(home, ".gemini", "config", "mcp_config.json");
                cachedConfigs = File.Exists(path)
                    ? McpProtocol.ParseConfigJson(File.ReadAllText(path))
                    : Array.Empty<McpServerConfig>();
            }
            catch (Exception e)
            {
                Native.Log("mcp config", e);
                cachedConfigs = Array.Empty<McpServerConfig>();
            }
            configLoadedAtMs = now;
            return cachedConfigs;
        }
    }

    public static McpServerConfig? FindServer(string connectorId)
    {
        if (string.IsNullOrWhiteSpace(connectorId)) return null;
        var key = connectorId.Trim();
        var configs = LoadConfigs();
        var candidates = AliasMap.TryGetValue(key, out var aliases) ? aliases : new[] { key };
        return configs.FirstOrDefault(c =>
            !c.Disabled && (candidates.Any(a => c.Id.Equals(a, StringComparison.OrdinalIgnoreCase))
                            || c.Id.Equals(key, StringComparison.OrdinalIgnoreCase)));
    }

    public static bool HasServer(string connectorId) => FindServer(connectorId) is not null;

    /// <summary>
    /// Attempts direct native JSON-RPC execution for <c>tools</c>/<c>list_tools</c> or <c>tool=&lt;name&gt; {json}</c>.
    /// Returns <c>null</c> when the task is free-form natural language or the server is not configured directly.
    /// </summary>
    public static async Task<string?> TryDirectRunAsync(string connectorId, string task, CancellationToken ct)
    {
        if (!McpProtocol.TryParseDirectCall(task, out var toolName, out var argsJson))
            return null;

        var config = FindServer(connectorId);
        if (config is null) return null;

        PruneIdle();
        AppLog.Info("mcp-direct", $"calling server={config.Id} transport={config.Transport} tool={toolName}");
        var sw = Stopwatch.StartNew();

        if (config.Transport == "stdio")
        {
            var session = StdioPool.GetOrAdd(config.Id, _ => new StdioMcpSession(config));
            try
            {
                var result = await session.ExecuteAsync(toolName, argsJson, ct).ConfigureAwait(false);
                AppLog.Info("mcp-direct", $"done server={config.Id} tool={toolName} ms={sw.ElapsedMilliseconds}");
                return Native.Prefix(result, 2400);
            }
            catch
            {
                if (StdioPool.TryRemove(config.Id, out var dead)) dead.Dispose();
                throw;
            }
        }

        if (config.Transport == "http")
        {
            var session = HttpPool.GetOrAdd(config.Id, _ => new HttpMcpSession(config));
            var result = await session.ExecuteAsync(toolName, argsJson, ct).ConfigureAwait(false);
            AppLog.Info("mcp-direct", $"done server={config.Id} tool={toolName} ms={sw.ElapsedMilliseconds}");
            return Native.Prefix(result, 2400);
        }

        return null;
    }

    private static void PruneIdle()
    {
        var cutoff = DateTimeOffset.UtcNow - IdleTimeout;
        foreach (var (k, s) in StdioPool.ToArray())
        {
            if (s.LastUsedUtc < cutoff && StdioPool.TryRemove(k, out var dead))
                dead.Dispose();
        }
        foreach (var (k, s) in HttpPool.ToArray())
        {
            if (s.LastUsedUtc < cutoff)
                HttpPool.TryRemove(k, out _);
        }
    }

    public static void ShutdownAll()
    {
        foreach (var (k, s) in StdioPool.ToArray())
        {
            if (StdioPool.TryRemove(k, out var dead))
                dead.Dispose();
        }
        HttpPool.Clear();
    }

    private sealed class StdioMcpSession(McpServerConfig config) : IDisposable
    {
        private readonly SemaphoreSlim gate = new(1, 1);
        private Process? proc;
        private StreamWriter? stdin;
        private StreamReader? stdout;
        private int nextId = 1;
        private bool initialized;
        private IReadOnlyList<McpToolSpec>? cachedTools;
        public DateTimeOffset LastUsedUtc { get; private set; } = DateTimeOffset.UtcNow;

        public async Task<string> ExecuteAsync(string toolName, string argsJson, CancellationToken ct)
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                LastUsedUtc = DateTimeOffset.UtcNow;
                await EnsureInitializedAsync(ct).ConfigureAwait(false);

                if (toolName == "__list_tools__")
                {
                    if (cachedTools is null)
                    {
                        var res = await SendRpcAsync("tools/list", new { }, ct).ConfigureAwait(false);
                        cachedTools = McpProtocol.ParseToolsList(res);
                    }
                    return $"Tools on {config.Id} ({cachedTools.Count}):\n" + McpProtocol.FormatToolsSummary(cachedTools);
                }

                var argsObj = JsonNode.Parse(string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson) ?? new JsonObject();
                var callRes = await SendRpcAsync("tools/call", new { name = toolName, arguments = argsObj }, ct).ConfigureAwait(false);
                return McpProtocol.ExtractCallText(callRes);
            }
            finally
            {
                gate.Release();
            }
        }

        private async Task EnsureInitializedAsync(CancellationToken ct)
        {
            if (initialized && proc is not null && !proc.HasExited) return;
            KillLocked();

            var psi = new ProcessStartInfo(config.Command)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
            };
            foreach (var arg in config.Args) psi.ArgumentList.Add(arg);

            if (!config.Env.ContainsKey("GEMINI_API_KEY"))
                psi.Environment.Remove("GEMINI_API_KEY");
            foreach (var (k, v) in config.Env)
                psi.Environment[k] = v;

            proc = Process.Start(psi) ?? throw new Miss($"Could not start MCP server '{config.Id}'.");
            proc.ErrorDataReceived += (_, _) => { };
            proc.BeginErrorReadLine();
            stdin = proc.StandardInput;
            stdout = proc.StandardOutput;

            var initParams = new
            {
                protocolVersion = "2024-11-05",
                capabilities = new { },
                clientInfo = new { name = "JARVIS", version = "2.1.0" },
            };
            await SendRpcAsync("initialize", initParams, ct, timeoutSec: 20).ConfigureAwait(false);
            var notify = McpProtocol.BuildNotification("notifications/initialized");
            await stdin.WriteLineAsync(notify.AsMemory(), ct).ConfigureAwait(false);
            await stdin.FlushAsync(ct).ConfigureAwait(false);
            initialized = true;
            cachedTools = null;
        }

        private async Task<JsonElement> SendRpcAsync(string method, object? @params, CancellationToken ct, int timeoutSec = 30)
        {
            if (stdin is null || stdout is null || proc is null || proc.HasExited)
                throw new Miss($"MCP server '{config.Id}' is not running.");

            var id = nextId++;
            var payload = McpProtocol.BuildRequest(id, method, @params);
            await stdin.WriteLineAsync(payload.AsMemory(), ct).ConfigureAwait(false);
            await stdin.FlushAsync(ct).ConfigureAwait(false);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSec));

            while (true)
            {
                var line = await stdout.ReadLineAsync(timeout.Token).ConfigureAwait(false);
                if (line is null) throw new Miss($"MCP server '{config.Id}' closed its output stream.");
                var trimmed = line.Trim();
                if (trimmed.Length == 0 || !trimmed.StartsWith('{')) continue;

                using var doc = JsonDocument.Parse(trimmed);
                var root = doc.RootElement;
                if (!root.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.Number || idEl.GetInt32() != id)
                    continue;
                if (root.TryGetProperty("error", out var errEl) && errEl.ValueKind == JsonValueKind.Object)
                {
                    var msg = errEl.TryGetProperty("message", out var m) ? m.GetString() : "RPC error";
                    throw new Miss($"MCP '{config.Id}' {method} error: {msg}");
                }
                if (root.TryGetProperty("result", out var resEl))
                    return resEl.Clone();
                return default;
            }
        }

        private void KillLocked()
        {
            initialized = false;
            cachedTools = null;
            try { stdin?.Dispose(); } catch { }
            try { stdout?.Dispose(); } catch { }
            if (proc is not null)
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                try { proc.Dispose(); } catch { }
                proc = null;
            }
            stdin = null;
            stdout = null;
        }

        public void Dispose()
        {
            KillLocked();
            gate.Dispose();
        }
    }

    private sealed class HttpMcpSession(McpServerConfig config)
    {
        private readonly SemaphoreSlim gate = new(1, 1);
        private int nextId = 1;
        private bool initialized;
        private string? sessionId;
        private IReadOnlyList<McpToolSpec>? cachedTools;
        public DateTimeOffset LastUsedUtc { get; private set; } = DateTimeOffset.UtcNow;

        public async Task<string> ExecuteAsync(string toolName, string argsJson, CancellationToken ct)
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                LastUsedUtc = DateTimeOffset.UtcNow;
                if (!initialized)
                {
                    var initParams = new
                    {
                        protocolVersion = "2024-11-05",
                        capabilities = new { },
                        clientInfo = new { name = "JARVIS", version = "2.1.0" },
                    };
                    await PostRpcAsync("initialize", initParams, ct).ConfigureAwait(false);
                    initialized = true;
                }

                if (toolName == "__list_tools__")
                {
                    if (cachedTools is null)
                    {
                        var res = await PostRpcAsync("tools/list", new { }, ct).ConfigureAwait(false);
                        cachedTools = McpProtocol.ParseToolsList(res);
                    }
                    return $"Tools on {config.Id} ({cachedTools.Count}):\n" + McpProtocol.FormatToolsSummary(cachedTools);
                }

                var argsObj = JsonNode.Parse(string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson) ?? new JsonObject();
                var callRes = await PostRpcAsync("tools/call", new { name = toolName, arguments = argsObj }, ct).ConfigureAwait(false);
                return McpProtocol.ExtractCallText(callRes);
            }
            finally
            {
                gate.Release();
            }
        }

        private async Task<JsonElement> PostRpcAsync(string method, object? @params, CancellationToken ct)
        {
            var id = nextId++;
            var body = McpProtocol.BuildRequest(id, method, @params);
            using var req = new HttpRequestMessage(HttpMethod.Post, config.Url)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            req.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
            if (!string.IsNullOrEmpty(sessionId))
                req.Headers.TryAddWithoutValidation("Mcp-Session-Id", sessionId);
            foreach (var (k, v) in config.Headers)
                req.Headers.TryAddWithoutValidation(k, v);

            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            if (resp.Headers.TryGetValues("Mcp-Session-Id", out var vals))
                sessionId = vals.FirstOrDefault() ?? sessionId;

            var respText = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                throw new Miss($"MCP HTTP '{config.Id}' returned {(int)resp.StatusCode}: {Native.Prefix(respText, 160)}");

            var json = McpProtocol.ExtractSseOrJsonPayload(respText)
                ?? throw new Miss($"MCP HTTP '{config.Id}' returned an unreadable response.");
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var errEl) && errEl.ValueKind == JsonValueKind.Object)
            {
                var msg = errEl.TryGetProperty("message", out var m) ? m.GetString() : "RPC error";
                throw new Miss($"MCP '{config.Id}' {method} error: {msg}");
            }
            return root.TryGetProperty("result", out var resEl) ? resEl.Clone() : default;
        }
    }
}
