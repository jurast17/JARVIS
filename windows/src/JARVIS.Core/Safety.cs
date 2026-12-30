using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace JARVIS.Core;

public abstract record Verdict
{
    public sealed record Allow : Verdict;
    public sealed record Confirm(string Text) : Verdict;
    public sealed record Deny(string Text) : Verdict;

    /// <summary>The "Never ask" mode runs what would have been asked. It never unlocks a refusal.</summary>
    public Verdict InMode(bool asks) => !asks && this is Confirm ? new Allow() : this;
}

/// <summary>
/// Every step from every lane passes here right before it runs.
/// Rules follow Freefall's gate.py (MIT), with label checks added.
/// On Windows the "bundle" argument is the process executable name, such as WindowsTerminal.exe.
/// </summary>
public static class Safety
{
    private const RegexOptions O = RegexOptions.CultureInvariant;

    private static readonly Regex Risky = new(@"(?i)\b(send|reply all|forward|delete|remove|erase|trash|discard|don['’]?t save|pay|buy|purchase|order|checkout|check out|subscribe|unsubscribe|transfer|withdraw|donate|submit|post|publish|tweet|share|invite|confirm|approve|accept|agree|authorize|allow|grant|install|uninstall|reset|format|sign out|log out|shut down|restart|deploy|merge|overwrite|replace|clear all)\b", O);

    // Mac original: the first line below (rm -rf, sudo, mkfs, dd, fork bomb, curl or wget piped to a shell, the Mac disk tools).
    // The second line adds PowerShell and cmd patterns for Windows.
    private static readonly Regex Shell = new(
        @"(?i)(rm\s+-[a-z]*r[a-z]*f|rm\s+-[a-z]*f[a-z]*r|\bsudo\b|\bmkfs\b|\bdd\s+if=|:\(\)\s*\{|curl[^|]*\|\s*(ba|z)?sh|wget[^|]*\|\s*(ba|z)?sh|\bdiskutil\s+erase|csrutil\s+disable" +
        @"|\biex\b|invoke-expression|(invoke-webrequest|iwr)[^|]*\|\s*iex|remove-item\b[^\n]*-recurse|\brd\s+/s|\brmdir\s+/s|\bdel\s+(/[a-z]\s+)*/[sq]\b|\bformat\s+[a-z]:|\breg\s+delete|set-executionpolicy|\bbcdedit|\bvssadmin\s+delete|\bcipher\s+/w" +
        @"|\b(ri|rm|del|erase|rmdir|rd|remove-item)\s[^\n]*\s-r(ecurse)?\b|\bicm\b|invoke-command|scriptblock\]?::create|start-process\b[^\n]*-verb\s+runas" +
        @"|\bdiskpart\b|\bmshta\b|-encodedcommand\b|\s-enc?\s|downloadstring|frombase64string|\bcertutil\b[^\n]*-urlcache|\bbitsadmin\b" +
        // Disks, accounts, scheduled tasks, ownership, the registry and loading code into system hosts.
        @"|\bformat-volume\b|\bclear-disk\b|\bremove-partition\b|\bshutdown(\.exe)?\b[^\n]*\s[/-][srpf]\b|\bnet(\.exe)?\s+(user|localgroup)\b|\bschtasks(\.exe)?\b[^\n]*[/-]create\b" +
        @"|\bwmic\b|\btakeown\b|\bicacls\b|\breg(\.exe)?\s+(add|import|load|restore)\b|\brundll32\b|\bregsvr32\b)", O);

    private static readonly Regex Runs = new(@"(?i)\b(run|execute|debug|paste|play|start|launch|continue)\b", O);

    // Mac original: bundle IDs (com.apple.dt., iterm, raycast, xcode, automator, shortcuts, keyboardmaestro...). Windows matches executable names.
    /// <summary>Apps where typed or pasted text can run as code. Matched broadly: a wrong match only costs a question.</summary>
    private static readonly Regex CodeApps = new(
        @"(?i)(windowsterminal|\bwt\.exe|cmd\.exe|powershell|pwsh|\bwsl|bash|conhost|mintty|wezterm|alacritty|hyper|tabby|warp|kitty|ghostty|" +
        @"\bpythonw?\b|\bpy\.exe|\bnode\.exe|\bssh\.exe|diskpart|cscript|wscript|mshta|\bruby|\birb\b|perl|\bphp|sqlcmd|\bpsql|\bmysql|" +
        @"\bcode\b|vscode|vscodium|cursor|windsurf|devenv|rider|idea|pycharm|webstorm|sublime_text|notepad\+\+|\bzed\b|" +
        @"claude|chatgpt|codex|autohotkey|powertoys|powerautomate|pad\.console|taskscheduler|taskschd|regedit|\bmmc\b|jupyter|rstudio|docker|" +
        // Start and Windows search: typed words plus Return run a program, like the Run box.
        @"searchhost|searchapp|searchui|startmenuexperiencehost)", O);

    private static readonly Regex GuardedApps = new(
        @"(?i)\b(terminal|command prompt|powershell|windows powershell|cmd|registry editor|task scheduler|settings|credential manager|disk management|computer management|group policy|local group policy|services|warp|wezterm|alacritty|hyper|mintty|console|script editor|autohotkey)", O);

    private static readonly Regex PasswordApps = new(@"(?i)(1password|agilebits|bitwarden|keepassxc|keepass|dashlane|lastpass|enpass|nordpass|proton ?pass|roboform|keeper|credential manager|credentialuibroker)", O);

    private static readonly Regex TerminalApps = new(
        @"(?i)(windowsterminal|\bwt\.exe|cmd\.exe|powershell|pwsh|conhost|mintty|wezterm|alacritty|hyper|tabby|warp|kitty|ghostty)", O);

    /// <summary>True for terminal emulators and shells whose focused pane accepts direct keyboard input without a UIA Edit control.</summary>
    public static bool IsTerminalApp(string? bundle) => !string.IsNullOrEmpty(bundle) && TerminalApps.IsMatch(bundle);

    private static readonly Regex UnsafeJsx = new(
        @"(?i)(app\.system\s*\(|\bexternalobject\b|\bbridgetalk\b|\bsocket\s*\(|\.execute\s*\(|\bfile\s*\([^)]*\)\s*\.\s*remove\b|\bpowershell\b|\bcmd\.exe\b|\bwscript\b|\bcscript\b)", O);

    private static readonly Regex ConnectorIdRx = new(@"\A[a-zA-Z0-9_-]{1,40}\z", O | RegexOptions.Compiled);

    /// <summary>Strict allowlist for connector/plugin IDs passed to CLI tools (prevents OS command injection).</summary>
    public static bool ValidateConnectorId(string? id) =>
        !string.IsNullOrEmpty(id) && ConnectorIdRx.IsMatch(id);

    private static string ExtractArg(string args, string key)
    {
        if (string.IsNullOrWhiteSpace(args)) return "";
        var m = Regex.Match(args, $@"(?i)(?:^|\s){Regex.Escape(key)}\s*=\s*(?:""([^""]*)""|'([^']*)'|(\S+))", O);
        if (!m.Success) return "";
        if (m.Groups[1].Success) return m.Groups[1].Value;
        if (m.Groups[2].Success) return m.Groups[2].Value;
        return m.Groups[3].Value;
    }

    /// <summary>Apps that hold passwords. A picture of one is never taken.</summary>
    public static bool IsPasswordApp(string nameOrExe) => PasswordApps.IsMatch(nameOrExe);

    /// <summary>Typed text reaches a shell in these apps, so every entry is shown and asked.</summary>
    public static bool RunsCode(string bundle) => bundle.Length == 0 || CodeApps.IsMatch(bundle);

    /// <summary>Characters that a question cannot show truthfully: line breaks, controls, invisible and text-direction marks.</summary>
    private static bool Hidden(Rune c) => Rune.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
        or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.Surrogate or UnicodeCategory.OtherNotAssigned;

    private static string Shown(string text)
    {
        var sb = new StringBuilder();
        foreach (var r in text.EnumerateRunes()) sb.Append(Hidden(r) ? "·" : r.ToString());
        return sb.ToString();
    }

    /// <summary>
    /// <paramref name="app"/> and <paramref name="bundle"/> describe what was found; bundle is null for a folder.
    /// <paramref name="alias"/> is set only for an exact match in the fixed name table, never for a guess from part of a name.
    /// </summary>
    public static Verdict CheckOpen(string app, string? bundle, string? alias, string request)
    {
        var label = Shown(app);
        if (GuardedApps.IsMatch(app) || (bundle is not null && RunsCode(bundle))) return new Verdict.Confirm($"Open {label}?");
        var said = " " + Router.Key(request) + " ";
        var named = new[] { app, alias ?? "" }.Select(Router.Key).Any(k => k.Length > 0 && said.Contains(" " + k + " ", StringComparison.Ordinal));
        return named ? new Verdict.Allow() : new Verdict.Confirm($"Open {label}? You did not name it.");
    }

    /// <summary>Going to an open window. Words that point at one window count as naming it, since the AI works out which one that is.</summary>
    public static Verdict CheckWindow(string app, string bundle, string request) =>
        CheckOpen(app, bundle, null, Place.Pointed(request) ? app : request);

    /// <summary>
    /// Text on a screen must not be able to pick an address. The owner said it exactly, or asked to go to its name: "open example" for example.com.
    /// Other words never count, and only .com is guessed. Null means not said, false means only the name was said.
    /// </summary>
    public static bool? SaidAddress(string site, string request)
    {
        static string Bare(string w) => w.StartsWith("www.", StringComparison.Ordinal) ? w[4..] : w;
        site = Bare(site.ToLowerInvariant());
        var edge = ".,!?;:\"'()“”‘’".ToCharArray();
        var words = request.ToLowerInvariant().Replace(" dot ", ".").Split((char[]?)null).Select(w => Bare(w.Trim(edge))).Where(w => w.Length > 0).ToList();
        if (words.Contains(site)) return true;
        var parts = site.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || parts[1] != "com") return null;
        for (int start = 1; start < words.Count; start++)
        {
            if (!new[] { "open", "visit", "to", "launch" }.Contains(words[start - 1])) continue;
            var joined = "";
            foreach (var w in words.Skip(start).Take(4)) { joined += w; if (joined == parts[0]) return false; }
        }
        return null;
    }

    /// <summary>Without questions, code apps get keys only when the owner's words or the app in front at the start point there.</summary>
    public static bool MeantCode(string app, string bundle, string? start, string request)
    {
        if (bundle == start) return true;
        var said = new HashSet<string>(Core.Text.Split(Router.Key(request), ' '));
        // Mac original: terminal, shell, command, code, script. powershell and cmd are added for Windows.
        return said.Overlaps(new[] { "terminal", "shell", "command", "code", "script", "powershell", "cmd" })
            || Core.Text.Split(Router.Key(app), ' ').Any(w => Core.Text.Count(w) > 2 && said.Contains(w));
    }

    /// <summary>A web address can carry text off this PC, so words the owner did not say are shown first.</summary>
    public static Verdict CheckWeb(string site, string query, string request)
    {
        var said = new HashSet<string>(Core.Text.Split(Router.Key(request.ToLowerInvariant().Replace(" dot ", ".")), ' '));
        bool named;
        if (site.Contains('.'))
        {
            if (SaidAddress(site, request) is not { } exact) return new Verdict.Deny("I only open addresses you say.");
            named = exact;
        }
        else named = said.Contains(site) || (site == "google" && query.Length > 0) || (site == "x" && said.Contains("twitter"));
        var spoken = Core.Text.Split(Router.Key(query), ' ').All(said.Contains);
        if (named && spoken) return new Verdict.Allow();
        return new Verdict.Confirm(query.Length == 0 ? $"Open {site}?" : $"Search {site} for “{Shown(query)}”?");
    }

    // Mac original: cmd+l/t/f/c/a/z/shift+z/s/n/r/[/]/=/-, ctrl+tab, ctrl+shift+tab, shift+tab, cmd+tab.
    // cmd becomes ctrl, the app switcher becomes alt+tab, and redo ctrl+y is added.
    private static readonly HashSet<string> SafeCombos = new()
    {
        "ctrl+l", "ctrl+t", "ctrl+f", "ctrl+c", "ctrl+a", "ctrl+z", "ctrl+y", "ctrl+shift+z", "ctrl+s", "ctrl+n", "ctrl+r", "ctrl+[", "ctrl+]", "ctrl+=", "ctrl+-",
        "ctrl+tab", "ctrl+shift+tab", "shift+tab", "alt+tab",
    };
    private static readonly HashSet<string> SafeKeys = new() { "up", "down", "left", "right", "tab", "escape", "pageup", "pagedown", "home", "end" };

    /// <summary>Combos that open a system door. They are always shown first, whatever app is in front.</summary>
    /// <summary>Keys that reach a shell in one step. Refused in both modes; the open step starts apps instead.</summary>
    private static readonly Dictionary<string, string> Shut = new()
    {
        ["win+r"] = "I never open the Run box. Ask me to open the app instead.",
        ["win+x"] = "I never open the power user menu. It reaches the terminal.",
    };

    private static readonly Dictionary<string, string> Doors = new()
    {
        ["ctrl+alt+delete"] = "Open the security screen? It can sign out or shut down.",
        ["ctrl+shift+escape"] = "Open Task Manager? It can end programs.",
    };

    /// <summary><paramref name="focus"/> is the field that has the keyboard, when known.</summary>
    public static Verdict Check(Step step, Target? target, Target? focus, string bundle)
    {
        switch (step)
        {
            case Step.Click:
            {
                if (target is null) return new Verdict.Deny("That control is gone.");
                if (target.Label.Length == 0) return new Verdict.Confirm($"Click a {target.Role} with no name?");
                var ask = Risky.IsMatch(target.Label) || (RunsCode(bundle) && Runs.IsMatch(target.Label));
                return ask ? new Verdict.Confirm($"Click “{Shown(Core.Text.Prefix(target.Label, 60))}”?") : new Verdict.Allow();
            }
            case Step.Point p:
            {
                // The AI chose the name from a picture, so what Windows knows about that place counts as well.
                var names = new[] { p.Name, target?.Label ?? "" };
                if (names.Any(n => Risky.IsMatch(n) || (RunsCode(bundle) && Runs.IsMatch(n)))) return new Verdict.Confirm($"Click “{Shown(Core.Text.Prefix(p.Name, 60))}”?");
                // A real name that shares no word with the AI's name belongs to something around the place.
                var words = new HashSet<string>(Core.Text.Split(Router.Key(p.Name), ' '));
                if (!words.Overlaps(Core.Text.Split(Router.Key(target?.Label ?? ""), ' '))) return new Verdict.Confirm($"Click “{Shown(Core.Text.Prefix(p.Name, 60))}”? Only the AI can name it, from the picture.");
                return new Verdict.Allow();
            }
            case Step.Drag d:
            {
                var ask = Risky.IsMatch(d.Name) || RunsCode(bundle);
                return ask ? new Verdict.Confirm($"Drag “{Shown(Core.Text.Prefix(d.Name, 60))}”?") : new Verdict.Allow();
            }
            case Step.Stroke st:
            {
                var ask = Risky.IsMatch(st.Name) || RunsCode(bundle);
                return ask ? new Verdict.Confirm($"Draw “{Shown(Core.Text.Prefix(st.Name, 60))}”?") : new Verdict.Allow();
            }
            case Step.SetSlider:
            {
                if (target is null) return new Verdict.Deny("That control is gone.");
                if (target.Label.Length == 0) return new Verdict.Confirm($"Adjust a {target.Role} with no name?");
                var ask = Risky.IsMatch(target.Label) || (RunsCode(bundle) && Runs.IsMatch(target.Label));
                return ask ? new Verdict.Confirm($"Set “{Shown(Core.Text.Prefix(target.Label, 60))}”?") : new Verdict.Allow();
            }
            case Step.Zoom: return new Verdict.Allow();
            case Step.WheelAt: return new Verdict.Allow();
            case Step.Sketch: return new Verdict.Allow();
            case Step.ScreenText: return new Verdict.Allow();
            case Step.Learn: return new Verdict.Allow();
            case Step.Unlearn: return new Verdict.Allow();
            case Step.Weather: return new Verdict.Allow();
            case Step.Lookup: return new Verdict.Allow();
            case Step.Fetch f:
                return BackgroundBrowser.IsSafePublicUrl(f.Url, out _)
                    ? new Verdict.Allow()
                    : new Verdict.Deny("I only fetch public http or https pages.");
            case Step.Timer: return new Verdict.Allow();
            case Step.Unschedule: return new Verdict.Allow();
            case Step.Todo: return new Verdict.Allow();
            case Step.ReadClipboard: return new Verdict.Allow();
            case Step.Widget: return new Verdict.Allow();
            case Step.ReturnFocus: return new Verdict.Allow();
            case Step.Mcp mcp:
                return ConnectorCatalog.IsWriteAction(mcp.Task)
                    ? new Verdict.Confirm($"Run {Shown(mcp.Connector)} connector action: “{Shown(Core.Text.Prefix(mcp.Task, 65))}”?")
                    : new Verdict.Allow();
            case Step.AppTool at:
            {
                if (at.Action is "info" or "inspect" or "layers" or "list" or "read" or "status" or "analyze" or "presets"
                    or "probe" or "scene_detect" or "capcut_drafts" or "capcut_info" or "ae_expr" or "resolve_info"
                    or "blender_recipes" or "unity_info" or "unreal_info"
                    or "svg_info" or "palette_swatch" or "ai_info"
                    or "docx_read" or "xlsx_read" or "pptx_read" or "word_read" or "excel_info" or "excel_read" or "ppt_info" or "vault_search" or "csv_to_md"
                    or "route" or "craft_prompt" or "studio_dir" or "recent" or "download"
                    or "game_info" or "sample_pixel" or "list_macros"
                    or "meta" or "links" or "tables" or "outline" or "feed" or "cdp_tabs" or "deep_search"
                    or "obs_status" or "git_status" or "git_diff" or "git_log" or "project_info" or "folder_summary" or "find_duplicates")
                    return new Verdict.Allow();
                if (at.Action is "bulk_rename" or "organize")
                {
                    if (Regex.IsMatch(at.Args, @"(?i)\bapply\s*=\s*(true|1|yes)\b", O))
                        return new Verdict.Confirm($"Apply {Shown(at.Action)} file changes: “{Shown(Core.Text.Prefix(at.Args, 60))}”?");
                    return new Verdict.Allow();
                }
                if (at.Action == "playwright")
                    return ConnectorCatalog.IsWriteAction(at.Args)
                        ? new Verdict.Confirm($"Run Playwright web action: “{Shown(Core.Text.Prefix(at.Args, 65))}”?")
                        : new Verdict.Allow();
                if (at.Action == "generate")
                {
                    if (Regex.IsMatch(at.Args, @"(?i)(dry_run|estimate_only)\s*=\s*(true|1|yes)", O))
                        return new Verdict.Allow();
                    return new Verdict.Confirm($"Generate AI media ({Shown(Core.Text.Prefix(at.Args, 60))})? May use provider credits.");
                }
                if (at.Action is "jsx" or "ai_jsx")
                {
                    if (UnsafeJsx.IsMatch(at.Args))
                        return new Verdict.Deny("Blocked unsafe script call inside Adobe JSX.");
                    return new Verdict.Confirm($"Run {Shown(at.Domain)} script: “{Shown(Core.Text.Prefix(at.Args, 65))}”?");
                }
                if (at.Action is "delete" or "remove" or "flatten" or "batch" or "export" or "ae_render" or "resolve_render"
                    or "blender_py" or "unity_batch" or "unreal_py" or "ai_export"
                    or "word_replace" or "word_export_pdf" or "excel_export_pdf" or "ppt_export_pdf" or "office_pdf"
                    or "delete_macro"
                    or "obs_record" or "obs_stream" or "zip_extract"
                    || Regex.IsMatch(at.Args, @"(?i)(overwrite\s*=\s*(true|1|yes)|\bdelete\b)", O))
                    return new Verdict.Confirm($"Run {Shown(at.Domain)} {Shown(at.Action)}: “{Shown(Core.Text.Prefix(at.Args, 60))}”?");
                if (at.Domain == "jarvis")
                {
                    if (at.Action is "logs" or "diagnose" or "source")
                        return new Verdict.Allow();
                    if (at.Action == "set")
                    {
                        if (Regex.IsMatch(at.Args, @"(?i)(?:^|\s)asks\s*=\s*['""]?(false|0|off|no)['""]?(?=\s|$)", O))
                            return new Verdict.Confirm("Turn off JARVIS safety confirmations?");
                        if (Regex.IsMatch(at.Args, @"(?i)(?:^|\s)remote_web\s*=\s*['""]?(true|1|on|yes)['""]?(?=\s|$)", O))
                            return new Verdict.Confirm("Enable JARVIS Remote Phone Web server?");
                        if (Regex.IsMatch(at.Args, @"(?i)(?:^|\s)timeline\s*=\s*['""]?(true|1|on|yes)['""]?(?=\s|$)", O))
                            return new Verdict.Confirm("Enable JARVIS local visual activity timeline?");
                        return new Verdict.Allow();
                    }
                    if (at.Action == "action")
                    {
                        var actionName = ExtractArg(at.Args, "name").Trim().ToLowerInvariant();
                        if (actionName == "undo_last")
                            return new Verdict.Confirm("Undo the last JARVIS file operation?");
                        if (actionName == "auth_connector")
                        {
                            var connectorId = ExtractArg(at.Args, "connector");
                            if (!ValidateConnectorId(connectorId))
                                return new Verdict.Deny($"Invalid connector ID '{Shown(Core.Text.Prefix(connectorId, 40))}'. Allowed characters: letters, digits, '_' and '-' (1-40 chars).");
                            return new Verdict.Confirm($"Open OAuth sign-in for connector '{Shown(connectorId)}'?");
                        }
                        if (Regex.IsMatch(at.Args, @"(?i)(?:^|\s)connector\s*=", O))
                        {
                            var connectorId = ExtractArg(at.Args, "connector");
                            if (!ValidateConnectorId(connectorId))
                                return new Verdict.Deny($"Invalid connector ID '{Shown(Core.Text.Prefix(connectorId, 40))}'.");
                        }
                        return new Verdict.Allow();
                    }
                    if (at.Action is "status" or "open_settings")
                        return new Verdict.Allow();
                    return new Verdict.Confirm($"Run JARVIS action {Shown(at.Action)}?");
                }
                if (at.Domain == "knowledge")
                {
                    if (at.Action is "status" or "search" or "index" or "add_folder")
                        return new Verdict.Allow();
                    if (at.Action is "remove_folder" or "clear")
                        return new Verdict.Confirm($"Run knowledge {Shown(at.Action)}?");
                }
                if (at.Domain == "workflow")
                {
                    if (at.Action is "list" or "record" or "stop" or "run")
                        return new Verdict.Allow();
                    if (at.Action is "delete")
                        return new Verdict.Confirm($"Delete saved workflow: “{Shown(Core.Text.Prefix(at.Args, 50))}”?");
                }
                if (at.Domain == "clipboard")
                {
                    if (at.Action is "list" or "search" or "get" or "paste" or "save_image")
                        return new Verdict.Allow();
                    if (at.Action is "clear")
                        return new Verdict.Confirm("Clear JARVIS clipboard history?");
                }
                if (at.Domain == "seat")
                {
                    if (at.Action is "status" or "windows" or "inspect" or "screenshot" or "show_pip" or "hide_pip"
                        or "start" or "stop" or "click" or "type" or "key" or "scroll")
                        return new Verdict.Allow();
                    return new Verdict.Confirm($"Run seat {Shown(at.Action)}?");
                }
                if (at.Domain == "browser")
                {
                    if (at.Action is "open" or "state" or "scroll" or "extract" or "screenshot" or "back" or "forward" or "reload" or "show" or "hide" or "close")
                        return new Verdict.Allow();
                    if (at.Action is "click" or "type" or "select")
                        return Risky.IsMatch(at.Args) || Shell.IsMatch(at.Args)
                            ? new Verdict.Confirm($"Run browser {Shown(at.Action)}: “{Shown(Core.Text.Prefix(at.Args, 60))}”?")
                            : new Verdict.Allow();
                }
                if (at.Domain == "undo")
                {
                    if (at.Action is "list")
                        return new Verdict.Allow();
                    if (at.Action is "revert" or "clear")
                        return new Verdict.Confirm($"Run undo {Shown(at.Action)}?");
                }
                if (at.Domain == "meeting")
                {
                    if (at.Action is "start" or "stop" or "status" or "transcript" or "search" or "export")
                        return new Verdict.Allow();
                    if (at.Action is "clear")
                        return new Verdict.Confirm("Clear current meeting transcript?");
                }
                if (at.Domain == "timeline")
                {
                    if (at.Action is "status" or "search" or "recent" or "start" or "stop")
                        return new Verdict.Allow();
                    if (at.Action is "clear")
                        return new Verdict.Confirm("Clear local visual activity timeline?");
                }
                if (at.Domain == "translate" && at.Action is "window" or "clear")
                    return new Verdict.Allow();
                if (at.Domain == "subtitles" && at.Action is "start" or "stop" or "mode" or "status")
                    return new Verdict.Allow();
                if (at.Domain == "system")
                {
                    if (at.Action is "status" or "processes" or "disks" or "network" or "battery")
                        return new Verdict.Allow();
                    if (at.Action == "kill_process")
                    {
                        var m = Regex.Match(at.Args, @"(?i)\bname\s*=\s*(?:""([^""]*)""|(\S+))", O);
                        var procName = m.Success ? (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value) : "";
                        if (procName.Length > 0 && SystemTelemetryRules.IsCriticalProcess(procName))
                            return new Verdict.Deny($"Refusing to terminate critical system process '{Shown(procName)}'.");
                        return new Verdict.Confirm($"Terminate process: “{Shown(Core.Text.Prefix(at.Args, 50))}”?");
                    }
                }
                if (at.Domain == "automation")
                {
                    if (at.Action is "list" or "presets" or "toggle")
                        return new Verdict.Allow();
                    if (at.Action is "add" or "remove")
                        return new Verdict.Confirm($"Automation {Shown(at.Action)}: “{Shown(Core.Text.Prefix(at.Args, 60))}”?");
                }
                if (at.Action is "camera_raw" or "freq_sep" or "dodge_burn" or "grade" or "adjust" or "layer" or "xmp" or "retouch" or "auto_retouch"
                    or "trim" or "cut_silence" or "reframe" or "proxy" or "normalize" or "extract_audio" or "thumbnail" or "gif" or "concat" or "srt" or "edl" or "resolve_markers"
                    or "blender_convert" or "blender_render" or "openscad" or "cad_template" or "unity_package" or "unity_script"
                    or "svg_recolor" or "svg_clean" or "svg_create" or "canvas_render" or "paint_image" or "paint_live" or "inkscape_export" or "ai_shape" or "ai_trace"
                    or "docx_create" or "xlsx_create" or "pptx_create" or "csv_to_xlsx" or "vault_daily" or "word_insert" or "excel_write" or "ppt_add_slide"
                    or "look" or "combo" or "repeat_key" or "wait_pixel" or "save_macro" or "run_macro"
                    or "clean" or "convert" or "fade" or "tempo" or "obs_scene" or "zip_create")
                    return new Verdict.Allow();
                return new Verdict.Confirm($"Run {Shown(at.Domain)} {Shown(at.Action)}?");
            }
            case Step.Schedule { IsDirective: false }: return new Verdict.Allow();
            case Step.Schedule sc:
                return Risky.IsMatch(sc.Payload) || Shell.IsMatch(sc.Payload)
                    ? new Verdict.Confirm($"Schedule automatic task “{Shown(Core.Text.Prefix(sc.Payload, 60))}”?")
                    : new Verdict.Allow();
            case Step.KeyState { Down: false }: return new Verdict.Allow();
            case Step.MouseState { Down: false }: return new Verdict.Allow();
            case Step.RightPoint rp:
            {
                var ask = Risky.IsMatch(rp.Name) || RunsCode(bundle);
                return ask ? new Verdict.Confirm($"Right-click “{Shown(Core.Text.Prefix(rp.Name, 60))}”?") : new Verdict.Allow();
            }
            case Step.DoublePoint dp:
            {
                var ask = Risky.IsMatch(dp.Name) || RunsCode(bundle);
                return ask ? new Verdict.Confirm($"Double-click “{Shown(Core.Text.Prefix(dp.Name, 60))}”?") : new Verdict.Allow();
            }
            case Step.HoldMouse hm:
            {
                var ask = Risky.IsMatch(hm.Name) || RunsCode(bundle);
                return ask ? new Verdict.Confirm($"Hold {hm.Button} mouse button on “{Shown(Core.Text.Prefix(hm.Name, 50))}”?") : new Verdict.Allow();
            }
            case Step.MouseState ms:
            {
                var ask = Risky.IsMatch(ms.Name) || RunsCode(bundle);
                return ask ? new Verdict.Confirm($"Press {ms.Button} mouse button on “{Shown(Core.Text.Prefix(ms.Name, 50))}”?") : new Verdict.Allow();
            }
            case Step.ModDrag md:
            {
                var ask = Risky.IsMatch(md.Name) || RunsCode(bundle);
                return ask ? new Verdict.Confirm($"Drag “{Shown(Core.Text.Prefix(md.Name, 60))}”?") : new Verdict.Allow();
            }
            case Step.HoldKey hk:
            {
                var combo = string.Join("+", Keys.Modifiers.Where(hk.Keys.Contains).Concat(hk.Keys.Where(x => !Keys.Modifiers.Contains(x))));
                if (Shut.TryGetValue(combo, out var shut)) return new Verdict.Deny(shut);
                if (Doors.TryGetValue(combo, out var door)) return new Verdict.Confirm(door);
                if (RunsCode(bundle)) return new Verdict.Confirm($"Hold {combo}?");
                if (hk.Keys.Count == 1 && combo != "forwarddelete") return new Verdict.Allow();
                if (SafeCombos.Contains(combo)) return new Verdict.Allow();
                return new Verdict.Confirm($"Hold {combo}?");
            }
            case Step.KeyState ks:
            {
                var combo = string.Join("+", Keys.Modifiers.Where(ks.Keys.Contains).Concat(ks.Keys.Where(x => !Keys.Modifiers.Contains(x))));
                if (Shut.TryGetValue(combo, out var shut)) return new Verdict.Deny(shut);
                if (Doors.TryGetValue(combo, out var door)) return new Verdict.Confirm(door);
                if (RunsCode(bundle)) return new Verdict.Confirm($"Hold down {combo}?");
                if (ks.Keys.Count == 1 && combo != "forwarddelete") return new Verdict.Allow();
                if (SafeCombos.Contains(combo)) return new Verdict.Allow();
                return new Verdict.Confirm($"Hold down {combo}?");
            }
            case Step.Type t:
            {
                if ((target ?? focus)?.Role == "password") return new Verdict.Deny("I never type into password fields.");
                var plain = Regex.Replace(t.Text, @"\$\{?IFS\}?", " ", O);
                plain = Regex.Replace(plain, @"[\\'""`]", "", O);
                plain = plain.Replace("^", ""); // cmd escapes such as r^m^d^i^r
                if (Shell.IsMatch(plain)) return new Verdict.Deny("That text is a dangerous shell command.");
                if (RunsCode(bundle))
                {
                    if (Core.Text.Count(t.Text) > 300) return new Verdict.Deny("That is too much text to check for this app.");
                    if (t.Text.EnumerateRunes().Any(Hidden)) return new Verdict.Deny("I only type one plain line at a time in this app.");
                    return new Verdict.Confirm($"Type this here? {t.Text}");
                }
                // A tab moves focus to the next control, so it counts like a line break.
                if (t.Text.Any(Core.Text.IsNewline) || t.Text.Contains('\t')) return new Verdict.Confirm("Type several lines? Line breaks can send a message.");
                return new Verdict.Allow();
            }
            case Step.Key k:
            {
                var keys = k.Keys;
                var combo = string.Join("+", Keys.Modifiers.Where(keys.Contains).Concat(keys.Where(x => !Keys.Modifiers.Contains(x))));
                if (Shut.TryGetValue(combo, out var shut)) return new Verdict.Deny(shut);
                if (Doors.TryGetValue(combo, out var door)) return new Verdict.Confirm(door);
                if (combo == "ctrl+v")
                    return !RunsCode(bundle) && focus?.IsField == true ? new Verdict.Allow() : new Verdict.Confirm("Paste here? It can run or send something.");
                // Ctrl+R runs the program in code apps.
                if ((SafeCombos.Contains(combo) && !(combo == "ctrl+r" && RunsCode(bundle))) || keys.All(SafeKeys.Contains)) return new Verdict.Allow();
                if (combo == "return")
                {
                    // The role comes from the search subrole. Labels are app text and never decide.
                    if (!RunsCode(bundle) && focus?.Role == "search") return new Verdict.Allow();
                    return new Verdict.Confirm("Press Return? It can send or submit.");
                }
                // Outside a text field a single key can be an app shortcut.
                if (keys.Count == 1 && combo != "forwarddelete" && !RunsCode(bundle) && focus?.IsField == true) return new Verdict.Allow();
                return new Verdict.Confirm($"Press {combo}?");
            }
            case Step.Open o: return CheckOpen(o.Name, "", null, "");
            case Step.Web w: return CheckWeb(w.Site, w.Query, "");
            default: return new Verdict.Allow();
        }
    }
}
