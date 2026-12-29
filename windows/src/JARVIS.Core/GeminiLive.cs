using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace JARVIS.Core;

/// <summary>Configuration for a Gemini Live Interactions API (v1beta) streaming session.</summary>
public sealed record LiveSessionConfig(
    string Model,
    string Voice,
    string LanguageCode,
    bool VideoEnabled,
    string SystemInstruction,
    string? ThinkingLevel = null);

/// <summary>Server-to-client events emitted by the Gemini Live Interactions WebSocket.</summary>
public abstract record LiveServerEvent
{
    public sealed record Connected : LiveServerEvent;
    public sealed record RequiresReconnection : LiveServerEvent;
    public sealed record Completed : LiveServerEvent;
    public sealed record StatusUpdate(string Status) : LiveServerEvent;
    public sealed record AudioChunk(byte[] Pcm24k) : LiveServerEvent;
    public sealed record Transcript(string TranscriptId, string Source, string Text, bool IsFinal) : LiveServerEvent;
    public sealed record Interrupted : LiveServerEvent;
    public sealed record FunctionCall(string CallId, string Name, string ArgumentsJson, string? Directive) : LiveServerEvent;
    public sealed record Error(string Code, string Message) : LiveServerEvent;
    public sealed record Ignored(string EventType) : LiveServerEvent;
}

/// <summary>
/// Monthly spend &amp; usage tracker for optional Gemini Live API sessions.
/// Persists atomically to <c>%AppData%\JARVIS\live-usage.json</c> and auto-resets each UTC calendar month.
/// </summary>
public sealed class LiveBudgetStore
{
    private sealed class UsageData
    {
        [JsonPropertyName("month")] public string Month { get; set; } = "";
        [JsonPropertyName("audioSeconds")] public double AudioSeconds { get; set; }
        [JsonPropertyName("videoSeconds")] public double VideoSeconds { get; set; }
        [JsonPropertyName("estimatedUsd")] public double EstimatedUsd { get; set; }
        [JsonPropertyName("decisionCalls")] public int DecisionCalls { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private readonly object gate = new();
    private readonly string path;
    private UsageData data;

    public string FilePath => path;

    private LiveBudgetStore(string path, UsageData data)
    {
        this.path = path;
        this.data = data;
    }

    public static LiveBudgetStore Load(string path, DateTimeOffset? nowUtc = null)
    {
        var month = (nowUtc ?? DateTimeOffset.UtcNow).ToString("yyyy-MM");
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<UsageData>(File.ReadAllText(path), JsonOpts) is { } loaded)
            {
                if (!string.Equals(loaded.Month, month, StringComparison.Ordinal))
                    return new LiveBudgetStore(path, new UsageData { Month = month });
                return new LiveBudgetStore(path, loaded);
            }
        }
        catch { }
        return new LiveBudgetStore(path, new UsageData { Month = month });
    }

    /// <summary>Estimated USD per active minute from published Gemini Live pricing.</summary>
    public static double EstimatedCostPerMinute(string model, bool video) =>
        string.Equals(model, GeminiLiveClient.Duplex1Model, StringComparison.OrdinalIgnoreCase)
            ? (video ? 0.105 : 0.090)
            : (video ? 0.038 : 0.023);

    public (string Month, double AudioSeconds, double VideoSeconds, double EstimatedUsd) Snapshot(DateTimeOffset? nowUtc = null)
    {
        lock (gate)
        {
            EnsureCurrentMonth(nowUtc ?? DateTimeOffset.UtcNow);
            return (data.Month, data.AudioSeconds, data.VideoSeconds, data.EstimatedUsd);
        }
    }

    public void Record(string model, double audioSeconds, double videoSeconds, DateTimeOffset? nowUtc = null, bool save = true)
    {
        if (audioSeconds <= 0 && videoSeconds <= 0) return;
        lock (gate)
        {
            EnsureCurrentMonth(nowUtc ?? DateTimeOffset.UtcNow);
            var safeAudio = Math.Max(0, audioSeconds);
            var safeVideo = Math.Max(0, videoSeconds);
            data.AudioSeconds += safeAudio;
            data.VideoSeconds += safeVideo;

            bool isDuplex = string.Equals(model, GeminiLiveClient.Duplex1Model, StringComparison.OrdinalIgnoreCase);
            double cost;
            if (isDuplex)
            {
                // Duplex bills per second of session time; audio+video adds $0.015/min for video frames.
                var baseMin = safeAudio / 60.0;
                var vidMin = safeVideo / 60.0;
                cost = baseMin * 0.090 + vidMin * 0.015;
            }
            else
            {
                cost = (safeAudio / 60.0) * 0.023 + (safeVideo / 60.0) * 0.015;
            }
            data.EstimatedUsd += cost;
            if (save) SaveLocked();
        }
    }

    public int DecisionCalls
    {
        get
        {
            lock (gate)
            {
                EnsureCurrentMonth(DateTimeOffset.UtcNow);
                return data.DecisionCalls;
            }
        }
    }

    public void RecordDecision(int inputTokens, bool save = false)
    {
        lock (gate)
        {
            EnsureCurrentMonth(DateTimeOffset.UtcNow);
            data.DecisionCalls++;
            data.EstimatedUsd += (Math.Max(0, inputTokens) / 1_000_000.0) * GeminiDecisionClient.CostPerMillionInputTokensUsd;
            if (save) SaveLocked();
        }
    }

    public void Save()
    {
        lock (gate) SaveLocked();
    }

    public double RemainingUsd(double capUsd, DateTimeOffset? nowUtc = null)
    {
        var snap = Snapshot(nowUtc);
        return Math.Max(0, capUsd - snap.EstimatedUsd);
    }

    public bool CanStart(double capUsd, DateTimeOffset? nowUtc = null)
    {
        if (capUsd <= 0) return false;
        return Snapshot(nowUtc).EstimatedUsd < capUsd;
    }

    public void Reset(DateTimeOffset? nowUtc = null)
    {
        lock (gate)
        {
            data = new UsageData { Month = (nowUtc ?? DateTimeOffset.UtcNow).ToString("yyyy-MM") };
            SaveLocked();
        }
    }

    private void EnsureCurrentMonth(DateTimeOffset nowUtc)
    {
        var month = nowUtc.ToString("yyyy-MM");
        if (!string.Equals(data.Month, month, StringComparison.Ordinal))
        {
            data = new UsageData { Month = month };
            SaveLocked();
        }
    }

    private void SaveLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(data, JsonOpts));
            File.Move(temp, path, true);
        }
        catch { }
    }
}

/// <summary>
/// Direct <c>v1beta</c> Gemini Live Interactions API client over REST + WebSocket.
/// Always pins <c>v1beta</c>, sets <c>store: false</c>, keeps <c>thinking_level</c> lowercase,
/// and sends <c>speech_config</c> as a JSON array.
/// </summary>
public sealed class GeminiLiveClient : IAsyncDisposable
{
    public const string Live1Model = "gemini-live-1";
    public const string Duplex1Model = "gemini-live-duplex-1";
    public const string DefaultVoice = "Fola";
    public static readonly string[] PresetVoices = { "Fola", "Fenrir", "Orus", "Charon", "Puck", "Kore", "Aoede", "Zephyr" };
    public const string BaseRestUrl = "https://generativelanguage.googleapis.com/v1beta/interactions";
    public const string BaseWsUrl = "wss://generativelanguage.googleapis.com/v1beta/interactions/live";
    public const string VoicesUrl = "https://generativelanguage.googleapis.com/v1beta/voices?type=prebuilt";
    public const string ActionToolName = "run_jarvis_action";

    public const string DuplexStyleCalm = "calm";
    public const string DuplexStyleActive = "active";
    public const string DuplexStyleSparring = "sparring";

    public const string BackchannelLow =
        "Model backchannel frequency: LOW.\n- Do not emit mid-turn backchannels (e.g., \"mm-hmm\", \"yeah\", \"right\") while the user is speaking; remain completely silent until the user finishes their turn (unless explicitly asked to echo or confirm).";

    public const string BackchannelHigh =
        "Model backchannel frequency: HIGH.\n- Actively emit ultra-brief (1-3 words, <= 800ms), context-relevant verbal backchannels (e.g., \"mm-hmm\", \"yeah\", \"got it\", \"oh nice\") at natural clause boundaries while the user is speaking without spilling over into multi-word sentences or hijacking the floor.";

    public const string InterruptionLow =
        "Model interruption frequency: LOW.\n- Never interrupt the user mid-turn, finish their sentences, or chime in during pauses or stalls—even if they state a factual error, planning contradiction, or safety hazard. Always wait until the user completely finishes their turn before responding (unless the user explicitly instructs you to interrupt or count down together).";

    public const string InterruptionHigh =
        "Model interruption frequency: HIGH.\n- Engage as an active, collaborative partner while the user is speaking: proactively chime in to flag factual, math, scheduling, or safety issues early, help finish a stalled word, offer brief encouragement, or join countdowns and unison phrases.";

    /// <summary>
    /// Appends Google's verbatim Duplex backchannel (BC) and interruption (INT) steering blocks
    /// after <paramref name="persona"/> separated by blank lines (BC first, then INT).
    /// </summary>
    public static string ApplyDuplexTuning(string persona, string? style)
    {
        var baseText = (persona ?? "").Trim();
        var (bc, intr) = (style ?? DuplexStyleCalm).Trim().ToLowerInvariant() switch
        {
            DuplexStyleActive => (BackchannelHigh, InterruptionLow),
            DuplexStyleSparring => (BackchannelHigh, InterruptionHigh),
            _ => (BackchannelLow, InterruptionLow),
        };
        return baseText.Length == 0 ? $"{bc}\n\n{intr}" : $"{baseText}\n\n{bc}\n\n{intr}";
    }

    /// <summary>Fetches prebuilt preset voice names from <c>GET /v1beta/voices?type=prebuilt</c>, falling back to <see cref="PresetVoices"/>.</summary>
    public static async Task<IReadOnlyList<string>> FetchPrebuiltVoicesAsync(string apiKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            return PresetVoices;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using var req = new HttpRequestMessage(HttpMethod.Get, VoicesUrl);
            req.Headers.TryAddWithoutValidation("x-goog-api-key", apiKey.Trim());
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return PresetVoices;

            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (doc.RootElement.TryGetProperty("voices", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var v in arr.EnumerateArray())
                {
                    if (v.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String)
                    {
                        var name = (nEl.GetString() ?? "").Trim();
                        if (name.StartsWith("voices/", StringComparison.OrdinalIgnoreCase))
                            name = name["voices/".Length..];
                        if (name.Length > 0 && name.Length <= 40)
                            set.Add(name);
                    }
                    else if (v.TryGetProperty("display_name", out var dEl) && dEl.ValueKind == JsonValueKind.String)
                    {
                        var name = (dEl.GetString() ?? "").Trim();
                        if (name.Length > 0 && name.Length <= 40)
                            set.Add(name);
                    }
                }
            }
            if (set.Count == 0) return PresetVoices;
            foreach (var p in PresetVoices) set.Add(p);
            return PresetVoices
                .Concat(set.Where(s => !PresetVoices.Contains(s, StringComparer.OrdinalIgnoreCase)).OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
                .Take(40)
                .ToList();
        }
        catch
        {
            return PresetVoices;
        }
    }

    private static readonly JsonSerializerOptions WireJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly HttpClient http;
    private readonly SemaphoreSlim sendGate = new(1, 1);
    private ClientWebSocket? ws;
    private CancellationTokenSource? receiveCts;
    private Task? receiveTask;
    private string? activeApiKey;
    private string? activeInteractionId;
    private TaskCompletionSource<string?>? connectReady;
    private bool reconnectedOnce;
    private bool closing;

    public string? InteractionId => activeInteractionId;
    public bool IsOpen => ws?.State == WebSocketState.Open;

    public event Action<LiveServerEvent>? EventReceived;
    public event Action<Exception>? TransportFailed;

    public GeminiLiveClient(HttpMessageHandler? handler = null)
    {
        http = handler is null
            ? new HttpClient { Timeout = TimeSpan.FromSeconds(25) }
            : new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(25) };
    }

    /// <summary>Normalizes thinking level to lowercase per Live Interactions spec; rejects "minimal" on Duplex 1.</summary>
    public static string NormalizeThinkingLevel(string model, string? level)
    {
        var isDuplex = string.Equals(model, Duplex1Model, StringComparison.OrdinalIgnoreCase);
        var norm = (level ?? "").Trim().ToLowerInvariant();
        if (norm is not ("minimal" or "low" or "medium" or "high"))
            return isDuplex ? "medium" : "low";
        if (isDuplex && norm == "minimal")
            return "medium";
        return norm;
    }

    /// <summary>Builds the JSON payload for <c>POST /v1beta/interactions</c>.</summary>
    public static string BuildCreateInteractionJson(LiveSessionConfig cfg)
    {
        var voice = string.IsNullOrWhiteSpace(cfg.Voice) ? DefaultVoice : cfg.Voice.Trim();
        var lang = string.IsNullOrWhiteSpace(cfg.LanguageCode) ? "en-US" : cfg.LanguageCode.Trim();
        var model = string.IsNullOrWhiteSpace(cfg.Model) ? Live1Model : cfg.Model.Trim();

        var isDuplex = string.Equals(model, Duplex1Model, StringComparison.OrdinalIgnoreCase);
        var audioCfg = new JsonObject
        {
            ["input_stream"] = "audio/pcm;rate=16000",
        };
        if (!isDuplex)
            audioCfg["vad_mode"] = "auto";

        var body = new JsonObject
        {
            ["model"] = model,
            ["store"] = false,
            ["system_instruction"] = cfg.SystemInstruction ?? "",
            ["tools"] = new JsonArray
            {
                new JsonObject { ["type"] = "google_search" },
                new JsonObject
                {
                    ["type"] = "function",
                    ["name"] = ActionToolName,
                    ["description"] = "Execute a desktop action, open an app, control Windows, click/type on screen, set timers/schedules, or call connected MCP tools via JARVIS.",
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["directive"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["description"] = "Concise natural-language command for JARVIS to execute on the user's PC.",
                            },
                        },
                        ["required"] = new JsonArray { "directive" },
                    },
                },
            },
            ["generation_config"] = new JsonObject
            {
                ["thinking_level"] = NormalizeThinkingLevel(model, cfg.ThinkingLevel),
                ["audio_config"] = audioCfg,
                ["speech_config"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["voice"] = voice,
                        ["language"] = lang,
                    },
                },
            },
        };
        return body.ToJsonString(WireJson);
    }

    public static string BuildConnectEventJson(string interactionId) =>
        new JsonObject
        {
            ["event_type"] = "interaction.connect",
            ["id"] = interactionId,
        }.ToJsonString(WireJson);

    public static string BuildAudioAppendJson(ReadOnlySpan<byte> pcm16k) =>
        new JsonObject
        {
            ["event_type"] = "input.audio.append",
            ["data"] = Convert.ToBase64String(pcm16k),
        }.ToJsonString(WireJson);

    public static string BuildVideoAppendJson(ReadOnlySpan<byte> jpeg) =>
        new JsonObject
        {
            ["event_type"] = "input.video.append",
            ["data"] = Convert.ToBase64String(jpeg),
            ["mime_type"] = "image/jpeg",
        }.ToJsonString(WireJson);

    public static string BuildFunctionResultJson(string callId, string name, string result, bool isError = false) =>
        new JsonObject
        {
            ["event_type"] = "function_result",
            ["call_id"] = callId,
            ["name"] = name,
            ["is_error"] = isError,
            ["result"] = result,
        }.ToJsonString(WireJson);

    public static string BuildCompleteEventJson() =>
        new JsonObject { ["event_type"] = "interaction.complete" }.ToJsonString(WireJson);

    public static string BuildTextBargeInJson(string text) =>
        new JsonObject
        {
            ["event_type"] = "input",
            ["content"] = new JsonArray
            {
                new JsonObject { ["type"] = "text", ["text"] = text },
            },
            ["mode"] = "immediate",
        }.ToJsonString(WireJson);

    /// <summary>Parses a single JSON event emitted by the Live Interactions WebSocket.</summary>
    public static LiveServerEvent ParseServerEvent(string json)
    {
        var list = ParseServerEvents(json);
        return list.Count > 0 ? list[0] : new LiveServerEvent.Ignored("");
    }

    /// <summary>
    /// Parses a Live Interactions WebSocket frame into one or more events in wire order.
    /// Unwraps batched <c>{"events": [...]}</c> envelopes as used by the official SDKs.
    /// </summary>
    public static IReadOnlyList<LiveServerEvent> ParseServerEvents(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [new LiveServerEvent.Ignored("")];

        JsonObject? root;
        try { root = JsonNode.Parse(json) as JsonObject; }
        catch { return [new LiveServerEvent.Ignored("invalid_json")]; }
        if (root is null) return [new LiveServerEvent.Ignored("")];

        if (root["events"] is JsonArray arr)
        {
            var events = new List<LiveServerEvent>(arr.Count);
            foreach (var node in arr)
            {
                if (node is JsonObject item)
                    events.Add(ParseSingleServerEvent(item));
            }
            return events.Count > 0 ? events : [new LiveServerEvent.Ignored("empty_events")];
        }

        return [ParseSingleServerEvent(root)];
    }

    private static LiveServerEvent ParseSingleServerEvent(JsonObject obj)
    {
        var eventType = Str(obj, "event_type") ?? "";
        switch (eventType)
        {
            case "interaction.connected":
            case "interaction.created":
                return new LiveServerEvent.Connected();

            case "interaction.requires_reconnection":
                return new LiveServerEvent.RequiresReconnection();

            case "interaction.completed":
            case "interaction.cancelled":
            case "interaction.canceled":
                return new LiveServerEvent.Completed();

            case "interaction.status_update":
                return new LiveServerEvent.StatusUpdate(Str(obj, "status") ?? "");

            case "media.active":
            case "media.standby":
                return new LiveServerEvent.StatusUpdate(eventType);

            case "output.audio.append":
            {
                var b64 = Str(obj, "data") ?? Str(obj, "delta");
                if (string.IsNullOrEmpty(b64)) return new LiveServerEvent.Ignored(eventType);
                try { return new LiveServerEvent.AudioChunk(Convert.FromBase64String(b64)); }
                catch { return new LiveServerEvent.Ignored(eventType); }
            }

            case "output.transcript.delta":
            case "output.transcript.stop":
            {
                var id = Str(obj, "transcript_id") ?? "";
                var src = Str(obj, "source") ?? "model";
                var text = Str(obj, "text") ?? Str(obj, "delta") ?? "";
                var isFinal = eventType == "output.transcript.stop"
                              || string.Equals(Str(obj, "transcription_type"), "final", StringComparison.OrdinalIgnoreCase);
                return new LiveServerEvent.Transcript(id, src, text, isFinal);
            }

            case "output.interrupted":
                return new LiveServerEvent.Interrupted();

            case "function_call":
            {
                var callId = Str(obj, "call_id") ?? "";
                var name = Str(obj, "name") ?? "";
                var argsNode = obj["arguments"];
                string argsJson = argsNode is null ? "{}" : argsNode.ToJsonString(WireJson);
                string? directive = null;
                if (argsNode is JsonObject argsObj)
                    directive = Str(argsObj, "directive");
                else if (argsNode is JsonValue argsVal && argsVal.TryGetValue<string>(out var rawStr))
                {
                    try
                    {
                        if (JsonNode.Parse(rawStr) is JsonObject parsedArgs)
                            directive = Str(parsedArgs, "directive");
                    }
                    catch { }
                }
                return new LiveServerEvent.FunctionCall(callId, name, argsJson, directive);
            }

            case "error":
            {
                if (obj["error"] is JsonObject errObj)
                    return new LiveServerEvent.Error(Str(errObj, "code") ?? "error", Str(errObj, "message") ?? "Live API error.");
                return new LiveServerEvent.Error(Str(obj, "code") ?? "error", Str(obj, "message") ?? "Live API error.");
            }

            default:
                return new LiveServerEvent.Ignored(eventType);
        }
    }

    public async Task ConnectAsync(string apiKey, LiveSessionConfig cfg, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new BrainError("Save a Google AI Studio API key first.");

        closing = false;
        reconnectedOnce = false;
        activeApiKey = apiKey.Trim();

        var createJson = BuildCreateInteractionJson(cfg);
        using var req = new HttpRequestMessage(HttpMethod.Post, BaseRestUrl)
        {
            Content = new StringContent(createJson, new UTF8Encoding(false), "application/json"),
        };
        req.Headers.Add("x-goog-api-key", activeApiKey);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
        var respBody = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            var code = (int)resp.StatusCode;
            string detail = "";
            try
            {
                if (JsonNode.Parse(respBody) is JsonObject errRoot)
                {
                    var rawMsg = Str(errRoot["error"] as JsonObject, "message") ?? Str(errRoot, "message") ?? "";
                    rawMsg = rawMsg.Replace(activeApiKey, "[redacted]").Replace('\r', ' ').Replace('\n', ' ').Trim();
                    if (rawMsg.Length > 0) detail = " " + Core.Text.Prefix(rawMsg, 160);
                }
            }
            catch { }
            throw new BrainError(code switch
            {
                401 or 403 => $"Google AI Studio rejected the API key (HTTP {code}, check permissions/billing).{detail}",
                429 => $"Gemini Live rate or quota limit reached.{detail}",
                404 => $"Gemini Live model '{cfg.Model}' is not available on this key/tier.{detail}",
                _ => $"Gemini Live session failed to start (HTTP {code}).{detail}",
            });
        }

        string? id = null;
        try { id = Str(JsonNode.Parse(respBody) as JsonObject, "id"); } catch { }
        if (string.IsNullOrWhiteSpace(id))
            throw new BrainError("Gemini Live did not return an interaction ID.");

        activeInteractionId = id;
        await OpenWebSocketAsync(activeApiKey, activeInteractionId, ct).ConfigureAwait(false);
    }

    private async Task OpenWebSocketAsync(string apiKey, string interactionId, CancellationToken ct, bool waitForConnected = true)
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("x-goog-api-key", apiKey);
        await socket.ConnectAsync(new Uri(BaseWsUrl), ct).ConfigureAwait(false);

        ws = socket;
        var ready = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        connectReady = ready;
        receiveCts?.Cancel();
        receiveCts?.Dispose();
        receiveCts = new CancellationTokenSource();

        await SendRawAsync(BuildConnectEventJson(interactionId), ct).ConfigureAwait(false);
        var token = receiveCts.Token;
        receiveTask = Task.Run(() => ReceiveLoopAsync(socket, token), CancellationToken.None);

        if (waitForConnected)
        {
            // Match official google-genai _interactions_websocket.py: some live/duplex server legs
            // accept interaction.connect without emitting interaction.connected before audio begins.
            // Wait up to 1.2s strictly to surface fast server errors or abnormal closes cleanly.
            using var hsCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            hsCts.CancelAfter(TimeSpan.FromMilliseconds(1200));
            try
            {
                using var _ = hsCts.Token.Register(() => ready.TrySetResult(null));
                var err = await ready.Task.ConfigureAwait(false);
                if (!string.IsNullOrEmpty(err))
                {
                    try { receiveCts?.Cancel(); } catch { }
                    try { socket.Dispose(); } catch { }
                    if (ReferenceEquals(ws, socket)) ws = null;
                    throw new BrainError($"Gemini Live handshake failed: {err}");
                }
                if (socket.State != WebSocketState.Open)
                {
                    try { receiveCts?.Cancel(); } catch { }
                    try { socket.Dispose(); } catch { }
                    if (ReferenceEquals(ws, socket)) ws = null;
                    throw new BrainError($"Gemini Live handshake failed: WebSocket state {socket.State}.");
                }
            }
            catch (BrainError) { throw; }
            catch (Exception ex)
            {
                try { receiveCts?.Cancel(); } catch { }
                try { socket.Dispose(); } catch { }
                if (ReferenceEquals(ws, socket)) ws = null;
                throw new BrainError($"Gemini Live handshake failed: {ex.Message}");
            }
        }
    }

    public Task SendAudioAsync(ReadOnlyMemory<byte> pcm16k, CancellationToken ct = default) =>
        SendRawAsync(BuildAudioAppendJson(pcm16k.Span), ct);

    public Task SendVideoAsync(ReadOnlyMemory<byte> jpeg, CancellationToken ct = default) =>
        SendRawAsync(BuildVideoAppendJson(jpeg.Span), ct);

    public Task SendFunctionResultAsync(string callId, string name, string result, bool isError = false, CancellationToken ct = default) =>
        SendRawAsync(BuildFunctionResultJson(callId, name, result, isError), ct);

    public Task SendTextBargeInAsync(string text, CancellationToken ct = default) =>
        SendRawAsync(BuildTextBargeInJson(text), ct);

    private async Task SendRawAsync(string json, CancellationToken ct)
    {
        var socket = ws;
        if (socket is null || socket.State != WebSocketState.Open) return;
        var bytes = Encoding.UTF8.GetBytes(json);
        await sendGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            socket = ws;
            if (socket is null || socket.State != WebSocketState.Open) return;
            await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
        }
        finally
        {
            sendGate.Release();
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (!ct.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult res;
                do
                {
                    res = await socket.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                    if (res.MessageType == WebSocketMessageType.Close)
                    {
                        var closeCode = socket.CloseStatus;
                        var closeDesc = (socket.CloseStatusDescription ?? "").Trim();
                        var abnormal = closeCode is not null && closeCode != WebSocketCloseStatus.NormalClosure;
                        if (!closing)
                        {
                            if (abnormal || closeDesc.Length > 0)
                            {
                                var msg = closeDesc.Length > 0
                                    ? $"WebSocket closed ({closeCode}): {closeDesc}"
                                    : $"WebSocket closed ({closeCode}).";
                                connectReady?.TrySetResult(msg);
                                EventReceived?.Invoke(new LiveServerEvent.Error($"ws_{(int?)closeCode}", msg));
                            }
                            else
                            {
                                connectReady?.TrySetResult("WebSocket closed before handshake completed.");
                                EventReceived?.Invoke(new LiveServerEvent.Completed());
                            }
                        }
                        return;
                    }
                    if (res.Count > 0) ms.Write(buffer, 0, res.Count);
                } while (!res.EndOfMessage);

                if ((res.MessageType != WebSocketMessageType.Text && res.MessageType != WebSocketMessageType.Binary) || ms.Length == 0) continue;
                var text = Encoding.UTF8.GetString(ms.ToArray());
                foreach (var ev in ParseServerEvents(text))
                {
                    if (ev is LiveServerEvent.Connected or LiveServerEvent.StatusUpdate or LiveServerEvent.AudioChunk or LiveServerEvent.Transcript)
                        connectReady?.TrySetResult(null);
                    else if (ev is LiveServerEvent.Error errEv)
                        connectReady?.TrySetResult($"{errEv.Code}: {errEv.Message}");
                    if (ev is LiveServerEvent.RequiresReconnection)
                    {
                        if (!closing && !reconnectedOnce && activeApiKey is not null && activeInteractionId is not null)
                        {
                            reconnectedOnce = true;
                            try
                            {
                                try { socket.Dispose(); } catch { }
                                await OpenWebSocketAsync(activeApiKey, activeInteractionId, CancellationToken.None, waitForConnected: false).ConfigureAwait(false);
                                return;
                            }
                            catch (Exception ex)
                            {
                                TransportFailed?.Invoke(ex);
                                return;
                            }
                        }
                    }
                    EventReceived?.Invoke(ev);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            connectReady?.TrySetResult(ex.Message);
            if (!closing) TransportFailed?.Invoke(ex);
        }
    }

    public async Task CompleteAndCloseAsync()
    {
        closing = true;
        var socket = ws;
        if (socket is not null && socket.State == WebSocketState.Open)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await SendRawAsync(BuildCompleteEventJson(), cts.Token).ConfigureAwait(false);
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", cts.Token).ConfigureAwait(false);
            }
            catch { }
        }
        try { receiveCts?.Cancel(); } catch { }
        if (receiveTask is not null)
        {
            try { await Task.WhenAny(receiveTask, Task.Delay(1000)).ConfigureAwait(false); } catch { }
        }
        try { socket?.Dispose(); } catch { }
        ws = null;
    }

    public async ValueTask DisposeAsync()
    {
        await CompleteAndCloseAsync().ConfigureAwait(false);
        try { receiveCts?.Dispose(); } catch { }
        sendGate.Dispose();
        http.Dispose();
    }

    private static string? Str(JsonObject? obj, string key) =>
        obj?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}
