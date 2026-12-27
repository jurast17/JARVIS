using System.Runtime.InteropServices;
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
/// Samples system telemetry on a background timer (disk free space every 30s; CPU/RAM/Battery at 1 Hz off UI thread),
/// updates pooled rows in-place with zero visual-tree teardown per second, preserves negative multi-monitor coordinates,
/// and supports live EN/UA locale switching.
/// </summary>
internal sealed class WidgetOverlay : Window
{
    private const long DiskSampleIntervalMs = 30_000;

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
        public ulong ToUInt64() => ((ulong)dwHighDateTime << 32) | dwLowDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS sps);

    private sealed class MissionRow
    {
        public required DockPanel Root { get; init; }
        public required TextBlock Label { get; init; }
        public required Button PauseBtn { get; init; }
        public int MissionId { get; set; }
    }

    private sealed class TimerRow
    {
        public required DockPanel Root { get; init; }
        public required TextBlock Label { get; init; }
        public required TextBlock Badge { get; init; }
    }

    private sealed class PinRow
    {
        public required DockPanel Root { get; init; }
        public required TextBlock KeyText { get; init; }
        public required TextBlock ValText { get; init; }
        public string CurrentKey { get; set; } = "";
    }

    private sealed class AlertRow
    {
        public required StackPanel Root { get; init; }
        public required TextBlock Header { get; init; }
        public required TextBlock Body { get; init; }
    }

    private readonly Main main;
    private readonly HudGlassCard shell;
    private readonly Button closeBtn;
    private readonly TextBlock pulseText = new() { FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock telemetryText = new() { FontFamily = Look.Mono, FontSize = 9.5, Foreground = Look.Accent, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap };

    private readonly StackPanel missionsSection = new();
    private readonly TextBlock missionsHeader;
    private readonly StackPanel missionsList = new();
    private readonly List<MissionRow> missionRows = new();

    private readonly StackPanel timersSection = new();
    private readonly TextBlock timersHeader;
    private readonly StackPanel timersList = new();
    private readonly List<TimerRow> timerRows = new();

    private readonly StackPanel pinsSection = new();
    private readonly TextBlock pinsHeader;
    private readonly StackPanel pinsList = new();
    private readonly List<PinRow> pinRows = new();

    private readonly StackPanel alertsSection = new();
    private readonly TextBlock alertsHeader;
    private readonly Button readBtn;
    private readonly Button clrBtn;
    private readonly StackPanel alertsList = new();
    private readonly List<AlertRow> alertRows = new();

    private readonly DispatcherTimer tick;
    private readonly System.Threading.Timer telemetryTimer;
    private readonly object cpuGate = new();
    private ulong prevIdle, prevKernel, prevUser;
    private double lastCpuPct;
    private long lastDiskSampleTick = long.MinValue;
    private double cachedDiskFreeGb, cachedDiskTotalGb;
    private string cachedDrive = "C:";
    private int telemetryBusy;
    private volatile bool disposed;
    private volatile string latestTelemetryBar = "";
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
        if (Look.Styles() is { } styles) Resources.MergedDictionaries.Add(styles);

        var s = main.Settings;
        RestorePosition(s.WidgetX, s.WidgetY);

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8), Cursor = Cursors.SizeAll };
        closeBtn = new Button { Content = "×", Padding = new Thickness(6, 0, 6, 1), FontSize = 12, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Focusable = false };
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

        missionsHeader = SectionLabel("");
        missionsSection.Children.Add(missionsHeader);
        missionsSection.Children.Add(missionsList);
        missionsSection.Margin = new Thickness(0, 8, 0, 0);

        timersHeader = SectionLabel("");
        timersSection.Children.Add(timersHeader);
        timersSection.Children.Add(timersList);
        timersSection.Margin = new Thickness(0, 8, 0, 0);

        pinsHeader = SectionLabel("");
        pinsSection.Children.Add(pinsHeader);
        pinsSection.Children.Add(pinsList);
        pinsSection.Margin = new Thickness(0, 8, 0, 0);

        var alertHdr = new DockPanel();
        var alertBtns = new StackPanel { Orientation = Orientation.Horizontal };
        readBtn = new Button { Padding = new Thickness(6, 1, 6, 1), FontSize = 9, Margin = new Thickness(0, 0, 4, 0), Focusable = false };
        readBtn.Click += (_, _) => main.Engine.ReadLatestNotifications();
        clrBtn = new Button { Padding = new Thickness(6, 1, 6, 1), FontSize = 9, Focusable = false };
        clrBtn.Click += (_, _) => main.Engine.ClearNotifications();
        alertBtns.Children.Add(readBtn);
        alertBtns.Children.Add(clrBtn);
        DockPanel.SetDock(alertBtns, Dock.Right);
        alertHdr.Children.Add(alertBtns);
        alertsHeader = SectionLabel("");
        alertHdr.Children.Add(alertsHeader);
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
        RefreshLocale();
        SourceInitialized += (_, _) => Look.Protect(this);

        telemetryTimer = new System.Threading.Timer(_ => SampleTelemetryBackground(), null, Timeout.Infinite, Timeout.Infinite);
        tick = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => RefreshData(), Dispatcher);

        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                RefreshData();
                tick.Start();
                if (!disposed) telemetryTimer.Change(0, 1000);
            }
            else
            {
                tick.Stop();
                if (!disposed) telemetryTimer.Change(Timeout.Infinite, Timeout.Infinite);
            }
        };
        Closed += (_, _) =>
        {
            disposed = true;
            tick.Stop();
            telemetryTimer.Dispose();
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
        var accent = HudChrome.AccentColorForTheme(hudTheme);
        var accentBrush = HologramPalette.FrozenBrush(accent);
        shell.Background = Look.FloatingPanelBrush(transparency);
        shell.BorderBrush = Look.CardBorderBrush(transparency);
        shell.SetReticleStyle(accent, 0.72, 10);
        telemetryText.Foreground = accentBrush;
        missionsHeader.Foreground = accentBrush;
        timersHeader.Foreground = accentBrush;
        pinsHeader.Foreground = accentBrush;
        alertsHeader.Foreground = accentBrush;
    }

    /// <summary>Restores saved widget position (nullable convenience overload).</summary>
    public void RestorePosition(double? left, double? top) =>
        RestorePosition(left ?? double.NaN, top ?? double.NaN);

    /// <summary>
    /// Restores saved widget position using <see cref="double.IsNaN"/> as the unset sentinel.
    /// Accurately preserves negative secondary-monitor coordinates.
    /// </summary>
    public void RestorePosition(double left, double top)
    {
        WindowStartupLocation = WindowStartupLocation.Manual;
        bool unset = double.IsNaN(left) || double.IsNaN(top)
                     || !double.IsFinite(left) || !double.IsFinite(top)
                     || (left == -1.0 && top == -1.0); // backwards-compat for legacy settings.json sentinel
        if (unset)
        {
            var work = DpiSpace.GetWorkAreaDipAtPoint(0, 0);
            Left = Math.Max(work.Left + 16, work.Right - Width - 28);
            Top = work.Top + 28;
            return;
        }

        var validated = ValidateMultiMonitorPosition(left, top, Width, 140);
        Left = validated.X;
        Top = validated.Y;
    }

    public void RefreshLocale()
    {
        missionsHeader.Text = L.T("ACTIVE MISSIONS", "АКТИВНІ МІСІЇ");
        timersHeader.Text = L.T("TIMERS & SCHEDULE", "ТАЙМЕРИ ТА РОЗКЛАД");
        pinsHeader.Text = L.T("PINNED", "ЗАКРІПЛЕНІ");
        alertsHeader.Text = L.T("LIVE ALERTS", "СПОВІЩЕННЯ");
        readBtn.Content = L.T("Read", "Читати");
        clrBtn.Content = L.T("Clear", "Очист.");
        closeBtn.ToolTip = L.T("Hide HUD widget", "Сховати віджет HUD");
        RefreshData();
    }

    public void RefreshData()
    {
        var e = main.Engine;
        if (e is null) return;

        var coreState = e.BrainReady ? L.T("ONLINE", "ОНЛАЙН") : L.T("OFFLINE", "ОФЛАЙН");
        var watchState = e.Watching ? L.T(" · WATCH ON", " · СПОСТ.") : "";
        SetTextIfChanged(pulseText, $"{coreState} · MCP: {e.ConnectedConnectorCount}{watchState}");
        var nextPulseBrush = e.BrainReady ? Look.Good : Look.Warn;
        if (!ReferenceEquals(pulseText.Foreground, nextPulseBrush)) pulseText.Foreground = nextPulseBrush;

        if (main.Settings.WidgetShowTelemetry)
        {
            if (telemetryText.Visibility != Visibility.Visible) telemetryText.Visibility = Visibility.Visible;
            var bar = latestTelemetryBar;
            if (!string.IsNullOrEmpty(bar))
                SetTextIfChanged(telemetryText, bar);
        }
        else if (telemetryText.Visibility != Visibility.Collapsed)
        {
            telemetryText.Visibility = Visibility.Collapsed;
        }

        // Active Missions (updated in-place only when version changes)
        if (lastMissionVer != e.Missions.Version)
        {
            lastMissionVer = e.Missions.Version;
            var activeMissions = e.Missions.SnapshotActive();
            missionsSection.Visibility = activeMissions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            for (int i = 0; i < activeMissions.Count; i++)
            {
                var m = activeMissions[i];
                var row = GetOrCreateMissionRow(i, e);
                row.MissionId = m.Id;
                row.Root.Visibility = Visibility.Visible;

                var pauseIcon = m.State == MissionState.Paused ? "▶" : "⏸";
                if (!Equals(row.PauseBtn.Content, pauseIcon)) row.PauseBtn.Content = pauseIcon;

                var laneTag = m.Lane == MissionLane.Foreground ? "FG" : "BG";
                var doneSteps = m.Checklist.Count(st => st.State == MissionStepState.Done);
                var prog = m.Checklist.Count > 0 ? $" {doneSteps}/{m.Checklist.Count}" : "";
                SetTextIfChanged(row.Label, $"[{laneTag}{prog}] {Native.Prefix(m.Title, 26)}");
                var fg = m.State == MissionState.Paused ? Look.Warn : (m.Lane == MissionLane.Foreground ? Look.Accent : Look.Good);
                if (!ReferenceEquals(row.Label.Foreground, fg)) row.Label.Foreground = fg;
            }
            for (int i = activeMissions.Count; i < missionRows.Count; i++)
                missionRows[i].Root.Visibility = Visibility.Collapsed;
        }

        // Active Timers & Upcoming Schedules (updated in-place — zero visual rebuild at 1 Hz!)
        var sched = e.ScheduledItems().Where(i => i.Enabled).Take(3).ToList();
        timersSection.Visibility = sched.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var nowUtc = DateTimeOffset.UtcNow;
        var nowWord = L.T("NOW", "ЗАРАЗ");
        for (int i = 0; i < sched.Count; i++)
        {
            var it = sched[i];
            var rem = it.NextRunUtc - nowUtc;
            var remStr = rem.TotalSeconds <= 0
                ? nowWord
                : rem.TotalHours >= 1
                    ? $"{(int)rem.TotalHours}h {rem.Minutes:00}m"
                    : $"{(int)rem.TotalMinutes:00}:{rem.Seconds:00}";
            var row = GetOrCreateTimerRow(i);
            row.Root.Visibility = Visibility.Visible;
            SetTextIfChanged(row.Badge, remStr);
            SetTextIfChanged(row.Label, Native.Prefix(it.Label, 28));
        }
        for (int i = sched.Count; i < timerRows.Count; i++)
            timerRows[i].Root.Visibility = Visibility.Collapsed;

        // Custom Pinned Metrics (updated in-place — zero visual rebuild at 1 Hz!)
        var pins = e.PinnedWidgets();
        pinsSection.Visibility = pins.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < pins.Count; i++)
        {
            var (k, v) = pins[i];
            var row = GetOrCreatePinRow(i, e);
            row.CurrentKey = k;
            row.Root.Visibility = Visibility.Visible;
            SetTextIfChanged(row.KeyText, Native.Prefix(k, 18));
            SetTextIfChanged(row.ValText, Native.Prefix(v, 22));
        }
        for (int i = pins.Count; i < pinRows.Count; i++)
            pinRows[i].Root.Visibility = Visibility.Collapsed;

        // Recent Live Notifications (updated in-place only when version changes)
        if (lastNotifVer != e.NotificationsVersion)
        {
            lastNotifVer = e.NotificationsVersion;
            var notifs = e.RecentNotifications(3);
            alertsSection.Visibility = notifs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            for (int i = 0; i < notifs.Count; i++)
            {
                var n = notifs[i];
                var row = GetOrCreateAlertRow(i);
                row.Root.Visibility = Visibility.Visible;
                SetTextIfChanged(row.Header, $"{n.AppName} · {Native.Prefix(n.Title, 30)}");
                var hdrBrush = n.IsMessagingApp ? Look.Accent : Look.Soft;
                if (!ReferenceEquals(row.Header.Foreground, hdrBrush)) row.Header.Foreground = hdrBrush;

                if (!string.IsNullOrWhiteSpace(n.Body))
                {
                    row.Body.Visibility = Visibility.Visible;
                    SetTextIfChanged(row.Body, Native.Prefix(n.Body, 64));
                }
                else
                {
                    row.Body.Visibility = Visibility.Collapsed;
                }
            }
            for (int i = notifs.Count; i < alertRows.Count; i++)
                alertRows[i].Root.Visibility = Visibility.Collapsed;
        }
    }

    private void SampleTelemetryBackground()
    {
        if (disposed || !main.Settings.WidgetShowTelemetry) return;
        if (Interlocked.Exchange(ref telemetryBusy, 1) != 0) return;

        try
        {
            var nowMs = Environment.TickCount64;
            SystemSnapshot snap;
            if (lastDiskSampleTick == long.MinValue || nowMs - lastDiskSampleTick >= DiskSampleIntervalMs)
            {
                // Full snapshot including disk free space only once every 30 seconds (strictly off UI thread)
                snap = SystemDiagnosticsBridge.TakeSnapshot();
                cachedDiskFreeGb = snap.DiskFreeGb;
                cachedDiskTotalGb = snap.DiskTotalGb;
                cachedDrive = snap.SystemDrive;
                lastDiskSampleTick = nowMs;
                SeedCpuCounters();
            }
            else
            {
                // Lightweight 1 Hz CPU + RAM + Battery sample on background thread (zero disk I/O)
                snap = TakeLightweightSnapshot();
            }

            var formatted = SystemTelemetryRules.FormatCompactHudBar(snap);
            if (!string.Equals(latestTelemetryBar, formatted, StringComparison.Ordinal))
            {
                latestTelemetryBar = formatted;
                if (!disposed)
                {
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                    {
                        if (!disposed && main.Settings.WidgetShowTelemetry)
                            SetTextIfChanged(telemetryText, formatted);
                    });
                }
            }
        }
        catch { }
        finally
        {
            Volatile.Write(ref telemetryBusy, 0);
        }
    }

    private void SeedCpuCounters()
    {
        if (!GetSystemTimes(out var idleFt, out var kernelFt, out var userFt)) return;
        lock (cpuGate)
        {
            prevIdle = idleFt.ToUInt64();
            prevKernel = kernelFt.ToUInt64();
            prevUser = userFt.ToUInt64();
        }
    }

    private SystemSnapshot TakeLightweightSnapshot()
    {
        var cpu = SampleCpuPercentFast();

        double ramTotal = 0, ramUsed = 0, ramPct = 0;
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref mem) && mem.ullTotalPhys > 0)
        {
            const double gb = 1024.0 * 1024.0 * 1024.0;
            ramTotal = mem.ullTotalPhys / gb;
            ramUsed = (mem.ullTotalPhys - mem.ullAvailPhys) / gb;
            ramPct = mem.dwMemoryLoad;
        }

        int? batPct = null;
        bool? ac = null;
        if (GetSystemPowerStatus(out var sps))
        {
            if (sps.ACLineStatus is 0 or 1) ac = sps.ACLineStatus == 1;
            if (sps.BatteryFlag != 128 && sps.BatteryLifePercent <= 100) batPct = sps.BatteryLifePercent;
        }

        return new SystemSnapshot(
            cpu,
            ramUsed,
            ramTotal,
            ramPct,
            batPct,
            ac,
            cachedDiskFreeGb,
            cachedDiskTotalGb,
            cachedDrive,
            DateTimeOffset.UtcNow);
    }

    private double SampleCpuPercentFast()
    {
        if (!GetSystemTimes(out var idleFt, out var kernelFt, out var userFt)) return lastCpuPct;
        ulong idle = idleFt.ToUInt64();
        ulong kernel = kernelFt.ToUInt64();
        ulong user = userFt.ToUInt64();
        lock (cpuGate)
        {
            if (prevKernel == 0 && prevUser == 0)
            {
                prevIdle = idle; prevKernel = kernel; prevUser = user;
                return lastCpuPct;
            }
            var dIdle = idle - prevIdle;
            var dTotal = (kernel - prevKernel) + (user - prevUser);
            prevIdle = idle; prevKernel = kernel; prevUser = user;
            if (dTotal > 0)
                lastCpuPct = Math.Clamp((double)(dTotal - Math.Min(dIdle, dTotal)) * 100.0 / dTotal, 0, 100);
            return lastCpuPct;
        }
    }

    private MissionRow GetOrCreateMissionRow(int index, Engine engine)
    {
        while (missionRows.Count <= index)
        {
            var root = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var btns = new StackPanel { Orientation = Orientation.Horizontal };
            var pauseBtn = new Button
            {
                Padding = new Thickness(5, 0, 5, 1),
                FontSize = 9,
                Margin = new Thickness(4, 0, 2, 0),
                Focusable = false,
            };
            var cancelBtn = new Button
            {
                Content = "×",
                Padding = new Thickness(5, 0, 5, 1),
                FontSize = 9,
                BorderBrush = Look.Line,
                Focusable = false,
            };
            btns.Children.Add(pauseBtn);
            btns.Children.Add(cancelBtn);
            DockPanel.SetDock(btns, Dock.Right);
            root.Children.Add(btns);

            var label = new TextBlock
            {
                FontFamily = Look.Mono,
                FontSize = 10,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            root.Children.Add(label);

            var row = new MissionRow { Root = root, Label = label, PauseBtn = pauseBtn };
            pauseBtn.Click += (_, _) => engine.TogglePauseMission(row.MissionId);
            cancelBtn.Click += (_, _) => engine.CancelMission(row.MissionId);

            missionRows.Add(row);
            missionsList.Children.Add(root);
        }
        return missionRows[index];
    }

    private TimerRow GetOrCreateTimerRow(int index)
    {
        while (timerRows.Count <= index)
        {
            var root = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
            var badge = new TextBlock
            {
                FontFamily = Look.Mono,
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = Look.Accent,
                Margin = new Thickness(6, 0, 0, 0),
            };
            DockPanel.SetDock(badge, Dock.Right);
            root.Children.Add(badge);

            var label = new TextBlock
            {
                Foreground = Look.Ink,
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            root.Children.Add(label);

            var row = new TimerRow { Root = root, Label = label, Badge = badge };
            timerRows.Add(row);
            timersList.Children.Add(root);
        }
        return timerRows[index];
    }

    private PinRow GetOrCreatePinRow(int index, Engine engine)
    {
        while (pinRows.Count <= index)
        {
            var root = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
            var unpin = new Button
            {
                Content = "×",
                Padding = new Thickness(4, 0, 4, 0),
                FontSize = 9,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Margin = new Thickness(4, 0, 0, 0),
                Focusable = false,
            };
            DockPanel.SetDock(unpin, Dock.Right);
            root.Children.Add(unpin);

            var val = new TextBlock
            {
                FontFamily = Look.Mono,
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = Look.Good,
                Margin = new Thickness(6, 0, 0, 0),
            };
            DockPanel.SetDock(val, Dock.Right);
            root.Children.Add(val);

            var key = new TextBlock { Foreground = Look.Soft, FontSize = 11 };
            root.Children.Add(key);

            var row = new PinRow { Root = root, KeyText = key, ValText = val };
            unpin.Click += (_, _) => { if (!string.IsNullOrEmpty(row.CurrentKey)) engine.UnpinWidget(row.CurrentKey); };

            pinRows.Add(row);
            pinsList.Children.Add(root);
        }
        return pinRows[index];
    }

    private AlertRow GetOrCreateAlertRow(int index)
    {
        while (alertRows.Count <= index)
        {
            var root = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
            var hdr = new TextBlock
            {
                FontFamily = Look.Mono,
                FontSize = 10,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var body = new TextBlock
            {
                Foreground = Look.Ink,
                FontSize = 10,
                TextWrapping = TextWrapping.Wrap,
            };
            root.Children.Add(hdr);
            root.Children.Add(body);

            var row = new AlertRow { Root = root, Header = hdr, Body = body };
            alertRows.Add(row);
            alertsList.Children.Add(root);
        }
        return alertRows[index];
    }

    private static void SetTextIfChanged(TextBlock tb, string next)
    {
        if (!string.Equals(tb.Text, next, StringComparison.Ordinal))
            tb.Text = next;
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
                if (overlapX >= 80 && overlapY >= 40)
                    return new Point(left, top);
            }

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
            Math.Clamp(left, vLeft, Math.Max(vLeft, vRight - 120)),
            Math.Clamp(top, vTop, Math.Max(vTop, vBottom - 80)));
    }
}
