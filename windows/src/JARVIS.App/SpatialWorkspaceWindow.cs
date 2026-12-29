using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using Path = System.IO.Path;
using JARVIS.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace JARVIS.App;

/// <summary>
/// Stark Spatial Lab v2 — WebView2-hosted holographic workspace with real draggable/resizable native WPF chrome
/// (both Full Spatial Lab and Compact Corner Gesture HUD), WacOS-safe work-area clamping, persistent window bounds,
/// zero-idle webcam stop when hidden, BMW i7 CW/CCW Air-Dial volume feedback, 8 built-in postures,
/// and user-recorded custom hand gestures with per-app shortcut overrides.
/// </summary>
internal sealed class SpatialWorkspaceWindow : IDisposable
{
    private const string VirtualHost = "spatial.jarvis.local";
    private const string VirtualOrigin = "https://spatial.jarvis.local/";
    private static readonly string ProfileDir = Path.Combine(Settings.LocalFolder, "spatial-profile");
    private static readonly string WwwDir = Path.Combine(Settings.LocalFolder, "spatial-www");
    private static readonly string GraphPath = Path.Combine(Settings.Folder, "spatial-workspace.json");
    private static readonly string CustomGesturesPath = Path.Combine(Settings.Folder, "custom-gestures.json");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly Dispatcher ui;
    private readonly Settings settings;
    private readonly Func<string, CancellationToken, Task<string>> askAiAsync;
    private readonly Action<string> runAction;
    private readonly Action<bool> onAttentionChanged;
    private readonly Action onSettingsChanged;
    private readonly SemaphoreSlim initGate = new(1, 1);

    private Window? host;
    private WebView2? web;
    private TextBlock? titleLabel;
    private TextBlock? appBadgeText;
    private Button? modeBtn;
    private Button? pinBtn;
    private Button? maxBtn;
    private bool ready;
    private bool open;
    private bool compactMode;
    private bool userPinned;
    private bool applyingGeometry;
    private string lastForegroundExe = "";
    private volatile bool disposing;
    private SpatialGraph graph;
    private List<CustomGestureRule> customGestures;

    private long lastScrollMs;
    private long lastZoomMs;
    private long lastSwipeMs;
    private long lastMacroMs;

    public bool IsOpen => open;
    public bool IsCompactHud => open && compactMode;
    public event Action? StateChanged;

    public SpatialWorkspaceWindow(
        Dispatcher ui,
        Settings settings,
        Func<string, CancellationToken, Task<string>> askAiAsync,
        Action<string> runAction,
        Action<bool> onAttentionChanged,
        Action onSettingsChanged)
    {
        this.ui = ui;
        this.settings = settings;
        this.askAiAsync = askAiAsync;
        this.runAction = runAction;
        this.onAttentionChanged = onAttentionChanged;
        this.onSettingsChanged = onSettingsChanged;
        graph = LoadGraph();
        customGestures = LoadCustomGestures();
    }

    public void Toggle(bool compactHud = false)
    {
        if (open && compactMode == compactHud)
            HideWorkspace();
        else
            _ = ShowWorkspaceAsync(compactHud);
    }

    public void ShowWorkspace(bool compactHud = false) => _ = ShowWorkspaceAsync(compactHud);

    public async Task ShowWorkspaceAsync(bool compactHud = false)
    {
        if (disposing) return;
        var modeChanged = compactMode != compactHud;
        if (open && ready && modeChanged)
            SaveCurrentBounds();
        compactMode = compactHud;
        userPinned = compactHud;
        try
        {
            await EnsureReadyAsync().ConfigureAwait(false);
            await ui.InvokeAsync(() =>
            {
                if (host is null || disposing) return;
                ApplyWindowGeometry(compactMode);
                SyncChromeLabels();
                if (!host.IsVisible) host.Show();
                if (!compactMode)
                {
                    host.WindowState = WindowState.Normal;
                    host.Activate();
                }
                open = true;
                _ = PushCompactStateAsync(compactMode);
                _ = PushConfigAsync();
                if (lastForegroundExe.Length > 0)
                    _ = ExecJsAsync($"window.__jarvisSpatial?.setActiveApp({JsonSerializer.Serialize(lastForegroundExe)});");
                _ = ExecJsAsync("window.__jarvisSpatial?.setCameraActive(true);");
                StateChanged?.Invoke();
            });
        }
        catch (Exception e)
        {
            Native.Log("spatial show", e);
            AppLog.Info("spatial", $"failed to open Spatial Lab: {e.Message}");
        }
    }

    public void HideWorkspace()
    {
        ui.BeginInvoke(() =>
        {
            if (host is null) return;
            SaveCurrentBounds();
            open = false;
            _ = ExecJsAsync("window.__jarvisSpatial?.setCameraActive(false);");
            try { host.Hide(); } catch { }
            StateChanged?.Invoke();
        });
    }

    public void NotifyForegroundApp(string? exeName)
    {
        var leaf = Desktop.FileName((exeName ?? "").Trim()).ToLowerInvariant();
        if (leaf.Length == 0 || string.Equals(leaf, "jarvis.exe", StringComparison.OrdinalIgnoreCase))
            return;
        lastForegroundExe = leaf;
        ui.BeginInvoke(() =>
        {
            if (appBadgeText is not null)
                appBadgeText.Text = leaf;
        });
        if (ready && open && !disposing)
            _ = ExecJsAsync($"window.__jarvisSpatial?.setActiveApp({JsonSerializer.Serialize(leaf)});");
    }

    public async Task SpawnTopicAsync(string topic)
    {
        var clean = (topic ?? "").Trim();
        if (clean.Length == 0) return;
        await ShowWorkspaceAsync(compactHud: false).ConfigureAwait(false);
        await HandleAskTopicAsync(clean, 0, 0).ConfigureAwait(false);
    }

    public void RefreshThemeAndSettings()
    {
        if (!ready || disposing) return;
        _ = PushConfigAsync();
    }

    private async Task EnsureReadyAsync()
    {
        if (ready && host is not null) return;
        await initGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (ready && host is not null) return;
            WriteHtmlFile();

            var initDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            await ui.InvokeAsync(async () =>
            {
                try
                {
                    web = new WebView2
                    {
                        DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 4, 8, 17),
                    };

                    var topBar = BuildTopChrome();
                    var layout = new DockPanel { LastChildFill = true };
                    DockPanel.SetDock(topBar, Dock.Top);
                    layout.Children.Add(topBar);
                    layout.Children.Add(web);

                    // 5 px outer padding keeps WindowChrome's ResizeBorderThickness exposed around WebView2 airspace.
                    var frame = new Border
                    {
                        BorderThickness = new Thickness(1),
                        BorderBrush = Look.Accent,
                        CornerRadius = new CornerRadius(10),
                        Background = new SolidColorBrush(Color.FromRgb(0x04, 0x08, 0x11)),
                        Padding = new Thickness(5, 0, 5, 5),
                        Child = layout,
                    };

                    host = new Window
                    {
                        Title = L.T("J.A.R.V.I.S // Spatial Lab", "J.A.R.V.I.S // Просторовий HUD"),
                        WindowStyle = WindowStyle.None,
                        AllowsTransparency = false,
                        ResizeMode = ResizeMode.CanResize,
                        Background = new SolidColorBrush(Color.FromRgb(0x04, 0x08, 0x11)),
                        ShowInTaskbar = true,
                        ShowActivated = false,
                        Content = frame,
                    };
                    WindowChrome.SetWindowChrome(host, new WindowChrome
                    {
                        CaptionHeight = 0,
                        ResizeBorderThickness = new Thickness(7),
                        GlassFrameThickness = new Thickness(0),
                        CornerRadius = new CornerRadius(10),
                    });
                    host.SourceInitialized += (_, _) =>
                    {
                        var hwnd = new WindowInteropHelper(host).Handle;
                        Native.GlassWindow(hwnd, translucent: false);
                    };
                    host.LocationChanged += (_, _) => CaptureBoundsIfReady();
                    host.SizeChanged += (_, _) => CaptureBoundsIfReady();
                    host.Closing += (_, e) =>
                    {
                        if (!disposing) { e.Cancel = true; HideWorkspace(); }
                    };

                    ApplyWindowGeometry(compactMode);
                    SyncChromeLabels();
                    host.Show();

                    Directory.CreateDirectory(ProfileDir);
                    Directory.CreateDirectory(WwwDir);
                    var env = await CoreWebView2Environment.CreateAsync(null, ProfileDir);
                    await web.EnsureCoreWebView2Async(env);

                    var core = web.CoreWebView2;
                    core.Settings.AreDevToolsEnabled = false;
                    core.Settings.IsStatusBarEnabled = false;
                    core.Settings.AreDefaultContextMenusEnabled = false;
                    core.SetVirtualHostNameToFolderMapping(VirtualHost, WwwDir, CoreWebView2HostResourceAccessKind.Allow);

                    core.PermissionRequested += (_, e) =>
                    {
                        if (e.PermissionKind == CoreWebView2PermissionKind.Camera
                            && e.Uri.StartsWith(VirtualOrigin, StringComparison.OrdinalIgnoreCase))
                        {
                            e.State = CoreWebView2PermissionState.Allow;
                            e.Handled = true;
                        }
                    };

                    core.NavigationStarting += (_, e) =>
                    {
                        var uri = e.Uri ?? "";
                        if (!uri.StartsWith(VirtualOrigin, StringComparison.OrdinalIgnoreCase)
                            && !uri.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
                        {
                            e.Cancel = true;
                        }
                    };

                    core.NewWindowRequested += (_, e) =>
                    {
                        e.Handled = true;
                        if (BackgroundBrowser.IsSafePublicUrl(e.Uri ?? "", out var safe) && safe is not null)
                            Apps.Shell(safe.AbsoluteUri);
                    };

                    core.WebMessageReceived += (_, e) =>
                    {
                        try
                        {
                            var raw = e.TryGetWebMessageAsString();
                            if (!string.IsNullOrWhiteSpace(raw))
                                HandleWebMessage(raw);
                        }
                        catch (Exception ex) { Native.Log("spatial webmsg", ex); }
                    };

                    core.Navigate(VirtualOrigin + "index.html");
                    ready = true;
                    initDone.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    initDone.TrySetException(ex);
                }
            });

            await initDone.Task.ConfigureAwait(false);
        }
        finally
        {
            initGate.Release();
        }
    }

    private Border BuildTopChrome()
    {
        var bar = new DockPanel { LastChildFill = true };

        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        modeBtn = ChromeBtn("Mini", () => ToggleCompactMode());
        pinBtn = ChromeBtn("Pin", () =>
        {
            userPinned = !userPinned;
            if (host is not null) host.Topmost = userPinned;
            SyncChromeLabels();
        });
        maxBtn = ChromeBtn("□", () =>
        {
            if (host is null || compactMode) return;
            host.WindowState = host.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            SyncChromeLabels();
        });
        var closeBtn = ChromeBtn("×", HideWorkspace);
        closeBtn.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x9A, 0xB0));

        rightBtns.Children.Add(modeBtn);
        rightBtns.Children.Add(pinBtn);
        rightBtns.Children.Add(maxBtn);
        rightBtns.Children.Add(closeBtn);
        DockPanel.SetDock(rightBtns, Dock.Right);
        bar.Children.Add(rightBtns);

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = Look.Accent,
            Margin = new Thickness(4, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        titleLabel = new TextBlock
        {
            Text = "J.A.R.V.I.S // SPATIAL LAB",
            FontFamily = Look.Mono,
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            Foreground = Look.Accent,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        left.Children.Add(titleLabel);

        appBadgeText = new TextBlock
        {
            Text = lastForegroundExe.Length > 0 ? lastForegroundExe : "*",
            FontFamily = Look.Mono,
            FontSize = 9.5,
            Foreground = Look.Soft,
            VerticalAlignment = VerticalAlignment.Center,
        };
        left.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x55, 0x0A, 0x22, 0x36)),
            BorderBrush = Look.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 1, 6, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = appBadgeText,
        });
        bar.Children.Add(left);

        var chrome = new Border
        {
            Height = 32,
            Background = new SolidColorBrush(Color.FromArgb(0xE8, 0x05, 0x0E, 0x1B)),
            BorderBrush = Look.Line,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(6, 0, 4, 0),
            Cursor = Cursors.SizeAll,
            Child = bar,
        };
        chrome.MouseLeftButtonDown += (_, e) =>
        {
            if (host is null || e.ButtonState != MouseButtonState.Pressed) return;
            if (e.ClickCount == 2 && !compactMode)
            {
                host.WindowState = host.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                SyncChromeLabels();
                return;
            }
            try { host.DragMove(); SaveCurrentBounds(); } catch { }
        };
        return chrome;
    }

    private static Button ChromeBtn(string text, Action onClick)
    {
        var b = new Button
        {
            Content = text,
            FontFamily = Look.Mono,
            FontSize = 10,
            Padding = new Thickness(7, 2, 7, 2),
            Margin = new Thickness(3, 0, 0, 0),
            MinWidth = 24,
            Height = 22,
            Cursor = Cursors.Hand,
            BorderBrush = Look.Line,
            Background = new SolidColorBrush(Color.FromArgb(0x66, 0x0A, 0x1D, 0x33)),
            Foreground = Look.Ink,
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    private void SyncChromeLabels()
    {
        if (titleLabel is not null)
            titleLabel.Text = compactMode ? "SPATIAL HUD" : "J.A.R.V.I.S // SPATIAL LAB";
        if (modeBtn is not null)
            modeBtn.Content = compactMode ? L.T("Full", "Повний") : L.T("Mini", "Міні");
        if (pinBtn is not null)
        {
            pinBtn.Content = userPinned ? "📌" : "Pin";
            pinBtn.BorderBrush = userPinned ? Look.Good : Look.Line;
        }
        if (maxBtn is not null)
        {
            maxBtn.Visibility = compactMode ? Visibility.Collapsed : Visibility.Visible;
            maxBtn.Content = host?.WindowState == WindowState.Maximized ? "❐" : "□";
        }
    }

    private void ToggleCompactMode()
    {
        if (host is null) return;
        SaveCurrentBounds();
        compactMode = !compactMode;
        userPinned = compactMode;
        host.WindowState = WindowState.Normal;
        ApplyWindowGeometry(compactMode);
        SyncChromeLabels();
        _ = PushCompactStateAsync(compactMode);
        StateChanged?.Invoke();
    }

    private void ApplyWindowGeometry(bool compact)
    {
        if (host is null) return;
        applyingGeometry = true;
        try
        {
            var wa = SystemParameters.WorkArea;
            if (compact)
            {
                const double minW = 280, minH = 210;
                var w = double.IsFinite(settings.SpatialMiniWidth) ? settings.SpatialMiniWidth : 380;
                var h = double.IsFinite(settings.SpatialMiniHeight) ? settings.SpatialMiniHeight : 272;
                w = Math.Clamp(w, minW, Math.Max(minW, wa.Width - 24));
                h = Math.Clamp(h, minH, Math.Max(minH, wa.Height - 40));

                // Default sits cleanly above the WacOS dock (104 px bottom clearance) and 18 px from right edge.
                var defLeft = wa.Right - w - 18;
                var defTop = Math.Max(wa.Top + 16, wa.Bottom - h - 104);
                var left = double.IsFinite(settings.SpatialMiniLeft) ? settings.SpatialMiniLeft : defLeft;
                var top = double.IsFinite(settings.SpatialMiniTop) ? settings.SpatialMiniTop : defTop;

                left = Math.Clamp(left, wa.Left + 4, Math.Max(wa.Left + 4, wa.Right - w - 4));
                top = Math.Clamp(top, wa.Top + 4, Math.Max(wa.Top + 4, wa.Bottom - h - 4));

                host.MinWidth = minW;
                host.MinHeight = minH;
                host.Width = w;
                host.Height = h;
                host.Left = left;
                host.Top = top;
                host.Topmost = userPinned;
                host.ShowInTaskbar = false;
                host.ShowActivated = false;
            }
            else
            {
                const double minW = 640, minH = 460;
                var defW = Math.Max(780, Math.Min(1320, wa.Width * 0.86));
                var defH = Math.Max(520, Math.Min(820, wa.Height * 0.84));
                var w = double.IsFinite(settings.SpatialFullWidth) ? settings.SpatialFullWidth : defW;
                var h = double.IsFinite(settings.SpatialFullHeight) ? settings.SpatialFullHeight : defH;
                w = Math.Clamp(w, minW, Math.Max(minW, wa.Width - 16));
                h = Math.Clamp(h, minH, Math.Max(minH, wa.Height - 16));

                var defLeft = wa.Left + (wa.Width - w) * 0.5;
                var defTop = wa.Top + (wa.Height - h) * 0.5;
                var left = double.IsFinite(settings.SpatialFullLeft) ? settings.SpatialFullLeft : defLeft;
                var top = double.IsFinite(settings.SpatialFullTop) ? settings.SpatialFullTop : defTop;

                left = Math.Clamp(left, wa.Left + 4, Math.Max(wa.Left + 4, wa.Right - w - 4));
                top = Math.Clamp(top, wa.Top + 4, Math.Max(wa.Top + 4, wa.Bottom - h - 4));

                host.MinWidth = minW;
                host.MinHeight = minH;
                host.Width = w;
                host.Height = h;
                host.Left = left;
                host.Top = top;
                host.Topmost = userPinned;
                host.ShowInTaskbar = true;
                host.ShowActivated = true;
            }
        }
        finally
        {
            applyingGeometry = false;
        }
    }

    private void CaptureBoundsIfReady()
    {
        if (applyingGeometry || host is null || !host.IsVisible || host.WindowState != WindowState.Normal) return;
        if (!double.IsFinite(host.Left) || !double.IsFinite(host.Top) || !double.IsFinite(host.Width) || !double.IsFinite(host.Height))
            return;

        if (compactMode)
        {
            settings.SpatialMiniLeft = host.Left;
            settings.SpatialMiniTop = host.Top;
            settings.SpatialMiniWidth = host.Width;
            settings.SpatialMiniHeight = host.Height;
        }
        else
        {
            settings.SpatialFullLeft = host.Left;
            settings.SpatialFullTop = host.Top;
            settings.SpatialFullWidth = host.Width;
            settings.SpatialFullHeight = host.Height;
        }
    }

    private void SaveCurrentBounds()
    {
        CaptureBoundsIfReady();
        onSettingsChanged();
    }

    private void HandleWebMessage(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return;
        if (!root.TryGetProperty("type", out var tEl) || tEl.ValueKind != JsonValueKind.String) return;
        var type = (tEl.GetString() ?? "").Trim().ToLowerInvariant();
        var nowMs = Environment.TickCount64;

        switch (type)
        {
            case "close_window":
                HideWorkspace();
                break;

            case "toggle_mini_hud":
                ToggleCompactMode();
                break;

            case "set_os_control":
                if (root.TryGetProperty("enabled", out var osEl) && osEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    settings.SpatialOsControlEnabled = osEl.GetBoolean();
                    onSettingsChanged();
                }
                break;

            case "set_eye_tracking":
                if (root.TryGetProperty("enabled", out var eyeEl) && eyeEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    settings.SpatialEyeTrackingEnabled = eyeEl.GetBoolean();
                    onSettingsChanged();
                }
                break;

            case "save_graph":
                if (root.TryGetProperty("graph", out var gEl))
                {
                    var parsed = SpatialWorkspaceProtocol.DeserializeGraph(gEl.GetRawText());
                    if (parsed is not null)
                    {
                        graph = parsed;
                        SaveGraph(graph);
                    }
                }
                break;

            case "reset_graph":
                graph = SpatialWorkspaceProtocol.DefaultStarterGraph(settings.UiLanguage);
                SaveGraph(graph);
                _ = ExecJsAsync($"window.__jarvisSpatial?.setGraph({SpatialWorkspaceProtocol.SerializeGraph(graph)});");
                break;

            case "save_custom_gestures":
                if (root.TryGetProperty("rules", out var rulesEl))
                {
                    customGestures = SpatialWorkspaceProtocol.DeserializeCustomGestures(rulesEl.GetRawText());
                    SaveCustomGestures(customGestures);
                    _ = ExecJsAsync($"window.__jarvisSpatial?.setCustomGestures({SpatialWorkspaceProtocol.SerializeCustomGestures(customGestures)});");
                }
                break;

            case "expand_node":
            {
                var id = root.TryGetProperty("id", out var iEl) ? iEl.GetString() ?? "" : "";
                var title = root.TryGetProperty("title", out var tiEl) ? tiEl.GetString() ?? "" : "";
                var body = root.TryGetProperty("body", out var bEl) ? bEl.GetString() ?? "" : "";
                var x = root.TryGetProperty("x", out var xEl) && xEl.TryGetDouble(out var xv) ? xv : 0;
                var y = root.TryGetProperty("y", out var yEl) && yEl.TryGetDouble(out var yv) ? yv : 0;
                if (id.Length > 0 && title.Length > 0)
                    _ = Task.Run(() => HandleExpandNodeAsync(id, title, body, x, y));
                break;
            }

            case "ask_topic":
            {
                var topic = root.TryGetProperty("topic", out var tpEl) ? tpEl.GetString() ?? "" : "";
                var x = root.TryGetProperty("x", out var xEl) && xEl.TryGetDouble(out var xv) ? xv : 0;
                var y = root.TryGetProperty("y", out var yEl) && yEl.TryGetDouble(out var yv) ? yv : 0;
                if (topic.Trim().Length > 0)
                    _ = Task.Run(() => HandleAskTopicAsync(topic.Trim(), x, y));
                break;
            }

            case "open_url":
                if (root.TryGetProperty("url", out var uEl) && uEl.ValueKind == JsonValueKind.String)
                {
                    var url = uEl.GetString() ?? "";
                    if (BackgroundBrowser.IsSafePublicUrl(url, out var safe) && safe is not null)
                        Apps.Shell(safe.AbsoluteUri);
                }
                break;

            case "gesture_macro":
                if (nowMs - lastMacroMs < 1100) return;
                if (root.TryGetProperty("gesture", out var geEl) && geEl.ValueKind == JsonValueKind.String)
                {
                    var g = geEl.GetString() ?? "";
                    var resolved = SpatialWorkspaceProtocol.ResolveCustomGestureAction(customGestures, g, null, lastForegroundExe)
                                   ?? (settings.SpatialGestureMacros.TryGetValue(g, out var act) ? act : AcousticActions.Off);
                    if (resolved != AcousticActions.Off)
                    {
                        lastMacroMs = nowMs;
                        runAction(resolved);
                    }
                }
                break;

            case "custom_gesture_macro":
                if (nowMs - lastMacroMs < 1000) return;
                if (root.TryGetProperty("id", out var cidEl) && cidEl.ValueKind == JsonValueKind.String)
                {
                    var cid = cidEl.GetString() ?? "";
                    var rawAct = root.TryGetProperty("action", out var caEl) && caEl.ValueKind == JsonValueKind.String ? caEl.GetString() : null;
                    var resolved = SpatialWorkspaceProtocol.ResolveCustomGestureAction(customGestures, null, cid, lastForegroundExe)
                                   ?? AcousticActions.Normalize(rawAct, AcousticActions.Off);
                    if (resolved != AcousticActions.Off)
                    {
                        lastMacroMs = nowMs;
                        runAction(resolved);
                    }
                }
                break;

            case "os_volume":
                if (!settings.SpatialOsControlEnabled) return;
                if (root.TryGetProperty("delta", out var volEl) && volEl.TryGetInt32(out var delta) && delta != 0)
                {
                    var pct = SystemControls.AdjustVolumeStep(Math.Clamp(delta, -10, 10));
                    if (pct >= 0)
                        _ = ExecJsAsync($"window.__jarvisSpatial?.setVolumeFeedback({pct});");
                }
                break;

            case "os_scroll":
                if (!settings.SpatialOsControlEnabled || nowMs - lastScrollMs < 55 || IsOwnWindowForeground()) return;
                if (root.TryGetProperty("lines", out var lnEl) && lnEl.TryGetInt32(out var lines) && lines != 0)
                {
                    lastScrollMs = nowMs;
                    var clamped = Math.Clamp(lines, -8, 8);
                    var pt = Input.Pointer;
                    _ = Task.Run(() => Input.WheelAt(pt, clamped, Array.Empty<string>(), CancellationToken.None));
                }
                break;

            case "os_zoom":
                if (!settings.SpatialOsControlEnabled || nowMs - lastZoomMs < 120 || IsOwnWindowForeground()) return;
                if (root.TryGetProperty("delta", out var dEl) && dEl.TryGetInt32(out var zoomDelta) && zoomDelta != 0)
                {
                    lastZoomMs = nowMs;
                    var pt = Input.Pointer;
                    var dir = zoomDelta > 0 ? 1 : -1;
                    _ = Task.Run(() => Input.WheelAt(pt, dir * 2, new[] { "ctrl" }, CancellationToken.None));
                }
                break;

            case "os_swipe":
                if (!settings.SpatialOsControlEnabled || nowMs - lastSwipeMs < 700 || IsOwnWindowForeground()) return;
                if (root.TryGetProperty("dir", out var srEl) && srEl.ValueKind == JsonValueKind.String)
                {
                    lastSwipeMs = nowMs;
                    var dir = srEl.GetString() == "right" ? "right" : "left";
                    _ = Task.Run(() => Input.Keys(new[] { "alt", dir }));
                }
                break;

            case "attention_state":
                if (root.TryGetProperty("looking", out var lkEl) && lkEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    onAttentionChanged(lkEl.GetBoolean());
                break;
        }
    }

    private bool IsOwnWindowForeground()
    {
        if (compactMode) return false;
        var front = Front.Current();
        if (front is null) return false;
        return string.Equals(Desktop.FileName(front.Exe ?? ""), "JARVIS.exe", StringComparison.OrdinalIgnoreCase);
    }

    private async Task HandleExpandNodeAsync(string parentId, string title, string body, double px, double py)
    {
        try
        {
            var prompt = SpatialWorkspaceProtocol.BuildExpansionPrompt(title, body, settings.UiLanguage);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var reply = await askAiAsync(prompt, cts.Token).ConfigureAwait(false);
            var (nodes, edges) = SpatialWorkspaceProtocol.ParseExpansionResponse(reply, parentId, px, py);
            if (nodes.Count == 0)
            {
                await ExecJsAsync($"window.__jarvisSpatial?.applyExpansion({JsonSerializer.Serialize(parentId)},[],[]);").ConfigureAwait(false);
                return;
            }
            graph.Nodes.AddRange(nodes);
            graph.Edges.AddRange(edges);
            SaveGraph(graph);
            var nJson = JsonSerializer.Serialize(nodes, JsonOpts);
            var eJson = JsonSerializer.Serialize(edges, JsonOpts);
            await ExecJsAsync($"window.__jarvisSpatial?.applyExpansion({JsonSerializer.Serialize(parentId)},{nJson},{eJson});").ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Native.Log("spatial expand", e);
            await ExecJsAsync($"window.__jarvisSpatial?.applyExpansion({JsonSerializer.Serialize(parentId)},[],[]);").ConfigureAwait(false);
        }
    }

    private async Task HandleAskTopicAsync(string topic, double x, double y)
    {
        try
        {
            var rootId = $"t-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds():x}";
            var rootNode = new SpatialNode(rootId, topic.ToUpperInvariant(), L.T("AI Research Node", "AI-вузол теми"), Math.Round(x, 1), Math.Round(y, 1), "gold", "core");
            var prompt = SpatialWorkspaceProtocol.BuildExpansionPrompt(topic, "", settings.UiLanguage);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var reply = await askAiAsync(prompt, cts.Token).ConfigureAwait(false);
            var (nodes, edges) = SpatialWorkspaceProtocol.ParseExpansionResponse(reply, rootId, x, y);
            graph.Nodes.Add(rootNode);
            graph.Nodes.AddRange(nodes);
            graph.Edges.AddRange(edges);
            SaveGraph(graph);
            var rJson = JsonSerializer.Serialize(rootNode, JsonOpts);
            var nJson = JsonSerializer.Serialize(nodes, JsonOpts);
            var eJson = JsonSerializer.Serialize(edges, JsonOpts);
            await ExecJsAsync($"window.__jarvisSpatial?.spawnTopicNodes({rJson},{nJson},{eJson});").ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Native.Log("spatial ask topic", e);
        }
    }

    private Task PushCompactStateAsync(bool isCompact) =>
        ExecJsAsync($"window.__jarvisSpatial?.setCompact({(isCompact ? "true" : "false")});");

    private Task PushConfigAsync()
    {
        var cfg = JsonSerializer.Serialize(new
        {
            osControlEnabled = settings.SpatialOsControlEnabled,
            eyeTrackingEnabled = settings.SpatialEyeTrackingEnabled,
            bindings = settings.SpatialGestureMacros,
            customGestures,
        }, JsonOpts);
        return ExecJsAsync($"window.__jarvisSpatial?.setConfig({cfg});");
    }

    private async Task ExecJsAsync(string script)
    {
        if (!ready || disposing || web is null) return;
        try
        {
            await ui.InvokeAsync(async () =>
            {
                if (web?.CoreWebView2 is null || disposing) return;
                await web.CoreWebView2.ExecuteScriptAsync(script);
            });
        }
        catch { }
    }

    private void WriteHtmlFile()
    {
        Directory.CreateDirectory(WwwDir);
        var bindingsJson = JsonSerializer.Serialize(SpatialWorkspaceProtocol.NormalizeBindings(settings.SpatialGestureMacros));
        var graphJson = SpatialWorkspaceProtocol.SerializeGraph(graph);
        var customJson = SpatialWorkspaceProtocol.SerializeCustomGestures(customGestures);
        var html = SpatialWorkspaceProtocol.BuildSpatialHtml(
            settings.UiLanguage,
            settings.HudTheme,
            settings.SpatialOsControlEnabled,
            settings.SpatialEyeTrackingEnabled,
            bindingsJson,
            graphJson,
            customJson);
        File.WriteAllText(Path.Combine(WwwDir, "index.html"), html, Encoding.UTF8);
    }

    private SpatialGraph LoadGraph()
    {
        try
        {
            if (File.Exists(GraphPath))
            {
                var g = SpatialWorkspaceProtocol.DeserializeGraph(File.ReadAllText(GraphPath, Encoding.UTF8));
                if (g is not null) return g;
            }
        }
        catch (Exception e) { Native.Log("spatial load", e); }
        return SpatialWorkspaceProtocol.DefaultStarterGraph(settings.UiLanguage);
    }

    private static void SaveGraph(SpatialGraph g)
    {
        try
        {
            Directory.CreateDirectory(Settings.Folder);
            var tmp = GraphPath + ".tmp";
            File.WriteAllText(tmp, SpatialWorkspaceProtocol.SerializeGraph(g), Encoding.UTF8);
            File.Move(tmp, GraphPath, overwrite: true);
        }
        catch (Exception e) { Native.Log("spatial save", e); }
    }

    private static List<CustomGestureRule> LoadCustomGestures()
    {
        try
        {
            if (File.Exists(CustomGesturesPath))
                return SpatialWorkspaceProtocol.DeserializeCustomGestures(File.ReadAllText(CustomGesturesPath, Encoding.UTF8));
        }
        catch (Exception e) { Native.Log("spatial gestures load", e); }
        return new List<CustomGestureRule>();
    }

    private static void SaveCustomGestures(IReadOnlyList<CustomGestureRule> rules)
    {
        try
        {
            Directory.CreateDirectory(Settings.Folder);
            var tmp = CustomGesturesPath + ".tmp";
            File.WriteAllText(tmp, SpatialWorkspaceProtocol.SerializeCustomGestures(rules), Encoding.UTF8);
            File.Move(tmp, CustomGesturesPath, overwrite: true);
        }
        catch (Exception e) { Native.Log("spatial gestures save", e); }
    }

    public void Dispose()
    {
        disposing = true;
        open = false;
        try { SaveCurrentBounds(); } catch { }
        try { SaveGraph(graph); } catch { }
        try { web?.Dispose(); } catch { }
        try { host?.Close(); } catch { }
        initGate.Dispose();
    }
}
