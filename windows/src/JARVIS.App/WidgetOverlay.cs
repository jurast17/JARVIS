using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Draggable Liquid-Glass desktop HUD status widget (capture-excluded via WDA_EXCLUDEFROMCAPTURE).
/// Shows live countdown timers, pinned custom metrics, active watch/core pulse, and recent desktop alerts.
/// Updates at 1 Hz only while visible (~0% CPU when hidden).
/// </summary>
internal sealed class WidgetOverlay : Window
{
    private readonly Main main;
    private readonly HudGlassCard shell;
    private readonly TextBlock pulseText = new() { FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock telemetryText = new() { FontFamily = Look.Mono, FontSize = 9.5, Foreground = Look.Accent, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel timersSection = new();
    private readonly StackPanel timersList = new();
    private readonly StackPanel missionsSection = new();
    private readonly StackPanel missionsList = new();
    private readonly StackPanel pinsSection = new();
    private readonly StackPanel pinsList = new();
    private readonly StackPanel alertsSection = new();
    private readonly StackPanel alertsList = new();
    private readonly DispatcherTimer tick;
    private int lastNotifVer = -1, lastMissionVer = -1;

    public WidgetOverlay(Main main)
    {
        this.main = main;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Width = 286;
        SizeToContent = SizeToContent.Height;
        Title = "JARVIS HUD Widget";
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        var s = main.Settings;
        if (s.WidgetX >= 0 && s.WidgetY >= 0)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = Math.Clamp(s.WidgetX, 0, Math.Max(0, SystemParameters.VirtualScreenWidth - 120));
            Top = Math.Clamp(s.WidgetY, 0, Math.Max(0, SystemParameters.VirtualScreenHeight - 80));
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = Math.Max(16, SystemParameters.PrimaryScreenWidth - Width - 28);
            Top = 28;
        }

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8), Cursor = Cursors.SizeAll };
        var closeBtn = new Button { Content = "×", Padding = new Thickness(6, 0, 6, 1), FontSize = 12, Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        closeBtn.Click += (_, _) => main.SetHudWidgetVisible(false);
        DockPanel.SetDock(closeBtn, Dock.Right);
        header.Children.Add(closeBtn);
        var hLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        hLeft.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = Look.Accent, Margin = new Thickness(0, 0, 7, 0) });
        hLeft.Children.Add(new TextBlock { Text = "J.A.R.V.I.S // HUD", FontFamily = Look.Mono, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Look.Accent });
        header.Children.Add(hLeft);
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
                main.Settings.WidgetX = Left;
                main.Settings.WidgetY = Top;
                main.Settings.Save();
            }
        };

        missionsSection.Children.Add(SectionLabel(L.T("ACTIVE MISSIONS", "АКТИВНІ МІСІЇ")));
        missionsSection.Children.Add(missionsList);
        missionsSection.Margin = new Thickness(0, 8, 0, 0);

        timersSection.Children.Add(SectionLabel(L.T("TIMERS & SCHEDULE", "ТАЙМЕРИ ТА РОЗКЛАД")));
        timersSection.Children.Add(timersList);
        timersSection.Margin = new Thickness(0, 8, 0, 0);

        pinsSection.Children.Add(SectionLabel(L.T("PINNED", "ЗАКРІПЛЕНІ")));
        pinsSection.Children.Add(pinsList);
        pinsSection.Margin = new Thickness(0, 8, 0, 0);

        var alertHdr = new DockPanel();
        var alertBtns = new StackPanel { Orientation = Orientation.Horizontal };
        var readBtn = new Button { Content = L.T("Read", "Читати"), Padding = new Thickness(6, 1, 6, 1), FontSize = 9, Margin = new Thickness(0, 0, 4, 0) };
        readBtn.Click += (_, _) => main.Engine.ReadLatestNotifications();
        var clrBtn = new Button { Content = L.T("Clear", "Очист."), Padding = new Thickness(6, 1, 6, 1), FontSize = 9 };
        clrBtn.Click += (_, _) => main.Engine.ClearNotifications();
        alertBtns.Children.Add(readBtn);
        alertBtns.Children.Add(clrBtn);
        DockPanel.SetDock(alertBtns, Dock.Right);
        alertHdr.Children.Add(alertBtns);
        alertHdr.Children.Add(SectionLabel(L.T("LIVE ALERTS", "СПОВІЩЕННЯ")));
        alertsSection.Children.Add(alertHdr);
        alertsSection.Children.Add(alertsList);
        alertsSection.Margin = new Thickness(0, 8, 0, 0);

        var body = new StackPanel();
        body.Children.Add(header);
        body.Children.Add(pulseText);
        body.Children.Add(telemetryText);
        body.Children.Add(missionsSection);
        body.Children.Add(timersSection);
        body.Children.Add(pinsSection);
        body.Children.Add(alertsSection);

        shell = new HudGlassCard
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 11),
            Margin = new Thickness(10),
            Effect = Look.CyanGlow(16, 0.35),
            Child = body,
        };
        Content = shell;
        ApplyAppearance(s.UiTransparency, s.HudTheme);
        SourceInitialized += (_, _) => Look.Protect(this);

        tick = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => RefreshData(), Dispatcher);
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { RefreshData(); tick.Start(); }
            else tick.Stop();
        };
    }

    private static TextBlock SectionLabel(string text) => new()
    {
        Text = text,
        FontFamily = Look.Mono,
        FontSize = 9,
        FontWeight = FontWeights.Bold,
        Foreground = Look.Accent,
        Margin = new Thickness(0, 0, 0, 4),
    };

    public void ApplyAppearance(int transparency, string hudTheme = "stark")
    {
        shell.Background = Look.FloatingPanelBrush(transparency);
        shell.BorderBrush = Look.CardBorderBrush(transparency);
        shell.SetReticleStyle(HudChrome.AccentColorForTheme(hudTheme), 0.72, 10);
    }

    public void RefreshData()
    {
        var e = main.Engine;
        if (e is null) return;

        var coreState = e.BrainReady ? L.T("ONLINE", "ОНЛАЙН") : L.T("OFFLINE", "ОФЛАЙН");
        var watchState = e.Watching ? " · WATCH ON" : "";
        pulseText.Text = $"{coreState} · MCP: {e.ConnectedConnectorCount}{watchState}";
        pulseText.Foreground = e.BrainReady ? Look.Good : Look.Warn;

        if (main.Settings.WidgetShowTelemetry)
        {
            telemetryText.Visibility = Visibility.Visible;
            telemetryText.Text = SystemTelemetryRules.FormatCompactHudBar(SystemDiagnosticsBridge.TakeSnapshot());
        }
        else
        {
            telemetryText.Visibility = Visibility.Collapsed;
        }

        // Active Missions (Foreground + Parallel Background Workers)
        if (lastMissionVer != e.Missions.Version)
        {
            lastMissionVer = e.Missions.Version;
            var activeMissions = e.Missions.SnapshotActive();
            missionsSection.Visibility = activeMissions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            missionsList.Children.Clear();
            foreach (var m in activeMissions)
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                var btns = new StackPanel { Orientation = Orientation.Horizontal };
                var idCopy = m.Id;
                var pauseBtn = new Button
                {
                    Content = m.State == MissionState.Paused ? "▶" : "⏸",
                    Padding = new Thickness(5, 0, 5, 1),
                    FontSize = 9,
                    Margin = new Thickness(4, 0, 2, 0),
                };
                pauseBtn.Click += (_, _) => e.TogglePauseMission(idCopy);
                var cancelBtn = new Button
                {
                    Content = "×",
                    Padding = new Thickness(5, 0, 5, 1),
                    FontSize = 9,
                    BorderBrush = Look.Line,
                };
                cancelBtn.Click += (_, _) => e.CancelMission(idCopy);
                btns.Children.Add(pauseBtn);
                btns.Children.Add(cancelBtn);
                DockPanel.SetDock(btns, Dock.Right);
                row.Children.Add(btns);

                var laneTag = m.Lane == MissionLane.Foreground ? "FG" : "BG";
                var doneSteps = m.Checklist.Count(s => s.State == MissionStepState.Done);
                var prog = m.Checklist.Count > 0 ? $" {doneSteps}/{m.Checklist.Count}" : "";
                var lbl = new TextBlock
                {
                    Text = $"[{laneTag}{prog}] {Native.Prefix(m.Title, 26)}",
                    FontFamily = Look.Mono,
                    FontSize = 10,
                    Foreground = m.State == MissionState.Paused ? Look.Warn : (m.Lane == MissionLane.Foreground ? Look.Accent : Look.Good),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                row.Children.Add(lbl);
                missionsList.Children.Add(row);
            }
        }

        // Active Timers & Upcoming Schedules
        var sched = e.ScheduledItems().Where(i => i.Enabled).Take(3).ToList();
        timersSection.Visibility = sched.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        timersList.Children.Clear();
        var nowUtc = DateTimeOffset.UtcNow;
        foreach (var it in sched)
        {
            var rem = it.NextRunUtc - nowUtc;
            var remStr = rem.TotalSeconds <= 0
                ? "NOW"
                : rem.TotalHours >= 1
                    ? $"{(int)rem.TotalHours}h {rem.Minutes:00}m"
                    : $"{(int)rem.TotalMinutes:00}:{rem.Seconds:00}";
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
            var badge = new TextBlock { Text = remStr, FontFamily = Look.Mono, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Look.Accent, Margin = new Thickness(6, 0, 0, 0) };
            DockPanel.SetDock(badge, Dock.Right);
            row.Children.Add(badge);
            row.Children.Add(new TextBlock { Text = Native.Prefix(it.Label, 28), Foreground = Look.Ink, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis });
            timersList.Children.Add(row);
        }

        // Custom Pinned Metrics
        var pins = e.PinnedWidgets();
        pinsSection.Visibility = pins.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        pinsList.Children.Clear();
        foreach (var (k, v) in pins)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
            var unpin = new Button { Content = "×", Padding = new Thickness(4, 0, 4, 0), FontSize = 9, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Margin = new Thickness(4, 0, 0, 0) };
            var keyCopy = k;
            unpin.Click += (_, _) => e.UnpinWidget(keyCopy);
            DockPanel.SetDock(unpin, Dock.Right);
            row.Children.Add(unpin);
            var val = new TextBlock { Text = Native.Prefix(v, 22), FontFamily = Look.Mono, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Look.Good, Margin = new Thickness(6, 0, 0, 0) };
            DockPanel.SetDock(val, Dock.Right);
            row.Children.Add(val);
            row.Children.Add(new TextBlock { Text = Native.Prefix(k, 18), Foreground = Look.Soft, FontSize = 11 });
            pinsList.Children.Add(row);
        }

        // Recent Live Notifications (rebuilt only when version changes)
        if (lastNotifVer != e.NotificationsVersion)
        {
            lastNotifVer = e.NotificationsVersion;
            var notifs = e.RecentNotifications(3);
            alertsSection.Visibility = notifs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            alertsList.Children.Clear();
            foreach (var n in notifs)
            {
                var line = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
                line.Children.Add(new TextBlock
                {
                    Text = $"{n.AppName} · {Native.Prefix(n.Title, 30)}",
                    FontFamily = Look.Mono,
                    FontSize = 10,
                    Foreground = n.IsMessagingApp ? Look.Accent : Look.Soft,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                if (!string.IsNullOrWhiteSpace(n.Body))
                {
                    line.Children.Add(new TextBlock
                    {
                        Text = Native.Prefix(n.Body, 64),
                        Foreground = Look.Ink,
                        FontSize = 10,
                        TextWrapping = TextWrapping.Wrap,
                    });
                }
                alertsList.Children.Add(line);
            }
        }
    }
}
