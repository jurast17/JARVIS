# JARVIS for Windows (early)

JARVIS is a Mac app first. This folder holds the Windows version, which is newer and does less.

- `src/JARVIS.Core`: the shared rules ported from the Mac (steps, the router, safety, prompts, the Claude session). It has its own tests.
- `src/JARVIS.App`: the Windows app (WPF). It reads the screen with UI Automation and acts with real mouse and keyboard input.
- `tests/JARVIS.WindowsCheck`: a functional check on a real Windows desktop, run in CI after the smoke test (`ci/smoke.ps1`). Through the app's own code it opens Notepad, reads it, types and presses keys (and checks a held modifier never leaks), then installs Parakeet and Whisper and turns a spoken test sentence into text. It prints PASS or FAIL per check with timings and exits non-zero on a failure. Output: the `check` folder of the smoke artifact.

## What works

- The first start opens a welcome window: Claude Code, the microphone, the talk key, the typed-box hotkey and speech setup, each with its state and a fix.
- Hold right Ctrl, speak, let go. Settings also offer right Alt, the Copilot key, Caps Lock and an Other key list with F13 to F24. Speech becomes text on this PC with Parakeet (Whisper is optional). Audio never leaves it. A quick right Ctrl shortcut (such as right Ctrl+C) never shows the pill.
- Ctrl+Alt+Space (Ctrl+Space and others in settings), or the tray icon, opens a box to type a request. If another app holds the combo, the next free one is used and settings say which.
- Open apps from the Start menu and the Microsoft Store, home folders, and websites in the default browser.
- Click controls by number or name, type text, press keys and shortcuts, scroll, read the text in the front window.
- Ask before risky steps (the default), or Never ask. Password fields and dangerous commands are refused in both.
- Any click or key press by you stops it. So does saying stop, locking the PC, or sleep.
- A pill at the bottom of the screen shows what it does. It stays on one screen for a whole request and is left out of screenshots and screen recordings.
- Problems are written to `%LOCALAPPDATA%\JARVIS\logs\app.log` (what failed and where, never what you said or typed). The tray menu has Open logs.
- Anonymous usage data (timings, errors, which features are used) goes to PostHog, on by default. Never your words, speech, screen, app names or files. Turn it off in settings under "Share anonymous usage data", or set `JARVIS_NO_ANALYTICS=1` or `DO_NOT_TRACK=1`. The welcome window says so in one line. Every event and property is listed in the main README under [Privacy and analytics](../README.md#privacy-and-analytics). The queue and the random install ID live in `%LOCALAPPDATA%\JARVIS\analytics`. CI runs set `JARVIS_NO_ANALYTICS=1`.

## What comes later

- Pictures of the screen (see, point), the window list, moving between windows, slow scrolling, going back to an earlier request.
- More than one request at a time. For now one runs and up to five wait.
- Plans that start while you are still talking.
- Hands-free listening, room voices, and "only after its name".
- Local models, ChatGPT and API keys. For now only the Claude plan works.

Apps that run as administrator are out of reach: Windows blocks a normal app from controlling them, and JARVIS says so.

## Install and update

Download `JARVIS-win-x64.zip` (most PCs) or `JARVIS-win-arm64.zip` (Snapdragon and other ARM PCs) from the [releases page](https://github.com/shreyvaughn/osmodive/releases), unpack it into a folder you can write to, such as `%LOCALAPPDATA%\Programs\JARVIS`, and run `JARVIS.exe`.

JARVIS asks GitHub for the newest release when it starts and once a day, with no sign-in and nothing about you. When a newer one is out, the tray menu and settings show "Update available" with an Update button. Update:

1. Downloads the zip for this PC and checks its name, size and the SHA-256 GitHub lists for it.
2. Unpacks it into `%LOCALAPPDATA%\JARVIS\update\staging`.
3. Starts `Update.cmd` and quits. The helper waits for JARVIS to close, copies the new files over the old ones and starts JARVIS again.

If a step fails, or the folder cannot be written (such as under Program Files), the releases page opens instead. Your settings and speech models live in `%APPDATA%` and `%LOCALAPPDATA%`, so an update keeps them. To switch the checks off, untick "Check for updates once a day" in settings.

Copies built before v0.6.0 have no update check: download the zip once by hand.

## Requirements

- Windows 10 version 2004 or later, or Windows 11. x64 or ARM64.
- .NET 10 Desktop Runtime, 10.0.16 or later: https://dotnet.microsoft.com/download/dotnet/10.0
- Claude Code for Windows, signed in. In PowerShell run `irm https://claude.ai/install.ps1 | iex`, then run `claude` once and sign in. JARVIS also finds a WinGet install, and an npm install when its package holds the native `claude.exe`. It never runs `claude.cmd`. Claude Code may need Git for Windows; JARVIS passes the usual Git Bash path to it.
- A microphone that desktop apps may use (Windows Settings, Privacy, Microphone).
- Speech: Parakeet is the default (about 482 MB). It runs on the PC and is set up from the welcome window or settings. Whisper is optional and a smaller download. The talk key never downloads anything.

## Build

Needs the .NET 10 SDK pinned in `global.json`. It builds on a Mac too, but only runs on Windows.

```
cd windows
dotnet build -c Release
dotnet test -c Release
dotnet publish src/JARVIS.App -c Release -r win-x64 --self-contained false -o out/win-x64
dotnet publish src/JARVIS.App -c Release -r win-arm64 --self-contained false -o out/win-arm64
```

Run `JARVIS.exe` from the output folder. It lives in the notification area.

The version comes from the `VERSION` file at the top of the repository. CI zips both outputs, runs the update swap for real (`ci/update-swap.ps1`) and, on `main`, publishes a release when `VERSION` has no tag yet.

The functional check runs on Windows only and takes over the keyboard for a minute. It downloads the speech models into `%LOCALAPPDATA%\JARVIS\models` (skip them with `--no-speech` or `--no-whisper`):

```
dotnet publish tests/JARVIS.WindowsCheck -c Release -r win-x64 --self-contained false -o out/check-bin
out/check-bin/JARVIS.WindowsCheck.exe --out out/check
```

## Manual test checklist

Use a Windows PC, or a Windows 11 ARM VM in Parallels or UTM. Check each one:

1. Start JARVIS for the first time. The tray icon shows and the dark welcome window opens. It says "Claude Code for Windows, signed in" and finds the microphone.
2. In the welcome window press Set up Parakeet speech. Watch the download, check, unpack and load stages until it says "Parakeet speech is on.", then press Done. Cancel and press it again: the download resumes. Start JARVIS again: no welcome window.
3. Hold right Ctrl, say "open notepad", let go. Notepad opens.
4. Say "type hello from JARVIS". The text appears in Notepad.
5. Open Settings, then say "click Bluetooth and devices". It clicks the control with that name.
6. In a long web page, say "scroll down". The page moves.
7. In an email or chat, ask it to send a message. It asks first; press No. Nothing is sent.
8. Start a longer request, then click anywhere. It stops and the pill says Stopped. A click on the taskbar does not stop it.
9. Press Ctrl+Alt+Space, type "open calculator", press Enter. Calculator opens. Do the same from the tray menu.
10. Start a request, then lock the PC with Win+L. After unlock nothing is running.
11. Open an app as administrator and ask JARVIS to use it. It says Windows blocks it.
12. Take a screenshot while the pill shows. The pill is not in it.
13. With Notepad in front, press right Ctrl+C quickly. No pill shows and nothing is recorded.
14. Hold right Ctrl while a request is typing. Typing waits until you let go and never sends Ctrl+ keys.
15. Start JARVIS a second time. The settings of the running one come to the front.
16. Choose right Alt as the talk key, talk with it in Notepad. The menu bar does not open.
17. Open the tray menu, Open logs. The folder with `app.log` opens.
