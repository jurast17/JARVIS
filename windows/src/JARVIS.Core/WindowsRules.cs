namespace JARVIS.Core;

/// <summary>
/// Small Windows rules with no Windows calls in them, so the tests can check them on any machine.
/// The app layer (Engine, Apps) calls these.
/// </summary>
public static class Settling
{
    /// <summary>How many controls from the top must agree when a read ran out of time.</summary>
    public const int Head = 60;

    /// <summary>
    /// Two reads after an action agree. Positions are ignored: a page that is still easing into place is settled for the AI.
    /// Complete reads must match in full. If either read stopped early (time or size), the first 60 controls must match.
    /// </summary>
    public static bool Same(bool samePlace, IReadOnlyList<Target> a, bool aComplete, IReadOnlyList<Target> b, bool bComplete)
    {
        if (!samePlace || a.Count == 0 || b.Count == 0) return false;
        if (aComplete && bComplete) return a.Count == b.Count && Match(a, b, a.Count);
        var n = Math.Min(Head, Math.Min(a.Count, b.Count));
        // A short read against a long one is not the same screen.
        if (n < Math.Min(Head, Math.Max(a.Count, b.Count))) return false;
        return Match(a, b, n);
    }

    private static bool Match(IReadOnlyList<Target> a, IReadOnlyList<Target> b, int n)
    {
        for (int i = 0; i < n; i++)
            if (a[i].Role != b[i].Role || a[i].Label != b[i].Label) return false;
        return true;
    }
}

/// <summary>When an app that open started counts as being in front.</summary>
public static class Launch
{
    /// <summary>
    /// Programs that only start the real app and then leave: Squirrel's Update.exe (Discord, Slack, Teams classic),
    /// and the Chrome and Edge helpers that start installed web apps. Their window never carries their name.
    /// </summary>
    private static readonly HashSet<string> Stubs = new(StringComparer.OrdinalIgnoreCase)
    {
        "update.exe", "chrome_proxy.exe", "msedge_proxy.exe",
    };

    public static bool IsStub(string? exe) => exe is not null && Stubs.Contains(FileName(exe));

    /// <summary>The last part of a Windows or URL path. Path.GetFileName does not split on backslashes off Windows, where the tests run.</summary>
    public static string FileName(string path) => path[(path.LastIndexOfAny(new[] { '\\', '/' }) + 1)..];

    /// <summary>The app is already the front app, so open has nothing to do.</summary>
    public static bool AlreadyFront(string kind, string? exe, string frontExe) =>
        kind is not ("folder" or "store" or "url") && exe is not null && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
        && !IsStub(exe) && !exe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)
        && frontExe.Equals(exe, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A new front window appeared after open. It is the app when:
    /// it belongs to the process open started or one of that process's children (the process tree);
    /// or its program has the expected name; or open could not know the program (stubs, Store and apps-folder ids, .url links).
    /// Folders count only for File Explorer.
    /// </summary>
    /// <param name="frontPids">The front window's process and app process, then their parents, nearest first.</param>
    public static bool Arrived(string kind, string? exe, int? startedPid, string frontExe, IReadOnlyCollection<int> frontPids)
    {
        if (kind == "folder") return frontExe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase);
        if (startedPid is { } p && p > 0 && frontPids.Contains(p)) return true;
        if (exe is null || IsStub(exe) || (kind is "store" or "url" or "apps" && !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))) return true;
        if (exe.Contains('!') || exe.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || exe.EndsWith(".url", StringComparison.OrdinalIgnoreCase)) return true;
        return frontExe.Equals(FileName(exe), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Windows 11 (build 22000 and later) opens notifications with Win+N. On Windows 10, Win+A opens the Action Center that holds them.</summary>
    public static string[] NotificationKeys(int build) => build >= 22000 ? new[] { "win", "n" } : new[] { "win", "a" };

    private static readonly System.Text.RegularExpressions.Regex AndroidPackage = new(
        @"^(com|org|net|io|app|me|de|ru|ua|jp|cn|tv|gg|co|uk|dev|ai)\.[a-z0-9_]+(\.[a-z0-9_]+)+$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>True when a shell:AppsFolder ID belongs to Windows Subsystem for Android (WSA) rather than a native Windows desktop app.</summary>
    public static bool IsWsaApp(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        if (id.Contains("WindowsSubsystemForAndroid", StringComparison.OrdinalIgnoreCase)
            || id.Contains("WsaClient", StringComparison.OrdinalIgnoreCase))
            return true;
        if (id.Contains('\\') || id.Contains('/') || id.Contains(':') || id.Contains('!') || id.Any(char.IsWhiteSpace))
            return false;
        if (id.StartsWith("com.squirrel.", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("Chrome._crx_", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("MSEdge._crx_", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("Brave._crx_", StringComparison.OrdinalIgnoreCase))
            return false;
        if (id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            || id.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
            || id.EndsWith(".url", StringComparison.OrdinalIgnoreCase)
            || id.EndsWith(".msc", StringComparison.OrdinalIgnoreCase)
            || id.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)
            || id.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
            || id.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase)
            || id.EndsWith(".appref-ms", StringComparison.OrdinalIgnoreCase))
            return false;
        return AndroidPackage.IsMatch(id);
    }

    private static readonly HashSet<string> AvoidFastScanExes = new(StringComparer.OrdinalIgnoreCase)
    {
        // WinUI 3 modal dialogs (Windows 11 Paint) and wxWidgets classic Win32 apps (KiCad) where FindAllDescendants stalls.
        "mspaint.exe", "kicad.exe", "eeschema.exe", "pcbnew.exe", "gerbview.exe", "pl_editor.exe",
    };

    /// <summary>True for apps where UIA FindAllDescendants can stall or deadlock modal dialogs / Win32 menu loops.</summary>
    public static bool AvoidFastUiaScan(string? exe) =>
        !string.IsNullOrEmpty(exe) && AvoidFastScanExes.Contains(FileName(exe));

    private static readonly string[] ModalDialogTriggers =
    {
        "edit colors", "edit colour", "choose color", "color picker",
        "save as", "page setup", "resize", "skew", "print...", "properties",
    };

    /// <summary>True when UIA InvokePattern risks blocking the target's UI thread on a modal dialog; use physical SendInput click instead.</summary>
    public static bool PreferPhysicalClick(string? exe, string? role, string? label)
    {
        if (AvoidFastUiaScan(exe)) return true;
        if (role is "button" or "menuitem" && !string.IsNullOrWhiteSpace(label))
            return ModalDialogTriggers.Any(t => label.Contains(t, StringComparison.OrdinalIgnoreCase));
        return false;
    }
}

/// <summary>Pure audio device classification and error messages for Bluetooth headsets and microphones.</summary>
public static class AudioQuirks
{
    private static readonly string[] HeadsetTokens =
    {
        "hands-free", "headset", "airpods", "bluetooth", "earbuds", "buds",
        "major iv", "major iii", "major v", "jabra", "wh-1000", "wf-1000",
        "bthhfenum", "bthenum",
    };

    public static bool IsBluetoothOrHeadset(string? friendlyName, string? deviceId = null) =>
        (!string.IsNullOrEmpty(friendlyName) && HeadsetTokens.Any(t => friendlyName.Contains(t, StringComparison.OrdinalIgnoreCase)))
        || (!string.IsNullOrEmpty(deviceId) && HeadsetTokens.Any(t => deviceId.Contains(t, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Windows 11 22H2 (build 22621+) is required for WASAPI AEC loopback reference control.</summary>
    public static bool SupportsHardwareAec(int windowsBuild) => windowsBuild >= 22621;

    public static bool ShouldTryHardwareAec(bool userEnabled, bool isHeadset, int windowsBuild) =>
        userEnabled && !isHeadset && SupportsHardwareAec(windowsBuild);

    public static string ClassifyMicError(int hresult, string? message)
    {
        if (!string.IsNullOrWhiteSpace(message)
            && (message.Contains("acoustic echo cancellation", StringComparison.OrdinalIgnoreCase)
                || message.Contains("22621", StringComparison.OrdinalIgnoreCase)))
        {
            return "Hardware echo cancellation requires Windows 11 (build 22621+) and a compatible microphone. Turn off Hardware Echo Cancellation in Voice & Audio for Windows 10 compatibility.";
        }
        switch (unchecked((uint)hresult))
        {
            case 0x80070005:
                return "Windows blocked microphone access. Enable desktop app mic access in Windows Settings -> Privacy -> Microphone.";
            case 0x88890004:
            case 0x8889000A:
                return "The microphone is busy or switched Bluetooth profile. Try Windows Default or click Refresh mics in Voice & Audio.";
            case 0x88890008:
                return "That microphone uses an unsupported audio format. Switch to Windows Default in Voice & Audio.";
            default:
                var clean = Text.Prefix((message ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim(), 140);
                return "Could not open the microphone" + (clean.Length > 0 ? $": {clean}" : ". Check Voice & Audio settings.");
        }
    }
}

/// <summary>Internet shortcut files (.url), as Steam, Epic and some installers put in the Start menu.</summary>
public static class UrlShortcut
{
    /// <summary>The URL= line of the [InternetShortcut] section, or null when there is none or it is not an absolute address.</summary>
    public static Uri? Parse(string text)
    {
        var inSection = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimEnd('\r');
            if (line.StartsWith('[') && line.EndsWith(']')) { inSection = line.Equals("[InternetShortcut]", StringComparison.OrdinalIgnoreCase); continue; }
            if (!inSection) continue;
            var eq = line.IndexOf('=');
            if (eq <= 0 || !line[..eq].Trim().Equals("URL", StringComparison.OrdinalIgnoreCase)) continue;
            var value = line[(eq + 1)..].Trim();
            return Uri.TryCreate(value, UriKind.Absolute, out var u) ? u : null;
        }
        return null;
    }

    /// <summary>
    /// The program name Safety sees for a link. A file: link names its file (so scripts still ask first). A web or
    /// app scheme (steam:, https:) has no program of its own here.
    /// </summary>
    public static string? Program(Uri url) => url.IsFile ? Launch.FileName(Uri.UnescapeDataString(url.AbsolutePath)) : null;
}
