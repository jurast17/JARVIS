// J.A.R.V.I.S. v4.0.0 — Modular UI Decomposition
// The former monolithic Windows.cs (4,279 lines) has been cleanly decomposed into focused modules inside JARVIS.App:
//   - UiLook.cs              : Look liquid-glass palette, styles, rounded GlassTextBox (visible watermark) & GlassPasswordBox
//   - OverlayWindow.cs       : Overlay HUD pill (P0 #8 click-wall fix, mission progress, Undo toast, BG approval queue)
//   - AskBoxWindow.cs        : AskBox Spotlight directive console (active monitor, history, Ctrl+V image, 0ms /slash palette)
//   - TrayController.cs      : Tray Arc-Reactor icon with all v4.0 quick actions & full live EN<->UA RefreshLocale()
//   - SettingsWindow.cs      : SettingsWindow shell, Ctrl+F cross-tab search, shared Card/Chips/Note factories
//   - SettingsPages.Core.cs  : PreFlightHealthDeck (6 live checks + Mic VU), Tab 00 Console & Tab 01 Core/Vision/Live
//   - SettingsPages.Voice.cs : SpeechSetupPanel, Tab 02 Voice/Kokoro-82M/VoiceLock & Tab 03 Input/Hotkeys
//   - SettingsPages.System.cs: Tab 04 Brain/Semantic E5-small, Tab 05 Scheduler, Tab 06 Connectors/QR/Intercom, Tab 07 Appearance, Tab 08 System
//
// Zero type definitions remain in this file to prevent duplicate-symbol errors.
