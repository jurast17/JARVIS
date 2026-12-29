using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Windows DPAPI-encrypted secret store for optional provider API keys.
/// Keys live encrypted under the current Windows user profile in <c>%LocalAppData%\JARVIS\secrets.dat</c>.
/// Never writes plaintext keys to <c>settings.json</c> or logs.
/// </summary>
internal sealed class DpapiSecretStore : ISecretStore
{
    public const string GeminiLiveKeyName = "gemini-live";
    public const string GeminiApiHost = "generativelanguage.googleapis.com";
    public const string ElevenLabsKeyName = "elevenlabs";

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("JARVIS.DpapiSecretStore.v1");
    private readonly object gate = new();
    private readonly string path;
    private Dictionary<string, string> cache;

    public DpapiSecretStore(string? path = null)
    {
        this.path = path ?? Path.Combine(Settings.LocalFolder, "secrets.dat");
        cache = LoadLocked();
    }

    public string? Get(string server)
    {
        if (string.IsNullOrWhiteSpace(server)) return null;
        var k = server.Trim().ToLowerInvariant();
        lock (gate)
            return cache.TryGetValue(k, out var val) && !string.IsNullOrWhiteSpace(val) ? val : null;
    }

    public bool Has(string server) => Get(server) is not null;

    public void Set(string server, string secret)
    {
        if (string.IsNullOrWhiteSpace(server)) return;
        var k = server.Trim().ToLowerInvariant();
        var v = (secret ?? "").Trim();
        lock (gate)
        {
            if (v.Length == 0) cache.Remove(k);
            else cache[k] = v;
            SaveLocked();
        }
    }

    public void Delete(string server)
    {
        if (string.IsNullOrWhiteSpace(server)) return;
        var k = server.Trim().ToLowerInvariant();
        lock (gate)
        {
            if (cache.Remove(k)) SaveLocked();
        }
    }

    /// <summary>Returns the optional Google AI Studio key for Gemini Live, falling back to the Gemini API preset key.</summary>
    public string? GetGeminiLiveKey() => Get(GeminiLiveKeyName) ?? Get(GeminiApiHost);

    public bool HasGeminiLiveKey() => GetGeminiLiveKey() is not null;

    public bool HasDedicatedGeminiLiveKey() => Has(GeminiLiveKeyName);

    public string? GetElevenLabsKey() => Get(ElevenLabsKeyName);

    public bool HasElevenLabsKey() => Has(ElevenLabsKeyName);

    private Dictionary<string, string> LoadLocked()
    {
        try
        {
            if (!File.Exists(path)) return new(StringComparer.OrdinalIgnoreCase);
            var cipher = File.ReadAllBytes(path);
            var plain = ProtectedData.Unprotect(cipher, Entropy, DataProtectionScope.CurrentUser);
            var json = Encoding.UTF8.GetString(plain);
            var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            return dict is null
                ? new(StringComparer.OrdinalIgnoreCase)
                : new(dict, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e)
        {
            Native.Log("dpapi load", e);
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void SaveLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(cache);
            var plain = Encoding.UTF8.GetBytes(json);
            var cipher = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
            var temp = path + ".tmp";
            File.WriteAllBytes(temp, cipher);
            File.Move(temp, path, true);
        }
        catch (Exception e)
        {
            Native.Log("dpapi save", e);
        }
    }
}
