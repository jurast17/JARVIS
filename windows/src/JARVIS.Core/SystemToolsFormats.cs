using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace JARVIS.Core;

/// <summary>
/// Pure, zero-dependency file organization, bulk rename, Zip-Slip guard, and size formatting helpers.
/// </summary>
public static class FileAutomation
{
    public sealed record FileMovePlan(string SourceName, string Category, string RelativeDestination);
    public sealed record RenameEntry(string SourceName, string TargetName);
    public sealed record BulkRenamePlan(IReadOnlyList<RenameEntry> Changes, IReadOnlyList<string> Warnings);

    private static readonly char[] InvalidFileChars = { '<', '>', ':', '"', '/', '\\', '|', '?', '*' };

    private static readonly HashSet<string> SkippedFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "desktop.ini", "thumbs.db", ".ds_store",
    };

    private static readonly string[] ProtectedSegmentNames =
    {
        "windows", "system32", "syswow64", "winsxs",
        "program files", "program files (x86)", "programdata",
        "$recycle.bin", "system volume information", "recovery",
    };

    private static readonly Dictionary<string, string> CategoryMap = new(StringComparer.OrdinalIgnoreCase)
    {
        // Images
        [".png"] = "Images", [".jpg"] = "Images", [".jpeg"] = "Images", [".webp"] = "Images",
        [".gif"] = "Images", [".bmp"] = "Images", [".tif"] = "Images", [".tiff"] = "Images",
        [".heic"] = "Images", [".heif"] = "Images", [".svg"] = "Images", [".ico"] = "Images",
        [".raw"] = "Images", [".dng"] = "Images", [".cr2"] = "Images", [".cr3"] = "Images",
        [".nef"] = "Images", [".arw"] = "Images", [".avif"] = "Images",
        // Videos
        [".mp4"] = "Videos", [".mov"] = "Videos", [".mkv"] = "Videos", [".avi"] = "Videos",
        [".webm"] = "Videos", [".wmv"] = "Videos", [".flv"] = "Videos", [".m4v"] = "Videos",
        [".mpg"] = "Videos", [".mpeg"] = "Videos",
        // Audio
        [".mp3"] = "Audio", [".wav"] = "Audio", [".flac"] = "Audio", [".ogg"] = "Audio",
        [".m4a"] = "Audio", [".aac"] = "Audio", [".wma"] = "Audio", [".opus"] = "Audio",
        [".aiff"] = "Audio", [".mid"] = "Audio", [".midi"] = "Audio",
        // Documents
        [".pdf"] = "Documents", [".doc"] = "Documents", [".docx"] = "Documents", [".txt"] = "Documents",
        [".rtf"] = "Documents", [".odt"] = "Documents", [".md"] = "Documents", [".epub"] = "Documents",
        [".xps"] = "Documents",
        // Spreadsheets
        [".xls"] = "Spreadsheets", [".xlsx"] = "Spreadsheets", [".csv"] = "Spreadsheets",
        [".tsv"] = "Spreadsheets", [".ods"] = "Spreadsheets",
        // Presentations
        [".ppt"] = "Presentations", [".pptx"] = "Presentations", [".odp"] = "Presentations",
        [".key"] = "Presentations",
        // Archives
        [".zip"] = "Archives", [".7z"] = "Archives", [".rar"] = "Archives", [".tar"] = "Archives",
        [".gz"] = "Archives", [".bz2"] = "Archives", [".xz"] = "Archives",
        // Installers
        [".exe"] = "Installers", [".msi"] = "Installers", [".msix"] = "Installers",
        [".appx"] = "Installers", [".dmg"] = "Installers", [".pkg"] = "Installers",
        // Code
        [".cs"] = "Code", [".py"] = "Code", [".js"] = "Code", [".ts"] = "Code", [".tsx"] = "Code",
        [".jsx"] = "Code", [".json"] = "Code", [".xml"] = "Code", [".yaml"] = "Code", [".yml"] = "Code",
        [".html"] = "Code", [".css"] = "Code", [".scss"] = "Code", [".cpp"] = "Code", [".c"] = "Code",
        [".h"] = "Code", [".rs"] = "Code", [".go"] = "Code", [".java"] = "Code", [".kt"] = "Code",
        [".sql"] = "Code", [".sh"] = "Code", [".ps1"] = "Code", [".bat"] = "Code", [".cmd"] = "Code",
        [".sln"] = "Code", [".slnx"] = "Code", [".csproj"] = "Code",
        // 3D & Design
        [".blend"] = "3D & Design", [".stl"] = "3D & Design", [".obj"] = "3D & Design",
        [".glb"] = "3D & Design", [".gltf"] = "3D & Design", [".fbx"] = "3D & Design",
        [".step"] = "3D & Design", [".stp"] = "3D & Design", [".3mf"] = "3D & Design",
        [".scad"] = "3D & Design", [".psd"] = "3D & Design", [".ai"] = "3D & Design",
        [".aep"] = "3D & Design", [".prproj"] = "3D & Design", [".fig"] = "3D & Design",
        [".flp"] = "3D & Design",
    };

    /// <summary>Blocks destructive bulk operations on drive roots and OS/system directories.</summary>
    public static bool IsProtectedDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        string full;
        try
        {
            full = Path.GetFullPath(path.Trim());
        }
        catch
        {
            return true;
        }

        // Trim trailing separators while preserving root detection.
        var root = Path.GetPathRoot(full) ?? "";
        var trimmed = full.TrimEnd('\\', '/');
        var rootTrimmed = root.TrimEnd('\\', '/');
        if (trimmed.Length == 0 || string.Equals(trimmed, rootTrimmed, StringComparison.OrdinalIgnoreCase))
            return true;

        var relative = root.Length > 0 && full.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            ? full[root.Length..]
            : full;
        var segments = relative.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0) return true;

        // First segment matches Windows, Program Files, Program Files (x86), ProgramData, $Recycle.Bin, etc.
        var first = segments[0];
        if (ProtectedSegmentNames.Any(p => string.Equals(first, p, StringComparison.OrdinalIgnoreCase)))
            return true;

        // Block AppData trees under user profiles as well.
        foreach (var seg in segments)
        {
            if (string.Equals(seg, "appdata", StringComparison.OrdinalIgnoreCase)
                || string.Equals(seg, "system32", StringComparison.OrdinalIgnoreCase)
                || string.Equals(seg, "syswow64", StringComparison.OrdinalIgnoreCase)
                || string.Equals(seg, "$recycle.bin", StringComparison.OrdinalIgnoreCase)
                || string.Equals(seg, "system volume information", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public static string ClassifyCategory(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return "Other";
        var ext = Path.GetExtension(fileName);
        if (string.IsNullOrEmpty(ext)) return "Other";
        return CategoryMap.TryGetValue(ext, out var cat) ? cat : "Other";
    }

    public static IReadOnlyList<FileMovePlan> PlanOrganize(IEnumerable<string> fileNames)
    {
        var list = new List<FileMovePlan>();
        foreach (var raw in fileNames)
        {
            var name = Path.GetFileName(raw ?? "");
            if (string.IsNullOrWhiteSpace(name)) continue;
            if (name.StartsWith('.') || SkippedFiles.Contains(name)) continue;
            var cat = ClassifyCategory(name);
            list.Add(new FileMovePlan(name, cat, Path.Combine(cat, name)));
        }
        return list;
    }

    public static BulkRenamePlan PlanBulkRename(
        IEnumerable<string> fileNames,
        string? find,
        string? replace,
        string? prefix,
        string? suffix,
        bool number,
        int startAt = 1,
        bool useRegex = false)
    {
        var sorted = fileNames
            .Select(f => Path.GetFileName(f ?? ""))
            .Where(f => !string.IsNullOrWhiteSpace(f) && !f.StartsWith('.') && !SkippedFiles.Contains(f))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var changes = new List<RenameEntry>();
        var warnings = new List<string>();
        var occupied = new HashSet<string>(sorted, StringComparer.OrdinalIgnoreCase);
        var plannedTargets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        Regex? rx = null;
        if (useRegex && !string.IsNullOrEmpty(find))
        {
            try
            {
                rx = new Regex(find, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
            }
            catch (ArgumentException ex)
            {
                warnings.Add($"Invalid regex pattern: {ex.Message}");
                return new BulkRenamePlan(changes, warnings);
            }
        }

        int padWidth = Math.Max(3, (startAt + sorted.Count).ToString(CultureInfo.InvariantCulture).Length);
        int idx = 0;

        foreach (var src in sorted)
        {
            idx++;
            var stem = Path.GetFileNameWithoutExtension(src);
            var ext = Path.GetExtension(src);
            var nextStem = stem;

            if (!string.IsNullOrEmpty(find))
            {
                var rep = replace ?? "";
                if (rx is not null)
                {
                    try { nextStem = rx.Replace(nextStem, rep); }
                    catch (RegexMatchTimeoutException)
                    {
                        warnings.Add($"Regex timed out on '{src}'; skipped.");
                        continue;
                    }
                }
                else
                {
                    nextStem = nextStem.Replace(find, rep, StringComparison.OrdinalIgnoreCase);
                }
            }

            if (!string.IsNullOrEmpty(prefix)) nextStem = prefix + nextStem;
            if (!string.IsNullOrEmpty(suffix)) nextStem += suffix;
            if (number)
            {
                var num = (startAt + idx - 1).ToString(CultureInfo.InvariantCulture).PadLeft(padWidth, '0');
                nextStem = $"{num}_{nextStem}";
            }

            nextStem = nextStem.Trim();
            var target = nextStem + ext;

            if (string.IsNullOrWhiteSpace(nextStem))
            {
                warnings.Add($"Skipping '{src}': resulting name would be empty.");
                continue;
            }
            if (target.IndexOfAny(InvalidFileChars) >= 0)
            {
                warnings.Add($"Skipping '{src}': '{target}' contains invalid filename characters.");
                continue;
            }
            if (string.Equals(src, target, StringComparison.Ordinal))
                continue;

            if (plannedTargets.TryGetValue(target, out var existingSrc))
            {
                warnings.Add($"Collision: '{src}' and '{existingSrc}' would both become '{target}'; skipped '{src}'.");
                continue;
            }

            plannedTargets[target] = src;
            changes.Add(new RenameEntry(src, target));
        }

        // Warn when a target overwrites an un-renamed file already in the directory.
        var renamedSources = new HashSet<string>(changes.Select(c => c.SourceName), StringComparer.OrdinalIgnoreCase);
        var finalChanges = new List<RenameEntry>(changes.Count);
        foreach (var ch in changes)
        {
            if (occupied.Contains(ch.TargetName) && !renamedSources.Contains(ch.TargetName))
            {
                warnings.Add($"Collision: '{ch.TargetName}' already exists in folder; skipped '{ch.SourceName}'.");
                continue;
            }
            finalChanges.Add(ch);
        }

        return new BulkRenamePlan(finalChanges, warnings);
    }

    /// <summary>Strict Zip-Slip guard preventing archive entries from escaping <paramref name="destRoot"/>.</summary>
    public static bool IsSafeZipEntryPath(string destRoot, string entryFullName, out string resolvedPath)
    {
        resolvedPath = "";
        if (string.IsNullOrWhiteSpace(destRoot) || string.IsNullOrEmpty(entryFullName))
            return false;
        if (Path.IsPathRooted(entryFullName) || entryFullName.StartsWith('\\') || entryFullName.StartsWith('/'))
            return false;

        try
        {
            var rootFull = Path.GetFullPath(destRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var rootPrefix = rootFull + Path.DirectorySeparatorChar;
            var candidate = Path.GetFullPath(Path.Combine(rootFull, entryFullName.Replace('/', Path.DirectorySeparatorChar)));

            var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!candidate.StartsWith(rootPrefix, cmp) && !string.Equals(candidate, rootFull, cmp))
                return false;

            resolvedPath = candidate;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) return "0 B";
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb:0.#} KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return $"{mb:0.##} MB";
        double gb = mb / 1024.0;
        return $"{gb:0.##} GB";
    }
}

/// <summary>
/// Pure OBS WebSocket v5 protocol helpers (SHA-256 auth challenge-response, Identify, Request, and parsers).
/// Zero external WebSocket or JSON dependencies.
/// </summary>
public static class ObsWebSocketProtocol
{
    public sealed record HelloInfo(bool RequiresAuth, string? Salt, string? Challenge, string? ObsWebSocketVersion);
    public sealed record RequestResponse(bool Ok, int Code, string? Comment, string? DataJson);

    /// <summary>OBS v5 auth: Base64(SHA256(Base64(SHA256(password + salt)) + challenge)).</summary>
    public static string ComputeAuthResponse(string password, string salt, string challenge)
    {
        var secretBytes = SHA256.HashData(Encoding.UTF8.GetBytes((password ?? "") + (salt ?? "")));
        var secretBase64 = Convert.ToBase64String(secretBytes);
        var authBytes = SHA256.HashData(Encoding.UTF8.GetBytes(secretBase64 + (challenge ?? "")));
        return Convert.ToBase64String(authBytes);
    }

    public static string BuildIdentifyJson(string? authResponse)
    {
        var d = new Dictionary<string, object?> { ["rpcVersion"] = 1 };
        if (!string.IsNullOrEmpty(authResponse))
            d["authentication"] = authResponse;
        return JsonSerializer.Serialize(new Dictionary<string, object?> { ["op"] = 1, ["d"] = d });
    }

    public static string BuildRequestJson(string requestType, string requestId, string? requestDataJson = null)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteNumber("op", 6);
            w.WriteStartObject("d");
            w.WriteString("requestType", requestType);
            w.WriteString("requestId", requestId);
            if (!string.IsNullOrWhiteSpace(requestDataJson))
            {
                w.WritePropertyName("requestData");
                using var doc = JsonDocument.Parse(requestDataJson);
                doc.RootElement.WriteTo(w);
            }
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static HelloInfo ParseHello(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("d", out var d) || d.ValueKind != JsonValueKind.Object)
            return new HelloInfo(false, null, null, null);

        var version = d.TryGetProperty("obsWebSocketVersion", out var v) ? v.GetString() : null;
        if (d.TryGetProperty("authentication", out var auth) && auth.ValueKind == JsonValueKind.Object)
        {
            var salt = auth.TryGetProperty("salt", out var s) ? s.GetString() : null;
            var challenge = auth.TryGetProperty("challenge", out var c) ? c.GetString() : null;
            return new HelloInfo(!string.IsNullOrEmpty(salt) && !string.IsNullOrEmpty(challenge), salt, challenge, version);
        }
        return new HelloInfo(false, null, null, version);
    }

    public static RequestResponse ParseRequestResponse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("d", out var d) || d.ValueKind != JsonValueKind.Object)
            return new RequestResponse(false, -1, "Malformed response", null);

        bool ok = false;
        int code = 0;
        string? comment = null;
        if (d.TryGetProperty("requestStatus", out var st) && st.ValueKind == JsonValueKind.Object)
        {
            ok = st.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.True;
            code = st.TryGetProperty("code", out var c) && c.TryGetInt32(out var ci) ? ci : 0;
            comment = st.TryGetProperty("comment", out var cm) ? cm.GetString() : null;
        }
        string? dataJson = d.TryGetProperty("responseData", out var rd) ? rd.GetRawText() : null;
        return new RequestResponse(ok, code, comment, dataJson);
    }
}

/// <summary>
/// Pure Git porcelain output parser, project stack detector, and credential scrubber.
/// </summary>
public static class GitOutputFormatter
{
    public sealed record GitStatusSummary(string Branch, int Staged, int Modified, int Untracked, IReadOnlyList<string> Files);

    private static readonly Regex RemoteCredsRx = new(@"(https?://)[^@\s/]+@", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static GitStatusSummary ParsePorcelainV1(string output)
    {
        var branch = "unknown";
        int staged = 0, modified = 0, untracked = 0;
        var files = new List<string>();

        if (!string.IsNullOrEmpty(output))
        {
            foreach (var raw in output.Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                if (line.Length == 0) continue;
                if (line.StartsWith("## ", StringComparison.Ordinal))
                {
                    var b = line[3..].Trim();
                    var dots = b.IndexOf("...", StringComparison.Ordinal);
                    branch = dots > 0 ? b[..dots] : b;
                    continue;
                }
                if (line.Length < 3) continue;
                char x = line[0], y = line[1];
                var path = line[3..].Trim();
                if (x == '?' && y == '?') untracked++;
                else
                {
                    if (x != ' ' && x != '?') staged++;
                    if (y != ' ' && y != '?') modified++;
                }
                files.Add($"{x}{y} {path}");
            }
        }

        return new GitStatusSummary(branch, staged, modified, untracked, files);
    }

    public static IReadOnlyList<string> SummarizeProjectFiles(IEnumerable<string> topLevelNames)
    {
        var names = topLevelNames
            .Select(n => Path.GetFileName(n ?? ""))
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToList();
        var set = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        var stacks = new List<string>();

        if (names.Any(n => n.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)))
            stacks.Add(".NET / C#");
        if (set.Contains("package.json"))
            stacks.Add(set.Contains("tsconfig.json") ? "Node.js / TypeScript" : "Node.js / JS");
        else if (set.Contains("tsconfig.json"))
            stacks.Add("TypeScript");
        if (set.Contains("pyproject.toml") || set.Contains("requirements.txt") || set.Contains("setup.py") || set.Contains("Pipfile"))
            stacks.Add("Python");
        if (set.Contains("Cargo.toml"))
            stacks.Add("Rust");
        if (set.Contains("go.mod"))
            stacks.Add("Go");
        if (set.Contains("build.gradle") || set.Contains("build.gradle.kts") || set.Contains("pom.xml"))
            stacks.Add("Java / Gradle");
        if (set.Contains("CMakeLists.txt"))
            stacks.Add("CMake / C++");
        if (set.Contains("Dockerfile") || set.Contains("docker-compose.yml") || set.Contains("compose.yml"))
            stacks.Add("Docker");
        if (set.Contains("Assets") && set.Contains("ProjectSettings"))
            stacks.Add("Unity");
        if (names.Any(n => n.EndsWith(".uproject", StringComparison.OrdinalIgnoreCase)))
            stacks.Add("Unreal");

        return stacks;
    }

    public static string ScrubRemoteUrl(string url) =>
        string.IsNullOrWhiteSpace(url) ? "" : RemoteCredsRx.Replace(url.Trim(), "$1");
}
