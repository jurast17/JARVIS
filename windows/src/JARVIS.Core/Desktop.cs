namespace JARVIS.Core;

/// <summary>
/// Pure rules about Windows desktop windows, keys and timing. The app layer reads the facts (class names, styles,
/// process names) with Win32 and asks here, so the rules can be tested on any system.
/// </summary>
public static class Desktop
{
    // ---- Shell windows ---------------------------------------------------------------------------------------------

    /// <summary>The taskbar, tray, task view, Start and search surfaces. They are never "the app in front".</summary>
    private static readonly HashSet<string> ShellClasses = new(StringComparer.Ordinal)
    {
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland",
        "XamlExplorerHostIslandWindow", "MultitaskingViewFrame", "ForegroundStaging",
        // WacOS shell overlays (Dock, Menu Bar, Dynamic Island, Widgets, Desktop)
        "ShellDock", "ShellBarraDeMenus", "ShellIlha", "ShellWidget", "ShellWidgetFundo", "SequoiaMesa",
    };

    /// <summary>Processes whose CoreWindow is a shell surface (Start, search, the action centre and flyouts).</summary>
    private static readonly HashSet<string> ShellHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "StartMenuExperienceHost.exe", "SearchHost.exe", "SearchApp.exe", "SearchUI.exe", "ShellExperienceHost.exe",
    };

    /// <summary>Third-party shell overlay processes (WacOS macOS-style shell) that are never normal apps to control.</summary>
    private static readonly HashSet<string> ShellProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "WacOSShell.exe", "WacOSTitleBars.exe", "WacOSTroca.exe",
    };

    /// <summary>
    /// True for a shell window: a known shell class, a WacOS shell overlay process, a Windows.UI.Core.CoreWindow owned
    /// by a shell host process, or any window that is invisible or cloaked by DWM.
    /// </summary>
    public static bool IsShell(string className, string? exe, bool visible = true, bool cloaked = false)
    {
        if (!visible || cloaked) return true;
        if (ShellClasses.Contains(className)) return true;
        if (exe is not null && ShellProcesses.Contains(FileName(exe))) return true;
        return className == "Windows.UI.Core.CoreWindow" && exe is not null && ShellHosts.Contains(FileName(exe));
    }

    /// <summary>The desktop, tooltips and other windows that are never a popup of an app.</summary>
    private static readonly HashSet<string> NeverPopup = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "tooltips_class32", "SysShadow", "IME", "MSCTFIME UI",
    };

    /// <summary>Classes of real popups: a menu, a combo box list.</summary>
    private static readonly HashSet<string> PopupClasses = new(StringComparer.Ordinal) { "#32768", "ComboLBox" };

    /// <summary>True for classic Win32 modal popup menus and combo drop-downs whose owner enters a modal loop.</summary>
    public static bool IsMenuPopupClass(string? className) =>
        className is not null && PopupClasses.Contains(className);

    /// <summary>
    /// A window above the front one that belongs to it: owned by it (directly or through an owner chain), or a menu or
    /// list popup, or a Chromium popup (Chrome_WidgetWin_1 with WS_POPUP). Tool windows, tooltips and the desktop never count.
    /// </summary>
    public static bool IsPopupOf(string className, bool ownedByFront, bool popupStyle, bool toolWindow, string? exe)
    {
        if (IsShell(className, exe) || NeverPopup.Contains(className) || className.StartsWith("tooltips_class", StringComparison.Ordinal)) return false;
        if (PopupClasses.Contains(className)) return true;
        if (toolWindow) return false;
        if (ownedByFront) return true;
        return className == "Chrome_WidgetWin_1" && popupStyle;
    }

    /// <summary>The file name of a Windows path, on any system (Path.GetFileName on a Mac ignores backslashes).</summary>
    public static string FileName(string path) => path[(path.LastIndexOfAny(new[] { '\\', '/' }) + 1)..];

    // ---- Talk keys -------------------------------------------------------------------------------------------------

    /// <summary>One choice of talk key. <see cref="Swallow"/> keys never reach apps (Caps Lock would toggle, Copilot would open).</summary>
    public sealed record TalkKey(string Id, string Name, uint Vk, bool Swallow);

    /// <summary>The talk keys on offer. Right Ctrl is the default: right Alt is AltGr on many layouts.</summary>
    public static readonly IReadOnlyList<TalkKey> TalkKeys = BuildTalkKeys();

    public const string DefaultTalkKey = "rightctrl";

    private static List<TalkKey> BuildTalkKeys()
    {
        var list = new List<TalkKey>
        {
            new("rightctrl", "right Ctrl", 0xA3, false),
            new("rightalt", "right Alt", 0xA5, false),
            // The Copilot key sends Win+Shift+F23.
            new("copilot", "the Copilot key", 0x86, true),
            new("capslock", "Caps Lock", 0x14, true),
        };
        for (int f = 13; f <= 24; f++) list.Add(new("f" + f, "F" + f, (uint)(0x7C + f - 13), true));
        return list;
    }

    /// <summary>The talk key for a saved id. Unknown ids fall back to right Ctrl.</summary>
    public static TalkKey Talk(string? id) => TalkKeys.FirstOrDefault(k => k.Id == id) ?? TalkKeys[0];

    /// <summary>
    /// True when a key-down for the talk key while it is held is a new press: the key-up was lost (a missed hook call, a
    /// remote session). Auto-repeat sends downs about every 30 to 500 ms, so a gap over a second means a fresh press.
    /// </summary>
    public static bool FreshPress(bool holding, long lastDownMs, long nowMs) => !holding || nowMs - lastDownMs > 1000;

    /// <summary>
    /// The owner held the talk key alone long enough to mean talk, not a shortcut such as right Ctrl+C.
    /// Before this the microphone already records, so no word is lost, but nothing shows.
    /// </summary>
    public const int TalkShowMs = 250;

    // ---- Typing pace -----------------------------------------------------------------------------------------------

    private static readonly HashSet<string> SlowTypers = new(StringComparer.OrdinalIgnoreCase)
    {
        // Browsers
        "chrome.exe", "msedge.exe", "brave.exe", "firefox.exe", "opera.exe", "vivaldi.exe", "arc.exe", "comet.exe", "msedgewebview2.exe",
        // Terminals
        "windowsterminal.exe", "wt.exe", "cmd.exe", "powershell.exe", "pwsh.exe", "conhost.exe", "openconsole.exe", "mintty.exe",
        "wezterm-gui.exe", "alacritty.exe", "warp.exe", "tabby.exe", "hyper.exe",
        // Electron apps
        "code.exe", "cursor.exe", "windsurf.exe", "slack.exe", "discord.exe", "teams.exe", "ms-teams.exe", "notion.exe", "obsidian.exe",
        "figma.exe", "claude.exe", "chatgpt.exe", "signal.exe", "postman.exe", "spotify.exe", "whatsapp.exe", "linear.exe", "github desktop.exe",
    };

    /// <summary>
    /// Characters per input batch and the pause between batches. Browsers, terminals and Electron apps drop or reorder
    /// characters that arrive too fast, so they get smaller batches and longer gaps.
    /// </summary>
    public static (int Batch, int GapMs) TypingPace(string? exe) =>
        exe is not null && SlowTypers.Contains(FileName(exe)) ? (4, 15) : (8, 10);

    // ---- The typed-box hotkey --------------------------------------------------------------------------------------

    /// <summary>A hotkey for the typed box: RegisterHotKey modifiers and virtual key.</summary>
    public sealed record Combo(string Id, string Name, uint Mods, uint Vk);

    public const uint ModAlt = 0x1, ModControl = 0x2, ModShift = 0x4, ModWin = 0x8;

    /// <summary>The choices, the default first. Ctrl+Space is taken by input methods on many PCs, so it is not the default.</summary>
    public static readonly IReadOnlyList<Combo> TypeCombos = new[]
    {
        new Combo("ctrl+alt+space", "Ctrl+Alt+Space", ModControl | ModAlt, 0x20),
        new Combo("ctrl+space", "Ctrl+Space", ModControl, 0x20),
        new Combo("ctrl+shift+space", "Ctrl+Shift+Space", ModControl | ModShift, 0x20),
        new Combo("win+alt+space", "Win+Alt+Space", ModWin | ModAlt, 0x20),
    };

    public static Combo TypeCombo(string? id) => TypeCombos.FirstOrDefault(c => c.Id == id) ?? TypeCombos[0];

    /// <summary>The saved choice first, then the others, so a combo another app holds falls back to a free one.</summary>
    public static IEnumerable<Combo> TypeComboOrder(string? id)
    {
        var first = TypeCombo(id);
        yield return first;
        foreach (var c in TypeCombos) if (c != first) yield return c;
    }

    // ---- Mute-other-apps hotkey (keeps JARVIS audible) ------------------------------------------------------------

    /// <summary>Quick global hotkey choices to mute all other PC audio apps while keeping JARVIS audible.</summary>
    public static readonly IReadOnlyList<Combo> MuteOthersCombos = new[]
    {
        new Combo("ctrl+alt+m", "Ctrl+Alt+M", ModControl | ModAlt, 0x4D),
        new Combo("ctrl+shift+m", "Ctrl+Shift+M", ModControl | ModShift, 0x4D),
        new Combo("alt+m", "Alt+M", ModAlt, 0x4D),
        new Combo("win+alt+m", "Win+Alt+M", ModWin | ModAlt, 0x4D),
    };

    public static Combo MuteOthersCombo(string? id) => MuteOthersCombos.FirstOrDefault(c => c.Id == id) ?? MuteOthersCombos[0];

    /// <summary>The saved choice first, then the others, so a combo another app holds falls back to a free one.</summary>
    public static IEnumerable<Combo> MuteOthersComboOrder(string? id)
    {
        var first = MuteOthersCombo(id);
        yield return first;
        foreach (var c in MuteOthersCombos) if (c != first) yield return c;
    }

    // ---- Stop / silence JARVIS response hotkey --------------------------------------------------------------------

    /// <summary>Quick global hotkey choices to stop JARVIS's spoken reply or active task from any window.</summary>
    public static readonly IReadOnlyList<Combo> StopCombos = new[]
    {
        new Combo("ctrl+alt+s", "Ctrl+Alt+S", ModControl | ModAlt, 0x53),
        new Combo("ctrl+alt+x", "Ctrl+Alt+X", ModControl | ModAlt, 0x58),
        new Combo("ctrl+shift+x", "Ctrl+Shift+X", ModControl | ModShift, 0x58),
        new Combo("win+alt+s", "Win+Alt+S", ModWin | ModAlt, 0x53),
    };

    public static Combo StopCombo(string? id) => StopCombos.FirstOrDefault(c => c.Id == id) ?? StopCombos[0];

    /// <summary>The saved choice first, then the others, so a combo another app holds falls back to a free one.</summary>
    public static IEnumerable<Combo> StopComboOrder(string? id)
    {
        var first = StopCombo(id);
        yield return first;
        foreach (var c in StopCombos) if (c != first) yield return c;
    }

    // ---- Snip & Ask visual lasso hotkey ----------------------------------------------------------------------------

    public static readonly IReadOnlyList<Combo> SnipCombos = new[]
    {
        new Combo("alt+shift+s", "Alt+Shift+S", ModAlt | ModShift, 0x53),
        new Combo("ctrl+alt+f", "Ctrl+Alt+F", ModControl | ModAlt, 0x46),
        new Combo("ctrl+shift+s", "Ctrl+Shift+S", ModControl | ModShift, 0x53),
        new Combo("win+alt+c", "Win+Alt+C", ModWin | ModAlt, 0x43),
    };

    public static Combo SnipCombo(string? id) => SnipCombos.FirstOrDefault(c => c.Id == id) ?? SnipCombos[0];

    public static IEnumerable<Combo> SnipComboOrder(string? id)
    {
        var first = SnipCombo(id);
        yield return first;
        foreach (var c in SnipCombos) if (c != first) yield return c;
    }

    // ---- Stark Radial Command Wheel hotkey -------------------------------------------------------------------------

    public static readonly IReadOnlyList<Combo> RadialCombos = new[]
    {
        new Combo("alt+shift+r", "Alt+Shift+R", ModAlt | ModShift, 0x52),
        new Combo("ctrl+alt+r", "Ctrl+Alt+R", ModControl | ModAlt, 0x52),
        new Combo("ctrl+shift+r", "Ctrl+Shift+R", ModControl | ModShift, 0x52),
        new Combo("win+alt+r", "Win+Alt+R", ModWin | ModAlt, 0x52),
    };

    public static Combo RadialCombo(string? id) => RadialCombos.FirstOrDefault(c => c.Id == id) ?? RadialCombos[0];

    public static IEnumerable<Combo> RadialComboOrder(string? id)
    {
        var first = RadialCombo(id);
        yield return first;
        foreach (var c in RadialCombos) if (c != first) yield return c;
    }

    // ---- Stark Spatial Lab (Hand-Gesture Workspace) hotkey ---------------------------------------------------------

    public static readonly IReadOnlyList<Combo> SpatialCombos = new[]
    {
        new Combo("alt+shift+h", "Alt+Shift+H", ModAlt | ModShift, 0x48),
        new Combo("ctrl+alt+h", "Ctrl+Alt+H", ModControl | ModAlt, 0x48),
        new Combo("ctrl+shift+h", "Ctrl+Shift+H", ModControl | ModShift, 0x48),
        new Combo("win+alt+h", "Win+Alt+H", ModWin | ModAlt, 0x48),
    };

    public static Combo SpatialCombo(string? id) => SpatialCombos.FirstOrDefault(c => c.Id == id) ?? SpatialCombos[0];

    public static IEnumerable<Combo> SpatialComboOrder(string? id)
    {
        var first = SpatialCombo(id);
        yield return first;
        foreach (var c in SpatialCombos) if (c != first) yield return c;
    }

    // ---- Modifiers -------------------------------------------------------------------------------------------------

    /// <summary>Shift, Ctrl, Alt and both Windows keys. Injected keys pick these up when the owner still holds one.</summary>
    public static readonly IReadOnlyList<int> HeldModifiers = new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C };
}
