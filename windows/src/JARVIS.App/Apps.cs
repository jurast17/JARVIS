using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.Json;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>One thing that open can start.</summary>
/// <param name="Kind">
/// lnk (a Start menu shortcut), url (an internet shortcut such as a Steam game), store (a packaged app by its AUMID),
/// apps (any other shell:AppsFolder entry: desktop apps, installed web apps), exe, or folder.
/// </param>
/// <param name="Exe">The program's file name for Safety, the AUMID for Store apps, null for a folder or when unknown.</param>
internal sealed record AppEntry(string Name, string Kind, string Target, string? Exe);

/// <summary>
/// Finds an installed app or a home folder by spoken name (the Windows twin of Apps in Input.swift).
/// Reads the Start menu shortcuts (.lnk and .url) of all users and this user, and every app in shell:AppsFolder
/// (Store apps, installed web apps, Steam games and desktop apps).
/// </summary>
internal sealed class Apps
{
    private readonly Dictionary<string, AppEntry> index = new();
    private readonly Dictionary<string, AppEntry> collapsed = new();
    private readonly HashSet<string> pinnedKeys = new();
    private FileSystemWatcher? dockWatcher;
    private System.Threading.Timer? dockDebounce;
    public List<string> Names { get; } = new();

    private static readonly Dictionary<string, string> Alias = new()
    {
        ["files"] = "file explorer", ["explorer"] = "file explorer", ["windows explorer"] = "file explorer", ["chrome"] = "google chrome",
        ["code"] = "visual studio code", ["vs code"] = "visual studio code", ["edge"] = "microsoft edge", ["word"] = "word", ["excel"] = "excel",
        ["powerpoint"] = "powerpoint", ["outlook"] = "outlook", ["cmd"] = "command prompt", ["control panel"] = "control panel",
        ["system settings"] = "settings", ["windows settings"] = "settings", ["store"] = "microsoft store", ["teams"] = "microsoft teams",
        ["cap cut"] = "capcut", ["capcat"] = "capcut", ["anti gravity"] = "antigravity", ["chat gpt"] = "chatgpt",
        // Ukrainian aliases
        ["капкат"] = "capcut", ["кепкат"] = "capcut", ["блокнот"] = "notepad", ["пейнт"] = "paint", ["малювалка"] = "paint",
        ["калькулятор"] = "calculator", ["провідник"] = "file explorer", ["файли"] = "file explorer",
        ["налаштування"] = "settings", ["браузер"] = "browser", ["телеграм"] = "telegram",
        ["хром"] = "google chrome", ["діскорд"] = "discord", ["спотіфай"] = "spotify",
        ["ютуб"] = "youtube", ["антігравіті"] = "antigravity", ["антигравіті"] = "antigravity",
        ["файндер"] = "finder", ["фіндер"] = "finder",
    };

    private static readonly string CachePath = Path.Combine(Settings.LocalFolder, "apps-cache.json");
    private static readonly JsonSerializerOptions CacheJson = new() { WriteIndented = false };
    private const int CacheVersion = 1;

    private sealed record AppsCacheDto(
        int Version,
        DateTimeOffset SavedUtc,
        Dictionary<string, AppEntry> Index,
        List<string> Names,
        List<string> PinnedKeys);

    /// <summary>Loads the warm disk cache (&lt;2 ms) so Engine can boot <c>agy acp</c> immediately while refreshing apps in background.</summary>
    public static Apps? TryLoadCached()
    {
        try
        {
            if (!File.Exists(CachePath)) return null;
            var raw = File.ReadAllText(CachePath);
            var dto = JsonSerializer.Deserialize<AppsCacheDto>(raw, CacheJson);
            if (dto is null || dto.Version != CacheVersion || dto.Index is null || dto.Index.Count == 0)
                return null;
            if (DateTimeOffset.UtcNow - dto.SavedUtc > TimeSpan.FromDays(7))
                return null;

            var apps = new Apps();
            foreach (var (k, v) in dto.Index)
            {
                if (string.IsNullOrWhiteSpace(k) || v is null) continue;
                apps.index[k] = v;
                var flat = k.Replace(" ", "");
                if (flat.Length > 0 && !apps.collapsed.ContainsKey(flat))
                    apps.collapsed[flat] = v;
            }
            if (dto.PinnedKeys is not null)
            {
                foreach (var pk in dto.PinnedKeys)
                    if (!string.IsNullOrWhiteSpace(pk)) apps.pinnedKeys.Add(pk);
            }
            if (dto.Names is not null)
            {
                foreach (var n in dto.Names)
                    if (!string.IsNullOrWhiteSpace(n)) apps.Names.Add(n);
            }
            apps.StartDockWatcher();
            return apps;
        }
        catch (Exception e)
        {
            Native.Log("apps cache load", e);
            return null;
        }
    }

    private void SaveCache()
    {
        try
        {
            AppsCacheDto dto;
            lock (index)
            {
                dto = new AppsCacheDto(
                    CacheVersion,
                    DateTimeOffset.UtcNow,
                    new Dictionary<string, AppEntry>(index),
                    Names.ToList(),
                    pinnedKeys.ToList());
            }
            var dir = Path.GetDirectoryName(CachePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = CachePath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(dto, CacheJson), new UTF8Encoding(false));
            File.Move(tmp, CachePath, true);
        }
        catch (Exception e) { Native.Log("apps cache save", e); }
    }

    /// <summary>Re-scans WacOS Dock, Taskbar, WacOS apps, Start menu, Desktop, AppsFolder, and App Paths on a fresh STA thread.</summary>
    public void Refresh() => RefreshAsync().GetAwaiter().GetResult();

    /// <summary>Async non-blocking full re-scan updating this index and refreshing <c>apps-cache.json</c>.</summary>
    public async Task RefreshAsync()
    {
        var fresh = await LoadAsync().ConfigureAwait(false);
        lock (index)
        {
            index.Clear();
            collapsed.Clear();
            pinnedKeys.Clear();
            Names.Clear();
            foreach (var (k, v) in fresh.index) index[k] = v;
            foreach (var (k, v) in fresh.collapsed) collapsed[k] = v;
            foreach (var k in fresh.pinnedKeys) pinnedKeys.Add(k);
            Names.AddRange(fresh.Names);
        }
        SaveCache();
    }

    /// <summary>Builds the index. Shell calls are made on one STA thread, the way the shell expects.</summary>
    public static Task<Apps> LoadAsync()
    {
        var done = new TaskCompletionSource<Apps>();
        var thread = new Thread(() =>
        {
            var apps = new Apps();
            try { apps.Load(); } catch (Exception e) { Native.Log("apps", e); }
            done.SetResult(apps);
        }) { IsBackground = true, Name = "JARVIS apps" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    private void Add(AppEntry e, bool shown = true, bool pinned = false)
    {
        var key = Router.Key(e.Name);
        if (key.Length == 0) return;
        // Pinned WacOS Dock/Taskbar/WacOS app entries stay protected and at the front of Names (inside MostApps = 150).
        if (!pinned && pinnedKeys.Contains(key)) return;
        // A shortcut knows its program, so it wins over the same name from the apps folder.
        if (!pinned && index.TryGetValue(key, out var old) && old.Kind == "lnk" && e.Kind != "lnk") return;
        index[key] = e;
        if (pinned) pinnedKeys.Add(key);
        var flat = key.Replace(" ", "");
        if (flat.Length > 0 && (pinned || !collapsed.TryGetValue(flat, out var oldFlat) || (e.Kind == "lnk" && oldFlat.Kind != "lnk")))
            collapsed[flat] = e;
        if (shown && !Names.Contains(e.Name)) Names.Add(e.Name);
    }

    private void Load()
    {
        // Load WacOS Dock, pinned Taskbar shortcuts, and WacOS built-in apps FIRST so they always rank inside Prompt.MostApps.
        LoadWacOsDock();
        LoadTaskbarPinned();
        LoadWacOsApps();

        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
        };
        foreach (var root in roots.Where(r => !string.IsNullOrEmpty(r) && Directory.Exists(r)))
        {
            var isDesktop = root.Contains("Desktop", StringComparison.OrdinalIgnoreCase);
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(root, "*.*", isDesktop ? SearchOption.TopDirectoryOnly : SearchOption.AllDirectories).ToList();
            }
            catch (Exception e) { Native.Log("start menu", e); continue; }
            foreach (var file in files)
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (Skip(name)) continue;
                if (file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    var target = Shortcut(file);
                    Add(new AppEntry(name, "lnk", file, target is null ? Path.GetFileName(file) : Path.GetFileName(target)));
                }
                // Steam, Epic and some installers put internet shortcuts (steam://rungameid/...) in the Start menu.
                // Plain web links (an installer's "Visit website") open by their exact name but stay out of the app list the AI sees.
                else if (file.EndsWith(".url", StringComparison.OrdinalIgnoreCase) && Link(file) is { } url)
                    Add(new AppEntry(name, "url", file, UrlShortcut.Program(url)), shown: !IsWeb(url.Scheme));
            }
        }
        foreach (var (name, id) in AppsFolder())
        {
            if (Skip(name) || Launch.IsWsaApp(id)) continue;
            // Packaged apps have an AUMID with "!". Every other id (a program path, a desktop app ID, an installed web
            // app such as Chrome._crx_..., a Steam link) opens through shell:AppsFolder\<id>.
            if (id.Contains('!')) Add(new AppEntry(name, "store", id, id));
            else if (!index.ContainsKey(Router.Key(name)))
                Add(new AppEntry(name, "apps", id, id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? Path.GetFileName(id) : null),
                    shown: !(Uri.TryCreate(id, UriKind.Absolute, out var u) && IsWeb(u.Scheme)));
        }
        if (!index.ContainsKey("file explorer")) Add(new AppEntry("File Explorer", "exe", "explorer.exe", "explorer.exe"));
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var (name, path) in new[]
        {
            ("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
            ("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
            ("Downloads", Path.Combine(home, "Downloads")),
            ("Pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
            ("Videos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)),
            ("Music", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)),
        })
            if (path.Length > 0) index[Router.Key(name)] = new AppEntry(name, "folder", path, null);
        if (index.TryGetValue("videos", out var videos)) index["movies"] = videos;
        if (Native.DefaultBrowser() is { } browser) index["browser"] = new AppEntry(Path.GetFileNameWithoutExtension(browser), "exe", browser, Path.GetFileName(browser));
        ScanAppPaths();
        foreach (var (k, v) in index.ToList())
        {
            var flat = k.Replace(" ", "");
            if (flat.Length > 0 && !collapsed.ContainsKey(flat)) collapsed[flat] = v;
        }
        SaveCache();
        StartDockWatcher();
    }

    private void StartDockWatcher()
    {
        if (dockWatcher is not null) return;
        try
        {
            var shellDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Shell");
            if (!Directory.Exists(shellDir)) return;
            dockWatcher = new FileSystemWatcher(shellDir, "dock.txt")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                EnableRaisingEvents = true,
            };
            FileSystemEventHandler onChange = (_, _) =>
            {
                dockDebounce?.Dispose();
                dockDebounce = new System.Threading.Timer(_ =>
                {
                    try { Refresh(); } catch (Exception e) { Native.Log("dock refresh", e); }
                }, null, 1500, Timeout.Infinite);
            };
            dockWatcher.Changed += onChange;
            dockWatcher.Created += onChange;
            dockWatcher.Renamed += (_, _) => onChange(this, new FileSystemEventArgs(WatcherChangeTypes.Changed, shellDir, "dock.txt"));
        }
        catch (Exception e) { Native.Log("dock watcher", e); }
    }

    private void LoadWacOsDock()
    {
        try
        {
            var dockPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Shell", "dock.txt");
            if (!File.Exists(dockPath)) return;
            foreach (var raw in File.ReadAllLines(dockPath))
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var cols = raw.Split('\t');
                if (cols.Length < 3) continue;
                var target = cols[1].Trim();
                var displayName = cols[2].Trim();
                var exeHint = cols.Length >= 4 ? cols[3].Trim() : "";
                if (string.IsNullOrWhiteSpace(displayName) || Skip(displayName)) continue;

                AppEntry? entry = null;
                if (target.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase))
                {
                    var id = target["shell:AppsFolder\\".Length..];
                    if (Launch.IsWsaApp(id)) continue;
                    var kind = id.Contains('!') ? "store" : "apps";
                    var exe = !string.IsNullOrEmpty(exeHint) ? Path.GetFileName(exeHint) : (id.Contains('!') ? id : null);
                    entry = new AppEntry(displayName, kind, id, exe);
                }
                else if (target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(target))
                {
                    var resolved = Shortcut(target) ?? (File.Exists(exeHint) ? exeHint : null);
                    entry = new AppEntry(displayName, "lnk", target, resolved is null ? Path.GetFileName(target) : Path.GetFileName(resolved));
                }
                else if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(target))
                {
                    entry = new AppEntry(displayName, "exe", target, Path.GetFileName(target));
                }
                else if (!string.IsNullOrEmpty(exeHint) && File.Exists(exeHint))
                {
                    entry = new AppEntry(displayName, "exe", exeHint, Path.GetFileName(exeHint));
                }

                if (entry is not null)
                    Add(entry, shown: true, pinned: true);
            }
        }
        catch (Exception e) { Native.Log("wacos dock", e); }
    }

    private void LoadTaskbarPinned()
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar");
            if (!Directory.Exists(dir)) return;
            foreach (var file in Directory.EnumerateFiles(dir, "*.lnk", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (Skip(name) || pinnedKeys.Contains(Router.Key(name))) continue;
                var target = Shortcut(file);
                Add(new AppEntry(name, "lnk", file, target is null ? Path.GetFileName(file) : Path.GetFileName(target)), shown: true, pinned: true);
            }
        }
        catch (Exception e) { Native.Log("taskbar pinned", e); }
    }

    private void LoadWacOsApps()
    {
        try
        {
            var binDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "WacOS", "bin");
            if (!Directory.Exists(binDir)) return;
            var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "WacOSShell.exe", "WacOSTitleBars.exe", "WacOSTroca.exe",
            };
            foreach (var exe in Directory.EnumerateFiles(binDir, "WacOS*.exe", SearchOption.TopDirectoryOnly))
            {
                var file = Path.GetFileName(exe);
                if (skip.Contains(file)) continue;
                var raw = Path.GetFileNameWithoutExtension(exe);
                if (raw.StartsWith("WacOS", StringComparison.OrdinalIgnoreCase)) raw = raw[5..];
                var friendly = raw switch
                {
                    "Finder" => "Finder",
                    "Settings" => "WacOS Settings",
                    "TextEdit" => "TextEdit",
                    "QuickTime" => "QuickTime",
                    "ActivityMonitor" => "Activity Monitor",
                    "ForceQuit" => "Force Quit",
                    "TimeMachine" => "Time Machine",
                    _ => raw,
                };
                if (string.IsNullOrWhiteSpace(friendly)) continue;
                Add(new AppEntry(friendly, "exe", exe, file), shown: true, pinned: true);
            }
        }
        catch (Exception e) { Native.Log("wacos apps", e); }
    }

    private void ScanAppPaths()
    {
        foreach (var hive in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
        {
            try
            {
                using var root = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths");
                if (root is null) continue;
                foreach (var subName in root.GetSubKeyNames())
                {
                    if (!subName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                    using var sub = root.OpenSubKey(subName);
                    var path = (sub?.GetValue(null) as string)?.Trim('"');
                    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) continue;
                    var appName = Path.GetFileNameWithoutExtension(subName);
                    var key = Router.Key(appName);
                    if (key.Length == 0 || index.ContainsKey(key) || Skip(appName)) continue;
                    Add(new AppEntry(appName, "exe", path, Path.GetFileName(path)), shown: false);
                }
            }
            catch (Exception e) { Native.Log("app paths", e); }
        }
    }

    private static bool IsWeb(string scheme) => scheme is "http" or "https";

    /// <summary>The address in a .url file, or null.</summary>
    private static Uri? Link(string file)
    {
        try { return new FileInfo(file).Length < 64_000 ? UrlShortcut.Parse(File.ReadAllText(file)) : null; }
        catch (Exception e) { Native.Log("url shortcut", e); return null; }
    }

    private static bool Skip(string name) =>
        name.Contains("uninstall", StringComparison.OrdinalIgnoreCase) || name.Contains("readme", StringComparison.OrdinalIgnoreCase);

    /// <summary>"Find" may still become "Find My Device".</summary>
    public bool Grows(string spoken) { var key = Router.Key(spoken); return index.Keys.Any(k => k.StartsWith(key + " ", StringComparison.Ordinal)); }

    /// <summary><c>Exact</c> is false when only a partial or fuzzy match succeeded.</summary>
    public (AppEntry Entry, bool Exact)? Find(string spoken)
    {
        var key = Router.Key(spoken).Replace(" folder", "").Replace(" app", "").Trim();
        if (key.Length == 0) return null;
        lock (index)
        {
            var hasAlias = Alias.TryGetValue(key, out var a);
            var aliased = hasAlias ? a! : key;
            var hasExact = index.TryGetValue(key, out var exactHit);
            // Pinned items or native desktop .lnk/.exe matches beat alias; otherwise prefer alias so desktop apps win over store/wrapper entries.
            if (hasExact && (pinnedKeys.Contains(key) || exactHit!.Kind is "lnk" or "exe" || !hasAlias))
                return (exactHit!, true);
            if (hasAlias && index.TryGetValue(aliased, out var hit)) return (hit, true);
            if (hasExact) return (exactHit!, true);
            var flat = aliased.Replace(" ", "");
            if (flat.Length > 0 && collapsed.TryGetValue(flat, out var flatHit)) return (flatHit, true);

            // Prefix match ("find" -> "find my device")
            var close = index.Where(p => p.Key.StartsWith(aliased + " ", StringComparison.Ordinal)).Select(p => p.Value).Distinct().ToList();
            if (close.Count == 1) return (close[0], false);

            // All spoken words contained in entry key
            var words = aliased.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length > 0)
            {
                var tokenHits = index.Where(p => words.All(w => p.Key.Contains(w, StringComparison.Ordinal)))
                    .Select(p => p.Value).Distinct().ToList();
                if (tokenHits.Count == 1) return (tokenHits[0], false);
            }

            // Single-character typo tolerance for speech recognition ("capcat" -> "capcut")
            if (flat.Length >= 5)
            {
                var fuzzy = collapsed
                    .Where(p => Math.Abs(p.Key.Length - flat.Length) <= 1 && EditDistanceAtMost1(p.Key, flat))
                    .Select(p => p.Value).Distinct().ToList();
                if (fuzzy.Count == 1) return (fuzzy[0], false);
            }
            return null;
        }
    }

    private static bool EditDistanceAtMost1(string a, string b)
    {
        if (a == b) return true;
        int la = a.Length, lb = b.Length;
        if (Math.Abs(la - lb) > 1) return false;
        int i = 0, j = 0, edits = 0;
        while (i < la && j < lb)
        {
            if (a[i] == b[j]) { i++; j++; continue; }
            if (++edits > 1) return false;
            if (la > lb) i++;
            else if (lb > la) j++;
            else { i++; j++; }
        }
        return edits + (la - i) + (lb - j) <= 1;
    }

    /// <summary>
    /// Opens or brings forward the app, and returns once it is in front (or after three seconds). Returns at once when
    /// the app is already the front app.
    /// </summary>
    public async Task Open(AppEntry e, CancellationToken token)
    {
        if (Front.Current() is { } current && Launch.AlreadyFront(e.Kind, e.Exe, current.Exe)) return;
        var before = Native.GetForegroundWindow();
        int? pid = null;
        // Like the Mac, an app that runs already comes to the front instead of starting again. Folders always open.
        if (e.Kind is not ("folder" or "store" or "url") && Running(e.Exe) is { } window) Native.Raise(window);
        else if (e.Kind == "store") pid = Activate(e.Target);
        else pid = Shell(e.Kind == "apps" ? "shell:AppsFolder\\" + e.Target : e.Target);
        var clock = Stopwatch.StartNew();
        long raised = 0;
        nint checkedWindow = 0;
        while (clock.ElapsedMilliseconds < 6000)
        {
            token.ThrowIfCancellationRequested();
            var now = Front.Current();
            // Each new front window is judged once; the process tree is read only then.
            if (now is not null && now.Hwnd != before && now.Hwnd != checkedWindow)
            {
                checkedWindow = now.Hwnd;
                if (Launch.Arrived(e.Kind, e.Exe, pid, now.Exe, pid is null ? Array.Empty<int>() : Lineage(now))) return;
            }
            // Windows may start the app behind the front one. Bring its window up once it is there.
            if (clock.ElapsedMilliseconds - raised >= 200)
            {
                raised = clock.ElapsedMilliseconds;
                if (Running(e.Exe) is { } w && w != Native.GetForegroundWindow()) Native.Raise(w);
            }
            await Task.Delay(20, token);
        }
    }

    /// <summary>Starts an app minimized/in the background without covering the active window or moving the mouse cursor.</summary>
    public async Task OpenBackground(AppEntry e, CancellationToken token)
    {
        var previousFg = Native.GetForegroundWindow();
        if (e.Kind is not ("folder" or "store" or "url") && Running(e.Exe) is not null) return;
        if (e.Kind == "store")
        {
            Activate(e.Target);
        }
        else
        {
            var target = e.Kind == "apps" ? "shell:AppsFolder\\" + e.Target : e.Target;
            try
            {
                using var _ = Process.Start(new ProcessStartInfo(target)
                {
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Minimized,
                });
            }
            catch (Exception ex) { Native.Log("shell bg", ex); throw new Miss("Windows could not open that."); }
        }
        var clock = Stopwatch.StartNew();
        bool minimized = false;
        while (clock.ElapsedMilliseconds < 1800)
        {
            token.ThrowIfCancellationRequested();
            var fg = Native.GetForegroundWindow();
            if (fg != 0 && fg != previousFg)
            {
                Native.ShowWindow(fg, Native.SW_SHOWMINNOACTIVE);
                if (previousFg != 0 && Native.IsWindow(previousFg))
                    Native.Raise(previousFg);
                minimized = true;
            }
            else if (minimized)
            {
                return;
            }
            await Task.Delay(40, token);
        }
    }

    /// <summary>The main window of a running copy of this program.</summary>
    private static nint? Running(string? exe)
    {
        if (exe is null || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || exe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) || Launch.IsStub(exe)) return null;
        try
        {
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
                using (p) if (p.MainWindowHandle != 0 && Native.IsWindowVisible(p.MainWindowHandle)) return p.MainWindowHandle;
        }
        catch (Exception e) { Native.Log("running", e); }
        return null;
    }

    /// <summary>
    /// Opens a file, folder, shortcut or web address the way a double click would. Returns the started process's ID
    /// when Windows reports one (programs and most shortcuts; not addresses or apps that hand off to a running copy).
    /// </summary>
    public static int? Shell(string target)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            try { return p?.Id; } catch (InvalidOperationException) { return null; }
        }
        catch (Exception e) { Native.Log("shell", e); throw new Miss("Windows could not open that."); }
    }

    // ---- the process tree ----------------------------------------------------------------------------------------

    /// <summary>The front window's process and app process, then their parents up to six levels, nearest first.</summary>
    private static List<int> Lineage(Front f)
    {
        var list = new List<int>();
        var parents = Parents();
        foreach (var start in new[] { f.Pid, f.AppPid }.Distinct())
        {
            var pid = start;
            for (int depth = 0; depth < 7 && pid > 4 && !list.Contains(pid); depth++)
            {
                list.Add(pid);
                if (!parents.TryGetValue(pid, out pid)) break;
            }
        }
        return list;
    }

    private const uint TH32CS_SNAPPROCESS = 0x2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public nint th32DefaultHeapID;      // ULONG_PTR
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(nint snapshot, ref PROCESSENTRY32W entry);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(nint snapshot, ref PROCESSENTRY32W entry);

    /// <summary>Process ID to parent process ID, from one snapshot of all processes.</summary>
    private static Dictionary<int, int> Parents()
    {
        var map = new Dictionary<int, int>();
        var snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == -1 || snap == 0) return map;
        try
        {
            var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            for (var ok = Process32FirstW(snap, ref entry); ok; ok = Process32NextW(snap, ref entry))
                map[(int)entry.th32ProcessID] = (int)entry.th32ParentProcessID;
        }
        catch (Exception e) { Native.Log("process tree", e); }
        finally { Native.CloseHandle(snap); }
        return map;
    }

    // ---- COM by hand -------------------------------------------------------------------------------------------

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(nint pbc, ref Guid bhid, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
        void GetParent(out IShellItem parent);
        void GetDisplayName(uint sigdn, out nint name);
        void GetAttributes(uint mask, out uint attributes);
        void Compare(IShellItem other, uint hint, out int order);
    }

    [ComImport, Guid("70629033-e363-4a28-a567-0db78006e6d7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumShellItems
    {
        [PreserveSig] int Next(uint count, out IShellItem item, out uint fetched);
        void Skip(uint count);
        void Reset();
        void Clone(out IEnumShellItems copy);
    }

    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        void ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, [MarshalAs(UnmanagedType.LPWStr)] string? arguments, int options, out uint processId);
        void ActivateForFile([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, nint itemArray, [MarshalAs(UnmanagedType.LPWStr)] string verb, out uint processId);
        void ActivateForProtocol([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, nint itemArray, out uint processId);
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, nint findData, uint flags);
    }

    [DllImport("shell32.dll", PreserveSig = false)]
    private static extern void SHGetKnownFolderItem(ref Guid folder, uint flags, nint token, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object item);

    private static readonly Guid AppsFolderId = new("1e87508d-89c2-42f0-8a7e-645a0f50ca58");
    private static readonly Guid EnumItems = new("94f60519-2850-4924-aa5a-d15e84868039");
    private static readonly Guid ShellLinkClass = new("00021401-0000-0000-C000-000000000046");
    private static readonly Guid ActivationManagerClass = new("45BA127D-10A8-46EA-8AB7-56EA9078943C");
    private const uint SIGDN_NORMALDISPLAY = 0, SIGDN_PARENTRELATIVEPARSING = 0x80018001;

    /// <summary>The program a shortcut starts, or null (for example an installer-advertised shortcut).</summary>
    private static string? Shortcut(string file)
    {
        object? link = null;
        try
        {
            link = Activator.CreateInstance(Type.GetTypeFromCLSID(ShellLinkClass)!);
            ((IPersistFile)link!).Load(file, 0);
            var sb = new StringBuilder(1024);
            ((IShellLinkW)link).GetPath(sb, sb.Capacity, 0, 0);
            var path = sb.ToString();
            return path.Length > 0 ? path : null;
        }
        catch (Exception e) { Native.Log("shortcut", e); return null; }
        finally { if (link is not null) Marshal.ReleaseComObject(link); }
    }

    private static string? Name(IShellItem item, uint kind)
    {
        try
        {
            item.GetDisplayName(kind, out var p);
            try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); }
        }
        catch (Exception e) { Native.Log("display name", e); return null; }
    }

    /// <summary>Every app in shell:AppsFolder: its shown name and its parsing name (the AUMID for Store apps).</summary>
    private static List<(string Name, string Id)> AppsFolder()
    {
        var list = new List<(string, string)>();
        try
        {
            var folder = AppsFolderId; var shellItem = typeof(IShellItem).GUID;
            SHGetKnownFolderItem(ref folder, 0, 0, ref shellItem, out var o);
            var root = (IShellItem)o;
            var bhid = EnumItems; var iid = typeof(IEnumShellItems).GUID;
            root.BindToHandler(0, ref bhid, ref iid, out var e);
            var items = (IEnumShellItems)e;
            while (items.Next(1, out var item, out var fetched) == 0 && fetched == 1)
            {
                if (Name(item, SIGDN_NORMALDISPLAY) is { Length: > 0 } name && Name(item, SIGDN_PARENTRELATIVEPARSING) is { Length: > 0 } id) list.Add((name, id));
                Marshal.ReleaseComObject(item);
                if (list.Count > 2000) break;
            }
            Marshal.ReleaseComObject(items);
            Marshal.ReleaseComObject(root);
        }
        catch (Exception ex) { Native.Log("apps folder", ex); }
        return list;
    }

    /// <summary>Starts a Store app by its AUMID and returns its process ID.</summary>
    private static int? Activate(string aumid)
    {
        object? manager = null;
        try
        {
            manager = Activator.CreateInstance(Type.GetTypeFromCLSID(ActivationManagerClass)!);
            ((IApplicationActivationManager)manager!).ActivateApplication(aumid, null, 0, out var pid);
            return (int)pid;
        }
        catch (Exception e)
        {
            Native.Log("activate", e);
            // The shell can start it too.
            Shell("shell:AppsFolder\\" + aumid);
            return null;
        }
        finally { if (manager is not null) Marshal.ReleaseComObject(manager); }
    }
}
