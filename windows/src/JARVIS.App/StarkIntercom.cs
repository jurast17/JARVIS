using System.Diagnostics;
using System.IO;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// "Stark Intercom" — 2-way real-time phone voice call engine over native .NET 10 WebSocket
/// plus zero-shell Tailscale Serve HTTPS automation so mobile browsers gain Secure Context
/// microphone access (<c>https://&lt;host&gt;.ts.net</c>) without manual certificates.
/// </summary>
internal static class StarkIntercom
{
    /// <summary>Hard upper bound per utterance: 30 seconds of 16 kHz mono Int16 PCM (960 KB).</summary>
    public const int MaxUtterancePcmBytes = 960_000;

    private const int MaxControlFrameBytes = 600 * 1024; // supports base64 JPEG camera frames
    private const int MaxFrameBytes = 400 * 1024;
    private static readonly TimeSpan FrameFreshnessWindow = TimeSpan.FromSeconds(25);
    private const int MinSpeechSamples16k = 3_200; // 200 ms @ 16 kHz
    private const int BinarySendChunkBytes = 64 * 1024;
    private const float VadSpeechRms = 0.014f;
    private const double VadSilenceEndSeconds = 1.05;
    private static readonly TimeSpan TailscaleCliTimeout = TimeSpan.FromSeconds(10);

    // ---- Tailscale Serve HTTPS Helper --------------------------------------------------------------------------

    public static bool IsTailscaleInstalled() => TryResolveTailscaleExe() is not null;

    public static async Task<string?> GetTailscaleHttpsUrlAsync(int localPort, CancellationToken ct = default)
    {
        _ = Math.Clamp(localPort, 1024, 65535);
        var exe = TryResolveTailscaleExe();
        if (exe is null) return null;

        var res = await RunTailscaleAsync(exe, new[] { "status", "--json" }, ct).ConfigureAwait(false);
        if (!res.Ok || string.IsNullOrWhiteSpace(res.StdOut)) return null;

        var dns = ParseTailscaleDnsName(res.StdOut);
        return dns is not null ? $"https://{dns}" : null;
    }

    public static async Task<(bool Ok, string? HttpsUrl, string Message)> EnableTailscaleServeAsync(
        int localPort,
        CancellationToken ct = default)
    {
        var port = Math.Clamp(localPort, 1024, 65535);
        var exe = TryResolveTailscaleExe();
        if (exe is null)
            return (false, null, L.T("Tailscale CLI not found on this PC.", "Tailscale CLI не знайдено на цьому ПК."));

        var target = $"http://127.0.0.1:{port}";
        var res = await RunTailscaleAsync(exe, new[] { "serve", "--bg", target }, ct).ConfigureAwait(false);
        if (!res.Ok)
        {
            var err = FirstNonEmpty(res.StdErr, res.StdOut, $"tailscale serve exited with code {res.ExitCode}");
            AppLog.Info("stark-intercom", $"tailscale serve failed: {err}");
            return (false, null, err);
        }

        var url = await GetTailscaleHttpsUrlAsync(port, ct).ConfigureAwait(false);
        var msg = url is not null
            ? L.T($"Tailscale HTTPS active: {url}", $"Tailscale HTTPS активний: {url}")
            : L.T("Tailscale Serve enabled.", "Tailscale Serve увімкнено.");
        AppLog.Info("stark-intercom", $"tailscale serve enabled on {target} ({url ?? "no dns"})");
        return (true, url, msg);
    }

    public static async Task<(bool Ok, string Message)> DisableTailscaleServeAsync(CancellationToken ct = default)
    {
        var exe = TryResolveTailscaleExe();
        if (exe is null)
            return (false, L.T("Tailscale CLI not found on this PC.", "Tailscale CLI не знайдено на цьому ПК."));

        var res = await RunTailscaleAsync(exe, new[] { "serve", "reset" }, ct).ConfigureAwait(false);
        if (!res.Ok)
        {
            var err = FirstNonEmpty(res.StdErr, res.StdOut, $"tailscale serve reset exited with code {res.ExitCode}");
            return (false, err);
        }

        AppLog.Info("stark-intercom", "tailscale serve reset");
        return (true, L.T("Tailscale HTTPS disabled.", "Tailscale HTTPS вимкнено."));
    }

    private static string? TryResolveTailscaleExe()
    {
        string[] known =
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Tailscale", "tailscale.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tailscale", "tailscale.exe"),
        };
        foreach (var path in known)
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                return path;
        }

        var envPath = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in envPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim().Trim('"'), "tailscale.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch { }
        }
        return null;
    }

    private static async Task<(bool Ok, int ExitCode, string StdOut, string StdErr)> RunTailscaleAsync(
        string exePath,
        IReadOnlyList<string> args,
        CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TailscaleCliTimeout);
        var token = timeoutCts.Token;

        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        Process? proc = null;
        try
        {
            proc = Process.Start(psi);
            if (proc is null)
                return (false, -1, "", "Failed to start tailscale process.");

            // Drain stdout and stderr concurrently to avoid pipe deadlocks.
            var outTask = proc.StandardOutput.ReadToEndAsync(token);
            var errTask = proc.StandardError.ReadToEndAsync(token);
            await proc.WaitForExitAsync(token).ConfigureAwait(false);
            var stdout = await outTask.ConfigureAwait(false);
            var stderr = await errTask.ConfigureAwait(false);
            return (proc.ExitCode == 0, proc.ExitCode, stdout.Trim(), stderr.Trim());
        }
        catch (OperationCanceledException)
        {
            try { proc?.Kill(entireProcessTree: true); } catch { }
            if (ct.IsCancellationRequested) throw;
            return (false, -1, "", "Tailscale CLI timed out.");
        }
        catch (Exception e)
        {
            try { proc?.Kill(entireProcessTree: true); } catch { }
            return (false, -1, "", e.Message);
        }
        finally
        {
            proc?.Dispose();
        }
    }

    private static string? ParseTailscaleDnsName(string statusJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(statusJson);
            var root = doc.RootElement;
            if (root.TryGetProperty("BackendState", out var stateEl)
                && stateEl.ValueKind == JsonValueKind.String
                && !string.Equals(stateEl.GetString(), "Running", StringComparison.OrdinalIgnoreCase))
                return null;

            if (!root.TryGetProperty("Self", out var selfEl) || selfEl.ValueKind != JsonValueKind.Object)
                return null;
            if (!selfEl.TryGetProperty("DNSName", out var dnsEl) || dnsEl.ValueKind != JsonValueKind.String)
                return null;

            var dns = (dnsEl.GetString() ?? "").Trim().TrimEnd('.');
            if (dns.Length == 0 || !dns.Contains('.')) return null;
            foreach (var ch in dns)
            {
                if (!(char.IsLetterOrDigit(ch) || ch is '-' or '.'))
                    return null;
            }
            return dns;
        }
        catch
        {
            return null;
        }
    }

    private static string FirstNonEmpty(params string?[] candidates)
    {
        foreach (var c in candidates)
            if (!string.IsNullOrWhiteSpace(c)) return c.Trim();
        return "";
    }

    // ---- 2-Way Phone Voice Call WebSocket Handler --------------------------------------------------------------

    /// <summary>
    /// Runs an authenticated 2-way phone voice session over an already-upgraded RFC 6455 stream.
    /// Binary frames carry 16 kHz mono Int16 PCM chunks (bounded at 30 s / 960 KB per utterance),
    /// flushed on explicit <c>{"type":"end_turn"}</c> or VAD silence. Text <c>{"type":"barge_in"}</c>
    /// cancels any in-flight reply/synthesis immediately.
    /// </summary>
    public static Task HandleWebSocketAsync(
        Stream stream,
        string subProtocol,
        Func<float[], Task<string>> transcribeAsync,
        Func<string, CancellationToken, Task<string>> askBrainAsync,
        Func<string, CancellationToken, Task<byte[]?>> synthesizeAudioAsync,
        Action? onBargeIn = null,
        CancellationToken ct = default) =>
        HandleWebSocketAsync(
            stream,
            subProtocol,
            transcribeAsync,
            (text, _, tct) => askBrainAsync(text, tct),
            synthesizeAudioAsync,
            onBargeIn,
            ct);

    public static async Task HandleWebSocketAsync(
        Stream stream,
        string subProtocol,
        Func<float[], Task<string>> transcribeAsync,
        Func<string, byte[]?, CancellationToken, Task<string>> askVisionBrainAsync,
        Func<string, CancellationToken, Task<byte[]?>> synthesizeAudioAsync,
        Action? onBargeIn = null,
        CancellationToken ct = default)
    {
        var opts = new WebSocketCreationOptions
        {
            IsServer = true,
            SubProtocol = string.IsNullOrWhiteSpace(subProtocol) ? null : subProtocol,
            KeepAliveInterval = TimeSpan.FromSeconds(20),
        };

        using var ws = WebSocket.CreateFromStream(stream, opts);
        using var sendGate = new SemaphoreSlim(1, 1);
        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var utteranceBuf = new MemoryStream(32 * 1024);

        var turnGate = new object();
        CancellationTokenSource? activeTurnCts = null;
        Task activeTurnTask = Task.CompletedTask;
        int inputSampleRate = AudioMath.SpeechRate;
        bool heardSpeech = false;
        double silenceSec = 0;
        byte[]? latestFrameJpeg = null;
        DateTimeOffset latestFrameUtc = DateTimeOffset.MinValue;

        byte[]? GetFreshFrame()
        {
            lock (turnGate)
            {
                if (latestFrameJpeg is not null && DateTimeOffset.UtcNow - latestFrameUtc <= FrameFreshnessWindow)
                    return latestFrameJpeg;
                return null;
            }
        }

        bool IsTurnActive()
        {
            lock (turnGate) return activeTurnCts is not null && !activeTurnCts.IsCancellationRequested;
        }

        void CancelActiveTurn(bool notifyBargeIn)
        {
            CancellationTokenSource? toCancel;
            lock (turnGate)
            {
                toCancel = activeTurnCts;
                activeTurnCts = null;
            }
            if (toCancel is not null)
            {
                try { toCancel.Cancel(); } catch { }
            }
            if (notifyBargeIn)
            {
                try { onBargeIn?.Invoke(); } catch (Exception e) { Native.Log("intercom barge-in", e); }
            }
        }

        void LaunchTurn(bool explicitEndTurn)
        {
            if (utteranceBuf.Length == 0) return;
            var rawPcm = utteranceBuf.ToArray();
            utteranceBuf.SetLength(0);
            heardSpeech = false;
            silenceSec = 0;

            var pcm16k = DecodePcm16ToFloat16k(rawPcm, inputSampleRate);
            if (pcm16k.Length == 0 || (!explicitEndTurn && pcm16k.Length < MinSpeechSamples16k))
                return;

            CancelActiveTurn(notifyBargeIn: false);
            var turnCts = CancellationTokenSource.CreateLinkedTokenSource(sessionCts.Token);
            lock (turnGate) activeTurnCts = turnCts;
            var frame = GetFreshFrame();

            var task = Task.Run(() => ProcessTurnAsync(
                ws,
                sendGate,
                pcm16k,
                frame,
                transcribeAsync,
                askVisionBrainAsync,
                synthesizeAudioAsync,
                turnCts,
                () =>
                {
                    lock (turnGate)
                    {
                        if (ReferenceEquals(activeTurnCts, turnCts))
                            activeTurnCts = null;
                    }
                    try { turnCts.Dispose(); } catch { }
                }), CancellationToken.None);

            lock (turnGate) activeTurnTask = task;
        }

        void LaunchTextVisionTurn(string prompt)
        {
            var frame = GetFreshFrame();
            var text = string.IsNullOrWhiteSpace(prompt) ? "Describe what you see through my camera briefly." : prompt.Trim();
            CancelActiveTurn(notifyBargeIn: false);
            var turnCts = CancellationTokenSource.CreateLinkedTokenSource(sessionCts.Token);
            lock (turnGate) activeTurnCts = turnCts;

            var task = Task.Run(() => ProcessTextTurnAsync(
                ws,
                sendGate,
                text,
                frame,
                askVisionBrainAsync,
                synthesizeAudioAsync,
                turnCts,
                () =>
                {
                    lock (turnGate)
                    {
                        if (ReferenceEquals(activeTurnCts, turnCts))
                            activeTurnCts = null;
                    }
                    try { turnCts.Dispose(); } catch { }
                }), CancellationToken.None);

            lock (turnGate) activeTurnTask = task;
        }

        var recvBuf = new byte[16 * 1024];
        using var textBuf = new MemoryStream(1024);

        AppLog.Info("stark-intercom", "session connected");
        try
        {
            await SendJsonAsync(ws, sendGate, new { type = "ready", sampleRate = AudioMath.SpeechRate }, sessionCts.Token).ConfigureAwait(false);

            while (ws.State == WebSocketState.Open && !sessionCts.IsCancellationRequested)
            {
                var res = await ws.ReceiveAsync(recvBuf.AsMemory(), sessionCts.Token).ConfigureAwait(false);
                if (res.MessageType == WebSocketMessageType.Close)
                {
                    try
                    {
                        await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None).ConfigureAwait(false);
                    }
                    catch { }
                    break;
                }

                if (res.MessageType == WebSocketMessageType.Text)
                {
                    if (res.Count > 0)
                    {
                        var allow = MaxControlFrameBytes - (int)textBuf.Length;
                        if (allow > 0)
                            textBuf.Write(recvBuf, 0, Math.Min(res.Count, allow));
                    }
                    if (!res.EndOfMessage) continue;

                    var json = Encoding.UTF8.GetString(textBuf.GetBuffer(), 0, (int)textBuf.Length);
                    textBuf.SetLength(0);
                    await HandleControlMessageAsync(json).ConfigureAwait(false);
                    continue;
                }

                if (res.MessageType == WebSocketMessageType.Binary)
                {
                    if (res.Count <= 0 || IsTurnActive())
                        continue;

                    var remaining = MaxUtterancePcmBytes - (int)utteranceBuf.Length;
                    if (remaining > 0)
                    {
                        var take = Math.Min(res.Count, remaining);
                        var chunkSpan = recvBuf.AsSpan(0, take);
                        utteranceBuf.Write(chunkSpan);

                        var rms = ComputeInt16Rms(chunkSpan);
                        var chunkSec = (take / 2.0) / Math.Max(8000, inputSampleRate);
                        if (rms >= VadSpeechRms)
                        {
                            heardSpeech = true;
                            silenceSec = 0;
                        }
                        else if (heardSpeech)
                        {
                            silenceSec += chunkSec;
                        }
                    }

                    // Flush immediately on 30 s cap or after sustained post-speech silence.
                    if (utteranceBuf.Length >= MaxUtterancePcmBytes)
                    {
                        LaunchTurn(explicitEndTurn: true);
                    }
                    else if (heardSpeech && silenceSec >= VadSilenceEndSeconds)
                    {
                        LaunchTurn(explicitEndTurn: false);
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        catch (IOException) { }
        catch (Exception e)
        {
            Native.Log("stark-intercom loop", e);
        }
        finally
        {
            try { sessionCts.Cancel(); } catch { }
            CancelActiveTurn(notifyBargeIn: false);
            Task waitTask;
            lock (turnGate) waitTask = activeTurnTask;
            try { await waitTask.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false); } catch { }
            AppLog.Info("stark-intercom", "session closed");
        }

        async Task HandleControlMessageAsync(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return;
                if (!root.TryGetProperty("type", out var typeEl) || typeEl.ValueKind != JsonValueKind.String) return;

                switch ((typeEl.GetString() ?? "").Trim().ToLowerInvariant())
                {
                    case "end_turn":
                        LaunchTurn(explicitEndTurn: true);
                        break;

                    case "frame":
                        if (root.TryGetProperty("data", out var dataEl) && dataEl.ValueKind == JsonValueKind.String)
                        {
                            var b64 = dataEl.GetString() ?? "";
                            if (b64.Length > 0 && b64.Length <= (MaxFrameBytes * 4 / 3) + 16)
                            {
                                var bytes = Convert.FromBase64String(b64);
                                if (bytes.Length > 0 && bytes.Length <= MaxFrameBytes)
                                {
                                    lock (turnGate)
                                    {
                                        latestFrameJpeg = bytes;
                                        latestFrameUtc = DateTimeOffset.UtcNow;
                                    }
                                }
                            }
                        }
                        break;

                    case "snap_ask":
                    {
                        var prompt = root.TryGetProperty("text", out var txtEl) && txtEl.ValueKind == JsonValueKind.String
                            ? txtEl.GetString() ?? ""
                            : "";
                        LaunchTextVisionTurn(prompt);
                        break;
                    }

                    case "barge_in":
                        utteranceBuf.SetLength(0);
                        heardSpeech = false;
                        silenceSec = 0;
                        CancelActiveTurn(notifyBargeIn: true);
                        await SendJsonAsync(ws, sendGate, new { type = "barge_in_ack" }, sessionCts.Token).ConfigureAwait(false);
                        break;

                    case "config":
                        if (root.TryGetProperty("sampleRate", out var srEl)
                            && srEl.ValueKind == JsonValueKind.Number
                            && srEl.TryGetInt32(out var sr))
                        {
                            inputSampleRate = Math.Clamp(sr, 8000, 96000);
                        }
                        break;

                    case "ping":
                        await SendJsonAsync(ws, sendGate, new { type = "pong" }, sessionCts.Token).ConfigureAwait(false);
                        break;
                }
            }
            catch
            {
                // Ignore malformed client control frames cleanly.
            }
        }
    }

    private static async Task ProcessTurnAsync(
        WebSocket ws,
        SemaphoreSlim sendGate,
        float[] pcm16k,
        byte[]? frameJpeg,
        Func<float[], Task<string>> transcribeAsync,
        Func<string, byte[]?, CancellationToken, Task<string>> askVisionBrainAsync,
        Func<string, CancellationToken, Task<byte[]?>> synthesizeAudioAsync,
        CancellationTokenSource turnCts,
        Action onFinished)
    {
        var token = turnCts.Token;
        try
        {
            var transcript = (await transcribeAsync(pcm16k).ConfigureAwait(false) ?? "").Trim();
            token.ThrowIfCancellationRequested();
            if (transcript.Length == 0) return;

            await SendJsonAsync(ws, sendGate, new { type = "transcript", text = transcript }, token).ConfigureAwait(false);

            var reply = (await askVisionBrainAsync(transcript, frameJpeg, token).ConfigureAwait(false) ?? "").Trim();
            token.ThrowIfCancellationRequested();
            if (reply.Length == 0) return;

            await SendJsonAsync(ws, sendGate, new { type = "reply", text = reply }, token).ConfigureAwait(false);

            var audio = await synthesizeAudioAsync(reply, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (audio is { Length: > 0 })
            {
                var mime = DetectAudioMime(audio);
                await SendJsonAsync(ws, sendGate, new { type = "audio_start", mime }, token).ConfigureAwait(false);
                await SendBinaryMessageAsync(ws, sendGate, audio, token).ConfigureAwait(false);
                await SendJsonAsync(ws, sendGate, new { type = "audio_end" }, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (WebSocketException) { }
        catch (Exception e)
        {
            Native.Log("stark-intercom turn", e);
            try
            {
                await SendJsonAsync(ws, sendGate, new { type = "error", text = e.Message }, CancellationToken.None).ConfigureAwait(false);
            }
            catch { }
        }
        finally
        {
            onFinished();
        }
    }

    private static async Task ProcessTextTurnAsync(
        WebSocket ws,
        SemaphoreSlim sendGate,
        string text,
        byte[]? frameJpeg,
        Func<string, byte[]?, CancellationToken, Task<string>> askVisionBrainAsync,
        Func<string, CancellationToken, Task<byte[]?>> synthesizeAudioAsync,
        CancellationTokenSource turnCts,
        Action onFinished)
    {
        var token = turnCts.Token;
        try
        {
            var prompt = (text ?? "").Trim();
            if (prompt.Length == 0) return;

            await SendJsonAsync(ws, sendGate, new { type = "transcript", text = prompt }, token).ConfigureAwait(false);

            var reply = (await askVisionBrainAsync(prompt, frameJpeg, token).ConfigureAwait(false) ?? "").Trim();
            token.ThrowIfCancellationRequested();
            if (reply.Length == 0) return;

            await SendJsonAsync(ws, sendGate, new { type = "reply", text = reply }, token).ConfigureAwait(false);

            var audio = await synthesizeAudioAsync(reply, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (audio is { Length: > 0 })
            {
                var mime = DetectAudioMime(audio);
                await SendJsonAsync(ws, sendGate, new { type = "audio_start", mime }, token).ConfigureAwait(false);
                await SendBinaryMessageAsync(ws, sendGate, audio, token).ConfigureAwait(false);
                await SendJsonAsync(ws, sendGate, new { type = "audio_end" }, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (WebSocketException) { }
        catch (Exception e)
        {
            Native.Log("stark-intercom snap turn", e);
            try
            {
                await SendJsonAsync(ws, sendGate, new { type = "error", text = e.Message }, CancellationToken.None).ConfigureAwait(false);
            }
            catch { }
        }
        finally
        {
            onFinished();
        }
    }

    private static async Task SendJsonAsync(WebSocket ws, SemaphoreSlim sendGate, object payload, CancellationToken ct)
    {
        if (ws.State != WebSocketState.Open) return;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        await sendGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (ws.State == WebSocketState.Open)
                await ws.SendAsync(bytes.AsMemory(), WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
        }
        finally
        {
            sendGate.Release();
        }
    }

    private static async Task SendBinaryMessageAsync(WebSocket ws, SemaphoreSlim sendGate, byte[] payload, CancellationToken ct)
    {
        if (ws.State != WebSocketState.Open || payload.Length == 0) return;
        await sendGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            int offset = 0;
            while (offset < payload.Length && ws.State == WebSocketState.Open)
            {
                int count = Math.Min(BinarySendChunkBytes, payload.Length - offset);
                bool last = offset + count >= payload.Length;
                await ws.SendAsync(payload.AsMemory(offset, count), WebSocketMessageType.Binary, endOfMessage: last, ct).ConfigureAwait(false);
                offset += count;
            }
        }
        finally
        {
            sendGate.Release();
        }
    }

    private static string DetectAudioMime(byte[] audio) =>
        audio.Length >= 4
        && audio[0] == (byte)'R'
        && audio[1] == (byte)'I'
        && audio[2] == (byte)'F'
        && audio[3] == (byte)'F'
            ? "audio/wav"
            : "audio/mpeg";

    private static float[] DecodePcm16ToFloat16k(byte[] rawBytes, int inputSampleRate)
    {
        int sampleCount = rawBytes.Length / 2;
        if (sampleCount <= 0) return Array.Empty<float>();

        var shorts = MemoryMarshal.Cast<byte, short>(rawBytes.AsSpan(0, sampleCount * 2));
        var floats = new float[sampleCount];
        for (int i = 0; i < sampleCount; i++)
            floats[i] = shorts[i] / 32768f;

        if (inputSampleRate == AudioMath.SpeechRate)
            return floats;

        return AudioMath.Resample(floats.AsSpan(), inputSampleRate, AudioMath.SpeechRate);
    }

    private static float ComputeInt16Rms(ReadOnlySpan<byte> pcmBytes)
    {
        int samples = pcmBytes.Length / 2;
        if (samples <= 0) return 0f;
        var shorts = MemoryMarshal.Cast<byte, short>(pcmBytes[..(samples * 2)]);
        double sumSq = 0;
        for (int i = 0; i < shorts.Length; i++)
        {
            double v = shorts[i] / 32768.0;
            sumSq += v * v;
        }
        return (float)Math.Sqrt(sumSq / samples);
    }
}
