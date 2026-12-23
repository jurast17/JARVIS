# J.A.R.V.I.S

**A Liquid-Glass Windows AI Desktop Assistant** — voice control, vision grounding, SkyDive-style on-screen sketching, held keyboard/mouse actions for apps & games, bilingual **English + Ukrainian** UI & voice, and automatic updates with **zero API keys**.

[![CI](https://github.com/jurast17/JARVIS/actions/workflows/ci.yml/badge.svg)](https://github.com/jurast17/JARVIS/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/jurast17/JARVIS)](https://github.com/jurast17/JARVIS/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

## Download & Install (Plug & Play)

1. Download **`JARVIS-Setup-x.y.z-win-x64.exe`** from the [Latest Release](https://github.com/jurast17/JARVIS/releases/latest).
2. Run the setup wizard *(per-user install, **no admin prompt**, **no .NET install required**, English & Ukrainian installer)*.
3. On first launch, follow the 2-click Quick Start banner:
   - **Sign in (`agy login`)** via [Antigravity CLI](https://antigravity.google/) using your Google account — no API keys needed.
   - **Setup Local Voice** to download Parakeet v3 (local English + Ukrainian speech recognition).

### Українською (Швидкий старт)
1. Завантажте **`JARVIS-Setup-x.y.z-win-x64.exe`** зі сторінки [останнього релізу](https://github.com/jurast17/JARVIS/releases/latest) та запустіть майстер встановлення (без прав адміністратора та без встановлення .NET).
2. Натисніть **Увійти (`agy login`)** для підключення Google-акаунта через Antigravity CLI (без API-ключів).
3. Натисніть **Налаштувати голос**, щоб завантажити локальну модель Parakeet v3 (EN + UA). Мову інтерфейсу можна перемкнути кнопкою **`EN` / `UA`** у верхньому кутку.

## Highlights

- **Zero API Keys:** Powered by `agy acp` (Gemini & Claude model pools) with automatic cross-pool quota failover.
- **Silent Background Lookup & Weather:** Checks today's/tomorrow's/5-day weather (Open-Meteo + auto city detection) and runs quick background web searches (DuckDuckGo + Wikipedia fallback) without opening or stealing focus from your browser.
- **Liquid-Glass UI (EN / UA):** Adjustable `0%–100%` Windows 11 Acrylic translucency, subtle PCB circuit animations, instant **`EN` / `UA`** language switch.
- **Vision + Fresh-Eyes Critic:** Adaptive screenshots with coordinate grids, Set-of-Mark badges, 1:1 `zoom`, WinRT OCR fallback, and a clean-screenshot visual critic pass before finishing complex tasks.
- **On-Screen Sketching & Highlighting:** Draw freehand ink (`sketch`), translucent highlighter strokes (`marker`), arrows, circles, rectangles, and floating text callouts directly over any app.
- **Full App & Game Controls:** Click, right-click, double-click, smooth Bezier `curve` strokes, `holdkey` / `keydown` / `keyup` (hardware scan codes, standalone modifiers), `holdmouse` / `mousedown` / `mouseup`, `wheel` at coordinates, and modifier drags.
- **Smart Voice & Audio Focus:** Local Parakeet v3 (EN+UA) & Whisper STT, optional low-CPU `TenVad` + `KeywordSpotter` Wake Pack, streaming Edge Neural TTS + optional offline Piper VITS voices, self-echo filtering, and Whispr-style auto-mute for other apps during voice sessions (with crash-safe restore).
- **Watch Mode 2.0:** Local pixel-diff monitoring for live windows (OBS, renders, downloads) with 2×2 temporal filmstrips.
- **Memory & App Playbooks:** Persistent facts (`memory.json`) and per-app procedural playbooks (`playbooks/<app>.json`), all stored strictly on your PC in `%AppData%\JARVIS`.
- **Native Windows Awareness:** Fast UIA3 `FindAllBuildCache` scanning + timeout-guarded File Explorer COM context (active folder & selected files).

## Default Global Hotkeys

| Action | Default Hotkey | Configurable In |
|---|---|---|
| Toggle / Hold Voice Mic | `Right Ctrl` | `03 INPUT & LANG` |
| Directive Console | `Ctrl+Alt+Space` | `03 INPUT & LANG` |
| Mute Other Apps (keep J.A.R.V.I.S audible) | `Ctrl+Alt+M` | `03 INPUT & LANG` |
| **Stop / Silence J.A.R.V.I.S** | **`Ctrl+Alt+S`** | `03 INPUT & LANG` |

## Auto-Updates

J.A.R.V.I.S checks `jurast17/JARVIS` GitHub Releases once a day (toggleable under **`06 SYSTEM` → Updates**). Updates verify size and SHA-256 checksum, extract cleanly, swap files in place via `Update.cmd`, and restart automatically.

## Building from Source

```powershell
# Run tests + build Release + create portable zip (and Setup.exe if Inno Setup 6 is installed)
./scripts/build-installer.ps1
```

Publishing a new release automatically builds the self-contained installer, portable zips, and `SHA256SUMS.txt`:
```powershell
git tag v1.0.1
git push origin v1.0.1
```

## Privacy & License

- All personal data (`settings.json`, `memory.json`, `playbooks/`, speech models, logs) stays strictly in `%AppData%\JARVIS` and `%LocalAppData%\JARVIS` — never uploaded or committed.
- Telemetry/analytics are **disabled** by default.
- Licensed under the [MIT License](LICENSE). Built as a standalone Windows evolution of concepts from [OsmoDive](https://github.com/shreyvaughn/osmodive) (MIT).
