using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Opt-in Telegram Remote Companion bridge (zero NuGet packages, pure Bot API long-polling).
/// Token is stored strictly encrypted in DPAPI (<c>telegram-bot-token</c>) and locked to
/// a single paired owner Chat ID via rate-limited one-time <c>/pair &lt;PIN&gt;</c>.
/// Commands dispatch asynchronously so <c>/stop</c>, <c>/approve</c>, and <c>/deny</c> respond immediately.
/// </summary>
internal sealed class TelegramRemoteBridge : IDisposable
{
    public const string TokenSecretKey = "telegram-bot-token";
    private const int MaxPairFails = 5;
    private const int MaxTrackedPairChats = 256;
    private static readonly TimeSpan PairLockoutDuration = TimeSpan.FromMinutes(15);
    private static readonly string OffsetPath = Path.Combine(Settings.LocalFolder, "telegram-offset.txt");
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(45) };

    private readonly Settings settings;
    private readonly DpapiSecretStore secrets;
    private readonly Func<string> getCurrentPin;
    private readonly Func<string> getStatusText;
    private readonly Func<string> getWorkflowsText;
    private readonly Func<string?> getLatestAnswer;
    private readonly Action<string> onCommand;
    private readonly Func<float[], Task<string>> onVoicePcm16k;
    private readonly Action<bool> onConfirm;
    private readonly Action onStop;
    private readonly Func<byte[]?> captureScreenshotJpeg;
    private readonly Action onPairedChanged;

    private readonly object pairGate = new();
    private readonly Dictionary<long, (int Fails, DateTimeOffset LockUntil, DateTimeOffset LastSeen, bool NotifiedLock)> pairFails = new();
    private int globalPairFails;
    private DateTimeOffset globalPairLockUntil = DateTimeOffset.MinValue;

    private readonly object dispatchGate = new();
    private readonly ConcurrentDictionary<int, Task> activeTasks = new();
    private CancellationTokenSource? activeDispatchCts;
    private int taskSeq;

    private CancellationTokenSource? cts;
    private long lastUpdateId;

    /// <summary>Optional atomic PIN validator/rotator (e.g. <see cref="RemoteWebServer.TryConsumePairingPin"/>).</summary>
    public Func<string, bool>? TryConsumePin { get; set; }

    public bool Running => cts is not null && !cts.IsCancellationRequested;
    public event Action? StateChanged;

    public TelegramRemoteBridge(
        Settings settings,
        DpapiSecretStore secrets,
        Func<string> getCurrentPin,
        Func<string> getStatusText,
        Func<string> getWorkflowsText,
        Func<string?> getLatestAnswer,
        Action<string> onCommand,
        Func<float[], Task<string>> onVoicePcm16k,
        Action<bool> onConfirm,
        Action onStop,
        Func<byte[]?> captureScreenshotJpeg,
        Action onPairedChanged)
    {
        this.settings = settings;
        this.secrets = secrets;
        this.getCurrentPin = getCurrentPin;
        this.getStatusText = getStatusText;
        this.getWorkflowsText = getWorkflowsText;
        this.getLatestAnswer = getLatestAnswer;
        this.onCommand = onCommand;
        this.onVoicePcm16k = onVoicePcm16k;
        this.onConfirm = onConfirm;
        this.onStop = onStop;
        this.captureScreenshotJpeg = captureScreenshotJpeg;
        this.onPairedChanged = onPairedChanged;
        lastUpdateId = LoadPersistedOffset();
    }

    public void Start()
    {
        Stop();
        var botToken = secrets.Get(TokenSecretKey);
        if (string.IsNullOrWhiteSpace(botToken)) return;

        lastUpdateId = Math.Max(lastUpdateId, LoadPersistedOffset());
        cts = new CancellationTokenSource();
        var ct = cts.Token;
        _ = Task.Run(() => PollLoopAsync(botToken, ct), ct);
        AppLog.Info("telegram-remote", $"started long-polling loop (offset={lastUpdateId})");
        StateChanged?.Invoke();
    }

    public void Stop()
    {
        CancelActiveDispatch();
        if (cts is null) return;
        try { cts.Cancel(); } catch { }
        cts.Dispose();
        cts = null;
        StateChanged?.Invoke();
    }

    private async Task PollLoopAsync(string botToken, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var url = $"https://api.telegram.org/bot{botToken}/getUpdates?timeout=25&offset={lastUpdateId + 1}";
                using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    await Task.Delay(5000, ct).ConfigureAwait(false);
                    continue;
                }
                var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("result", out var results) || results.ValueKind != JsonValueKind.Array)
                    continue;

                var prevOffset = lastUpdateId;
                foreach (var upd in results.EnumerateArray())
                {
                    if (upd.TryGetProperty("update_id", out var uid))
                        lastUpdateId = Math.Max(lastUpdateId, uid.GetInt64());
                    if (!upd.TryGetProperty("message", out var msg)) continue;
                    await HandleMessageAsync(botToken, msg, ct).ConfigureAwait(false);
                }

                if (lastUpdateId > prevOffset)
                    SavePersistedOffset(lastUpdateId);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception e)
            {
                Native.Log("telegram poll", e);
                try { await Task.Delay(5000, ct).ConfigureAwait(false); } catch { break; }
            }
        }
    }

    private async Task HandleMessageAsync(string botToken, JsonElement msg, CancellationToken ct)
    {
        if (!msg.TryGetProperty("chat", out var chat) || !chat.TryGetProperty("id", out var cidEl)) return;
        var chatId = cidEl.GetInt64();
        var text = msg.TryGetProperty("text", out var tEl) && tEl.ValueKind == JsonValueKind.String ? (tEl.GetString() ?? "") : "";

        // Pairing gate: if no owner chat ID is paired yet, only accept rate-limited /pair <PIN>.
        if (settings.TelegramChatId == 0)
        {
            var parsedPair = RemoteCompanionProtocol.ParseTelegramCommand(text);
            if (parsedPair.Kind != TelegramCommandKind.Pair || string.IsNullOrWhiteSpace(parsedPair.Argument))
                return;

            if (!CheckPairRateLimit(chatId, out var notifyLock))
            {
                if (notifyLock)
                    await SendMessageAsync(botToken, chatId, "Too many failed pairing attempts. Pairing is locked for 15 minutes.", ct).ConfigureAwait(false);
                return;
            }

            var pinOk = TryConsumePin is not null
                ? TryConsumePin(parsedPair.Argument)
                : RemoteCompanionProtocol.ConstantTimeEquals(parsedPair.Argument, getCurrentPin());

            if (pinOk)
            {
                ClearPairFails(chatId);
                settings.TelegramChatId = chatId;
                settings.Save();
                onPairedChanged();
                await SendMessageAsync(botToken, chatId, "J.A.R.V.I.S paired to this chat. Send any text, voice note, /status, /screen, /telemetry, /workflows, /approve, /deny, or /stop.", ct).ConfigureAwait(false);
            }
            else
            {
                var (locked, backoffSec) = RecordPairFail(chatId);
                if (locked)
                    await SendMessageAsync(botToken, chatId, "Too many failed pairing attempts. Pairing is locked for 15 minutes.", ct).ConfigureAwait(false);
                else if (backoffSec <= 8)
                    await SendMessageAsync(botToken, chatId, "Invalid or expired PIN.", ct).ConfigureAwait(false);
            }
            return;
        }

        // Strict single-owner lock.
        if (chatId != settings.TelegramChatId) return;

        // Voice message transcription + dispatch runs asynchronously so /stop, /approve, /deny stay instant.
        if (msg.TryGetProperty("voice", out var voice) && voice.TryGetProperty("file_id", out var fidEl) && fidEl.GetString() is { Length: > 0 } fileId)
        {
            var capturedFileId = fileId;
            TrackBackgroundWork(async workCt =>
            {
                var transcript = await TranscribeTelegramVoiceAsync(botToken, capturedFileId, workCt).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(transcript))
                {
                    await SendMessageAsync(botToken, chatId, "Could not transcribe voice note (install FFmpeg and ensure Parakeet v3 is ready).", workCt).ConfigureAwait(false);
                    return;
                }
                await SendMessageAsync(botToken, chatId, $"Heard: {transcript}", workCt).ConfigureAwait(false);
                await DispatchAndReplyAsync(botToken, chatId, transcript, workCt).ConfigureAwait(false);
            }, ct);
            return;
        }

        var cmd = RemoteCompanionProtocol.ParseTelegramCommand(text);
        switch (cmd.Kind)
        {
            case TelegramCommandKind.Status:
                await SendMessageAsync(botToken, chatId, getStatusText(), ct).ConfigureAwait(false);
                break;
            case TelegramCommandKind.Telemetry:
                await SendMessageAsync(botToken, chatId, SystemTelemetryRules.FormatDetailedReport(SystemDiagnosticsBridge.TakeSnapshot(), SystemDiagnosticsBridge.TopProcesses(5)), ct).ConfigureAwait(false);
                break;
            case TelegramCommandKind.Workflows:
                await SendMessageAsync(botToken, chatId, getWorkflowsText(), ct).ConfigureAwait(false);
                break;
            case TelegramCommandKind.Stop:
                CancelActiveDispatch();
                onStop();
                await SendMessageAsync(botToken, chatId, "Stopped.", ct).ConfigureAwait(false);
                break;
            case TelegramCommandKind.Approve:
                onConfirm(true);
                await SendMessageAsync(botToken, chatId, "Approved.", ct).ConfigureAwait(false);
                break;
            case TelegramCommandKind.Deny:
                onConfirm(false);
                await SendMessageAsync(botToken, chatId, "Denied.", ct).ConfigureAwait(false);
                break;
            case TelegramCommandKind.Screen:
            {
                var jpeg = captureScreenshotJpeg();
                if (jpeg is null || jpeg.Length == 0)
                    await SendMessageAsync(botToken, chatId, "Screenshot unavailable or blocked (password app).", ct).ConfigureAwait(false);
                else
                    await SendPhotoAsync(botToken, chatId, jpeg, "J.A.R.V.I.S PC Snapshot", ct).ConfigureAwait(false);
                break;
            }
            case TelegramCommandKind.Directive:
            {
                var directive = cmd.Argument;
                TrackBackgroundWork(workCt => DispatchAndReplyAsync(botToken, chatId, directive, workCt), ct);
                break;
            }
        }
    }

    private void TrackBackgroundWork(Func<CancellationToken, Task> work, CancellationToken serverCt)
    {
        CancellationTokenSource linked;
        CancellationToken workToken;
        lock (dispatchGate)
        {
            try { activeDispatchCts?.Cancel(); } catch { }
            linked = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
            activeDispatchCts = linked;
            workToken = linked.Token;
        }

        var id = Interlocked.Increment(ref taskSeq);
        var task = Task.Run(async () =>
        {
            try
            {
                await work(workToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                Native.Log("telegram dispatch", e);
            }
            finally
            {
                activeTasks.TryRemove(id, out _);
                lock (dispatchGate)
                {
                    if (ReferenceEquals(activeDispatchCts, linked))
                        activeDispatchCts = null;
                }
                try { linked.Dispose(); } catch { }
            }
        }, CancellationToken.None);
        activeTasks[id] = task;
    }

    private void CancelActiveDispatch()
    {
        lock (dispatchGate)
        {
            try { activeDispatchCts?.Cancel(); } catch { }
            activeDispatchCts = null;
        }
    }

    private bool CheckPairRateLimit(long chatId, out bool shouldNotifyLock)
    {
        shouldNotifyLock = false;
        var now = DateTimeOffset.UtcNow;
        lock (pairGate)
        {
            if (now < globalPairLockUntil) return false;
            if (pairFails.TryGetValue(chatId, out var st) && now < st.LockUntil)
            {
                if (st.Fails >= MaxPairFails && !st.NotifiedLock)
                {
                    pairFails[chatId] = (st.Fails, st.LockUntil, now, true);
                    shouldNotifyLock = true;
                }
                return false;
            }
            return true;
        }
    }

    private (bool Locked, int BackoffSeconds) RecordPairFail(long chatId)
    {
        var now = DateTimeOffset.UtcNow;
        lock (pairGate)
        {
            if (!pairFails.ContainsKey(chatId) && pairFails.Count >= MaxTrackedPairChats)
            {
                var oldest = pairFails.OrderBy(kv => kv.Value.LastSeen).First().Key;
                pairFails.Remove(oldest);
            }
            var prev = pairFails.TryGetValue(chatId, out var st) ? st : (Fails: 0, LockUntil: DateTimeOffset.MinValue, LastSeen: now, NotifiedLock: false);
            var fails = prev.Fails + 1;
            globalPairFails++;
            if (globalPairFails >= MaxPairFails * 2)
                globalPairLockUntil = now.Add(PairLockoutDuration);

            // Exponential backoff: 2s, 8s, 30s, 120s, and 15-minute lockout on 5th+ failure.
            int backoffSec = fails switch
            {
                1 => 2,
                2 => 8,
                3 => 30,
                4 => 120,
                _ => (int)PairLockoutDuration.TotalSeconds,
            };
            bool locked = fails >= MaxPairFails;
            pairFails[chatId] = (fails, now.AddSeconds(backoffSec), now, locked);
            return (locked, backoffSec);
        }
    }

    private void ClearPairFails(long chatId)
    {
        lock (pairGate)
        {
            pairFails.Remove(chatId);
            globalPairFails = 0;
            globalPairLockUntil = DateTimeOffset.MinValue;
        }
    }

    private async Task DispatchAndReplyAsync(string botToken, long chatId, string directive, CancellationToken ct)
    {
        var prev = getLatestAnswer();
        onCommand(directive);
        // Poll briefly for the new answer without blocking the Telegram poll loop or UI thread.
        for (int i = 0; i < 22; i++)
        {
            await Task.Delay(1000, ct).ConfigureAwait(false);
            var cur = getLatestAnswer();
            if (!string.IsNullOrWhiteSpace(cur) && cur != prev)
            {
                await SendMessageAsync(botToken, chatId, cur, ct).ConfigureAwait(false);
                return;
            }
        }
        await SendMessageAsync(botToken, chatId, "Working on it. Send /status or /screen to check progress.", ct).ConfigureAwait(false);
    }

    private async Task<string?> TranscribeTelegramVoiceAsync(string botToken, string fileId, CancellationToken ct)
    {
        try
        {
            var metaJson = await Http.GetStringAsync($"https://api.telegram.org/bot{botToken}/getFile?file_id={Uri.EscapeDataString(fileId)}", ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(metaJson);
            var filePath = doc.RootElement.GetProperty("result").GetProperty("file_path").GetString();
            if (string.IsNullOrWhiteSpace(filePath)) return null;

            var oggBytes = await Http.GetByteArrayAsync($"https://api.telegram.org/file/bot{botToken}/{filePath}", ct).ConfigureAwait(false);
            var tmpDir = Path.Combine(Settings.LocalFolder, "temp");
            Directory.CreateDirectory(tmpDir);
            var oggPath = Path.Combine(tmpDir, $"tg_{Guid.NewGuid():N}.ogg");
            var wavPath = Path.Combine(tmpDir, $"tg_{Guid.NewGuid():N}.wav");
            try
            {
                await File.WriteAllBytesAsync(oggPath, oggBytes, ct).ConfigureAwait(false);
                var ffmpeg = FindFfmpeg();
                if (ffmpeg is null) return null;

                var psi = new ProcessStartInfo(ffmpeg)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                psi.ArgumentList.Add("-y");
                psi.ArgumentList.Add("-i"); psi.ArgumentList.Add(oggPath);
                psi.ArgumentList.Add("-ac"); psi.ArgumentList.Add("1");
                psi.ArgumentList.Add("-ar"); psi.ArgumentList.Add("16000");
                psi.ArgumentList.Add("-f"); psi.ArgumentList.Add("wav");
                psi.ArgumentList.Add(wavPath);
                using var proc = Process.Start(psi);
                if (proc is null) return null;

                using var ffTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                ffTimeout.CancelAfter(TimeSpan.FromSeconds(30));

                // Drain stdout and stderr concurrently with WaitForExitAsync so OS pipe buffers never deadlock.
                var stdoutTask = proc.StandardOutput.ReadToEndAsync(ffTimeout.Token);
                var stderrTask = proc.StandardError.ReadToEndAsync(ffTimeout.Token);
                try
                {
                    await proc.WaitForExitAsync(ffTimeout.Token).ConfigureAwait(false);
                    await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                    if (ct.IsCancellationRequested) throw;
                    return null;
                }

                if (!File.Exists(wavPath)) return null;

                var wavBytes = await File.ReadAllBytesAsync(wavPath, ct).ConfigureAwait(false);
                if (!RemoteCompanionProtocol.TryDecodeWavPcm16k(wavBytes, out var pcm)) return null;
                return await onVoicePcm16k(pcm).ConfigureAwait(false);
            }
            finally
            {
                try { if (File.Exists(oggPath)) File.Delete(oggPath); } catch { }
                try { if (File.Exists(wavPath)) File.Delete(wavPath); } catch { }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    private static long LoadPersistedOffset()
    {
        try
        {
            if (File.Exists(OffsetPath) && long.TryParse(File.ReadAllText(OffsetPath).Trim(), out var id) && id > 0)
                return id;
        }
        catch { }
        return 0;
    }

    private static void SavePersistedOffset(long offset)
    {
        try
        {
            var dir = Path.GetDirectoryName(OffsetPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = OffsetPath + ".tmp";
            File.WriteAllText(tmp, offset.ToString());
            File.Move(tmp, OffsetPath, overwrite: true);
        }
        catch { }
    }

    private static string? FindFfmpeg()
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim(), "ffmpeg.exe");
                if (File.Exists(p)) return p;
            }
            catch { }
        }
        return null;
    }

    private static async Task SendMessageAsync(string botToken, long chatId, string text, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new { chat_id = chatId, text = Native.Prefix(text, 3800) });
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var _ = await Http.PostAsync($"https://api.telegram.org/bot{botToken}/sendMessage", content, ct).ConfigureAwait(false);
    }

    private static async Task SendPhotoAsync(string botToken, long chatId, byte[] jpeg, string caption, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(chatId.ToString()), "chat_id");
        form.Add(new StringContent(caption), "caption");
        var imgContent = new ByteArrayContent(jpeg);
        imgContent.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(imgContent, "photo", "jarvis.jpg");
        using var _ = await Http.PostAsync($"https://api.telegram.org/bot{botToken}/sendPhoto", form, ct).ConfigureAwait(false);
    }

    public void Dispose() => Stop();
}
