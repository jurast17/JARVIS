using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Private local clipboard history ring (last 30 items: text, URLs, file lists, images).
/// Listens to WM_CLIPBOARDUPDATE on JARVIS's hidden message window and strictly skips password apps
/// as well as Windows clipboard privacy formats (<c>ExcludeClipboardContentFromMonitorProcessing</c>,
/// <c>CanIncludeInClipboardHistory</c>, and <c>Clipboard Viewer Ignore</c>).
/// </summary>
internal sealed class ClipboardMonitor
{
    private const string FormatExcludeMonitor = "ExcludeClipboardContentFromMonitorProcessing";
    private const string FormatCanIncludeHistory = "CanIncludeInClipboardHistory";
    private const string FormatViewerIgnore = "Clipboard Viewer Ignore";

    private static readonly Regex KvRx = new(@"([a-zA-Z_][a-zA-Z0-9_]*)\s*=\s*(?:""([^""]*)""|'([^']*)'|(\S+))", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private readonly Settings settings;
    private readonly Dispatcher ui;
    private readonly ClipboardRing ring = new(30);
    private readonly string imgDir = Path.Combine(Settings.LocalFolder, "clipboard");
    private int imageSeq = 1;
    private volatile bool suppressNext;
    private long suppressUntilTick;

    public int Count => ring.Count;
    public event Action? Changed;

    public IReadOnlyList<string> RecentPreviews(int max = 6) =>
        ring.List(Math.Clamp(max, 1, 30)).Select(e => e.Preview).ToList();

    public ClipboardMonitor(Settings settings, Dispatcher ui)
    {
        this.settings = settings;
        this.ui = ui;
        PruneOrphanedImagesOnStartup();
    }

    private void PruneOrphanedImagesOnStartup()
    {
        try
        {
            if (!Directory.Exists(imgDir)) return;
            var orphans = Directory.GetFiles(imgDir, "clip_*.png");
            if (orphans.Length == 0) return;
            _ = Task.Run(() =>
            {
                foreach (var path in orphans) DeleteQuiet(path);
            });
        }
        catch { }
    }

    private static bool IsExcludedByPrivacyFormat()
    {
        try
        {
            if (Clipboard.ContainsData(FormatExcludeMonitor) || Clipboard.ContainsData(FormatViewerIgnore))
                return true;

            if (Clipboard.ContainsData(FormatCanIncludeHistory))
            {
                var raw = Clipboard.GetData(FormatCanIncludeHistory);
                if (raw is MemoryStream ms)
                {
                    var bytes = ms.ToArray();
                    if (bytes.Length >= 4 && BitConverter.ToInt32(bytes, 0) == 0)
                        return true;
                }
                else if (raw is byte[] buf)
                {
                    if (buf.Length >= 4 && BitConverter.ToInt32(buf, 0) == 0)
                        return true;
                }
                else if (raw is int iv && iv == 0)
                {
                    return true;
                }
                else if (raw is uint uv && uv == 0)
                {
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    public void OnClipboardUpdate()
    {
        if (!settings.ClipboardHistoryEnabled) return;
        if (suppressNext) { suppressNext = false; return; }
        var until = Interlocked.Exchange(ref suppressUntilTick, 0);
        if (until > 0 && Environment.TickCount64 <= until) return;

        try
        {
            var front = Front.Current();
            if (front is not null && Safety.IsPasswordApp(front.Exe)) return;
            if (IsExcludedByPrivacyFormat()) return;
            var sourceApp = front?.Name ?? "";

            if (Clipboard.ContainsFileDropList())
            {
                var files = Clipboard.GetFileDropList();
                if (files is { Count: > 0 })
                {
                    var joined = string.Join("\n", files.Cast<string>());
                    var (_, evicted) = ring.Add(ClipboardKind.FilePaths, joined, null, sourceApp, DateTimeOffset.UtcNow);
                    DeleteQuiet(evicted);
                    Changed?.Invoke();
                    return;
                }
            }

            if (Clipboard.ContainsText())
            {
                var txt = Clipboard.GetText() ?? "";
                if (!string.IsNullOrWhiteSpace(txt))
                {
                    var clipped = Native.Prefix(txt, 16_000);
                    var kind = ClipboardRing.ClassifyText(clipped);
                    var (_, evicted) = ring.Add(kind, clipped, null, sourceApp, DateTimeOffset.UtcNow);
                    DeleteQuiet(evicted);
                    Changed?.Invoke();
                    return;
                }
            }

            if (Clipboard.ContainsImage())
            {
                var bmp = Clipboard.GetImage();
                if (bmp is not null)
                {
                    Directory.CreateDirectory(imgDir);
                    var imgPath = Path.Combine(imgDir, $"clip_{DateTime.Now:yyyyMMdd_HHmmss}_{imageSeq++}.png");
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bmp));
                    using (var fs = File.Create(imgPath))
                        encoder.Save(fs);
                    var (_, evicted) = ring.Add(ClipboardKind.Image, imgPath, imgPath, sourceApp, DateTimeOffset.UtcNow);
                    DeleteQuiet(evicted);
                    Changed?.Invoke();
                }
            }
        }
        catch { }
    }

    public void Clear()
    {
        var images = ring.Clear();
        foreach (var p in images) DeleteQuiet(p);
        Changed?.Invoke();
    }

    public async Task<string> RunToolAsync(string action, string args, CancellationToken ct)
    {
        var act = (action ?? "").Trim().ToLowerInvariant();
        var map = ParseArgs(args);

        switch (act)
        {
            case "list":
            {
                int max = map.TryGetValue("limit", out var l) && int.TryParse(l, out var n) ? n : 12;
                var items = ring.List(max);
                if (items.Count == 0) return "Clipboard history is empty.";
                var sb = new StringBuilder();
                foreach (var e in items)
                {
                    if (sb.Length > 0) sb.Append('\n');
                    var age = FormatAge(DateTimeOffset.UtcNow - e.CopiedUtc);
                    var src = string.IsNullOrWhiteSpace(e.SourceApp) ? "" : $" ({e.SourceApp})";
                    sb.Append($"#{e.Id} [{e.Kind}{src}, {age}]: {e.Preview}");
                }
                return sb.ToString();
            }
            case "search":
            {
                var q = map.TryGetValue("query", out var qv) ? qv : args.Trim().Trim('"');
                var items = ring.Search(q, 10);
                if (items.Count == 0) return $"No clipboard items matched '{q}'.";
                return string.Join("\n", items.Select(e => $"#{e.Id} [{e.Kind}]: {e.Preview}"));
            }
            case "get":
            {
                if (!TryGetId(map, args, out var id) || ring.Get(id) is not { } entry)
                    throw new Miss("Clipboard entry not found. Run apptool clipboard list first.");
                return entry.Kind == ClipboardKind.Image
                    ? $"#{entry.Id} [Image]: {entry.ImagePath}"
                    : $"#{entry.Id} [{entry.Kind}]:\n{Native.Prefix(entry.FullText, 2400)}";
            }
            case "paste":
            {
                if (!TryGetId(map, args, out var id) || ring.Get(id) is not { } entry)
                    throw new Miss("Clipboard entry not found. Run apptool clipboard list first.");
                await ui.InvokeAsync(() =>
                {
                    suppressNext = true;
                    try
                    {
                        if (entry.Kind == ClipboardKind.Image && !string.IsNullOrEmpty(entry.ImagePath) && File.Exists(entry.ImagePath))
                        {
                            var img = new BitmapImage();
                            img.BeginInit();
                            img.CacheOption = BitmapCacheOption.OnLoad;
                            img.UriSource = new Uri(entry.ImagePath);
                            img.EndInit();
                            img.Freeze();
                            Clipboard.SetImage(img);
                            PainterBridge.LastAttachedImagePath = entry.ImagePath;
                        }
                        else if (entry.Kind == ClipboardKind.FilePaths)
                        {
                            var col = new System.Collections.Specialized.StringCollection();
                            foreach (var p in entry.FullText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                                col.Add(p);
                            Clipboard.SetFileDropList(col);
                        }
                        else
                        {
                            Clipboard.SetText(entry.FullText);
                        }
                        // Suppress only the immediate async WM_CLIPBOARDUPDATE echo caused by our own Set* call.
                        Interlocked.Exchange(ref suppressUntilTick, Environment.TickCount64 + 800);
                    }
                    finally
                    {
                        suppressNext = false;
                    }
                });
                return $"Restored clipboard entry #{entry.Id} ({entry.Kind}) to the system clipboard.";
            }
            case "save_image":
            {
                ClipboardEntry? entry;
                if (TryGetId(map, args, out var id))
                    entry = ring.Get(id);
                else
                    entry = ring.List(30).FirstOrDefault(e => e.Kind == ClipboardKind.Image);
                if (entry is null || string.IsNullOrEmpty(entry.ImagePath) || !File.Exists(entry.ImagePath))
                    throw new Miss("No captured clipboard image found.");
                if (map.TryGetValue("out", out var outPath) && !string.IsNullOrWhiteSpace(outPath))
                {
                    string dest;
                    try
                    {
                        dest = Path.GetFullPath(Environment.ExpandEnvironmentVariables(outPath.Trim().Trim('"')));
                    }
                    catch (Exception e)
                    {
                        throw new Miss($"Invalid output path: {e.Message}");
                    }
                    var destDir = Path.GetDirectoryName(dest);
                    if (string.IsNullOrEmpty(destDir) || FileAutomation.IsProtectedDirectory(destDir))
                        throw new Miss($"Refusing to save clipboard image into protected or invalid directory: '{dest}'.");
                    Directory.CreateDirectory(destDir);
                    UndoBridge.SnapshotBeforeWrite("clipboard", $"Save clipboard image #{entry.Id}", dest);
                    File.Copy(entry.ImagePath, dest, overwrite: true);
                    return $"Saved clipboard image #{entry.Id} to {dest}";
                }
                return $"Clipboard image #{entry.Id} is saved at {entry.ImagePath}";
            }
            case "clear":
                Clear();
                return "Cleared clipboard history.";
            default:
                throw new Miss($"Unknown clipboard action '{act}'. Use list, search, get, paste, save_image, or clear.");
        }
    }

    private static bool TryGetId(Dictionary<string, string> map, string raw, out int id)
    {
        if (map.TryGetValue("id", out var s) && int.TryParse(s.TrimStart('#'), out id)) return true;
        return int.TryParse(raw.Trim().Trim('#'), out id);
    }

    private static string FormatAge(TimeSpan span) =>
        span.TotalSeconds < 60 ? $"{(int)Math.Max(1, span.TotalSeconds)}s ago"
        : span.TotalMinutes < 60 ? $"{(int)span.TotalMinutes}m ago"
        : $"{(int)span.TotalHours}h ago";

    private static void DeleteQuiet(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { if (File.Exists(path)) File.Delete(path); } catch { }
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
}
