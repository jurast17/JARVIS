using System.Net.Sockets;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using JARVIS.Core;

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
        var isPhotoshop = exe is "photoshop.exe" or "photoshopbeta.exe";
        var isIllustrator = exe == "illustrator.exe";
        var isPhotoApp = isPhotoshop
            || exe is "lightroom.exe" or "lightroomcc.exe" or "affinityphoto2.exe" or "photo.exe" or "gimp-2.10.exe" or "gimp-3.0.exe" or "paintdotnet.exe";
        var isVideoApp = exe is "capcut.exe" or "afterfx.exe" or "adobe premiere pro.exe" or "resolve.exe" or "kdenlive.exe" or "shotcut.exe";
        var is3dApp = exe is "blender.exe" or "unity.exe" or "unrealeditor.exe" or "ue4editor.exe" or "fusion360.exe" or "inventor.exe" or "acad.exe" or "sldworks.exe" or "freecad.exe" or "openscad.exe" or "rhino.exe" or "kicad.exe" or "eeschema.exe" or "pcbnew.exe" or "gerbview.exe" or "pl_editor.exe";
        var isDrawApp = isIllustrator
            || exe is "mspaint.exe" or "inkscape.exe" or "krita.exe" or "designer.exe" or "affinitydesigner2.exe" or "figma.exe" or "canva.exe" or "artcraft.exe";
        var isOfficeApp = exe is "winword.exe" or "excel.exe" or "powerpnt.exe" or "obsidian.exe" or "notion.exe" or "soffice.bin";
        var isAudioApp = exe is "fl64.exe" or "fl.exe" or "audacity.exe" or "reaper.exe";
        var isDevApp = exe is "code.exe" or "cursor.exe" or "windsurf.exe" or "vscodium.exe"
            or "rider64.exe" or "pycharm64.exe" or "idea64.exe" or "webstorm64.exe" or "clion64.exe" or "goland64.exe"
            or "windowsterminal.exe" or "wt.exe";
        var isCommsApp = exe is "telegram.exe" or "discord.exe" or "slack.exe";
        if (!isBrowser && !isPhotoApp && !isVideoApp && !is3dApp && !isDrawApp && !isOfficeApp && !isAudioApp && !isDevApp && !isCommsApp && exe is not ("explorer.exe" or "obs64.exe"))
            return null;

        try
        {
            var timeout = (isPhotoshop || isIllustrator || isOfficeApp) ? 220 : TimeoutMs;
            var task = Task.Run(() => isBrowser
                ? ReadBrowser(front.Hwnd, front.Title)
                : exe switch
                {
                    "explorer.exe" => ReadExplorer(front.Hwnd),
                    "obs64.exe" => ReadObs(front.Title),
                    "winword.exe" => OfficeBridge.TryReadWordContext() ?? ReadOffice("Word", front.Title),
                    "excel.exe" => OfficeBridge.TryReadExcelContext() ?? ReadOffice("Excel", front.Title),
                    "powerpnt.exe" => OfficeBridge.TryReadPowerPointContext() ?? ReadOffice("PowerPoint", front.Title),
                    "obsidian.exe" => $"Obsidian active: {front.Title} (apptool office vault_search/vault_daily | MCP: obsidian)",
                    "notion.exe" => $"Notion active: {front.Title} (MCP: notion)",
                    "soffice.bin" => $"LibreOffice active: {front.Title} (apptool office docx_read/xlsx_read/office_pdf)",
                    "photoshop.exe" or "photoshopbeta.exe" => PhotoBridge.TryReadPhotoshopContext(),
                    "lightroom.exe" or "lightroomcc.exe" => ReadLightroom(front.Title),
                    "affinityphoto2.exe" or "photo.exe" => ReadPhotoEditor("Affinity Photo", front.Title),
                    "gimp-2.10.exe" or "gimp-3.0.exe" => ReadPhotoEditor("GIMP", front.Title),
                    "paintdotnet.exe" => ReadPhotoEditor("Paint.NET", front.Title),
                    "capcut.exe" => ReadCapCut(front.Title),
                    "afterfx.exe" => $"After Effects active: {front.Title} (MCP: after-effects | apptool video ae_expr/ae_render)",
                    "adobe premiere pro.exe" => $"Premiere Pro active: {front.Title} (MCP: premiere-pro | apptool video cut_silence/reframe/edl/srt)",
                    "resolve.exe" => $"DaVinci Resolve active: {front.Title} (Studio API: apptool video resolve_info; Free/Universal: apptool video edl/srt/cut_silence)",
                    "kdenlive.exe" => $"Kdenlive active: {front.Title} (apptool video FFmpeg pipeline ready)",
                    "shotcut.exe" => $"Shotcut active: {front.Title} (apptool video FFmpeg pipeline ready)",
                    "blender.exe" => $"Blender active: {front.Title} (MCP: blender | apptool 3d blender_recipes/blender_convert/blender_render)",
                    "unity.exe" => $"Unity active: {front.Title} (apptool 3d unity_info/unity_package/unity_script)",
                    "unrealeditor.exe" or "ue4editor.exe" => $"Unreal Editor active: {front.Title} (apptool 3d unreal_info/unreal_py)",
                    "kicad.exe" or "eeschema.exe" or "pcbnew.exe" or "gerbview.exe" or "pl_editor.exe"
                        => $"KiCad active ({exe}): {front.Title} (hotkeys: F8 Update PCB, A Symbol, W Wire, M Move, R Rotate, E Properties | MCP: cad)",
                    "fusion360.exe" or "inventor.exe" or "acad.exe" or "sldworks.exe" or "freecad.exe" or "openscad.exe" or "rhino.exe"
                        => $"CAD active ({exe}): {front.Title} (MCP: cad | apptool 3d inspect/openscad/cad_template)",
                    "illustrator.exe" => DrawBridge.TryReadIllustratorContext(),
                    "mspaint.exe" => $"MS Paint active: {front.Title} (tip: avoid Edit Colors modal; use apptool draw canvas_render clipboard=true + Ctrl+V for exact colors/text)",
                    "inkscape.exe" => $"Inkscape active: {front.Title} (apptool draw svg_info/svg_recolor/svg_clean/inkscape_export)",
                    "krita.exe" => $"Krita active: {front.Title} (apptool draw palette_swatch/canvas_render)",
                    "designer.exe" or "affinitydesigner2.exe" => $"Affinity Designer active: {front.Title} (apptool draw svg_create/svg_clean/palette_swatch)",
                    "figma.exe" => $"Figma active: {front.Title} (MCP: figma | Ctrl+/ Quick Actions)",
                    "canva.exe" => $"Canva active: {front.Title} (MCP: canva)",
                    "artcraft.exe" => $"ArtCraft active: {front.Title} (apptool draw palette_swatch/canvas_render)",
                    "fl64.exe" or "fl.exe" => $"FL Studio active: {front.Title} (apptool audio probe/clean/normalize/convert/trim/fade/tempo)",
                    "audacity.exe" => $"Audacity active: {front.Title} (apptool audio clean/normalize/convert/trim/fade/tempo)",
                    "reaper.exe" => $"Reaper active: {front.Title} (apptool audio probe/clean/normalize/convert)",
                    "code.exe" or "cursor.exe" or "windsurf.exe" or "vscodium.exe" => $"Editor active ({exe}): {front.Title} (apptool dev git_status/git_diff/git_log/project_info | MCP: github)",
                    "rider64.exe" or "pycharm64.exe" or "idea64.exe" or "webstorm64.exe" or "clion64.exe" or "goland64.exe" => $"JetBrains IDE active ({exe}): {front.Title} (apptool dev git_status/git_diff/git_log/project_info)",
                    "windowsterminal.exe" or "wt.exe" => $"Windows Terminal active: {front.Title} (prefer read-only apptool dev / apptool files)",
                    "telegram.exe" => $"Telegram active: {front.Title} (MCP: telegram)",
                    "discord.exe" => $"Discord active: {front.Title} (MCP: discord)",
                    "slack.exe" => $"Slack active: {front.Title} (MCP: slack)",
                    _ => null,
                });
            return task.Wait(timeout) ? task.Result : null;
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
            ? $"OBS Studio active (WebSocket v5 ready on 127.0.0.1:4455 — use apptool audio obs_status/obs_scene/obs_record/obs_stream). Window: {title}"
            : $"OBS Studio active (enable Tools -> WebSocket Server Settings on 4455 for apptool audio obs_*). Window: {title}";
    }

    private static string? ReadOffice(string app, string title) =>
        string.IsNullOrWhiteSpace(title) ? null : $"{app} document: {title}";

    private static string? ReadLightroom(string title) =>
        string.IsNullOrWhiteSpace(title) ? null : $"Lightroom active: {title} (tip: use apptool photo xmp for non-destructive Develop edits)";

    private static string? ReadPhotoEditor(string app, string title) =>
        string.IsNullOrWhiteSpace(title) ? null : $"{app} document: {title}";

    private static string? ReadCapCut(string title)
    {
        try
        {
            var latest = CapCutDraftInspector.ListDrafts(max: 1).FirstOrDefault();
            if (latest is not null)
                return $"CapCut active: {title} | Latest draft: '{latest.Name}' ({latest.DurationSec:0.#}s, {latest.Width}x{latest.Height}@{latest.Fps:0.#}fps, {latest.TotalSegments} segs) | MCP: capcut";
        }
        catch { }
        return $"CapCut active: {title} (MCP: capcut | apptool video capcut_drafts)";
    }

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
