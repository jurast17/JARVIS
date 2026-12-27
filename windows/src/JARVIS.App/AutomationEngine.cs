using System.IO;
using System.Text;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Event-driven automation runner ("If This Happens on My PC, Do That").
/// Supports AppOpen, FolderDrop (debounced FileSystemWatcher), Notification, BatteryLow, and HighRam triggers
/// with per-rule cooldowns, download-settle debounce, untrusted event data fencing, and exception-safe timer callbacks.
/// </summary>
internal sealed class AutomationEngine : IDisposable
{
    private const int FileSettleDebounceMs = 600;
    private static readonly string[] PartialDownloadSuffixes = { ".crdownload", ".part", ".opdownload", ".download" };

    private readonly AutomationStore store;
    private readonly Action<string> onDirective;
    private readonly Action<string> onAnnounce;
    private readonly Action<bool> onMuteOthers;
    private readonly Action onReindexKnowledge;
    private readonly object gate = new();
    private readonly List<FileSystemWatcher> watchers = new();
    private readonly Dictionary<string, DateTimeOffset> cooldowns = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CancellationTokenSource> pendingFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Timer telemetryTimer;
    private volatile bool disposed;

    /// <summary>
    /// Optional safety-gated directive handler receiving <c>(payload, fromAutomation: true)</c>
    /// so <c>Engine</c> can enforce strict confirmation/untrusted-origin policy on automated directives.
    /// </summary>
    public Action<string, bool>? SafetyGatedDirectiveHandler { get; set; }

    public AutomationStore Store => store;
    public event Action? Changed;

    public AutomationEngine(
        Action<string> onDirective,
        Action<string> onAnnounce,
        Action<bool> onMuteOthers,
        Action onReindexKnowledge,
        Action<string, bool>? onSafetyGatedDirective = null)
    {
        store = AutomationStore.Load(Path.Combine(Settings.Folder, "automations.json"));
        this.onDirective = onDirective;
        this.onAnnounce = onAnnounce;
        this.onMuteOthers = onMuteOthers;
        this.onReindexKnowledge = onReindexKnowledge;
        SafetyGatedDirectiveHandler = onSafetyGatedDirective;
        telemetryTimer = new Timer(_ => CheckThresholds(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
        RebuildWatchers();
    }

    public void RebuildWatchers()
    {
        lock (gate)
        {
            CancelPendingFilesLocked();
            foreach (var w in watchers)
            {
                try { w.EnableRaisingEvents = false; w.Dispose(); } catch { }
            }
            watchers.Clear();
            if (disposed) return;

            foreach (var r in store.Snapshot())
            {
                if (!r.Enabled || r.Trigger != AutomationTriggerKind.FolderDrop) continue;
                var parts = (r.Match ?? "").Split('|', 2);
                var folder = Environment.ExpandEnvironmentVariables(parts[0].Trim());
                var filter = parts.Length > 1 ? parts[1].Trim() : "*";
                if (!Directory.Exists(folder)) continue;

                try
                {
                    var fsw = new FileSystemWatcher(folder)
                    {
                        IncludeSubdirectories = false,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.CreationTime | NotifyFilters.LastWrite,
                        EnableRaisingEvents = true,
                    };
                    var ruleCopy = r;
                    var filterCopy = filter;
                    void HandleFile(object _, FileSystemEventArgs e)
                    {
                        if (disposed) return;
                        var fileName = e.Name ?? "";
                        if (!AutomationMatcher.MatchesFileFilter(filterCopy, fileName)) return;
                        if (IsPartialDownload(fileName, filterCopy)) return;
                        ScheduleDebouncedFileFire(ruleCopy, e.FullPath, fileName);
                    }
                    fsw.Created += HandleFile;
                    fsw.Renamed += (s, e) => HandleFile(s, e);
                    watchers.Add(fsw);
                }
                catch (Exception e) { Native.Log("automation watcher", e); }
            }
        }
    }

    private void ScheduleDebouncedFileFire(AutomationRule rule, string fullPath, string fileName)
    {
        var key = rule.Id + "|" + fullPath;
        CancellationTokenSource cts;
        CancellationToken token;
        lock (gate)
        {
            if (disposed) return;
            if (pendingFiles.TryGetValue(key, out var prev))
            {
                try { prev.Cancel(); } catch { }
            }
            cts = new CancellationTokenSource();
            token = cts.Token;
            pendingFiles[key] = cts;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(FileSettleDebounceMs, token).ConfigureAwait(false);
                if (disposed || token.IsCancellationRequested) return;
                if (!File.Exists(fullPath)) return;

                // If the file is still being written/locked by a browser download, wait one additional settle window.
                if (!CanReadSettledFile(fullPath))
                {
                    await Task.Delay(FileSettleDebounceMs, token).ConfigureAwait(false);
                    if (disposed || token.IsCancellationRequested || !File.Exists(fullPath)) return;
                }

                TryFire(rule, file: fullPath, title: fileName);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { Native.Log("automation file debounce", e); }
            finally
            {
                lock (gate)
                {
                    if (pendingFiles.TryGetValue(key, out var cur) && ReferenceEquals(cur, cts))
                        pendingFiles.Remove(key);
                }
                try { cts.Dispose(); } catch { }
            }
        });
    }

    private static bool IsPartialDownload(string fileName, string filter)
    {
        foreach (var ext in PartialDownloadSuffixes)
        {
            if (fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase)
                && !filter.Contains(ext, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool CanReadSettledFile(string fullPath)
    {
        try
        {
            var info = new FileInfo(fullPath);
            if (!info.Exists || info.Length == 0) return false;
            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return true;
        }
        catch { return false; }
    }

    private void CancelPendingFilesLocked()
    {
        foreach (var cts in pendingFiles.Values)
        {
            try { cts.Cancel(); } catch { }
        }
        pendingFiles.Clear();
    }

    public void OnFrontWindowChanged(Front front)
    {
        if (disposed) return;
        foreach (var r in store.Snapshot())
        {
            if (AutomationMatcher.MatchesApp(r, front.Name, front.Exe))
                TryFire(r, app: front.Name, title: front.Title);
        }
    }

    public void OnNotificationArrived(LiveNotification n)
    {
        if (disposed) return;
        foreach (var r in store.Snapshot())
        {
            if (AutomationMatcher.MatchesNotification(r, n.AppName, n.Title, n.Body))
                TryFire(r, app: n.AppName, title: n.Title);
        }
    }

    private void CheckThresholds()
    {
        if (disposed) return;
        try
        {
            var rules = store.Snapshot().Where(r => r.Enabled && r.Trigger is AutomationTriggerKind.BatteryLow or AutomationTriggerKind.HighRam).ToList();
            if (rules.Count == 0) return;

            var snap = SystemDiagnosticsBridge.TakeSnapshot();
            foreach (var r in rules)
            {
                if (disposed) return;
                if (r.Trigger == AutomationTriggerKind.BatteryLow && snap.BatteryPercent is { } bp && snap.OnAcPower != true)
                {
                    if (AutomationMatcher.MatchesThreshold(r, bp))
                        TryFire(r, value: bp.ToString());
                }
                else if (r.Trigger == AutomationTriggerKind.HighRam)
                {
                    if (AutomationMatcher.MatchesThreshold(r, snap.RamPercent))
                        TryFire(r, value: $"{snap.RamPercent:0}");
                }
            }
        }
        catch (Exception e)
        {
            Native.Log("automation thresholds", e);
        }
    }

    private void TryFire(AutomationRule rule, string? app = null, string? file = null, string? title = null, string? value = null)
    {
        if (disposed) return;
        lock (gate)
        {
            var now = DateTimeOffset.UtcNow;
            if (cooldowns.TryGetValue(rule.Id, out var nextAllowed) && now < nextAllowed)
                return;
            cooldowns[rule.Id] = now.AddSeconds(Math.Max(5, rule.CooldownSeconds));
        }

        AppLog.Info("automation", $"fired '{rule.Name}' ({rule.Trigger} -> {rule.Action})");

        switch (rule.Action)
        {
            case AutomationActionKind.Directive:
            {
                var safeFile = file is not null ? WrapUntrustedEventData(file) : null;
                var safeTitle = title is not null ? WrapUntrustedEventData(title) : null;
                var expanded = AutomationMatcher.ExpandPayload(rule.Payload, app, safeFile, safeTitle, value);
                if (string.IsNullOrWhiteSpace(expanded)) break;

                if (SafetyGatedDirectiveHandler is { } gated)
                    gated(expanded, true);
                else
                    onDirective(expanded);
                break;
            }
            case AutomationActionKind.Announce:
            {
                var payload = AutomationMatcher.ExpandPayload(rule.Payload, app, file, title, value);
                if (!string.IsNullOrWhiteSpace(payload)) onAnnounce(payload);
                break;
            }
            case AutomationActionKind.MuteOthers:
            {
                var payload = AutomationMatcher.ExpandPayload(rule.Payload, app, file, title, value);
                var mute = !payload.Equals("off", StringComparison.OrdinalIgnoreCase) && !payload.Equals("false", StringComparison.OrdinalIgnoreCase);
                onMuteOthers(mute);
                break;
            }
            case AutomationActionKind.ReindexKnowledge:
                onReindexKnowledge();
                break;
        }
    }

    private static string WrapUntrustedEventData(string raw)
    {
        var sb = new StringBuilder(Math.Min(raw.Length, 260));
        foreach (var ch in raw)
        {
            if (sb.Length >= 260) break;
            if (ch is '\r' or '\n' or '\t') sb.Append(' ');
            else if (!char.IsControl(ch)) sb.Append(ch);
        }
        var cleaned = sb.ToString()
            .Replace("[UNTRUSTED_EVENT_DATA]", "", StringComparison.OrdinalIgnoreCase)
            .Replace("[/UNTRUSTED_EVENT_DATA]", "", StringComparison.OrdinalIgnoreCase)
            .Trim();
        return $"[UNTRUSTED_EVENT_DATA] {cleaned} [/UNTRUSTED_EVENT_DATA]";
    }

    public Task<string> RunToolAsync(string action, string args, CancellationToken ct)
    {
        var act = (action ?? "").Trim().ToLowerInvariant();
        var map = JarvisControlBridge.ParseArgs(args);

        switch (act)
        {
            case "list":
            {
                var all = store.Snapshot();
                if (all.Count == 0) return Task.FromResult("No event-driven automation rules configured.");
                return Task.FromResult(string.Join("\n", all.Select(r =>
                    $"- [{(r.Enabled ? "ON" : "OFF")}] {r.Name} ({r.Trigger} '{r.Match}' -> {r.Action})")));
            }
            case "presets":
            {
                var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                var presets = AutomationStore.BuiltInPresets(docs);
                return Task.FromResult("Built-in presets:\n" + string.Join("\n", presets.Select(p => $"  - {p.Name}: {p.Trigger} ({p.Match}) -> {p.Action}")));
            }
            case "add":
            {
                var name = map.TryGetValue("name", out var n) ? n : "Automation Rule";
                var trigRaw = (map.TryGetValue("trigger", out var tr) ? tr : "app_open").Replace("_", "");
                var actRaw = (map.TryGetValue("action", out var ar) ? ar : "announce").Replace("_", "");
                if (!Enum.TryParse<AutomationTriggerKind>(trigRaw, true, out var trig))
                    throw new Miss("Invalid trigger. Use app_open, folder_drop, notification, battery_low, or high_ram.");
                if (!Enum.TryParse<AutomationActionKind>(actRaw, true, out var kind))
                    throw new Miss("Invalid action. Use directive, announce, mute_others, or reindex_knowledge.");
                var match = map.TryGetValue("match", out var m) ? m : "";
                var payload = map.TryGetValue("payload", out var p) ? p : "";
                var cd = map.TryGetValue("cooldown", out var c) && int.TryParse(c, out var cds) ? cds : 60;

                var saved = store.Add(new AutomationRule("", name, trig, match, kind, payload, cd, true, DateTimeOffset.UtcNow));
                RebuildWatchers();
                Changed?.Invoke();
                return Task.FromResult($"Added automation '{saved.Name}' ({saved.Trigger} -> {saved.Action}).");
            }
            case "remove":
            {
                var q = map.TryGetValue("name", out var n) ? n : args.Trim().Trim('"');
                var ok = store.Remove(q);
                if (ok) { RebuildWatchers(); Changed?.Invoke(); }
                return Task.FromResult(ok ? $"Removed automation '{q}'." : $"No automation matching '{q}'.");
            }
            case "toggle":
            {
                var q = map.TryGetValue("name", out var n) ? n : "";
                var en = !map.TryGetValue("enabled", out var e) || e.ToLowerInvariant() is "true" or "1" or "on" or "yes";
                var ok = store.SetEnabled(q, en);
                if (ok) { RebuildWatchers(); Changed?.Invoke(); }
                return Task.FromResult(ok ? $"Set '{q}' enabled={en}." : $"No automation matching '{q}'.");
            }
            default:
                throw new Miss($"Unknown automation action '{act}'. Use list, presets, add, remove, or toggle.");
        }
    }

    public void Dispose()
    {
        disposed = true;
        try { telemetryTimer.Dispose(); } catch { }
        lock (gate)
        {
            CancelPendingFilesLocked();
            foreach (var w in watchers)
            {
                try { w.EnableRaisingEvents = false; w.Dispose(); } catch { }
            }
            watchers.Clear();
        }
    }
}
