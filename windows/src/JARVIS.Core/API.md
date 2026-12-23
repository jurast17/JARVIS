# JARVIS.Core API (for the Windows app layer)

Namespace `JARVIS.Core`, target `net10.0`, no Windows APIs. Port of `Sources/DiveCore`. The Mac Swift copy is the reference.
Not ported: `CodexSession` (ChatGPT sign-in) and `GazeFit` (eye tracking).

## Geometry

- `readonly record struct PointD(double X, double Y)`
- `readonly record struct RectD(double X, double Y, double Width, double Height)`: `Zero`, `MinX/MinY/MaxX/MaxY`, `Contains(PointD)` (left and top edges inside, right and bottom outside, like CGRect).

## Step language

`abstract record Step`. Cases (all nested sealed records, value equality):

| Case | Fields |
|---|---|
| `Step.Click` | `int N` |
| `Step.Type` | `int? N, string Text` (N null: type into the focused field) |
| `Step.Key` | `IReadOnlyList<string> Keys` (modifiers first as written, last item is the key) |
| `Step.Scroll` | `int Lines` (positive is down) |
| `Step.Glide` | `bool Down, bool ToEnd` |
| `Step.Notifications` | none (app layer sends `win+n`) |
| `Step.Back` / `Step.Take` | `int Id` |
| `Step.Open` | `string Name` |
| `Step.Web` | `string Site, string Query` (Query may be empty) |
| `Step.Look`, `Step.Read`, `Step.Windows`, `Step.Hard`, `Step.Done` | none |
| `Step.See` | `bool Whole` |
| `Step.Window` | `int N` (1-based index in the last window list) |
| `Step.Point` | `int X, int Y, string Name` (picture pixels) |
| `Step.Note` / `Step.Say` | `string Text` |

Static members:
- `Step? Step.Parse(string raw)`: one model line to a step, or null. Null never runs.
- `bool Step.Names(string raw, Target target)`: true when the quoted name in `click N "name"` matches the control.

### Keys

`static class Keys`
- `List<string>? Keys.Parse(string raw)`: `"ctrl+shift+z"`, `"win+n"`, `"alt+f4"`. Modifiers: `ctrl alt shift win`. Aliases: `cmd`/`command`/`control` become `ctrl`, `option`/`opt` become `alt`, `windows`/`super`/`meta` become `win`, `enter` becomes `return`, `esc` becomes `escape`, `backspace` becomes `delete`, `del` becomes `forwarddelete`, `pgup`/`pgdn`, `plus`/`minus`. A bare `win` (or `windows`) becomes `win+s`, which Safety asks about.
- `IReadOnlyList<string> Keys.Modifiers` = `ctrl, alt, shift, win`.
- `IReadOnlySet<string> Keys.Names`: every valid last key: `a-z`, `0-9`, `= - ] [ ' ; , / . \ `` ` ``, `return tab space delete escape forwarddelete home end pageup pagedown left right up down`, `f1`..`f12`. `delete` is Backspace, `forwarddelete` is Delete, `return` is Enter. The app layer maps these to virtual keys.

## Targets, places, pictures

- `sealed record Target(string Role, string Label, bool? Checked = null, RectD Rect = default)`; `bool IsField` (roles `field`, `textarea`, `search`). Role `password` is refused by `Safety`.
- `sealed record Place(string App, RectD Rect, int Pid, int Id = 0)`
  - `static Place? Place.Top(PointD, IReadOnlyList<Place> frontToBack)`
  - `static bool Place.Asked(string words)`: true when the owner's words need the window list.
- `sealed class Glimpse(byte[] jpeg, int width, int height, RectD area, bool whole)`
  - props `Jpeg, Width, Height, Area, Whole, Base64, Link`; consts `Longest = 1280`, `Quality = 0.7`, `Most = 8`.
  - `static (int Width, int Height) Glimpse.Size(RectD area)`: pixel size to capture.
  - `PointD? Place(int x, int y)`: picture pixel to desktop point; null outside.
- `sealed class Done(int id, string said, string app, IReadOnlyList<string> steps, string? answer, string end)`; `Title` is settable. `static List<string> Done.Lines(IReadOnlyList<(Done Done, int Minutes)>)`.

## Local router (no model call)

```csharp
var router = new Router();                       // keeps "scroll more" state; one per owner
Local? hit = router.Match(string raw, double nowSeconds);
```
`abstract record Local`: `Local.Steps(IReadOnlyList<Step> Items)`, `Local.ClickLabel(string Label)`, `Local.ClickPointer(int Count, bool Right)`, `Local.Stop`.
Other statics: `Router.Clean(string)`, `Router.Key(string)` (normalised words), `int? Router.Find(string spoken, IReadOnlyList<Target>)` (index of the single exact match).

`Sites.Name(string)`, `Uri? Sites.Url(string site, string query)`.
`Live.Opens(string partialSpeech)` returns `List<Live.Lead>` where `Lead(string Name, bool Closed)`.
`OpenTalk` (`enum OpenTalkKind { Ignore, Stop, Off, Request }`): `Kind`, `Calls`, `Direct`, `Points`, `Corrects`, `Follows`, `Pause`, `Refuses`.
`RoomEar`: `Edge? Hear(float level, double seconds, double end)` (`RoomEar.Edge.Began/Ended`), props `Voiced, Onset, LastVoice, Quiet, Floor`.

## Safety

```csharp
abstract record Verdict { Allow; Confirm(string Text); Deny(string Text); Verdict InMode(bool asks); }

static Verdict Safety.Check(Step step, Target? target, Target? focus, string bundle);
static Verdict Safety.CheckOpen(string app, string? bundle, string? alias, string request);
static Verdict Safety.CheckWindow(string app, string bundle, string request);
static Verdict Safety.CheckWeb(string site, string query, string request);
static bool?   Safety.SaidAddress(string site, string request);
static bool    Safety.MeantCode(string app, string bundle, string? start, string request);
static bool    Safety.RunsCode(string bundle);
static bool    Safety.IsPasswordApp(string nameOrExe);   // 1Password, Bitwarden, KeePass(XC), Dashlane, Credential Manager
```
`bundle` is the process executable name (`WindowsTerminal.exe`, `Code.exe`, `powershell.exe`). Empty string means unknown and is treated as a code app (asks). `target` is the control a click or type step points at; `focus` is the control that has the keyboard. Run `verdict.InMode(asks)` for the "never ask" setting; it never unlocks `Deny`.
`win+r` and `win+x` always return `Deny` (they reach a shell; `open` starts apps instead). `ctrl+alt+delete` and `ctrl+shift+escape` always return `Confirm`. `alt+f4` and `win+s` are `Confirm` everywhere. Start and search (`SearchHost.exe`, `SearchApp.exe`, `StartMenuExperienceHost.exe`) count as code apps, so typing and Return there ask and are checked against the shell deny list (which also covers `Format-Volume`, `Clear-Disk`, `Remove-Partition`, `shutdown /s`, `net user`, `schtasks /create`, `wmic`, `takeown`, `icacls`, `reg add`, `rundll32`, `regsvr32`).

## Prompt

```csharp
enum Platform { Windows, Mac }     // Mac throws NotSupportedException
static string Prompt.System(Platform platform = Platform.Windows);
static string Prompt.Instructions(IEnumerable<string> apps, Platform platform = Platform.Windows);   // system text + installed app names
static string Prompt.Turn(string app, IReadOnlyList<Target> targets, string request, IReadOnlyList<string> history,
    bool openMic = false, IReadOnlyList<string>? text = null, string pointing = "", IReadOnlyList<string>? talk = null,
    IReadOnlyList<string>? others = null, IReadOnlyList<Place>? windows = null, IReadOnlyList<RectD>? screens = null,
    bool pictures = false, Glimpse? picture = null, Platform platform = Platform.Windows);
static IReadOnlyList<string> Prompt.Recent(IReadOnlyList<string> history);
static string Prompt.Quote(string s, int max = 60);
static string Prompt.Cut(string s, int max);
```
`Prompt.Instructions` is what `ClaudeSession` and `ServerSession` send as the system prompt (about 11.5k characters plus at most `Prompt.MostApps` = 150 app names, the first ones given).

## Brains

```csharp
interface IBrain {
    IAsyncEnumerable<string> Lines(string turn, Glimpse? picture = null, CancellationToken cancellationToken = default);
    void Warm();
    void Stop();
    void Forget() { }                // default no-op
}
sealed class BrainError : Exception  // message is safe to show the owner
```
`Lines` yields one step line at a time as it arrives. It throws `BrainError` for failures and `OperationCanceledException` when cancelled or when `Stop()` is called. Feed each line to `Step.Parse`.

`sealed class ClaudeSession : IBrain, IDisposable`
- `ClaudeSession(string model, bool quick, string folder, IEnumerable<string>? apps = null, string? executable = null)`; `executable` is for tests.
- `static string? Executable()`: `%USERPROFILE%\.local\bin\claude.exe`, `%LOCALAPPDATA%\Microsoft\WinGet\Links\claude.exe`, then each PATH entry (`%VARS%` expanded). When only an npm `claude.cmd` exists, a native `claude.exe` inside its package is used (`NativeBesideShim`); otherwise it throws `BrainError` (`ShimOnlyText`). Never runs `.cmd`.
- Pure helpers: `Candidates(home, pathVar, separator = ';', localAppData = null, env = null)`, `Locate(home, pathVar, exists, separator = ';', localAppData = null, env = null)`, `Expand(text, env)`, `NativeBesideShim(shim)`, `Drops(envKey)`, `GitBash(exists, programFiles, programFilesX86, localAppData)`, `Limit(quick, turns, picture)`, `PromptFile(folder, pid, system)`.
- Same arguments as the Mac, except the prompt goes in a UTF-8 file (no BOM) passed with `--system-prompt-file`. Strips `CLAUDE*` and `ANTHROPIC*` env vars but keeps `CLAUDE_CODE_GIT_BASH_PATH` and `CLAUDE_CONFIG_DIR`, and sets the first when Git Bash is found. Stall watchdog (quick: 40 s first turn or picture, else 10 s; strong: 60 s), restarts after 16 turns or after `Forget()` when a picture was used. One turn at a time; extra calls queue. Cancelling the running turn kills that process, starts the next queued turn, or warms a fresh process.
- When the process ends on its own, the error is `Tail.Format(exitCode)`: the exit code and the last stderr lines. `static Action<string>? Diagnostics` receives short diagnostics for the app log.

`static class Desktop` (pure rules for the app layer)
- `IsShell(className, exe, visible = true, cloaked = false)`: taskbar, tray, task view, Start and search surfaces, invisible or cloaked windows.
- `IsPopupOf(className, ownedByFront, popupStyle, toolWindow, exe)`: menus, combo lists, Chromium popups and owned windows; never the desktop, tooltips or tool windows.
- `TalkKeys`, `Talk(id)`, `DefaultTalkKey` (`rightctrl`), `FreshPress(holding, lastDownMs, nowMs)`, `TalkShowMs` (250).
- `TypingPace(exe)`: 8 characters per batch and 10 ms, or 4 and 15 ms for browsers, terminals and Electron apps.
- `TypeCombos`, `TypeCombo(id)`, `TypeComboOrder(id)`: the typed-box hotkeys, Ctrl+Alt+Space first.
- `HeldModifiers`: Shift, Ctrl, Alt, both Win keys.

`sealed class ServerSession : IBrain, IDisposable` (OpenAI chat format over HTTP, no redirects)
- `ServerSession(Uri server, string model, string? key, bool local, IEnumerable<string>? apps = null, HttpMessageHandler? handler = null)`
- `static Task<List<string>> ServerSession.Models(Uri server, string? key, HttpMessageHandler? handler = null, CancellationToken ct = default)`

## Model choice and secrets

```csharp
enum ModelKind { Claude, ChatGpt, Local, Api }   // JSON: "claude" "chatgpt" "local" "api"
sealed record ModelChoice   // settable Kind, Address, Model, Strong; ctor (ModelKind kind, string address = "", string model = "", string strong = "")
    // JSON props: kind, address, model, strong. Parameterless ctor for System.Text.Json.
    int EarlyPlans { get; }                       // claude 3, chatgpt/api 1, local 0
    static IReadOnlyList<(string Name, ModelKind Kind, string Address)> Presets
    Uri Server()                                  // throws BrainError for bad, non-https or non-local addresses
    string? KeyName { get; }                      // "host" or "host:port", the ISecretStore key
    (IBrain Fast, IBrain Spare, IBrain Strong) Brains(string folder, IReadOnlyList<string> apps, string? key)
```
`Brains` throws `BrainError` for `ChatGpt` (not available on Windows).

```csharp
interface ISecretStore {            // implemented by the app layer (Credential Manager or DPAPI); Core never stores secrets
    string? Get(string server);
    void Set(string server, string secret);
    void Delete(string server);
}
```
Use `ModelChoice.KeyName` as the `server` argument.

## Differences from the Swift DiveCore

- Types: `AsyncThrowingStream<String>` became `IAsyncEnumerable<string>` plus `CancellationToken`. `CGRect`/`CGPoint` became `RectD`/`PointD`. `URL` became `Uri`. Swift enums with payloads became sealed record hierarchies (`Step`, `Local`, `Verdict`). `OpenTalk` is a static class with `OpenTalkKind`.
- `Router`, `RoomEar` and `Glimpse` are classes, not structs.
- Prompt: Windows text ("Windows PC", ctrl, start apps with `open`, `delete` is Backspace, File Explorer, title bar menus, Settings, `alt+f4` to close, `ctrl+w` for a tab) and a `Platform` switch. All step verbs, safety, picture and note rules are unchanged in meaning. A new bullet teaches Windows habits.
- Keys: Mac virtual key codes are gone; `Keys.Names` is a name set (adds `f1`..`f12`, `\` and backtick). Modifiers are `ctrl alt shift win`; `cmd` and `option` are aliases. A lone `win` becomes `win+s`.
- Router fixed phrases use ctrl (`redo` is `ctrl+y`).
- Safety: `bundle` is an executable name. New code-app, guarded-app and password-app lists; PowerShell and cmd danger patterns added; `win+r` and `win+x` are refused, `ctrl+alt+delete` and `ctrl+shift+escape` always ask; shell text check strips cmd carets and covers PowerShell aliases, encoded commands and download cradles; safe combos use ctrl (`alt+tab` replaces `cmd+tab`, `ctrl+y` added). `MeantCode` also accepts "powershell" and "cmd".
- `ClaudeSession`: claude.exe lookup is a pure function (`Candidates`, `Locate`). Process via `System.Diagnostics.Process`, UTF-8, async line reading. No `F_SETNOSIGPIPE`; a broken pipe throws and becomes "Claude stopped. Try again." PATH gets the claude folder prepended instead of replaced. Cancelling the token of the running turn tears that process down, so the next request never waits behind it.
- `ServerSession`: `HttpClient` with a "no redirects" handler. Idle and total timeouts are the same numbers (45/90 s remote, 90/180 s local) but are enforced per read and per request. `Models()` takes an optional handler for tests.
- `ModelChoice.Brains` throws for ChatGPT (no `CodexSession`). `KeyName` omits the port only when it is the scheme default (`Uri` cannot tell an explicit `:443` from none).
- `Sites.Url` percent-encodes with `Uri.EscapeDataString` (same unreserved set as the Swift code).
- Credential storage is not in Core; use `ISecretStore`.
