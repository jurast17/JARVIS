using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Track 9 Developer/Git Intelligence (strictly read-only) &amp; Safe File/Archive Automation Bridge.
/// </summary>
internal static class DevFilesBridge
{
    private const int MaxSummaryFiles = 10_000;
    private const int MaxDuplicateFiles = 5_000;
    private const long MaxHashFileBytes = 250L * 1024 * 1024;
    private static readonly Regex KvRx = new(@"([a-zA-Z_][a-zA-Z0-9_]*)\s*=\s*(?:""([^""]*)""|'([^']*)'|(\S+))", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // -------------------------------------------------------------------------
    // DEV (strictly read-only Git & Project inspection)
    // -------------------------------------------------------------------------

    public static Task<string> RunDevAsync(string action, string args, Front front, CancellationToken ct)
    {
        var act = (action ?? "").Trim().ToLowerInvariant();
        var map = ParseArgs(args);
        return act switch
        {
            "presets" => Task.FromResult(RunDevPresets()),
            "git_status" => RunGitStatusAsync(map, ct),
            "git_diff" => RunGitDiffAsync(map, ct),
            "git_log" => RunGitLogAsync(map, ct),
            "project_info" => RunProjectInfoAsync(map, ct),
            _ => throw new Miss($"Unknown dev action '{act}'. Use presets, git_status, git_diff, git_log, or project_info."),
        };
    }

    private static string RunDevPresets()
    {
        var git = FindOnPath("git.exe");
        var gh = FindOnPath("gh.exe");
        return string.Join("\n", new[]
        {
            "Dev/IDE Bridge (Track 9, read-only):",
            $"  git: {git ?? "not found"}",
            $"  gh: {gh ?? "not found"}",
            "  Actions: git_status (path=...), git_diff (path=... staged=true|false), git_log (path=... count=12), project_info (path=...).",
        });
    }

    private static async Task<string> RunGitStatusAsync(Dictionary<string, string> map, CancellationToken ct)
    {
        var git = RequireGit();
        var dir = RequireExistingDir(map, "path");
        var res = await RunGitAsync(git, new[] { "-C", dir, "status", "--porcelain=v1", "-b" }, ct);
        if (res.ExitCode != 0) throw new Miss($"git status failed: {TrimCap(res.StdErr, 260)}");
        var summary = GitOutputFormatter.ParsePorcelainV1(res.StdOut);
        var sb = new StringBuilder();
        sb.AppendLine($"Git status ({dir}): branch={summary.Branch} | staged={summary.Staged} modified={summary.Modified} untracked={summary.Untracked}");
        if (summary.Files.Count == 0)
            sb.Append("  Working tree clean.");
        else
        {
            foreach (var f in summary.Files.Take(40)) sb.AppendLine("  " + f);
            if (summary.Files.Count > 40) sb.Append($"  ... (+{summary.Files.Count - 40} more)");
        }
        return sb.ToString().TrimEnd();
    }

    private static async Task<string> RunGitDiffAsync(Dictionary<string, string> map, CancellationToken ct)
    {
        var git = RequireGit();
        var dir = RequireExistingDir(map, "path");
        var staged = IsTrue(map, "staged");
        var args = new List<string> { "-C", dir, "diff" };
        if (staged) args.Add("--cached");
        args.Add("--stat");
        var res = await RunGitAsync(git, args, ct);
        if (res.ExitCode != 0) throw new Miss($"git diff failed: {TrimCap(res.StdErr, 260)}");
        var body = string.IsNullOrWhiteSpace(res.StdOut) ? "(no differences)" : TrimCap(res.StdOut.Trim(), 2200);
        return $"Git diff {(staged ? "--cached " : "")}({dir}):\n{body}";
    }

    private static async Task<string> RunGitLogAsync(Dictionary<string, string> map, CancellationToken ct)
    {
        var git = RequireGit();
        var dir = RequireExistingDir(map, "path");
        var count = Math.Clamp(ParseInt(map, "count", 12), 1, 30);
        var res = await RunGitAsync(git, new[] { "-C", dir, "log", "-n", count.ToString(CultureInfo.InvariantCulture), "--oneline", "--decorate" }, ct);
        if (res.ExitCode != 0) throw new Miss($"git log failed: {TrimCap(res.StdErr, 260)}");
        return $"Git log ({dir}, last {count}):\n{TrimCap(res.StdOut.Trim(), 2200)}";
    }

    private static async Task<string> RunProjectInfoAsync(Dictionary<string, string> map, CancellationToken ct)
    {
        var dir = RequireExistingDir(map, "path");
        var entries = Directory.EnumerateFileSystemEntries(dir)
            .Select(Path.GetFileName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Cast<string>()
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var stacks = GitOutputFormatter.SummarizeProjectFiles(entries);
        var sb = new StringBuilder();
        sb.AppendLine($"Project info: {dir}");
        sb.AppendLine($"  Detected stacks: {(stacks.Count == 0 ? "general / unknown" : string.Join(", ", stacks))}");

        var dotnetFiles = entries.Where(n => n.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)).Take(8).ToList();
        if (dotnetFiles.Count > 0) sb.AppendLine($"  .NET files: {string.Join(", ", dotnetFiles)}");

        var pkgJson = Path.Combine(dir, "package.json");
        if (File.Exists(pkgJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(pkgJson));
                var name = doc.RootElement.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
                var scripts = new List<string>();
                if (doc.RootElement.TryGetProperty("scripts", out var sEl) && sEl.ValueKind == JsonValueKind.Object)
                    foreach (var p in sEl.EnumerateObject().Take(12)) scripts.Add(p.Name);
                sb.AppendLine($"  package.json: {name ?? "(unnamed)"}{(scripts.Count > 0 ? $" | scripts: {string.Join(", ", scripts)}" : "")}");
            }
            catch { }
        }

        var git = FindOnPath("git.exe");
        if (git is not null)
        {
            var br = await RunGitAsync(git, new[] { "-C", dir, "rev-parse", "--abbrev-ref", "HEAD" }, ct);
            if (br.ExitCode == 0 && !string.IsNullOrWhiteSpace(br.StdOut))
            {
                sb.AppendLine($"  Git branch: {br.StdOut.Trim()}");
                var rem = await RunGitAsync(git, new[] { "-C", dir, "remote", "get-url", "origin" }, ct);
                if (rem.ExitCode == 0 && !string.IsNullOrWhiteSpace(rem.StdOut))
                    sb.AppendLine($"  Git origin: {GitOutputFormatter.ScrubRemoteUrl(rem.StdOut)}");
            }
        }
        return sb.ToString().TrimEnd();
    }

    // -------------------------------------------------------------------------
    // FILES (safe & reversible archive/file automation)
    // -------------------------------------------------------------------------

    public static Task<string> RunFilesAsync(string action, string args, Front front, CancellationToken ct)
    {
        var act = (action ?? "").Trim().ToLowerInvariant();
        var map = ParseArgs(args);
        return act switch
        {
            "presets" => Task.FromResult(RunFilesPresets()),
            "folder_summary" => Task.Run(() => RunFolderSummary(map, ct), ct),
            "find_duplicates" => Task.Run(() => RunFindDuplicates(map, ct), ct),
            "zip_create" => Task.Run(() => RunZipCreate(map, ct), ct),
            "zip_extract" => Task.Run(() => RunZipExtract(map, ct), ct),
            "bulk_rename" => Task.Run(() => RunBulkRename(map), ct),
            "organize" => Task.Run(() => RunOrganize(map), ct),
            _ => throw new Miss($"Unknown files action '{act}'. Use presets, folder_summary, find_duplicates, zip_create, zip_extract, bulk_rename, or organize."),
        };
    }

    private static string RunFilesPresets() => string.Join("\n", new[]
    {
        "Files & Archive Bridge (Track 9):",
        "  folder_summary: path=... [depth=1..3]",
        "  find_duplicates: path=... [recursive=false] (size-group + SHA-256, read-only)",
        "  zip_create: source=... [out=...]",
        "  zip_extract: path=... [out=...] [overwrite=false] (Zip-Slip protected)",
        "  bulk_rename: path=... [find=...] [replace=...] [prefix=...] [suffix=...] [number=false] [start=1] [regex=false] [apply=false]",
        "  organize: path=... [apply=false] (groups Downloads/Desktop into Images/Videos/Audio/Documents/Archives/Installers/etc.)",
    });

    private static string RunFolderSummary(Dictionary<string, string> map, CancellationToken ct)
    {
        var dir = RequireExistingDir(map, "path");
        var maxDepth = Math.Clamp(ParseInt(map, "depth", 1), 1, 3);
        var byExt = new Dictionary<string, (int Count, long Bytes)>(StringComparer.OrdinalIgnoreCase);
        var largest = new List<(string Rel, long Bytes)>();
        int totalFiles = 0;
        long totalBytes = 0;
        bool truncated = false;

        foreach (var file in EnumerateFilesBounded(dir, maxDepth, MaxSummaryFiles, ct, out truncated))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var fi = new FileInfo(file);
                long sz = fi.Length;
                totalFiles++;
                totalBytes += sz;
                var ext = string.IsNullOrEmpty(fi.Extension) ? "(no ext)" : fi.Extension.ToLowerInvariant();
                byExt[ext] = byExt.TryGetValue(ext, out var cur) ? (cur.Count + 1, cur.Bytes + sz) : (1, sz);
                var rel = Path.GetRelativePath(dir, file);
                largest.Add((rel, sz));
            }
            catch { }
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Folder summary: {dir} (depth={maxDepth})");
        sb.AppendLine($"  Files: {totalFiles}{(truncated ? "+" : "")} | Total size: {FileAutomation.FormatBytes(totalBytes)}");
        var topExt = byExt.OrderByDescending(kv => kv.Value.Bytes).Take(8).ToList();
        if (topExt.Count > 0)
        {
            sb.AppendLine("  Top types by size:");
            foreach (var (ext, (cnt, bytes)) in topExt)
                sb.AppendLine($"    {ext}: {cnt} file(s), {FileAutomation.FormatBytes(bytes)}");
        }
        var topFiles = largest.OrderByDescending(x => x.Bytes).Take(8).ToList();
        if (topFiles.Count > 0)
        {
            sb.AppendLine("  Largest files:");
            foreach (var (rel, bytes) in topFiles)
                sb.AppendLine($"    {FileAutomation.FormatBytes(bytes)}  {rel}");
        }
        return sb.ToString().TrimEnd();
    }

    private static string RunFindDuplicates(Dictionary<string, string> map, CancellationToken ct)
    {
        var dir = RequireExistingDir(map, "path");
        var recursive = IsTrue(map, "recursive");
        var bySize = new Dictionary<long, List<string>>();
        bool truncated = false;
        int scanned = 0;
        int skippedLarge = 0;

        foreach (var file in EnumerateFilesBounded(dir, recursive ? 8 : 1, MaxDuplicateFiles, ct, out truncated))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var sz = new FileInfo(file).Length;
                if (sz <= 0) continue;
                if (sz > MaxHashFileBytes) { skippedLarge++; continue; }
                scanned++;
                if (!bySize.TryGetValue(sz, out var list))
                {
                    list = new List<string>();
                    bySize[sz] = list;
                }
                list.Add(file);
            }
            catch { }
        }

        var groups = new List<(long Size, List<string> Files)>();
        long reclaimable = 0;
        foreach (var (sz, candidates) in bySize)
        {
            if (candidates.Count < 2) continue;
            var byHash = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var path in candidates)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var fs = File.OpenRead(path);
                    var hash = Convert.ToHexString(SHA256.HashData(fs));
                    if (!byHash.TryGetValue(hash, out var hl))
                    {
                        hl = new List<string>();
                        byHash[hash] = hl;
                    }
                    hl.Add(Path.GetRelativePath(dir, path));
                }
                catch { }
            }
            foreach (var (_, matched) in byHash)
            {
                if (matched.Count < 2) continue;
                groups.Add((sz, matched));
                reclaimable += sz * (matched.Count - 1);
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Duplicate scan ({dir}, scanned={scanned}{(truncated ? "+" : "")}, skipped>250MB={skippedLarge}):");
        if (groups.Count == 0)
        {
            sb.Append("  No exact SHA-256 duplicates found.");
            return sb.ToString();
        }
        sb.AppendLine($"  Found {groups.Count} duplicate group(s) | Potential savings: {FileAutomation.FormatBytes(reclaimable)}");
        foreach (var (sz, files) in groups.OrderByDescending(g => g.Size * (g.Files.Count - 1)).Take(12))
            sb.AppendLine($"  [{FileAutomation.FormatBytes(sz)} x{files.Count}] {string.Join(" == ", files)}");
        if (groups.Count > 12) sb.Append($"  ... (+{groups.Count - 12} more groups)");
        return sb.ToString().TrimEnd();
    }

    private static string RunZipCreate(Dictionary<string, string> map, CancellationToken ct)
    {
        var sourceRaw = GetArg(map, "source") ?? GetArg(map, "path") ?? throw new Miss("Missing required argument 'source'.");
        var source = Path.GetFullPath(Environment.ExpandEnvironmentVariables(sourceRaw.Trim().Trim('"')));
        if (!File.Exists(source) && !Directory.Exists(source))
            throw new Miss($"Source not found: {source}");

        var requestedOut = GetArg(map, "out");
        var outZip = string.IsNullOrWhiteSpace(requestedOut)
            ? source.TrimEnd('\\', '/') + ".zip"
            : Path.GetFullPath(Environment.ExpandEnvironmentVariables(requestedOut.Trim().Trim('"')));
        if (!outZip.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) outZip += ".zip";

        var outDir = Path.GetDirectoryName(outZip);
        if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);
        UndoBridge.SnapshotBeforeWrite("files", $"Create zip {Path.GetFileName(outZip)}", outZip);

        if (Directory.Exists(source))
        {
            var srcNorm = source.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            if (outZip.StartsWith(srcNorm, StringComparison.OrdinalIgnoreCase))
                throw new Miss("Output .zip path cannot be inside the folder being zipped.");
            var tempZip = outZip + ".jarvis_tmp";
            if (File.Exists(tempZip)) File.Delete(tempZip);
            using (var archive = ZipFile.Open(tempZip, ZipArchiveMode.Create))
            {
                foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                {
                    ct.ThrowIfCancellationRequested();
                    var rel = Path.GetRelativePath(source, file).Replace('\\', '/');
                    archive.CreateEntryFromFile(file, rel, CompressionLevel.Optimal);
                }
            }
            File.Move(tempZip, outZip, overwrite: true);
        }
        else
        {
            var tempZip = outZip + ".jarvis_tmp";
            if (File.Exists(tempZip)) File.Delete(tempZip);
            using (var archive = ZipFile.Open(tempZip, ZipArchiveMode.Create))
            {
                archive.CreateEntryFromFile(source, Path.GetFileName(source), CompressionLevel.Optimal);
            }
            File.Move(tempZip, outZip, overwrite: true);
        }
        var size = new FileInfo(outZip).Length;
        return $"Created archive ({FileAutomation.FormatBytes(size)}): {outZip}";
    }

    private static string RunZipExtract(Dictionary<string, string> map, CancellationToken ct)
    {
        var zipRaw = GetArg(map, "path") ?? throw new Miss("Missing required argument 'path' (.zip file).");
        var zipPath = Path.GetFullPath(Environment.ExpandEnvironmentVariables(zipRaw.Trim().Trim('"')));
        if (!File.Exists(zipPath)) throw new Miss($"Archive not found: {zipPath}");

        var requestedOut = GetArg(map, "out");
        var destDir = string.IsNullOrWhiteSpace(requestedOut)
            ? Path.Combine(Path.GetDirectoryName(zipPath) ?? ".", Path.GetFileNameWithoutExtension(zipPath))
            : Path.GetFullPath(Environment.ExpandEnvironmentVariables(requestedOut.Trim().Trim('"')));
        if (FileAutomation.IsProtectedDirectory(destDir))
            throw new Miss($"Refusing to extract into protected system directory: {destDir}");

        var overwrite = IsTrue(map, "overwrite");
        Directory.CreateDirectory(destDir);

        int extracted = 0, skipped = 0;
        using (var archive = ZipFile.OpenRead(zipPath))
        {
            // Validate ALL entries for Zip-Slip BEFORE extracting anything.
            foreach (var entry in archive.Entries)
            {
                if (!FileAutomation.IsSafeZipEntryPath(destDir, entry.FullName, out _))
                    throw new Miss($"Blocked unsafe archive entry (Zip-Slip traversal): {entry.FullName}");
            }

            foreach (var entry in archive.Entries)
            {
                ct.ThrowIfCancellationRequested();
                FileAutomation.IsSafeZipEntryPath(destDir, entry.FullName, out var targetPath);
                if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                {
                    Directory.CreateDirectory(targetPath);
                    continue;
                }
                var parent = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                if (File.Exists(targetPath) && !overwrite)
                {
                    skipped++;
                    continue;
                }
                entry.ExtractToFile(targetPath, overwrite);
                extracted++;
            }
        }
        return $"Extracted {extracted} file(s) (skipped {skipped} existing) into: {destDir}";
    }

    private static string RunBulkRename(Dictionary<string, string> map)
    {
        var dir = RequireExistingDir(map, "path");
        if (FileAutomation.IsProtectedDirectory(dir))
            throw new Miss($"Refusing bulk_rename on protected system directory: {dir}");

        var find = GetArg(map, "find");
        var replace = map.TryGetValue("replace", out var repVal) ? repVal : "";
        var prefix = GetArg(map, "prefix");
        var suffix = GetArg(map, "suffix");
        var number = IsTrue(map, "number");
        var startAt = ParseInt(map, "start", 1);
        var useRegex = IsTrue(map, "regex");
        var apply = IsTrue(map, "apply");

        var names = Directory.EnumerateFiles(dir).Select(Path.GetFileName).Where(n => n is not null).Cast<string>().ToList();
        var plan = FileAutomation.PlanBulkRename(names, find, replace, prefix, suffix, number, startAt, useRegex);

        var sb = new StringBuilder();
        if (!apply)
        {
            sb.AppendLine($"Bulk rename DRY-RUN ({dir}): {plan.Changes.Count} change(s) planned (pass apply=true to execute)");
            foreach (var ch in plan.Changes.Take(25))
                sb.AppendLine($"  {ch.SourceName}  ->  {ch.TargetName}");
            if (plan.Changes.Count > 25) sb.AppendLine($"  ... (+{plan.Changes.Count - 25} more)");
            foreach (var w in plan.Warnings.Take(8)) sb.AppendLine($"  WARN: {w}");
            return sb.ToString().TrimEnd();
        }

        if (plan.Changes.Count == 0)
            return $"Bulk rename ({dir}): nothing to rename." + (plan.Warnings.Count > 0 ? $" Warnings: {string.Join(" | ", plan.Warnings.Take(4))}" : "");

        // Safe 2-pass rename using unique temp names so A->B / B->A cycles never collide.
        var staged = new List<(string TempPath, string FinalPath, string Src, string Dst)>();
        var movedPairs = new List<(string OldPath, string NewPath)>();
        int ok = 0, failed = 0;
        try
        {
            foreach (var ch in plan.Changes)
            {
                var srcPath = Path.Combine(dir, ch.SourceName);
                var tmpPath = Path.Combine(dir, $".jarvis_ren_{Guid.NewGuid():N}.tmp");
                var dstPath = Path.Combine(dir, ch.TargetName);
                File.Move(srcPath, tmpPath);
                staged.Add((tmpPath, dstPath, ch.SourceName, ch.TargetName));
            }
            foreach (var st in staged)
            {
                try
                {
                    File.Move(st.TempPath, st.FinalPath);
                    movedPairs.Add((Path.Combine(dir, st.Src), st.FinalPath));
                    ok++;
                }
                catch
                {
                    failed++;
                    try { File.Move(st.TempPath, Path.Combine(dir, st.Src)); } catch { }
                }
            }
        }
        catch (Exception ex)
        {
            // Roll back any staged moves that haven't finalized yet.
            foreach (var st in staged)
            {
                if (File.Exists(st.TempPath))
                    try { File.Move(st.TempPath, Path.Combine(dir, st.Src)); } catch { }
            }
            throw new Miss($"Bulk rename aborted and rolled back: {ex.Message}");
        }

        if (movedPairs.Count > 0)
            UndoBridge.RecordMoveBatch("files", $"Bulk rename in {Path.GetFileName(dir)} ({ok} files)", movedPairs);

        return $"Bulk rename applied ({dir}): {ok} renamed, {failed} failed{(plan.Warnings.Count > 0 ? $", {plan.Warnings.Count} warning(s)" : "")}.";
    }

    private static string RunOrganize(Dictionary<string, string> map)
    {
        var dir = RequireExistingDir(map, "path");
        if (FileAutomation.IsProtectedDirectory(dir))
            throw new Miss($"Refusing organize on protected system directory: {dir}");

        var apply = IsTrue(map, "apply");
        var names = Directory.EnumerateFiles(dir).Select(Path.GetFileName).Where(n => n is not null).Cast<string>().ToList();
        var plans = FileAutomation.PlanOrganize(names);
        var grouped = plans.GroupBy(p => p.Category, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).ToList();

        var sb = new StringBuilder();
        if (!apply)
        {
            sb.AppendLine($"Organize DRY-RUN ({dir}): {plans.Count} file(s) across {grouped.Count} category folder(s) (pass apply=true to execute)");
            foreach (var g in grouped)
                sb.AppendLine($"  {g.Key}: {g.Count()} file(s) (e.g. {string.Join(", ", g.Take(3).Select(x => x.SourceName))})");
            return sb.ToString().TrimEnd();
        }

        int moved = 0, skipped = 0;
        var movedPairs = new List<(string OldPath, string NewPath)>();
        foreach (var p in plans)
        {
            try
            {
                var srcPath = Path.Combine(dir, p.SourceName);
                if (!File.Exists(srcPath)) { skipped++; continue; }
                var catDir = Path.Combine(dir, p.Category);
                Directory.CreateDirectory(catDir);
                var dstPath = UniqueDestinationPath(catDir, p.SourceName);
                File.Move(srcPath, dstPath);
                movedPairs.Add((srcPath, dstPath));
                moved++;
            }
            catch
            {
                skipped++;
            }
        }
        if (movedPairs.Count > 0)
            UndoBridge.RecordMoveBatch("files", $"Organize {Path.GetFileName(dir)} ({moved} files)", movedPairs);
        return $"Organized ({dir}): moved {moved} file(s) into {grouped.Count} category folder(s), skipped {skipped}.";
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static string UniqueDestinationPath(string folder, string fileName)
    {
        var candidate = Path.Combine(folder, fileName);
        if (!File.Exists(candidate)) return candidate;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (int i = 2; i < 10_000; i++)
        {
            var next = Path.Combine(folder, $"{stem} ({i}){ext}");
            if (!File.Exists(next)) return next;
        }
        return Path.Combine(folder, $"{stem}_{Guid.NewGuid():N}{ext}");
    }

    private static IEnumerable<string> EnumerateFilesBounded(string root, int maxDepth, int cap, CancellationToken ct, out bool truncated)
    {
        var results = new List<string>();
        truncated = false;
        var stack = new Stack<(string Dir, int Depth)>();
        stack.Push((root, 1));
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (cur, depth) = stack.Pop();
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(cur); } catch { continue; }
            foreach (var f in files)
            {
                if (results.Count >= cap) { truncated = true; return results; }
                results.Add(f);
            }
            if (depth >= maxDepth) continue;
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(cur))
                {
                    var name = Path.GetFileName(sub);
                    if (name is ".git" or "node_modules" or "bin" or "obj") continue;
                    stack.Push((sub, depth + 1));
                }
            }
            catch { }
        }
        return results;
    }

    private static string RequireGit() =>
        FindOnPath("git.exe") ?? throw new Miss("Git is not installed or not found on PATH.");

    private static string? FindOnPath(string exeName)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim(), exeName);
                if (File.Exists(p)) return p;
            }
            catch { }
        }
        return null;
    }

    private static string RequireExistingDir(Dictionary<string, string> map, string key)
    {
        var raw = GetArg(map, key) ?? throw new Miss($"Missing required argument '{key}'.");
        var expanded = Path.GetFullPath(Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"')));
        if (!Directory.Exists(expanded)) throw new Miss($"Folder not found: {expanded}");
        return expanded;
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunGitAsync(string git, IReadOnlyList<string> args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = git,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi) ?? throw new Miss("Could not start git.");
        var outTask = proc.StandardOutput.ReadToEndAsync(ct);
        var errTask = proc.StandardError.ReadToEndAsync(ct);
        using var tCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        tCts.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            await proc.WaitForExitAsync(tCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw new Miss("git command timed out after 8s.");
        }
        return (proc.ExitCode, await outTask, await errTask);
    }

    private static Dictionary<string, string> ParseArgs(string? raw)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw)) return map;
        foreach (Match m in KvRx.Matches(raw))
        {
            var val = m.Groups[2].Success ? m.Groups[2].Value
                : m.Groups[3].Success ? m.Groups[3].Value
                : m.Groups[4].Value;
            map[m.Groups[1].Value] = val;
        }
        return map;
    }

    private static string? GetArg(Dictionary<string, string> map, string key) =>
        map.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;

    private static bool IsTrue(Dictionary<string, string> map, string key) =>
        GetArg(map, key) is { } v && (v.Equals("true", StringComparison.OrdinalIgnoreCase) || v.Equals("yes", StringComparison.OrdinalIgnoreCase) || v == "1");

    private static int ParseInt(Dictionary<string, string> map, string key, int fallback) =>
        GetArg(map, key) is { } s && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : fallback;

    private static string TrimCap(string s, int max) =>
        s.Length <= max ? s : s[..max] + "\n... (truncated)";
}
