using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using JARVIS.Core;
using Microsoft.Web.WebView2.Core;

namespace JARVIS.App;

/// <summary>
/// Live 6-Check Pre-Flight Health Deck (AI Core Auth · Parakeet v3 STT · Live Mic VU Meter · Hotkeys 5/5 ·
/// WebView2 Runtime · Wake Pack) with green/amber status pills and 1-click inline Fix buttons.
/// </summary>
internal sealed class PreFlightHealthDeck : StackPanel
{
    private static string? cachedWebView2Version;
    private static volatile bool webView2Checked;

    private sealed class CheckTile
    {
        public required Border Root { get; init; }
        public required Border Pill { get; init; }
        public required TextBlock PillText { get; init; }
        public required TextBlock Detail { get; init; }
        public required Button FixBtn { get; init; }
    }

    private readonly Main main;
    private readonly CheckTile tileCore, tileStt, tileMic, tileHotkeys, tileWebView2, tileWake;
    private readonly Border vuBarFill;
    private int lastKnownMicCount = -1;
    private readonly TextBlock summaryText = new()
    {
        FontFamily = Look.Mono,
        FontSize = 10.5,
        Foreground = Look.Soft,
        Margin = new Thickness(0, 0, 0, 8),
    };

    public PreFlightHealthDeck(Main main, Action<int> navigateTab)
    {
        this.main = main;

        Children.Add(summaryText);

        var grid = new UniformGrid { Columns = 2 };
        tileCore = MakeTile(L.T("1. AI Core Auth", "1. Авторизація AI"), L.T("Sign in", "Увійти"), () =>
        {
            if (main.Engine.BrainReady) _ = main.Engine.CheckBrain();
            else main.LaunchProviderLogin();
        });
        tileStt = MakeTile(L.T("2. Parakeet v3 STT", "2. Parakeet v3 STT"), L.T("Install STT", "Встановити"), () =>
        {
            navigateTab(3);
            if (!SpeechSetup.Status.ParakeetMultiInstalled && SpeechSetup.Status.Installing is null)
            {
                try
                {
                    SpeechSetup.Preferred = SpeechEngine.ParakeetMulti;
                    main.Settings.Engine = "parakeet-v3";
                    main.Save();
                    _ = SpeechSetup.StartInstall(SpeechEngine.ParakeetMulti, null, CancellationToken.None);
                }
                catch { }
            }
        });

        // Live Mic tile with embedded animated VU meter bar
        vuBarFill = new Border
        {
            Height = 4,
            CornerRadius = new CornerRadius(2),
            Background = Look.Good,
            HorizontalAlignment = HorizontalAlignment.Left,
            Width = 6,
        };
        var vuTrack = new Border
        {
            Height = 4,
            CornerRadius = new CornerRadius(2),
            Background = new SolidColorBrush(Color.FromArgb(0x44, 0x26, 0x5A, 0x82)),
            Margin = new Thickness(0, 5, 0, 2),
            Child = vuBarFill,
        };
        tileMic = MakeTile(L.T("3. Live Mic + VU", "3. Мікрофон + VU"), L.T("Mic Privacy", "Дозволи"), () =>
        {
            if (main.MicDevices().Count == 0) Apps.Shell("ms-settings:privacy-microphone");
            else if (!main.ContinuousActive) main.ToggleContinuousVoice();
        }, extraElement: vuTrack);

        tileHotkeys = MakeTile(L.T("4. Global Hotkeys", "4. Гарячі клавіші"), L.T("Fix Keys", "Налаштувати"), () => navigateTab(3));
        tileWebView2 = MakeTile(L.T("5. WebView2 Runtime", "5. WebView2 Runtime"), L.T("Get Runtime", "Завантажити"), () =>
            Apps.Shell("https://developer.microsoft.com/en-us/microsoft-edge/webview2/"));
        tileWake = MakeTile(L.T("6. Wake Pack (TenVad)", "6. Wake Pack (TenVad)"), L.T("Install ~18 MB", "Встановити"), async () =>
        {
            tileWake!.FixBtn.IsEnabled = false;
            try
            {
                await SpeechSetup.InstallWakePackAsync(
                    new Progress<string>(msg => Dispatcher.BeginInvoke(() => tileWake.Detail.Text = msg)),
                    CancellationToken.None);
                main.RestartOpenMicForNewModels();
            }
            catch (Exception ex) { tileWake.Detail.Text = ex.Message; }
            finally { Refresh(); }
        });

        grid.Children.Add(tileCore.Root);
        grid.Children.Add(tileStt.Root);
        grid.Children.Add(tileMic.Root);
        grid.Children.Add(tileHotkeys.Root);
        grid.Children.Add(tileWebView2.Root);
        grid.Children.Add(tileWake.Root);
        Children.Add(grid);

        EnsureWebView2CheckedAsync();
        Refresh();
    }

    private static CheckTile MakeTile(string title, string fixLabel, Action onFix, UIElement? extraElement = null)
    {
        var pillText = new TextBlock
        {
            Text = "...",
            FontFamily = Look.Mono,
            FontSize = 9,
            FontWeight = FontWeights.Bold,
            Foreground = Look.Soft,
        };
        var pill = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(7, 1.5, 7, 1.5),
            BorderThickness = new Thickness(1),
            Child = pillText,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var topDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(pill, Dock.Right);
        topDock.Children.Add(pill);
        topDock.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = Look.Mono,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Look.Ink,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var detail = new TextBlock
        {
            Foreground = Look.Soft,
            FontSize = 10.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 4, 0, 0),
        };

        var fixBtn = new Button
        {
            Content = fixLabel,
            Padding = new Thickness(9, 2.5, 9, 2.5),
            FontSize = 10,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 6, 0, 0),
            BorderBrush = Look.Warn,
            Visibility = Visibility.Collapsed,
        };
        fixBtn.Click += (_, _) => onFix();

        var inner = new StackPanel();
        inner.Children.Add(topDock);
        inner.Children.Add(detail);
        if (extraElement is not null) inner.Children.Add(extraElement);
        inner.Children.Add(fixBtn);

        var root = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x66, 0x05, 0x0D, 0x1A)),
            BorderBrush = Look.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 8, 8),
            Child = inner,
        };

        return new CheckTile { Root = root, Pill = pill, PillText = pillText, Detail = detail, FixBtn = fixBtn };
    }

    private static void SetTileStatus(CheckTile tile, bool ok, string badge, string detail, bool showFix, string? fixLabel = null)
    {
        tile.PillText.Text = badge;
        tile.PillText.Foreground = ok ? Look.Good : Look.Warn;
        tile.Pill.Background = new SolidColorBrush(ok ? Color.FromArgb(0x32, 0x2C, 0xE5, 0x9B) : Color.FromArgb(0x32, 0xFF, 0xB0, 0x20));
        tile.Pill.BorderBrush = ok ? Look.Good : Look.Warn;
        tile.Root.BorderBrush = ok ? new SolidColorBrush(Color.FromArgb(0x66, 0x2C, 0xE5, 0x9B)) : new SolidColorBrush(Color.FromArgb(0x88, 0xFF, 0xB0, 0x20));
        tile.Detail.Text = detail;
        if (fixLabel is not null) tile.FixBtn.Content = fixLabel;
        tile.FixBtn.Visibility = showFix ? Visibility.Visible : Visibility.Collapsed;
    }

    private void EnsureWebView2CheckedAsync()
    {
        if (webView2Checked) return;
        _ = Task.Run(() =>
        {
            try { cachedWebView2Version = CoreWebView2Environment.GetAvailableBrowserVersionString(null); }
            catch { cachedWebView2Version = null; }
            finally
            {
                webView2Checked = true;
                _ = Dispatcher.BeginInvoke(() => Refresh());
            }
        });
    }

    public void UpdateMicVu(double level)
    {
        var track = vuBarFill.Parent as FrameworkElement;
        var maxW = track is not null && track.ActualWidth > 12 ? track.ActualWidth : 180;
        var clamped = Math.Clamp(level, 0, 1);
        vuBarFill.Width = Math.Max(4, maxW * clamped);
        vuBarFill.Background = clamped > 0.72 ? Look.Warn : clamped > 0.08 ? Look.Good : Look.Accent;
    }

    public void Refresh(int? cachedMicCount = null)
    {
        int passed = 0;
        var e = main.Engine;

        // 1. AI Core Auth
        if (e.BrainReady)
        {
            passed++;
            SetTileStatus(tileCore, true, L.T("READY", "ГОТОВО"), $"{main.Settings.Model.Kind} · {main.Settings.Model.Model}", showFix: false);
        }
        else
        {
            SetTileStatus(
                tileCore,
                false,
                e.BrainChecking ? L.T("SYNC", "СИНХР") : L.T("ACTION", "ВХІД"),
                Native.Prefix(e.BrainStatus, 48),
                showFix: !e.BrainChecking,
                fixLabel: L.T("Sign in / Check", "Увійти / Перев."));
        }

        // 2. Parakeet v3 STT
        var st = SpeechSetup.Status;
        if (st.ParakeetMultiInstalled)
        {
            passed++;
            SetTileStatus(tileStt, true, L.T("READY", "ГОТОВО"), L.T("Parakeet v3 EN+UA installed", "Parakeet v3 EN+UA встановлено"), showFix: false);
        }
        else if (st.Ready)
        {
            passed++;
            SetTileStatus(tileStt, true, L.T("READY", "ГОТОВО"), L.T($"Active: {st.Active} (v3 optional)", $"Активно: {st.Active}"), showFix: st.Installing is null, fixLabel: L.T("Upgrade v3", "Оновити v3"));
        }
        else
        {
            var msg = st.Installing is { } p
                ? L.T($"Installing {(int)(p.Fraction * 100)}%...", $"Встановлення {(int)(p.Fraction * 100)}%...")
                : L.T("Local speech model not installed", "Модель мовлення не встановлено");
            SetTileStatus(tileStt, false, L.T("SETUP", "СТАРТ"), msg, showFix: st.Installing is null, fixLabel: L.T("Install Parakeet v3", "Встановити v3"));
        }

        // 3. Live Mic + VU Meter (uses cached count from RefreshMic to avoid COM enumeration on every Engine tick)
        if (cachedMicCount.HasValue && cachedMicCount.Value >= 0)
            lastKnownMicCount = cachedMicCount.Value;
        int micCount = lastKnownMicCount;
        if (micCount < 0)
        {
            try { micCount = lastKnownMicCount = main.MicDevices().Count; } catch { micCount = 0; }
        }
        if (micCount > 0)
        {
            passed++;
            var micState = main.ContinuousActive ? L.T("Live", "Активний")
                : main.StandbyActive ? L.T("Standby", "Очікування")
                : L.T("Idle", "Вимкнений");
            SetTileStatus(tileMic, true, $"{micCount} MIC", $"{micState} · {L.MicCount(micCount)}", showFix: !main.ContinuousActive && main.Settings.VoiceMode == "toggle", fixLabel: L.T("Start Mic", "Увімк. мікр."));
        }
        else
        {
            SetTileStatus(tileMic, false, L.T("NO MIC", "НЕМАЄ"), L.T("Check Windows microphone privacy", "Перевірте дозвіл мікрофона Windows"), showFix: true, fixLabel: L.T("Mic Privacy", "Дозволи"));
        }

        // 4. Hotkeys 5/5
        int keysOk = 0;
        static bool KeyOk(string txt) => !txt.StartsWith("No hotkey", StringComparison.OrdinalIgnoreCase) && !txt.StartsWith("Немає вільної", StringComparison.OrdinalIgnoreCase);
        if (KeyOk(main.TypeComboText)) keysOk++;
        if (KeyOk(main.MuteOthersComboText)) keysOk++;
        if (KeyOk(main.StopComboText)) keysOk++;
        if (KeyOk(main.SnipComboText)) keysOk++;
        if (KeyOk(main.RadialComboText)) keysOk++;
        if (keysOk == 5)
        {
            passed++;
            SetTileStatus(tileHotkeys, true, "5/5 OK", L.T("All 5 global hotkeys registered", "Усі 5 глобальних клавіш активні"), showFix: false);
        }
        else
        {
            SetTileStatus(tileHotkeys, false, $"{keysOk}/5", L.T($"{5 - keysOk} hotkey conflict(s) detected", $"Конфлікт клавіш: {5 - keysOk}"), showFix: true, fixLabel: L.T("Fix Hotkeys", "Налаштувати"));
        }

        // 5. WebView2 Runtime
        if (!webView2Checked)
        {
            SetTileStatus(tileWebView2, true, "...", L.T("Checking WebView2...", "Перевірка WebView2..."), showFix: false);
        }
        else if (!string.IsNullOrWhiteSpace(cachedWebView2Version))
        {
            passed++;
            SetTileStatus(tileWebView2, true, "READY", $"Edge WebView2 v{cachedWebView2Version}", showFix: false);
        }
        else
        {
            SetTileStatus(tileWebView2, false, L.T("MISSING", "НЕМАЄ"), L.T("Needed for Autonomous Browser", "Потрібен для фонового браузера"), showFix: true, fixLabel: L.T("Get WebView2", "Завантажити"));
        }

        // 6. Wake Pack (TenVad + KWS)
        if (SpeechSetup.WakePackInstalled)
        {
            passed++;
            SetTileStatus(tileWake, true, L.T("ACTIVE", "АКТИВНО"), L.T("TenVad + KWS low-CPU standby", "TenVad + KWS низьке навантаження ЦП"), showFix: false);
        }
        else
        {
            SetTileStatus(tileWake, false, L.T("OPTIONAL", "ОПЦІЙНО"), L.T("~18 MB for 95% lower standby CPU", "~18 МБ для економії ЦП у очікуванні"), showFix: !SpeechSetup.AuxBusy, fixLabel: L.T("Install ~18 MB", "Встановити"));
            tileWake.FixBtn.IsEnabled = !SpeechSetup.AuxBusy;
        }

        summaryText.Text = passed == 6
            ? L.T("PRE-FLIGHT NOMINAL · 6 / 6 SYSTEMS GREEN", "ПЕРЕВІРКА ПРОЙДЕНА · 6 / 6 СИСТЕМ У НОРМІ")
            : L.T($"PRE-FLIGHT STATUS · {passed} / 6 GREEN · 1-click fixes ready below", $"СТАН СИСТЕМ · {passed} / 6 ГОТОВО · швидке виправлення нижче");
        summaryText.Foreground = passed == 6 ? Look.Good : Look.Accent;
    }
}

internal sealed partial class SettingsWindow
{
    // ---- Tab 00 Console & Tab 01 Core Fields ----
    private readonly HologramOrb deckOrb = new() { Width = 52, Height = 52, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly VoiceWaveCanvas deckWave = new() { Height = 28, Margin = new Thickness(0, 4, 0, 6) };
    private readonly TextBlock deckTelemetry = new() { FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Accent };
    private readonly TextBlock deckLatency = new() { FontFamily = Look.Mono, FontSize = 9.5, Foreground = Look.Soft, Margin = new Thickness(0, 2, 0, 0) };

    private readonly TextBlock brainStatus = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
    private readonly Button checkBrain = new() { Content = L.T("Re-check core", "Перевірити ядро"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 8, 0) };
    private readonly Button signInBtn = new() { Content = L.T("Sign in", "Увійти"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 8, 0), BorderBrush = Look.Accent };
    private readonly Button getAgyBtn = new() { Content = L.T("Get Antigravity CLI", "Завантажити Antigravity CLI"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };

    private readonly StackPanel agyPanel = new();
    private readonly StackPanel claudePanel = new();
    private readonly StackPanel codexPanel = new();
    private readonly StackPanel serverPanel = new();
    private readonly StackPanel serverKeyRow = new();
    private readonly StackPanel localPresetRow = new();
    private readonly StackPanel apiPresetRow = new();
    private TextBox serverUrlBox = null!;
    private TextBox serverFastBox = null!;
    private TextBox serverStrongBox = null!;
    private PasswordBox serverKeyBox = null!;
    private readonly TextBlock serverKeyStatus = new() { FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 4, 0, 0) };
    private readonly ComboBox serverModelPick = new() { MinWidth = 240, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock serverFetchNote = new() { FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private bool fillingServerModels;

    private readonly TextBlock watchStatus = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button stopWatchBtn = new() { Content = L.T("Stop watching", "Зупинити") };

    private readonly TextBlock liveStatusText = new() { FontFamily = Look.Mono, FontSize = 11, Foreground = Look.Soft, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly Border liveCaptionsBox = new() { Background = new SolidColorBrush(Color.FromArgb(0x66, 0x05, 0x0B, 0x15)), BorderBrush = Look.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7), Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock liveUserCaption = new() { FontSize = 11, Foreground = Look.Soft, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock liveModelCaption = new() { FontSize = 12, Foreground = Look.Ink, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
    private readonly TextBlock liveKeyStatus = new() { FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock liveBudgetText = new() { FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Accent, Margin = new Thickness(0, 8, 0, 4) };
    private readonly Button liveStartBtn = new() { Content = L.T("Start Vision Live", "Запустити Vision Live"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 8, 0), BorderBrush = Look.Accent };
    private readonly TextBlock spatialStatusText = new() { FontFamily = Look.Mono, FontSize = 11, Foreground = Look.Soft, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6) };
    private readonly Button spatialOpenBtn = new() { Content = L.T("Open Spatial Lab", "Відкрити просторовий HUD"), Margin = new Thickness(0, 4, 8, 6), BorderBrush = Look.Accent };
    private readonly Button spatialCompactBtn = new() { Content = L.T("Compact OS Gesture HUD", "Компактний HUD жестів"), Margin = new Thickness(0, 4, 0, 6) };
    private readonly TextBlock seatStatusText = new() { FontFamily = Look.Mono, FontSize = 11, Foreground = Look.Soft, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 6) };
    private readonly TextBlock seatFeedbackText = new() { FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly Button seatEnableAdminBtn = new() { Content = L.T("Enable Child Sessions (1-Time Admin)", "Увімкнути Child Sessions (1× адмін)"), Margin = new Thickness(0, 4, 8, 4), BorderBrush = Look.Warn };
    private readonly Button seatStartBtn = new() { Content = L.T("Start Seat 1", "Запустити Seat 1"), Margin = new Thickness(0, 4, 8, 4), BorderBrush = Look.Accent };
    private readonly Button seatPipBtn = new() { Content = L.T("Show PiP", "Показати PiP"), Margin = new Thickness(0, 4, 0, 4) };

    private readonly TextBlock lastAnswerText = new() { Foreground = Look.Ink, FontSize = 13, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel historyList = new();
    private readonly TextBlock historyNote = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 10, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock missionsSummary = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, Margin = new Thickness(0, 0, 0, 6) };
    private readonly StackPanel missionsList = new();
    private readonly StackPanel bgApprovalsInline = new();
    private readonly Button browserPopBtn = new() { BorderBrush = Look.Accent };
    private readonly StackPanel undoList = new();
    private readonly TextBlock undoFeedback = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 10, Margin = new Thickness(0, 6, 0, 0) };
    private int lastHistoryVer = -1, lastMissionVer = -1, lastUndoVer = -1;

    private StackPanel BuildConsolePage()
    {
        var pageConsole = new StackPanel();

        // 00.1 Command Deck
        var deckCard = Card(
            L.T("COMMAND DECK // HOLOGRAPHIC CORE", "КОМАНДНИЙ ЦЕНТР // ГОЛОГРАФІЧНЕ ЯДРО"),
            0,
            "console hud orb core telemetry командний центр голографічне ядро");
        var deckDock = new DockPanel { LastChildFill = true };
        var deckPreviewBtn = new Button
        {
            Content = L.T("Preview HUD", "Тест HUD"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            BorderBrush = Look.Accent,
        };
        deckPreviewBtn.Click += (_, _) => main.PreviewSpeechHud();
        DockPanel.SetDock(deckPreviewBtn, Dock.Right);
        DockPanel.SetDock(deckOrb, Dock.Left);
        deckDock.Children.Add(deckPreviewBtn);
        deckDock.Children.Add(deckOrb);
        var deckCenter = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        deckCenter.Children.Add(deckWave);
        deckCenter.Children.Add(deckTelemetry);
        deckCenter.Children.Add(deckLatency);
        deckDock.Children.Add(deckCenter);
        deckCard.Children.Add(deckDock);
        pageConsole.Children.Add(deckCard.Parent as UIElement);

        // 00.2 6-Check Live Pre-Flight Health Deck
        var healthCard = Card(
            L.T("PRE-FLIGHT HEALTH DECK // 6 LIVE CHECKS", "ПЕРЕВІРКА ГОТОВНОСТІ // 6 LIVE-СИСТЕМ"),
            0,
            "health preflight diagnostics mic vu meter parakeet webview2 wake hotkeys auth перевірка мікрофон діагностика");
        var consoleDeck = new PreFlightHealthDeck(main, idx => SelectTab(idx));
        healthDecks.Add(consoleDeck);
        healthCard.Children.Add(consoleDeck);
        pageConsole.Children.Add(healthCard.Parent as UIElement);

        // 00.3 Quick Directive Console
        var cmdCard = Card(
            L.T("DIRECTIVE CONSOLE // QUICK COMMAND", "КОНСОЛЬ КОМАНД // ШВИДКИЙ ЗАПИТ"),
            0,
            "directive command prompt console execute команда запит виконати");
        var cmdBox = GlassTextBox(L.T("Type a directive or question (Enter to run)...", "Введіть команду або питання (Enter — виконати)..."), multiLine: false);
        var cmdRun = new Button { Content = L.T("Execute", "Виконати"), Margin = new Thickness(8, 0, 0, 0), BorderBrush = Look.Accent };
        void SendConsoleCmd()
        {
            var t = cmdBox.Text.Trim();
            if (t.Length == 0) return;
            cmdBox.Clear();
            main.Engine.Handle(t);
        }
        cmdRun.Click += (_, _) => SendConsoleCmd();
        cmdBox.KeyDown += (_, ke) => { if (ke.Key == Key.Enter) { SendConsoleCmd(); ke.Handled = true; } };
        var cmdRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(cmdRun, Dock.Right);
        cmdRow.Children.Add(cmdRun);
        cmdRow.Children.Add(cmdBox);
        cmdCard.Children.Add(cmdRow);
        pageConsole.Children.Add(cmdCard.Parent as UIElement);

        // 00.4 Mission Control & Background Approvals
        var missionCard = Card(
            L.T("MISSION CONTROL // PARALLEL AGENTS", "ЦЕНТР МІСІЙ // ПАРАЛЕЛЬНІ АГЕНТИ"),
            0,
            "mission background agents parallel browser approval місії фонові агенти браузер");
        var missionHdr = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        browserPopBtn.Content = L.T("Pop out Invisible Browser", "Відкрити фоновий браузер");
        browserPopBtn.Click += (_, _) => main.ToggleInvisibleBrowser();
        DockPanel.SetDock(browserPopBtn, Dock.Right);
        missionHdr.Children.Add(browserPopBtn);
        missionHdr.Children.Add(missionsSummary);
        missionCard.Children.Add(missionHdr);
        missionCard.Children.Add(bgApprovalsInline);
        missionCard.Children.Add(missionsList);
        pageConsole.Children.Add(missionCard.Parent as UIElement);

        // 00.5 Undo Journal
        var undoCard = Card(
            L.T("UNDO JOURNAL // REVERSIBLE FILE ACTIONS", "ЖУРНАЛ ВІДМІНИ // ЗВОРОТНІ ДІЇ З ФАЙЛАМИ"),
            0,
            "undo revert rollback journal files відміна скасувати файли");
        var undoBtns = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        var undoLastBtn = new Button { Content = L.T("Undo Last", "Скасувати останню"), Margin = new Thickness(0, 0, 8, 4), BorderBrush = Look.Accent };
        undoLastBtn.Click += (_, _) =>
        {
            var (ok, msg) = UndoBridge.Revert();
            undoFeedback.Text = msg;
            undoFeedback.Foreground = ok ? Look.Good : Look.Warn;
            Refresh();
        };
        var undoClearBtn = new Button { Content = L.T("Clear journal", "Очистити журнал"), Margin = new Thickness(0, 0, 0, 4), BorderBrush = Look.Line };
        undoClearBtn.Click += (_, _) =>
        {
            UndoBridge.Clear();
            undoFeedback.Text = L.T("Undo journal cleared.", "Журнал очищено.");
            undoFeedback.Foreground = Look.Soft;
            Refresh();
        };
        undoBtns.Children.Add(undoLastBtn);
        undoBtns.Children.Add(undoClearBtn);
        undoCard.Children.Add(undoBtns);
        undoCard.Children.Add(undoList);
        undoCard.Children.Add(undoFeedback);
        pageConsole.Children.Add(undoCard.Parent as UIElement);

        // 00.6 Latest Response
        var lastCard = Card(
            L.T("LATEST RESPONSE // QUICK ACTIONS", "ОСТАННЯ ВІДПОВІДЬ // ШВИДКІ ДІЇ"),
            0,
            "latest answer repeat copy clear history остання відповідь копіювати повторити");
        lastCard.Children.Add(lastAnswerText);
        var lastBtns = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        var repeatBtn = new Button { Content = L.T("Repeat aloud", "Повторити вголос"), Margin = new Thickness(0, 0, 8, 4), BorderBrush = Look.Accent };
        repeatBtn.Click += (_, _) => main.Engine.RepeatLastAnswer();
        var copyBtn = new Button { Content = L.T("Copy last answer", "Копіювати відповідь"), Margin = new Thickness(0, 0, 8, 4) };
        copyBtn.Click += (_, _) => { var m = main.Engine.CopyLastAnswer(); historyNote.Text = m; };
        var clearHistBtn = new Button { Content = L.T("Clear history", "Очистити історію"), Margin = new Thickness(0, 0, 0, 4), BorderBrush = Look.Line };
        clearHistBtn.Click += (_, _) => main.Engine.ClearHistory();
        lastBtns.Children.Add(repeatBtn);
        lastBtns.Children.Add(copyBtn);
        lastBtns.Children.Add(clearHistBtn);
        lastCard.Children.Add(lastBtns);
        lastCard.Children.Add(historyNote);
        pageConsole.Children.Add(lastCard.Parent as UIElement);

        // 00.7 Transcript History
        var histCard = Card(
            L.T("TRANSCRIPT // RECENT HISTORY", "ЖУРНАЛ // ОСТАННІ ЗАПИТИ"),
            0,
            "transcript history requests log журнал історія запити");
        histCard.Children.Add(historyList);
        pageConsole.Children.Add(histCard.Parent as UIElement);

        return pageConsole;
    }

    private StackPanel BuildCorePage()
    {
        var settings = main.Settings;
        var caps = main.Engine.Capabilities;
        var pageCore = new StackPanel();

        // Replace static Welcome text with interactive 6-Check Live Pre-Flight Health Deck!
        if (welcome)
        {
            var setupBanner = Card(
                L.T("PRE-FLIGHT QUICK START // LIVE SYSTEM CHECK", "ШВИДКИЙ СТАРТ // LIVE-ПЕРЕВІРКА СИСТЕМ"),
                1,
                "welcome quick start preflight setup health швидкий старт перевірка");
            var welcomeDeck = new PreFlightHealthDeck(main, idx => SelectTab(idx));
            healthDecks.Add(welcomeDeck);
            setupBanner.Children.Add(welcomeDeck);
            pageCore.Children.Add(setupBanner.Parent as UIElement);
        }

        // 01.1 Neural Core Multi-Provider
        var brainCard = Card(
            L.T("NEURAL CORE // MULTI-PROVIDER", "НЕЙРОЯДРО // МУЛЬТИПРОВАЙДЕР"),
            1,
            "ai brain model provider antigravity gemini claude codex ollama lm studio api key нейроядро модель провайдер");
        var provKinds = new[] { ModelKind.Antigravity, ModelKind.Claude, ModelKind.ChatGpt, ModelKind.Local, ModelKind.Api };
        var provLabels = new[]
        {
            L.T("Antigravity (Zero Keys)", "Antigravity (без ключів)"),
            "Claude Code",
            "GPT Codex",
            L.T("Local (LM Studio/Ollama)", "Локальна модель"),
            L.T("API Key", "API-ключ"),
        };
        void SyncProviderPanels()
        {
            var k = settings.Model.Kind;
            agyPanel.Visibility = k == ModelKind.Antigravity ? Visibility.Visible : Visibility.Collapsed;
            claudePanel.Visibility = k == ModelKind.Claude ? Visibility.Visible : Visibility.Collapsed;
            codexPanel.Visibility = k == ModelKind.ChatGpt ? Visibility.Visible : Visibility.Collapsed;
            serverPanel.Visibility = k is ModelKind.Local or ModelKind.Api ? Visibility.Visible : Visibility.Collapsed;
            localPresetRow.Visibility = k == ModelKind.Local ? Visibility.Visible : Visibility.Collapsed;
            apiPresetRow.Visibility = k == ModelKind.Api ? Visibility.Visible : Visibility.Collapsed;
            serverKeyRow.Visibility = k == ModelKind.Api ? Visibility.Visible : Visibility.Collapsed;
        }
        brainCard.Children.Add(Chips("provider", provLabels, Math.Max(0, Array.IndexOf(provKinds, settings.Model.Kind)), i =>
        {
            var next = provKinds[i];
            if (settings.Model.Kind == next) return;
            settings.Model.Kind = next;
            if (next == ModelKind.Antigravity)
            {
                settings.Model.Address = "";
                settings.Model.Model = AntigravitySession.DefaultFastModel;
                settings.Model.Strong = AntigravitySession.DefaultStrongModel;
            }
            else if (next == ModelKind.Claude)
            {
                settings.Model.Address = "";
                settings.Model.Model = "claude-sonnet-5-5";
                settings.Model.Strong = "claude-opus-5-5";
            }
            else if (next == ModelKind.ChatGpt)
            {
                settings.Model.Address = "";
                settings.Model.Model = CodexSession.DefaultFastModel;
                settings.Model.Strong = CodexSession.DefaultStrongModel;
            }
            else if (next == ModelKind.Local)
            {
                if (string.IsNullOrWhiteSpace(settings.Model.Address) || !settings.Model.Address.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase))
                    settings.Model.Address = "http://localhost:1234/v1";
                settings.Model.Model = "";
                settings.Model.Strong = "";
            }
            else
            {
                if (string.IsNullOrWhiteSpace(settings.Model.Address) || settings.Model.Address.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase))
                    settings.Model.Address = "https://generativelanguage.googleapis.com/v1beta/openai";
                settings.Model.Model = "gemini-2.5-flash";
                settings.Model.Strong = "";
            }
            serverUrlBox.Text = settings.Model.Address;
            serverFastBox.Text = settings.Model.Model;
            serverStrongBox.Text = settings.Model.Strong;
            serverModelPick.Visibility = Visibility.Collapsed;
            serverFetchNote.Text = "";
            SyncProviderPanels();
            main.ReloadModel();
        }));
        brainStatus.Margin = new Thickness(0, 8, 0, 0);
        brainCard.Children.Add(brainStatus);

        // Antigravity panel
        agyPanel.Children.Add(new TextBlock { Text = L.T("Fast planner model", "Швидка модель планування"), Foreground = Look.Soft, Margin = new Thickness(0, 12, 0, 6) });
        var fastIdx = Math.Max(0, caps.FastModels.ToList().FindIndex(m => m.Id == settings.Model.Model));
        agyPanel.Children.Add(Chips("fast-model", caps.FastModels.Select(m => m.Label).ToArray(), fastIdx, i =>
        {
            var chosen = caps.FastModels[i].Id;
            if (settings.Model.Model == chosen) return;
            settings.Model.Model = chosen;
            main.ReloadModel();
        }));
        agyPanel.Children.Add(new TextBlock { Text = L.T("Heavy reasoning model (escalation)", "Складна модель (ескалація)"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        var strongIdx = Math.Max(0, caps.StrongModels.ToList().FindIndex(m => m.Id == settings.Model.Strong));
        agyPanel.Children.Add(Chips("strong-model", caps.StrongModels.Select(m => m.Label).ToArray(), strongIdx, i =>
        {
            var chosen = caps.StrongModels[i].Id;
            if (settings.Model.Strong == chosen) return;
            settings.Model.Strong = chosen;
            main.ReloadModel();
        }));
        brainCard.Children.Add(agyPanel);

        // Claude Code panel
        var claudeFast = new[] { "claude-sonnet-5-5", "claude-sonnet-4-6" };
        var claudeStrong = new[] { "claude-opus-5-5", "claude-opus-4-6" };
        claudePanel.Children.Add(new TextBlock { Text = L.T("Fast planner model", "Швидка модель"), Foreground = Look.Soft, Margin = new Thickness(0, 12, 0, 6) });
        claudePanel.Children.Add(Chips("claude-fast", claudeFast, Math.Max(0, Array.IndexOf(claudeFast, settings.Model.Model)), i => { settings.Model.Model = claudeFast[i]; main.ReloadModel(); }));
        claudePanel.Children.Add(new TextBlock { Text = L.T("Heavy reasoning model", "Складна модель"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        claudePanel.Children.Add(Chips("claude-strong", claudeStrong, Math.Max(0, Array.IndexOf(claudeStrong, settings.Model.Strong)), i => { settings.Model.Strong = claudeStrong[i]; main.ReloadModel(); }));
        claudePanel.Children.Add(Note(L.T("Uses your local Claude Code login (zero API keys). Strips ANTHROPIC_API_KEY.", "Використовує ваш локальний вхід Claude Code (без API-ключів).")));
        brainCard.Children.Add(claudePanel);

        // GPT Codex panel
        var codexFast = new[] { "auto", "gpt-6-luna", "gpt-5.4" };
        var codexFastLabels = new[] { L.T("Auto (Account Default)", "Авто (за акаунтом)"), "gpt-6-luna", "gpt-5.4" };
        var codexStrong = new[] { "auto", "gpt-6-luna", "gpt-5.4", "o3" };
        var codexStrongLabels = new[] { L.T("Auto (Account Default)", "Авто (за акаунтом)"), "gpt-6-luna", "gpt-5.4", "o3" };
        codexPanel.Children.Add(new TextBlock { Text = L.T("Fast planner model", "Швидка модель"), Foreground = Look.Soft, Margin = new Thickness(0, 12, 0, 6) });
        codexPanel.Children.Add(Chips("codex-fast", codexFastLabels, Math.Max(0, Array.IndexOf(codexFast, settings.Model.Model)), i => { settings.Model.Model = codexFast[i]; main.ReloadModel(); }));
        codexPanel.Children.Add(new TextBlock { Text = L.T("Heavy reasoning model", "Складна модель"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        codexPanel.Children.Add(Chips("codex-strong", codexStrongLabels, Math.Max(0, Array.IndexOf(codexStrong, settings.Model.Strong)), i => { settings.Model.Strong = codexStrong[i]; main.ReloadModel(); }));
        codexPanel.Children.Add(Note(L.T("Uses your ChatGPT Codex CLI login (npm i -g @openai/codex && codex login). Strips OPENAI_API_KEY and auto-picks a model supported by your account.", "Використовує ваш вхід ChatGPT Codex CLI (без API-ключів) та автоматично обирає доступну модель.")));
        brainCard.Children.Add(codexPanel);

        // Local / API server panel
        localPresetRow.Margin = new Thickness(0, 10, 0, 6);
        var lmBtn = new Button { Content = "LM Studio (:1234)", Margin = new Thickness(0, 0, 8, 0) };
        lmBtn.Click += (_, _) => { serverUrlBox.Text = "http://localhost:1234/v1"; settings.Model.Address = serverUrlBox.Text; main.ReloadModel(); };
        var ollamaBtn = new Button { Content = "Ollama (:11434)" };
        ollamaBtn.Click += (_, _) => { serverUrlBox.Text = "http://localhost:11434/v1"; settings.Model.Address = serverUrlBox.Text; main.ReloadModel(); };
        localPresetRow.Orientation = Orientation.Horizontal;
        localPresetRow.Children.Add(lmBtn);
        localPresetRow.Children.Add(ollamaBtn);
        serverPanel.Children.Add(localPresetRow);

        apiPresetRow.Margin = new Thickness(0, 10, 0, 6);
        apiPresetRow.Orientation = Orientation.Horizontal;
        foreach (var (pName, pAddr, pModel) in new[]
        {
            ("Gemini AI Studio", "https://generativelanguage.googleapis.com/v1beta/openai", "gemini-2.5-flash"),
            ("OpenAI", "https://api.openai.com/v1", "gpt-4.1-mini"),
            ("OpenRouter", "https://openrouter.ai/api/v1", "google/gemini-2.5-flash"),
        })
        {
            var pb = new Button { Content = pName, Margin = new Thickness(0, 0, 8, 0) };
            pb.Click += (_, _) =>
            {
                serverUrlBox.Text = pAddr;
                serverFastBox.Text = pModel;
                serverStrongBox.Text = "";
                settings.Model.Address = pAddr;
                settings.Model.Model = pModel;
                settings.Model.Strong = "";
                serverModelPick.Visibility = Visibility.Collapsed;
                main.ReloadModel();
            };
            apiPresetRow.Children.Add(pb);
        }
        serverPanel.Children.Add(apiPresetRow);

        serverUrlBox = Look.GlassTextBox("https://.../v1", monospace: true);
        serverFastBox = Look.GlassTextBox("fast-model-id", monospace: true);
        serverStrongBox = Look.GlassTextBox("strong-model-id (optional)", monospace: true);
        serverUrlBox.Text = settings.Model.Address;
        serverFastBox.Text = settings.Model.Model;
        serverStrongBox.Text = settings.Model.Strong;

        serverPanel.Children.Add(new TextBlock { Text = L.T("Server URL (OpenAI-compatible /v1)", "URL сервера (OpenAI-сумісний /v1)"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 4, 0, 3) });
        serverPanel.Children.Add(serverUrlBox);

        var modelRow = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        modelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        modelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        modelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var mf = new StackPanel();
        mf.Children.Add(new TextBlock { Text = L.T("Fast model ID", "Швидка модель"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 0, 0, 3) });
        mf.Children.Add(serverFastBox);
        var ms = new StackPanel();
        ms.Children.Add(new TextBlock { Text = L.T("Strong model ID (optional)", "Складна модель (опційно)"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 0, 0, 3) });
        ms.Children.Add(serverStrongBox);
        Grid.SetColumn(mf, 0); Grid.SetColumn(ms, 2);
        modelRow.Children.Add(mf); modelRow.Children.Add(ms);
        serverPanel.Children.Add(modelRow);

        serverModelPick.SelectionChanged += (_, _) =>
        {
            if (fillingServerModels || serverModelPick.SelectedItem is not string chosen) return;
            serverFastBox.Text = chosen;
        };
        serverPanel.Children.Add(serverModelPick);

        serverKeyBox = Look.GlassPasswordBox(width: 260);
        var saveKeyBtn = new Button { Content = L.T("Save key (DPAPI)", "Зберегти ключ"), Margin = new Thickness(8, 0, 6, 0), BorderBrush = Look.Accent };
        saveKeyBtn.Click += (_, _) =>
        {
            settings.Model.Address = serverUrlBox.Text.Trim();
            if (settings.Model.KeyName is not { } kn) { serverKeyStatus.Text = L.T("Enter a valid https URL first.", "Введіть коректний https URL."); return; }
            var secret = serverKeyBox.Password.Trim();
            if (secret.Length == 0) return;
            serverKeyBox.Clear();
            main.SaveProviderKey(kn, secret);
        };
        var delKeyBtn = new Button { Content = L.T("Delete key", "Видалити") };
        delKeyBtn.Click += (_, _) =>
        {
            settings.Model.Address = serverUrlBox.Text.Trim();
            if (settings.Model.KeyName is { } kn) main.DeleteProviderKey(kn);
        };
        serverKeyRow.Margin = new Thickness(0, 8, 0, 0);
        serverKeyRow.Children.Add(new TextBlock { Text = L.T("API key (encrypted with Windows DPAPI, never stored in plaintext)", "API-ключ (шифрується Windows DPAPI)"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 0, 0, 3) });
        var keyWrap = new WrapPanel();
        keyWrap.Children.Add(serverKeyBox);
        keyWrap.Children.Add(saveKeyBtn);
        keyWrap.Children.Add(delKeyBtn);
        serverKeyRow.Children.Add(keyWrap);
        serverKeyRow.Children.Add(serverKeyStatus);
        serverPanel.Children.Add(serverKeyRow);

        var serverActions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var fetchModelsBtn = new Button { Content = L.T("Fetch models", "Отримати моделі"), Margin = new Thickness(0, 0, 8, 0) };
        fetchModelsBtn.Click += async (_, _) =>
        {
            settings.Model.Address = serverUrlBox.Text.Trim();
            serverFetchNote.Text = L.T("Fetching /models...", "Завантаження /models...");
            try
            {
                var models = await main.FetchServerModelsAsync();
                fillingServerModels = true;
                serverModelPick.Items.Clear();
                foreach (var m in models) serverModelPick.Items.Add(m);
                fillingServerModels = false;
                serverModelPick.Visibility = models.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (models.Count > 0 && string.IsNullOrWhiteSpace(serverFastBox.Text)) serverFastBox.Text = models[0];
                serverFetchNote.Text = L.T($"Loaded {models.Count} models.", $"Завантажено {models.Count} моделей.");
            }
            catch (Exception ex)
            {
                fillingServerModels = false;
                serverFetchNote.Text = ex.Message;
            }
        };
        var applyServerBtn = new Button { Content = L.T("Apply & Check", "Застосувати"), BorderBrush = Look.Accent };
        applyServerBtn.Click += (_, _) =>
        {
            settings.Model.Address = serverUrlBox.Text.Trim();
            settings.Model.Model = serverFastBox.Text.Trim();
            settings.Model.Strong = serverStrongBox.Text.Trim();
            main.ReloadModel();
        };
        serverActions.Children.Add(fetchModelsBtn);
        serverActions.Children.Add(applyServerBtn);
        serverPanel.Children.Add(serverActions);
        serverPanel.Children.Add(serverFetchNote);
        brainCard.Children.Add(serverPanel);

        SyncProviderPanels();

        checkBrain.Click += (_, _) => _ = main.Engine.CheckBrain();
        signInBtn.Click += (_, _) => main.LaunchProviderLogin();
        getAgyBtn.Click += (_, _) => main.OpenAntigravityInstallPage();
        var brainBtns = new WrapPanel();
        brainBtns.Children.Add(checkBrain);
        brainBtns.Children.Add(signInBtn);
        brainBtns.Children.Add(getAgyBtn);
        brainCard.Children.Add(brainBtns);
        brainCard.Children.Add(Note(L.T(
            "Antigravity stays the zero-key default. Switch anytime to Claude Code, GPT Codex, local LM Studio/Ollama, or your own API key.",
            "Antigravity залишається за замовчуванням без API-ключів. Можна будь-коли перемкнутись на Claude Code, GPT Codex, LM Studio/Ollama або API-ключ.")));
        pageCore.Children.Add(brainCard.Parent as UIElement);

        // 01.2 Optical Vision & HUD
        var visionCard = Card(
            L.T("OPTICAL VISION & ON-SCREEN HUD", "ОПТИЧНИЙ ЗІР ТА HUD НА ЕКРАНІ"),
            1,
            "vision screenshot pictures visual critic ocr highlight зір скріншот підсвітка");
        var visionIds = new[] { "auto", "on", "off" };
        var visionLabels = new[] { L.T("Always look first", "Завжди дивитись"), L.T("Only when asked", "Лише за запитом"), L.T("Off (names only)", "Вимкнено") };
        visionCard.Children.Add(Chips("vision", visionLabels, Math.Max(0, Array.IndexOf(visionIds, settings.Pictures)), i =>
        {
            settings.Pictures = visionIds[i];
            main.Save();
        }));
        visionCard.Children.Add(new TextBlock { Text = L.T("Fresh-eyes visual critic (verify before done)", "Візуальний критик (перевірка перед завершенням)"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        visionCard.Children.Add(Chips("visual-critic", new[] { L.T("On (auto-zoom & verify)", "Увімк. (перевірка з zoom)"), L.T("Off", "Вимк.") }, settings.VisualCritic ? 0 : 1, i =>
        {
            settings.VisualCritic = i == 0;
            main.Save();
        }));
        var hudBtns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var testHud = new Button { Content = L.T("Test HUD highlight", "Тест підсвітки"), Margin = new Thickness(0, 0, 8, 0), BorderBrush = Look.Accent };
        testHud.Click += (_, _) => main.TestHighlight();
        var clearHud = new Button { Content = L.T("Clear highlights", "Очистити позначки") };
        clearHud.Click += (_, _) => main.ClearHighlights();
        hudBtns.Children.Add(testHud);
        hudBtns.Children.Add(clearHud);
        visionCard.Children.Add(hudBtns);
        visionCard.Children.Add(Note(L.T(
            "DWM pixel-exact bounds + WinRT OCR + fast UIA3 FindAllBuildCache + Explorer COM context. On-screen sketches are excluded from screenshots.",
            "Точні межі DWM + WinRT OCR + швидкий UIA3 + контекст Explorer COM. Малюнки на екрані приховано зі скриншотів.")));
        pageCore.Children.Add(visionCard.Parent as UIElement);

        // 01.3 Watch Mode
        var watchCard = Card(
            L.T("WATCH MODE // CONTINUOUS VISUAL MONITOR", "РЕЖИМ СПОСТЕРЕЖЕННЯ // МОНІТОР ЕКРАНА"),
            1,
            "watch mode pixel diff obs render monitor спостереження монітор");
        watchCard.Children.Add(Chips("watch-mode", new[] { L.T("Enabled (pixel-diff + vision)", "Увімк. (порівняння пікселів)"), L.T("Off", "Вимк.") }, settings.WatchModeEnabled ? 0 : 1, i =>
        {
            settings.WatchModeEnabled = i == 0;
            main.Save();
        }));
        watchCard.Children.Add(new TextBlock { Text = L.T("Sampling interval", "Інтервал опитування"), Foreground = Look.Soft, Margin = new Thickness(0, 8, 0, 6) });
        var wIntervals = new[] { 1000, 2000, 3000 };
        var wLabels = new[] { L.T("Fast (1s · webcam)", "Швидкий (1с)"), L.T("Balanced (2s)", "Баланс (2с)"), L.T("Calm (3s)", "Спокійний (3с)") };
        var wIdx = Math.Max(0, Array.FindIndex(wIntervals, v => Math.Abs(v - settings.WatchIntervalMs) <= 400));
        watchCard.Children.Add(Chips("watch-interval", wLabels, wIdx, i =>
        {
            settings.WatchIntervalMs = wIntervals[i];
            main.Save();
        }));
        watchCard.Children.Add(watchStatus);
        var watchBtns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var startWatchBtn = new Button { Content = L.T("Watch last window", "Стежити за вікном"), Margin = new Thickness(0, 0, 8, 0), BorderBrush = Look.Accent };
        startWatchBtn.Click += (_, _) => main.StartWatch();
        stopWatchBtn.Click += (_, _) => main.StopWatch();
        watchBtns.Children.Add(startWatchBtn);
        watchBtns.Children.Add(stopWatchBtn);
        watchCard.Children.Add(watchBtns);
        watchCard.Children.Add(Note(L.T(
            "Zero API keys: samples the window locally and only asks Gemini when pixels change. Say \"watch OBS and tell me when the fingers change\" or \"stop watching\".",
            "Без API-ключів: перевіряє вікно локально й запитує Gemini лише при зміні зображення.")));
        pageCore.Children.Add(watchCard.Parent as UIElement);

        // 01.4 Vision // Gemini Live Continuous AV (including LiveIdleTimeoutSec!)
        var geminiLiveCard = Card(
            L.T("VISION // GEMINI LIVE CONTINUOUS AV (OPTIONAL)", "VISION // GEMINI LIVE АУДІО Й ВІДЕО (ОПЦІЙНО)"),
            1,
            "gemini live vision віжн duplex decision idle timeout budget stream audio video тайм-аут ліміт потік");
        geminiLiveCard.Children.Add(liveStatusText);
        var capStack = new StackPanel();
        capStack.Children.Add(liveUserCaption);
        capStack.Children.Add(liveModelCaption);
        liveCaptionsBox.Child = capStack;
        geminiLiveCard.Children.Add(liveCaptionsBox);

        var liveKeyBox = Look.GlassPasswordBox(width: 260);
        var saveLiveKeyBtn = new Button { Content = L.T("Save key (DPAPI)", "Зберегти ключ"), Margin = new Thickness(8, 0, 6, 0), BorderBrush = Look.Accent };
        saveLiveKeyBtn.Click += (_, _) =>
        {
            var s = liveKeyBox.Password.Trim();
            if (s.Length == 0) return;
            liveKeyBox.Clear();
            main.SaveLiveApiKey(s);
        };
        var delLiveKeyBtn = new Button { Content = L.T("Delete", "Видалити") };
        delLiveKeyBtn.Click += (_, _) => main.DeleteLiveApiKey();
        geminiLiveCard.Children.Add(new TextBlock { Text = L.T("Optional Google AI Studio API key (DPAPI-encrypted)", "Опційний ключ Google AI Studio (DPAPI)"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 8, 0, 3) });
        var liveKeyWrap = new WrapPanel();
        liveKeyWrap.Children.Add(liveKeyBox);
        liveKeyWrap.Children.Add(saveLiveKeyBtn);
        liveKeyWrap.Children.Add(delLiveKeyBtn);
        geminiLiveCard.Children.Add(liveKeyWrap);
        geminiLiveCard.Children.Add(liveKeyStatus);

        var liveModels = new[] { GeminiLiveClient.Live1Model, GeminiLiveClient.Duplex1Model };
        var liveModelLabels = new[]
        {
            "gemini-live-1 (EN+UA · ~$0.038/min)",
            "gemini-live-duplex-1 (EN Vision Duplex · ~$0.105/min)",
        };
        geminiLiveCard.Children.Add(new TextBlock { Text = L.T("Live model", "Модель Live"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        geminiLiveCard.Children.Add(Chips("live-model", liveModelLabels, Math.Max(0, Array.IndexOf(liveModels, settings.LiveModel)), i =>
        {
            settings.LiveModel = liveModels[i];
            main.Save();
            main.RestartLiveStreamIfActive();
        }));

        var duplexStyles = new[] { GeminiLiveClient.DuplexStyleCalm, GeminiLiveClient.DuplexStyleActive, GeminiLiveClient.DuplexStyleSparring };
        var duplexLabels = new[] { L.T("Calm Butler (Quiet)", "Спокійний (тихий)"), L.T("Active Listener", "Активний слухач"), L.T("Co-Pilot (Proactive)", "Партнер (проактивний)") };
        geminiLiveCard.Children.Add(new TextBlock { Text = L.T("Duplex personality (talkativeness)", "Стиль Duplex (говіркість)"), Foreground = Look.Soft, Margin = new Thickness(0, 8, 0, 6) });
        geminiLiveCard.Children.Add(Chips("live-duplex-style", duplexLabels, Math.Max(0, Array.IndexOf(duplexStyles, settings.LiveDuplexStyle)), i =>
        {
            settings.LiveDuplexStyle = duplexStyles[i];
            main.Save();
            main.RestartLiveStreamIfActive();
        }));

        geminiLiveCard.Children.Add(new TextBlock { Text = L.T("Continuous screen video", "Безперервне відео екрана"), Foreground = Look.Soft, Margin = new Thickness(0, 8, 0, 6) });
        geminiLiveCard.Children.Add(Chips("live-video", new[] { L.T("On (pixel-diff 1 FPS)", "Увімк. (1 FPS)"), L.T("Audio only", "Лише аудіо") }, settings.LiveVideoEnabled ? 0 : 1, i =>
        {
            settings.LiveVideoEnabled = i == 0;
            main.Save();
            main.RestartLiveStreamIfActive();
        }));

        geminiLiveCard.Children.Add(new TextBlock { Text = L.T("Video clarity (WebSocket)", "Чіткість відео (WebSocket)"), Foreground = Look.Soft, Margin = new Thickness(0, 8, 0, 6) });
        geminiLiveCard.Children.Add(Chips("live-video-res", new[] { L.T("HD 720p (Sharp UI)", "HD 720p (чіткий текст)"), L.T("Compact 360p", "Компакт 360p") }, settings.LiveHighResVideo ? 0 : 1, i =>
        {
            settings.LiveHighResVideo = i == 0;
            main.Save();
            main.RestartLiveStreamIfActive();
        }));

        geminiLiveCard.Children.Add(new TextBlock { Text = L.T("Decision sidecar (gemini-decision-2 · ~200ms · $0.10/1M in)", "Швидкі рішення (gemini-decision-2 · ~200мс · $0.10/1M вх.)"), Foreground = Look.Soft, Margin = new Thickness(0, 8, 0, 6) });
        geminiLiveCard.Children.Add(Chips("live-decision-sidecar", new[] { L.T("On (fast gate, watch & critic)", "Увімк. (гейт, монітор, критик)"), L.T("Off", "Вимк.") }, settings.LiveDecisionSidecar ? 0 : 1, i =>
        {
            settings.LiveDecisionSidecar = i == 0;
            main.Save();
        }));

        geminiLiveCard.Children.Add(new TextBlock { Text = L.T("Voice preset (auto-reconnects if Vision Live is running)", "Голос (автоперепідключення якщо Vision Live активний)"), Foreground = Look.Soft, Margin = new Thickness(0, 8, 0, 6) });
        var voices = GeminiLiveClient.PresetVoices;
        geminiLiveCard.Children.Add(Chips("live-voice", voices, Math.Max(0, Array.IndexOf(voices, settings.LiveVoice)), i =>
        {
            settings.LiveVoice = voices[i];
            main.Save();
            main.RestartLiveStreamIfActive();
        }));
        var liveVoicePick = new ComboBox { MinWidth = 180, Margin = new Thickness(0, 6, 8, 0), Visibility = Visibility.Collapsed };
        var liveVoiceNote = new TextBlock { FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
        var refreshLiveVoices = new Button { Content = L.T("Fetch All Voices", "Усі голоси API"), Margin = new Thickness(0, 6, 8, 0) };
        bool fillingLiveVoices = false;
        refreshLiveVoices.Click += async (_, _) =>
        {
            var apiKey = main.Secrets.GetGeminiLiveKey();
            if (string.IsNullOrWhiteSpace(apiKey)) { liveVoiceNote.Text = L.T("Save an API key first.", "Спершу збережіть API-ключ."); return; }
            refreshLiveVoices.IsEnabled = false;
            liveVoiceNote.Text = L.T("Loading...", "Завантаження...");
            try
            {
                var list = await GeminiLiveClient.FetchPrebuiltVoicesAsync(apiKey);
                fillingLiveVoices = true;
                liveVoicePick.Items.Clear();
                foreach (var v in list) liveVoicePick.Items.Add(v);
                var idx = list.ToList().FindIndex(v => string.Equals(v, settings.LiveVoice, StringComparison.OrdinalIgnoreCase));
                liveVoicePick.SelectedIndex = Math.Max(0, idx);
                fillingLiveVoices = false;
                liveVoicePick.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                liveVoiceNote.Text = L.T($"Loaded {list.Count} voices.", $"Завантажено {list.Count} голосів.");
            }
            catch (Exception ex) { fillingLiveVoices = false; liveVoiceNote.Text = ex.Message; }
            finally { refreshLiveVoices.IsEnabled = true; }
        };
        liveVoicePick.SelectionChanged += (_, _) =>
        {
            if (fillingLiveVoices || liveVoicePick.SelectedItem is not string chosen) return;
            settings.LiveVoice = chosen;
            main.Save();
            main.RestartLiveStreamIfActive();
        };
        var liveVoiceRow = new WrapPanel();
        liveVoiceRow.Children.Add(refreshLiveVoices);
        liveVoiceRow.Children.Add(liveVoicePick);
        liveVoiceRow.Children.Add(liveVoiceNote);
        geminiLiveCard.Children.Add(liveVoiceRow);

        // Exposed setting: LiveIdleTimeoutSec (60..1800)
        var idleSecs = new[] { 60, 180, 300, 600, 1800 };
        var idleLabels = new[] { L.T("1 min", "1 хв"), L.T("3 min", "3 хв"), L.T("5 min", "5 хв"), L.T("10 min", "10 хв"), L.T("30 min", "30 хв") };
        var idleIdx = Math.Max(0, Array.FindIndex(idleSecs, v => v >= settings.LiveIdleTimeoutSec));
        geminiLiveCard.Children.Add(new TextBlock { Text = L.T("Auto-stop idle Live session after", "Автозупинка неактивної Live-сесії через"), Foreground = Look.Soft, Margin = new Thickness(0, 8, 0, 6) });
        geminiLiveCard.Children.Add(Chips("live-idle", idleLabels, idleIdx, i =>
        {
            settings.LiveIdleTimeoutSec = idleSecs[i];
            main.Save();
        }));

        var capsUsd = new[] { 4.0, 8.0, 10.0 };
        var capsLabels = new[] { "$4 / mo", "$8 / mo", "$10 / mo" };
        geminiLiveCard.Children.Add(new TextBlock { Text = L.T("Monthly spend guard", "Ліміт витрат на місяць"), Foreground = Look.Soft, Margin = new Thickness(0, 8, 0, 6) });
        var capIdx = Math.Max(0, Array.FindIndex(capsUsd, v => Math.Abs(v - settings.LiveMonthlyBudgetUsd) < 0.5));
        geminiLiveCard.Children.Add(Chips("live-budget", capsLabels, capIdx, i =>
        {
            settings.LiveMonthlyBudgetUsd = capsUsd[i];
            main.Save();
        }));
        geminiLiveCard.Children.Add(liveBudgetText);

        var liveBtns = new WrapPanel();
        liveStartBtn.Click += (_, _) => main.ToggleLiveStream();
        liveBtns.Children.Add(liveStartBtn);
        geminiLiveCard.Children.Add(liveBtns);
        geminiLiveCard.Children.Add(Note(L.T(
            "Optional feature for Google AI Studio credits. gemini-live-1 auto-suspends during silence ($0 idle) and supports EN+UA. gemini-live-duplex-1 provides full-duplex overlapping Vision AV in English and auto-pauses after inactivity.",
            "Опційна функція для кредитів Google AI Studio. gemini-live-1 не витрачає токени в тиші (EN+UA). gemini-live-duplex-1 дає повний дуплекс Vision англійською з автопаузою.")));
        pageCore.Children.Add(geminiLiveCard.Parent as UIElement);

        // 01.x Stark Spatial Lab & Acoustic Gestures
        var spatialCard = Card(
            L.T("SPATIAL LAB & ACOUSTIC GESTURES // TONY STARK HUD", "ПРОСТОРОВИЙ HUD ТА АКУСТИЧНІ ЖЕСТИ"),
            1,
            "spatial gesture hand tracking mediapipe mind map obsidian clap snap eye tracking attention простір жести оплеск клацання погляд");
        spatialCard.Children.Add(spatialStatusText);
        var spatialBtns = new WrapPanel();
        spatialOpenBtn.Click += (_, _) => main.ToggleSpatialWorkspace(compactHud: false);
        spatialCompactBtn.Click += (_, _) => main.ToggleSpatialWorkspace(compactHud: true);
        spatialBtns.Children.Add(spatialOpenBtn);
        spatialBtns.Children.Add(spatialCompactBtn);
        spatialCard.Children.Add(spatialBtns);

        CheckBox MakeSpatialToggle(string label, bool initial, Action<bool> onChange)
        {
            var cb = new CheckBox
            {
                Content = label,
                IsChecked = initial,
                Foreground = Look.Ink,
                Margin = new Thickness(0, 6, 0, 2),
            };
            cb.Checked += (_, _) => { onChange(true); main.Save(); };
            cb.Unchecked += (_, _) => { onChange(false); main.Save(); };
            return cb;
        }
        spatialCard.Children.Add(MakeSpatialToggle(
            L.T("Desktop OS Gesture Control (scroll, zoom, swipe active app)", "Керування активною програмою жестами (прокрутка, масштаб, свайп)"),
            settings.SpatialOsControlEnabled,
            v => { settings.SpatialOsControlEnabled = v; main.SpatialWorkspace?.RefreshThemeAndSettings(); }));
        spatialCard.Children.Add(MakeSpatialToggle(
            L.T("Eye / Attention Tracking (optional FaceLandmarker)", "Відстеження погляду / уваги (опційний FaceLandmarker)"),
            settings.SpatialEyeTrackingEnabled,
            v => { settings.SpatialEyeTrackingEnabled = v; main.SpatialWorkspace?.RefreshThemeAndSettings(); }));
        spatialCard.Children.Add(MakeSpatialToggle(
            L.T("Auto-pause media when looking away (requires Eye Tracking)", "Автопауза медіа коли відвернувся (потрібно відстеження погляду)"),
            settings.SpatialEyeAutoPauseMedia,
            v => settings.SpatialEyeAutoPauseMedia = v));
        spatialCard.Children.Add(MakeSpatialToggle(
            L.T("Acoustic Triggers — Double-Clap & Finger-Snap (local DSP)", "Акустичні тригери — подвійний оплеск і клацання пальцями"),
            settings.AcousticTriggersEnabled,
            v => settings.AcousticTriggersEnabled = v));

        var actIds = new[]
        {
            AcousticActions.ToggleMic,
            AcousticActions.ToggleSpatial,
            AcousticActions.ToggleMuteOthers,
            AcousticActions.MediaPlayPause,
            AcousticActions.Snip,
            AcousticActions.Off,
        };
        var actLabels = new[]
        {
            L.T("Toggle Mic", "Мікрофон"),
            L.T("Spatial Lab", "Просторовий HUD"),
            L.T("Mute Others", "Приглушити інші"),
            L.T("Play/Pause", "Пауза медіа"),
            L.T("Snip", "Знімок"),
            L.T("Off", "Вимк."),
        };
        spatialCard.Children.Add(new TextBlock { Text = L.T("Double-clap action", "Дія на подвійний оплеск"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 5) });
        spatialCard.Children.Add(Chips("clap-action", actLabels, Math.Max(0, Array.IndexOf(actIds, settings.AcousticDoubleClapAction)), i =>
        {
            settings.AcousticDoubleClapAction = actIds[i];
            main.Save();
        }));
        spatialCard.Children.Add(new TextBlock { Text = L.T("Finger-snap action", "Дія на клацання пальцями"), Foreground = Look.Soft, Margin = new Thickness(0, 8, 0, 5) });
        spatialCard.Children.Add(Chips("snap-action", actLabels, Math.Max(0, Array.IndexOf(actIds, settings.AcousticFingerSnapAction)), i =>
        {
            settings.AcousticFingerSnapAction = actIds[i];
            main.Save();
        }));

        spatialCard.Children.Add(new TextBlock { Text = L.T("Posture macro bindings (hold 0.55s — built-in action, keys:ctrl+z, or say:...)", "Макроси жестів руки (0.55с — дія, keys:ctrl+z або say:...)"), Foreground = Look.Soft, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 5) });
        var macroBoxes = new Dictionary<string, TextBox>();
        var macroGrid = new Grid();
        macroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(132) });
        macroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var macroRows = new[]
        {
            (SpatialWorkspaceProtocol.GestureThumbsUp, "👍 Thumbs Up"),
            (SpatialWorkspaceProtocol.GestureThumbsDown, "👎 Thumbs Down"),
            (SpatialWorkspaceProtocol.GestureVictoryPeace, "✌ Peace"),
            (SpatialWorkspaceProtocol.GestureOpenPalm, "✋ Open Palm"),
            (SpatialWorkspaceProtocol.GestureFist, "✊ Fist"),
            (SpatialWorkspaceProtocol.GestureOkSign, "👌 OK Sign"),
            (SpatialWorkspaceProtocol.GestureRockOn, "🤘 Rock On"),
            (SpatialWorkspaceProtocol.GestureShakaCall, "🤙 Shaka"),
        };
        for (int r = 0; r < macroRows.Length; r++)
        {
            macroGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var (gid, glabel) = macroRows[r];
            var lbl = new TextBlock { Text = glabel, Foreground = Look.Ink, FontFamily = Look.Mono, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 8, 4) };
            Grid.SetRow(lbl, r); Grid.SetColumn(lbl, 0);
            var tb = SettingsWindow.GlassTextBox("action / keys:ctrl+z / say:...", multiLine: false, minHeight: 0, monospace: true);
            tb.Text = settings.SpatialGestureMacros.TryGetValue(gid, out var mv) ? mv : AcousticActions.Off;
            tb.Margin = new Thickness(0, 3, 0, 3);
            Grid.SetRow(tb, r); Grid.SetColumn(tb, 1);
            macroBoxes[gid] = tb;
            macroGrid.Children.Add(lbl);
            macroGrid.Children.Add(tb);
        }
        spatialCard.Children.Add(macroGrid);
        var saveMacrosNote = new TextBlock { FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0) };
        var saveMacrosBtn = new Button { Content = L.T("Save Macro Bindings", "Зберегти макроси жестів"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
        saveMacrosBtn.Click += (_, _) =>
        {
            foreach (var (gid, tb) in macroBoxes)
                settings.SpatialGestureMacros[gid] = AcousticActions.Normalize(tb.Text, AcousticActions.Off);
            main.Save();
            main.SpatialWorkspace?.RefreshThemeAndSettings();
            saveMacrosNote.Text = L.T(
                "Saved. Built-in: off, toggle_mic, toggle_spatial, toggle_mute_others, media_play_pause, media_next, media_prev, vol_up, vol_down, vol_mute, snip, radial, alt_tab, toggle_live, close_tab, desktop_left, desktop_right — or custom keys:ctrl+z / say:prompt.",
                "Збережено. Доступні дії: off, toggle_mic, toggle_spatial, toggle_mute_others, media_play_pause, media_next, media_prev, vol_up, vol_down, vol_mute, snip, radial, alt_tab, toggle_live, close_tab, desktop_left, desktop_right — або keys:ctrl+z / say:запит.");
            saveMacrosNote.Foreground = Look.Good;
        };
        spatialCard.Children.Add(saveMacrosBtn);
        spatialCard.Children.Add(saveMacrosNote);
        spatialCard.Children.Add(Note(L.T(
            "Open Spatial Lab → '+ Gestures' to record your own custom hand poses & per-app shortcut overrides (e.g., Photoshop undo, Chrome tab). Spin your index finger clockwise/counter-clockwise for Air-Dial volume control.",
            "Відкрийте Spatial Lab → «+ Жести», щоб записати власні пози рук і правила для окремих програм. Обертайте вказівний палець за/проти годинникової стрілки для керування гучністю (Air-Dial).")));
        pageCore.Children.Add(spatialCard.Parent as UIElement);

        // 01.x Stark Multi-Seat Hybrid (Tier 1 Background UIA + Tier 2 Windows Child Session Seat 1)
        var seatCard = Card(
            L.T("STARK MULTI-SEAT // PARALLEL BACKGROUND CONTROL", "STARK MULTI-SEAT // ПАРАЛЕЛЬНЕ ФОНОВЕ КЕРУВАННЯ"),
            1,
            "multi seat parallel cursor child session rdp background window pip другий курсор фоновий режим сесія");
        var seatMasterCb = new CheckBox
        {
            Content = L.T("Enable Stark Multi-Seat (parallel cursor & background control)", "Увімкнути Stark Multi-Seat (другий курсор і фонове керування)"),
            IsChecked = settings.MultiSeatEnabled,
            Foreground = Look.Ink,
            Margin = new Thickness(0, 2, 0, 6),
        };
        seatMasterCb.Checked += (_, _) => { main.SetMultiSeatEnabled(true); RefreshCorePage(); };
        seatMasterCb.Unchecked += (_, _) => { main.SetMultiSeatEnabled(false); RefreshCorePage(); };
        seatCard.Children.Add(seatMasterCb);

        var seatModes = new[] { MultiSeatProtocol.ModeAuto, MultiSeatProtocol.ModeBackground, MultiSeatProtocol.ModeChild };
        var seatModeLabels = new[]
        {
            L.T("Auto (Child Seat + Bg UIA)", "Авто (Seat 1 + фонові вікна)"),
            L.T("Bg UIA Only", "Лише фонові вікна"),
            L.T("Child Seat (Win Pro/Ent)", "Лише Seat 1 (Win Pro/Ent)"),
        };
        seatCard.Children.Add(new TextBlock { Text = L.T("Routing mode", "Режим маршрутизації"), Foreground = Look.Soft, Margin = new Thickness(0, 4, 0, 5) });
        seatCard.Children.Add(Chips("seat-mode", seatModeLabels, Math.Max(0, Array.IndexOf(seatModes, MultiSeatProtocol.NormalizeMode(settings.MultiSeatMode))), i =>
        {
            settings.MultiSeatMode = seatModes[i];
            main.Save();
            RefreshCorePage();
        }));

        var seatPipCb = new CheckBox
        {
            Content = L.T("Show Seat 1 PiP preview window when connected", "Показувати міні-вікно PiP для Seat 1"),
            IsChecked = settings.MultiSeatShowPip,
            Foreground = Look.Ink,
            Margin = new Thickness(0, 8, 0, 4),
        };
        seatPipCb.Checked += (_, _) => { settings.MultiSeatShowPip = true; main.MultiSeat?.SetPipVisible(true); main.Save(); };
        seatPipCb.Unchecked += (_, _) => { settings.MultiSeatShowPip = false; main.MultiSeat?.SetPipVisible(false); main.Save(); };
        seatCard.Children.Add(seatPipCb);

        seatCard.Children.Add(seatStatusText);
        var seatBtns = new WrapPanel();
        seatEnableAdminBtn.Click += async (_, _) =>
        {
            if (main.MultiSeat is null) return;
            seatEnableAdminBtn.IsEnabled = false;
            seatFeedbackText.Text = L.T("Launching elevated setup...", "Запуск одноразового налаштування...");
            seatFeedbackText.Foreground = Look.Soft;
            var (ok, msg) = await main.MultiSeat.EnableChildSessionsElevatedAsync();
            seatFeedbackText.Text = msg;
            seatFeedbackText.Foreground = ok ? Look.Good : Look.Warn;
            seatEnableAdminBtn.IsEnabled = true;
            RefreshCorePage();
        };
        seatStartBtn.Click += async (_, _) =>
        {
            if (main.MultiSeat is null) return;
            if (main.MultiSeat.ChildSeatConnected)
            {
                main.MultiSeat.StopChildSeat();
                seatFeedbackText.Text = L.T("Seat 1 stopped.", "Seat 1 зупинено.");
                seatFeedbackText.Foreground = Look.Soft;
                RefreshCorePage();
                return;
            }
            seatStartBtn.IsEnabled = false;
            try
            {
                var msg = await main.MultiSeat.StartChildSeatAsync(settings.MultiSeatShowPip);
                seatFeedbackText.Text = msg;
                seatFeedbackText.Foreground = Look.Good;
            }
            catch (Exception ex)
            {
                seatFeedbackText.Text = ex.Message;
                seatFeedbackText.Foreground = Look.Warn;
            }
            finally
            {
                seatStartBtn.IsEnabled = true;
                RefreshCorePage();
            }
        };
        seatPipBtn.Click += (_, _) =>
        {
            main.ToggleSeatPip();
            RefreshCorePage();
        };
        seatBtns.Children.Add(seatEnableAdminBtn);
        seatBtns.Children.Add(seatStartBtn);
        seatBtns.Children.Add(seatPipBtn);
        seatCard.Children.Add(seatBtns);
        seatCard.Children.Add(seatFeedbackText);
        seatCard.Children.Add(Note(L.T(
            "Tier 1 controls background windows immediately on all Windows editions without admin or stealing your mouse. Tier 2 opens an isolated Windows Child Session (Seat 1) with its own cursor & keyboard on Pro/Enterprise/Education.",
            "Tier 1 працює на будь-якій Windows одразу без прав адміна й не забирає мишу. Tier 2 відкриває ізольовану сесію Windows Child Session (Seat 1) зі своїм курсором і клавіатурою на Pro/Enterprise/Education.")));
        pageCore.Children.Add(seatCard.Parent as UIElement);

        return pageCore;
    }

    private void RefreshCorePage()
    {
        var e = main.Engine;
        brainStatus.Text = e.BrainStatus;
        brainStatus.Foreground = e.BrainReady ? Look.Good : e.BrainChecking ? Look.Soft : Look.Warn;
        checkBrain.IsEnabled = !e.BrainChecking;

        var kind = main.Settings.Model.Kind;
        var hasCli = kind switch
        {
            ModelKind.Antigravity => AntigravitySession.Executable() is not null,
            ModelKind.Claude => ClaudeSession.Executable() is not null,
            ModelKind.ChatGpt => CodexSession.Executable() is not null,
            _ => true,
        };
        signInBtn.Content = kind switch
        {
            ModelKind.Claude => L.T("Sign in (claude)", "Увійти (claude)"),
            ModelKind.ChatGpt => L.T("Sign in (codex login)", "Увійти (codex login)"),
            _ => L.T("Sign in (agy login)", "Увійти (agy login)"),
        };
        signInBtn.Visibility = kind is ModelKind.Antigravity or ModelKind.Claude or ModelKind.ChatGpt && hasCli && !e.BrainReady
            ? Visibility.Visible
            : Visibility.Collapsed;
        getAgyBtn.Visibility = kind == ModelKind.Antigravity && !hasCli ? Visibility.Visible : Visibility.Collapsed;
        if (kind == ModelKind.Api && main.Settings.Model.KeyName is { } kn)
        {
            serverKeyStatus.Text = main.Secrets.Has(kn)
                ? L.T($"Key saved in Windows DPAPI for {kn}.", $"Ключ збережено в DPAPI для {kn}.")
                : L.T($"No key saved for {kn}.", $"Ключ для {kn} ще не збережено.");
            serverKeyStatus.Foreground = main.Secrets.Has(kn) ? Look.Good : Look.Soft;
        }

        // Gemini Live status & budget meter
        var liveActive = main.LiveStreamActive;
        var liveConn = main.LiveStreamConnecting;
        var hasLiveKey = main.Secrets.HasGeminiLiveKey();
        liveStartBtn.Content = liveActive ? L.T("Stop Vision Live", "Зупинити Vision Live") : liveConn ? L.T("Connecting...", "Підключення...") : L.T("Start Vision Live", "Запустити Vision Live");
        liveStartBtn.IsEnabled = !liveConn && (hasLiveKey || liveActive);
        liveStartBtn.BorderBrush = liveActive ? Look.Warn : Look.Accent;
        liveStatusText.Text = liveActive || liveConn
            ? (main.LiveStream?.StatusText ?? "VISION")
            : (hasLiveKey ? L.T("Ready — click Start Vision Live.", "Готово — натисніть Запустити Vision Live.") : L.T("Save an optional Google AI Studio key to enable.", "Збережіть опційний ключ Google AI Studio."));
        liveStatusText.Foreground = liveActive ? Look.Good : liveConn ? Look.Accent : Look.Soft;
        liveKeyStatus.Text = main.Secrets.HasDedicatedGeminiLiveKey()
            ? L.T("Google AI Studio key saved in Windows DPAPI.", "Ключ Google AI Studio збережено в DPAPI.")
            : hasLiveKey
                ? L.T("Using saved Gemini API key from Neural Core.", "Використовується ключ Gemini із секції Нейроядро.")
                : L.T("No key saved (100% optional).", "Ключ не збережено (100% опційно).");
        liveKeyStatus.Foreground = hasLiveKey ? Look.Good : Look.Soft;
        var uSnap = main.LiveBudget.Snapshot();
        var totalMin = (int)((uSnap.AudioSeconds + 0.5) / 60);
        var remSec = (int)(uSnap.AudioSeconds % 60);
        var decCalls = main.LiveBudget.DecisionCalls;
        var decSuffixEn = decCalls > 0 ? $" · {decCalls} decisions" : "";
        var decSuffixUk = decCalls > 0 ? $" · {decCalls} рішень" : "";
        liveBudgetText.Text = L.T(
            $"This month ({uSnap.Month}): {totalMin}m {remSec}s{decSuffixEn} · est. ${uSnap.EstimatedUsd:F2} / ${main.Settings.LiveMonthlyBudgetUsd:F2}",
            $"Цього місяця ({uSnap.Month}): {totalMin}хв {remSec}с{decSuffixUk} · ~${uSnap.EstimatedUsd:F2} / ${main.Settings.LiveMonthlyBudgetUsd:F2}");
        var uCap = main.LiveStream?.UserCaption ?? "";
        var mCap = main.LiveStream?.ModelCaption ?? "";
        liveCaptionsBox.Visibility = liveActive && (uCap.Length > 0 || mCap.Length > 0) ? Visibility.Visible : Visibility.Collapsed;
        liveUserCaption.Text = uCap.Length > 0 ? $"You: {uCap}" : "";
        liveModelCaption.Text = mCap.Length > 0 ? $"J.A.R.V.I.S: {mCap}" : "";

        var spOpen = main.SpatialWorkspace?.IsOpen == true;
        var spCompact = main.SpatialWorkspace?.IsCompactHud == true;
        spatialOpenBtn.Content = spOpen && !spCompact
            ? L.T("Hide Spatial Lab", "Сховати просторовий HUD")
            : L.T("Open Spatial Lab", "Відкрити просторовий HUD");
        spatialCompactBtn.Content = spCompact
            ? L.T("Hide Mini Gesture HUD", "Сховати міні HUD жестів")
            : L.T("Compact OS Gesture HUD", "Компактний HUD жестів");
        spatialStatusText.Text = spOpen
            ? (spCompact
                ? L.T("Active: Compact Corner Gesture HUD (always on top)", "Активно: компактний кутовий HUD жестів")
                : L.T("Active: Full Spatial Lab canvas", "Активно: повний просторовий HUD"))
            : L.T($"Ready · Hotkey: {Desktop.SpatialCombo(main.Settings.SpatialHotkey).Name} · Acoustic: {(main.Settings.AcousticTriggersEnabled ? "ON" : "off")}",
                  $"Готово · Клавіша: {Desktop.SpatialCombo(main.Settings.SpatialHotkey).Name} · Акустика: {(main.Settings.AcousticTriggersEnabled ? "УВІМК." : "вимк.")}");
        spatialStatusText.Foreground = spOpen ? Look.Good : Look.Soft;

        // Stark Multi-Seat status & buttons
        var msMgr = main.MultiSeat;
        var msOn = main.Settings.MultiSeatEnabled;
        var msSup = msMgr?.ChildSessionsSupported == true;
        var msEn = msMgr?.ChildSessionsEnabled == true;
        var msConn = msMgr?.ChildSeatConnected == true;
        var msPip = msMgr?.PipVisible == true;
        seatEnableAdminBtn.Visibility = msSup && !msEn ? Visibility.Visible : Visibility.Collapsed;
        seatStartBtn.Content = msConn ? L.T("Stop Seat 1", "Зупинити Seat 1") : L.T("Start Seat 1", "Запустити Seat 1");
        seatStartBtn.IsEnabled = msOn && msSup && msEn;
        seatStartBtn.BorderBrush = msConn ? Look.Warn : Look.Accent;
        seatPipBtn.Content = msPip ? L.T("Hide PiP", "Сховати PiP") : L.T("Show PiP", "Показати PiP");
        seatPipBtn.IsEnabled = msConn;
        if (msMgr is not null)
        {
            var snap = msMgr.GetSnapshot();
            seatStatusText.Text = MultiSeatProtocol.BuildStatusSummary(snap, L.IsUk);
            seatStatusText.Foreground = msConn ? Look.Good : (msOn ? Look.Accent : Look.Soft);
        }
        else
        {
            seatStatusText.Text = L.T("Multi-Seat unavailable.", "Multi-Seat недоступний.");
            seatStatusText.Foreground = Look.Soft;
        }

        // Command Deck live telemetry
        var micTag = main.ContinuousActive ? L.T("MIC ACTIVE", "МІКР. АКТИВНИЙ")
            : main.StandbyActive ? L.T("STANDBY", "ОЧІКУВАННЯ")
            : L.T("MIC OFF", "МІКР. ВИМК.");
        var timersCount = e.ScheduledItems().Count(i => i.Enabled);
        deckTelemetry.Text = L.T(
            $"CORE: {(e.BrainReady ? "ONLINE" : "SYNC")}  ·  {micTag}  ·  MCP: {e.ConnectedConnectorCount}  ·  TIMERS: {timersCount}",
            $"ЯДРО: {(e.BrainReady ? "ОНЛАЙН" : "СИНХР.")}  ·  {micTag}  ·  MCP: {e.ConnectedConnectorCount}  ·  ТАЙМЕРИ: {timersCount}");
        deckLatency.Text = e.Latency.FormatLatestLine(L.IsUk);

        watchStatus.Text = e.Watching
            ? $"{L.T("ACTIVE", "АКТИВНО")}: {e.WatchSummary}"
            : (main.Settings.WatchModeEnabled ? L.T("Idle — ready to watch any window.", "Очікування — готовий стежити за вікном.") : L.T("Disabled.", "Вимкнено."));
        watchStatus.Foreground = e.Watching ? Look.Good : Look.Soft;
        stopWatchBtn.IsEnabled = e.Watching;

        // Pending background approvals inline in Mission Control
        bgApprovalsInline.Children.Clear();
        var pendingBgs = e.PendingBackgroundApprovals;
        foreach (var pa in pendingBgs)
        {
            var mId = pa.MissionId;
            var box = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x44, 0xFF, 0xB0, 0x20)),
                BorderBrush = Look.Warn,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 0, 8),
            };
            var dock = new DockPanel();
            var actBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var allowB = new Button { Content = L.T("Allow", "Дозволити"), Padding = new Thickness(9, 2, 9, 2), FontSize = 10, Margin = new Thickness(6, 0, 4, 0), BorderBrush = Look.Good };
            allowB.Click += (_, _) => { e.ReplyBackgroundApproval(mId, true); Refresh(); };
            var denyB = new Button { Content = L.T("Deny", "Відхилити"), Padding = new Thickness(9, 2, 9, 2), FontSize = 10, BorderBrush = Look.Line };
            denyB.Click += (_, _) => { e.ReplyBackgroundApproval(mId, false); Refresh(); };
            actBtns.Children.Add(allowB);
            actBtns.Children.Add(denyB);
            DockPanel.SetDock(actBtns, Dock.Right);
            dock.Children.Add(actBtns);

            var info = new StackPanel();
            info.Children.Add(new TextBlock { Text = $"⚠ BG #{pa.MissionId}: {pa.Title}", Foreground = Look.Warn, FontFamily = Look.Mono, FontSize = 10.5, FontWeight = FontWeights.Bold });
            info.Children.Add(new TextBlock { Text = pa.PromptText, Foreground = Look.Ink, FontSize = 11.5, TextWrapping = TextWrapping.Wrap });
            dock.Children.Add(info);
            box.Child = dock;
            bgApprovalsInline.Children.Add(box);
        }

        // Mission Control & Autonomous Browser status
        var browserShown = main.Browser?.IsVisibleToUser == true;
        browserPopBtn.Content = browserShown
            ? L.T("Hide Browser", "Сховати браузер")
            : L.T("Pop out Invisible Browser", "Відкрити фоновий браузер");
        var fgState = e.ForegroundActive ? L.T("active", "активний") : L.T("idle", "вільний");
        missionsSummary.Text = L.T(
            $"Foreground: {fgState} · Background workers: {e.BackgroundActiveCount}/3",
            $"Основний: {fgState} · Фонові агенти: {e.BackgroundActiveCount}/3");

        if (lastMissionVer != e.Missions.Version)
        {
            lastMissionVer = e.Missions.Version;
            missionsList.Children.Clear();
            var activeMissions = e.Missions.SnapshotActive();
            if (activeMissions.Count == 0)
            {
                missionsList.Children.Add(new TextBlock
                {
                    Text = L.T("(no active missions — send parallel tasks anytime)", "(немає активних місій — можна давати паралельні задачі)"),
                    Foreground = Look.Soft,
                    FontFamily = Look.Mono,
                    FontSize = 11,
                });
            }
            else
            {
                foreach (var m in activeMissions)
                {
                    var cardBox = new Border
                    {
                        Background = new SolidColorBrush(Color.FromArgb(0x66, 0x05, 0x0B, 0x15)),
                        BorderBrush = m.State == MissionState.Paused ? Look.Warn : (m.Lane == MissionLane.Foreground ? Look.Accent : Look.Good),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(7),
                        Padding = new Thickness(10, 7, 10, 7),
                        Margin = new Thickness(0, 0, 0, 6),
                    };
                    var stack = new StackPanel();
                    var top = new DockPanel();
                    var actBtns = new StackPanel { Orientation = Orientation.Horizontal };
                    var idCopy = m.Id;
                    var pBtn = new Button
                    {
                        Content = m.State == MissionState.Paused ? L.T("Resume", "Продовжити") : L.T("Pause", "Пауза"),
                        Padding = new Thickness(8, 2, 8, 2),
                        FontSize = 10,
                        Margin = new Thickness(0, 0, 4, 0),
                    };
                    pBtn.Click += (_, _) => e.TogglePauseMission(idCopy);
                    var cBtn = new Button
                    {
                        Content = L.T("Cancel", "Скасувати"),
                        Padding = new Thickness(8, 2, 8, 2),
                        FontSize = 10,
                        BorderBrush = Look.Line,
                    };
                    cBtn.Click += (_, _) => e.CancelMission(idCopy);
                    actBtns.Children.Add(pBtn);
                    actBtns.Children.Add(cBtn);
                    DockPanel.SetDock(actBtns, Dock.Right);
                    top.Children.Add(actBtns);

                    var laneLabel = m.Lane == MissionLane.Foreground ? "FG" : "BG";
                    top.Children.Add(new TextBlock
                    {
                        Text = $"[{laneLabel}] {m.Title}",
                        Foreground = Look.Ink,
                        FontFamily = Look.Mono,
                        FontSize = 11,
                        FontWeight = FontWeights.SemiBold,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                    stack.Children.Add(top);
                    stack.Children.Add(new TextBlock
                    {
                        Text = m.StatusLine,
                        Foreground = m.State == MissionState.Paused ? Look.Warn : Look.Soft,
                        FontFamily = Look.Mono,
                        FontSize = 10,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Margin = new Thickness(0, 3, 0, 0),
                    });
                    if (m.Checklist.Count > 0)
                    {
                        foreach (var step in m.Checklist)
                        {
                            var mark = step.State switch
                            {
                                MissionStepState.Done => "✓",
                                MissionStepState.Active => "▶",
                                MissionStepState.Failed => "✕",
                                _ => "○",
                            };
                            stack.Children.Add(new TextBlock
                            {
                                Text = $"  {mark} {step.Index}. {step.Label}",
                                Foreground = step.State == MissionStepState.Done ? Look.Good : step.State == MissionStepState.Active ? Look.Accent : Look.Soft,
                                FontFamily = Look.Mono,
                                FontSize = 10,
                            });
                        }
                    }
                    cardBox.Child = stack;
                    missionsList.Children.Add(cardBox);
                }
            }
        }

        // Transactional Undo Journal
        if (lastUndoVer != UndoBridge.Journal.Version)
        {
            lastUndoVer = UndoBridge.Journal.Version;
            undoList.Children.Clear();
            var txs = UndoBridge.Journal.Snapshot(5);
            if (txs.Count == 0)
            {
                undoList.Children.Add(new TextBlock
                {
                    Text = L.T("(no reversible file changes yet)", "(ще немає зворотних змін файлів)"),
                    Foreground = Look.Soft,
                    FontFamily = Look.Mono,
                    FontSize = 11,
                });
            }
            else
            {
                foreach (var tx in txs)
                {
                    var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                    var tag = new TextBlock
                    {
                        Text = tx.Reverted ? L.T("[REVERTED]", "[СКАСОВАНО]") : $"[{tx.Ops.Count} op]",
                        FontFamily = Look.Mono,
                        FontSize = 10,
                        Foreground = tx.Reverted ? Look.Soft : Look.Good,
                        Margin = new Thickness(8, 0, 0, 0),
                    };
                    DockPanel.SetDock(tag, Dock.Right);
                    row.Children.Add(tag);
                    row.Children.Add(new TextBlock
                    {
                        Text = $"{tx.CreatedUtc.LocalDateTime:HH:mm} · {tx.Domain}: {tx.Description}",
                        Foreground = tx.Reverted ? Look.Soft : Look.Ink,
                        FontFamily = Look.Mono,
                        FontSize = 10,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    });
                    undoList.Children.Add(row);
                }
            }
        }

        // Transcript History
        if (lastHistoryVer != e.HistoryVersion)
        {
            lastHistoryVer = e.HistoryVersion;
            var latestAns = e.LatestAnswer;
            lastAnswerText.Text = string.IsNullOrWhiteSpace(latestAns)
                ? L.T("(no replies yet)", "(відповідей ще немає)")
                : latestAns;
            historyList.Children.Clear();
            var items = e.HistoryEntries(25);
            if (items.Count == 0)
            {
                historyList.Children.Add(new TextBlock { Text = L.T("(history is empty)", "(історія порожня)"), Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11 });
            }
            else
            {
                foreach (var entry in items)
                {
                    var row = new Border
                    {
                        Background = new SolidColorBrush(Color.FromArgb(0x55, 0x05, 0x0B, 0x15)),
                        BorderBrush = Look.Line,
                        BorderThickness = new Thickness(0.8),
                        CornerRadius = new CornerRadius(7),
                        Padding = new Thickness(10, 7, 10, 7),
                        Margin = new Thickness(0, 0, 0, 6),
                    };
                    var stack = new StackPanel();
                    var meta = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
                    var reqBtns = new StackPanel { Orientation = Orientation.Horizontal };
                    var rerun = new Button { Content = L.T("Re-run", "Повторити"), Padding = new Thickness(7, 2, 7, 2), FontSize = 10, Margin = new Thickness(4, 0, 0, 0) };
                    var reqCopy = entry.Request;
                    rerun.Click += (_, _) => main.Engine.Handle(reqCopy);
                    reqBtns.Children.Add(rerun);
                    if (!string.IsNullOrWhiteSpace(entry.Answer))
                    {
                        var cp = new Button { Content = L.T("Copy", "Коп."), Padding = new Thickness(7, 2, 7, 2), FontSize = 10, Margin = new Thickness(4, 0, 0, 0) };
                        var ansCopy = entry.Answer!;
                        cp.Click += (_, _) => { try { Clipboard.SetText(ansCopy); historyNote.Text = L.T("Copied.", "Скопійовано."); } catch { } };
                        reqBtns.Children.Add(cp);
                    }
                    DockPanel.SetDock(reqBtns, Dock.Right);
                    meta.Children.Add(reqBtns);
                    var localTime = TimeZoneInfo.ConvertTime(entry.AtUtc, TimeZoneInfo.Local);
                    meta.Children.Add(new TextBlock
                    {
                        Text = $"#{entry.Id} · {localTime:HH:mm}" + (string.IsNullOrWhiteSpace(entry.App) ? "" : $" · {entry.App}"),
                        FontFamily = Look.Mono,
                        FontSize = 10,
                        Foreground = Look.Accent,
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                    stack.Children.Add(meta);
                    stack.Children.Add(new TextBlock { Text = entry.Request, Foreground = Look.Ink, FontSize = 12, TextWrapping = TextWrapping.Wrap });
                    if (!string.IsNullOrWhiteSpace(entry.Answer))
                        stack.Children.Add(new TextBlock { Text = entry.Answer, Foreground = Look.Soft, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
                    row.Child = stack;
                    historyList.Children.Add(row);
                }
            }
        }
    }
}
