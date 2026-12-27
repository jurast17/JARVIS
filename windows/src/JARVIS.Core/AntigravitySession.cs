using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace JARVIS.Core;

/// <summary>A selectable model option surfaced by a brain provider.</summary>
public sealed record BrainModelOption(string Id, string Label);

/// <summary>Provider capabilities and metadata so UI and engine stay decoupled from hardcoded provider names.</summary>
public sealed record BrainCapabilities(
    string ProviderName,
    string ShortName,
    bool SupportsPictures,
    bool UsesApiKey,
    string InstallHint,
    string SignInHint,
    IReadOnlyList<BrainModelOption> FastModels,
    IReadOnlyList<BrainModelOption> StrongModels);

/// <summary>
/// A warm <c>agy.exe acp</c> process running on the owner's own Antigravity cloud login (no API key).
/// Speaks Agent Client Protocol (JSON-RPC 2.0 over stdio), enabling native multimodal JPEG vision,
/// dynamic model selection via <c>session/set_model</c>, and zero-respawn session rotation via
/// <c>session/close</c> + <c>session/new</c>.
/// Uses a scoped no-tools custom agent (<c>jarvis-brain</c>) with <c>excludeDefaultComponents: true</c>,
/// <c>--include-default-customizations=false</c>, and rejects any tool or permission request immediately.
/// </summary>
public sealed class AntigravitySession : IBrain, IDisposable
{
    public const string AgentName = "jarvis-brain";
    public const string HeadlessAgentName = "jarvis-lite";
    public const string DefaultFastModel = "gemini-4-hydrogen-low";
    public const string DefaultStrongModel = "gemini-4-neon-medium";
    public const int MaxTurns = 64;
    public const int MaxPicturesPerSession = 12;

    public const string InstallText =
        "Antigravity CLI (agy.exe) is not installed. Install Antigravity CLI, run agy login, then click Check again.";
    public const string SignInText =
        "Open a terminal, run agy login to sign in with your Google account, then try again.";

    public static readonly IReadOnlyList<BrainModelOption> FastModels = new[]
    {
        new BrainModelOption("gemini-4-hydrogen-low", "Gemini 4 Hydrogen (Low)"),
        new BrainModelOption("gemini-4-hydrogen-medium", "Gemini 4 Hydrogen (Medium)"),
        new BrainModelOption("gemini-helium-low", "Gemini Helium (Low)"),
        new BrainModelOption("gemini-4-carbon-low", "Gemini 4 Carbon (Low)"),
    };

    public static readonly IReadOnlyList<BrainModelOption> StrongModels = new[]
    {
        new BrainModelOption("gemini-4-neon-medium", "Gemini 4 Neon (Medium)"),
        new BrainModelOption("gemini-4-neon-high", "Gemini 4 Neon (High)"),
        new BrainModelOption("gemini-4-neon-xhigh", "Gemini 4 Neon (XHigh)"),
        new BrainModelOption("gemini-pro-orchestrator-neon", "Orchestrator (Neon)"),
        new BrainModelOption("gemini-4-carbon-high", "Gemini 4 Carbon (High)"),
        new BrainModelOption("gemini-4-carbon-medium", "Gemini 4 Carbon (Medium)"),
        new BrainModelOption("claude-opus-5-5-high", "Claude Opus 5.5 (High)"),
        new BrainModelOption("claude-sonnet-5-5-high", "Claude Sonnet 5.5 (High)"),
    };

    public static readonly BrainCapabilities Capabilities = new(
        ProviderName: "Antigravity (Gemini Cloud)",
        ShortName: "Antigravity",
        SupportsPictures: true,
        UsesApiKey: false,
        InstallHint: InstallText,
        SignInHint: SignInText,
        FastModels: FastModels,
        StrongModels: StrongModels);

    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly object FileGate = new();
    private static readonly HashSet<string> DroppedEnvVars = new(StringComparer.OrdinalIgnoreCase)
    {
        "GEMINI_API_KEY",
        "GOOGLE_API_KEY",
        "GOOGLE_GENAI_USE_VERTEXAI",
        "GOOGLE_APPLICATION_CREDENTIALS",
        "VERTEX_PROJECT",
        "OPENAI_API_KEY",
        "ANTHROPIC_API_KEY",
    };

    private sealed class Request
    {
        public required string Turn { get; init; }
        public Glimpse? Picture { get; init; }
        public Action<string>? OnDelta { get; init; }
        public required ChannelWriter<string> Out { get; init; }
        public bool Finish(Exception? error = null) => error is null ? Out.TryComplete() : Out.TryComplete(error);
    }

    /// <summary>Outcome of parsing a single JSON-RPC line emitted by <c>agy acp</c>.</summary>
    public sealed record AcpOutcome
    {
        public bool Ignored { get; init; }
        public bool Complete { get; init; }
        public bool Heartbeat { get; init; }
        public bool Fatal { get; init; }
        public string? Diagnostic { get; init; }
        public string? Delta { get; init; }
        public long? RejectRequestId { get; init; }
        public long? ResponseId { get; init; }
        public JsonObject? Result { get; init; }
        public BrainError? Error { get; init; }
    }

    private readonly object gate = new();
    private readonly string model;
    private string activeModel;
    private string appliedModel = "";
    private readonly bool quick;
    private readonly string folder;
    private readonly string system;
    private readonly string agentName;
    private readonly string? executableOverride;
    private readonly List<Request> waiting = new();
    private readonly Dictionary<long, TaskCompletionSource<JsonObject>> pendingRpc = new();
    private Process? process;
    private StreamWriter? input;
    private string? sessionId;
    private long nextRpcId = 1;
    private long? activePromptId;
    private Reply parser = new();
    private int turns, turnId, pictureCount;
    private long lastWord = Environment.TickCount64;
    private Request? reply;
    private bool busy, pictured, stale, rotating;
    private Tail errors = new();

    /// <summary>Set by the app to write short diagnostics (never the owner's words) to its log.</summary>
    public static Action<string>? Diagnostics { get; set; }

    public string Model => model;
    public string ActiveModel { get { lock (gate) return activeModel; } }
    public int SessionTurns { get { lock (gate) return turns; } }
    public int SessionPictures { get { lock (gate) return pictureCount; } }

    public void UseModel(string modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId)) return;
        lock (gate) activeModel = modelId.Trim();
    }

    public AntigravitySession(
        string model,
        bool quick,
        string folder,
        IEnumerable<string>? apps = null,
        string? executable = null,
        string? systemPromptOverride = null,
        string? agentNameOverride = null)
    {
        var fallback = quick ? DefaultFastModel : DefaultStrongModel;
        this.model = string.IsNullOrWhiteSpace(model) ? fallback : model.Trim();
        activeModel = this.model;
        this.quick = quick;
        this.folder = folder;
        executableOverride = executable;
        agentName = string.IsNullOrWhiteSpace(agentNameOverride) ? AgentName : agentNameOverride.Trim();
        system = !string.IsNullOrWhiteSpace(systemPromptOverride)
            ? systemPromptOverride
            : Prompt.Instructions(apps ?? Array.Empty<string>());
    }

    /// <summary>Creates a lightweight persistent headless text/translation session backed by <see cref="Prompt.HeadlessLiteSystem"/>.</summary>
    public static AntigravitySession CreateHeadlessLite(string model, string folder, string? executable = null) =>
        new(model, quick: true, folder, apps: null, executable: executable, systemPromptOverride: Prompt.HeadlessLiteSystem, agentNameOverride: HeadlessAgentName);

    // ---- Finding agy.exe (passive check, never spawns agy) ------------------------------------------------------

    public static List<string> Candidates(string home, string? pathVar, char separator = ';', string? localAppData = null, Func<string, string?>? env = null)
    {
        var list = new List<string>();
        if (!string.IsNullOrEmpty(localAppData)) list.Add(Path.Combine(localAppData, "agy", "bin", "agy.exe"));
        if (!string.IsNullOrEmpty(home)) list.Add(Path.Combine(home, ".local", "bin", "agy.exe"));
        if (!string.IsNullOrEmpty(localAppData)) list.Add(Path.Combine(localAppData, "Microsoft", "WinGet", "Links", "agy.exe"));
        foreach (var dir in ClaudeSession.PathDirs(pathVar, separator, env)) list.Add(Path.Combine(dir, "agy.exe"));
        return list.Distinct().ToList();
    }

    public static string? Locate(string home, string? pathVar, Func<string, bool> exists, char separator = ';', string? localAppData = null, Func<string, string?>? env = null) =>
        Candidates(home, pathVar, separator, localAppData, env).FirstOrDefault(exists);

    public static string? Executable()
    {
        var home = Environment.GetEnvironmentVariable("USERPROFILE");
        if (string.IsNullOrEmpty(home)) home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (string.IsNullOrEmpty(local)) local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Locate(home, Environment.GetEnvironmentVariable("PATH"), File.Exists, Path.PathSeparator, local, Environment.GetEnvironmentVariable);
    }

    // ---- Zero-API-key auth boundary -----------------------------------------------------------------------------

    /// <summary>Drops ambient API-key and provider-override variables so dev keys cannot hijack the cloud login.</summary>
    public static bool Drops(string key) => DroppedEnvVars.Contains(key);

    // ---- Error classification (quota, auth, model availability) -------------------------------------------------

    public static readonly IReadOnlyList<string> StrongFailoverOrder = new[]
    {
        "gemini-4-neon-xhigh",
        "claude-opus-5-5-high",
        "gemini-4-neon-high",
        "claude-sonnet-5-5-high",
        "gemini-4-neon-medium",
        "gemini-4-carbon-high",
        "gemini-4-hydrogen-medium",
    };

    public static readonly IReadOnlyList<string> FastFailoverOrder = new[]
    {
        "gemini-4-hydrogen-low",
        "gemini-helium-low",
        "gemini-4-carbon-low",
        "gemini-4-hydrogen-medium",
        "claude-sonnet-5-5-high",
    };

    public static bool IsQuotaError(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var lower = raw.ToLowerInvariant();
        return lower.Contains("quota") || lower.Contains("rate limit") || lower.Contains("429")
            || lower.Contains("resource_exhausted") || lower.Contains("capacity")
            || lower.Contains("credit") || lower.Contains("limit reached")
            || lower.Contains("exhausted") || lower.Contains("cooldown");
    }

    /// <summary>Ordered cross-pool failover candidates (Gemini &lt;-&gt; Claude) excluding the exhausted model.</summary>
    public static IReadOnlyList<string> FailoverChain(string currentModel, bool strong)
    {
        var source = strong ? StrongFailoverOrder : FastFailoverOrder;
        return source.Where(m => !string.Equals(m, currentModel, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public static string ClassifyError(string raw, int? exitCode = null)
    {
        var cleaned = Core.Text.Prefix((raw ?? "").Trim(), 220);
        var code = exitCode is { } c ? $" (exit code {c})" : "";
        var lower = cleaned.ToLowerInvariant();

        if (IsQuotaError(cleaned))
            return "Antigravity reached its quota or rate limit. Wait a bit or pick another Gemini model in Settings.";

        if (lower.Contains("login") || lower.Contains("log in") || lower.Contains("sign in") || lower.Contains("signed in")
            || lower.Contains("auth") || lower.Contains("unauthenticated") || lower.Contains("token expired")
            || lower.Contains("credential"))
            return $"Antigravity needs sign-in{code}. " + SignInText;

        if (lower.Contains("not recognized") || lower.Contains("unknown model") || lower.Contains("not available")
            || lower.Contains("model_not_found") || lower.Contains("invalid model"))
            return "The selected Gemini model is not available right now. Pick another model in Settings.";

        if (cleaned.Length == 0)
            return $"Antigravity stopped{code}. " + SignInText;

        return $"Antigravity stopped{code}: {cleaned}";
    }

    // ---- Timing -------------------------------------------------------------------------------------------------

    public static int Limit(bool quick, int turns, bool picture = false) =>
        (quick ? (turns <= 1 ? 50_000 : 35_000) : 70_000) + (picture ? 20_000 : 0);

    // ---- Custom agent & strict settings files -------------------------------------------------------------------

    public static string AgentFilePath(string folder, string agentName = AgentName) =>
        Path.Combine(folder, ".agents", "agents", agentName + ".md");
    public static string SettingsFilePath(string folder) => Path.Combine(folder, "settings.strict.json");

    public static string BuildAgentMarkdown(string instructions, string agentName = AgentName) =>
        "---\n" +
        $"name: {agentName}\n" +
        "description: \"JARVIS desktop action planner (text-only, no tools).\"\n" +
        "mainAgent: true\n" +
        "subagent: false\n" +
        "tools: []\n" +
        "excludeDefaultComponents: true\n" +
        "---\n\n" +
        "Never call any tools, MCP tools, or functions. Output only JARVIS action lines as plain text.\n\n" +
        instructions.Trim() + "\n";

    public const string StrictSettingsJson = "{\"toolPermission\":\"strict\",\"permissions\":{\"deny\":[\"*\"]}}\n";

    public static (string AgentPath, string SettingsPath) WriteRuntimeFiles(string folder, string instructions, string agentName = AgentName)
    {
        var agentPath = AgentFilePath(folder, agentName);
        var settingsPath = SettingsFilePath(folder);
        var utf8 = new UTF8Encoding(false);
        lock (FileGate)
        {
            Directory.CreateDirectory(Path.Combine(folder, ".git"));
            Directory.CreateDirectory(Path.GetDirectoryName(agentPath)!);
            WriteIfChanged(agentPath, BuildAgentMarkdown(instructions, agentName), utf8);
            WriteIfChanged(settingsPath, StrictSettingsJson, utf8);
        }
        return (agentPath, settingsPath);
    }

    private static void WriteIfChanged(string path, string content, Encoding encoding)
    {
        if (File.Exists(path) && File.ReadAllText(path, encoding) == content) return;
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, content, encoding);
        File.Move(temp, path, true);
    }

    // ---- ACP JSON-RPC builders & parser -------------------------------------------------------------------------

    /// <summary>Builds the ACP <c>session/prompt</c> content array, attaching the JPEG screenshot when present.</summary>
    public static JsonArray BuildPromptBlocks(string turn, Glimpse? picture)
    {
        var blocks = new JsonArray();
        if (picture is { } g)
        {
            blocks.Add(new JsonObject
            {
                ["type"] = "image",
                ["mimeType"] = "image/jpeg",
                ["data"] = g.Base64,
            });
        }
        blocks.Add(new JsonObject
        {
            ["type"] = "text",
            ["text"] = turn,
        });
        return blocks;
    }

    public static AcpOutcome ParseAcpMessage(string raw, long? activePromptId)
    {
        JsonNode? node;
        try { node = JsonNode.Parse(raw); }
        catch (JsonException) { return new AcpOutcome { Ignored = true }; }
        if (node is not JsonObject msg) return new AcpOutcome { Ignored = true };

        var method = (string?)msg["method"];
        var hasId = msg["id"] is JsonValue idVal && idVal.TryGetValue<long>(out var parsedId)
            ? (true, parsedId)
            : (false, 0L);

        // Server-initiated request (e.g., session/request_permission): reject and abort immediately.
        if (method is not null && hasId.Item1)
        {
            return new AcpOutcome
            {
                RejectRequestId = hasId.Item2,
                Fatal = true,
                Diagnostic = $"blocked acp server request: {method}",
                Error = new BrainError("Antigravity tried to run a tool outside JARVIS safety controls, so I stopped."),
            };
        }

        // Notification: session/update carries streaming text deltas and tool notifications.
        if (method == "session/update")
        {
            var update = (msg["params"] as JsonObject)?["update"] as JsonObject;
            if (update is null) return new AcpOutcome { Ignored = true, Heartbeat = true };
            var kind = (string?)update["sessionUpdate"];
            if (kind is "tool_call" or "tool_call_update")
            {
                return new AcpOutcome
                {
                    Fatal = true,
                    Diagnostic = $"blocked acp tool update: {kind}",
                    Error = new BrainError("Antigravity tried to run a tool outside JARVIS safety controls, so I stopped."),
                };
            }
            if (kind == "agent_message_chunk")
            {
                var content = update["content"] as JsonObject;
                if ((string?)content?["type"] == "text" && (string?)content?["text"] is { Length: > 0 } text)
                    return new AcpOutcome { Delta = text, Heartbeat = true };
            }
            return new AcpOutcome { Ignored = true, Heartbeat = true };
        }

        // JSON-RPC response matching an RPC id.
        if (hasId.Item1)
        {
            var id = hasId.Item2;
            var errObj = msg["error"] as JsonObject;
            var resObj = msg["result"] as JsonObject;
            BrainError? err = null;
            if (errObj is not null)
            {
                var why = (string?)errObj["message"] ?? "request failed";
                err = new BrainError(ClassifyError(why, null));
            }
            return new AcpOutcome
            {
                ResponseId = id,
                Complete = activePromptId is { } active && id == active,
                Result = resObj,
                Error = err,
                Heartbeat = true,
            };
        }

        return new AcpOutcome { Ignored = true };
    }

    // ---- IBrain -------------------------------------------------------------------------------------------------

    /// <summary>Starts <c>agy acp</c> and completes initialize + session/new + session/set_model without spending an LLM inference turn.</summary>
    public async Task EnsureReadyAsync(CancellationToken cancellationToken = default)
    {
        bool needStart, needRotate;
        lock (gate)
        {
            if (busy || rotating) return;
            needStart = process is null || process.HasExited || input is null;
            needRotate = !needStart && (sessionId is null || stale || turns >= MaxTurns || pictureCount >= MaxPicturesPerSession);
            if (!needStart && !needRotate) return;
            rotating = true;
        }
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (needStart)
            {
                StartProcess();
                await HandshakeAsync().ConfigureAwait(false);
            }
            else
            {
                await RotateSessionAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            lock (gate) rotating = false;
            _ = PumpAsync();
        }
    }

    public void Warm()
    {
        _ = Task.Run(async () =>
        {
            try { await EnsureReadyAsync().ConfigureAwait(false); }
            catch { }
        });
    }

    public IAsyncEnumerable<string> Lines(string turn, Glimpse? picture = null, CancellationToken cancellationToken = default) =>
        Lines(turn, picture, null, cancellationToken);

    /// <summary>
    /// Plans one turn, optionally delivering raw streaming text deltas to <paramref name="onDelta"/>
    /// strictly before completed lines are yielded (enabling live clause-by-clause TTS streaming).
    /// </summary>
    public async IAsyncEnumerable<string> Lines(string turn, Glimpse? picture, Action<string>? onDelta, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var channel = Channel.CreateUnbounded<string>();
        var request = new Request { Turn = turn, Picture = picture, OnDelta = onDelta, Out = channel.Writer };
        lock (gate) { waiting.Add(request); _ = PumpAsync(); }
        using var registration = cancellationToken.Register(() => Cancel(request, cancellationToken));
        await foreach (var line in channel.Reader.ReadAllAsync(CancellationToken.None)) yield return line;
    }

    private void Cancel(Request request, CancellationToken token)
    {
        string? cancelSession = null;
        StreamWriter? writer = null;
        lock (gate)
        {
            if (waiting.Remove(request))
            {
                request.Finish(new OperationCanceledException(token));
                return;
            }
            if (ReferenceEquals(reply, request))
            {
                cancelSession = sessionId;
                writer = input;
                // Mark stale so the next turn rotates to a clean session inside the same warm agy process.
                stale = true;
                activePromptId = null;
                reply = null;
                busy = false;
                parser = new Reply();
            }
        }
        if (cancelSession is not null && writer is not null)
        {
            try
            {
                var notify = new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["method"] = "session/cancel",
                    ["params"] = new JsonObject { ["sessionId"] = cancelSession },
                };
                lock (gate)
                {
                    if (ReferenceEquals(input, writer))
                    {
                        writer.Write(notify.ToJsonString(Json) + "\n");
                        writer.Flush();
                    }
                }
            }
            catch { }
        }
        request.Finish(new OperationCanceledException(token));
        _ = PumpAsync();
    }

    public void Stop() { lock (gate) Teardown(null); }

    public void Dispose() => Stop();

    /// <summary>Marks the current session stale so the next turn rotates cleanly inside the same warm agy process (dropping old screenshots).</summary>
    public void Forget()
    {
        lock (gate)
        {
            if (!pictured && turns == 0) return;
            stale = true;
        }
    }

    /// <summary>Evaluates whether an idle session should rotate. Never force-rotates 0-picture text sessions when <paramref name="maxPictures"/> &lt;= 0.</summary>
    public static bool ShouldRotate(bool stale, int pictureCount, int maxPictures, int turns)
    {
        if (stale || turns >= MaxTurns) return true;
        if (pictureCount <= 0) return false;
        return maxPictures <= 0 ? pictureCount > 0 : pictureCount >= maxPictures;
    }

    /// <summary>Pre-rotates a heavy/stale session in the background while idle so the next user turn never waits ~2s.</summary>
    public void RotateIfHeavy(int maxPictures = 4)
    {
        lock (gate)
        {
            if (process is null || process.HasExited || input is null || busy || rotating || sessionId is null) return;
            if (!ShouldRotate(stale, pictureCount, maxPictures, turns)) return;
            rotating = true;
        }
        _ = Task.Run(async () =>
        {
            try { await RotateSessionAsync().ConfigureAwait(false); }
            catch (Exception e) { Diagnostics?.Invoke("idle rotate failed: " + e.Message); }
            finally
            {
                lock (gate) rotating = false;
                _ = PumpAsync();
            }
        });
    }

    // ---- Internals ----------------------------------------------------------------------------------------------

    private static void Kill(Process? p)
    {
        if (p is null) return;
        try { if (!p.HasExited) p.Kill(true); } catch { }
    }

    private Task PumpAsync()
    {
        Request req;
        bool needStart, needRotate;
        lock (gate)
        {
            if (busy || rotating || waiting.Count == 0) return Task.CompletedTask;
            req = waiting[0];
            waiting.RemoveAt(0);
            busy = true;
            reply = req;
            parser = new Reply();
            needStart = process is null || process.HasExited || input is null;
            needRotate = !needStart && (sessionId is null || stale || turns >= MaxTurns || pictureCount >= MaxPicturesPerSession);
            if (needStart || needRotate) rotating = true;
        }
        return Task.Run(async () =>
        {
            try
            {
                if (needStart)
                {
                    StartProcess();
                    await HandshakeAsync().ConfigureAwait(false);
                }
                else if (needRotate)
                {
                    await RotateSessionAsync().ConfigureAwait(false);
                }

                long promptId;
                int myTurnId;
                string sid;
                string desiredModel;
                bool needSetModel;
                StreamWriter writer;
                lock (gate)
                {
                    rotating = false;
                    if (!ReferenceEquals(reply, req)) return;
                    if (sessionId is null || input is null) throw new BrainError("Antigravity session is not ready.");
                    sid = sessionId;
                    writer = input;
                    desiredModel = activeModel;
                    needSetModel = !string.Equals(appliedModel, desiredModel, StringComparison.Ordinal);
                }
                if (needSetModel)
                {
                    await RpcAsync("session/set_model", new JsonObject
                    {
                        ["sessionId"] = sid,
                        ["modelId"] = desiredModel,
                    }, 15_000).ConfigureAwait(false);
                    lock (gate) appliedModel = desiredModel;
                    Diagnostics?.Invoke($"acp model={desiredModel}");
                }
                lock (gate)
                {
                    if (!ReferenceEquals(reply, req) || !ReferenceEquals(input, writer) || sessionId is null) return;
                    sid = sessionId;
                    turns++;
                    myTurnId = ++turnId;
                    lastWord = Environment.TickCount64;
                    if (req.Picture is not null) { pictured = true; pictureCount++; }
                    promptId = nextRpcId++;
                    activePromptId = promptId;
                }
                Watch(myTurnId, req.Picture is not null);
                var payload = new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = promptId,
                    ["method"] = "session/prompt",
                    ["params"] = new JsonObject
                    {
                        ["sessionId"] = sid,
                        ["prompt"] = BuildPromptBlocks(req.Turn, req.Picture),
                    },
                };
                lock (gate)
                {
                    if (!ReferenceEquals(input, writer) || activePromptId != promptId) return;
                    writer.Write(payload.ToJsonString(Json) + "\n");
                    writer.Flush();
                }
            }
            catch (Exception e)
            {
                lock (gate)
                {
                    rotating = false;
                    if (ReferenceEquals(reply, req))
                    {
                        reply = null; busy = false; activePromptId = null; parser = new Reply();
                    }
                }
                req.Finish(e is BrainError ? e : new BrainError(ClassifyError(e.Message, null)));
                _ = PumpAsync();
            }
        });
    }

    private void StartProcess()
    {
        var path = executableOverride ?? Executable() ?? throw new BrainError(InstallText);
        try { WriteRuntimeFiles(folder, system, agentName); }
        catch (Exception e) { throw new BrainError("JARVIS could not write its Antigravity agent file: " + e.GetType().Name); }

        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        foreach (var a in new[]
                 {
                     "acp",
                     "--agent", agentName,
                     "--include-default-customizations=false",
                     "--disable-telemetry",
                 })
            info.ArgumentList.Add(a);

        foreach (var key in info.Environment.Keys.ToList())
            if (Drops(key)) info.Environment.Remove(key);

        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            var pathKey = info.Environment.Keys.FirstOrDefault(k => k.Equals("PATH", StringComparison.OrdinalIgnoreCase)) ?? "PATH";
            info.Environment[pathKey] = dir + Path.PathSeparator + (info.Environment.TryGetValue(pathKey, out var old) ? old : "");
        }

        var p = new Process { StartInfo = info };
        var tail = errors = new Tail();
        p.ErrorDataReceived += (_, e) => { if (e.Data is { } line) tail.Add(line); };
        try { p.Start(); }
        catch (Exception e)
        {
            Diagnostics?.Invoke("agy acp start failed: " + e.GetType().Name + ": " + e.Message);
            throw new BrainError("Antigravity CLI could not start: " + Core.Text.Prefix(e.Message, 120));
        }
        lock (gate)
        {
            process = p;
            input = p.StandardInput;
            input.AutoFlush = false;
            sessionId = null;
            turns = 0; pictureCount = 0; pictured = false; stale = false;
        }
        Diagnostics?.Invoke($"acp started model={model} pid={p.Id}");
        p.BeginErrorReadLine();
        _ = Task.Run(() => ReadLoop(p));
    }

    private async Task<JsonObject> RpcAsync(string method, JsonObject @params, int timeoutMs = 20_000)
    {
        long id;
        var tcs = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        StreamWriter writer;
        lock (gate)
        {
            if (input is null) throw new BrainError("Antigravity is not running.");
            writer = input;
            id = nextRpcId++;
            pendingRpc[id] = tcs;
        }
        var msg = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
            ["params"] = @params,
        };
        try
        {
            lock (gate)
            {
                if (!ReferenceEquals(input, writer)) throw new BrainError("Antigravity stopped.");
                writer.Write(msg.ToJsonString(Json) + "\n");
                writer.Flush();
            }
            using var cts = new CancellationTokenSource(timeoutMs);
            using var _ = cts.Token.Register(() => tcs.TrySetException(new BrainError($"Antigravity timed out during {method}.")));
            return await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            lock (gate) pendingRpc.Remove(id);
        }
    }

    private async Task HandshakeAsync()
    {
        await RpcAsync("initialize", new JsonObject
        {
            ["protocolVersion"] = 1,
            ["clientCapabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "jarvis", ["version"] = "0.6.0" },
        }, 25_000).ConfigureAwait(false);
        await OpenNewSessionAsync().ConfigureAwait(false);
    }

    private async Task RotateSessionAsync()
    {
        string? oldSid;
        lock (gate) oldSid = sessionId;
        if (oldSid is not null)
        {
            try
            {
                await RpcAsync("session/close", new JsonObject { ["sessionId"] = oldSid }, 8_000).ConfigureAwait(false);
            }
            catch { }
        }
        await OpenNewSessionAsync().ConfigureAwait(false);
    }

    private async Task OpenNewSessionAsync()
    {
        var created = await RpcAsync("session/new", new JsonObject
        {
            ["cwd"] = folder,
            ["mcpServers"] = new JsonArray(),
        }, 25_000).ConfigureAwait(false);
        var sid = (string?)created["sessionId"];
        if (string.IsNullOrEmpty(sid)) throw new BrainError("Antigravity did not return a session ID.");
        string chosen;
        lock (gate) chosen = activeModel;
        await RpcAsync("session/set_model", new JsonObject
        {
            ["sessionId"] = sid,
            ["modelId"] = chosen,
        }, 15_000).ConfigureAwait(false);
        lock (gate)
        {
            sessionId = sid;
            appliedModel = chosen;
            turns = 0;
            pictureCount = 0;
            pictured = false;
            stale = false;
        }
        Diagnostics?.Invoke($"acp ready model={chosen} session={sid}");
    }

    private void Watch(int id, bool hasPicture)
    {
        _ = Task.Run(async () =>
        {
            while (true)
            {
                await Task.Delay(1000).ConfigureAwait(false);
                lock (gate)
                {
                    if (!busy || turnId != id || activePromptId is null) return;
                    if (Environment.TickCount64 - lastWord < Limit(quick, turns, hasPicture)) continue;
                    Teardown(new BrainError("Antigravity took too long, so I stopped. Try again."));
                    return;
                }
            }
        });
    }

    private async Task ReadLoop(Process p)
    {
        try
        {
            string? line;
            while ((line = await p.StandardOutput.ReadLineAsync().ConfigureAwait(false)) is not null)
            {
                Action<string>? deltaCb = null;
                string? deltaText = null;
                Request? deltaTarget = null;
                lock (gate)
                {
                    if (!ReferenceEquals(p, process)) return;
                    (deltaCb, deltaText, deltaTarget) = Read(line);
                }
                if (deltaText is not null)
                {
                    // Deliver raw delta outside lock(gate) strictly BEFORE emitting completed lines to channel.
                    if (deltaCb is not null)
                    {
                        try { deltaCb(deltaText); } catch { }
                    }
                    lock (gate)
                    {
                        if (!ReferenceEquals(p, process)) return;
                        if (ReferenceEquals(reply, deltaTarget) && reply is not null)
                        {
                            foreach (var parsedLine in parser.Add(deltaText)) reply.Out.TryWrite(parsedLine);
                        }
                    }
                }
            }
        }
        catch (Exception) { }

        lock (gate) { if (!ReferenceEquals(p, process)) return; }
        int? code = null;
        try
        {
            if (await Task.Run(() => p.WaitForExit(2000)).ConfigureAwait(false))
            {
                await Task.WhenAny(Task.Run(() => p.WaitForExit()), Task.Delay(500)).ConfigureAwait(false);
                code = p.ExitCode;
            }
        }
        catch (Exception) { }

        Tail tail;
        lock (gate) tail = errors;
        var lastLines = tail.Lines.Skip(Math.Max(0, tail.Lines.Count - 2)).ToList();
        var rawErr = string.Join(" | ", lastLines);
        Diagnostics?.Invoke("agy acp exited" + (code is { } c ? $" with code {c}" : "") + (rawErr.Length > 0 ? ": " + rawErr : ""));
        var msg = ClassifyError(rawErr, code);
        lock (gate)
        {
            if (ReferenceEquals(p, process)) Teardown(new BrainError(msg));
        }
    }

    private void Teardown(Exception? error)
    {
        var old = process;
        process = null; input = null; sessionId = null; busy = false; rotating = false;
        activePromptId = null; parser = new Reply();
        Kill(old);
        foreach (var tcs in pendingRpc.Values)
            tcs.TrySetException(error ?? new OperationCanceledException());
        pendingRpc.Clear();
        var r = reply; reply = null;
        r?.Finish(error ?? new OperationCanceledException());
        if (error is null)
        {
            foreach (var w in waiting) w.Finish(new OperationCanceledException());
            waiting.Clear();
        }
        else _ = PumpAsync();
    }

    private (Action<string>? DeltaCb, string? Delta, Request? Target) Read(string raw)
    {
        var outcome = ParseAcpMessage(raw, activePromptId);
        if (outcome.Diagnostic is not null) Diagnostics?.Invoke(outcome.Diagnostic);

        if (outcome.RejectRequestId is { } reqId && input is not null)
        {
            try
            {
                var reject = new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = reqId,
                    ["error"] = new JsonObject { ["code"] = -32000, ["message"] = "Tools are disabled in JARVIS." },
                };
                input.Write(reject.ToJsonString(Json) + "\n");
                input.Flush();
            }
            catch { }
        }

        if (outcome.Fatal)
        {
            Teardown(outcome.Error ?? new BrainError("Antigravity stopped safely."));
            return (null, null, null);
        }

        if (outcome.Heartbeat) lastWord = Environment.TickCount64;
        if (outcome.Ignored) return (null, null, null);

        // Resolve non-prompt JSON-RPC calls (initialize, session/new, session/set_model, session/close)
        if (outcome.ResponseId is { } respId && pendingRpc.TryGetValue(respId, out var tcs))
        {
            if (outcome.Error is { } rpcErr) tcs.TrySetException(rpcErr);
            else tcs.TrySetResult(outcome.Result ?? new JsonObject());
            return (null, null, null);
        }

        if (outcome.Delta is { } delta)
        {
            if (!outcome.Complete)
                return (reply?.OnDelta, delta, reply);
            foreach (var line in parser.Add(delta)) reply?.Out.TryWrite(line);
        }

        if (!outcome.Complete) return (null, null, null);

        if (outcome.Error is { } err)
        {
            reply?.Finish(err);
        }
        else
        {
            foreach (var line in parser.End()) reply?.Out.TryWrite(line);
            reply?.Finish();
        }
        reply = null; busy = false; activePromptId = null; parser = new Reply();
        _ = PumpAsync();
        return (null, null, null);
    }
}
