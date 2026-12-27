using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Opt-in zero-admin LAN / Tailscale Remote Phone Companion server (Stark Mobile Web PWA).
/// Uses pure <see cref="TcpListener"/> (no HTTP.SYS URLACL / elevation needed),
/// CSPRNG 6-digit pairing PIN + DPAPI-persisted 32-byte auth token with constant-time compare,
/// rate-limited pairing, and password-app screenshot blocking.
/// </summary>
internal sealed class RemoteWebServer : IDisposable
{
    private const string TokenSecretKey = "remote-web-token";
    private const int MaxBodyBytes = 5 * 1024 * 1024;
    private const int MaxPinFails = 5;

    private readonly DpapiSecretStore secrets;
    private readonly Func<object> buildStatus;
    private readonly Action<string> onCommand;
    private readonly Func<float[], Task<string>> onVoicePcm16k;
    private readonly Action<bool> onConfirm;
    private readonly Action onStop;
    private readonly Action<string> onRunWorkflow;
    private readonly Func<byte[]?> captureScreenshotJpeg;
    private readonly ConcurrentDictionary<string, (int Fails, DateTimeOffset LockUntil)> failMap = new();

    private TcpListener? listener;
    private CancellationTokenSource? cts;
    private string authToken;

    public bool Running => listener is not null;
    public int Port { get; private set; }
    public string PairingPin { get; private set; } = RemoteCompanionProtocol.GeneratePairingPin();
    public string? LanUrl { get; private set; }
    public string? TailscaleUrl { get; private set; }
    public string? LastError { get; private set; }
    public event Action? StateChanged;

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

        authToken = secrets.Get(TokenSecretKey) ?? "";
        if (authToken.Length < 20)
        {
            authToken = RemoteCompanionProtocol.GenerateAuthToken();
            secrets.Set(TokenSecretKey, authToken);
        }
    }

    public void RegeneratePin()
    {
        PairingPin = RemoteCompanionProtocol.GeneratePairingPin();
        StateChanged?.Invoke();
    }

    public void RegenerateToken()
    {
        authToken = RemoteCompanionProtocol.GenerateAuthToken();
        secrets.Set(TokenSecretKey, authToken);
        PairingPin = RemoteCompanionProtocol.GeneratePairingPin();
        StateChanged?.Invoke();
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
                client.ReceiveTimeout = 10_000;
                client.SendTimeout = 10_000;
                var remoteIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "unknown";
                using var stream = client.GetStream();

                // Read HTTP headers up to \r\n\r\n (cap 16 KB).
                var headerBuf = new MemoryStream();
                var single = new byte[1];
                int state = 0;
                while (headerBuf.Length < 16_384)
                {
                    var n = await stream.ReadAsync(single.AsMemory(0, 1), ct).ConfigureAwait(false);
                    if (n == 0) return;
                    var b = single[0];
                    headerBuf.WriteByte(b);
                    state = (state, b) switch
                    {
                        (0, (byte)'\r') => 1,
                        (1, (byte)'\n') => 2,
                        (2, (byte)'\r') => 3,
                        (3, (byte)'\n') => 4,
                        (_, (byte)'\n') when state == 2 => 4,
                        _ => 0,
                    };
                    if (state == 4) break;
                }

                var head = RemoteCompanionProtocol.ParseHttpRequestHead(Encoding.ASCII.GetString(headerBuf.ToArray()));
                if (head is null) { await WriteTextAsync(stream, 400, "Bad Request", "text/plain", "Bad Request", ct); return; }

                int contentLen = 0;
                if (head.Headers.TryGetValue("Content-Length", out var clStr))
                    int.TryParse(clStr, out contentLen);
                if (contentLen < 0 || contentLen > MaxBodyBytes)
                {
                    await WriteJsonAsync(stream, 413, "{\"ok\":false,\"error\":\"payload too large\"}", ct);
                    return;
                }

                var body = contentLen > 0 ? new byte[contentLen] : Array.Empty<byte>();
                int readTotal = 0;
                while (readTotal < contentLen)
                {
                    var r = await stream.ReadAsync(body.AsMemory(readTotal, contentLen - readTotal), ct).ConfigureAwait(false);
                    if (r == 0) break;
                    readTotal += r;
                }

                if (head.Method == "GET" && head.Path == "/")
                {
                    await WriteTextAsync(stream, 200, "OK", "text/html; charset=utf-8", RemoteCompanionProtocol.BuildMobileHtml(), ct);
                    return;
                }

                if (head.Method == "POST" && head.Path == "/api/pair")
                {
                    if (failMap.TryGetValue(remoteIp, out var st) && DateTimeOffset.UtcNow < st.LockUntil)
                    {
                        await WriteJsonAsync(stream, 429, "{\"ok\":false,\"error\":\"Too many attempts. Wait 60s.\"}", ct);
                        return;
                    }
                    var pin = ExtractJsonString(Encoding.UTF8.GetString(body), "pin");
                    if (RemoteCompanionProtocol.ConstantTimeEquals(pin, PairingPin))
                    {
                        failMap.TryRemove(remoteIp, out _);
                        await WriteJsonAsync(stream, 200, JsonSerializer.Serialize(new { ok = true, token = authToken }), ct);
                    }
                    else
                    {
                        var cur = failMap.TryGetValue(remoteIp, out var prev) ? prev.Fails + 1 : 1;
                        var lockUntil = cur >= MaxPinFails ? DateTimeOffset.UtcNow.AddSeconds(60) : DateTimeOffset.MinValue;
                        failMap[remoteIp] = (cur, lockUntil);
                        await WriteJsonAsync(stream, 401, "{\"ok\":false,\"error\":\"Invalid PIN\"}", ct);
                    }
                    return;
                }

                // All other /api/* endpoints require valid DPAPI auth token.
                var provided = head.Headers.TryGetValue("X-Jarvis-Token", out var ht) ? ht
                    : (head.Query.TryGetValue("token", out var qt) ? qt : null);
                if (!RemoteCompanionProtocol.ConstantTimeEquals(provided, authToken))
                {
                    await WriteJsonAsync(stream, 401, "{\"ok\":false,\"error\":\"unauthorized\"}", ct);
                    return;
                }

                switch (head.Method, head.Path)
                {
                    case ("GET", "/api/status"):
                        await WriteJsonAsync(stream, 200, JsonSerializer.Serialize(buildStatus()), ct);
                        break;

                    case ("POST", "/api/command"):
                    {
                        var txt = ExtractJsonString(Encoding.UTF8.GetString(body), "text");
                        if (!string.IsNullOrWhiteSpace(txt)) onCommand(txt);
                        await WriteJsonAsync(stream, 200, "{\"ok\":true}", ct);
                        break;
                    }

                    case ("POST", "/api/confirm"):
                    {
                        var yes = ExtractJsonBool(Encoding.UTF8.GetString(body), "yes");
                        onConfirm(yes);
                        await WriteJsonAsync(stream, 200, "{\"ok\":true}", ct);
                        break;
                    }

                    case ("POST", "/api/stop"):
                        onStop();
                        await WriteJsonAsync(stream, 200, "{\"ok\":true}", ct);
                        break;

                    case ("POST", "/api/workflow"):
                    {
                        var wf = ExtractJsonString(Encoding.UTF8.GetString(body), "name");
                        if (!string.IsNullOrWhiteSpace(wf)) onRunWorkflow(wf);
                        await WriteJsonAsync(stream, 200, "{\"ok\":true}", ct);
                        break;
                    }

                    case ("POST", "/api/voice"):
                    {
                        if (!RemoteCompanionProtocol.TryDecodeWavPcm16k(body, out var pcm))
                        {
                            await WriteJsonAsync(stream, 400, "{\"ok\":false,\"error\":\"invalid wav audio\"}", ct);
                            break;
                        }
                        var transcript = await onVoicePcm16k(pcm).ConfigureAwait(false);
                        await WriteJsonAsync(stream, 200, JsonSerializer.Serialize(new { ok = true, transcript }), ct);
                        break;
                    }

                    case ("GET", "/api/screenshot"):
                    {
                        var jpeg = captureScreenshotJpeg();
                        if (jpeg is null || jpeg.Length == 0)
                        {
                            await WriteJsonAsync(stream, 403, "{\"ok\":false,\"error\":\"blocked or unavailable\"}", ct);
                            break;
                        }
                        await WriteBytesAsync(stream, 200, "OK", "image/jpeg", jpeg, ct);
                        break;
                    }

                    default:
                        await WriteJsonAsync(stream, 404, "{\"ok\":false,\"error\":\"not found\"}", ct);
                        break;
                }
            }
            catch { }
        }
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
            $"HTTP/1.1 {code} {reason}\r\nContent-Type: {contentType}\r\nContent-Length: {payload.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
        await s.WriteAsync(head, ct).ConfigureAwait(false);
        await s.WriteAsync(payload, ct).ConfigureAwait(false);
        await s.FlushAsync(ct).ConfigureAwait(false);
    }

    public void Dispose() => Stop();
}
