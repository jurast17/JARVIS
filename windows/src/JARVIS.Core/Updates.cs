using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace JARVIS.Core;

/// <summary>A version such as 0.6.0. Build data after "+" is ignored; a pre-release ("-beta.1") is older than its release.</summary>
public sealed record SemVer(int Major, int Minor, int Patch, IReadOnlyList<string> Pre) : IComparable<SemVer>
{
    public static SemVer? Parse(string? text)
    {
        var s = (text ?? "").Trim();
        if (s.StartsWith('v') || s.StartsWith('V')) s = s[1..];
        if (s.IndexOf('+') is var plus and >= 0) s = s[..plus];
        string[] pre = [];
        if (s.IndexOf('-') is var dash and >= 0)
        {
            pre = s[(dash + 1)..].Split('.');
            if (pre.Any(p => p.Length == 0)) return null;
            s = s[..dash];
        }
        var parts = s.Split('.');
        if (parts.Length is < 1 or > 3) return null;
        var n = new List<int>();
        foreach (var p in parts)
        {
            if (p.Length == 0 || !p.All(char.IsAsciiDigit) || !int.TryParse(p, out var v)) return null;
            n.Add(v);
        }
        while (n.Count < 3) n.Add(0);
        return new SemVer(n[0], n[1], n[2], pre);
    }

    public int CompareTo(SemVer? o)
    {
        if (o is null) return 1;
        var c = (Major, Minor, Patch).CompareTo((o.Major, o.Minor, o.Patch));
        if (c != 0) return c;
        if (Pre.Count == 0 && o.Pre.Count == 0) return 0;
        if (Pre.Count == 0) return 1;
        if (o.Pre.Count == 0) return -1;
        for (int i = 0; i < Math.Min(Pre.Count, o.Pre.Count); i++)
        {
            string x = Pre[i], y = o.Pre[i];
            if (x == y) continue;
            var xn = int.TryParse(x, out var xi); var yn = int.TryParse(y, out var yi);
            if (xn && yn) return xi.CompareTo(yi);
            if (xn) return -1;
            if (yn) return 1;
            return string.CompareOrdinal(x, y) < 0 ? -1 : 1;
        }
        return Pre.Count.CompareTo(o.Pre.Count);
    }

    public bool Equals(SemVer? o) => o is not null && CompareTo(o) == 0;
    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, Pre.Count);
    public override string ToString() => $"{Major}.{Minor}.{Patch}" + (Pre.Count == 0 ? "" : "-" + string.Join('.', Pre));
    public static bool operator <(SemVer a, SemVer b) => a.CompareTo(b) < 0;
    public static bool operator >(SemVer a, SemVer b) => a.CompareTo(b) > 0;
}

public sealed record ReleaseAsset(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("size")] long Size,
    [property: JsonPropertyName("browser_download_url")] string Url,
    [property: JsonPropertyName("digest")] string? Digest = null);

/// <summary>The newest GitHub Release, as far as an update needs it.</summary>
public sealed record Release(
    [property: JsonPropertyName("tag_name")] string Tag,
    [property: JsonPropertyName("html_url")] string Page,
    [property: JsonPropertyName("assets")] IReadOnlyList<ReleaseAsset> Assets)
{
    public SemVer? Version => SemVer.Parse(Tag);

    /// <summary>The asset with this exact name, with a size, downloaded from this repository's releases.</summary>
    public ReleaseAsset? Asset(string name) =>
        Assets.FirstOrDefault(a => a.Name == name && a.Size > 0 && a.Url.StartsWith(Updates.Downloads, StringComparison.Ordinal));

    /// <summary>The SHA-256 GitHub reports for an asset, lower case hex, or null when it reports none.</summary>
    public static string? Sha256(ReleaseAsset a) =>
        a.Digest is { } d && d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) && d.Length == 71 ? d[7..].ToLowerInvariant() : null;
}

public static class Updates
{
    public const string Repository = "jurast17/JARVIS";
    public const string Latest = "https://api.github.com/repos/" + Repository + "/releases/latest";
    public const string ReleasesPage = "https://github.com/" + Repository + "/releases";
    public const string Downloads = "https://github.com/" + Repository + "/releases/download/";
    public static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    /// <summary>The Windows zip for a processor. Must match the names the release job in .github/workflows/ci.yml uploads.</summary>
    public static string? AssetName(Architecture arch) => arch switch
    {
        Architecture.X64 => "JARVIS-win-x64.zip",
        Architecture.Arm64 => "JARVIS-win-arm64.zip",
        _ => null,
    };

    /// <summary>The zip for this processor from a release, or null when there is none to trust.</summary>
    public static ReleaseAsset? AssetFor(Release r, Architecture arch) => AssetName(arch) is { } name ? r.Asset(name) : null;

    /// <summary>The release when it is newer than this copy; null when it is not or either version cannot be read.</summary>
    public static Release? Newer(Release r, string? current) =>
        SemVer.Parse(current) is { } mine && r.Version is { } theirs && mine < theirs ? r : null;

    public static Release? ParseRelease(string json)
    {
        try { return JsonSerializer.Deserialize<Release>(json) is { Tag: not null, Page: not null, Assets: not null } r ? r : null; }
        catch (JsonException) { return null; }
    }

    /// <summary>Asks GitHub for the newest release. No sign-in, 5 seconds at most; any failure is null.</summary>
    public static async Task<Release?> FetchAsync(HttpMessageHandler? handler = null, CancellationToken cancel = default)
    {
        try
        {
            using var http = handler is null ? new HttpClient() : new HttpClient(handler, false);
            http.Timeout = TimeSpan.FromSeconds(5);
            using var req = new HttpRequestMessage(HttpMethod.Get, Latest);
            req.Headers.UserAgent.ParseAdd("JARVIS-update-check");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var res = await http.SendAsync(req, cancel).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return null;
            return ParseRelease(await res.Content.ReadAsStringAsync(cancel).ConfigureAwait(false));
        }
        catch (Exception) { return null; }
    }
}

/// <summary>
/// Downloads and unpacks a Windows release zip into a staging folder, and builds the command line for the swap helper
/// (Update.cmd next to JARVIS.exe), which copies the staged files over the old ones once JARVIS has closed.
/// </summary>
public static class UpdateStage
{
    public const string Exe = "JARVIS.exe";
    public const string Helper = "Update.cmd";

    /// <summary>
    /// Downloads the asset into <paramref name="folder"/>, checks its size (and SHA-256 when GitHub gives one), and unpacks it
    /// into folder\staging. Returns the staging folder. Throws on any problem, leaving no half-made staging folder behind.
    /// </summary>
    public static async Task<string> StageAsync(ReleaseAsset asset, string folder, HttpMessageHandler? handler = null, CancellationToken cancel = default)
    {
        if (!asset.Url.StartsWith(Updates.Downloads, StringComparison.Ordinal)) throw new InvalidOperationException("The download is not from the JARVIS releases.");
        if (asset.Size <= 0) throw new InvalidOperationException("The release lists no size for the download.");
        Directory.CreateDirectory(folder);
        var zip = Path.Combine(folder, Path.GetFileName(asset.Name));
        var staging = Path.Combine(folder, "staging");
        if (File.Exists(zip)) File.Delete(zip);
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        try
        {
            using (var http = handler is null ? new HttpClient() : new HttpClient(handler, false))
            {
                http.Timeout = TimeSpan.FromMinutes(10);
                http.DefaultRequestHeaders.UserAgent.ParseAdd("JARVIS-update");
                using var res = await http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
                res.EnsureSuccessStatusCode();
                if (res.Content.Headers.ContentLength is { } told && told != asset.Size) throw new InvalidDataException($"The download is {told} bytes, the release says {asset.Size}.");
                await using var from = await res.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
                await using var to = File.Create(zip);
                var buffer = new byte[81920];
                long total = 0;
                int n;
                while ((n = await from.ReadAsync(buffer, cancel).ConfigureAwait(false)) > 0)
                {
                    total += n;
                    if (total > asset.Size) throw new InvalidDataException("The download is larger than the release says.");
                    await to.WriteAsync(buffer.AsMemory(0, n), cancel).ConfigureAwait(false);
                }
                if (total != asset.Size) throw new InvalidDataException($"The download is {total} bytes, the release says {asset.Size}.");
            }
            if (Release.Sha256(asset) is { } want)
            {
                await using var read = File.OpenRead(zip);
                var got = Convert.ToHexStringLower(await System.Security.Cryptography.SHA256.HashDataAsync(read, cancel).ConfigureAwait(false));
                if (got != want) throw new InvalidDataException("The download does not match the checksum of the release.");
            }
            // ExtractToDirectory refuses entries that would land outside the staging folder.
            System.IO.Compression.ZipFile.ExtractToDirectory(zip, staging);
            if (!File.Exists(Path.Combine(staging, Exe))) throw new InvalidDataException($"The zip has no {Exe} at its top.");
            return staging;
        }
        catch
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
        finally
        {
            try { if (File.Exists(zip)) File.Delete(zip); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>cmd.exe expands % even inside quotes, and a quote would end the argument: such folders are not updated in place.</summary>
    public static bool SafePath(string path) => path.Length > 0 && path.IndexOfAny(['"', '%', '\r', '\n']) < 0;

    /// <summary>Prefers the newly staged helper script so Update.cmd fixes take effect immediately on upgrade.</summary>
    public static string ResolveHelperSource(string staging, string target)
    {
        var staged = Path.Combine(staging, Helper);
        return File.Exists(staged) ? staged : Path.Combine(target, Helper);
    }

    /// <summary>
    /// Detects duplicate JARVIS launches across Windows sessions (for example, HKCU Run firing --autostart
    /// inside a Stark Multi-Seat Child Session while the owner's primary session is already running).
    /// </summary>
    public static bool ShouldSkipDuplicateSessionLaunch(
        int currentPid,
        int currentSessionId,
        string? currentExePath,
        bool isAutostart,
        bool isRemoteSession,
        IReadOnlyList<(int Pid, int SessionId, string? ExePath)> others)
    {
        var normalizedCurrent = NormalizePathSafe(currentExePath);
        foreach (var other in others)
        {
            if (other.Pid == currentPid || other.SessionId == currentSessionId)
                continue;

            var normalizedOther = NormalizePathSafe(other.ExePath);
            var samePath = normalizedCurrent is not null
                && normalizedOther is not null
                && string.Equals(normalizedCurrent, normalizedOther, StringComparison.OrdinalIgnoreCase);

            if (samePath || isAutostart || isRemoteSession)
                return true;
        }
        return false;
    }

    private static string? NormalizePathSafe(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return Path.GetFullPath(path); }
        catch (Exception) { return path.Trim(); }
    }

    /// <summary>
    /// Arguments for cmd.exe: /s strips the outer quotes and runs the rest as written. A trailing backslash is dropped,
    /// because "C:\x\" would quote the closing quote for robocopy.
    /// </summary>
    public static string HelperArguments(string helper, int pid, string staging, string target)
    {
        foreach (var p in new[] { helper, staging, target })
            if (!SafePath(p)) throw new ArgumentException("This folder cannot be updated in place.", nameof(target));
        static string Q(string p) => "\"" + p.TrimEnd('\\', '/') + "\"";
        return $"/d /s /c \"{Q(helper)} {pid} {Q(staging)} {Q(target)}\"";
    }
}
