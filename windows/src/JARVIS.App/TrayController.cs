using static JARVIS.App.Native;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace JARVIS.App;

/// <summary>Arc-Reactor notification tray icon for JARVIS with full v4.0 quick actions and live EN↔UA localization.</summary>
internal sealed class Tray : IDisposable
{
    private readonly Forms.NotifyIcon icon;
    private readonly Drawing.Icon idleIcon, listeningIcon;
    private readonly Forms.ToolStripMenuItem hint, stopAnyHint, problem;
    private readonly Forms.ToolStripMenuItem listenItem, liveItem, muteOthersItem, stopItem, watchItem;
    private readonly Forms.ToolStripMenuItem snipItem, radialItem, spatialItem, translateItem, subtitlesItem, meetingItem, browserItem, seatPipItem, undoItem;
    private readonly Forms.ToolStripMenuItem widgetItem, typeItem, settingsItem, logsItem, quitItem;
    private readonly Forms.ToolStripMenuItem update = new("") { Visible = false };
    private readonly Forms.ToolStripSeparator updateGap = new() { Visible = false };
    private Action? onUpdate;

    // Cached state so RefreshLocale() immediately re-renders every single menu item on live EN↔UA switch.
    private string lastTalkName = "right Ctrl";
    private string? lastTypeCombo, lastMuteCombo, lastStopCombo, lastSnipCombo, lastRadialCombo, lastSpatialCombo, lastTrouble;
    private bool lastToggleMode = true, lastListening, lastStandby, lastWatching, lastManualMuteOthers, lastLiveActive;
    private bool lastSubtitlesActive, lastMeetingActive, lastBrowserVisible, lastSpatialOpen;
    private bool lastMultiSeatEnabled, lastSeatConnected, lastSeatPipVisible;

    /// <summary>Optional v4.0 quick-action callbacks (settable directly or passed to constructor).</summary>
    public Action? OnSnip { get; set; }
    public Action? OnRadial { get; set; }
    public Action? OnToggleSpatial { get; set; }
    public Action? OnTranslate { get; set; }
    public Action? OnToggleSubtitles { get; set; }
    public Action? OnToggleMeeting { get; set; }
    public Action? OnToggleBrowser { get; set; }
    public Action? OnToggleSeatPip { get; set; }
    public Action? OnUndoLast { get; set; }

    public Tray(
        Action type,
        Action toggleListen,
        Action toggleLive,
        Action toggleMuteOthers,
        Action stopResponse,
        Action stopWatch,
        Action toggleWidget,
        Action settings,
        Action logs,
        Action quit,
        Action? snip = null,
        Action? radial = null,
        Action? translate = null,
        Action? toggleSubtitles = null,
        Action? toggleMeeting = null,
        Action? toggleBrowser = null,
        Action? undoLast = null)
    {
        OnSnip = snip;
        OnRadial = radial;
        OnTranslate = translate;
        OnToggleSubtitles = toggleSubtitles;
        OnToggleMeeting = toggleMeeting;
        OnToggleBrowser = toggleBrowser;
        OnUndoLast = undoLast;

        var menu = new Forms.ContextMenuStrip();
        hint = new Forms.ToolStripMenuItem("") { Enabled = false };
        stopAnyHint = new Forms.ToolStripMenuItem("") { Enabled = false };
        problem = new Forms.ToolStripMenuItem("") { Enabled = false, Visible = false };
        update.Click += (_, _) => onUpdate?.Invoke();

        menu.Items.Add(update);
        menu.Items.Add(updateGap);
        menu.Items.Add(hint);
        menu.Items.Add(stopAnyHint);
        menu.Items.Add(problem);
        menu.Items.Add(new Forms.ToolStripSeparator());

        listenItem = new Forms.ToolStripMenuItem("", null, (_, _) => toggleListen());
        menu.Items.Add(listenItem);
        liveItem = new Forms.ToolStripMenuItem("", null, (_, _) => toggleLive());
        menu.Items.Add(liveItem);
        muteOthersItem = new Forms.ToolStripMenuItem("", null, (_, _) => toggleMuteOthers());
        menu.Items.Add(muteOthersItem);
        stopItem = new Forms.ToolStripMenuItem("", null, (_, _) => stopResponse());
        menu.Items.Add(stopItem);
        watchItem = new Forms.ToolStripMenuItem("", null, (_, _) => stopWatch()) { Visible = false };
        menu.Items.Add(watchItem);
        menu.Items.Add(new Forms.ToolStripSeparator());

        // v3.0 / v4.0 Quick Actions
        snipItem = new Forms.ToolStripMenuItem("", null, (_, _) => OnSnip?.Invoke());
        menu.Items.Add(snipItem);
        radialItem = new Forms.ToolStripMenuItem("", null, (_, _) => OnRadial?.Invoke());
        menu.Items.Add(radialItem);
        spatialItem = new Forms.ToolStripMenuItem("", null, (_, _) => OnToggleSpatial?.Invoke());
        menu.Items.Add(spatialItem);
        translateItem = new Forms.ToolStripMenuItem("", null, (_, _) => OnTranslate?.Invoke());
        menu.Items.Add(translateItem);
        subtitlesItem = new Forms.ToolStripMenuItem("", null, (_, _) => OnToggleSubtitles?.Invoke());
        menu.Items.Add(subtitlesItem);
        meetingItem = new Forms.ToolStripMenuItem("", null, (_, _) => OnToggleMeeting?.Invoke());
        menu.Items.Add(meetingItem);
        browserItem = new Forms.ToolStripMenuItem("", null, (_, _) => OnToggleBrowser?.Invoke());
        menu.Items.Add(browserItem);
        seatPipItem = new Forms.ToolStripMenuItem("", null, (_, _) => OnToggleSeatPip?.Invoke()) { Visible = false };
        menu.Items.Add(seatPipItem);
        undoItem = new Forms.ToolStripMenuItem("", null, (_, _) => OnUndoLast?.Invoke());
        menu.Items.Add(undoItem);
        menu.Items.Add(new Forms.ToolStripSeparator());

        widgetItem = new Forms.ToolStripMenuItem("", null, (_, _) => toggleWidget());
        menu.Items.Add(widgetItem);
        typeItem = new Forms.ToolStripMenuItem("", null, (_, _) => type());
        menu.Items.Add(typeItem);
        settingsItem = new Forms.ToolStripMenuItem("", null, (_, _) => settings());
        menu.Items.Add(settingsItem);
        logsItem = new Forms.ToolStripMenuItem("", null, (_, _) => logs());
        menu.Items.Add(logsItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        quitItem = new Forms.ToolStripMenuItem("", null, (_, _) => quit());
        menu.Items.Add(quitItem);

        idleIcon = DrawReactor(Drawing.Color.FromArgb(0x00, 0xE5, 0xFF));
        listeningIcon = DrawReactor(Drawing.Color.FromArgb(0xFF, 0x4D, 0x6D));
        icon = new Forms.NotifyIcon { Text = "JARVIS", Icon = idleIcon, ContextMenuStrip = menu, Visible = true };
        icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) settings(); };

        RefreshLocale();
    }

    public void SetText(
        string talkName,
        string? typeCombo,
        string? muteCombo,
        string? stopCombo,
        string? trouble,
        bool toggleMode = true,
        bool listening = false,
        bool standby = false,
        bool watching = false,
        bool manualMuteOthers = false,
        bool liveActive = false,
        string? snipCombo = null,
        string? radialCombo = null,
        bool subtitlesActive = false,
        bool meetingActive = false,
        bool browserVisible = false,
        string? spatialCombo = null,
        bool spatialOpen = false,
        bool multiSeatEnabled = false,
        bool seatConnected = false,
        bool seatPipVisible = false)
    {
        lastTalkName = talkName;
        lastTypeCombo = typeCombo;
        lastMuteCombo = muteCombo;
        lastStopCombo = stopCombo;
        lastTrouble = trouble;
        lastToggleMode = toggleMode;
        lastListening = listening;
        lastStandby = standby;
        lastWatching = watching;
        lastManualMuteOthers = manualMuteOthers;
        lastLiveActive = liveActive;
        lastSnipCombo = snipCombo;
        lastRadialCombo = radialCombo;
        lastSpatialCombo = spatialCombo;
        lastSubtitlesActive = subtitlesActive;
        lastMeetingActive = meetingActive;
        lastBrowserVisible = browserVisible;
        lastSpatialOpen = spatialOpen;
        lastMultiSeatEnabled = multiSeatEnabled;
        lastSeatConnected = seatConnected;
        lastSeatPipVisible = seatPipVisible;
        RefreshLocale();
    }

    /// <summary>Updates EVERY tray menu item and tooltip immediately when switching EN ↔ UA or state changes.</summary>
    public void RefreshLocale()
    {
        hint.Text = lastLiveActive
            ? L.T("Gemini Live Stream active", "Gemini Live Stream активний")
            : lastToggleMode
                ? (lastListening
                    ? L.T($"Listening — press {lastTalkName} for standby", $"Слухаю — {lastTalkName} для очікування")
                    : lastStandby
                        ? L.T($"Standby — say \"Hey Jarvis\" or press {lastTalkName}", $"Очікування — «Привіт Джарвіс» або {lastTalkName}")
                        : L.T($"Press {lastTalkName} to start listening", $"Натисніть {lastTalkName}, щоб говорити"))
                : L.T($"Hold {lastTalkName} and speak", $"Утримуйте {lastTalkName} і говоріть");

        stopAnyHint.Text = L.T("Any click or key stops active task", "Будь-який клік або клавіша зупиняє задачу");

        listenItem.Text = lastListening
            ? L.T("Stop listening (standby)", "Пауза (очікування)")
            : lastStandby
                ? L.T("Wake microphone", "Активувати мікрофон")
                : L.T("Start listening", "Слухати");
        listenItem.Visible = lastToggleMode && !lastLiveActive;

        liveItem.Text = lastLiveActive
            ? L.T("Stop Vision Live", "Зупинити Vision Live")
            : L.T("Start Vision Live", "Запустити Vision Live");

        var muteLabel = lastManualMuteOthers
            ? L.T("Unmute other apps", "Повернути звук іншим")
            : L.T("Mute other apps (keep JARVIS)", "Приглушити інші (JARVIS чутно)");
        muteOthersItem.Text = lastMuteCombo is null ? muteLabel : $"{muteLabel} ({lastMuteCombo})";

        var stopLabel = L.T("Stop / silence JARVIS", "Зупинити / замовкнути JARVIS");
        stopItem.Text = lastStopCombo is null ? stopLabel : $"{stopLabel} ({lastStopCombo})";

        watchItem.Text = L.T("Stop watching", "Зупинити спостереження");
        watchItem.Visible = lastWatching;

        // v3.0 / v4.0 quick actions
        var snipLabel = L.T("Snip & Ask", "Виділити й запитати");
        snipItem.Text = lastSnipCombo is null ? snipLabel : $"{snipLabel} ({lastSnipCombo})";
        snipItem.Visible = OnSnip is not null;

        var radialLabel = L.T("Radial Command Wheel", "Радіальне меню команд");
        radialItem.Text = lastRadialCombo is null ? radialLabel : $"{radialLabel} ({lastRadialCombo})";
        radialItem.Visible = OnRadial is not null;

        var spatialLabel = lastSpatialOpen
            ? L.T("Hide Spatial Lab", "Сховати просторовий HUD")
            : L.T("Spatial Lab", "Просторовий HUD");
        spatialItem.Text = lastSpatialCombo is null ? spatialLabel : $"{spatialLabel} ({lastSpatialCombo})";
        spatialItem.Visible = OnToggleSpatial is not null;

        translateItem.Text = L.T("Translate Screen", "Перекласти екран");
        translateItem.Visible = OnTranslate is not null;

        subtitlesItem.Text = lastSubtitlesActive
            ? L.T("Hide Live Subtitles", "Сховати живі субтитри")
            : L.T("Show Live Subtitles", "Показати живі субтитри");
        subtitlesItem.Visible = OnToggleSubtitles is not null;

        meetingItem.Text = lastMeetingActive
            ? L.T("Stop Meeting Notes", "Зупинити нотатки зустрічі")
            : L.T("Start Meeting Notes", "Почати нотатки зустрічі");
        meetingItem.Visible = OnToggleMeeting is not null;

        browserItem.Text = lastBrowserVisible
            ? L.T("Hide Autonomous Browser", "Сховати фоновий браузер")
            : L.T("Show Autonomous Browser", "Показати фоновий браузер");
        browserItem.Visible = OnToggleBrowser is not null;

        seatPipItem.Text = lastSeatConnected
            ? (lastSeatPipVisible ? L.T("Hide Seat 1 PiP", "Сховати PiP Seat 1") : L.T("Show Seat 1 PiP", "Показати PiP Seat 1"))
            : L.T("Start Seat 1", "Запустити Seat 1");
        seatPipItem.Visible = lastMultiSeatEnabled && OnToggleSeatPip is not null;

        undoItem.Text = L.T("Undo Last JARVIS Action", "Скасувати останню дію JARVIS");
        undoItem.Visible = OnUndoLast is not null;

        widgetItem.Text = L.T("Toggle HUD status widget", "Показати/сховати HUD-віджет");

        var typeLabel = L.T("Directive console", "Консоль команд");
        typeItem.Text = lastTypeCombo is null ? typeLabel : $"{typeLabel} ({lastTypeCombo})";

        settingsItem.Text = L.T("Open Settings", "Відкрити налаштування");
        logsItem.Text = L.T("Diagnostics log", "Журнал діагностики");
        quitItem.Text = L.T("Quit JARVIS", "Вийти з JARVIS");

        problem.Text = lastTrouble is null ? "" : Clip(lastTrouble, 90);
        problem.Visible = lastTrouble is not null;

        icon.Icon = lastListening ? listeningIcon : idleIcon;
        icon.Text = lastTrouble is null
            ? (lastWatching ? "JARVIS (watching)" : lastListening ? "JARVIS (listening)" : lastStandby ? "JARVIS (standby)" : "JARVIS")
            : "JARVIS · attention";
    }

    public void ShowUpdate(string? text, Action click)
    {
        onUpdate = click;
        update.Text = text ?? "";
        update.Visible = updateGap.Visible = text is not null;
    }

    private static string Clip(string s, int n) => s.Length <= n ? s : s[..(n - 3)] + "...";

    /// <summary>Draws a crisp glowing 8-coil Stark Arc-Reactor tray icon.</summary>
    private static Drawing.Icon DrawReactor(Drawing.Color coreColor)
    {
        using var bmp = new Drawing.Bitmap(32, 32);
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.HighQuality;
            g.PixelOffsetMode = Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            g.Clear(Drawing.Color.Transparent);
            using var bg = new Drawing.SolidBrush(Drawing.Color.FromArgb(0x06, 0x0B, 0x14));
            g.FillEllipse(bg, 1, 1, 30, 30);
            using var bezel = new Drawing.Pen(Drawing.Color.FromArgb(0x1A, 0x3E, 0x5C), 1.2f);
            g.DrawEllipse(bezel, 1.5f, 1.5f, 29f, 29f);
            using var outer = new Drawing.Pen(coreColor, 2.2f);
            g.DrawEllipse(outer, 4.3f, 4.3f, 23.4f, 23.4f);
            using var segPen = new Drawing.Pen(Drawing.Color.FromArgb(225, coreColor), 1.6f);
            for (int i = 0; i < 8; i++)
            {
                var ang = i * Math.PI / 4.0;
                g.DrawLine(
                    segPen,
                    16f + (float)(Math.Cos(ang) * 7.2),
                    16f + (float)(Math.Sin(ang) * 7.2),
                    16f + (float)(Math.Cos(ang) * 11.4),
                    16f + (float)(Math.Sin(ang) * 11.4));
            }
            using var inner = new Drawing.Pen(Drawing.Color.FromArgb(230, 0xB8, 0xFA, 0xFF), 1.2f);
            g.DrawEllipse(inner, 9.1f, 9.1f, 13.8f, 13.8f);
            using var core = new Drawing.SolidBrush(Drawing.Color.FromArgb(245, 252, 255));
            g.FillEllipse(core, 12.5f, 12.5f, 7f, 7f);
        }
        var handle = bmp.GetHicon();
        try
        {
            using var borrowed = Drawing.Icon.FromHandle(handle);
            return (Drawing.Icon)borrowed.Clone();
        }
        finally { DestroyIcon(handle); }
    }

    public void Dispose()
    {
        try
        {
            icon.Visible = false;
            icon.Dispose();
            idleIcon.Dispose();
            listeningIcon.Dispose();
        }
        catch (Exception e) { Log("tray", e); }
    }
}
