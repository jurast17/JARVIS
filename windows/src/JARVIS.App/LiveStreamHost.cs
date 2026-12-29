#pragma warning disable CS0618
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using JARVIS.Core;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Forms = System.Windows.Forms;

namespace JARVIS.App;

/// <summary>
/// Manages an optional real-time bidirectional Gemini Live / Duplex AV session (Vision Live AV experience).
/// Bridges 16 kHz mono mic input, pixel-diff gated 1 FPS JPEG screen video, 24 kHz mono PCM playback,
/// rolling captions, budget caps, idle auto-stop, and <c>run_jarvis_action</c> tool execution.
/// </summary>
internal sealed class LiveStreamHost : IDisposable
{
    private const int TargetInRate = 16000;
    private const int TargetOutRate = 24000;
    private const int ChunkSamples = 3200; // 200 ms @ 16 kHz
    private const int ChunkBytes = ChunkSamples * 2; // 16-bit mono = 6,400 bytes
    private const int MaxVideoJpegBytes = 160_000; // WebSocket has no 64 KiB WebRTC DataChannel cap
    private const float SpeechRmsThreshold = 0.012f;
    private const double HangoverSeconds = 1.4;
    private const double VideoHeartbeatSeconds = 8.0;

    private static readonly ImageCodecInfo? JpegCodec =
        ImageCodecInfo.GetImageEncoders().FirstOrDefault(e => e.FormatID == ImageFormat.Jpeg.Guid);

    private readonly Settings settings;
    private readonly DpapiSecretStore secrets;
    private readonly LiveBudgetStore budget;
    private readonly GeminiDecisionClient decisionClient = new();
    private readonly Func<string?> activeCallApp;
    private readonly Func<string, CancellationToken, Task<string>> dispatchDirective;
    private readonly Action<string, string> recordExchange;

    private readonly object stateGate = new();
    private readonly ConcurrentQueue<byte[]> duplexAudioQueue = new();
    private readonly Dictionary<string, StringBuilder> userTranscripts = new();
    private readonly Dictionary<string, StringBuilder> modelTranscripts = new();

    private GeminiLiveClient? client;
    private WasapiCapture? capture;
    private MMDevice? captureDevice;
    private WasapiOut? player;
    private BufferedWaveProvider? playBuffer;
    private CancellationTokenSource? sessionCts;
    private Task? videoTask;
    private Task? duplexKeepaliveTask;
    private Task? budgetTask;

    private bool active;
    private bool connecting;
    private bool videoActive;
    private string statusText = "";
    private string userCaption = "";
    private string modelCaption = "";
    private string lastFinalUser = "";
    private string activeModel = GeminiLiveClient.Live1Model;
    private DateTimeOffset startedUtc;
    private DateTimeOffset lastActivityUtc;
    private DateTimeOffset lastSpeechUtc;
    private DateTimeOffset lastVideoSentUtc;
    private long activeAudioMsPending;
    private long activeVideoMsPending;
    private string lastPrivacyKey = "";
    private bool lastPrivacyBlocked;

    // Resampling scratch state (only accessed inside DataAvailable callback)
    private double resamplePhase;
    private readonly List<short> outPcmSamples = new(ChunkSamples * 2);

    public bool Active => active;
    public bool Connecting => connecting;
    public bool VideoActive => videoActive;
    public string StatusText => statusText;
    public string UserCaption => userCaption;
    public string ModelCaption => modelCaption;
    public double SessionSeconds => active ? Math.Max(0, (DateTimeOffset.UtcNow - startedUtc).TotalSeconds) : 0;

    public event Action? StateChanged;
    public event Action<string>? Stopped;

    public LiveStreamHost(
        Settings settings,
        DpapiSecretStore secrets,
        LiveBudgetStore budget,
        Func<string?> activeCallApp,
        Func<string, CancellationToken, Task<string>> dispatchDirective,
        Action<string, string> recordExchange)
    {
        this.settings = settings;
        this.secrets = secrets;
        this.budget = budget;
        this.activeCallApp = activeCallApp;
        this.dispatchDirective = dispatchDirective;
        this.recordExchange = recordExchange;
    }

    public async Task<bool> StartAsync(string? micDeviceId)
    {
        lock (stateGate)
        {
            if (active || connecting) return active;
            connecting = true;
            statusText = "Connecting to Gemini Live...";
        }
        StateChanged?.Invoke();

        try
        {
            var apiKey = secrets.GetGeminiLiveKey();
            if (string.IsNullOrWhiteSpace(apiKey))
                throw new BrainError("Save a Google AI Studio API key in Core & Vision first.");

            if (!budget.CanStart(settings.LiveMonthlyBudgetUsd))
                throw new BrainError($"Monthly Gemini Live budget cap (${settings.LiveMonthlyBudgetUsd:F2}) reached.");

            activeModel = string.Equals(settings.LiveModel, GeminiLiveClient.Duplex1Model, StringComparison.OrdinalIgnoreCase)
                ? GeminiLiveClient.Duplex1Model
                : GeminiLiveClient.Live1Model;
            var isDuplex = activeModel == GeminiLiveClient.Duplex1Model;
            var langCode = settings.Language == "uk" ? "uk-UA" : "en-US";
            if (isDuplex) langCode = "en-US"; // Duplex 1 is English-optimized

            var basePrompt = isDuplex
                ? "You are J.A.R.V.I.S., a calm, concise British-style real-time desktop assistant seeing the user's screen clearly at 1 FPS. Reply in one crisp sentence unless asked for detail. Never narrate your own tool calls, clicks, or intermediate steps out loud. Whenever the user asks you to control Windows, open an app, click, type, draw, set a timer/reminder, or use an MCP tool, call run_jarvis_action with a clear directive and wait silently for its real result before reporting completion."
                : "You are J.A.R.V.I.S., a calm, concise personal AI desktop assistant who can hear the user and see their screen. Reply briefly in the user's language (English or Ukrainian), one crisp sentence unless asked for detail. Never narrate intermediate clicks or steps. Whenever the user asks you to control Windows, open an app, click/type, set timers, or use connected MCP tools, call run_jarvis_action with a concise directive and report only the actual result.";

            var systemPrompt = isDuplex
                ? GeminiLiveClient.ApplyDuplexTuning(basePrompt, settings.LiveDuplexStyle)
                : basePrompt;

            var cfg = new LiveSessionConfig(
                Model: activeModel,
                Voice: string.IsNullOrWhiteSpace(settings.LiveVoice) ? GeminiLiveClient.DefaultVoice : settings.LiveVoice,
                LanguageCode: langCode,
                VideoEnabled: settings.LiveVideoEnabled,
                SystemInstruction: systemPrompt);

            var liveClient = new GeminiLiveClient();
            liveClient.EventReceived += OnServerEvent;
            liveClient.TransportFailed += ex =>
            {
                AppLog.Info("live", $"transport failed: {ex.Message}");
                _ = StopAsync("Gemini Live connection interrupted.");
            };

            sessionCts = new CancellationTokenSource();
            await liveClient.ConnectAsync(apiKey, cfg, sessionCts.Token).ConfigureAwait(false);
            client = liveClient;

            // Start 24 kHz mono PCM output playback
            playBuffer = new BufferedWaveProvider(new WaveFormat(TargetOutRate, 16, 1))
            {
                DiscardOnBufferOverflow = true,
            };
            player = new WasapiOut(AudioClientShareMode.Shared, 80);
            player.Init(new MeteringWaveProvider(playBuffer));
            player.Play();

            // Start 16 kHz mono mic capture
            StartCapture(micDeviceId, isDuplex);

            startedUtc = DateTimeOffset.UtcNow;
            lastActivityUtc = startedUtc;
            lastSpeechUtc = DateTimeOffset.MinValue;
            lastVideoSentUtc = DateTimeOffset.MinValue;
            lastPrivacyKey = "";
            lastPrivacyBlocked = false;
            videoActive = settings.LiveVideoEnabled;
            userCaption = "";
            modelCaption = "";
            lastFinalUser = "";
            outPcmSamples.Clear();
            resamplePhase = 0;
            while (duplexAudioQueue.TryDequeue(out _)) { }
            Interlocked.Exchange(ref activeAudioMsPending, 0);
            Interlocked.Exchange(ref activeVideoMsPending, 0);

            lock (stateGate)
            {
                connecting = false;
                active = true;
                statusText = isDuplex
                    ? "VISION · Gemini Duplex 1"
                    : "VISION · Gemini Live 1";
            }

            var token = sessionCts.Token;
            if (isDuplex)
                duplexKeepaliveTask = Task.Run(() => DuplexAudioLoopAsync(token), CancellationToken.None);
            if (settings.LiveVideoEnabled)
                videoTask = Task.Run(() => VideoLoopAsync(token), CancellationToken.None);
            budgetTask = Task.Run(() => BudgetAndIdleLoopAsync(isDuplex, token), CancellationToken.None);

            AppLog.Info("live", $"connected model={activeModel} video={settings.LiveVideoEnabled}");
            StateChanged?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Info("live", $"start failed: {ex.Message}");
            await CleanupAsync().ConfigureAwait(false);
            lock (stateGate)
            {
                connecting = false;
                active = false;
                statusText = ex.Message;
            }
            StateChanged?.Invoke();
            Stopped?.Invoke(ex.Message);
            return false;
        }
    }

    private void StartCapture(string? micDeviceId, bool isDuplex)
    {
        using var enumerator = new MMDeviceEnumerator();
        MMDevice? device = null;
        if (!string.IsNullOrWhiteSpace(micDeviceId))
        {
            try { device = enumerator.GetDevice(micDeviceId); } catch { }
        }
        if (device is null)
        {
            try { device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications); } catch { }
        }
        if (device is null)
        {
            device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
        }

        var cap = new WasapiCapture(device);
        captureDevice = device;
        cap.RecordingStopped += (_, e) =>
        {
            if (e.Exception is not null)
                AppLog.Info("live", $"mic capture stopped: {e.Exception.Message}");
        };
        var wf = cap.WaveFormat;
        var isFloat = wf.Encoding == WaveFormatEncoding.IeeeFloat || wf.BitsPerSample == 32;
        var channels = Math.Max(1, wf.Channels);
        var inRate = Math.Max(8000, wf.SampleRate);
        var bytesPerSample = Math.Max(2, wf.BitsPerSample / 8);

        cap.DataAvailable += (_, e) =>
        {
            if (!active || e.BytesRecorded <= 0) return;
            if (!isDuplex && activeCallApp() is not null) return;

            var step = (double)inRate / TargetInRate;
            var frameStride = bytesPerSample * channels;
            var frameCount = e.BytesRecorded / frameStride;
            if (frameCount <= 0) return;

            double sumSq = 0;
            int monoCount = 0;

            // Convert & linearly resample to 16 kHz mono 16-bit PCM
            while (resamplePhase < frameCount)
            {
                int idx = (int)resamplePhase;
                double frac = resamplePhase - idx;
                float s0 = ReadMonoSample(e.Buffer, idx, frameStride, bytesPerSample, channels, isFloat);
                float s1 = idx + 1 < frameCount
                    ? ReadMonoSample(e.Buffer, idx + 1, frameStride, bytesPerSample, channels, isFloat)
                    : s0;
                float sample = (float)(s0 + (s1 - s0) * frac);
                sample = Math.Clamp(sample, -1f, 1f);
                sumSq += sample * sample;
                monoCount++;
                outPcmSamples.Add((short)(sample * 32767f));
                resamplePhase += step;
            }
            resamplePhase -= frameCount;

            if (outPcmSamples.Count < ChunkSamples) return;

            var rms = monoCount > 0 ? (float)Math.Sqrt(sumSq / monoCount) : 0f;
            var visionSpeaking = playBuffer is { BufferedBytes: > 1600 };
            while (outPcmSamples.Count >= ChunkSamples)
            {
                var bytes = new byte[ChunkBytes];
                for (int i = 0; i < ChunkSamples; i++)
                {
                    var s = outPcmSamples[i];
                    bytes[i * 2] = (byte)(s & 0xFF);
                    bytes[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
                }
                outPcmSamples.RemoveRange(0, ChunkSamples);
                AudioMeter.PushMicPcm16(bytes);

                if (isDuplex)
                {
                    // Gate faint speaker bleed while Vision is speaking so it doesn't loop on its own voice without headphones;
                    // real overlapping human speech (rms >= 0.032f) passes straight through for full-duplex barge-in.
                    if (visionSpeaking && rms < 0.032f)
                    {
                        if (duplexAudioQueue.Count < 8)
                            duplexAudioQueue.Enqueue(new byte[ChunkBytes]);
                    }
                    else
                    {
                        if (rms >= SpeechRmsThreshold) lastActivityUtc = DateTimeOffset.UtcNow;
                        if (duplexAudioQueue.Count < 8)
                            duplexAudioQueue.Enqueue(bytes);
                    }
                }
                else
                {
                    var now = DateTimeOffset.UtcNow;
                    var onsetThreshold = visionSpeaking ? 0.055f : SpeechRmsThreshold;
                    if (rms >= onsetThreshold)
                    {
                        lastSpeechUtc = now;
                        lastActivityUtc = now;
                    }
                    if ((now - lastSpeechUtc).TotalSeconds <= HangoverSeconds && client is { IsOpen: true } c)
                    {
                        Interlocked.Add(ref activeAudioMsPending, 200);
                        _ = SendAudioSafeAsync(c, bytes);
                    }
                }
            }
        };

        capture = cap;
        cap.StartRecording();
    }

    private static async Task SendAudioSafeAsync(GeminiLiveClient c, byte[] bytes)
    {
        try { await c.SendAudioAsync(bytes).ConfigureAwait(false); }
        catch (Exception ex) { AppLog.Info("live", $"audio send skipped: {ex.Message}"); }
    }

    private static float ReadMonoSample(byte[] buf, int frameIdx, int frameStride, int bytesPerSample, int channels, bool isFloat)
    {
        double sum = 0;
        int baseOffset = frameIdx * frameStride;
        for (int ch = 0; ch < channels; ch++)
        {
            int off = baseOffset + ch * bytesPerSample;
            if (off + bytesPerSample > buf.Length) break;
            if (isFloat && bytesPerSample == 4)
                sum += BitConverter.ToSingle(buf, off);
            else if (bytesPerSample == 2)
                sum += BitConverter.ToInt16(buf, off) / 32768.0;
            else if (bytesPerSample == 4)
                sum += BitConverter.ToInt32(buf, off) / 2147483648.0;
        }
        return (float)(sum / channels);
    }

    private async Task DuplexAudioLoopAsync(CancellationToken ct)
    {
        var zeroPcm = new byte[ChunkBytes];
        try
        {
            while (!ct.IsCancellationRequested && active)
            {
                var c = client;
                if (c is null || !c.IsOpen) break;

                byte[] payload = duplexAudioQueue.TryDequeue(out var captured) && activeCallApp() is null
                    ? captured
                    : zeroPcm;

                await c.SendAudioAsync(payload, ct).ConfigureAwait(false);
                await Task.Delay(200, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.Info("live", $"duplex keepalive error: {ex.Message}");
            if (active) _ = StopAsync("Gemini Live Duplex audio stream stopped.");
        }
    }

    private async Task VideoLoopAsync(CancellationToken ct)
    {
        byte[]? prevThumb = null;
        try
        {
            while (!ct.IsCancellationRequested && active)
            {
                var c = client;
                if (c is not null && c.IsOpen)
                {
                    var fg = Front.Current();
                    if (fg is not null && TimelinePrivacy.IsSensitiveWindow(fg.Exe, fg.Title))
                    {
                        await Task.Delay(1000, ct).ConfigureAwait(false);
                        continue;
                    }

                    var captured = CaptureScaledFrame(settings.LiveHighResVideo);
                    if (captured is { } frame)
                    {
                        var privacyKey = fg is not null ? $"{fg.Exe}|{fg.Title}" : "";
                        if (settings.LiveDecisionSidecar && privacyKey.Length > 0
                            && !string.Equals(privacyKey, lastPrivacyKey, StringComparison.Ordinal))
                        {
                            var apiKey = secrets.GetGeminiLiveKey();
                            if (!string.IsNullOrWhiteSpace(apiKey) && budget.CanStart(settings.LiveMonthlyBudgetUsd))
                            {
                                var dec = await decisionClient.EvaluateLivePrivacyScreenAsync(
                                    apiKey, frame.Jpeg, fg!.Name, fg.Title, ct).ConfigureAwait(false);
                                if (dec is not null)
                                {
                                    budget.RecordDecision(dec.InputTokens);
                                    lastPrivacyKey = privacyKey;
                                    lastPrivacyBlocked = dec.Answers.TryGetValue("is_sensitive_screen", out var sAns)
                                                         && sAns.IsYes(0.75, 0.70);
                                    if (lastPrivacyBlocked)
                                        AppLog.Info("live", $"decision privacy gate withheld frame ({dec.ElapsedMs}ms, {dec.ModelUsed})");
                                }
                            }
                            else
                            {
                                lastPrivacyKey = privacyKey;
                                lastPrivacyBlocked = false;
                            }
                        }

                        if (!settings.LiveDecisionSidecar)
                            lastPrivacyBlocked = false;

                        if (lastPrivacyBlocked)
                        {
                            await Task.Delay(1000, ct).ConfigureAwait(false);
                            continue;
                        }

                        var now = DateTimeOffset.UtcNow;
                        bool shouldSend = prevThumb is null
                                          || (now - lastVideoSentUtc).TotalSeconds >= VideoHeartbeatSeconds;
                        if (!shouldSend && prevThumb is not null)
                        {
                            var diff = WatchMath.CompareTiles(prevThumb, frame.Thumb);
                            shouldSend = WatchMath.SignificantTile(diff) || diff.GlobalMeanDelta >= 0.015;
                        }
                        if (shouldSend)
                        {
                            prevThumb = frame.Thumb;
                            lastVideoSentUtc = now;
                            Interlocked.Add(ref activeVideoMsPending, 1000);
                            await c.SendVideoAsync(frame.Jpeg, ct).ConfigureAwait(false);
                        }
                    }
                }
                await Task.Delay(1000, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.Info("live", $"video loop error: {ex.Message}");
        }
    }

    private async Task BudgetAndIdleLoopAsync(bool isDuplex, CancellationToken ct)
    {
        int ticks = 0;
        try
        {
            while (!ct.IsCancellationRequested && active)
            {
                await Task.Delay(1000, ct).ConfigureAwait(false);
                ticks++;

                double audioSec;
                double videoSec;
                if (isDuplex)
                {
                    audioSec = 1.0;
                    videoSec = videoActive ? 1.0 : 0.0;
                    Interlocked.Exchange(ref activeAudioMsPending, 0);
                    Interlocked.Exchange(ref activeVideoMsPending, 0);
                }
                else
                {
                    audioSec = Interlocked.Exchange(ref activeAudioMsPending, 0) / 1000.0;
                    videoSec = Interlocked.Exchange(ref activeVideoMsPending, 0) / 1000.0;
                }

                budget.Record(activeModel, audioSec, videoSec, save: ticks % 10 == 0);

                if (!budget.CanStart(settings.LiveMonthlyBudgetUsd))
                {
                    _ = StopAsync($"Monthly Gemini Live budget cap (${settings.LiveMonthlyBudgetUsd:F2}) reached.");
                    return;
                }

                var idleLimit = Math.Clamp(settings.LiveIdleTimeoutSec, 60, 1800);
                if ((DateTimeOffset.UtcNow - lastActivityUtc).TotalSeconds >= idleLimit)
                {
                    _ = StopAsync("Gemini Live paused after inactivity to save credits.");
                    return;
                }

                if (ticks % 2 == 0) StateChanged?.Invoke();
            }
        }
        catch (OperationCanceledException) { }
    }

    private void OnServerEvent(LiveServerEvent ev)
    {
        switch (ev)
        {
            case LiveServerEvent.AudioChunk chunk:
                lastActivityUtc = DateTimeOffset.UtcNow;
                try { playBuffer?.AddSamples(chunk.Pcm24k, 0, chunk.Pcm24k.Length); } catch { }
                break;

            case LiveServerEvent.Interrupted:
                AudioMeter.ResetVoice();
                try { playBuffer?.ClearBuffer(); } catch { }
                break;

            case LiveServerEvent.Transcript tr:
                lastActivityUtc = DateTimeOffset.UtcNow;
                HandleTranscript(tr);
                break;

            case LiveServerEvent.FunctionCall fc:
                lastActivityUtc = DateTimeOffset.UtcNow;
                _ = HandleFunctionCallAsync(fc);
                break;

            case LiveServerEvent.Error err:
                AppLog.Info("live", $"server error {err.Code}: {err.Message}");
                _ = StopAsync($"Gemini Live error: {err.Message}");
                break;

            case LiveServerEvent.Completed:
                if (active) _ = StopAsync("Gemini Live session ended.");
                break;
        }
    }

    private void HandleTranscript(LiveServerEvent.Transcript tr)
    {
        var map = string.Equals(tr.Source, "user", StringComparison.OrdinalIgnoreCase)
            ? userTranscripts
            : modelTranscripts;
        string current;
        lock (stateGate)
        {
            if (!map.TryGetValue(tr.TranscriptId, out var sb))
            {
                sb = new StringBuilder();
                map[tr.TranscriptId] = sb;
                if (map.Count > 12) map.Clear();
                if (!string.IsNullOrEmpty(tr.TranscriptId)) map[tr.TranscriptId] = sb;
            }
            if (!string.IsNullOrEmpty(tr.Text))
            {
                if (tr.IsFinal && sb.Length > 0 && tr.Text.Length >= sb.Length)
                    sb.Clear();
                sb.Append(tr.Text);
            }
            current = sb.ToString().Trim();
            if (string.Equals(tr.Source, "user", StringComparison.OrdinalIgnoreCase))
            {
                userCaption = current;
                if (tr.IsFinal && current.Length > 0) lastFinalUser = current;
            }
            else
            {
                modelCaption = current;
                if (tr.IsFinal && current.Length > 0)
                {
                    var req = lastFinalUser.Length > 0 ? lastFinalUser : "(Gemini Live voice)";
                    recordExchange(req, current);
                    lastFinalUser = "";
                }
            }
        }
        StateChanged?.Invoke();
    }

    private async Task HandleFunctionCallAsync(LiveServerEvent.FunctionCall fc)
    {
        try
        {
            if (string.Equals(fc.Name, GeminiLiveClient.ActionToolName, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(fc.Directive))
            {
                var directive = fc.Directive.Trim();
                if (settings.LiveDecisionSidecar)
                {
                    var apiKey = secrets.GetGeminiLiveKey();
                    if (!string.IsNullOrWhiteSpace(apiKey) && budget.CanStart(settings.LiveMonthlyBudgetUsd))
                    {
                        var fg = Front.Current();
                        var gate = await decisionClient.EvaluateLiveActionGateAsync(
                            apiKey, directive, fg?.Name ?? "", fg?.Title ?? "", sessionCts?.Token ?? CancellationToken.None).ConfigureAwait(false);
                        if (gate is not null)
                        {
                            budget.RecordDecision(gate.InputTokens);
                            var inj = gate.Answers.TryGetValue("is_prompt_injection", out var ia) ? ia : null;
                            var dest = gate.Answers.TryGetValue("is_destructive", out var da) ? da : null;
                            var bg = gate.Answers.TryGetValue("can_run_background", out var ba) ? ba : null;
                            var dom = gate.Answers.TryGetValue("domain", out var domA) ? domA.Choice : null;
                            AppLog.Info("live", $"decision gate {gate.ElapsedMs}ms ({gate.ModelUsed}): inj={inj?.Noul:F2} dest={dest?.Noul:F2} bg={bg?.Noul:F2} domain={dom}");
                            if (inj is not null && inj.IsYes(0.80, 0.75))
                            {
                                if (client is { IsOpen: true } blockedClient)
                                    await blockedClient.SendFunctionResultAsync(fc.CallId, fc.Name, "Blocked suspected prompt injection in action directive.", isError: true).ConfigureAwait(false);
                                return;
                            }
                        }
                    }
                }

                var resultSummary = await dispatchDirective(directive, sessionCts?.Token ?? CancellationToken.None).ConfigureAwait(false);
                if (client is { IsOpen: true } c)
                    await c.SendFunctionResultAsync(fc.CallId, fc.Name, string.IsNullOrWhiteSpace(resultSummary) ? "Done." : resultSummary, isError: false).ConfigureAwait(false);
            }
            else if (client is { IsOpen: true } c)
            {
                await c.SendFunctionResultAsync(fc.CallId, fc.Name, "Unknown action.", isError: true).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            AppLog.Info("live", $"tool error: {ex.Message}");
        }
    }

    private static (byte[] Jpeg, byte[] Thumb)? CaptureScaledFrame(bool highRes)
    {
        try
        {
            var fg = Native.GetForegroundWindow();
            var screen = fg != 0 ? Forms.Screen.FromHandle(fg) : Forms.Screen.PrimaryScreen;
            if (screen is null) return null;
            var bounds = screen.Bounds;
            if (bounds.Width <= 0 || bounds.Height <= 0) return null;

            using var raw = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(raw))
            {
                g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
                ScreenLook.DrawCursor(g, bounds.Left, bounds.Top, bounds.Width, bounds.Height);
            }

            using var thumbBmp = new Bitmap(WatchMath.ThumbWidth, WatchMath.ThumbHeight, PixelFormat.Format24bppRgb);
            using (var gThumb = Graphics.FromImage(thumbBmp))
            {
                gThumb.InterpolationMode = InterpolationMode.Bilinear;
                gThumb.DrawImage(raw, 0, 0, WatchMath.ThumbWidth, WatchMath.ThumbHeight);
            }
            var thumb = new byte[WatchMath.ThumbWidth * WatchMath.ThumbHeight];
            var bd = thumbBmp.LockBits(new Rectangle(0, 0, WatchMath.ThumbWidth, WatchMath.ThumbHeight), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                var row = new byte[bd.Stride];
                for (int y = 0; y < WatchMath.ThumbHeight; y++)
                {
                    Marshal.Copy(bd.Scan0 + y * bd.Stride, row, 0, bd.Stride);
                    int off = y * WatchMath.ThumbWidth;
                    for (int x = 0; x < WatchMath.ThumbWidth; x++)
                    {
                        int p = x * 3;
                        thumb[off + x] = (byte)((row[p + 2] * 77 + row[p + 1] * 150 + row[p] * 29) >> 8);
                    }
                }
            }
            finally { thumbBmp.UnlockBits(bd); }

            int tw = highRes ? 1280 : 640;
            int th = highRes ? 720 : 360;
            using var scaled = new Bitmap(tw, th, PixelFormat.Format24bppRgb);
            using (var gScaled = Graphics.FromImage(scaled))
            {
                gScaled.InterpolationMode = InterpolationMode.HighQualityBilinear;
                gScaled.DrawImage(raw, 0, 0, tw, th);
            }

            byte[] jpeg = EncodeJpeg(scaled, highRes ? 72L : 65L);
            if (jpeg.Length > MaxVideoJpegBytes)
                jpeg = EncodeJpeg(scaled, highRes ? 52L : 45L);
            return (jpeg, thumb);
        }
        catch { return null; }
    }

    private static byte[] EncodeJpeg(Bitmap bmp, long quality)
    {
        using var ms = new MemoryStream();
        if (JpegCodec is not null)
        {
            using var enc = new EncoderParameters(1);
            enc.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
            bmp.Save(ms, JpegCodec, enc);
        }
        else
        {
            bmp.Save(ms, ImageFormat.Jpeg);
        }
        return ms.ToArray();
    }

    public async Task StopAsync(string? reason = null)
    {
        bool wasActive;
        lock (stateGate)
        {
            wasActive = active || connecting;
            active = false;
            connecting = false;
            videoActive = false;
            statusText = reason ?? "Gemini Live stopped.";
        }
        if (!wasActive) return;

        AppLog.Info("live", $"stopping: {reason ?? "user"}");
        await CleanupAsync().ConfigureAwait(false);
        budget.Save();
        StateChanged?.Invoke();
        Stopped?.Invoke(reason ?? "Gemini Live stopped.");
    }

    private async Task CleanupAsync()
    {
        try { sessionCts?.Cancel(); } catch { }
        try { capture?.StopRecording(); } catch { }
        try { capture?.Dispose(); } catch { }
        capture = null;
        try { captureDevice?.Dispose(); } catch { }
        captureDevice = null;

        try { player?.Stop(); } catch { }
        try { player?.Dispose(); } catch { }
        player = null;
        playBuffer = null;

        var c = client;
        client = null;
        if (c is not null)
        {
            try { await c.DisposeAsync().ConfigureAwait(false); } catch { }
        }

        try { sessionCts?.Dispose(); } catch { }
        sessionCts = null;
        AudioMeter.ResetVoice();
        AudioMeter.ResetMic();
    }

    public void Dispose()
    {
        active = false;
        connecting = false;
        try { sessionCts?.Cancel(); } catch { }
        try { capture?.StopRecording(); } catch { }
        try { capture?.Dispose(); } catch { }
        try { captureDevice?.Dispose(); } catch { }
        try { player?.Stop(); } catch { }
        try { player?.Dispose(); } catch { }
        var c = client;
        client = null;
        if (c is not null)
        {
            try { c.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2)); } catch { }
        }
        try { sessionCts?.Dispose(); } catch { }
        try { decisionClient.Dispose(); } catch { }
        budget.Save();
    }
}
