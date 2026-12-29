using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace JARVIS.App;

/// <summary>
/// Optional ElevenLabs streaming text-to-speech client (supports <c>eleven_v4_turbo</c>,
/// <c>eleven_v4</c>, and <c>eleven_v3</c>). Keys stay DPAPI-encrypted in <see cref="DpapiSecretStore"/>
/// and are never logged or echoed in error messages.
/// </summary>
internal static class ElevenLabsTts
{
    public const string DefaultVoiceId = "JBFqnCBsd6RMkjVDRZzb"; // George (British narrative)
    public const string DefaultVoiceName = "George";
    public const string DefaultModel = "eleven_v4_turbo";

    public static readonly string[] Models =
    [
        "eleven_v4_turbo",
        "eleven_v4",
        "eleven_v3",
    ];

    private const string BaseUrl = "https://api.elevenlabs.io/v1";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    public static async Task SynthesizeStreamAsync(
        string apiKey,
        string text,
        string voiceId,
        string modelId,
        Func<ReadOnlyMemory<byte>, ValueTask> onMp3Chunk,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("ElevenLabs API key is missing.");
        if (string.IsNullOrWhiteSpace(text))
            return;

        var cleanKey = apiKey.Trim();
        var vid = string.IsNullOrWhiteSpace(voiceId) ? DefaultVoiceId : voiceId.Trim();
        var mid = string.IsNullOrWhiteSpace(modelId) ? DefaultModel : modelId.Trim();
        var url = $"{BaseUrl}/text-to-speech/{Uri.EscapeDataString(vid)}/stream?output_format=mp3_44100_128";

        var payload = new JsonObject
        {
            ["text"] = text.Trim(),
            ["model_id"] = mid,
            ["voice_settings"] = new JsonObject
            {
                ["stability"] = 0.50,
                ["similarity_boost"] = 0.75,
            },
        }.ToJsonString();

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payload, new UTF8Encoding(false), "application/json"),
        };
        req.Headers.TryAddWithoutValidation("xi-api-key", cleanKey);
        req.Headers.TryAddWithoutValidation("Accept", "audio/mpeg");

        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            var errBody = "";
            try { errBody = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false); } catch { }
            var scrubbed = errBody.Replace(cleanKey, "[redacted]").Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (scrubbed.Length > 180) scrubbed = scrubbed[..180];
            throw new InvalidOperationException($"ElevenLabs TTS HTTP {(int)resp.StatusCode}{(scrubbed.Length > 0 ? ": " + scrubbed : "")}");
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new byte[4096];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read <= 0) break;
            await onMp3Chunk(buffer.AsMemory(0, read)).ConfigureAwait(false);
        }
    }

    public static async Task<byte[]> SynthesizeBytesAsync(
        string apiKey,
        string text,
        string voiceId,
        string modelId,
        CancellationToken ct = default)
    {
        using var ms = new MemoryStream();
        await SynthesizeStreamAsync(apiKey, text, voiceId, modelId, chunk =>
        {
            ms.Write(chunk.Span);
            return ValueTask.CompletedTask;
        }, ct).ConfigureAwait(false);
        return ms.ToArray();
    }

    public static async Task<IReadOnlyList<(string Id, string Name, string Category)>> ListVoicesAsync(
        string apiKey,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            return Array.Empty<(string, string, string)>();

        var cleanKey = apiKey.Trim();
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/voices");
        req.Headers.TryAddWithoutValidation("xi-api-key", cleanKey);

        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"ElevenLabs voices list HTTP {(int)resp.StatusCode}");

        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(body);
        var results = new List<(string Id, string Name, string Category)>();
        if (doc.RootElement.TryGetProperty("voices", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var v in arr.EnumerateArray())
            {
                var id = v.TryGetProperty("voice_id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() ?? "" : "";
                var name = v.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String ? nEl.GetString() ?? "" : "";
                var cat = v.TryGetProperty("category", out var cEl) && cEl.ValueKind == JsonValueKind.String ? cEl.GetString() ?? "" : "";
                if (id.Length > 0 && name.Length > 0)
                    results.Add((id, name, cat));
            }
        }
        return results
            .OrderBy(v => v.Category.Equals("cloned", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
