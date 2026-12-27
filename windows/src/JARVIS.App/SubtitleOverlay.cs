using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using static JARVIS.App.Native;

namespace JARVIS.App;

/// <summary>
/// Draggable, capture-excluded floating Liquid-Glass live subtitle bar.
/// Displays real-time loopback/mic captions plus optional EN &lt;-&gt; UA translation line,
/// active mode highlights, click-through lock with a slim hover-unlock strip,
/// multi-monitor position persistence, and graceful idle opacity dimming.
/// </summary>
internal sealed class SubtitleOverlay : Window
{
    private const double IdleDimOpacity = 0.15;
    private static readonly Duration FadeDuration = TimeSpan.FromMilliseconds(550);

    private readonly HudGlassCard shell;
    private readonly DockPanel topBar;
    private readonly StackPanel modeControlsPanel;
    private readonly Button origBtn;
    private readonly Button toUkBtn;
    private readonly Button toEnBtn;
    private readonly Button lockBtn;
    private readonly Button closeBtn;
    private readonly Border unlockStrip;
    private readonly Button unlockBtn;
    private readonly TextBlock speakerText = new()
    {
        FontFamily = Look.Mono,
        FontSize = 10,
        FontWeight = FontWeights.Bold,
        Foreground = Look.Accent,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock captionText = new()
    {
        FontFamily = Look.Font,
        FontSize = 16,
        FontWeight = FontWeights.Medium,
        Foreground = Look.Ink,
        TextWrapping = TextWrapping.Wrap,
    };
    private readonly TextBlock translatedText = new()
    {
        FontFamily = Look.Font,
        FontSize = 14,
        Foreground = Look.Accent,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 3, 0, 0),
        Visibility = Visibility.Collapsed,
    };
    private readonly DispatcherTimer fadeTimer;
    private readonly DispatcherTimer unlockProbeTimer;
    private readonly Action<string> onModeChange;
    private readonly Action onCloseRequested;

    private nint hwnd;
    private string activeMode = "off";
    private string hudTheme = "stark";
    private string lastSpeaker = "";
    private bool hasLiveCaption;
    private bool isIdleDimmed;
    private bool clickThrough;
    private bool hoveringUnlockStrip;

    // Theme brushes for mode button highlighting
    private Brush accentBrush = Look.Accent;
    private Brush activeModeBg = HologramPalette.FrozenBrush(Color.FromArgb(0xEE, 0x0B, 0x42, 0x5E));
    private static readonly Brush InactiveModeBg = HologramPalette.FrozenBrush(Color.FromArgb(0x66, 0x07, 0x13, 0x22));
    private static readonly Brush UnlockIdleBg = HologramPalette.FrozenBrush(Color.FromArgb(0x88, 0x07, 0x13, 0x22));
    private static readonly Brush UnlockHoverBg = HologramPalette.FrozenBrush(Color.FromArgb(0xF0, 0x0B, 0x3D, 0x58));

    /// <summary>Raised when the owner drags the subtitle bar to a new position (DIP Left, Top).</summary>
    public Action<double, double>? PositionSaved { get; set; }

    /// <summary>Raised when click-through lock is toggled by the owner.</summary>
    public event Action<bool>? ClickThroughChanged;

    /// <summary>True when click-through mode passes mouse clicks directly to underlying videos/games.</summary>
    public bool ClickThrough => clickThrough;

    public SubtitleOverlay(Action<string> onModeChange, Action onCloseRequested)
    {
        this.onModeChange = onModeChange;
        this.onCloseRequested = onCloseRequested;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Width = 760;
        SizeToContent = SizeToContent.Height;
        Title = "JARVIS Live Subtitles";
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        if (Look.Styles() is { } styles) Resources.MergedDictionaries.Add(styles);

        PlaceDefaultPosition();

        topBar = new DockPanel { Margin = new Thickness(0, 0, 0, 4), Cursor = Cursors.SizeAll };
        modeControlsPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        Button MakeModeButton(string id, string label)
        {
            var modeCopy = id;
            var btn = new Button
            {
                Content = label,
                Padding = new Thickness(7, 1.5, 7, 1.5),
                FontSize = 9.5,
                Margin = new Thickness(3, 0, 0, 0),
                Focusable = false,
            };
            btn.Click += (_, _) =>
            {
                SetActiveMode(modeCopy);
                this.onModeChange(modeCopy);
            };
            modeControlsPanel.Children.Add(btn);
            return btn;
        }

        origBtn = MakeModeButton("off", "Orig");
        toUkBtn = MakeModeButton("to_uk", "→ UA");
        toEnBtn = MakeModeButton("to_en", "→ EN");

        lockBtn = new Button
        {
            Content = "🔓",
            Padding = new Thickness(6, 1, 6, 1),
            FontSize = 10,
            Margin = new Thickness(6, 0, 0, 0),
            Background = InactiveModeBg,
            BorderBrush = Look.Line,
            Focusable = false,
        };
        lockBtn.Click += (_, _) => SetClickThrough(true, notify: true);
        modeControlsPanel.Children.Add(lockBtn);

        closeBtn = new Button
        {
            Content = "×",
            Padding = new Thickness(6, 0, 6, 1),
            FontSize = 11.5,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Margin = new Thickness(4, 0, 0, 0),
            Focusable = false,
        };
        closeBtn.Click += (_, _) => this.onCloseRequested();
        modeControlsPanel.Children.Add(closeBtn);

        DockPanel.SetDock(modeControlsPanel, Dock.Right);
        topBar.Children.Add(modeControlsPanel);
        topBar.Children.Add(speakerText);
        topBar.MouseLeftButtonDown += (_, e) =>
        {
            if (clickThrough || e.ButtonState != MouseButtonState.Pressed) return;
            try
            {
                DragMove();
                PositionSaved?.Invoke(Left, Top);
            }
            catch { }
        };

        // Slim hover-unlock strip visible only when click-through is locked
        unlockBtn = new Button
        {
            Content = "🔒",
            Padding = new Thickness(6, 1, 6, 1),
            FontSize = 9.5,
            FontFamily = Look.Mono,
            Foreground = Look.Ink,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Focusable = false,
            Cursor = Cursors.Hand,
        };
        unlockBtn.Click += (_, _) => SetClickThrough(false, notify: true);

        unlockStrip = new Border
        {
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            BorderBrush = Look.Line,
            Background = UnlockIdleBg,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Opacity = 0.62,
            Visibility = Visibility.Collapsed,
            Child = unlockBtn,
        };

        var stack = new StackPanel();
        stack.Children.Add(topBar);
        stack.Children.Add(captionText);
        stack.Children.Add(translatedText);

        var rootGrid = new Grid();
        rootGrid.Children.Add(stack);
        rootGrid.Children.Add(unlockStrip);

        shell = new HudGlassCard
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16, 10, 16, 12),
            Margin = new Thickness(8),
            Effect = Look.CyanGlow(14, 0.32),
            Child = rootGrid,
        };
        Content = shell;

        fadeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(9) };
        fadeTimer.Tick += (_, _) =>
        {
            fadeTimer.Stop();
            isIdleDimmed = true;
            if (!IsMouseOver && !hoveringUnlockStrip)
                AnimateOpacityTo(IdleDimOpacity);
        };

        unlockProbeTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(120),
        };
        unlockProbeTimer.Tick += (_, _) => ProbeUnlockStripHover();

        MouseEnter += (_, _) =>
        {
            if (!clickThrough) RestoreFullOpacity(resetIdle: false);
        };
        MouseLeave += (_, _) =>
        {
            if (!clickThrough && isIdleDimmed)
                AnimateOpacityTo(IdleDimOpacity);
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                RestoreFullOpacity(resetIdle: true);
                fadeTimer.Stop();
                fadeTimer.Start();
                SyncUnlockProbeTimer();
            }
            else
            {
                fadeTimer.Stop();
                unlockProbeTimer.Stop();
                hoveringUnlockStrip = false;
            }
        };
        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            Look.Protect(this);
            ApplyClickThroughStyle(clickThrough && !hoveringUnlockStrip);
        };
        Closed += (_, _) =>
        {
            fadeTimer.Stop();
            unlockProbeTimer.Stop();
        };

        ApplyAppearance(45, "stark");
        SetActiveMode("off");
        RefreshLocale();
    }

    public void ApplyAppearance(int transparency, string hudTheme = "stark")
    {
        this.hudTheme = string.IsNullOrWhiteSpace(hudTheme) ? "stark" : hudTheme;
        var accent = HudChrome.AccentColorForTheme(this.hudTheme);
        accentBrush = HologramPalette.FrozenBrush(accent);
        activeModeBg = HologramPalette.FrozenBrush(Color.FromArgb(
            0xEE,
            (byte)Math.Min(255, 0x0A + accent.R / 5),
            (byte)Math.Min(255, 0x22 + accent.G / 5),
            (byte)Math.Min(255, 0x36 + accent.B / 5)));

        shell.Background = Look.FloatingPanelBrush(Math.Min(transparency, 65));
        shell.BorderBrush = Look.CardBorderBrush(transparency);
        shell.SetReticleStyle(accent, 0.72, 10);
        speakerText.Foreground = accentBrush;
        translatedText.Foreground = accentBrush;
        UpdateModeHighlights();
    }

    /// <summary>Updates the visual highlight on Orig / → UA / → EN buttons.</summary>
    public void SetActiveMode(string mode)
    {
        var norm = (mode ?? "off").Trim().ToLowerInvariant();
        if (norm is not ("off" or "to_uk" or "to_en")) norm = "off";
        activeMode = norm;
        UpdateModeHighlights();
    }

    /// <summary>
    /// Enables or disables click-through lock so subtitles never eat clicks over videos/games.
    /// While locked, hovering the slim top-right lock pill temporarily unlocks it for 1-click toggle.
    /// </summary>
    public void SetClickThrough(bool enabled, bool notify = false)
    {
        clickThrough = enabled;
        hoveringUnlockStrip = false;

        modeControlsPanel.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        topBar.Cursor = enabled ? Cursors.Arrow : Cursors.SizeAll;
        unlockStrip.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        SetUnlockStripVisual(hovered: false);

        ApplyClickThroughStyle(enabled);
        SyncUnlockProbeTimer();
        if (notify) ClickThroughChanged?.Invoke(enabled);
    }

    /// <summary>Restores a previously saved dragged position (nullable convenience overload).</summary>
    public void RestorePosition(double? left, double? top) =>
        RestorePosition(left ?? double.NaN, top ?? double.NaN);

    /// <summary>
    /// Restores a previously saved dragged position using <see cref="double.NaN"/> as the unset sentinel.
    /// Accurately preserves negative secondary-monitor coordinates while clamping orphaned coordinates onto an active monitor.
    /// </summary>
    public void RestorePosition(double left, double top)
    {
        if (double.IsNaN(left) || double.IsNaN(top) || !double.IsFinite(left) || !double.IsFinite(top))
        {
            PlaceDefaultPosition();
            return;
        }

        WindowStartupLocation = WindowStartupLocation.Manual;
        var validated = ValidateMultiMonitorPosition(left, top, Width, 110);
        Left = validated.X;
        Top = validated.Y;
    }

    public void RefreshLocale()
    {
        origBtn.Content = L.T("Orig", "Ориг");
        lockBtn.ToolTip = L.T(
            "Lock click-through (pass clicks to video/game)",
            "Заблокувати кліки (пропускати до відео/гри)");
        closeBtn.ToolTip = L.T("Hide live subtitles", "Сховати субтитри");
        unlockStrip.ToolTip = L.T(
            "Click-through locked — hover & click to unlock",
            "Клік крізь вікно — наведіть і натисніть, щоб розблокувати");
        SetUnlockStripVisual(hoveringUnlockStrip);

        if (!hasLiveCaption)
        {
            speakerText.Text = L.T("LIVE SUBTITLES", "СУБТИТРИ");
            captionText.Text = L.T("Listening for speech...", "Очікування мовлення...");
        }
        else
        {
            speakerText.Text = FormatSpeaker(lastSpeaker);
        }
    }

    public void ShowCaption(string speaker, string text, string? translated = null)
    {
        Dispatcher.BeginInvoke(() =>
        {
            lastSpeaker = speaker ?? "";
            hasLiveCaption = true;
            speakerText.Text = FormatSpeaker(lastSpeaker);
            captionText.Text = text.Trim();
            if (!string.IsNullOrWhiteSpace(translated))
            {
                translatedText.Text = translated.Trim();
                translatedText.Visibility = Visibility.Visible;
            }
            else
            {
                translatedText.Text = "";
                translatedText.Visibility = Visibility.Collapsed;
            }

            RestoreFullOpacity(resetIdle: true);
            fadeTimer.Stop();
            fadeTimer.Start();
            if (!IsVisible) Show();
        });
    }

    private void UpdateModeHighlights()
    {
        void StyleMode(Button btn, bool active)
        {
            btn.Background = active ? activeModeBg : InactiveModeBg;
            btn.BorderBrush = active ? accentBrush : Look.Line;
            btn.BorderThickness = new Thickness(active ? 1.25 : 0.9);
            btn.Foreground = active ? Look.Ink : Look.Soft;
            btn.FontWeight = active ? FontWeights.Bold : FontWeights.Normal;
        }

        StyleMode(origBtn, activeMode == "off");
        StyleMode(toUkBtn, activeMode == "to_uk");
        StyleMode(toEnBtn, activeMode == "to_en");
    }

    private void ProbeUnlockStripHover()
    {
        if (!clickThrough || !IsVisible || unlockStrip.Visibility != Visibility.Visible)
        {
            unlockProbeTimer.Stop();
            return;
        }
        if (PresentationSource.FromVisual(unlockStrip) is null || unlockStrip.ActualWidth < 4 || unlockStrip.ActualHeight < 4)
            return;
        if (!GetCursorPos(out var cur)) return;

        try
        {
            var tl = unlockStrip.PointToScreen(new Point(0, 0));
            var br = unlockStrip.PointToScreen(new Point(unlockStrip.ActualWidth, unlockStrip.ActualHeight));
            const double pad = 6.0;
            bool inside = cur.X >= tl.X - pad && cur.X <= br.X + pad
                       && cur.Y >= tl.Y - pad && cur.Y <= br.Y + pad;

            if (inside == hoveringUnlockStrip) return;
            hoveringUnlockStrip = inside;
            SetUnlockStripVisual(inside);
            ApplyClickThroughStyle(passThrough: !inside);
            if (inside)
                RestoreFullOpacity(resetIdle: false);
            else if (isIdleDimmed)
                AnimateOpacityTo(IdleDimOpacity);
        }
        catch { }
    }

    private void SetUnlockStripVisual(bool hovered)
    {
        if (hovered)
        {
            unlockBtn.Content = L.T("🔓 Unlock", "🔓 Розбл.");
            unlockStrip.Background = UnlockHoverBg;
            unlockStrip.BorderBrush = accentBrush;
            unlockStrip.Opacity = 1.0;
        }
        else
        {
            unlockBtn.Content = "🔒";
            unlockStrip.Background = UnlockIdleBg;
            unlockStrip.BorderBrush = Look.Line;
            unlockStrip.Opacity = 0.62;
        }
    }

    private void SyncUnlockProbeTimer()
    {
        if (clickThrough && IsVisible)
        {
            if (!unlockProbeTimer.IsEnabled) unlockProbeTimer.Start();
        }
        else
        {
            unlockProbeTimer.Stop();
        }
    }

    private void ApplyClickThroughStyle(bool passThrough)
    {
        if (hwnd == 0) hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0) return;
        var ex = (long)GetWindowLongPtr(hwnd, GWL_EXSTYLE)
                 | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
        ex = passThrough ? ex | WS_EX_TRANSPARENT : ex & ~WS_EX_TRANSPARENT;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, (nint)ex);
    }

    private void RestoreFullOpacity(bool resetIdle)
    {
        if (resetIdle) isIdleDimmed = false;
        BeginAnimation(OpacityProperty, null);
        Opacity = 1.0;
    }

    private void AnimateOpacityTo(double target)
    {
        var anim = new DoubleAnimation(target, FadeDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Timeline.SetDesiredFrameRate(anim, 30);
        BeginAnimation(OpacityProperty, anim);
    }

    private void PlaceDefaultPosition()
    {
        WindowStartupLocation = WindowStartupLocation.Manual;
        var work = DpiSpace.GetWorkAreaDipAtPoint(0, 0);
        Left = Math.Max(work.Left + 16, work.Left + (work.Width - Width) * 0.5);
        Top = Math.Max(work.Top + 16, work.Bottom - 160);
    }

    private static Point ValidateMultiMonitorPosition(double left, double top, double width, double estHeight)
    {
        var monitors = Front.Monitors();
        if (monitors.Count > 0)
        {
            foreach (var m in monitors)
            {
                int cx = (int)Math.Round(m.WorkArea.MinX + m.WorkArea.Width * 0.5);
                int cy = (int)Math.Round(m.WorkArea.MinY + m.WorkArea.Height * 0.5);
                var work = DpiSpace.GetWorkAreaDipAtPoint(cx, cy);
                var overlapX = Math.Min(left + width, work.Right) - Math.Max(left, work.Left);
                var overlapY = Math.Min(top + estHeight, work.Bottom) - Math.Max(top, work.Top);
                if (overlapX >= 120 && overlapY >= 40)
                    return new Point(left, top);
            }

            // Off all displays (e.g. secondary monitor disconnected): clamp onto primary work area.
            var primary = monitors.FirstOrDefault(m => m.Primary) ?? monitors[0];
            int pcx = (int)Math.Round(primary.WorkArea.MinX + primary.WorkArea.Width * 0.5);
            int pcy = (int)Math.Round(primary.WorkArea.MinY + primary.WorkArea.Height * 0.5);
            var clamped = DpiSpace.ClampWindowRectToMonitorWorkArea(left, top, width, estHeight, pcx, pcy, marginDip: 12);
            return new Point(clamped.X, clamped.Y);
        }

        var vLeft = SystemParameters.VirtualScreenLeft;
        var vTop = SystemParameters.VirtualScreenTop;
        var vRight = vLeft + SystemParameters.VirtualScreenWidth;
        var vBottom = vTop + SystemParameters.VirtualScreenHeight;
        return new Point(
            Math.Clamp(left, vLeft, Math.Max(vLeft, vRight - 140)),
            Math.Clamp(top, vTop, Math.Max(vTop, vBottom - 60)));
    }

    private static string FormatSpeaker(string speaker) =>
        string.Equals(speaker, "You", StringComparison.OrdinalIgnoreCase)
            ? L.T("YOU", "ВИ")
            : L.T("SYSTEM AUDIO", "ЗВУК ПК");
}
