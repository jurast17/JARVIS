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
/// a single paired owner Chat ID via one-time <c>/pair &lt;PIN&gt;</c>.
/// </summary>
internal sealed class TelegramRemoteBridge : IDisposable
{
    public const string TokenSecretKey = "telegram-bot-token";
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

    private CancellationTokenSource? cts;
    private long lastUpdateId;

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
    }

    public void Start()
    {
        Stop();
        var botToken = secrets.Get(TokenSecretKey);
        if (string.IsNullOrWhiteSpace(botToken)) return;

        cts = new CancellationTokenSource();
        var ct = cts.Token;
        _ = Task.Run(() => PollLoopAsync(botToken, ct), ct);
        AppLog.Info("telegram-remote", "started long-polling loop");
        StateChanged?.Invoke();
    }

    public void Stop()
    {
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

                foreach (var upd in results.EnumerateArray())
                {
                    if (upd.TryGetProperty("update_id", out var uid))
                        lastUpdateId = Math.Max(lastUpdateId, uid.GetInt64());
                    if (!upd.TryGetProperty("message", out var msg)) continue;
                    await HandleMessageAsync(botToken, msg, ct).ConfigureAwait(false);
                }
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

        // Pairing gate: if no owner chat ID is paired yet, only accept /pair <PIN>.
        if (settings.TelegramChatId == 0)
        {
            var parsedPair = RemoteCompanionProtocol.ParseTelegramCommand(text);
            if (parsedPair.Kind == TelegramCommandKind.Pair && RemoteCompanionProtocol.ConstantTimeEquals(parsedPair.Argument, getCurrentPin()))
            {
                settings.TelegramChatId = chatId;
                settings.Save();
                onPairedChanged();
                await SendMessageAsync(botToken, chatId, "J.A.R.V.I.S paired to this chat. Send any text, voice note, /status, /screen, /telemetry, /workflows, or /stop.", ct).ConfigureAwait(false);
            }
            return;
        }

        // Strict single-owner lock.
        if (chatId != settings.TelegramChatId) return;

        // Voice message transcription via FFmpeg -> local Parakeet v3.
        if (msg.TryGetProperty("voice", out var voice) && voice.TryGetProperty("file_id", out var fidEl) && fidEl.GetString() is { Length: > 0 } fileId)
        {
            var transcript = await TranscribeTelegramVoiceAsync(botToken, fileId, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(transcript))
            {
                await SendMessageAsync(botToken, chatId, "Could not transcribe voice note (install FFmpeg and ensure Parakeet v3 is ready).", ct).ConfigureAwait(false);
                return;
            }
            await SendMessageAsync(botToken, chatId, $"Heard: {transcript}", ct).ConfigureAwait(false);
            await DispatchAndReplyAsync(botToken, chatId, transcript, ct).ConfigureAwait(false);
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
                await DispatchAndReplyAsync(botToken, chatId, cmd.Argument, ct).ConfigureAwait(false);
                break;
        }
    }

    private async Task DispatchAndReplyAsync(string botToken, long chatId, string directive, CancellationToken ct)
    {
        var prev = getLatestAnswer();
        onCommand(directive);
        // Poll briefly for the new answer without blocking any UI thread.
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
                await proc.WaitForExitAsync(ct).ConfigureAwait(false);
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
        catch { return null; }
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
