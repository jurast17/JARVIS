# J.A.R.V.I.S

**A Cross-Platform AI Desktop Assistant (Windows 10/11 & macOS 14+)** — voice control, vision grounding, Vision-style on-screen sketching, multi-provider AI (**Antigravity zero-key default**, Claude Code, GPT Codex, LM Studio/Ollama, DPAPI/Keychain API Keys), optional **Vision Mode (Gemini Live / Duplex)** continuous AV, AGY MCP connector bridge, live notification tracking, bilingual **English + Ukrainian** UI & voice, and automatic updates.

[![CI](https://github.com/jurast17/JARVIS/actions/workflows/ci.yml/badge.svg)](https://github.com/jurast17/JARVIS/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/jurast17/JARVIS)](https://github.com/jurast17/JARVIS/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

## Download & Install

### Windows 10/11 (Plug & Play)
1. Download **`JARVIS-Setup-x.y.z-win-x64.exe`** from the [Latest Release](https://github.com/jurast17/JARVIS/releases/latest).
2. Run the setup wizard *(per-user install, **no admin prompt**, **no .NET install required**, English & Ukrainian installer)*.
3. On first launch, follow the 2-click Quick Start banner:
   - **Sign in (`agy login`)** via [Antigravity CLI](https://antigravity.google/) using your Google account — zero API keys needed.
   - **Setup Local Voice** to download Parakeet v3 (local English + Ukrainian speech recognition, with non-AVX Whisper fallback for older CPUs).

### macOS 14+ (Apple Silicon)
1. Download **`JARVIS-macOS-arm64.dmg`** (or `JARVIS-macOS-arm64.zip`) from the [Latest Release](https://github.com/jurast17/JARVIS/releases/latest) and drag **`JARVIS.app`** into **Applications**.
2. Grant **Accessibility**, **Microphone**, and optional **Screen Recording** permissions in System Settings.
3. Choose **Antigravity (zero keys)** (`agy login`), **Claude Code**, **ChatGPT Codex**, **Local (LM Studio/Ollama)**, or an optional **Keychain API key**.

### Українською (Швидкий старт)
1. **Windows:** Завантажте **`JARVIS-Setup-x.y.z-win-x64.exe`** зі сторінки [останнього релізу](https://github.com/jurast17/JARVIS/releases/latest) та запустіть майстер встановлення (без прав адміністратора та без встановлення .NET).
2. **macOS:** Завантажте **`JARVIS-macOS-arm64.dmg`** та перетягніть **`JARVIS.app`** у папку **Applications**.
3. Увійдіть через **Antigravity CLI (`agy login`)** для роботи без API-ключів, а для голосу встановіть **Parakeet v3 (EN + UA)**. Мову інтерфейсу Windows можна миттєво перемикати кнопкою **`EN` / `UA`**.

## Highlights

- **Multi-Provider Core (Zero Keys by Default):** Powered by **Antigravity (`agy acp`)** with Gemini & Claude pools and automatic failover. Also unlocks **Claude Code**, **OpenAI GPT Codex CLI**, **Local servers (LM Studio / Ollama)**, and **DPAPI/Keychain-encrypted API Keys**.
- **Optional Vision Mode (Gemini Live / Duplex AV):** Continuous bidirectional audio & pixel-diff gated 1 FPS screen video via Google AI Studio (`gemini-live-1` with EN+UA and \$0 idle silence, or `gemini-live-duplex-1` full-duplex English), protected by a monthly USD budget guard and idle auto-stop.
- **AGY MCP Bridge & Live App Tracking (Windows):** Discovers connected `~/.gemini` MCP servers & plugins (`06 CONNECTORS & LIVE`), watches Windows notifications locally via read-only `wpndatabase.db` polling (zero API keys), and renders a pinned Liquid-Glass desktop HUD status widget (`WDA_EXCLUDEFROMCAPTURE`).
- **Everyday Powerhouse (Windows):** `00 CONSOLE` command history with repeat/copy last answer & drag-and-drop file/image analysis, Timers/Alarms/Reminders & Cron **Task Scheduler (`05 SCHEDULER`)**, hidden `WebView2` JS fallback for silent web lookups, Weather (Open-Meteo), speculative pre-scan, Chromium active-tab awareness, **Custom Instructions**, **To-Do List**, and **Photo/Video Tutorial Importer**.
- **Vision, Fresh-Eyes Critic & Unlimited Fast Loop:** DWM pixel-exact bounds, WinRT OCR fallback, coordinate grids, Set-of-Mark badges, 1:1 `zoom`, clean-screenshot critic verification, MS Paint freeze fix, WSA desktop-app filtering, and silent background app launch (`openbg`).
- **On-Screen Sketching & Full Controls:** Freehand ink (`sketch`), translucent markers (`marker`), arrows, circles, rectangles, text callouts, smooth Bezier `curve` drags, hardware-scan-code `holdkey` / `keydown` / `keyup`, `holdmouse` / `mousedown` / `mouseup`, and `wheel` at coordinates.
- **Smart Voice & Audio Focus:** Local Parakeet v3 (EN+UA) & Whisper STT (with `NoAvx` runtime), optional low-CPU `TenVad` + `KeywordSpotter` Wake Pack, Edge Neural TTS + offline Piper VITS voices, self-echo filtering, Bluetooth HFP headset compatibility + hot-plug recovery, call/meeting auto-pause, and Whispr-style auto-mute for other apps (crash-safe restore).
- **Watch Mode 2.0:** Local pixel-diff monitoring for live windows (OBS, renders, downloads) with 2×2 temporal filmstrips.
- **Memory & App Playbooks:** Persistent facts (`memory.json`) and per-app procedural playbooks (`playbooks/<app>.json`) stored strictly locally.

## Default Global Hotkeys (Windows)

| Action | Default Hotkey | Configurable In |
|---|---|---|
| Toggle / Hold Voice Mic | `Right Ctrl` | `03 INPUT & LANG` |
| Directive Console | `Ctrl+Alt+Space` | `03 INPUT & LANG` |
| Mute Other Apps (keep J.A.R.V.I.S audible) | `Ctrl+Alt+M` | `03 INPUT & LANG` |
| **Stop / Silence J.A.R.V.I.S** | **`Ctrl+Alt+S`** | `03 INPUT & LANG` |

## Building from Source

### Windows
```powershell
# Run tests + build Release + create portable zip (and Setup.exe if Inno Setup 6 is installed)
./scripts/build-installer.ps1
```

### macOS
```zsh
cd macos
swift test
./Support/install         # builds & installs /Applications/JARVIS.app
./Support/package-release # builds out/JARVIS-macOS-<arch>.zip & .dmg
```

## Privacy & License

- All personal data (`settings.json`, `memory.json`, `instructions.txt`, `todos.json`, `schedules.json`, `playbooks/`, `secrets.dat` / Keychain, speech models, logs) stays strictly on your machine — never uploaded or committed.
- Telemetry/analytics are **disabled by default** on both Windows and macOS (`JARVIS_NO_ANALYTICS=1` also forces them off).
- Licensed under the [MIT License](LICENSE). Built as a standalone cross-platform evolution of concepts from [OsmoDive](https://github.com/shreyvaughn/osmodive) (MIT).
