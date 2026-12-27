using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>Structured MCP tool schema definition returned by <see cref="DirectMcpClient.FetchToolSchemasAsync(McpServerConfig, CancellationToken)"/>.</summary>
internal sealed record McpToolSchema(
    string Name,
    string Description,
    string ParametersSchemaJson,
    string InputSchemaSummary);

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

    public static IReadOnlyList<McpServerConfig> ListConfiguredServers() =>
        LoadConfigs().Where(c => !c.Disabled).ToList();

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
    /// Fetches structured MCP tool definitions (name, description, parameters JSON schema) from a configured server
    /// over its warm pooled stdio or HTTP session so <c>ToolIndexStore</c> can persist and search them locally.
    /// </summary>
    public static async Task<IReadOnlyList<McpToolSchema>> FetchToolSchemasAsync(McpServerConfig server, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(server);
        if (server.Disabled) return Array.Empty<McpToolSchema>();

        PruneIdle();

        if (server.Transport == "stdio")
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var session = StdioPool.GetOrAdd(server.Id, _ => new StdioMcpSession(server));
                if (!session.TryEnter())
                {
                    StdioPool.TryRemove(new KeyValuePair<string, StdioMcpSession>(server.Id, session));
                    continue;
                }
                try
                {
                    return await session.FetchToolSchemasEnteredAsync(ct).ConfigureAwait(false);
                }
                catch
                {
                    if (StdioPool.TryRemove(new KeyValuePair<string, StdioMcpSession>(server.Id, session)))
                        session.Dispose();
                    throw;
                }
                finally
                {
                    session.Exit();
                }
            }
        }

        if (server.Transport == "http")
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var session = HttpPool.GetOrAdd(server.Id, _ => new HttpMcpSession(server));
                if (!session.TryEnter())
                {
                    HttpPool.TryRemove(new KeyValuePair<string, HttpMcpSession>(server.Id, session));
                    continue;
                }
                try
                {
                    return await session.FetchToolSchemasEnteredAsync(ct).ConfigureAwait(false);
                }
                catch
                {
                    if (HttpPool.TryRemove(new KeyValuePair<string, HttpMcpSession>(server.Id, session)))
                        session.Dispose();
                    throw;
                }
                finally
                {
                    session.Exit();
                }
            }
        }

        return Array.Empty<McpToolSchema>();
    }

    public static Task<IReadOnlyList<McpToolSchema>> FetchToolSchemasAsync(string connectorId, CancellationToken ct)
    {
        var server = FindServer(connectorId);
        return server is null
            ? Task.FromResult<IReadOnlyList<McpToolSchema>>(Array.Empty<McpToolSchema>())
            : FetchToolSchemasAsync(server, ct);
    }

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
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var session = StdioPool.GetOrAdd(config.Id, _ => new StdioMcpSession(config));
                if (!session.TryEnter())
                {
                    StdioPool.TryRemove(new KeyValuePair<string, StdioMcpSession>(config.Id, session));
                    continue;
                }
                try
                {
                    var result = await session.ExecuteEnteredAsync(toolName, argsJson, ct).ConfigureAwait(false);
                    AppLog.Info("mcp-direct", $"done server={config.Id} tool={toolName} ms={sw.ElapsedMilliseconds}");
                    return Native.Prefix(result, 2400);
                }
                catch
                {
                    if (StdioPool.TryRemove(new KeyValuePair<string, StdioMcpSession>(config.Id, session)))
                        session.Dispose();
                    throw;
                }
                finally
                {
                    session.Exit();
                }
            }
        }

        if (config.Transport == "http")
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var session = HttpPool.GetOrAdd(config.Id, _ => new HttpMcpSession(config));
                if (!session.TryEnter())
                {
                    HttpPool.TryRemove(new KeyValuePair<string, HttpMcpSession>(config.Id, session));
                    continue;
                }
                try
                {
                    var result = await session.ExecuteEnteredAsync(toolName, argsJson, ct).ConfigureAwait(false);
                    AppLog.Info("mcp-direct", $"done server={config.Id} tool={toolName} ms={sw.ElapsedMilliseconds}");
                    return Native.Prefix(result, 2400);
                }
                finally
                {
                    session.Exit();
                }
            }
        }

        return null;
    }

    private static void PruneIdle()
    {
        var cutoff = DateTimeOffset.UtcNow - IdleTimeout;
        foreach (var (k, s) in StdioPool.ToArray())
        {
            if (s.TryDisposeIfIdle(cutoff))
                StdioPool.TryRemove(new KeyValuePair<string, StdioMcpSession>(k, s));
        }
        foreach (var (k, s) in HttpPool.ToArray())
        {
            if (s.TryDisposeIfIdle(cutoff))
                HttpPool.TryRemove(new KeyValuePair<string, HttpMcpSession>(k, s));
        }
    }

    public static void ShutdownAll()
    {
        foreach (var (k, s) in StdioPool.ToArray())
        {
            if (StdioPool.TryRemove(new KeyValuePair<string, StdioMcpSession>(k, s)))
                s.Dispose();
        }
        foreach (var (k, s) in HttpPool.ToArray())
        {
            if (HttpPool.TryRemove(new KeyValuePair<string, HttpMcpSession>(k, s)))
                s.Dispose();
        }
    }

    private static IReadOnlyList<McpToolSchema> ParseToolSchemas(JsonElement result)
    {
        var list = new List<McpToolSchema>();
        if (result.ValueKind != JsonValueKind.Object) return list;
        if (!result.TryGetProperty("tools", out var tools) || tools.ValueKind != JsonValueKind.Array) return list;

        var summaries = McpProtocol.ParseToolsList(result)
            .ToDictionary(t => t.Name, t => t.InputSchemaSummary, StringComparer.OrdinalIgnoreCase);

        foreach (var t in tools.EnumerateArray())
        {
            if (t.ValueKind != JsonValueKind.Object) continue;
            var name = t.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String ? (nEl.GetString() ?? "") : "";
            if (name.Length == 0) continue;
            var rawDesc = t.TryGetProperty("description", out var dEl) && dEl.ValueKind == JsonValueKind.String ? (dEl.GetString() ?? "") : "";
            var desc = Native.Prefix(rawDesc.Replace('\r', ' ').Replace('\n', ' ').Trim(), 240);
            var schemaJson = t.TryGetProperty("inputSchema", out var sEl) && sEl.ValueKind == JsonValueKind.Object
                ? sEl.GetRawText()
                : "{}";
            var summary = summaries.TryGetValue(name, out var sum) ? sum : "";
            list.Add(new McpToolSchema(name, desc, schemaJson, summary));
        }
        return list;
    }

    private sealed class StdioMcpSession(McpServerConfig config) : IDisposable
    {
        private readonly object lifeGate = new();
        private readonly SemaphoreSlim gate = new(1, 1);
        private Process? proc;
        private StreamWriter? stdin;
        private StreamReader? stdout;
        private int nextId = 1;
        private bool initialized;
        private int activeUsers;
        private bool draining;
        private bool gateDisposed;
        private IReadOnlyList<McpToolSpec>? cachedTools;
        private IReadOnlyList<McpToolSchema>? cachedSchemas;
        private long lastUsedTicks = DateTimeOffset.UtcNow.UtcTicks;

        public DateTimeOffset LastUsedUtc => new(Interlocked.Read(ref lastUsedTicks), TimeSpan.Zero);

        public bool TryEnter()
        {
            lock (lifeGate)
            {
                if (draining) return false;
                activeUsers++;
                return true;
            }
        }

        public void Exit()
        {
            bool shouldFinalize = false;
            lock (lifeGate)
            {
                if (activeUsers > 0) activeUsers--;
                if (draining && activeUsers == 0 && !gateDisposed)
                {
                    gateDisposed = true;
                    shouldFinalize = true;
                }
            }
            if (shouldFinalize)
            {
                KillLocked();
                try { gate.Dispose(); } catch { }
            }
        }

        public bool TryDisposeIfIdle(DateTimeOffset cutoff)
        {
            lock (lifeGate)
            {
                if (draining) return true;
                if (activeUsers > 0 || LastUsedUtc >= cutoff) return false;
                if (!gate.Wait(0)) return false;
                draining = true;
                gateDisposed = true;
            }
            try
            {
                KillLocked();
            }
            finally
            {
                try { gate.Release(); } catch { }
                try { gate.Dispose(); } catch { }
            }
            return true;
        }

        public async Task<IReadOnlyList<McpToolSchema>> FetchToolSchemasEnteredAsync(CancellationToken ct)
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                Touch();
                await EnsureInitializedAsync(ct).ConfigureAwait(false);
                if (cachedSchemas is null)
                {
                    var res = await SendRpcAsync("tools/list", new { }, ct).ConfigureAwait(false);
                    cachedTools = McpProtocol.ParseToolsList(res);
                    cachedSchemas = ParseToolSchemas(res);
                }
                return cachedSchemas;
            }
            finally
            {
                gate.Release();
            }
        }

        public async Task<string> ExecuteEnteredAsync(string toolName, string argsJson, CancellationToken ct)
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                Touch();
                await EnsureInitializedAsync(ct).ConfigureAwait(false);

                if (toolName == "__list_tools__")
                {
                    if (cachedTools is null)
                    {
                        var res = await SendRpcAsync("tools/list", new { }, ct).ConfigureAwait(false);
                        cachedTools = McpProtocol.ParseToolsList(res);
                        cachedSchemas = ParseToolSchemas(res);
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

        private void Touch() => Interlocked.Exchange(ref lastUsedTicks, DateTimeOffset.UtcNow.UtcTicks);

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
                clientInfo = new { name = "JARVIS", version = "4.0.0" },
            };
            await SendRpcAsync("initialize", initParams, ct, timeoutSec: 20).ConfigureAwait(false);
            var notify = McpProtocol.BuildNotification("notifications/initialized");
            await stdin.WriteLineAsync(notify.AsMemory(), ct).ConfigureAwait(false);
            await stdin.FlushAsync(ct).ConfigureAwait(false);
            initialized = true;
            cachedTools = null;
            cachedSchemas = null;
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

                JsonDocument doc;
                try
                {
                    doc = JsonDocument.Parse(trimmed);
                }
                catch (JsonException)
                {
                    // Ignore non-JSON stdout diagnostics that happen to start with '{'.
                    continue;
                }

                using (doc)
                {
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
        }

        private void KillLocked()
        {
            initialized = false;
            cachedTools = null;
            cachedSchemas = null;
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
            bool disposeNow = false;
            Process? procToKill = null;
            lock (lifeGate)
            {
                draining = true;
                if (activeUsers == 0 && !gateDisposed)
                {
                    gateDisposed = true;
                    disposeNow = true;
                }
                else
                {
                    procToKill = proc;
                }
            }

            if (disposeNow)
            {
                KillLocked();
                try { gate.Dispose(); } catch { }
            }
            else if (procToKill is not null)
            {
                // Interrupt blocked stdio read; Exit() will release handles and gate cleanly.
                try { if (!procToKill.HasExited) procToKill.Kill(entireProcessTree: true); } catch { }
            }
        }
    }

    private sealed class HttpMcpSession(McpServerConfig config) : IDisposable
    {
        private readonly object lifeGate = new();
        private readonly SemaphoreSlim gate = new(1, 1);
        private int nextId = 1;
        private bool initialized;
        private string? sessionId;
        private int activeUsers;
        private bool draining;
        private bool gateDisposed;
        private IReadOnlyList<McpToolSpec>? cachedTools;
        private IReadOnlyList<McpToolSchema>? cachedSchemas;
        private long lastUsedTicks = DateTimeOffset.UtcNow.UtcTicks;

        public DateTimeOffset LastUsedUtc => new(Interlocked.Read(ref lastUsedTicks), TimeSpan.Zero);

        public bool TryEnter()
        {
            lock (lifeGate)
            {
                if (draining) return false;
                activeUsers++;
                return true;
            }
        }

        public void Exit()
        {
            bool shouldDisposeGate = false;
            lock (lifeGate)
            {
                if (activeUsers > 0) activeUsers--;
                if (draining && activeUsers == 0 && !gateDisposed)
                {
                    gateDisposed = true;
                    shouldDisposeGate = true;
                }
            }
            if (shouldDisposeGate)
            {
                try { gate.Dispose(); } catch { }
            }
        }

        public bool TryDisposeIfIdle(DateTimeOffset cutoff)
        {
            lock (lifeGate)
            {
                if (draining) return true;
                if (activeUsers > 0 || LastUsedUtc >= cutoff) return false;
                if (!gate.Wait(0)) return false;
                draining = true;
                gateDisposed = true;
            }
            try { gate.Release(); } catch { }
            try { gate.Dispose(); } catch { }
            return true;
        }

        public async Task<IReadOnlyList<McpToolSchema>> FetchToolSchemasEnteredAsync(CancellationToken ct)
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                Touch();
                await EnsureInitializedLockedAsync(ct).ConfigureAwait(false);
                if (cachedSchemas is null)
                {
                    var res = await PostRpcWithReinitAsync("tools/list", new { }, ct).ConfigureAwait(false);
                    cachedTools = McpProtocol.ParseToolsList(res);
                    cachedSchemas = ParseToolSchemas(res);
                }
                return cachedSchemas;
            }
            finally
            {
                gate.Release();
            }
        }

        public async Task<string> ExecuteEnteredAsync(string toolName, string argsJson, CancellationToken ct)
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                Touch();
                await EnsureInitializedLockedAsync(ct).ConfigureAwait(false);

                if (toolName == "__list_tools__")
                {
                    if (cachedTools is null)
                    {
                        var res = await PostRpcWithReinitAsync("tools/list", new { }, ct).ConfigureAwait(false);
                        cachedTools = McpProtocol.ParseToolsList(res);
                        cachedSchemas = ParseToolSchemas(res);
                    }
                    return $"Tools on {config.Id} ({cachedTools.Count}):\n" + McpProtocol.FormatToolsSummary(cachedTools);
                }

                var argsObj = JsonNode.Parse(string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson) ?? new JsonObject();
                var callRes = await PostRpcWithReinitAsync("tools/call", new { name = toolName, arguments = argsObj }, ct).ConfigureAwait(false);
                return McpProtocol.ExtractCallText(callRes);
            }
            finally
            {
                gate.Release();
            }
        }

        private void Touch() => Interlocked.Exchange(ref lastUsedTicks, DateTimeOffset.UtcNow.UtcTicks);

        private async Task EnsureInitializedLockedAsync(CancellationToken ct)
        {
            if (initialized) return;
            var initParams = new
            {
                protocolVersion = "2024-11-05",
                capabilities = new { },
                clientInfo = new { name = "JARVIS", version = "4.0.0" },
            };
            var (_, status, body) = await PostRpcCoreAsync("initialize", initParams, ct).ConfigureAwait(false);
            if (status < 200 || status >= 300)
                throw new Miss($"MCP HTTP '{config.Id}' initialize returned {status}: {Native.Prefix(body, 160)}");

            await PostNotificationAsync("notifications/initialized", ct).ConfigureAwait(false);
            initialized = true;
        }

        private async Task<JsonElement> PostRpcWithReinitAsync(string method, object? @params, CancellationToken ct)
        {
            var (result, status, body) = await PostRpcCoreAsync(method, @params, ct).ConfigureAwait(false);
            if ((status == (int)HttpStatusCode.BadRequest || status == (int)HttpStatusCode.NotFound)
                && (!string.IsNullOrEmpty(sessionId) || initialized))
            {
                // Stale Mcp-Session-Id: evict session state and re-initialize once.
                AppLog.Info("mcp-direct", $"HTTP {status} from '{config.Id}', evicting stale session and re-initializing");
                sessionId = null;
                initialized = false;
                cachedTools = null;
                cachedSchemas = null;
                await EnsureInitializedLockedAsync(ct).ConfigureAwait(false);
                (result, status, body) = await PostRpcCoreAsync(method, @params, ct).ConfigureAwait(false);
            }

            if (status < 200 || status >= 300)
                throw new Miss($"MCP HTTP '{config.Id}' returned {status}: {Native.Prefix(body, 160)}");
            return result;
        }

        private async Task PostNotificationAsync(string method, CancellationToken ct)
        {
            try
            {
                var body = McpProtocol.BuildNotification(method);
                using var req = BuildRequestMessage(body);
                using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
                if (resp.Headers.TryGetValues("Mcp-Session-Id", out var vals))
                    sessionId = vals.FirstOrDefault() ?? sessionId;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e)
            {
                AppLog.Info("mcp-direct", $"notifications/initialized warning for '{config.Id}': {e.Message}");
            }
        }

        private async Task<(JsonElement Result, int StatusCode, string RawBody)> PostRpcCoreAsync(string method, object? @params, CancellationToken ct)
        {
            var id = nextId++;
            var body = McpProtocol.BuildRequest(id, method, @params);
            using var req = BuildRequestMessage(body);
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            if (resp.Headers.TryGetValues("Mcp-Session-Id", out var vals))
                sessionId = vals.FirstOrDefault() ?? sessionId;

            var status = (int)resp.StatusCode;
            var respText = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return (default, status, respText);

            var json = McpProtocol.ExtractSseOrJsonPayload(respText)
                ?? throw new Miss($"MCP HTTP '{config.Id}' returned an unreadable response.");
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var errEl) && errEl.ValueKind == JsonValueKind.Object)
            {
                var msg = errEl.TryGetProperty("message", out var m) ? m.GetString() : "RPC error";
                throw new Miss($"MCP '{config.Id}' {method} error: {msg}");
            }
            var res = root.TryGetProperty("result", out var resEl) ? resEl.Clone() : default;
            return (res, status, respText);
        }

        private HttpRequestMessage BuildRequestMessage(string jsonBody)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, config.Url)
            {
                Content = new StringContent(jsonBody, Encoding.UTF8, "application/json"),
            };
            req.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
            if (!string.IsNullOrEmpty(sessionId))
                req.Headers.TryAddWithoutValidation("Mcp-Session-Id", sessionId);
            foreach (var (k, v) in config.Headers)
                req.Headers.TryAddWithoutValidation(k, v);
            return req;
        }

        public void Dispose()
        {
            bool disposeNow = false;
            lock (lifeGate)
            {
                draining = true;
                if (activeUsers == 0 && !gateDisposed)
                {
                    gateDisposed = true;
                    disposeNow = true;
                }
            }
            if (disposeNow)
            {
                try { gate.Dispose(); } catch { }
            }
        }
    }
}
