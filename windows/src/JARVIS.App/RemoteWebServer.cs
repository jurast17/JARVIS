using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Opt-in zero-admin LAN / Tailscale Remote Phone Companion server (Stark Mobile Web PWA).
/// Uses pure <see cref="TcpListener"/> (no HTTP.SYS URLACL / elevation needed),
/// one-time rotating 6-digit pairing PIN (5-min TTL) + DPAPI-persisted 32-byte auth token
/// via <c>X-Jarvis-Token</c> header only, buffered socket I/O with Slowloris timeouts,
/// Host/Origin DNS-rebinding defense, bounded IP rate limiting, Phone→PC Photo/File Drop,
/// and an authenticated WebSocket upgrade hook for <c>/ws/intercom</c>.
/// </summary>
internal sealed class RemoteWebServer : IDisposable
{
    private const string TokenSecretKey = "remote-web-token";
    private const int MaxHeaderBytes = 16 * 1024;
    private const int MaxJsonBodyBytes = 5 * 1024 * 1024;
    private const long MaxUploadBytes = 50L * 1024 * 1024;
    private const int MaxPinFails = 5;
    private const int MaxFailEntries = 256;
    private const int MaxWsTickets = 32;
    private static readonly TimeSpan PinTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ReadIdleTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan WsTicketTtl = TimeSpan.FromSeconds(30);
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif", ".heic", ".heif",
    };

    private readonly DpapiSecretStore secrets;
    private readonly Func<object> buildStatus;
    private readonly Action<string> onCommand;
    private readonly Func<float[], Task<string>> onVoicePcm16k;
    private readonly Action<bool> onConfirm;
    private readonly Action onStop;
    private readonly Action<string> onRunWorkflow;
    private readonly Func<byte[]?> captureScreenshotJpeg;

    private readonly object pinGate = new();
    private readonly object failGate = new();
    private readonly Dictionary<string, (int Fails, DateTimeOffset LockUntil, DateTimeOffset LastSeen)> failMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTimeOffset> wsTickets = new(StringComparer.Ordinal);

    private TcpListener? listener;
    private CancellationTokenSource? cts;
    private string authToken;
    private string pairingPin;
    private DateTimeOffset pinExpiresUtc;

    public bool Running => listener is not null;
    public int Port { get; private set; }
    public string? LanUrl { get; private set; }
    public string? TailscaleUrl { get; private set; }
    public string? LastError { get; private set; }

    /// <summary>Optional PC UI language provider ("en" or "uk"); defaults to <see cref="L.Lang"/>.</summary>
    public Func<string>? GetUiLanguage { get; set; }

    /// <summary>Optional quick-action handler for <c>POST /api/quick</c> (vol_down, vol_up, vol_mute, media_toggle, undo_last, subtitles_toggle, meeting_toggle).</summary>
    public Func<string, string?>? QuickActionHandler { get; set; }

    /// <summary>
    /// Optional authenticated WebSocket upgrade handler for <c>/ws/intercom</c>.
    /// Invoked after RFC 6455 <c>101 Switching Protocols</c> is written with <c>(networkStream, subProtocol, serverCt)</c>.
    /// </summary>
    public Func<Stream, string, CancellationToken, Task>? WebSocketUpgradeHandler { get; set; }

    /// <summary>Raised with the saved PC file path whenever a phone drops a photo or file via <c>POST /api/upload</c>.</summary>
    public event Action<string>? FileDropped;
    public event Action? StateChanged;

    public string PairingPin
    {
        get
        {
            lock (pinGate)
            {
                EnsurePinFreshLocked();
                return pairingPin;
            }
        }
    }

    public DateTimeOffset PairingPinExpiresUtc
    {
        get
        {
            lock (pinGate)
            {
                EnsurePinFreshLocked();
                return pinExpiresUtc;
            }
        }
    }

    /// <summary>One-click QR pairing URL encoding the current one-time PIN (<c>/?pair=&lt;pin&gt;</c>).</summary>
    public string? CurrentPairUrl
    {
        get
        {
            if (!Running) return null;
            var baseUrl = TailscaleUrl ?? LanUrl;
            if (string.IsNullOrWhiteSpace(baseUrl)) return null;
            return $"{baseUrl.TrimEnd('/')}/?pair={Uri.EscapeDataString(PairingPin)}";
        }
    }

    public RemoteWebServer(
        DpapiSecretStore secrets,
        Func<object> buildStatus,
        Action<string> onCommand,
        Func<float[], Task<string>> onVoicePcm16k,
        Action<bool> onConfirm,
        Action onStop,
        Action<string> onRunWorkflow,
        Func<byte[]?> captureScreenshotJpeg)
    {
        this.secrets = secrets;
        this.buildStatus = buildStatus;
        this.onCommand = onCommand;
        this.onVoicePcm16k = onVoicePcm16k;
        this.onConfirm = onConfirm;
        this.onStop = onStop;
        this.onRunWorkflow = onRunWorkflow;
        this.captureScreenshotJpeg = captureScreenshotJpeg;

        pairingPin = RemoteCompanionProtocol.GeneratePairingPin();
        pinExpiresUtc = DateTimeOffset.UtcNow.Add(PinTtl);

        authToken = secrets.Get(TokenSecretKey) ?? "";
        if (authToken.Length < 20)
        {
            authToken = RemoteCompanionProtocol.GenerateAuthToken();
            secrets.Set(TokenSecretKey, authToken);
        }
    }

    public string RegeneratePairingPin()
    {
        string fresh;
        lock (pinGate)
        {
            RotatePinLocked();
            fresh = pairingPin;
        }
        StateChanged?.Invoke();
        return fresh;
    }

    public void RegeneratePin() => _ = RegeneratePairingPin();

    public void RegenerateToken()
    {
        authToken = RemoteCompanionProtocol.GenerateAuthToken();
        secrets.Set(TokenSecretKey, authToken);
        wsTickets.Clear();
        lock (pinGate) RotatePinLocked();
        StateChanged?.Invoke();
    }

    /// <summary>
    /// Validates a one-time pairing PIN (enforcing 5-minute TTL) and immediately rotates to a fresh PIN on match.
    /// </summary>
    public bool TryConsumePairingPin(string? candidate)
    {
        bool matched = false;
        lock (pinGate)
        {
            if (DateTimeOffset.UtcNow >= pinExpiresUtc)
            {
                RotatePinLocked();
                return false;
            }
            if (RemoteCompanionProtocol.ConstantTimeEquals(candidate, pairingPin))
            {
                RotatePinLocked();
                matched = true;
            }
        }
        if (matched) StateChanged?.Invoke();
        return matched;
    }

    private void EnsurePinFreshLocked()
    {
        if (DateTimeOffset.UtcNow >= pinExpiresUtc)
            RotatePinLocked();
    }

    private void RotatePinLocked()
    {
        pairingPin = RemoteCompanionProtocol.GeneratePairingPin();
        pinExpiresUtc = DateTimeOffset.UtcNow.Add(PinTtl);
    }

    public void Start(int port)
    {
        Stop();
        port = Math.Clamp(port, 1024, 65535);
        try
        {
            listener = new TcpListener(IPAddress.Any, port);
            listener.Start();
            Port = port;
            LastError = null;
            var (ts, lan, _) = SystemDiagnosticsBridge.DetectNetworkAddresses();
            LanUrl = lan is not null ? $"http://{lan}:{port}" : $"http://localhost:{port}";
            TailscaleUrl = ts is not null ? $"http://{ts}:{port}" : null;

            lock (pinGate) RotatePinLocked();

            cts = new CancellationTokenSource();
            var token = cts.Token;
            _ = Task.Run(() => AcceptLoopAsync(listener, token), token);
            AppLog.Info("remote-web", $"started on port {port} (LAN={LanUrl})");
        }
        catch (Exception e)
        {
            LastError = e.Message;
            listener = null;
            Native.Log("remote-web start", e);
        }
        StateChanged?.Invoke();
    }

    public void Stop()
    {
        try { cts?.Cancel(); } catch { }
        try { listener?.Stop(); } catch { }
        cts?.Dispose();
        cts = null;
        listener = null;
        wsTickets.Clear();
        StateChanged?.Invoke();
    }

    private async Task AcceptLoopAsync(TcpListener srv, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var client = await srv.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch { }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                var remoteIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "unknown";
                using var stream = client.GetStream();

                // Buffered HTTP header read with idle timeout (prevents Slowloris & 1-byte syscall storms).
                var headerRead = await ReadHttpHeadersAsync(stream, ct).ConfigureAwait(false);
                if (headerRead is null)
                {
                    await WriteTextAsync(stream, 400, "Bad Request", "text/plain", "Bad Request", ct).ConfigureAwait(false);
                    return;
                }
                if (headerRead.Value.TooLarge)
                {
                    await WriteTextAsync(stream, 431, "Request Header Fields Too Large", "text/plain", "Headers too large", ct).ConfigureAwait(false);
                    return;
                }

                var head = RemoteCompanionProtocol.ParseHttpRequestHead(headerRead.Value.HeaderText);
                if (head is null)
                {
                    await WriteTextAsync(stream, 400, "Bad Request", "text/plain", "Bad Request", ct).ConfigureAwait(false);
                    return;
                }

                // DNS-rebinding & cross-origin defense: validate Host and optional Origin headers.
                if (!head.Headers.TryGetValue("Host", out var hostHeader) || !IsAllowedHostHeader(hostHeader))
                {
                    await WriteJsonAsync(stream, 403, "{\"ok\":false,\"error\":\"forbidden host\"}", ct).ConfigureAwait(false);
                    return;
                }
                if (head.Headers.TryGetValue("Origin", out var originHeader) && !IsAllowedOriginHeader(originHeader, hostHeader))
                {
                    await WriteJsonAsync(stream, 403, "{\"ok\":false,\"error\":\"forbidden origin\"}", ct).ConfigureAwait(false);
                    return;
                }

                // Authenticated WebSocket upgrade hook for /ws/intercom (Wave 2 StarkIntercom).
                if (head.Method == "GET" && head.Path == "/ws/intercom")
                {
                    await HandleWebSocketUpgradeAsync(stream, head, ct).ConfigureAwait(false);
                    return;
                }

                // Unauthenticated static PWA shell & assets.
                if (head.Method == "GET" && head.Path == "/manifest.json")
                {
                    await WriteTextAsync(stream, 200, "OK", "application/manifest+json; charset=utf-8", RemoteCompanionProtocol.BuildManifestJson(), ct).ConfigureAwait(false);
                    return;
                }
                if (head.Method == "GET" && head.Path == "/icon.svg")
                {
                    await WriteTextAsync(stream, 200, "OK", "image/svg+xml; charset=utf-8", RemoteCompanionProtocol.BuildIconSvg(), ct).ConfigureAwait(false);
                    return;
                }
                if (head.Method == "GET" && head.Path == "/")
                {
                    var lang = head.Query.TryGetValue("lang", out var qLang) && (qLang.Equals("uk", StringComparison.OrdinalIgnoreCase) || qLang.Equals("en", StringComparison.OrdinalIgnoreCase))
                        ? qLang.ToLowerInvariant()
                        : (GetUiLanguage?.Invoke() ?? L.Lang);
                    await WriteTextAsync(stream, 200, "OK", "text/html; charset=utf-8", RemoteCompanionProtocol.BuildMobileHtml(lang), ct).ConfigureAwait(false);
                    return;
                }

                long contentLen = 0;
                if (head.Headers.TryGetValue("Content-Length", out var clStr))
                {
                    if (!long.TryParse(clStr.Trim(), out contentLen) || contentLen < 0)
                    {
                        await WriteJsonAsync(stream, 400, "{\"ok\":false,\"error\":\"invalid content-length\"}", ct).ConfigureAwait(false);
                        return;
                    }
                }

                // Stream large Phone->PC uploads directly to disk after auth check (up to 50 MB).
                if (head.Method == "POST" && head.Path == "/api/upload")
                {
                    if (!IsAuthorizedRequest(head))
                    {
                        await WriteJsonAsync(stream, 401, "{\"ok\":false,\"error\":\"unauthorized\"}", ct).ConfigureAwait(false);
                        return;
                    }
                    if (contentLen <= 0)
                    {
                        await WriteJsonAsync(stream, 400, "{\"ok\":false,\"error\":\"empty upload\"}", ct).ConfigureAwait(false);
                        return;
                    }
                    if (contentLen > MaxUploadBytes)
                    {
                        await WriteJsonAsync(stream, 413, "{\"ok\":false,\"error\":\"file exceeds 50 MB limit\"}", ct).ConfigureAwait(false);
                        return;
                    }
                    await HandleFileUploadAsync(stream, head, contentLen, headerRead.Value.Leftover, ct).ConfigureAwait(false);
                    return;
                }

                if (contentLen > MaxJsonBodyBytes)
                {
                    await WriteJsonAsync(stream, 413, "{\"ok\":false,\"error\":\"payload too large\"}", ct).ConfigureAwait(false);
                    return;
                }

                var body = await ReadBodyExactAsync(stream, (int)contentLen, headerRead.Value.Leftover, ct).ConfigureAwait(false);
                if (body is null)
                {
                    await WriteJsonAsync(stream, 400, "{\"ok\":false,\"error\":\"truncated request body\"}", ct).ConfigureAwait(false);
                    return;
                }

                if (head.Method == "POST" && head.Path == "/api/pair")
                {
                    if (IsIpLockedOut(remoteIp))
                    {
                        await WriteJsonAsync(stream, 429, "{\"ok\":false,\"error\":\"Too many attempts. Wait 60s.\"}", ct).ConfigureAwait(false);
                        return;
                    }
                    var pin = ExtractJsonString(Encoding.UTF8.GetString(body), "pin");
                    if (TryConsumePairingPin(pin))
                    {
                        ClearPinFail(remoteIp);
                        await WriteJsonAsync(stream, 200, JsonSerializer.Serialize(new { ok = true, token = authToken }), ct).ConfigureAwait(false);
                    }
                    else
                    {
                        RecordPinFail(remoteIp);
                        await WriteJsonAsync(stream, 401, "{\"ok\":false,\"error\":\"Invalid or expired PIN\"}", ct).ConfigureAwait(false);
                    }
                    return;
                }

                // All other /api/* endpoints strictly require X-Jarvis-Token header (never URL query ?token=).
                if (!IsAuthorizedRequest(head))
                {
                    await WriteJsonAsync(stream, 401, "{\"ok\":false,\"error\":\"unauthorized\"}", ct).ConfigureAwait(false);
                    return;
                }

                switch (head.Method, head.Path)
                {
                    case ("GET", "/api/status"):
                        await WriteJsonAsync(stream, 200, JsonSerializer.Serialize(buildStatus()), ct).ConfigureAwait(false);
                        break;

                    case ("POST", "/api/command"):
                    {
                        var txt = ExtractJsonString(Encoding.UTF8.GetString(body), "text");
                        if (!string.IsNullOrWhiteSpace(txt)) onCommand(txt);
                        await WriteJsonAsync(stream, 200, "{\"ok\":true}", ct).ConfigureAwait(false);
                        break;
                    }

                    case ("POST", "/api/confirm"):
                    {
                        var yes = ExtractJsonBool(Encoding.UTF8.GetString(body), "yes");
                        onConfirm(yes);
                        await WriteJsonAsync(stream, 200, "{\"ok\":true}", ct).ConfigureAwait(false);
                        break;
                    }

                    case ("POST", "/api/stop"):
                        onStop();
                        await WriteJsonAsync(stream, 200, "{\"ok\":true}", ct).ConfigureAwait(false);
                        break;

                    case ("POST", "/api/workflow"):
                    {
                        var wf = ExtractJsonString(Encoding.UTF8.GetString(body), "name");
                        if (!string.IsNullOrWhiteSpace(wf)) onRunWorkflow(wf);
                        await WriteJsonAsync(stream, 200, "{\"ok\":true}", ct).ConfigureAwait(false);
                        break;
                    }

                    case ("POST", "/api/quick"):
                    {
                        var act = (ExtractJsonString(Encoding.UTF8.GetString(body), "action") ?? "").Trim().ToLowerInvariant();
                        var msg = HandleQuickAction(act);
                        await WriteJsonAsync(stream, 200, JsonSerializer.Serialize(new { ok = true, message = msg }), ct).ConfigureAwait(false);
                        break;
                    }

                    case ("POST", "/api/ws-ticket"):
                    {
                        if (WebSocketUpgradeHandler is null)
                        {
                            await WriteJsonAsync(stream, 503, "{\"ok\":false,\"error\":\"intercom unavailable\"}", ct).ConfigureAwait(false);
                            break;
                        }
                        var ticket = IssueWsTicket();
                        await WriteJsonAsync(stream, 200, JsonSerializer.Serialize(new { ok = true, ticket }), ct).ConfigureAwait(false);
                        break;
                    }

                    case ("POST", "/api/voice"):
                    {
                        if (!RemoteCompanionProtocol.TryDecodeWavPcm16k(body, out var pcm))
                        {
                            await WriteJsonAsync(stream, 400, "{\"ok\":false,\"error\":\"invalid wav audio\"}", ct).ConfigureAwait(false);
                            break;
                        }
                        var transcript = await onVoicePcm16k(pcm).ConfigureAwait(false);
                        await WriteJsonAsync(stream, 200, JsonSerializer.Serialize(new { ok = true, transcript }), ct).ConfigureAwait(false);
                        break;
                    }

                    case ("GET", "/api/screenshot"):
                    {
                        var jpeg = captureScreenshotJpeg();
                        if (jpeg is null || jpeg.Length == 0)
                        {
                            await WriteJsonAsync(stream, 403, "{\"ok\":false,\"error\":\"blocked or unavailable\"}", ct).ConfigureAwait(false);
                            break;
                        }
                        await WriteBytesAsync(stream, 200, "OK", "image/jpeg", jpeg, ct).ConfigureAwait(false);
                        break;
                    }

                    default:
                        await WriteJsonAsync(stream, 404, "{\"ok\":false,\"error\":\"not found\"}", ct).ConfigureAwait(false);
                        break;
                }
            }
            catch { }
        }
    }

    private string HandleQuickAction(string action)
    {
        if (QuickActionHandler is not null)
        {
            var handled = QuickActionHandler(action);
            if (!string.IsNullOrWhiteSpace(handled)) return handled;
        }
        switch (action)
        {
            case "vol_down": onCommand("volume down"); return "Volume down";
            case "vol_up": onCommand("volume up"); return "Volume up";
            case "vol_mute": onCommand("mute volume"); return "Mute toggled";
            case "media_toggle": onCommand("play pause media"); return "Play/Pause toggled";
            case "undo_last": return UndoBridge.Revert().Summary;
            case "subtitles_toggle": onCommand("toggle live subtitles"); return "Subtitles toggled";
            case "meeting_toggle": onCommand("toggle meeting notes"); return "Meeting toggled";
            default: return "Unknown quick action.";
        }
    }

    private async Task HandleFileUploadAsync(NetworkStream stream, HttpRequestHead head, long contentLen, byte[] leftover, CancellationToken ct)
    {
        var rawName = head.Headers.TryGetValue("X-Jarvis-Filename", out var fn) ? fn : "";
        try { if (rawName.Length > 0) rawName = Uri.UnescapeDataString(rawName); } catch { }
        var safeName = SanitizeDropFileName(rawName);

        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var dropDir = Path.Combine(downloads, "JARVIS Drop");
        Directory.CreateDirectory(dropDir);

        var finalPath = GetUniqueDropPath(dropDir, safeName);
        var tmpPath = finalPath + ".part";
        long written = 0;
        try
        {
            await using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                if (leftover.Length > 0)
                {
                    var take = (int)Math.Min(leftover.Length, contentLen);
                    await fs.WriteAsync(leftover.AsMemory(0, take), ct).ConfigureAwait(false);
                    written += take;
                }
                var buf = new byte[65536];
                while (written < contentLen)
                {
                    var want = (int)Math.Min(buf.Length, contentLen - written);
                    var n = await ReadChunkWithTimeoutAsync(stream, buf.AsMemory(0, want), ReadIdleTimeout, ct).ConfigureAwait(false);
                    if (n <= 0) break;
                    await fs.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    written += n;
                }
                await fs.FlushAsync(ct).ConfigureAwait(false);
            }

            if (written != contentLen)
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                await WriteJsonAsync(stream, 400, "{\"ok\":false,\"error\":\"incomplete upload\"}", ct).ConfigureAwait(false);
                return;
            }

            File.Move(tmpPath, finalPath, overwrite: false);
        }
        catch
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            await WriteJsonAsync(stream, 500, "{\"ok\":false,\"error\":\"upload failed\"}", ct).ConfigureAwait(false);
            return;
        }

        if (ImageExtensions.Contains(Path.GetExtension(finalPath)))
            PainterBridge.LastAttachedImagePath = finalPath;

        AppLog.Info("remote-web", $"file dropped: {finalPath} ({written} bytes)");
        try { FileDropped?.Invoke(finalPath); } catch (Exception e) { Native.Log("remote-web drop", e); }

        await WriteJsonAsync(stream, 200, JsonSerializer.Serialize(new
        {
            ok = true,
            fileName = Path.GetFileName(finalPath),
            path = finalPath,
            bytes = written,
        }), ct).ConfigureAwait(false);
    }

    private async Task HandleWebSocketUpgradeAsync(NetworkStream stream, HttpRequestHead head, CancellationToken ct)
    {
        var handler = WebSocketUpgradeHandler;
        if (handler is null)
        {
            await WriteJsonAsync(stream, 503, "{\"ok\":false,\"error\":\"intercom not enabled\"}", ct).ConfigureAwait(false);
            return;
        }

        if (!head.Headers.TryGetValue("Upgrade", out var upg) || !upg.Equals("websocket", StringComparison.OrdinalIgnoreCase)
            || !head.Headers.TryGetValue("Sec-WebSocket-Key", out var wsKey) || string.IsNullOrWhiteSpace(wsKey))
        {
            await WriteJsonAsync(stream, 400, "{\"ok\":false,\"error\":\"invalid websocket upgrade\"}", ct).ConfigureAwait(false);
            return;
        }

        bool authed = IsAuthorizedRequest(head);
        string chosenProtocol = "";
        if (head.Headers.TryGetValue("Sec-WebSocket-Protocol", out var protoHeader) && !string.IsNullOrWhiteSpace(protoHeader))
        {
            foreach (var rawProto in protoHeader.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var p = rawProto.Trim();
                if (p.Equals("jarvis-intercom", StringComparison.OrdinalIgnoreCase))
                    chosenProtocol = "jarvis-intercom";
                else if (!authed && p.StartsWith("jarvis-ticket.", StringComparison.Ordinal))
                    authed = TryConsumeWsTicket(p["jarvis-ticket.".Length..]);
            }
        }

        if (!authed)
        {
            await WriteJsonAsync(stream, 401, "{\"ok\":false,\"error\":\"unauthorized\"}", ct).ConfigureAwait(false);
            return;
        }

        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(wsKey.Trim() + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        var sb = new StringBuilder();
        sb.Append("HTTP/1.1 101 Switching Protocols\r\n");
        sb.Append("Upgrade: websocket\r\n");
        sb.Append("Connection: Upgrade\r\n");
        sb.Append("Sec-WebSocket-Accept: ").Append(accept).Append("\r\n");
        if (chosenProtocol.Length > 0)
            sb.Append("Sec-WebSocket-Protocol: ").Append(chosenProtocol).Append("\r\n");
        sb.Append("\r\n");

        var respBytes = Encoding.ASCII.GetBytes(sb.ToString());
        await WriteRawWithTimeoutAsync(stream, respBytes, ct).ConfigureAwait(false);
        await handler(stream, chosenProtocol, ct).ConfigureAwait(false);
    }

    private string IssueWsTicket()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var (k, exp) in wsTickets.ToArray())
        {
            if (exp <= now) wsTickets.TryRemove(k, out _);
        }
        while (wsTickets.Count >= MaxWsTickets)
        {
            var oldest = wsTickets.OrderBy(kv => kv.Value).FirstOrDefault().Key;
            if (oldest is null) break;
            wsTickets.TryRemove(oldest, out _);
        }
        var ticket = RemoteCompanionProtocol.GenerateAuthToken();
        wsTickets[ticket] = now.Add(WsTicketTtl);
        return ticket;
    }

    private bool TryConsumeWsTicket(string ticket)
    {
        if (string.IsNullOrWhiteSpace(ticket)) return false;
        if (!wsTickets.TryRemove(ticket, out var expires)) return false;
        return DateTimeOffset.UtcNow <= expires;
    }

    private bool IsAuthorizedRequest(HttpRequestHead head) =>
        head.Headers.TryGetValue("X-Jarvis-Token", out var ht)
        && RemoteCompanionProtocol.ConstantTimeEquals(ht, authToken);

    private bool IsIpLockedOut(string ip)
    {
        lock (failGate)
        {
            return failMap.TryGetValue(ip, out var st) && DateTimeOffset.UtcNow < st.LockUntil;
        }
    }

    private void ClearPinFail(string ip)
    {
        lock (failGate) failMap.Remove(ip);
    }

    private void RecordPinFail(string ip)
    {
        var now = DateTimeOffset.UtcNow;
        lock (failGate)
        {
            if (!failMap.ContainsKey(ip) && failMap.Count >= MaxFailEntries)
            {
                var stale = failMap.Where(kv => kv.Value.LockUntil < now && kv.Value.LastSeen < now.AddMinutes(-15)).Select(kv => kv.Key).ToList();
                foreach (var k in stale) failMap.Remove(k);
                while (failMap.Count >= MaxFailEntries)
                {
                    var oldestKey = failMap.OrderBy(kv => kv.Value.LastSeen).First().Key;
                    failMap.Remove(oldestKey);
                }
            }
            var cur = failMap.TryGetValue(ip, out var prev) ? prev.Fails + 1 : 1;
            var lockUntil = cur >= MaxPinFails ? now.AddSeconds(60) : DateTimeOffset.MinValue;
            failMap[ip] = (cur, lockUntil, now);
        }
    }

    private static string SanitizeDropFileName(string? raw)
    {
        var name = Path.GetFileName((raw ?? "").Trim().Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(name))
            return $"drop_{DateTime.Now:yyyyMMdd_HHmmss}.bin";

        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            if (ch < 0x20 || Array.IndexOf(invalid, ch) >= 0) continue;
            sb.Append(ch);
        }
        var clean = sb.ToString().Trim().Trim('.');
        if (clean.Length == 0 || clean is "." or "..")
            return $"drop_{DateTime.Now:yyyyMMdd_HHmmss}.bin";
        if (clean.Length > 120)
        {
            var ext = Path.GetExtension(clean);
            if (ext.Length > 12) ext = ext[..12];
            clean = clean[..Math.Max(1, 120 - ext.Length)] + ext;
        }
        return clean;
    }

    private static string GetUniqueDropPath(string dir, string safeName)
    {
        var candidate = Path.Combine(dir, safeName);
        if (!File.Exists(candidate)) return candidate;
        var stem = Path.GetFileNameWithoutExtension(safeName);
        var ext = Path.GetExtension(safeName);
        for (int i = 2; i < 1000; i++)
        {
            var next = Path.Combine(dir, $"{stem}_{i}{ext}");
            if (!File.Exists(next)) return next;
        }
        return Path.Combine(dir, $"{stem}_{Guid.NewGuid():N}{ext}");
    }

    private static bool IsAllowedHostHeader(string? hostHeader)
    {
        var host = ExtractHostOnly(hostHeader);
        return IsAllowedHost(host);
    }

    private static bool IsAllowedOriginHeader(string? originHeader, string hostHeader)
    {
        if (string.IsNullOrWhiteSpace(originHeader)) return true;
        if (!Uri.TryCreate(originHeader.Trim(), UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme is not ("http" or "https")) return false;
        if (!IsAllowedHost(uri.Host)) return false;

        var reqHost = ExtractHostOnly(hostHeader);
        if (uri.Host.Equals(reqHost, StringComparison.OrdinalIgnoreCase)) return true;
        return IsLoopbackHost(uri.Host) && IsLoopbackHost(reqHost);
    }

    private static string ExtractHostOnly(string? hostHeader)
    {
        var h = (hostHeader ?? "").Trim();
        if (h.Length == 0) return "";
        if (h.StartsWith('['))
        {
            var end = h.IndexOf(']');
            return end > 1 ? h[1..end] : "";
        }
        var colon = h.LastIndexOf(':');
        return colon > 0 ? h[..colon] : h;
    }

    private static bool IsLoopbackHost(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || host == "127.0.0.1"
        || host == "::1";

    private static bool IsAllowedHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        if (IsLoopbackHost(host)) return true;
        if (host.EndsWith(".ts.net", StringComparison.OrdinalIgnoreCase)) return true;
        var machine = Environment.MachineName;
        if (!string.IsNullOrWhiteSpace(machine)
            && (host.Equals(machine, StringComparison.OrdinalIgnoreCase)
                || host.Equals(machine + ".local", StringComparison.OrdinalIgnoreCase)))
            return true;

        if (IPAddress.TryParse(host, out var ip))
            return IsPrivateLanOrTailscaleIp(ip);
        return false;
    }

    private static bool IsPrivateLanOrTailscaleIp(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        var b = ip.GetAddressBytes();
        if (b.Length == 4)
        {
            if (b[0] == 10 || b[0] == 127) return true;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
            if (b[0] == 192 && b[1] == 168) return true;
            if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return true; // Tailscale CGNAT 100.64.0.0/10
            if (b[0] == 169 && b[1] == 254) return true;
            return false;
        }
        if (b.Length == 16)
        {
            if ((b[0] & 0xFE) == 0xFC) return true; // ULA fc00::/7
            if (b[0] == 0xFE && (b[1] & 0xC0) == 0x80) return true; // link-local fe80::/10
        }
        return false;
    }

    private static async Task<(string HeaderText, byte[] Leftover, bool TooLarge)?> ReadHttpHeadersAsync(NetworkStream stream, CancellationToken ct)
    {
        using var ms = new MemoryStream(1024);
        var buf = new byte[4096];
        while (ms.Length <= MaxHeaderBytes)
        {
            var n = await ReadChunkWithTimeoutAsync(stream, buf, ReadIdleTimeout, ct).ConfigureAwait(false);
            if (n <= 0) return null;
            ms.Write(buf, 0, n);

            var data = ms.GetBuffer();
            var len = (int)ms.Length;
            var sep = FindHeaderTerminator(data, len, out var sepLen);
            if (sep >= 0)
            {
                if (sep > MaxHeaderBytes) return ("", Array.Empty<byte>(), true);
                var headerText = Encoding.ASCII.GetString(data, 0, sep);
                var bodyStart = sep + sepLen;
                var leftoverLen = len - bodyStart;
                var leftover = leftoverLen > 0 ? data.AsSpan(bodyStart, leftoverLen).ToArray() : Array.Empty<byte>();
                return (headerText, leftover, false);
            }
            if (len > MaxHeaderBytes) return ("", Array.Empty<byte>(), true);
        }
        return ("", Array.Empty<byte>(), true);
    }

    private static int FindHeaderTerminator(byte[] buf, int len, out int sepLen)
    {
        for (int i = 0; i < len - 1; i++)
        {
            if (buf[i] == '\r' && i + 3 < len && buf[i + 1] == '\n' && buf[i + 2] == '\r' && buf[i + 3] == '\n')
            {
                sepLen = 4;
                return i;
            }
            if (buf[i] == '\n' && buf[i + 1] == '\n')
            {
                sepLen = 2;
                return i;
            }
        }
        sepLen = 0;
        return -1;
    }

    private static async Task<byte[]?> ReadBodyExactAsync(NetworkStream stream, int contentLen, byte[] leftover, CancellationToken ct)
    {
        if (contentLen <= 0) return Array.Empty<byte>();
        var body = new byte[contentLen];
        int readTotal = 0;
        if (leftover.Length > 0)
        {
            var take = Math.Min(leftover.Length, contentLen);
            Buffer.BlockCopy(leftover, 0, body, 0, take);
            readTotal = take;
        }
        while (readTotal < contentLen)
        {
            var r = await ReadChunkWithTimeoutAsync(stream, body.AsMemory(readTotal, contentLen - readTotal), ReadIdleTimeout, ct).ConfigureAwait(false);
            if (r <= 0) return null; // Reject truncated bodies.
            readTotal += r;
        }
        return body;
    }

    private static async Task<int> ReadChunkWithTimeoutAsync(NetworkStream stream, Memory<byte> buffer, TimeSpan timeout, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeout);
        return await stream.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
    }

    private static async Task WriteRawWithTimeoutAsync(NetworkStream stream, ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(WriteTimeout);
        await stream.WriteAsync(data, linked.Token).ConfigureAwait(false);
        await stream.FlushAsync(linked.Token).ConfigureAwait(false);
    }

    private static string? ExtractJsonString(string json, string key)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty(key, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;
        }
        catch { return null; }
    }

    private static bool ExtractJsonBool(string json, string key)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty(key, out var el) && el.ValueKind == JsonValueKind.True;
        }
        catch { return false; }
    }

    private static Task WriteJsonAsync(NetworkStream s, int code, string json, CancellationToken ct) =>
        WriteTextAsync(s, code, code == 200 ? "OK" : "Error", "application/json; charset=utf-8", json, ct);

    private static Task WriteTextAsync(NetworkStream s, int code, string reason, string contentType, string body, CancellationToken ct) =>
        WriteBytesAsync(s, code, reason, contentType, Encoding.UTF8.GetBytes(body), ct);

    private static async Task WriteBytesAsync(NetworkStream s, int code, string reason, string contentType, byte[] payload, CancellationToken ct)
    {
        var head = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {code} {reason}\r\nContent-Type: {contentType}\r\nContent-Length: {payload.Length}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(WriteTimeout);
        await s.WriteAsync(head, linked.Token).ConfigureAwait(false);
        await s.WriteAsync(payload, linked.Token).ConfigureAwait(false);
        await s.FlushAsync(linked.Token).ConfigureAwait(false);
    }

    public void Dispose() => Stop();
}
