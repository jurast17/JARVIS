using System.Net.Sockets;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace JARVIS.App;

/// <summary>
/// Zero-dependency native Windows app-context reader (UFO2-style).
/// Gives JARVIS instant structured context for File Explorer (exact folder path &amp; selected files),
/// Chromium browsers (active URL &amp; open tabs), OBS Studio (local WebSocket v5 availability),
/// and Microsoft Office documents — strictly timeout-guarded.
/// </summary>
internal static class NativeBridge
{
    private const int TimeoutMs = 180;
    private static readonly Lazy<UIA3Automation> BrowserUia = new(() =>
    {
        var uia = new UIA3Automation
        {
            ConnectionTimeout = TimeSpan.FromMilliseconds(120),
            TransactionTimeout = TimeSpan.FromMilliseconds(120),
        };
        return uia;
    });

    private static readonly HashSet<string> ChromiumBrowsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome.exe", "msedge.exe", "brave.exe", "vivaldi.exe", "opera.exe", "arc.exe", "comet.exe",
    };

    public static string? ReadContext(Front front)
    {
        if (front.Hwnd == 0 || string.IsNullOrEmpty(front.Exe)) return null;
        var exe = System.IO.Path.GetFileName(front.Exe).ToLowerInvariant();
        var isBrowser = ChromiumBrowsers.Contains(exe);
        if (!isBrowser && exe is not ("explorer.exe" or "obs64.exe" or "winword.exe" or "excel.exe" or "powerpnt.exe"))
            return null;

        try
        {
            var task = Task.Run(() => isBrowser
                ? ReadBrowser(front.Hwnd, front.Title)
                : exe switch
                {
                    "explorer.exe" => ReadExplorer(front.Hwnd),
                    "obs64.exe" => ReadObs(front.Title),
                    "winword.exe" => ReadOffice("Word", front.Title),
                    "excel.exe" => ReadOffice("Excel", front.Title),
                    "powerpnt.exe" => ReadOffice("PowerPoint", front.Title),
                    _ => null,
                });
            return task.Wait(TimeoutMs) ? task.Result : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadBrowser(nint hwnd, string title)
    {
        try
        {
            var uia = BrowserUia.Value;
            var root = uia.FromHandle(hwnd);
            if (root is null) return null;

            string? url = null;
            var editCond = new PropertyCondition(uia.PropertyLibrary.Element.ControlType, ControlType.Edit);
            foreach (var ed in root.FindAllDescendants(editCond).Take(8))
            {
                try
                {
                    var name = ed.Properties.Name.ValueOrDefault ?? "";
                    var aid = ed.Properties.AutomationId.ValueOrDefault ?? "";
                    var looksAddress = aid == "view_1012"
                        || name.Contains("address", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("адрес", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("url", StringComparison.OrdinalIgnoreCase);
                    if (!ed.Patterns.Value.TryGetPattern(out var vp)) continue;
                    var val = (vp.Value.ValueOrDefault ?? "").Trim();
                    if (val.Length == 0) continue;
                    if (looksAddress || val.Contains("://", StringComparison.Ordinal) || val.Contains('.', StringComparison.Ordinal))
                    {
                        url = val.Length > 140 ? val[..140] : val;
                        if (looksAddress) break;
                    }
                }
                catch { }
            }

            var tabs = new List<string>();
            var tabCond = new PropertyCondition(uia.PropertyLibrary.Element.ControlType, ControlType.TabItem);
            int idx = 0;
            foreach (var tab in root.FindAllDescendants(tabCond).Take(12))
            {
                try
                {
                    var name = (tab.Properties.Name.ValueOrDefault ?? "").Trim();
                    if (name.Length == 0) continue;
                    idx++;
                    var shortName = name.Length > 34 ? name[..34] + "..." : name;
                    bool active = false;
                    try
                    {
                        if (tab.Patterns.SelectionItem.TryGetPattern(out var sel))
                            active = sel.IsSelected.ValueOrDefault;
                    }
                    catch { }
                    tabs.Add(active ? $"[{idx}] {shortName} (active)" : $"[{idx}] {shortName}");
                }
                catch { }
            }

            if (url is null && tabs.Count == 0) return null;
            var parts = new List<string>(2);
            if (url is not null) parts.Add($"Browser URL: {url}");
            if (tabs.Count > 0) parts.Add($"Tabs ({tabs.Count}): {string.Join(", ", tabs)}");
            return string.Join(" | ", parts);
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadExplorer(nint hwnd)
    {
        object? shellObj = null;
        object? windowsObj = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType is null) return null;
            shellObj = Activator.CreateInstance(shellType);
            if (shellObj is null) return null;

            dynamic shell = shellObj;
            windowsObj = shell.Windows();
            dynamic windows = windowsObj;
            int count = (int)windows.Count;
            for (int i = 0; i < count; i++)
            {
                dynamic? win = null;
                try
                {
                    win = windows.Item(i);
                    if (win is null) continue;
                    long winHwnd = Convert.ToInt64(win.HWND);
                    if (winHwnd != (long)hwnd) continue;

                    string path = "";
                    try { path = (string?)win.Document?.Folder?.Self?.Path ?? ""; } catch { }
                    if (string.IsNullOrWhiteSpace(path))
                    {
                        try
                        {
                            var url = (string?)win.LocationURL ?? "";
                            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsFile)
                                path = uri.LocalPath;
                        }
                        catch { }
                    }

                    var selected = new List<string>();
                    try
                    {
                        dynamic? sel = win.Document?.SelectedItems();
                        if (sel is not null)
                        {
                            int selCount = Math.Min(10, (int)sel.Count);
                            for (int s = 0; s < selCount; s++)
                            {
                                dynamic item = sel.Item(s);
                                string name = (string?)item?.Name ?? "";
                                if (name.Length > 0) selected.Add(name);
                                ReleaseCom(item);
                            }
                            ReleaseCom(sel);
                        }
                    }
                    catch { }

                    if (string.IsNullOrWhiteSpace(path) && selected.Count == 0) return null;
                    var selText = selected.Count == 0
                        ? ""
                        : $" | Selected ({selected.Count}): {string.Join(", ", selected)}";
                    return $"Explorer folder: {path}{selText}";
                }
                catch { }
                finally { ReleaseCom(win); }
            }
        }
        catch { }
        finally
        {
            ReleaseCom(windowsObj);
            ReleaseCom(shellObj);
        }
        return null;
    }

    private static string? ReadObs(string title)
    {
        bool wsOpen = false;
        try
        {
            using var tcp = new TcpClient();
            var ar = tcp.BeginConnect("127.0.0.1", 4455, null, null);
            if (ar.AsyncWaitHandle.WaitOne(120) && tcp.Connected)
            {
                tcp.EndConnect(ar);
                wsOpen = true;
            }
        }
        catch { }
        return wsOpen
            ? $"OBS Studio active (WebSocket v5 ready on 127.0.0.1:4455). Window: {title}"
            : null;
    }

    private static string? ReadOffice(string app, string title) =>
        string.IsNullOrWhiteSpace(title) ? null : $"{app} document: {title}";

    private static void ReleaseCom(object? o)
    {
        try
        {
            if (o is not null && Marshal.IsComObject(o))
                Marshal.ReleaseComObject(o);
        }
        catch { }
    }
}
