using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using JARVIS.Core;
using static JARVIS.App.Native;

namespace JARVIS.App;

/// <summary>Compact circular countdown ring for confirmation and background approval cards.</summary>
internal sealed class CountdownRing : FrameworkElement
{
    private double fraction = 1.0;
    private int secondsLeft = 60;
    private Color ringColor = Color.FromRgb(0xFF, 0xB0, 0x20);

    public CountdownRing()
    {
        Width = 28;
        Height = 28;
        IsHitTestVisible = false;
    }

    public void Update(double frac, int secs, Color color)
    {
        fraction = Math.Clamp(frac, 0.0, 1.0);
        secondsLeft = Math.Max(0, secs);
        ringColor = color;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size < 12) return;
        var cx = ActualWidth * 0.5;
        var cy = ActualHeight * 0.5;
        var r = size * 0.42;

        // Track ring
        var trackPen = new Pen(new SolidColorBrush(Color.FromArgb(0x44, 0x80, 0xB4, 0xD8)), 2.0);
        trackPen.Freeze();
        dc.DrawEllipse(null, trackPen, new Point(cx, cy), r, r);

        // Active remaining arc
        if (fraction > 0.01)
        {
            var arcPen = new Pen(new SolidColorBrush(ringColor), 2.2)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
            };
            arcPen.Freeze();
            if (fraction >= 0.995)
            {
                dc.DrawEllipse(null, arcPen, new Point(cx, cy), r, r);
            }
            else
            {
                double startRad = -Math.PI * 0.5;
                double sweepRad = fraction * Math.PI * 2.0;
                double endRad = startRad + sweepRad;
                var p0 = new Point(cx + Math.Cos(startRad) * r, cy + Math.Sin(startRad) * r);
                var p1 = new Point(cx + Math.Cos(endRad) * r, cy + Math.Sin(endRad) * r);
                var geom = new StreamGeometry();
                using (var ctx = geom.Open())
                {
                    ctx.BeginFigure(p0, false, false);
                    ctx.ArcTo(p1, new Size(r, r), 0, sweepRad > Math.PI, SweepDirection.Clockwise, true, false);
                }
                geom.Freeze();
                dc.DrawGeometry(null, arcPen, geom);
            }
        }

        // Centered seconds readout
        var ft = new FormattedText(
            secondsLeft.ToString(),
            System.Globalization.CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface(Look.Mono, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            9.0,
            Look.Ink,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(ft, new Point(cx - ft.Width * 0.5, cy - ft.Height * 0.5));
    }
}

/// <summary>
/// Tony Stark holographic floating speech, mission progress, undo toast &amp; non-blocking background approval HUD
/// anchored to the bottom center of the active monitor.
/// P0 #8 Click-Wall Fix: root Grid uses Background = null so empty areas outside visible glass pills never block clicks.
/// </summary>
internal sealed class Overlay : Window
{
    private const double StripDip = 340;
    private const double ConfirmVisualSeconds = 60.0;
    private const double UndoToastSeconds = 7.0;
    private const double PostTtsGraceSeconds = 2.5;
    private const double FadeOutMs = 220.0;

    private sealed record BgApprovalItem(int MissionId, string Title, string Reason, Action<bool> OnReply, DateTime CreatedUtc);

    // Main HUD pill controls
    private readonly HologramOrb orb = new()
    {
        Width = 60,
        Height = 60,
        Margin = new Thickness(0, 0, 14, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly VoiceWaveCanvas wave = new()
    {
        Height = 32,
        Margin = new Thickness(0, 8, 0, 0),
        Visibility = Visibility.Collapsed,
    };
    private readonly TextBlock badge = new()
    {
        Text = "◉ J.A.R.V.I.S // STANDBY",
        Foreground = Look.Accent,
        FontFamily = Look.Mono,
        FontSize = 10.5,
        FontWeight = FontWeights.Bold,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly Border riskPill = new()
    {
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(7, 1.5, 7, 1.5),
        Margin = new Thickness(8, 0, 0, 0),
        BorderThickness = new Thickness(1),
        VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed,
    };
    private readonly TextBlock riskPillText = new()
    {
        FontFamily = Look.Mono,
        FontSize = 9,
        FontWeight = FontWeights.Bold,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly Border bgBadge = new()
    {
        Background = new SolidColorBrush(Color.FromArgb(0x44, 0x2C, 0xE5, 0x9B)),
        BorderBrush = new SolidColorBrush(Color.FromArgb(0xAA, 0x2C, 0xE5, 0x9B)),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(7, 1, 7, 1),
        Margin = new Thickness(8, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed,
    };
    private readonly TextBlock bgBadgeText = new()
    {
        Text = "BG: 0",
        Foreground = Look.Good,
        FontFamily = Look.Mono,
        FontSize = 9.5,
        FontWeight = FontWeights.Bold,
    };
    private readonly TextBlock telemetryTag = new()
    {
        Text = "AUDIO SYNC · Ctrl+Alt+S",
        Foreground = Look.Soft,
        Opacity = 0.78,
        FontFamily = Look.Mono,
        FontSize = 9.5,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(10, 0, 0, 0),
    };
    private readonly Button copyBtn = new()
    {
        Content = "Copy",
        Padding = new Thickness(8, 1.5, 8, 1.5),
        FontSize = 9.5,
        FontFamily = Look.Mono,
        Margin = new Thickness(8, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Opacity = 0,
        Visibility = Visibility.Collapsed,
        Focusable = false,
    };
    private readonly TextBlock subCaption = new()
    {
        Foreground = Look.Soft,
        FontSize = 11.5,
        FontFamily = Look.Font,
        TextWrapping = TextWrapping.Wrap,
        MaxWidth = 540,
        Margin = new Thickness(0, 3, 0, 1),
        Visibility = Visibility.Collapsed,
    };
    private readonly TextBlock text = new()
    {
        Foreground = Look.Ink,
        FontSize = 14.5,
        TextWrapping = TextWrapping.Wrap,
        MaxWidth = 540,
        VerticalAlignment = VerticalAlignment.Center,
        FontFamily = Look.Font,
        Margin = new Thickness(0, 2, 0, 0),
    };
    private readonly StackPanel missionRow = new()
    {
        Orientation = Orientation.Horizontal,
        Margin = new Thickness(0, 5, 0, 0),
        Visibility = Visibility.Collapsed,
    };
    private readonly TextBlock missionText = new()
    {
        Foreground = Look.Accent,
        FontFamily = Look.Mono,
        FontSize = 10.5,
        TextTrimming = TextTrimming.CharacterEllipsis,
        MaxWidth = 510,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly HudGlassCard pillBorder;
    private readonly DropShadowEffect pillGlow;
    private readonly CountdownRing confirmRing = new()
    {
        Margin = new Thickness(0, 0, 8, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed,
    };
    private readonly StackPanel buttons = new()
    {
        Orientation = Orientation.Horizontal,
        Margin = new Thickness(14, 0, 0, 0),
        Visibility = Visibility.Collapsed,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly Button yesBtn, noBtn;

    // 7-Second Clickable [↩ Undo] Toast pill
    private readonly HudGlassCard undoToastBorder;
    private readonly TextBlock undoSummaryText = new()
    {
        Foreground = Look.Ink,
        FontFamily = Look.Font,
        FontSize = 12.5,
        MaxWidth = 420,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 12, 0),
    };
    private readonly Button undoActionBtn;
    private readonly Border undoProgressFill = new()
    {
        Height = 2.5,
        CornerRadius = new CornerRadius(1.25),
        Background = Look.Good,
        HorizontalAlignment = HorizontalAlignment.Left,
        Margin = new Thickness(0, 6, 0, 0),
    };
    private Action? pendingUndoAction;
    private DateTime undoShownUtc;
    private readonly DispatcherTimer undoTimer;

    // Non-Blocking BG Approval Queue card
    private readonly HudGlassCard bgApprovalBorder;
    private readonly CountdownRing bgApprovalRing = new()
    {
        Margin = new Thickness(0, 0, 10, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock bgApprovalBadge = new()
    {
        Foreground = Look.Warn,
        FontFamily = Look.Mono,
        FontSize = 10,
        FontWeight = FontWeights.Bold,
    };
    private readonly TextBlock bgApprovalQueueTag = new()
    {
        Foreground = Look.Soft,
        FontFamily = Look.Mono,
        FontSize = 9.5,
        Margin = new Thickness(8, 0, 0, 0),
        Visibility = Visibility.Collapsed,
    };
    private readonly TextBlock bgApprovalTitle = new()
    {
        Foreground = Look.Ink,
        FontFamily = Look.Font,
        FontSize = 13,
        FontWeight = FontWeights.SemiBold,
        TextTrimming = TextTrimming.CharacterEllipsis,
        MaxWidth = 420,
    };
    private readonly TextBlock bgApprovalReason = new()
    {
        Foreground = Look.Soft,
        FontFamily = Look.Font,
        FontSize = 11.5,
        TextWrapping = TextWrapping.Wrap,
        MaxWidth = 420,
        MaxHeight = 36,
        TextTrimming = TextTrimming.CharacterEllipsis,
        Margin = new Thickness(0, 2, 0, 0),
    };
    private readonly Button bgAllowBtn, bgDenyBtn;
    private readonly Queue<BgApprovalItem> bgApprovalQueue = new();
    private BgApprovalItem? activeBgApproval;

    // Timers & state
    private readonly DispatcherTimer animTimer;
    private readonly DispatcherTimer previewTimer;
    private readonly DispatcherTimer graceTimer;
    private readonly DispatcherTimer copyResetTimer;
    private nint hwnd;
    private bool clickable;
    private bool animationsEnabled = true;
    private string hudTheme = "stark";
    private string stopHotkeyLabel = "Ctrl+Alt+S";
    private HologramMode activeMode = HologramMode.Idle;
    private DateTime lastTickUtc = DateTime.UtcNow;
    private DateTime lastTopmostUtc = DateTime.MinValue;
    private DateTime confirmStartedUtc;
    private int currentTransparency = 55;
    private bool previewActive;
    private bool mainPillWanted;
    private bool wasSpeaking;
    private bool hadSubstantiveAnswer;
    private bool inGracePeriod;
    private bool canCopyAnswer;
    private bool confirmingNow;
    private int mainFadeGen;
    private int undoFadeGen;
    private int bgFadeGen;
    private string? explicitMissionLine;
    private int explicitBgCount;
    private (RECT Work, uint Dpi)? locked;
    private (RECT Work, uint Dpi)? last;

    public event Action<bool>? Answered;

    /// <summary>Updates the stop-hotkey string shown on the HUD telemetry tag (e.g. from Settings.StopHotkey).</summary>
    public void SetStopHotkey(string? hotkeyName)
    {
        if (!string.IsNullOrWhiteSpace(hotkeyName))
            stopHotkeyLabel = hotkeyName.Trim();
    }

    private bool HasAnyVisibleSurface =>
        mainPillWanted
        || undoToastBorder.Visibility == Visibility.Visible
        || bgApprovalBorder.Visibility == Visibility.Visible;

    private void SyncInteractivity()
    {
        bool wantClick = confirmingNow
            || activeBgApproval is not null
            || pendingUndoAction is not null
            || (canCopyAnswer && mainPillWanted);
        if (wantClick != clickable)
            Restyle(wantClick);
    }

    private void SyncAnimation(bool shouldRun)
    {
        bool needsRingTick = confirmingNow || activeBgApproval is not null || pendingUndoAction is not null;
        if (IsVisible && ((shouldRun && animationsEnabled) || needsRingTick))
        {
            lastTickUtc = DateTime.UtcNow;
            if (!animTimer.IsEnabled) animTimer.Start();
        }
        else
        {
            animTimer.Stop();
        }
    }

    private void OnAnimTick(object? sender, EventArgs e)
    {
        if (!IsVisible) { animTimer.Stop(); return; }
        var now = DateTime.UtcNow;
        var dt = Math.Clamp((now - lastTickUtc).TotalSeconds, 0.001, 0.1);
        lastTickUtc = now;

        // Periodically re-assert HWND_TOPMOST so borderless fullscreen / F11 windows cannot bury the HUD.
        if (hwnd != 0 && Opacity > 0.05 && (now - lastTopmostUtc).TotalMilliseconds >= 750)
        {
            lastTopmostUtc = now;
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        // Tick countdown rings and undo progress bar even if main orb animations are off
        if (confirmingNow && confirmRing.Visibility == Visibility.Visible)
        {
            var elapsed = (now - confirmStartedUtc).TotalSeconds;
            var rem = Math.Max(0, ConfirmVisualSeconds - elapsed);
            confirmRing.Update(rem / ConfirmVisualSeconds, (int)Math.Ceiling(rem), Color.FromRgb(0xFF, 0xB0, 0x20));
        }
        if (activeBgApproval is not null && bgApprovalBorder.Visibility == Visibility.Visible)
        {
            var elapsed = (now - activeBgApproval.CreatedUtc).TotalSeconds;
            var rem = Math.Max(0, ConfirmVisualSeconds - elapsed);
            bgApprovalRing.Update(rem / ConfirmVisualSeconds, (int)Math.Ceiling(rem), Color.FromRgb(0xFF, 0xB0, 0x20));
        }
        if (pendingUndoAction is not null && undoToastBorder.Visibility == Visibility.Visible)
        {
            var elapsed = (now - undoShownUtc).TotalSeconds;
            var frac = Math.Clamp(1.0 - elapsed / UndoToastSeconds, 0.0, 1.0);
            var barMax = Math.Max(120, undoToastBorder.ActualWidth - 36);
            undoProgressFill.Width = barMax * frac;
        }

        if (!animationsEnabled || !mainPillWanted) return;

        Span<double> bands = stackalloc double[AudioMeter.BandCount];
        double level = 0;
        if (activeMode == HologramMode.Speaking)
        {
            level = AudioMeter.Sample(true, bands);
            if (previewActive && level < 0.02)
            {
                var t = now.TimeOfDay.TotalSeconds;
                var env = Math.Max(0.18, 0.55 + 0.42 * Math.Sin(t * 7.4) * Math.Cos(t * 2.9));
                level = env;
                for (int i = 0; i < bands.Length; i++)
                    bands[i] = Math.Clamp(env * (0.45 + 0.55 * Math.Abs(Math.Sin(t * 6.2 + i * 0.55))), 0.08, 1.0);
            }
        }
        else if (activeMode == HologramMode.Listening)
        {
            level = AudioMeter.Sample(false, bands);
        }
        else if (activeMode == HologramMode.LiveVision)
        {
            Span<double> mic = stackalloc double[AudioMeter.BandCount];
            var v = AudioMeter.Sample(true, bands);
            var m = AudioMeter.Sample(false, mic);
            level = Math.Max(v, m);
            for (int i = 0; i < bands.Length; i++) bands[i] = Math.Max(bands[i], mic[i]);
        }

        orb.Tick(dt, level, bands);
        if (wave.Visibility == Visibility.Visible)
            wave.Tick(dt, level, bands);
    }

    public void ApplyAppearance(int transparency, bool animations, string theme = "stark")
    {
        currentTransparency = Math.Clamp(transparency, 0, 100);
        animationsEnabled = animations;
        hudTheme = string.IsNullOrWhiteSpace(theme) ? "stark" : theme;
        var panelBg = Look.FloatingPanelBrush(currentTransparency);
        pillBorder.Background = panelBg;
        undoToastBorder.Background = panelBg;
        bgApprovalBorder.Background = panelBg;
        var pal = HologramPalette.For(hudTheme, activeMode);
        pillBorder.SetReticleStyle(pal.Primary, 0.88, 14);
        undoToastBorder.SetReticleStyle(Color.FromRgb(0x2C, 0xE5, 0x9B), 0.80, 10);
        bgApprovalBorder.SetReticleStyle(Color.FromRgb(0xFF, 0xB0, 0x20), 0.88, 10);
        orb.SetState(activeMode, hudTheme, animationsEnabled);
        wave.SetState(activeMode, hudTheme, animationsEnabled);
        SyncAnimation(mainPillWanted);
    }

    public Overlay()
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; Topmost = true;
        ShowInTaskbar = false; ShowActivated = false; ResizeMode = ResizeMode.NoResize; SizeToContent = SizeToContent.Manual;
        Width = 10; Height = 10; Left = -32000; Top = -32000;
        Title = "J.A.R.V.I.S HUD";
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        if (Look.Styles() is { } s) Resources.MergedDictionaries.Add(s);

        animTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(25), // 40 FPS lockstep orb + wave + countdown rings
        };
        animTimer.Tick += OnAnimTick;

        previewTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.2) };
        previewTimer.Tick += (_, _) =>
        {
            previewTimer.Stop();
            previewActive = false;
            FadeOutMainPill();
        };

        graceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(PostTtsGraceSeconds) };
        graceTimer.Tick += (_, _) =>
        {
            graceTimer.Stop();
            inGracePeriod = false;
            wasSpeaking = false;
            hadSubstantiveAnswer = false;
            FadeOutMainPill();
        };

        undoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(UndoToastSeconds) };
        undoTimer.Tick += (_, _) =>
        {
            undoTimer.Stop();
            DismissUndoToast();
        };

        copyResetTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        copyResetTimer.Tick += (_, _) =>
        {
            copyResetTimer.Stop();
            copyBtn.Content = L.T("Copy", "Коп.");
            copyBtn.BorderBrush = Look.Line;
        };

        // Main confirmation buttons (Y / N cues)
        Button MakeConfirmBtn(string label, bool yes)
        {
            var b = new Button
            {
                Content = label,
                Padding = new Thickness(13, 5, 13, 5),
                Margin = new Thickness(6, 0, 0, 0),
                Focusable = false,
                BorderBrush = yes ? Look.Accent : Look.Line,
            };
            b.Click += (_, _) => Answered?.Invoke(yes);
            return b;
        }
        yesBtn = MakeConfirmBtn(L.T("Authorize [Y]", "Дозволити [Y]"), true);
        noBtn = MakeConfirmBtn(L.T("Abort [N]", "Скасувати [N]"), false);
        buttons.Children.Add(confirmRing);
        buttons.Children.Add(yesBtn);
        buttons.Children.Add(noBtn);

        riskPill.Child = riskPillText;
        bgBadge.Child = bgBadgeText;

        copyBtn.Content = L.T("Copy", "Коп.");
        copyBtn.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(text.Text)) return;
            try { Clipboard.SetText(text.Text); } catch { }
            copyBtn.Content = L.T("✓ Copied", "✓ Скопійовано");
            copyBtn.BorderBrush = Look.Good;
            copyResetTimer.Stop();
            copyResetTimer.Start();
        };

        var hdrRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        hdrRight.Children.Add(bgBadge);
        hdrRight.Children.Add(telemetryTag);
        hdrRight.Children.Add(copyBtn);

        var hdrLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        hdrLeft.Children.Add(badge);
        hdrLeft.Children.Add(riskPill);

        var hdr = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 2) };
        DockPanel.SetDock(hdrRight, Dock.Right);
        hdr.Children.Add(hdrRight);
        hdr.Children.Add(hdrLeft);

        missionRow.Children.Add(new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = Look.Accent,
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        missionRow.Children.Add(missionText);

        var centerStack = new StackPanel { MinWidth = 300, MaxWidth = 540, VerticalAlignment = VerticalAlignment.Center };
        centerStack.Children.Add(hdr);
        centerStack.Children.Add(subCaption);
        centerStack.Children.Add(text);
        centerStack.Children.Add(missionRow);
        centerStack.Children.Add(wave);

        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(orb);
        row.Children.Add(centerStack);
        row.Children.Add(buttons);

        pillGlow = Look.CyanGlow(28, 0.52);
        pillBorder = new HudGlassCard
        {
            Background = Look.FloatingPanelBrush(currentTransparency),
            BorderBrush = Look.SpecularBorder,
            BorderThickness = new Thickness(1.2),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(18, 13, 18, 13),
            Child = row,
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = 840,
            Effect = pillGlow,
            Visibility = Visibility.Collapsed,
        };
        pillBorder.MouseEnter += (_, _) => AnimateCopyButton(true);
        pillBorder.MouseLeave += (_, _) => AnimateCopyButton(false);

        // ---- 7-Second Clickable [↩ Undo] Toast Pill ----
        undoActionBtn = new Button
        {
            Content = L.T("↩ Undo", "↩ Скасувати"),
            Padding = new Thickness(11, 4, 11, 4),
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            BorderBrush = Look.Good,
            Focusable = false,
            Margin = new Thickness(0, 0, 6, 0),
        };
        undoActionBtn.Click += (_, _) =>
        {
            var act = pendingUndoAction;
            DismissUndoToast();
            try { act?.Invoke(); } catch (Exception ex) { Log("undo toast", ex); }
        };
        var undoDismissBtn = new Button
        {
            Content = "×",
            Padding = new Thickness(7, 2, 7, 3),
            FontSize = 12,
            BorderBrush = Look.Line,
            Focusable = false,
        };
        undoDismissBtn.Click += (_, _) => DismissUndoToast();

        var undoTopRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        undoTopRow.Children.Add(new TextBlock
        {
            Text = "↩",
            Foreground = Look.Good,
            FontSize = 13,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        undoTopRow.Children.Add(undoSummaryText);
        undoTopRow.Children.Add(undoActionBtn);
        undoTopRow.Children.Add(undoDismissBtn);

        var undoInner = new StackPanel();
        undoInner.Children.Add(undoTopRow);
        undoInner.Children.Add(undoProgressFill);

        undoToastBorder = new HudGlassCard
        {
            Background = Look.FloatingPanelBrush(currentTransparency),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xB8, 0x2C, 0xE5, 0x9B)),
            BorderThickness = new Thickness(1.1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 9, 12, 8),
            Margin = new Thickness(0, 0, 0, 8),
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = 680,
            Effect = new DropShadowEffect { Color = Color.FromRgb(0x2C, 0xE5, 0x9B), BlurRadius = 18, ShadowDepth = 0, Opacity = 0.36 },
            Child = undoInner,
            Visibility = Visibility.Collapsed,
        };
        undoToastBorder.SetReticleStyle(Color.FromRgb(0x2C, 0xE5, 0x9B), 0.80, 10);

        // ---- Non-Blocking BG Approval Queue Card ----
        bgAllowBtn = new Button
        {
            Content = L.T("Allow", "Дозволити"),
            Padding = new Thickness(12, 4, 12, 4),
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            BorderBrush = Look.Good,
            Focusable = false,
            Margin = new Thickness(0, 0, 6, 0),
        };
        bgAllowBtn.Click += (_, _) => ResolveActiveBackgroundApproval(true);

        bgDenyBtn = new Button
        {
            Content = L.T("Deny", "Відхилити"),
            Padding = new Thickness(11, 4, 11, 4),
            FontSize = 11.5,
            BorderBrush = Look.Line,
            Focusable = false,
        };
        bgDenyBtn.Click += (_, _) => ResolveActiveBackgroundApproval(false);

        var bgHdrRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 2) };
        bgHdrRow.Children.Add(bgApprovalBadge);
        bgHdrRow.Children.Add(bgApprovalQueueTag);

        var bgInfoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        bgInfoStack.Children.Add(bgHdrRow);
        bgInfoStack.Children.Add(bgApprovalTitle);
        bgInfoStack.Children.Add(bgApprovalReason);

        var bgBtnStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        bgBtnStack.Children.Add(bgAllowBtn);
        bgBtnStack.Children.Add(bgDenyBtn);

        var bgRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        bgRow.Children.Add(bgApprovalRing);
        bgRow.Children.Add(bgInfoStack);
        bgRow.Children.Add(bgBtnStack);

        bgApprovalBorder = new HudGlassCard
        {
            Background = Look.FloatingPanelBrush(currentTransparency),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xB0, 0x20)),
            BorderThickness = new Thickness(1.2),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 0, 0, 8),
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = 740,
            Effect = new DropShadowEffect { Color = Color.FromRgb(0xFF, 0xB0, 0x20), BlurRadius = 20, ShadowDepth = 0, Opacity = 0.42 },
            Child = bgRow,
            Visibility = Visibility.Collapsed,
        };
        bgApprovalBorder.SetReticleStyle(Color.FromRgb(0xFF, 0xB0, 0x20), 0.88, 10);

        // Stack all floating pills from the bottom up inside a root Grid with Background = null (P0 #8 Click-Wall Fix!)
        var pillStack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 24),
        };
        pillStack.Children.Add(bgApprovalBorder);
        pillStack.Children.Add(undoToastBorder);
        pillStack.Children.Add(pillBorder);

        Content = new Grid { Background = null, Children = { pillStack } };

        PreviewKeyDown += (_, ke) =>
        {
            if (confirmingNow)
            {
                if (ke.Key == Key.Y) { Answered?.Invoke(true); ke.Handled = true; }
                else if (ke.Key is Key.N or Key.Escape) { Answered?.Invoke(false); ke.Handled = true; }
            }
            else if (activeBgApproval is not null)
            {
                if (ke.Key == Key.Y) { ResolveActiveBackgroundApproval(true); ke.Handled = true; }
                else if (ke.Key is Key.N or Key.Escape) { ResolveActiveBackgroundApproval(false); ke.Handled = true; }
            }
        };

        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            Restyle(false);
            Look.Protect(this);
            HwndSource.FromHwnd(hwnd)?.AddHook(OnMessage);
        };
        Closed += (_, _) =>
        {
            animTimer.Stop();
            previewTimer.Stop();
            graceTimer.Stop();
            undoTimer.Stop();
            copyResetTimer.Stop();
        };
    }

    private void AnimateCopyButton(bool hovered)
    {
        if (!canCopyAnswer)
        {
            copyBtn.Visibility = Visibility.Collapsed;
            return;
        }
        copyBtn.Visibility = Visibility.Visible;
        var target = hovered ? 0.96 : 0.28;
        if (animationsEnabled)
        {
            copyBtn.BeginAnimation(OpacityProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(140)));
        }
        else
        {
            copyBtn.BeginAnimation(OpacityProperty, null);
            copyBtn.Opacity = target;
        }
    }

    private nint OnMessage(nint h, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WM_DPICHANGED) Dispatcher.BeginInvoke(() => { if (last is { } a) Place(a, true); });
        return 0;
    }

    private void Restyle(bool click)
    {
        clickable = click;
        if (hwnd == 0) return;
        var ex = (long)GetWindowLongPtr(hwnd, GWL_EXSTYLE) | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
        ex = click ? ex & ~WS_EX_TRANSPARENT : ex | WS_EX_TRANSPARENT;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, (nint)ex);
    }

    private static (RECT Work, uint Dpi) AreaFor(Engine? e)
    {
        var target = GetForegroundWindow();
        if (target == 0 || Pid(target) == Environment.ProcessId || Front.IsShell(target)) target = e?.LastApp ?? 0;
        nint mon;
        if (target != 0 && IsWindow(target)) mon = MonitorFromWindow(target, MONITOR_DEFAULTTONEAREST);
        else { GetCursorPos(out var p); mon = MonitorFromPoint(p, MONITOR_DEFAULTTONEAREST); }
        var info = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        var work = GetMonitorInfoW(mon, ref info) ? info.rcWork : new RECT { Right = 1280, Bottom = 800 };
        uint dpi = 96;
        try { if (GetDpiForMonitor(mon, MDT_EFFECTIVE_DPI, out var x, out _) == 0 && x > 0) dpi = x; } catch (Exception ex) { Log("dpi", ex); }
        return (work, dpi);
    }

    public void ReassertTopmost(Engine? e)
    {
        if (hwnd == 0 || !IsVisible) return;
        Place(AreaFor(e), force: false);
        lastTopmostUtc = DateTime.UtcNow;
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    private void Place((RECT Work, uint Dpi) area, bool force = false)
    {
        if (hwnd == 0) return;
        last = area;
        var w = area.Work;
        var height = (int)Math.Ceiling(StripDip * area.Dpi / 96.0);
        int x = w.Left, y = w.Bottom - height, width = w.Right - w.Left;
        var me = Rect(hwnd);
        if (!force && me.Left == x && me.Top == y && me.Right - me.Left == width && me.Bottom - me.Top == height)
        {
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            return;
        }
        SetWindowPos(hwnd, HWND_TOPMOST, x, y, width, height, SWP_NOACTIVATE);
    }

    private void EnsurePositionedForStandalone()
    {
        if (hwnd == 0) new WindowInteropHelper(this).EnsureHandle();
        Place(last ?? AreaFor(null));
        if (!IsVisible) Show();
    }

    public void RefreshLocale()
    {
        yesBtn.Content = L.T("Authorize [Y]", "Дозволити [Y]");
        noBtn.Content = L.T("Abort [N]", "Скасувати [N]");
        copyBtn.Content = L.T("Copy", "Коп.");
        undoActionBtn.Content = L.T("↩ Undo", "↩ Скасувати");
        bgAllowBtn.Content = L.T("Allow", "Дозволити");
        bgDenyBtn.Content = L.T("Deny", "Відхилити");
    }

    private void ApplyModeChrome(HologramMode mode, string label, string tagText, bool showWave)
    {
        activeMode = mode;
        var pal = HologramPalette.For(hudTheme, mode);
        var pBrush = new SolidColorBrush(pal.Primary);
        pBrush.Freeze();

        badge.Text = $"◉ {label}";
        badge.Foreground = pBrush;
        telemetryTag.Text = tagText;
        var rim = new SolidColorBrush(HologramPalette.Alpha(pal.Primary, 0.72));
        rim.Freeze();
        pillBorder.BorderBrush = rim;
        pillBorder.SetReticleStyle(pal.Primary, 0.90, 14);
        pillGlow.Color = pal.Glow;
        pillGlow.Opacity = mode is HologramMode.Speaking or HologramMode.LiveVision ? 0.65 : 0.48;
        wave.Visibility = showWave ? Visibility.Visible : Visibility.Collapsed;
        orb.SetState(mode, hudTheme, animationsEnabled);
        wave.SetState(mode, hudTheme, animationsEnabled);
    }

    private void ApplyConfirmRiskPill(string? questionText)
    {
        if (string.IsNullOrWhiteSpace(questionText))
        {
            riskPill.Visibility = Visibility.Collapsed;
            return;
        }
        var lower = questionText.ToLowerInvariant();
        bool high = lower.Contains("delete") || lower.Contains("remove") || lower.Contains("format")
            || lower.Contains("kill") || lower.Contains("shell") || lower.Contains("powershell")
            || lower.Contains("send") || lower.Contains("pay") || lower.Contains("buy")
            || lower.Contains("видал") || lower.Contains("надісл") || lower.Contains("оплат");
        riskPillText.Text = high
            ? L.T("⚠ HIGH RISK", "⚠ ВИСОКИЙ РИЗИК")
            : L.T("⚠ CONFIRM", "⚠ ПІДТВЕРДЖЕННЯ");
        riskPillText.Foreground = high ? Look.Alert : Look.Warn;
        riskPill.Background = new SolidColorBrush(high ? Color.FromArgb(0x3A, 0xFF, 0x4D, 0x6D) : Color.FromArgb(0x3A, 0xFF, 0xB0, 0x20));
        riskPill.BorderBrush = high ? Look.Alert : Look.Warn;
        riskPill.Visibility = Visibility.Visible;
    }

    private void RevealMainPill()
    {
        mainFadeGen++;
        mainPillWanted = true;
        bool wasHidden = !IsVisible || pillBorder.Visibility != Visibility.Visible;
        pillBorder.BeginAnimation(OpacityProperty, null);
        pillBorder.Visibility = Visibility.Visible;
        if (!IsVisible) Show();

        if (wasHidden && animationsEnabled)
        {
            pillBorder.Opacity = 0;
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            pillBorder.BeginAnimation(OpacityProperty, fade);
        }
        else
        {
            pillBorder.Opacity = 1;
        }

        SyncInteractivity();
        SyncAnimation(true);
    }

    private void FadeOutMainPill()
    {
        if (!mainPillWanted && pillBorder.Visibility != Visibility.Visible)
        {
            TryHideWindowIfEmpty();
            return;
        }
        mainPillWanted = false;
        confirmingNow = false;
        canCopyAnswer = false;
        copyBtn.Visibility = Visibility.Collapsed;
        riskPill.Visibility = Visibility.Collapsed;
        SyncInteractivity();

        int gen = ++mainFadeGen;
        if (animationsEnabled && IsVisible && pillBorder.Visibility == Visibility.Visible)
        {
            var fade = new DoubleAnimation(pillBorder.Opacity, 0, TimeSpan.FromMilliseconds(FadeOutMs))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
            };
            fade.Completed += (_, _) =>
            {
                if (gen != mainFadeGen) return;
                pillBorder.BeginAnimation(OpacityProperty, null);
                pillBorder.Visibility = Visibility.Collapsed;
                pillBorder.Opacity = 1;
                TryHideWindowIfEmpty();
            };
            pillBorder.BeginAnimation(OpacityProperty, fade);
        }
        else
        {
            pillBorder.BeginAnimation(OpacityProperty, null);
            pillBorder.Visibility = Visibility.Collapsed;
            pillBorder.Opacity = 1;
            TryHideWindowIfEmpty();
        }
    }

    private void TryHideWindowIfEmpty()
    {
        if (!HasAnyVisibleSurface)
        {
            SyncAnimation(false);
            if (IsVisible) Hide();
        }
        else
        {
            SyncInteractivity();
            SyncAnimation(mainPillWanted);
        }
    }

    /// <summary>Updates the 1-line inline mission progress indicator and background worker count badge (<c>BG: N</c>).</summary>
    public void UpdateMissionStatus(string? line, int bgCount)
    {
        explicitMissionLine = string.IsNullOrWhiteSpace(line) ? null : line.Trim();
        explicitBgCount = Math.Max(0, bgCount);
        ApplyMissionIndicators(explicitMissionLine, explicitBgCount);
    }

    private void ApplyMissionIndicators(string? line, int bgCount)
    {
        if (bgCount > 0)
        {
            bgBadgeText.Text = $"BG: {bgCount}";
            bgBadge.Visibility = Visibility.Visible;
        }
        else
        {
            bgBadge.Visibility = Visibility.Collapsed;
        }

        if (!string.IsNullOrWhiteSpace(line))
        {
            missionText.Text = line;
            missionRow.Visibility = Visibility.Visible;
        }
        else
        {
            missionRow.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>Displays a 7-second pill-only clickable <c>[↩ Undo]</c> toast that auto-fades cleanly.</summary>
    public void ShowUndoToast(string summary, Action onUndo)
    {
        if (string.IsNullOrWhiteSpace(summary) || onUndo is null) return;
        undoFadeGen++;
        pendingUndoAction = onUndo;
        undoShownUtc = DateTime.UtcNow;
        undoSummaryText.Text = summary.Trim();
        undoProgressFill.Width = 240;

        undoToastBorder.BeginAnimation(OpacityProperty, null);
        undoToastBorder.Visibility = Visibility.Visible;
        EnsurePositionedForStandalone();

        if (animationsEnabled)
        {
            undoToastBorder.Opacity = 0;
            undoToastBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
        }
        else
        {
            undoToastBorder.Opacity = 1;
        }

        undoTimer.Stop();
        undoTimer.Start();
        SyncInteractivity();
        SyncAnimation(mainPillWanted);
    }

    private void DismissUndoToast()
    {
        undoTimer.Stop();
        pendingUndoAction = null;
        SyncInteractivity();
        int gen = ++undoFadeGen;
        if (animationsEnabled && IsVisible && undoToastBorder.Visibility == Visibility.Visible)
        {
            var fade = new DoubleAnimation(undoToastBorder.Opacity, 0, TimeSpan.FromMilliseconds(FadeOutMs))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
            };
            fade.Completed += (_, _) =>
            {
                if (gen != undoFadeGen) return;
                undoToastBorder.BeginAnimation(OpacityProperty, null);
                undoToastBorder.Visibility = Visibility.Collapsed;
                undoToastBorder.Opacity = 1;
                TryHideWindowIfEmpty();
            };
            undoToastBorder.BeginAnimation(OpacityProperty, fade);
        }
        else
        {
            undoToastBorder.BeginAnimation(OpacityProperty, null);
            undoToastBorder.Visibility = Visibility.Collapsed;
            undoToastBorder.Opacity = 1;
            TryHideWindowIfEmpty();
        }
    }

    /// <summary>
    /// Enqueues a non-blocking approval prompt from a background worker so the user can approve or deny
    /// in 1 click without interrupting their active application.
    /// </summary>
    public void ShowBackgroundApproval(int missionId, string title, string reason, Action<bool> onReply)
    {
        var item = new BgApprovalItem(
            missionId,
            string.IsNullOrWhiteSpace(title) ? $"Mission #{missionId}" : title.Trim(),
            (reason ?? "").Trim(),
            onReply,
            DateTime.UtcNow);

        if (activeBgApproval is null)
        {
            PresentBackgroundApproval(item);
        }
        else
        {
            // Avoid duplicate entries for the same mission
            if (activeBgApproval.MissionId != missionId && !bgApprovalQueue.Any(x => x.MissionId == missionId))
                bgApprovalQueue.Enqueue(item);
            UpdateBgQueueTag();
        }
    }

    /// <summary>Dismisses a pending background approval (e.g. if its mission was cancelled externally).</summary>
    public void DismissBackgroundApproval(int missionId)
    {
        if (activeBgApproval is { MissionId: var id } && id == missionId)
        {
            AdvanceBackgroundApprovalQueue();
            return;
        }
        if (bgApprovalQueue.Count > 0)
        {
            var remaining = bgApprovalQueue.Where(x => x.MissionId != missionId).ToList();
            bgApprovalQueue.Clear();
            foreach (var r in remaining) bgApprovalQueue.Enqueue(r);
            UpdateBgQueueTag();
        }
    }

    private void PresentBackgroundApproval(BgApprovalItem item)
    {
        bgFadeGen++;
        activeBgApproval = item;
        bgApprovalBadge.Text = L.T($"⚠ BG #{item.MissionId} · APPROVAL NEEDED", $"⚠ ФОН #{item.MissionId} · ПІДТВЕРДЖЕННЯ");
        bgApprovalTitle.Text = item.Title;
        bgApprovalReason.Text = item.Reason;
        bgApprovalReason.Visibility = string.IsNullOrWhiteSpace(item.Reason) ? Visibility.Collapsed : Visibility.Visible;
        bgApprovalRing.Update(1.0, (int)ConfirmVisualSeconds, Color.FromRgb(0xFF, 0xB0, 0x20));
        UpdateBgQueueTag();

        bgApprovalBorder.BeginAnimation(OpacityProperty, null);
        bgApprovalBorder.Visibility = Visibility.Visible;
        EnsurePositionedForStandalone();

        if (animationsEnabled)
        {
            bgApprovalBorder.Opacity = 0;
            bgApprovalBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
        }
        else
        {
            bgApprovalBorder.Opacity = 1;
        }

        SyncInteractivity();
        SyncAnimation(mainPillWanted);
    }

    private void UpdateBgQueueTag()
    {
        if (bgApprovalQueue.Count > 0)
        {
            bgApprovalQueueTag.Text = L.T($"+{bgApprovalQueue.Count} queued", $"+{bgApprovalQueue.Count} у черзі");
            bgApprovalQueueTag.Visibility = Visibility.Visible;
        }
        else
        {
            bgApprovalQueueTag.Visibility = Visibility.Collapsed;
        }
    }

    private void ResolveActiveBackgroundApproval(bool approved)
    {
        var cur = activeBgApproval;
        if (cur is null) return;
        AdvanceBackgroundApprovalQueue();
        try { cur.OnReply(approved); } catch (Exception ex) { Log("bg approval reply", ex); }
    }

    private void AdvanceBackgroundApprovalQueue()
    {
        if (bgApprovalQueue.Count > 0)
        {
            PresentBackgroundApproval(bgApprovalQueue.Dequeue());
            return;
        }
        activeBgApproval = null;
        SyncInteractivity();
        int gen = ++bgFadeGen;
        if (animationsEnabled && IsVisible && bgApprovalBorder.Visibility == Visibility.Visible)
        {
            var fade = new DoubleAnimation(bgApprovalBorder.Opacity, 0, TimeSpan.FromMilliseconds(FadeOutMs))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
            };
            fade.Completed += (_, _) =>
            {
                if (gen != bgFadeGen) return;
                bgApprovalBorder.BeginAnimation(OpacityProperty, null);
                bgApprovalBorder.Visibility = Visibility.Collapsed;
                bgApprovalBorder.Opacity = 1;
                TryHideWindowIfEmpty();
            };
            bgApprovalBorder.BeginAnimation(OpacityProperty, fade);
        }
        else
        {
            bgApprovalBorder.BeginAnimation(OpacityProperty, null);
            bgApprovalBorder.Visibility = Visibility.Collapsed;
            bgApprovalBorder.Opacity = 1;
            TryHideWindowIfEmpty();
        }
    }

    public void ShowPreview(string message, string theme, bool animations)
    {
        hudTheme = theme;
        animationsEnabled = animations;
        previewActive = true;
        graceTimer.Stop();
        inGracePeriod = false;
        previewTimer.Stop();
        previewTimer.Start();

        confirmingNow = false;
        canCopyAnswer = false;
        copyBtn.Visibility = Visibility.Collapsed;
        riskPill.Visibility = Visibility.Collapsed;
        subCaption.Visibility = Visibility.Collapsed;
        buttons.Visibility = Visibility.Collapsed;
        text.Text = message;
        ApplyModeChrome(
            HologramMode.Speaking,
            L.T("SPEAKING // VOCAL SYNTH", "ГОВОРЮ // СИНТЕЗ МОВЛЕННЯ"),
            L.T("PREVIEW · AUDIO SYNC", "ПОПЕРЕДНІЙ ПЕРЕГЛЯД"),
            showWave: true);

        if (hwnd == 0) new WindowInteropHelper(this).EnsureHandle();
        GetCursorPos(out var p);
        var mon = MonitorFromPoint(p, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        var work = GetMonitorInfoW(mon, ref info) ? info.rcWork : new RECT { Right = 1280, Bottom = 800 };
        uint dpi = 96;
        try { if (GetDpiForMonitor(mon, MDT_EFFECTIVE_DPI, out var dx, out _) == 0 && dx > 0) dpi = dx; } catch { }
        Place((work, dpi));
        RevealMainPill();
    }

    public void ShowLive(LiveStreamHost live, Engine e)
    {
        previewTimer.Stop();
        previewActive = false;
        graceTimer.Stop();
        inGracePeriod = false;
        if (!live.Active && !live.Connecting) { Show(e); return; }

        confirmingNow = false;
        canCopyAnswer = false;
        copyBtn.Visibility = Visibility.Collapsed;
        riskPill.Visibility = Visibility.Collapsed;
        var uCap = live.UserCaption;
        var mCap = live.ModelCaption;
        if (!string.IsNullOrWhiteSpace(uCap))
        {
            subCaption.Text = $"{L.T("YOU", "ВИ")}: {uCap}";
            subCaption.Visibility = Visibility.Visible;
        }
        else
        {
            subCaption.Visibility = Visibility.Collapsed;
        }
        text.Text = !string.IsNullOrWhiteSpace(mCap) ? mCap : live.StatusText;
        buttons.Visibility = Visibility.Collapsed;

        ApplyModeChrome(
            HologramMode.LiveVision,
            L.T("VISION // LIVE AV", "VISION // LIVE AV"),
            live.VideoActive ? L.T($"1 FPS VIDEO · {stopHotkeyLabel}", $"1 FPS ВІДЕО · {stopHotkeyLabel}") : L.T($"LIVE AUDIO · {stopHotkeyLabel}", $"LIVE АУДІО · {stopHotkeyLabel}"),
            showWave: true);

        if (hwnd == 0) new WindowInteropHelper(this).EnsureHandle();
        Place(AreaFor(e));
        RevealMainPill();
    }

    public void Show(Engine e)
    {
        // Keep mission badge synchronized with live Engine missions unless explicitly overridden.
        int bgCount = explicitBgCount > 0 ? explicitBgCount : e.BackgroundActiveCount;
        string? missionLine = explicitMissionLine;
        if (missionLine is null && (e.Running || bgCount > 0))
        {
            var activeMissions = e.Missions.SnapshotActive();
            var primary = activeMissions.FirstOrDefault(m => m.Lane == MissionLane.Foreground) ?? activeMissions.FirstOrDefault();
            if (primary is not null)
            {
                var done = primary.Checklist.Count(s => s.State == MissionStepState.Done);
                var prog = primary.Checklist.Count > 0 ? $"[{done}/{primary.Checklist.Count}] " : "";
                missionLine = $"{prog}{primary.Title} — {primary.StatusLine}";
            }
        }
        ApplyMissionIndicators(missionLine, bgCount);

        // If the dedicated non-blocking BG approval card already owns this pending approval,
        // avoid stacking a duplicate confirmation card on the main pill.
        if (e.ActiveBackgroundApproval is { } bgPa
            && activeBgApproval is { MissionId: var shownBgId }
            && bgPa.MissionId == shownBgId
            && !e.Running && !e.Speaking && !e.Listening)
        {
            FadeOutMainPill();
            return;
        }

        if (!e.Visible && !e.Speaking)
        {
            if (previewActive) return;

            // 2.5 s post-TTS reading grace before smoothly fading out finished text answers
            if ((wasSpeaking || hadSubstantiveAnswer) && !inGracePeriod && mainPillWanted && !string.IsNullOrWhiteSpace(text.Text))
            {
                inGracePeriod = true;
                wasSpeaking = false;
                confirmingNow = false;
                buttons.Visibility = Visibility.Collapsed;
                riskPill.Visibility = Visibility.Collapsed;
                canCopyAnswer = true;
                copyBtn.Visibility = Visibility.Visible;
                copyBtn.Opacity = 0.28;
                ApplyModeChrome(
                    HologramMode.Idle,
                    L.T("J.A.R.V.I.S // RESPONSE", "J.A.R.V.I.S // ВІДПОВІДЬ"),
                    L.T("HOVER TO COPY", "НАВЕДІТЬ ЩОБ КОПІЮВАТИ"),
                    showWave: false);
                SyncInteractivity();
                graceTimer.Stop();
                graceTimer.Start();
                if (!e.Running) locked = null;
                return;
            }
            if (inGracePeriod) return;

            FadeOutMainPill();
            if (!e.Running) locked = null;
            return;
        }

        previewTimer.Stop();
        previewActive = false;
        graceTimer.Stop();
        inGracePeriod = false;
        subCaption.Visibility = Visibility.Collapsed;

        var asking = e.Question is not null && !e.Listening;
        HologramMode mode;
        string label, tagText;
        bool showWave;

        if (e.Speaking)
        {
            mode = HologramMode.Speaking;
            label = L.T("SPEAKING // VOCAL SYNTH", "ГОВОРЮ // СИНТЕЗ МОВЛЕННЯ");
            tagText = $"AUDIO SYNC · {stopHotkeyLabel}";
            showWave = true;
            wasSpeaking = true;
            hadSubstantiveAnswer = !string.IsNullOrWhiteSpace(e.Status);
        }
        else if (asking)
        {
            mode = HologramMode.Confirm;
            label = L.T("AUTHORIZATION REQUIRED", "ПОТРІБНЕ ПІДТВЕРДЖЕННЯ");
            tagText = L.T("PRESS Y / N", "НАТИСНІТЬ Y / N");
            showWave = false;
            wasSpeaking = false;
            hadSubstantiveAnswer = false;
        }
        else if (e.Listening)
        {
            mode = HologramMode.Listening;
            label = L.T("LISTENING // MIC ACTIVE", "СЛУХАЮ // МІКРОФОН АКТИВНИЙ");
            tagText = $"MIC LIVE · {stopHotkeyLabel}";
            showWave = true;
            wasSpeaking = false;
            hadSubstantiveAnswer = false;
        }
        else if (e.Phase == Phase.Thinking)
        {
            mode = HologramMode.Thinking;
            label = L.T("THINKING // NEURAL CORE", "АНАЛІЗ // НЕЙРОЯДРО");
            tagText = $"COMPUTING · {stopHotkeyLabel}";
            showWave = true;
            hadSubstantiveAnswer = false;
        }
        else if (e.Phase == Phase.Acting)
        {
            mode = HologramMode.Acting;
            label = L.T("EXECUTING // AUTONOMOUS", "ВИКОНАННЯ // АВТОНОМНО");
            tagText = $"ACTIVE · {stopHotkeyLabel} / Esc";
            showWave = true;
            hadSubstantiveAnswer = false;
        }
        else
        {
            mode = HologramMode.Idle;
            label = "J.A.R.V.I.S // STANDBY";
            tagText = "SYSTEM NOMINAL";
            showWave = false;
            hadSubstantiveAnswer = !string.IsNullOrWhiteSpace(e.Status);
        }

        if (asking && !confirmingNow)
        {
            confirmStartedUtc = DateTime.UtcNow;
            confirmRing.Update(1.0, (int)ConfirmVisualSeconds, Color.FromRgb(0xFF, 0xB0, 0x20));
        }
        confirmingNow = asking;
        confirmRing.Visibility = asking ? Visibility.Visible : Visibility.Collapsed;
        if (asking) ApplyConfirmRiskPill(e.Question);
        else riskPill.Visibility = Visibility.Collapsed;

        canCopyAnswer = !asking && !e.Listening && e.Phase is not (Phase.Thinking or Phase.Acting) && !string.IsNullOrWhiteSpace(e.Status);
        copyBtn.Visibility = canCopyAnswer ? Visibility.Visible : Visibility.Collapsed;
        if (canCopyAnswer && !pillBorder.IsMouseOver) copyBtn.Opacity = 0.25;

        ApplyModeChrome(mode, label, tagText, showWave);
        text.Text = e.Status;
        buttons.Visibility = asking ? Visibility.Visible : Visibility.Collapsed;

        if (hwnd == 0) new WindowInteropHelper(this).EnsureHandle();
        (RECT, uint) area;
        if (e.Running && locked is { } l) area = l;
        else
        {
            area = AreaFor(e);
            locked = e.Running ? area : null;
        }
        Place(area);
        RevealMainPill();
    }
}
