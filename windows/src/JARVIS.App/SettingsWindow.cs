using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using JARVIS.Core;
using static JARVIS.App.Native;

namespace JARVIS.App;

/// <summary>
/// J.A.R.V.I.S. Liquid-Glass Hi-Tech Resizable Control Interface with clean tabbed navigation,
/// cross-tab <c>Ctrl+F</c> bilingual search, and modular partial page files:
/// <list type="bullet">
///   <item><c>SettingsPages.Core.cs</c> — Pre-Flight 6-Check Health Deck, Tab 00 Console, Tab 01 Core &amp; Vision</item>
///   <item><c>SettingsPages.Voice.cs</c> — SpeechSetupPanel, Tab 02 Voice/Kokoro/VoiceLock, Tab 03 Input &amp; Hotkeys</item>
///   <item><c>SettingsPages.System.cs</c> — Tab 04 Brain/Semantic, Tab 05 Scheduler, Tab 06 Connectors/QR/Intercom, Tab 07 Appearance, Tab 08 System</item>
/// </list>
/// </summary>
internal sealed partial class SettingsWindow : Window
{
    private sealed class SearchCardEntry
    {
        public required HudGlassCard Card { get; init; }
        public required StackPanel Inner { get; init; }
        public required int TabIndex { get; init; }
        public required string Title { get; init; }
        public required string ExtraKeywords { get; init; }
        public required Button JumpBadge { get; init; }
        public string Corpus { get; set; } = "";
    }

    private readonly Main main;
    private readonly bool welcome;
    private readonly Border rootShell;
    private readonly Border headerBar;
    private readonly Border sidebarBorder;
    private readonly Border footer;
    private readonly Border pillBadge;
    private readonly Border topSpecularLine;
    private readonly CircuitCanvas circuitCanvas = new();
    private readonly HologramOrb headerOrb = new(selfAnimate: true)
    {
        Width = 34,
        Height = 34,
        Margin = new Thickness(0, 0, 10, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly List<HudGlassCard> glassCards = new();
    private readonly List<SearchCardEntry> searchCards = new();
    private readonly List<PreFlightHealthDeck> healthDecks = new();
    private readonly Button maxBtn = new() { Content = "□", ToolTip = "Maximize / Restore" };
    private readonly TextBlock statusPill = new() { FontFamily = Look.Mono, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Look.Accent };
    private readonly Button listenBtn = new() { Padding = new Thickness(12, 5, 12, 5), BorderBrush = Look.Accent, Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button headerLiveBtn = new() { Content = "Live", Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 8, 0), BorderBrush = Look.Accent, Visibility = Visibility.Collapsed };
    private readonly TextBlock hooks = new() { TextWrapping = TextWrapping.Wrap, Foreground = Look.Warn, Margin = new Thickness(0, 10, 0, 0) };

    // Cross-tab Ctrl+F search controls
    private readonly TextBox searchBox;
    private readonly Button searchClearBtn;
    private readonly Border searchBanner;
    private readonly TextBlock searchBannerText = new() { FontFamily = Look.Mono, FontSize = 11, Foreground = Look.Accent, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock searchEmptyText = new()
    {
        Foreground = Look.Soft,
        FontFamily = Look.Mono,
        FontSize = 12,
        Margin = new Thickness(4, 14, 4, 14),
        TextWrapping = TextWrapping.Wrap,
        Visibility = Visibility.Collapsed,
    };
    private bool searchActive;

    private readonly DispatcherTimer deckTimer;
    private readonly DispatcherTimer qrTtlTimer;
    private DateTime deckLastTick = DateTime.UtcNow;
    private readonly Action onUpdaterChanged;
    private bool? lastTranslucent;
    private int cachedMicCount = -1;

    private readonly List<UIElement> pages = new();
    private readonly List<RadioButton> navButtons = new();
    private readonly List<TextBlock> navCountBadges = new();
    private readonly string[] navShortTitles;
    private readonly ScrollViewer tabHost;
    private Action<int>? selectTabAction;

    public int ActiveTabIndex { get; private set; }
    public void SelectTab(int idx) => selectTabAction?.Invoke(Math.Clamp(idx, 0, Math.Max(0, pages.Count - 1)));

    public SettingsWindow(Main main, bool welcome, int initialTab = 1)
    {
        this.main = main;
        this.welcome = welcome;
        onUpdaterChanged = () => Dispatcher.BeginInvoke(Refresh);
        ActiveTabIndex = Math.Clamp(initialTab, 0, 8);
        var settings = main.Settings;
        Look.ConfigureLiquidGlass(this, settings.UiTransparency);
        Title = L.T("JARVIS // Control Interface", "JARVIS // Панель керування");
        Width = 880;
        Height = 660;
        MinWidth = 680;
        MinHeight = 500;
        ResizeMode = ResizeMode.CanResize;
        SizeToContent = SizeToContent.Manual;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        speech = new SpeechSetupPanel(main);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // ---- Top Liquid-Glass Draggable Header Bar (WindowChrome CaptionHeight = 54) ----
        headerBar = new Border
        {
            Background = Look.ChromeBrush(settings.UiTransparency),
            BorderBrush = Look.Line,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(18, 12, 12, 10),
        };
        var topDock = new DockPanel { LastChildFill = true };
        var rightActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        listenBtn.Click += (_, _) => main.ToggleContinuousVoice();
        WindowChrome.SetIsHitTestVisibleInChrome(listenBtn, true);
        headerLiveBtn.Click += (_, _) => main.ToggleLiveStream();
        WindowChrome.SetIsHitTestVisibleInChrome(headerLiveBtn, true);
        var consoleBtn = new Button { Content = L.T("Directive", "Команда"), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 0) };
        consoleBtn.Click += (_, _) => main.OpenAsk();
        WindowChrome.SetIsHitTestVisibleInChrome(consoleBtn, true);
        var uiLangBtn = new Button
        {
            Content = L.IsUk ? "UA" : "EN",
            ToolTip = L.T("Switch interface language (EN / UA)", "Змінити мову інтерфейсу (EN / UA)"),
            Padding = new Thickness(9, 5, 9, 5),
            Margin = new Thickness(0, 0, 8, 0),
            FontFamily = Look.Mono,
            FontWeight = FontWeights.Bold,
        };
        uiLangBtn.Click += (_, _) => main.SetUiLanguage(L.IsUk ? "en" : "uk");
        WindowChrome.SetIsHitTestVisibleInChrome(uiLangBtn, true);
        pillBadge = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x09, 0x26, 0x38)),
            BorderBrush = Look.CardBorderBrush(settings.UiTransparency),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(9, 4, 9, 4),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = statusPill,
        };
        var minBtn = new Button { Content = "—", ToolTip = "Minimize", Margin = new Thickness(0, 0, 2, 0) };
        if (Look.WinBtn is { } wb) { minBtn.Style = wb; maxBtn.Style = wb; }
        minBtn.Click += (_, _) => WindowState = WindowState.Minimized;
        maxBtn.Click += (_, _) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        var closeBtn = new Button { Content = "×", ToolTip = "Close", FontSize = 15, Margin = new Thickness(2, 0, 0, 0) };
        if (Look.WinCloseBtn is { } wcb) closeBtn.Style = wcb;
        closeBtn.Click += (_, _) => Close();
        WindowChrome.SetIsHitTestVisibleInChrome(minBtn, true);
        WindowChrome.SetIsHitTestVisibleInChrome(maxBtn, true);
        WindowChrome.SetIsHitTestVisibleInChrome(closeBtn, true);

        rightActions.Children.Add(headerLiveBtn);
        rightActions.Children.Add(listenBtn);
        rightActions.Children.Add(consoleBtn);
        rightActions.Children.Add(uiLangBtn);
        rightActions.Children.Add(pillBadge);
        rightActions.Children.Add(minBtn);
        rightActions.Children.Add(maxBtn);
        rightActions.Children.Add(closeBtn);
        DockPanel.SetDock(rightActions, Dock.Right);
        topDock.Children.Add(rightActions);

        var headerLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        headerLeft.Children.Add(headerOrb);
        headerLeft.Children.Add(new TextBlock
        {
            Text = "J.A.R.V.I.S",
            FontFamily = Look.Mono,
            FontSize = 19,
            FontWeight = FontWeights.Bold,
            Foreground = Look.Ink,
            VerticalAlignment = VerticalAlignment.Center,
        });
        topDock.Children.Add(headerLeft);
        headerBar.Child = topDock;
        Grid.SetRow(headerBar, 0);
        root.Children.Add(headerBar);

        // ---- Main 2-Column Body: Sidebar (Search + 9 Nav Tabs) + Scrollable Viewport ----
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(228) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        sidebarBorder = new Border
        {
            Background = Look.ChromeBrush(settings.UiTransparency),
            BorderBrush = Look.Line,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Padding = new Thickness(12, 14, 12, 14),
        };
        var navStack = new StackPanel();

        // Sleek "Search settings... (Ctrl+F)" glass input above sidebar nav
        searchBox = Look.GlassTextBox(L.T("Search settings... (Ctrl+F)", "Пошук... (Ctrl+F)"));
        searchBox.FontSize = 11.5;
        searchBox.Padding = new Thickness(9, 6, 26, 6);
        searchClearBtn = new Button
        {
            Content = "×",
            Width = 22,
            Height = 22,
            Padding = new Thickness(0),
            FontSize = 12,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 3, 0),
            Visibility = Visibility.Collapsed,
            ToolTip = L.T("Clear search (Esc)", "Очистити пошук (Esc)"),
        };
        searchClearBtn.Click += (_, _) => ClearSearch();
        var searchGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        searchGrid.Children.Add(searchBox);
        searchGrid.Children.Add(searchClearBtn);
        navStack.Children.Add(searchGrid);

        var navTitles = new[]
        {
            L.T("00  CONSOLE", "00  КОНСОЛЬ"),
            L.T("01  CORE & VISION", "01  ЯДРО ТА ЗІР"),
            L.T("02  VOICE & AUDIO", "02  ГОЛОС ТА ЗВУК"),
            L.T("03  INPUT & LANG", "03  КЛАВІШІ Й МОВА"),
            L.T("04  BRAIN & MEMORY", "04  МОЗОК І ПАМ'ЯТЬ"),
            L.T("05  SCHEDULER", "05  ПЛАНУВАЛЬНИК"),
            L.T("06  CONNECTORS & LIVE", "06  КОНЕКТОРИ Й LIVE"),
            L.T("07  APPEARANCE", "07  ВИГЛЯД"),
            L.T("08  SYSTEM", "08  СИСТЕМА"),
        };
        navShortTitles = new[]
        {
            L.T("00 CONSOLE", "00 КОНСОЛЬ"),
            L.T("01 CORE", "01 ЯДРО"),
            L.T("02 VOICE", "02 ГОЛОС"),
            L.T("03 INPUT", "03 КЛАВІШІ"),
            L.T("04 BRAIN", "04 МОЗОК"),
            L.T("05 SCHEDULER", "05 РОЗКЛАД"),
            L.T("06 CONNECTORS", "06 КОНЕКТОРИ"),
            L.T("07 APPEARANCE", "07 ВИГЛЯД"),
            L.T("08 SYSTEM", "08 СИСТЕМА"),
        };
        var navIcons = new[]
        {
            "M4,5 H20 A2,2 0 0 1 22,7 V17 A2,2 0 0 1 20,19 H4 A2,2 0 0 1 2,17 V7 A2,2 0 0 1 4,5 Z M7,10 L10,12.5 L7,15 M12,15 H16",
            "M2,12 C5,7 9,5 12,5 C15,5 19,7 22,12 C19,17 15,19 12,19 C9,19 5,17 2,12 Z M12,9 A3,3 0 1 1 11.99,9 Z",
            "M12,3 A3,3 0 0 1 15,6 V11 A3,3 0 0 1 9,11 V6 A3,3 0 0 1 12,3 Z M6,11 A6,6 0 0 0 18,11 M12,17 V21 M9,21 H15",
            "M3,6 H21 A2,2 0 0 1 23,8 V16 A2,2 0 0 1 21,18 H3 A2,2 0 0 1 1,16 V8 A2,2 0 0 1 3,6 Z M6,10 H7.5 M10.5,10 H12 M15,10 H16.5 M7,14 H17",
            "M7,7 H17 V17 H7 Z M10,10 H14 V14 H10 Z M9,3 V7 M15,3 V7 M9,17 V21 M15,17 V21 M3,9 H7 M3,15 H7 M17,9 H21 M17,15 H21",
            "M12,3 A9,9 0 1 1 11.99,3 Z M12,7 V12 L15.5,14",
            "M9,3 V8 M15,3 V8 M6,8 H18 V11 A6,6 0 0 1 6,11 Z M12,17 V21",
            "M12,3 L14.3,9.7 L21,12 L14.3,14.3 L12,21 L9.7,14.3 L3,12 L9.7,9.7 Z",
            "M12,2.5 L20,7 V17 L12,21.5 L4,17 V7 Z M12,8.5 A3.5,3.5 0 1 1 11.99,8.5 Z",
        };

        tabHost = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(20, 16, 20, 18),
        };

        deckTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(33), // 30 FPS while Command Deck or Mic VU is visible
        };
        deckTimer.Tick += (_, _) => OnDeckTimerTick();

        qrTtlTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        qrTtlTimer.Tick += (_, _) => RefreshQrCountdownAndCode();

        void ShowPage(int idx)
        {
            ActiveTabIndex = idx;
            if (searchActive)
            {
                searchActive = false;
                if (!string.IsNullOrEmpty(searchBox.Text))
                    searchBox.Text = "";
                RestoreAllCardsVisibility();
            }
            for (int i = 0; i < pages.Count; i++)
                pages[i].Visibility = i == idx ? Visibility.Visible : Visibility.Collapsed;
            if (idx >= 0 && idx < navButtons.Count && navButtons[idx].IsChecked != true)
                navButtons[idx].IsChecked = true;
            tabHost.ScrollToTop();
            SyncLiveTimers();
        }
        selectTabAction = ShowPage;

        static UIElement MakeNavIcon(string pathData)
        {
            var iconPath = new Path
            {
                Data = Geometry.Parse(pathData),
                StrokeThickness = 1.85,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
            };
            iconPath.SetBinding(Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(
                    System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(RadioButton), 1),
            });
            var canvas = new Canvas { Width = 24, Height = 24 };
            canvas.Children.Add(iconPath);
            return new Viewbox
            {
                Width = 14,
                Height = 14,
                Stretch = Stretch.Uniform,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = canvas,
            };
        }

        for (int i = 0; i < navTitles.Length; i++)
        {
            var idx = i;
            var countBadge = new TextBlock
            {
                FontFamily = Look.Mono,
                FontSize = 9.5,
                FontWeight = FontWeights.Bold,
                Foreground = Look.Accent,
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
            };
            navCountBadges.Add(countBadge);

            var itemDock = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(countBadge, Dock.Right);
            itemDock.Children.Add(countBadge);

            var itemPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
            };
            itemPanel.Children.Add(MakeNavIcon(navIcons[i]));
            itemPanel.Children.Add(new TextBlock
            {
                Text = navTitles[i],
                FontFamily = Look.Mono,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            });
            itemDock.Children.Add(itemPanel);

            var rb = new RadioButton
            {
                Content = itemDock,
                GroupName = "jarvis-nav",
                IsChecked = i == ActiveTabIndex,
                Style = Look.NavTab,
            };
            rb.Click += (_, _) =>
            {
                if (searchActive) ClearSearch(jumpToTab: idx);
            };
            rb.Checked += (_, _) =>
            {
                if (!searchActive) ShowPage(idx);
            };
            navButtons.Add(rb);
            navStack.Children.Add(rb);
        }

        sidebarBorder.Child = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = navStack,
        };
        Grid.SetColumn(sidebarBorder, 0);
        body.Children.Add(sidebarBorder);

        // Search banner inside right content area
        var searchClearBannerBtn = new Button
        {
            Content = L.T("Clear search", "Очистити"),
            Padding = new Thickness(10, 3, 10, 3),
            FontSize = 10.5,
        };
        searchClearBannerBtn.Click += (_, _) => ClearSearch();
        var searchBannerDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(searchClearBannerBtn, Dock.Right);
        searchBannerDock.Children.Add(searchClearBannerBtn);
        searchBannerDock.Children.Add(searchBannerText);
        searchBanner = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x99, 0x07, 0x22, 0x36)),
            BorderBrush = Look.Accent,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(12, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 12),
            Child = searchBannerDock,
            Visibility = Visibility.Collapsed,
        };

        // ---- Build all 9 modular pages ----
        pages.Add(BuildConsolePage());      // 00 Console
        pages.Add(BuildCorePage());         // 01 Core & Vision
        pages.Add(BuildVoicePage());        // 02 Voice & Audio
        pages.Add(BuildInputPage());        // 03 Input & Languages
        pages.Add(BuildMemoryPage());       // 04 Brain & Memory
        pages.Add(BuildSchedulerPage());    // 05 Scheduler
        pages.Add(BuildConnectorsPage());   // 06 Connectors & Live
        pages.Add(BuildAppearancePage());   // 07 Appearance
        pages.Add(BuildSystemPage());       // 08 System

        IndexSearchableCards();

        searchBox.TextChanged += (_, _) => ApplySearchFilter(searchBox.Text);
        searchBox.KeyDown += (_, ke) =>
        {
            if (ke.Key == Key.Escape)
            {
                ClearSearch();
                ke.Handled = true;
            }
        };

        PreviewKeyDown += (_, ke) =>
        {
            if (ke.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                searchBox.Focus();
                searchBox.SelectAll();
                ke.Handled = true;
            }
            else if (ke.Key == Key.Escape && searchActive)
            {
                ClearSearch();
                ke.Handled = true;
            }
        };

        var pageHolder = new StackPanel();
        pageHolder.Children.Add(searchBanner);
        pageHolder.Children.Add(searchEmptyText);
        foreach (var p in pages) pageHolder.Children.Add(p);
        pageHolder.Children.Add(hooks);
        tabHost.Content = pageHolder;
        Grid.SetColumn(tabHost, 1);
        body.Children.Add(tabHost);

        Grid.SetRow(body, 1);
        root.Children.Add(body);

        // ---- Bottom Status Footer (only shown on first-run welcome) ----
        footer = new Border
        {
            Background = Look.ChromeBrush(settings.UiTransparency),
            BorderBrush = Look.Line,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(20, 10, 20, 10),
            Visibility = welcome ? Visibility.Visible : Visibility.Collapsed,
        };
        var footerDock = new DockPanel();
        if (welcome)
        {
            var done = new Button { Content = L.T("Initialize J.A.R.V.I.S", "Запустити J.A.R.V.I.S"), Padding = new Thickness(22, 6, 22, 6), BorderBrush = Look.Accent };
            done.Click += (_, _) => { settings.Welcomed = true; main.Save(); Close(); };
            DockPanel.SetDock(done, Dock.Right);
            footerDock.Children.Add(done);
        }
        footer.Child = footerDock;
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        // ---- Layered Liquid-Glass Shell ----
        var topSpecBrush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        topSpecBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 0.0));
        topSpecBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x88, 0xC8, 0xFA, 0xFF), 0.5));
        topSpecBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 1.0));
        topSpecBrush.Freeze();
        topSpecularLine = new Border
        {
            Height = 1,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Background = topSpecBrush,
        };

        var shellLayers = new Grid();
        shellLayers.Children.Add(circuitCanvas);
        shellLayers.Children.Add(topSpecularLine);
        shellLayers.Children.Add(root);

        rootShell = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0), // Win11 DWMWCP_ROUND clips outer window corners cleanly
            Child = shellLayers,
        };
        Content = rootShell;

        StateChanged += (_, _) =>
        {
            var max = WindowState == WindowState.Maximized;
            rootShell.Margin = max ? new Thickness(7) : new Thickness(0);
            rootShell.BorderThickness = max ? new Thickness(0) : new Thickness(1);
            maxBtn.Content = max ? "❐" : "□";
        };
        ShowPage(ActiveTabIndex);
        UpdateTransparencyReadout(settings.UiTransparency);
        ApplyAppearance(settings.UiTransparency, settings.UiAnimations, settings.HudTheme);
        IsVisibleChanged += (_, _) => SyncLiveTimers();
        SourceInitialized += (_, _) =>
        {
            lastTranslucent = settings.UiTransparency > 0;
        };
        Activated += (_, _) => RefreshMic();
        if (main.Updater is not null) main.Updater.Changed += onUpdaterChanged;
        Closed += (_, _) =>
        {
            if (main.Updater is not null) main.Updater.Changed -= onUpdaterChanged;
            deckTimer.Stop();
            qrTtlTimer.Stop();
            speech.Detach();
            circuitCanvas.SetAnimationsEnabled(false);
            headerOrb.SelfAnimate = false;
            if (transparencyDirty) { transparencyDirty = false; main.Save(); }
        };
        RefreshMic();
        Refresh();
    }

    private void SyncLiveTimers()
    {
        bool needsDeckOrVu = IsVisible && (ActiveTabIndex is 0 or 1 or 8 || searchActive);
        if (needsDeckOrVu)
        {
            deckLastTick = DateTime.UtcNow;
            if (!deckTimer.IsEnabled) deckTimer.Start();
        }
        else
        {
            deckTimer.Stop();
        }

        bool needsQrTick = IsVisible && (ActiveTabIndex == 6 || searchActive) && main.RemoteWeb?.Running == true;
        if (needsQrTick)
        {
            if (!qrTtlTimer.IsEnabled) qrTtlTimer.Start();
            RefreshQrCountdownAndCode();
        }
        else
        {
            qrTtlTimer.Stop();
        }
    }

    private void OnDeckTimerTick()
    {
        var now = DateTime.UtcNow;
        var dt = Math.Clamp((now - deckLastTick).TotalSeconds, 0.001, 0.1);
        deckLastTick = now;

        Span<double> micBands = stackalloc double[AudioMeter.BandCount];
        double micLvl = AudioMeter.Sample(false, micBands);

        // Live Mic VU bar across all mounted Pre-Flight Health Decks
        for (int i = 0; i < healthDecks.Count; i++)
            healthDecks[i].UpdateMicVu(micLvl);

        if (!main.Settings.UiAnimations || (ActiveTabIndex != 0 && !searchActive))
            return;

        var e = main.Engine;
        var dMode = main.LiveStreamActive ? HologramMode.LiveSkyDive
            : e.Speaking ? HologramMode.Speaking
            : e.Listening || main.ContinuousActive ? HologramMode.Listening
            : e.Phase == Phase.Thinking ? HologramMode.Thinking
            : e.Phase == Phase.Acting ? HologramMode.Acting
            : HologramMode.Idle;
        deckOrb.SetState(dMode, main.Settings.HudTheme, main.Settings.UiAnimations);
        deckWave.SetState(dMode, main.Settings.HudTheme, main.Settings.UiAnimations);

        Span<double> b = stackalloc double[AudioMeter.BandCount];
        double lvl = 0;
        if (dMode == HologramMode.Speaking) lvl = AudioMeter.Sample(true, b);
        else if (dMode == HologramMode.Listening)
        {
            lvl = micLvl;
            micBands.CopyTo(b);
        }
        else if (dMode == HologramMode.LiveSkyDive)
        {
            var v = AudioMeter.Sample(true, b);
            lvl = Math.Max(v, micLvl);
            for (int i = 0; i < b.Length; i++) b[i] = Math.Max(b[i], micBands[i]);
        }
        deckOrb.Tick(dt, lvl, b);
        deckWave.Tick(dt, lvl, b);
    }

    // ---- Cross-Tab Ctrl+F Search Indexing & Filtering ----

    private void IndexSearchableCards()
    {
        var sb = new System.Text.StringBuilder(256);
        foreach (var entry in searchCards)
        {
            sb.Clear();
            sb.Append(entry.Title).Append(' ').Append(entry.ExtraKeywords).Append(' ');
            if (entry.TabIndex >= 0 && entry.TabIndex < navShortTitles.Length)
                sb.Append(navShortTitles[entry.TabIndex]).Append(' ');
            CollectTextRecursive(entry.Inner, sb);
            entry.Corpus = sb.ToString();
        }
    }

    private static void CollectTextRecursive(DependencyObject obj, System.Text.StringBuilder sb)
    {
        if (obj is TextBlock tb && !string.IsNullOrWhiteSpace(tb.Text))
            sb.Append(tb.Text).Append(' ');
        else if (obj is ContentControl cc && cc.Content is string s && !string.IsNullOrWhiteSpace(s))
            sb.Append(s).Append(' ');
        else if (obj is TextBox box && box.Tag is string ph && !string.IsNullOrWhiteSpace(ph))
            sb.Append(ph).Append(' ');

        foreach (var child in LogicalTreeHelper.GetChildren(obj))
        {
            if (child is DependencyObject d)
                CollectTextRecursive(d, sb);
        }
    }

    private void ApplySearchFilter(string rawQuery)
    {
        var q = (rawQuery ?? "").Trim();
        searchClearBtn.Visibility = q.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (q.Length == 0)
        {
            if (searchActive) ClearSearch();
            return;
        }

        searchActive = true;
        var tokens = q.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var perTabMatches = new int[pages.Count];
        int totalMatches = 0;

        foreach (var entry in searchCards)
        {
            bool match = true;
            for (int t = 0; t < tokens.Length; t++)
            {
                if (!entry.Corpus.Contains(tokens[t], StringComparison.OrdinalIgnoreCase))
                {
                    match = false;
                    break;
                }
            }
            entry.Card.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
            entry.JumpBadge.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
            if (match)
            {
                totalMatches++;
                if (entry.TabIndex >= 0 && entry.TabIndex < perTabMatches.Length)
                    perTabMatches[entry.TabIndex]++;
            }
        }

        int tabsWithMatches = 0;
        for (int i = 0; i < pages.Count; i++)
        {
            bool has = perTabMatches[i] > 0;
            if (has) tabsWithMatches++;
            pages[i].Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            navButtons[i].Opacity = has ? 1.0 : 0.42;
            navCountBadges[i].Text = has ? perTabMatches[i].ToString() : "";
            navCountBadges[i].Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        }

        searchBanner.Visibility = Visibility.Visible;
        searchBannerText.Text = L.T(
            $"Search \"{q}\": {totalMatches} matching section(s) across {tabsWithMatches} tab(s)",
            $"Пошук «{q}»: знайдено {totalMatches} розділ(ів) у {tabsWithMatches} вкладках");
        searchEmptyText.Text = L.T(
            $"No settings matched \"{q}\". Try English or Ukrainian keywords (e.g. voice, kokoro, qr, intercom, hotkey, semantic, порт, голос).",
            $"Нічого не знайдено за запитом «{q}». Спробуйте слова українською або англійською (голос, kokoro, qr, intercom, клавіші, порт).");
        searchEmptyText.Visibility = totalMatches == 0 ? Visibility.Visible : Visibility.Collapsed;
        tabHost.ScrollToTop();
        SyncLiveTimers();
    }

    private void RestoreAllCardsVisibility()
    {
        searchBanner.Visibility = Visibility.Collapsed;
        searchEmptyText.Visibility = Visibility.Collapsed;
        foreach (var entry in searchCards)
        {
            entry.Card.Visibility = Visibility.Visible;
            entry.JumpBadge.Visibility = Visibility.Collapsed;
        }
        for (int i = 0; i < navButtons.Count; i++)
        {
            navButtons[i].Opacity = 1.0;
            navCountBadges[i].Visibility = Visibility.Collapsed;
        }
    }

    private void ClearSearch(int? jumpToTab = null, HudGlassCard? scrollTarget = null)
    {
        searchActive = false;
        if (!string.IsNullOrEmpty(searchBox.Text))
            searchBox.Text = "";
        searchClearBtn.Visibility = Visibility.Collapsed;
        RestoreAllCardsVisibility();
        var targetTab = jumpToTab ?? ActiveTabIndex;
        SelectTab(targetTab);
        if (scrollTarget is not null)
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => scrollTarget.BringIntoView());
    }

    // ---- Shared Card / Control Factories ----

    private StackPanel Card(string head, int tabIndex, string extraKeywords = "")
    {
        var inner = new StackPanel();
        var titleDock = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 9) };

        var tabLabel = tabIndex >= 0 && tabIndex < navShortTitles.Length ? navShortTitles[tabIndex] : $"0{tabIndex}";
        var jumpBadge = new Button
        {
            Content = $"{tabLabel} →",
            Padding = new Thickness(8, 2, 8, 2),
            FontFamily = Look.Mono,
            FontSize = 9.5,
            BorderBrush = Look.Accent,
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(8, 0, 0, 0),
        };
        DockPanel.SetDock(jumpBadge, Dock.Right);
        titleDock.Children.Add(jumpBadge);

        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(new Border
        {
            Width = 3,
            Height = 12,
            CornerRadius = new CornerRadius(1.5),
            Background = Look.Accent,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        titleRow.Children.Add(new TextBlock
        {
            Text = head,
            FontFamily = Look.Mono,
            FontWeight = FontWeights.Bold,
            FontSize = 11,
            Foreground = Look.Accent,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        });
        titleDock.Children.Add(titleRow);
        inner.Children.Add(titleDock);

        var border = new HudGlassCard
        {
            Background = Look.Card,
            BorderBrush = Look.SpecularBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16, 13, 16, 14),
            Margin = new Thickness(0, 0, 0, 12),
            Child = inner,
        };
        jumpBadge.Click += (_, _) => ClearSearch(jumpToTab: tabIndex, scrollTarget: border);

        glassCards.Add(border);
        searchCards.Add(new SearchCardEntry
        {
            Card = border,
            Inner = inner,
            TabIndex = tabIndex,
            Title = head,
            ExtraKeywords = extraKeywords,
            JumpBadge = jumpBadge,
        });
        return inner;
    }

    internal static TextBox GlassTextBox(string placeholder, bool multiLine, double minHeight = 0, bool monospace = false) =>
        Look.GlassTextBox(placeholder, multiLine, minHeight, monospace);

    public static TextBlock Note(string t) => new()
    {
        Text = t,
        Foreground = Look.Soft,
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 8, 0, 0),
    };

    public static WrapPanel Chips(string group, string[] items, int selected, Action<int> changed)
    {
        var panel = new WrapPanel();
        for (int i = 0; i < items.Length; i++)
        {
            var n = i;
            var r = new RadioButton { Content = items[i], GroupName = "jarvis-" + group, IsChecked = i == selected };
            if (Look.Chip is { } style) r.Style = style; else r.Margin = new Thickness(0, 0, 12, 6);
            if (Look.Chip is null) r.Foreground = Look.Ink;
            r.Checked += (_, _) => changed(n);
            panel.Children.Add(r);
        }
        return panel;
    }

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    public void ApplyAppearance(int transparency, bool animations, string hudTheme = "stark")
    {
        var clamped = Math.Clamp(transparency, 0, 100);
        var translucent = clamped > 0;
        if (lastTranslucent != translucent)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != 0)
            {
                try { GlassWindow(hwnd, translucent); lastTranslucent = translucent; }
                catch (Exception e) { Log("glass switch", e); }
            }
        }

        rootShell.Background = Look.ShellBrush(clamped);
        rootShell.BorderBrush = Look.WindowBorderBrush(clamped);
        var chrome = Look.ChromeBrush(clamped);
        headerBar.Background = chrome;
        sidebarBorder.Background = chrome;
        footer.Background = chrome;
        topSpecularLine.Opacity = clamped == 0 ? 0.25 : 0.45 + (clamped / 100.0) * 0.55;

        var reticleColor = HudChrome.AccentColorForTheme(hudTheme);
        var cardBg = Look.CardBrush(clamped);
        var cardRim = Look.CardBorderBrush(clamped);
        for (int i = 0; i < glassCards.Count; i++)
        {
            glassCards[i].Background = cardBg;
            glassCards[i].BorderBrush = cardRim;
            glassCards[i].SetReticleStyle(reticleColor, 0.72, 10);
        }
        pillBadge.BorderBrush = cardRim;
        var pvAlpha = (byte)Math.Round(0xDC + (clamped / 100.0) * (0x90 - 0xDC));
        if (previewBox is not null)
            previewBox.Background = new SolidColorBrush(Color.FromArgb(pvAlpha, 0x05, 0x0B, 0x15));

        circuitCanvas.SetTransparency(clamped);
        circuitCanvas.SetAnimationsEnabled(animations);

        headerOrb.SetState(main.Engine.Speaking ? HologramMode.Speaking : HologramMode.Idle, hudTheme, animations);
        headerOrb.SelfAnimate = animations;
        deckOrb.SetState(HologramMode.Idle, hudTheme, animations);
        deckWave.SetState(HologramMode.Idle, hudTheme, animations);
        SyncLiveTimers();
    }

    public void Refresh()
    {
        var e = main.Engine;
        statusPill.Text = e.BrainReady ? L.T("ONLINE", "ОНЛАЙН") : e.BrainChecking ? L.T("SYNCING", "СИНХР.") : L.T("OFFLINE", "ОФЛАЙН");
        statusPill.Foreground = e.BrainReady ? Look.Good : e.BrainChecking ? Look.Accent : Look.Warn;

        var liveActive = main.LiveStreamActive;
        var liveConn = main.LiveStreamConnecting;
        var hasLiveKey = main.Secrets.HasGeminiLiveKey();
        headerLiveBtn.Visibility = hasLiveKey || liveActive || liveConn ? Visibility.Visible : Visibility.Collapsed;
        headerLiveBtn.Content = liveActive ? L.T("Stop Live", "Стоп Live") : liveConn ? "..." : "Live";
        headerLiveBtn.BorderBrush = liveActive ? Look.Warn : Look.Accent;

        listenBtn.Content = main.ContinuousActive ? L.T("Stop Mic", "Стоп мікр.") : main.StandbyActive ? L.T("Wake Mic", "Активувати") : L.T("Start Mic", "Мікрофон");
        listenBtn.Visibility = main.Settings.VoiceMode == "toggle" ? Visibility.Visible : Visibility.Collapsed;

        var orbMode = main.LiveStreamActive ? HologramMode.LiveSkyDive
            : e.Speaking ? HologramMode.Speaking
            : e.Listening || main.ContinuousActive ? HologramMode.Listening
            : e.Phase == Phase.Thinking ? HologramMode.Thinking
            : e.Phase == Phase.Acting ? HologramMode.Acting
            : HologramMode.Idle;
        headerOrb.SetState(orbMode, main.Settings.HudTheme, main.Settings.UiAnimations);

        hooks.Text = main.HooksProblem ?? "";
        hooks.Visibility = main.HooksProblem is null ? Visibility.Collapsed : Visibility.Visible;

        RefreshCorePage();
        RefreshVoicePage();
        RefreshSystemAndConnectorsPages();

        for (int i = 0; i < healthDecks.Count; i++)
            healthDecks[i].Refresh(cachedMicCount);

        speech.Refresh();
        SyncLiveTimers();
    }

    public void Bring()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        var me = new WindowInteropHelper(this).Handle;
        if (me != 0 && GetForegroundWindow() != me) Raise(me);
    }
}
