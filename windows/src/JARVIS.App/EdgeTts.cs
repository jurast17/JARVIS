using System.Buffers.Binary;
using System.IO;
using System.Net.WebSockets;
using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace JARVIS.App;

/// <summary>
/// Pure C# Microsoft Edge Neural TTS v2 client (zero API keys, zero downloads, returns in-memory MP3 bytes).
/// Implements the v2 <c>Sec-MS-GEC</c> CS64+SHA256 token and automatic clock-skew correction.
/// </summary>
internal static class EdgeTts
{
    public sealed record VoiceOption(string Id, string Label);

    public static readonly IReadOnlyList<VoiceOption> Voices = new[]
    {
        new VoiceOption("en-GB-RyanNeural", "Ryan (EN-UK · JARVIS)"),
        new VoiceOption("en-US-AndrewMultilingualNeural", "Andrew (EN-US · Warm)"),
        new VoiceOption("en-US-AriaNeural", "Aria (EN-US · Clear)"),
        new VoiceOption("en-GB-SoniaNeural", "Sonia (EN-UK · Crisp)"),
        new VoiceOption("uk-UA-OstapNeural", "Ostap (UK · JARVIS UA)"),
        new VoiceOption("uk-UA-PolinaNeural", "Polina (UK · Clear)"),
    };

    public const string DefaultVoice = "en-GB-RyanNeural";
    public const string DefaultUkrainianVoice = "uk-UA-OstapNeural";

    public static bool HasCyrillic(string text)
    {
        foreach (var ch in text)
            if (ch is >= '\u0400' and <= '\u04FF') return true;
        return false;
    }

    private static string VoiceLang(string voice)
    {
        var parts = voice.Split('-');
        return parts.Length >= 2 ? $"{parts[0]}-{parts[1]}" : "en-US";
    }

    private const string TrustedClientToken = "6A5AA1D4EAFF4E9FB37E23D68491D6F4";
    private const string ChromiumFullVersion = "143.0.3650.75";
    private const string SecMsGecVersion = "2-" + ChromiumFullVersion;
    private const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Safari/537.36 Edg/143.0.0.0";
    private const string Origin = "chrome-extension://jdiccldimpdaibmpdkjnbmckianbfold";
    private const double WinEpoch = 11644473600.0;

    private static double clockSkewSeconds;

    // ---- Edge TTS v2 DRM token (CS64 + adjusted SHA-256) --------------------------------------------------------

    private static readonly uint[] ShaInit =
    {
        0x6A09E667, 0xBB67AE85, 0x3C6EF372, 0xA54FF53A,
        0x510E527F, 0x9B05688C, 0x1F83D9AB, 0x5BE0CD19,
    };

    private static readonly uint[] ShaState0 =
    {
        0xFD9FBEA2, 0x91243CE7, 0xBE499094, 0xCD2E1E0A,
        0x6C006F49, 0x04BD35AB, 0xFEB0A7E4, 0x03EFFBD2,
    };

    private static readonly uint[] ShaSched =
    {
        0xEB24BF9E, 0x1558691F, 0xA0C09EE2, 0x0CFA32BA, 0xA622EE8C, 0xD1DD9491, 0xC0DD25A0,
        0xF9E70AB6, 0xF0C31573, 0x7058CE4E, 0x7188E606, 0x00E5AB33, 0xD258B060, 0x72766564,
    };

    private static readonly uint[] ShaK =
    {
        0x428A2F98, 0x71374491, 0xB5C0FBCF, 0xE9B5DBA5, 0x3956C25B, 0x59F111F1, 0x923F82A4, 0xAB1C5ED5,
        0xD807AA98, 0x12835B01, 0x243185BE, 0x550C7DC3, 0x72BE5D74, 0x80DEB1FE, 0x9BDC06A7, 0xC19BF174,
        0xE49B69C1, 0xEFBE4786, 0x0FC19DC6, 0x240CA1CC, 0x2DE92C6F, 0x4A7484AA, 0x5CB0A9DC, 0x76F988DA,
        0x983E5152, 0xA831C66D, 0xB00327C8, 0xBF597FC7, 0xC6E00BF3, 0xD5A79147, 0x06CA6351, 0x14292967,
        0x27B70A85, 0x2E1B2138, 0x4D2C6DFC, 0x53380D13, 0x650A7354, 0x766A0ABB, 0x81C2C92E, 0x92722C85,
        0xA2BFE8A1, 0xA81A664B, 0xC24B8B70, 0xC76C51A3, 0xD192E819, 0xD6990624, 0xF40E3585, 0x106AA070,
        0x19A4C116, 0x1E376C08, 0x2748774C, 0x34B0BCB5, 0x391C0CB3, 0x4ED8AA4A, 0x5B9CCA4F, 0x682E6FF3,
        0x748F82EE, 0x78A5636F, 0x84C87814, 0x8CC70208, 0x90BEFFFA, 0xA4506CEB, 0xBEF9A3F7, 0xC67178F2,
    };

    private const uint ShaAdj = 0xC9DC06A7;
    private const uint Sigma0Adj = 0x059C0B80;
    private const uint Sigma1Adj = 0x000B92C0;

    private static readonly uint[] Cs64Coeff =
    {
        0xE82E91B1, 0x44DE24C6, 0x3BEB65BC, 0xC89C5933, 0x8D1EC211, 0x314EF5D5, 0xE92491B1,
        0xF0A5B9D5, 0x06064CF3, 0xDA79FA60, 0xBED20560, 0x89F9C9F8, 0x35FA38C6, 0xCB49E3C6,
    };
    private static readonly uint[] Cs64Offsets =
    {
        0xB32700D0, 0x88DFF51D, 0x29514038, 0xB328CBDF, 0xD405B4D5, 0x26E55F3C, 0x607801C6,
        0x82B2C1FB, 0xFA51A3DA, 0x207CC464, 0x3C3C74F3, 0xD2D14B61, 0xBB04A2C1, 0xC5626167,
    };

    private const uint Cs64Factor = 0x82893933;
    private const uint Cs64Adj0 = 0xF2F90B1A;
    private const uint Cs64Adj1 = 0x0B1A0000;

    private static uint Rol16(uint v) => (v << 16) | (v >> 16);
    private static uint Rotr(uint v, int n) => (v >> n) | (v << (32 - n));
    private static uint Sigma0(uint v) => Rotr(v, 7) ^ Rotr(v, 18) ^ (v >> 3);
    private static uint Sigma1(uint v) => Rotr(v, 17) ^ Rotr(v, 19) ^ (v >> 10);

    private static void Expand(uint[] w, int start)
    {
        for (int i = start; i < 64; i++)
            w[i] = unchecked(Sigma1(w[i - 2]) + w[i - 7] + Sigma0(w[i - 15]) + w[i - 16]);
    }

    private static uint[] Rounds(uint[] state, uint[] w, int start)
    {
        uint a = state[0], b = state[1], c = state[2], d = state[3];
        uint e = state[4], f = state[5], g = state[6], h = state[7];
        for (int i = start; i < 64; i++)
        {
            uint k = (start == 14 && i == 14) ? ShaAdj : ShaK[i];
            uint s1 = Rotr(e, 6) ^ Rotr(e, 11) ^ Rotr(e, 25);
            uint ch = (e & f) ^ (~e & g);
            uint t1 = unchecked(h + s1 + ch + k + w[i]);
            uint s0 = Rotr(a, 2) ^ Rotr(a, 13) ^ Rotr(a, 22);
            uint maj = (a & b) ^ (a & c) ^ (b & c);
            uint t2 = unchecked(s0 + maj);
            h = g; g = f; f = e; e = unchecked(d + t1);
            d = c; c = b; b = a; a = unchecked(t1 + t2);
        }
        return new[] { a, b, c, d, e, f, g, h };
    }

    private static byte[] Sha256Digest(byte[] data)
    {
        var wInit = new uint[64];
        wInit[14] = ((uint)data[0] << 16) | ((uint)data[1] << 8) | data[2];
        wInit[15] = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(3, 4));
        for (int i = 16; i < 30; i++)
        {
            uint v = ShaSched[i - 16];
            if (i - 2 >= 14) v = unchecked(v + (i == 16 ? (Sigma1(wInit[i - 2]) ^ Sigma1Adj) : Sigma1(wInit[i - 2])));
            if (i - 7 >= 14) v = unchecked(v + wInit[i - 7]);
            if (i - 15 >= 14) v = unchecked(v + (i == 29 ? (Sigma0(wInit[i - 15]) ^ Sigma0Adj) : Sigma0(wInit[i - 15])));
            wInit[i] = v;
        }
        wInit[30] = unchecked(Sigma1(wInit[28]) + wInit[23] + Sigma0(wInit[15]) + wInit[14] + ShaAdj - ShaK[14]);
        Expand(wInit, 31);
        var wk0 = Rounds(ShaState0, wInit, 14);
        var state = new uint[8];
        for (int i = 0; i < 8; i++) state[i] = unchecked(ShaInit[i] + wk0[i]);

        int tailLen = data.Length - 7;
        int bitLen = (57 + data.Length) * 8;
        int padZeros = (55 - (57 + data.Length)) % 64;
        if (padZeros < 0) padZeros += 64;
        var padded = new byte[tailLen + 1 + padZeros + 8];
        Buffer.BlockCopy(data, 7, padded, 0, tailLen);
        padded[tailLen] = 0x80;
        BinaryPrimitives.WriteUInt64BigEndian(padded.AsSpan(padded.Length - 8, 8), (ulong)bitLen);

        var w = new uint[64];
        for (int off = 0; off < padded.Length; off += 64)
        {
            for (int i = 0; i < 16; i++) w[i] = BinaryPrimitives.ReadUInt32BigEndian(padded.AsSpan(off + i * 4, 4));
            Expand(w, 16);
            var wk = Rounds(state, w, 0);
            for (int i = 0; i < 8; i++) state[i] = unchecked(state[i] + wk[i]);
        }

        var digest = new byte[32];
        for (int i = 0; i < 8; i++) BinaryPrimitives.WriteUInt32BigEndian(digest.AsSpan(i * 4, 4), state[i]);
        return digest;
    }

    private static (uint Lo, uint Hi) Cs64Digest(byte[] data, byte[] digest)
    {
        uint keyA = BinaryPrimitives.ReadUInt32LittleEndian(digest.AsSpan(0, 4)) | 1u;
        uint keyB = BinaryPrimitives.ReadUInt32LittleEndian(digest.AsSpan(4, 4)) | 1u;
        uint f0 = unchecked(keyA * Cs64Factor);
        uint f1 = unchecked(keyB * Cs64Factor);

        var terms = new List<uint>(Cs64Coeff.Length + 16);
        var offsets = new List<uint>(Cs64Offsets.Length + 16);
        for (int i = 0; i < Cs64Coeff.Length; i++)
        {
            terms.Add(unchecked(Cs64Coeff[i] * ((i & 1) == 0 ? f0 : f1)));
            offsets.Add(Cs64Offsets[i]);
        }

        var prefixed = new byte[1 + data.Length];
        Buffer.BlockCopy(data, 0, prefixed, 1, data.Length);
        int padLen = prefixed.Length + ((4 - prefixed.Length % 4) % 4);
        int wordCount = padLen / 4;
        if ((wordCount & 1) == 1) wordCount++;
        var padded = new byte[wordCount * 4];
        Buffer.BlockCopy(prefixed, 0, padded, 0, prefixed.Length);

        for (int i = 0; i < wordCount; i++)
        {
            uint word = BinaryPrimitives.ReadUInt32LittleEndian(padded.AsSpan(i * 4, 4));
            bool even = (i & 1) == 0;
            uint term = unchecked(word * (even ? keyA : keyB));
            uint off = unchecked(Rol16(word) * (even ? 0xEF0569FBu : 0xC31713DBu));
            if (i == 0)
            {
                term = unchecked(term + Cs64Adj0 * f0);
                off = unchecked(off + Cs64Adj1);
            }
            terms.Add(term);
            offsets.Add(off);
        }

        uint swapAcc = 0, swapLast = 0, state = 0, acc = 0;
        for (int i = 0; i < terms.Count; i += 2)
        {
            uint x = terms[i], y = terms[i + 1];
            uint t = unchecked(Rol16(offsets[i] + x));
            uint q = unchecked(t * 0x76F50F34u);
            swapAcc = unchecked(swapAcc + Rol16(q) * 0xC3EFEA97u + q);

            t = unchecked(Rol16(offsets[i + 1] + y));
            q = unchecked(t * 0x1881CE3Cu);
            swapLast = unchecked(Rol16(q) * 0x35BD1EC9u + q);
            swapAcc = unchecked(swapAcc + swapLast);

            state = unchecked(state * keyA + x);
            state = unchecked(Rol16(state) * 0xCF98B111u);
            state = unchecked(Rol16(state) * 0x87085B9Fu);
            state = unchecked(Rol16(state) * 0x12CEB96Du);
            state = unchecked(Rol16(state) * 0x257E1D83u);
            acc = unchecked(acc + state);

            t = unchecked(state * keyB + y);
            t = unchecked(Rol16(t) * 0xA27416F5u);
            t = unchecked(Rol16(t) * 0xD38396FFu);
            state = unchecked(Rol16(unchecked(Rol16(t) * 0x7C932B89u)) * 0xBFA49F69u);
            acc = unchecked(acc + state);
        }
        return (swapLast ^ state, swapAcc ^ acc);
    }

    public static string GenerateSecMsGecV2(double? unixTimestamp = null)
    {
        double ticks = (unixTimestamp ?? (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0 + clockSkewSeconds)) + WinEpoch;
        ticks -= ticks % 300.0;
        ticks *= 1e7;
        var str = $"{ticks:0}{TrustedClientToken}";
        var bytes = Encoding.ASCII.GetBytes(str);
        var sha = Sha256Digest(bytes);
        var (lo, hi) = Cs64Digest(bytes, sha);
        var cs = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(cs.AsSpan(0, 4), lo);
        BinaryPrimitives.WriteUInt32LittleEndian(cs.AsSpan(4, 4), hi);
        return $"{Convert.ToHexString(cs)}-{Convert.ToHexString(sha)}";
    }

    // ---- WebSocket synthesis ------------------------------------------------------------------------------------

    private static readonly SemaphoreSlim StreamLock = new(1, 1);
    private static ClientWebSocket? warmSocket;
    private static long warmLastUsedTick;
    private const long WarmIdleTimeoutMs = 22_000;

    /// <summary>
    /// Speculatively opens and pre-configures the warm Edge TTS WebSocket (e.g. during <c>Phase.Thinking</c>)
    /// so <see cref="SynthesizeStreamAsync"/> hits a hot socket with 0 ms TLS/WS handshake latency.
    /// Non-blocking if a synthesis stream or warmup is already active; never throws on offline networks.
    /// </summary>
    public static async Task WarmConnectAsync(CancellationToken token = default)
    {
        if (warmSocket is { State: WebSocketState.Open }
            && (Environment.TickCount64 - Volatile.Read(ref warmLastUsedTick)) <= WarmIdleTimeoutMs - 3_000)
            return;

        if (!await StreamLock.WaitAsync(0, token).ConfigureAwait(false))
            return;

        try
        {
            if (warmSocket is { State: WebSocketState.Open }
                && (Environment.TickCount64 - Volatile.Read(ref warmLastUsedTick)) <= WarmIdleTimeoutMs - 3_000)
                return;

            ResetWarmSocket();
            var ws = await ConnectAndConfigureAsync(token).ConfigureAwait(false);
            warmSocket = ws;
            Volatile.Write(ref warmLastUsedTick, Environment.TickCount64);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Native.Log("edge tts warm", ex);
            ResetWarmSocket();
        }
        finally
        {
            StreamLock.Release();
        }
    }

    public static async Task<byte[]> SynthesizeAsync(string text, string voice, CancellationToken token)
    {
        var cleanText = (text ?? "").Trim();
        if (cleanText.Length == 0) return Array.Empty<byte>();
        var selectedVoice = string.IsNullOrWhiteSpace(voice) ? DefaultVoice : voice.Trim();

        using var ws = await ConnectAndConfigureAsync(token).ConfigureAwait(false);
        await SendTextAsync(ws, BuildSsmlMessage(cleanText, selectedVoice), token).ConfigureAwait(false);

        using var audio = new MemoryStream();
        var buf = new byte[16384];
        while (ws.State == WebSocketState.Open)
        {
            using var msg = new MemoryStream();
            WebSocketReceiveResult res;
            do
            {
                res = await ws.ReceiveAsync(buf, token).ConfigureAwait(false);
                if (res.MessageType == WebSocketMessageType.Close) return audio.ToArray();
                msg.Write(buf, 0, res.Count);
            }
            while (!res.EndOfMessage);

            var data = msg.ToArray();
            if (res.MessageType == WebSocketMessageType.Text)
            {
                if (Encoding.UTF8.GetString(data).Contains("Path:turn.end", StringComparison.Ordinal)) break;
            }
            else if (res.MessageType == WebSocketMessageType.Binary && data.Length > 2)
            {
                int headerLen = (data[0] << 8) | data[1];
                int audioStart = 2 + headerLen;
                if (audioStart < data.Length)
                    audio.Write(data, audioStart, data.Length - audioStart);
            }
        }
        return audio.ToArray();
    }

    /// <summary>
    /// Streams raw MP3 audio chunks from Edge ReadAloud as soon as each binary WebSocket frame arrives,
    /// reusing a warm static <see cref="ClientWebSocket"/> across back-to-back turns (idle timeout 22s)
    /// to skip the TLS+WebSocket handshake.
    /// </summary>
    public static async Task SynthesizeStreamAsync(
        string text,
        string voice,
        Func<ReadOnlyMemory<byte>, ValueTask> onMp3Chunk,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(onMp3Chunk);
        var cleanText = (text ?? "").Trim();
        if (cleanText.Length == 0) return;
        var selectedVoice = string.IsNullOrWhiteSpace(voice) ? DefaultVoice : voice.Trim();

        await StreamLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var buf = new byte[16384];
            for (int attempt = 0; attempt < 2; attempt++)
            {
                bool reusing = warmSocket is { State: WebSocketState.Open }
                               && (Environment.TickCount64 - Volatile.Read(ref warmLastUsedTick)) <= WarmIdleTimeoutMs;
                if (!reusing)
                    ResetWarmSocket();

                ClientWebSocket ws;
                if (reusing)
                {
                    ws = warmSocket!;
                }
                else
                {
                    ws = await ConnectAndConfigureAsync(token).ConfigureAwait(false);
                    warmSocket = ws;
                }

                bool anyAudio = false;
                bool turnEnded = false;
                bool retryFresh = false;

                try
                {
                    await SendTextAsync(ws, BuildSsmlMessage(cleanText, selectedVoice), token).ConfigureAwait(false);

                    while (ws.State == WebSocketState.Open)
                    {
                        var res = await ws.ReceiveAsync(buf, token).ConfigureAwait(false);
                        if (res.MessageType == WebSocketMessageType.Close)
                        {
                            if (reusing && !anyAudio && attempt == 0)
                            {
                                retryFresh = true;
                                break;
                            }
                            ResetWarmSocket();
                            return;
                        }

                        if (res.EndOfMessage)
                        {
                            if (res.MessageType == WebSocketMessageType.Text)
                            {
                                if (Encoding.UTF8.GetString(buf, 0, res.Count).Contains("Path:turn.end", StringComparison.Ordinal))
                                {
                                    turnEnded = true;
                                    break;
                                }
                            }
                            else if (res.MessageType == WebSocketMessageType.Binary && res.Count > 2)
                            {
                                int headerLen = (buf[0] << 8) | buf[1];
                                int audioStart = 2 + headerLen;
                                int audioLen = res.Count - audioStart;
                                if (audioLen > 0)
                                {
                                    anyAudio = true;
                                    var chunk = new byte[audioLen];
                                    Buffer.BlockCopy(buf, audioStart, chunk, 0, audioLen);
                                    await onMp3Chunk(chunk).ConfigureAwait(false);
                                }
                            }
                            continue;
                        }

                        using var msg = new MemoryStream(res.Count * 2);
                        msg.Write(buf, 0, res.Count);
                        while (!res.EndOfMessage)
                        {
                            res = await ws.ReceiveAsync(buf, token).ConfigureAwait(false);
                            if (res.MessageType == WebSocketMessageType.Close)
                            {
                                if (reusing && !anyAudio && attempt == 0)
                                {
                                    retryFresh = true;
                                    break;
                                }
                                ResetWarmSocket();
                                return;
                            }
                            msg.Write(buf, 0, res.Count);
                        }
                        if (retryFresh) break;

                        var data = msg.ToArray();
                        if (res.MessageType == WebSocketMessageType.Text)
                        {
                            if (Encoding.UTF8.GetString(data).Contains("Path:turn.end", StringComparison.Ordinal))
                            {
                                turnEnded = true;
                                break;
                            }
                        }
                        else if (res.MessageType == WebSocketMessageType.Binary && data.Length > 2)
                        {
                            int headerLen = (data[0] << 8) | data[1];
                            int audioStart = 2 + headerLen;
                            int audioLen = data.Length - audioStart;
                            if (audioLen > 0)
                            {
                                anyAudio = true;
                                await onMp3Chunk(data.AsMemory(audioStart, audioLen)).ConfigureAwait(false);
                            }
                        }
                    }
                }
                catch (Exception ex) when (reusing && !anyAudio && attempt == 0 && ex is WebSocketException or IOException)
                {
                    ResetWarmSocket();
                    continue;
                }
                catch
                {
                    // Never leave a cancelled or partially drained socket in the warm slot.
                    ResetWarmSocket();
                    throw;
                }

                if (retryFresh)
                {
                    ResetWarmSocket();
                    continue;
                }

                if (turnEnded && ws.State == WebSocketState.Open)
                    Volatile.Write(ref warmLastUsedTick, Environment.TickCount64);
                else
                    ResetWarmSocket();
                return;
            }
        }
        finally
        {
            StreamLock.Release();
        }
    }

    private static async Task<ClientWebSocket> ConnectAndConfigureAsync(CancellationToken token)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var ws = new ClientWebSocket();
            ws.Options.SetRequestHeader("Origin", Origin);
            ws.Options.SetRequestHeader("User-Agent", UserAgent);
            ws.Options.SetRequestHeader("Pragma", "no-cache");
            ws.Options.SetRequestHeader("Cache-Control", "no-cache");
            ws.Options.SetRequestHeader("Cookie", $"muid={Convert.ToHexString(RandomNumberGenerator.GetBytes(16))};");
            ws.Options.CollectHttpResponseDetails = true;
            ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);

            var uri = new Uri(
                $"wss://speech.platform.bing.com/consumer/speech/synthesize/readaloud/edge/v1" +
                $"?TrustedClientToken={TrustedClientToken}&Sec-MS-GEC={GenerateSecMsGecV2()}&Sec-MS-GEC-Version={SecMsGecVersion}&ConnectionId={Guid.NewGuid():N}");

            try
            {
                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                connectCts.CancelAfter(TimeSpan.FromSeconds(8));
                await ws.ConnectAsync(uri, connectCts.Token).ConfigureAwait(false);
            }
            catch (WebSocketException) when (attempt == 0 && ws.HttpResponseHeaders is { } headers
                                             && headers.TryGetValue("Date", out var dateVals)
                                             && DateTimeOffset.TryParse(dateVals.FirstOrDefault(), out var srv))
            {
                clockSkewSeconds = (srv - DateTimeOffset.UtcNow).TotalSeconds;
                ws.Dispose();
                continue;
            }
            catch
            {
                ws.Dispose();
                throw;
            }

            try
            {
                await SendTextAsync(ws, BuildConfigMessage(), token).ConfigureAwait(false);
                return ws;
            }
            catch
            {
                ws.Dispose();
                throw;
            }
        }
        throw new WebSocketException("Failed to connect to Edge TTS endpoint.");
    }

    private static void ResetWarmSocket()
    {
        var ws = warmSocket;
        warmSocket = null;
        Volatile.Write(ref warmLastUsedTick, 0);
        if (ws is null) return;
        try { ws.Abort(); } catch { }
        try { ws.Dispose(); } catch { }
    }

    private static string BuildConfigMessage()
    {
        var ts = UtcHeaderTimestamp();
        return
            $"X-Timestamp:{ts}\r\n" +
            "Content-Type:application/json; charset=utf-8\r\n" +
            "Path:speech.config\r\n\r\n" +
            "{\"context\":{\"synthesis\":{\"audio\":{\"metadataoptions\":{\"sentenceBoundaryEnabled\":\"false\",\"wordBoundaryEnabled\":\"false\"},\"outputFormat\":\"audio-24khz-48kbitrate-mono-mp3\"}}}}";
    }

    private static string BuildSsmlMessage(string cleanText, string selectedVoice)
    {
        var ts = UtcHeaderTimestamp();
        var escaped = SecurityElement.Escape(cleanText) ?? cleanText;
        var lang = VoiceLang(selectedVoice);
        var ssml =
            $"<speak version='1.0' xmlns='http://www.w3.org/2001/10/synthesis' xml:lang='{lang}'>" +
            $"<voice name='{selectedVoice}'><prosody pitch='+0Hz' rate='+5%' volume='+0%'>{escaped}</prosody></voice></speak>";
        return
            $"X-RequestId:{Guid.NewGuid():N}\r\n" +
            "Content-Type:application/ssml+xml\r\n" +
            $"X-Timestamp:{ts}Z\r\n" +
            "Path:ssml\r\n\r\n" +
            ssml;
    }

    private static string UtcHeaderTimestamp() =>
        DateTime.UtcNow.ToString("ddd MMM dd yyyy HH:mm:ss 'GMT+0000 (Coordinated Universal Time)'", System.Globalization.CultureInfo.InvariantCulture);

    private static Task SendTextAsync(ClientWebSocket ws, string text, CancellationToken token)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return ws.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, token);
    }
}
