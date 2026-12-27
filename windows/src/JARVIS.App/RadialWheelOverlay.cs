using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>Live ON/OFF toggle telemetry shown as status dots on the Stark Radial Command Wheel.</summary>
internal sealed record RadialLiveState(
    bool SubtitlesActive = false,
    bool MeetingActive = false,
    bool MicLive = false,
    bool MuteOthersActive = false,
    bool BrowserVisible = false,
    bool WorkflowRecording = false,
    string? ActiveWindowTitle = null);

/// <summary>
/// Cursor-centered 8-slice Stark Arc-Reactor Radial Command Wheel.
/// 4 fixed cardinal muscle-memory core slices (N: Snip &amp; Ask, E: Translate, S: Voice/Ask, W: Undo Last)
/// + 4 app-adaptive diagonal slices dynamically chosen from the active foreground app profile.
/// Supports click, 1-8 hotkeys, and smooth hold-and-flick release; obeys HudTheme, UiTransparency, and live EN/UA locale.
/// </summary>
internal sealed class RadialWheelOverlay : Window
{
    private const double SizeDip = 368;
    private const double Center = SizeDip * 0.5;
    private const double InnerR = 52;
    private const double OuterR = 160;
    private const int SliceCount = 8;

    private enum ContextCategory
    {
        Desktop,
        Coding,
        Browser,
        Creative,
        Meeting,
        Game,
    }

    private readonly record struct SliceDef(string Id, string En, string Uk, bool IsCardinal);

    private sealed class SliceVisual
    {
        public required Path Sector { get; init; }
        public required StackPanel LabelHost { get; init; }
        public required TextBlock KeyBadge { get; init; }
        public required TextBlock TitleText { get; init; }
        public required Ellipse StatusDot { get; init; }
        public required double MidRad { get; init; }
    }

    private readonly Canvas canvas;
    private readonly SliceVisual[] visuals = new SliceVisual[SliceCount];
    private readonly Ellipse outerRing;
    private readonly Ellipse centerOrb;
    private readonly DropShadowEffect orbGlow;
    private readonly TextBlock centerTitle;
    private readonly TextBlock centerSub;

    private SliceDef[] currentSlices = new SliceDef[SliceCount];
    private ContextCategory currentCategory = ContextCategory.Desktop;
    private RadialLiveState currentState = new();
    private Action<string>? onCommand;

    private int hoveredIndex = -1;
    private bool flickArmed;
    private int currentTransparency = 55;
    private string currentTheme = "stark";

    // Pre-frozen theme brushes (rebuilt only in ApplyAppearance)
    private Brush accentBrush = Look.Accent;
    private Brush cardinalFill = Frozen(Color.FromArgb(0xD8, 0x08, 0x1A, 0x2F));
    private Brush diagonalFill = Frozen(Color.FromArgb(0xCC, 0x06, 0x13, 0x22));
    private Brush activeOnFill = Frozen(Color.FromArgb(0xDF, 0x0A, 0x2A, 0x3A));
    private Brush hoverFill = Frozen(Color.FromArgb(0xF0, 0x0D, 0x45, 0x62));
    private Brush normalStroke = Frozen(Color.FromArgb(0x88, 0x00, 0xE5, 0xFF));
    private Brush cardinalStroke = Frozen(Color.FromArgb(0xB8, 0x00, 0xE5, 0xFF));
    private Brush orbFill = Frozen(Color.FromArgb(0xEE, 0x05, 0x11, 0x20));
    private static readonly Brush DotOffBrush = Frozen(Color.FromArgb(0x55, 0x9A, 0xC6, 0xE0));
    private static readonly Brush DotOffStroke = Frozen(Color.FromArgb(0x88, 0x9A, 0xC6, 0xE0));

    public event Action<string>? CommandSelected;

    public RadialWheelOverlay()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Width = SizeDip;
        Height = SizeDip;
        Title = "JARVIS Radial Wheel";
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        canvas = new Canvas
        {
            Width = SizeDip,
            Height = SizeDip,
            Background = Brushes.Transparent,
        };

        outerRing = new Ellipse
        {
            Width = (OuterR + 6) * 2,
            Height = (OuterR + 6) * 2,
            StrokeThickness = 1.0,
            StrokeDashArray = new DoubleCollection { 4, 4 },
            IsHitTestVisible = false,
            Opacity = 0.55,
        };
        Canvas.SetLeft(outerRing, Center - outerRing.Width * 0.5);
        Canvas.SetTop(outerRing, Center - outerRing.Height * 0.5);
        canvas.Children.Add(outerRing);

        double stepDeg = 360.0 / SliceCount;
        for (int i = 0; i < SliceCount; i++)
        {
            var idx = i;
            double startDeg = -90.0 - stepDeg * 0.5 + i * stepDeg;
            double endDeg = startDeg + stepDeg;
            double midRad = (startDeg + stepDeg * 0.5) * Math.PI / 180.0;

            var sector = BuildSectorPath(Center, Center, InnerR, OuterR, startDeg, endDeg);
            sector.Cursor = Cursors.Hand;
            sector.MouseEnter += (_, _) => SetHovered(idx);
            sector.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                Fire(currentSlices[idx].Id);
            };
            canvas.Children.Add(sector);

            var topRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var keyBadge = new TextBlock
            {
                Text = (i + 1).ToString(),
                FontFamily = Look.Mono,
                FontSize = 9,
                FontWeight = FontWeights.Bold,
                Foreground = Look.Soft,
                Opacity = 0.85,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var dot = new Ellipse
            {
                Width = 6.5,
                Height = 6.5,
                Margin = new Thickness(5, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
            };
            topRow.Children.Add(keyBadge);
            topRow.Children.Add(dot);

            var title = new TextBlock
            {
                Foreground = Look.Ink,
                FontFamily = Look.Font,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 86,
                Margin = new Thickness(0, 1, 0, 0),
            };

            var host = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            };
            host.Children.Add(topRow);
            host.Children.Add(title);
            canvas.Children.Add(host);

            visuals[i] = new SliceVisual
            {
                Sector = sector,
                LabelHost = host,
                KeyBadge = keyBadge,
                TitleText = title,
                StatusDot = dot,
                MidRad = midRad,
            };
        }

        // Center Arc-Reactor close orb
        orbGlow = Look.CyanGlow(16, 0.55);
        centerOrb = new Ellipse
        {
            Width = InnerR * 1.78,
            Height = InnerR * 1.78,
            StrokeThickness = 1.8,
            Cursor = Cursors.Hand,
            Effect = orbGlow,
        };
        Canvas.SetLeft(centerOrb, Center - centerOrb.Width * 0.5);
        Canvas.SetTop(centerOrb, Center - centerOrb.Height * 0.5);
        centerOrb.MouseEnter += (_, _) => SetHovered(-1);
        centerOrb.MouseLeftButtonUp += (_, e) => { e.Handled = true; CloseWheel(); };
        canvas.Children.Add(centerOrb);

        var centerStack = new StackPanel
        {
            Width = InnerR * 1.64,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        centerTitle = new TextBlock
        {
            Text = "J.A.R.V.I.S",
            FontFamily = Look.Mono,
            FontSize = 9,
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Center,
        };
        centerSub = new TextBlock
        {
            Text = "CORE",
            FontFamily = Look.Mono,
            FontSize = 8.5,
            Foreground = Look.Soft,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2, 0, 0),
        };
        centerStack.Children.Add(centerTitle);
        centerStack.Children.Add(centerSub);
        Canvas.SetLeft(centerStack, Center - centerStack.Width * 0.5);
        Canvas.SetTop(centerStack, Center - 15);
        canvas.Children.Add(centerStack);

        Content = canvas;

        canvas.MouseMove += OnCanvasMouseMove;
        canvas.MouseLeftButtonUp += (_, _) =>
        {
            if (hoveredIndex >= 0 && hoveredIndex < SliceCount)
                Fire(currentSlices[hoveredIndex].Id);
        };

        SourceInitialized += (_, _) => Look.Protect(this);
        Deactivated += (_, _) => CloseWheel();
        KeyDown += OnWheelKeyDown;
        PreviewKeyUp += OnWheelPreviewKeyUp;

        ApplyAppearance(currentTransparency, currentTheme);
        RebuildSliceDefinitions(null, null);
        RenderSlices();
    }

    public void ApplyAppearance(int transparency, string hudTheme = "stark")
    {
        currentTransparency = Math.Clamp(transparency, 0, 100);
        currentTheme = string.IsNullOrWhiteSpace(hudTheme) ? "stark" : hudTheme;

        var accent = HudChrome.AccentColorForTheme(currentTheme);
        var t = currentTransparency / 100.0;
        byte baseAlpha = (byte)Math.Clamp((int)Math.Round(242 - t * 62), 168, 246);
        byte cardAlpha = (byte)Math.Clamp(baseAlpha + 10, 178, 250);
        byte orbAlpha = (byte)Math.Clamp(baseAlpha + 16, 196, 252);

        accentBrush = Frozen(accent);
        cardinalFill = Frozen(Color.FromArgb(cardAlpha, 0x09, 0x1B, 0x30));
        diagonalFill = Frozen(Color.FromArgb(baseAlpha, 0x06, 0x12, 0x20));
        activeOnFill = Frozen(Color.FromArgb(cardAlpha,
            (byte)Math.Min(255, 0x09 + accent.R / 10),
            (byte)Math.Min(255, 0x20 + accent.G / 10),
            (byte)Math.Min(255, 0x32 + accent.B / 10)));
        hoverFill = Frozen(Color.FromArgb(0xF2,
            (byte)Math.Min(255, 0x0C + accent.R / 5),
            (byte)Math.Min(255, 0x2A + accent.G / 5),
            (byte)Math.Min(255, 0x40 + accent.B / 5)));
        normalStroke = Frozen(Color.FromArgb(0x74, accent.R, accent.G, accent.B));
        cardinalStroke = Frozen(Color.FromArgb(0xB8, accent.R, accent.G, accent.B));
        orbFill = Frozen(Color.FromArgb(orbAlpha, 0x05, 0x10, 0x1E));

        outerRing.Stroke = normalStroke;
        centerOrb.Fill = orbFill;
        centerOrb.Stroke = accentBrush;
        orbGlow.Color = accent;
        centerTitle.Foreground = accentBrush;

        RenderSlices();
    }

    public void RefreshLocale()
    {
        RenderSlices();
        UpdateCenterSub();
    }

    /// <summary>Backwards-compatible overload: opens at cursor, auto-detecting active app profile.</summary>
    public void OpenAtCursor(Action<string> onCommand) =>
        ShowAtCursor(onCommand, activeExe: null, state: null);

    /// <summary>Opens the adaptive radial wheel at cursor using the active foreground exe and live toggle states.</summary>
    public void ShowAtCursor(string? activeExe = null, RadialLiveState? state = null)
    {
        var front = string.IsNullOrWhiteSpace(activeExe) ? Front.Current() : null;
        var exe = !string.IsNullOrWhiteSpace(activeExe) ? activeExe : front?.Exe;
        var title = state?.ActiveWindowTitle ?? front?.Title;

        currentState = state ?? new RadialLiveState();
        hoveredIndex = -1;
        flickArmed = false;

        RebuildSliceDefinitions(exe, title);
        RenderSlices();
        UpdateCenterSub();

        var ptr = Input.Pointer;
        int px = (int)Math.Round(ptr.X);
        int py = (int)Math.Round(ptr.Y);
        var work = DpiSpace.GetWorkAreaDipAtPoint(px, py);
        var cursorDip = DpiSpace.PhysicalToDip(px, py);
        var anchorX = Math.Clamp(cursorDip.X, work.Left, work.Right);
        var anchorY = Math.Clamp(cursorDip.Y, work.Top, work.Bottom);
        var clamped = DpiSpace.ClampWindowRectToMonitorWorkArea(
            anchorX - SizeDip * 0.5,
            anchorY - SizeDip * 0.5,
            SizeDip,
            SizeDip,
            px,
            py,
            marginDip: 8.0);

        Left = clamped.X;
        Top = clamped.Y;
        Show();

        // Keep pixel-exact centering across mixed-DPI secondary monitors after HWND creation.
        var (sx, sy) = DpiSpace.GetScaleAtPoint(px, py);
        DpiSpace.PositionWindowPhysical(
            this,
            (int)Math.Round(clamped.X * sx),
            (int)Math.Round(clamped.Y * sy),
            (int)Math.Round(SizeDip * sx),
            (int)Math.Round(SizeDip * sy),
            noActivate: false);

        Activate();
        Focus();
    }

    /// <summary>Convenience overload combining per-call command callback, active app exe, and live toggle states.</summary>
    public void ShowAtCursor(Action<string> onCommand, string? activeExe = null, RadialLiveState? state = null)
    {
        this.onCommand = onCommand;
        ShowAtCursor(activeExe, state);
    }

    private void OnCanvasMouseMove(object sender, MouseEventArgs e)
    {
        var pt = e.GetPosition(canvas);
        var dx = pt.X - Center;
        var dy = pt.Y - Center;
        var dist = Math.Sqrt(dx * dx + dy * dy);

        if (dist < InnerR * 0.88)
        {
            SetHovered(-1);
            return;
        }

        flickArmed = true;
        // Angle 0 at North (-90°), clockwise in [0, 360)
        var degFromNorth = (Math.Atan2(dy, dx) * 180.0 / Math.PI) + 90.0;
        if (degFromNorth < 0) degFromNorth += 360.0;
        int idx = (int)Math.Floor(((degFromNorth + 22.5) % 360.0) / 45.0);
        idx = Math.Clamp(idx, 0, SliceCount - 1);
        SetHovered(idx);
    }

    private void OnWheelKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            e.Handled = true;
            CloseWheel();
            return;
        }
        int num = key switch
        {
            Key.D1 or Key.NumPad1 => 0,
            Key.D2 or Key.NumPad2 => 1,
            Key.D3 or Key.NumPad3 => 2,
            Key.D4 or Key.NumPad4 => 3,
            Key.D5 or Key.NumPad5 => 4,
            Key.D6 or Key.NumPad6 => 5,
            Key.D7 or Key.NumPad7 => 6,
            Key.D8 or Key.NumPad8 => 7,
            _ => -1,
        };
        if (num >= 0 && num < SliceCount)
        {
            e.Handled = true;
            Fire(currentSlices[num].Id);
        }
    }

    private void OnWheelPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (!IsVisible || !flickArmed || hoveredIndex < 0 || hoveredIndex >= SliceCount) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool isTriggerRelease = key is Key.R
            or Key.LeftAlt or Key.RightAlt
            or Key.LeftCtrl or Key.RightCtrl
            or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin;
        if (!isTriggerRelease) return;

        e.Handled = true;
        Fire(currentSlices[hoveredIndex].Id);
    }

    private void SetHovered(int idx)
    {
        if (hoveredIndex == idx) return;
        var prev = hoveredIndex;
        hoveredIndex = idx;
        if (prev >= 0 && prev < SliceCount) StyleSlice(prev);
        if (hoveredIndex >= 0 && hoveredIndex < SliceCount) StyleSlice(hoveredIndex);
        UpdateCenterSub();
    }

    private void Fire(string id)
    {
        var cb = onCommand;
        CloseWheel();
        cb?.Invoke(id);
        CommandSelected?.Invoke(id);
    }

    private void CloseWheel()
    {
        hoveredIndex = -1;
        flickArmed = false;
        onCommand = null;
        if (IsVisible) Hide();
    }

    private void RebuildSliceDefinitions(string? activeExe, string? activeTitle)
    {
        currentCategory = ClassifyContext(activeExe, activeTitle);

        // 4 FIXED cardinal muscle-memory core slices: N(0), E(2), S(4), W(6)
        var north = new SliceDef("snip", "Snip & Ask", "Сніп і запит", IsCardinal: true);
        var east = new SliceDef("translate", "Translate", "Переклад", IsCardinal: true);
        var south = new SliceDef("directive", "Voice / Ask", "Голос / Запит", IsCardinal: true);
        var west = new SliceDef("undo", "Undo Last", "Скасувати", IsCardinal: true);

        // 4 app-adaptive diagonal slices: NE(1), SE(3), SW(5), NW(7)
        var (ne, se, sw, nw) = currentCategory switch
        {
            ContextCategory.Coding => (
                new SliceDef("clipboard", "Clipboard", "Буфер", false),
                new SliceDef("workflow", "Record Flow", "Запис дій", false),
                new SliceDef("timeline", "Recall", "Хронологія", false),
                new SliceDef("mute_others", "Mute Others", "Тиша інших", false)
            ),
            ContextCategory.Browser => (
                new SliceDef("subtitles", "Subtitles", "Субтитри", false),
                new SliceDef("browser", "AI Browser", "AI Браузер", false),
                new SliceDef("timeline", "Recall", "Хронологія", false),
                new SliceDef("clipboard", "Clipboard", "Буфер", false)
            ),
            ContextCategory.Creative => (
                new SliceDef("workflow", "Record Flow", "Запис дій", false),
                new SliceDef("copy_ocr", "Copy OCR", "Текст OCR", false),
                new SliceDef("timeline", "Recall", "Хронологія", false),
                new SliceDef("mute_others", "Mute Others", "Тиша інших", false)
            ),
            ContextCategory.Meeting => (
                new SliceDef("meeting", "Meeting", "Зустріч", false),
                new SliceDef("subtitles", "Subtitles", "Субтитри", false),
                new SliceDef("mute_others", "Mute Others", "Тиша інших", false),
                new SliceDef("clipboard", "Clipboard", "Буфер", false)
            ),
            ContextCategory.Game => (
                new SliceDef("mute_others", "Mute Others", "Тиша інших", false),
                new SliceDef("subtitles", "Subtitles", "Субтитри", false),
                new SliceDef("timeline", "Recall", "Хронологія", false),
                new SliceDef("copy_ocr", "Copy OCR", "Текст OCR", false)
            ),
            _ => (
                new SliceDef("meeting", "Meeting", "Зустріч", false),
                new SliceDef("subtitles", "Subtitles", "Субтитри", false),
                new SliceDef("browser", "AI Browser", "AI Браузер", false),
                new SliceDef("timeline", "Recall", "Хронологія", false)
            ),
        };

        currentSlices[0] = north;
        currentSlices[1] = ne;
        currentSlices[2] = east;
        currentSlices[3] = se;
        currentSlices[4] = south;
        currentSlices[5] = sw;
        currentSlices[6] = west;
        currentSlices[7] = nw;
    }

    private void RenderSlices()
    {
        double textR = (InnerR + OuterR) * 0.5 + 3;
        for (int i = 0; i < SliceCount; i++)
        {
            var s = currentSlices[i];
            var v = visuals[i];
            v.TitleText.Text = L.T(s.En, s.Uk);
            v.KeyBadge.Foreground = s.IsCardinal ? accentBrush : Look.Soft;

            var (hasToggle, isOn, onBrush) = LiveStatusFor(s.Id);
            if (hasToggle)
            {
                v.StatusDot.Visibility = Visibility.Visible;
                v.StatusDot.Fill = isOn ? onBrush : DotOffBrush;
                v.StatusDot.Stroke = isOn ? Look.Ink : DotOffStroke;
                v.StatusDot.StrokeThickness = isOn ? 0.8 : 0.7;
            }
            else
            {
                v.StatusDot.Visibility = Visibility.Collapsed;
            }

            v.LabelHost.Measure(new Size(96, 48));
            Canvas.SetLeft(v.LabelHost, Center + Math.Cos(v.MidRad) * textR - v.LabelHost.DesiredSize.Width * 0.5);
            Canvas.SetTop(v.LabelHost, Center + Math.Sin(v.MidRad) * textR - v.LabelHost.DesiredSize.Height * 0.5);

            StyleSlice(i);
        }
    }

    private void StyleSlice(int i)
    {
        var s = currentSlices[i];
        var v = visuals[i];
        var (_, isOn, onBrush) = LiveStatusFor(s.Id);
        bool hovered = i == hoveredIndex;

        if (hovered)
        {
            v.Sector.Fill = hoverFill;
            v.Sector.Stroke = accentBrush;
            v.Sector.StrokeThickness = 2.0;
        }
        else if (isOn)
        {
            v.Sector.Fill = activeOnFill;
            v.Sector.Stroke = onBrush;
            v.Sector.StrokeThickness = 1.45;
        }
        else if (s.IsCardinal)
        {
            v.Sector.Fill = cardinalFill;
            v.Sector.Stroke = cardinalStroke;
            v.Sector.StrokeThickness = 1.25;
        }
        else
        {
            v.Sector.Fill = diagonalFill;
            v.Sector.Stroke = normalStroke;
            v.Sector.StrokeThickness = 0.95;
        }
    }

    private (bool HasToggle, bool IsOn, Brush OnBrush) LiveStatusFor(string id) => id switch
    {
        "subtitles" => (true, currentState.SubtitlesActive, Look.Good),
        "meeting" => (true, currentState.MeetingActive, Look.Alert),
        "directive" => (true, currentState.MicLive, Look.Alert),
        "mute_others" => (true, currentState.MuteOthersActive, Look.Warn),
        "browser" => (true, currentState.BrowserVisible, Look.Good),
        "workflow" => (true, currentState.WorkflowRecording, Look.Alert),
        _ => (false, false, Look.Good),
    };

    private void UpdateCenterSub()
    {
        if (hoveredIndex >= 0 && hoveredIndex < SliceCount)
        {
            var s = currentSlices[hoveredIndex];
            centerSub.Text = $"{hoveredIndex + 1} · {L.T(s.En, s.Uk)}";
            centerSub.Foreground = Look.Ink;
            return;
        }

        centerSub.Foreground = Look.Soft;
        centerSub.Text = currentCategory switch
        {
            ContextCategory.Coding => L.T("MODE · IDE", "РЕЖИМ · IDE"),
            ContextCategory.Browser => L.T("MODE · WEB", "РЕЖИМ · WEB"),
            ContextCategory.Creative => L.T("MODE · STUDIO", "РЕЖИМ · АРТ"),
            ContextCategory.Meeting => L.T("MODE · CALL", "РЕЖИМ · ЧАТ"),
            ContextCategory.Game => L.T("MODE · GAME", "РЕЖИМ · ГРА"),
            _ => L.T("MODE · CORE", "РЕЖИМ · ЯДРО"),
        };
    }

    private static ContextCategory ClassifyContext(string? activeExe, string? activeTitle)
    {
        var profile = AppExpertise.DetectProfileKey(null, activeExe, activeTitle);
        switch (profile)
        {
            case "vscode":
            case "jetbrains":
            case "terminal":
                return ContextCategory.Coding;

            case "browser":
            case "google-workspace":
            case "notion":
            case "gmail":
            case "ai-studio":
            case "google-flow":
            case "higgsfield":
            case "elevenlabs":
            case "kling-ai":
                return ContextCategory.Browser;

            case "photoshop":
            case "lightroom":
            case "affinity-photo":
            case "gimp":
            case "paintdotnet":
            case "photopea":
            case "raw-editor":
            case "capcut":
            case "after-effects":
            case "premiere-pro":
            case "davinci-resolve":
            case "video-editor-oss":
            case "blender":
            case "unity":
            case "unreal":
            case "kicad":
            case "cad":
            case "mspaint":
            case "illustrator":
            case "artcraft":
            case "canva":
            case "inkscape":
            case "krita":
            case "affinity-designer":
            case "figma":
            case "fl-studio":
            case "ableton":
            case "audacity":
            case "reaper":
            case "obs":
                return ContextCategory.Creative;

            case "telegram":
            case "discord":
            case "slack":
                return ContextCategory.Meeting;

            case "game":
            case "chess":
                return ContextCategory.Game;
        }

        var exe = System.IO.Path.GetFileName(activeExe ?? "").ToLowerInvariant();
        if (exe is "devenv.exe" or "cmd.exe" or "wezterm-gui.exe" or "alacritty.exe" or "warp.exe" or "sublime_text.exe" or "notepad++.exe")
            return ContextCategory.Coding;
        if (exe is "teams.exe" or "ms-teams.exe" or "zoom.exe" or "skype.exe" or "webex.exe" or "whatsapp.exe" or "viber.exe" or "signal.exe")
            return ContextCategory.Meeting;
        if (exe is "steamwebhelper.exe" or "riotclientservices.exe" or "battle.net.exe")
            return ContextCategory.Game;

        return ContextCategory.Desktop;
    }

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Path BuildSectorPath(double cx, double cy, double rIn, double rOut, double startDeg, double endDeg)
    {
        const double gap = 1.6;
        double a0 = (startDeg + gap) * Math.PI / 180.0;
        double a1 = (endDeg - gap) * Math.PI / 180.0;

        Point P(double r, double a) => new(cx + Math.Cos(a) * r, cy + Math.Sin(a) * r);
        var pOuterStart = P(rOut, a0);
        var pOuterEnd = P(rOut, a1);
        var pInnerEnd = P(rIn, a1);
        var pInnerStart = P(rIn, a0);

        var fig = new PathFigure { StartPoint = pOuterStart, IsClosed = true };
        fig.Segments.Add(new ArcSegment(pOuterEnd, new Size(rOut, rOut), 0, false, SweepDirection.Clockwise, true));
        fig.Segments.Add(new LineSegment(pInnerEnd, true));
        fig.Segments.Add(new ArcSegment(pInnerStart, new Size(rIn, rIn), 0, false, SweepDirection.Counterclockwise, true));

        var geo = new PathGeometry(new[] { fig });
        geo.Freeze();
        return new Path { Data = geo };
    }
}
