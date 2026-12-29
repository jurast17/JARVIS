using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using JARVIS.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace JARVIS.App;

/// <summary>
/// Stark Spatial Lab — WebView2-hosted holographic workspace with dual 21-point MediaPipe hand tracking,
/// liquid-glass Obsidian-style mind-map cards, interactive SVG charts, two-hand pull-apart AI expansion,
/// bottom vortex trash, configurable posture macros, OS scroll/zoom/swipe gestures, and optional FaceLandmarker
/// attention tracking. Uses <c>spatial.jarvis.local</c> virtual host mapping so Chromium grants Secure Context
/// webcam access without any local HTTP server.
/// </summary>
internal sealed class SpatialWorkspaceWindow : IDisposable
{
    private const string VirtualHost = "spatial.jarvis.local";
    private const string VirtualOrigin = "https://spatial.jarvis.local/";
    private static readonly string ProfileDir = Path.Combine(Settings.LocalFolder, "spatial-profile");
    private static readonly string WwwDir = Path.Combine(Settings.LocalFolder, "spatial-www");
    private static readonly string GraphPath = Path.Combine(Settings.Folder, "spatial-workspace.json");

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
    private bool ready;
    private bool open;
    private bool compactMode;
    private volatile bool disposing;
    private SpatialGraph graph;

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
        compactMode = compactHud;
        try
        {
            await EnsureReadyAsync().ConfigureAwait(false);
            await ui.InvokeAsync(() =>
            {
                if (host is null || disposing) return;
                ApplyWindowGeometry(compactMode);
                if (!host.IsVisible) host.Show();
                if (!compactMode)
                {
                    host.WindowState = WindowState.Normal;
                    host.Activate();
                }
                open = true;
                _ = PushCompactStateAsync(compactMode);
                _ = PushConfigAsync();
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
            open = false;
            try { host.Hide(); } catch { }
            StateChanged?.Invoke();
        });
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

                    var frame = new Border
                    {
                        BorderThickness = new Thickness(1),
                        BorderBrush = Look.Accent,
                        Background = new SolidColorBrush(Color.FromRgb(0x04, 0x08, 0x11)),
                        Child = web,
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
                        ResizeBorderThickness = new Thickness(6),
                        GlassFrameThickness = new Thickness(0),
                        CornerRadius = new CornerRadius(12),
                    });
                    host.SourceInitialized += (_, _) =>
                    {
                        var hwnd = new WindowInteropHelper(host).Handle;
                        Native.GlassWindow(hwnd, translucent: false);
                    };
                    host.Closing += (_, e) =>
                    {
                        if (!disposing) { e.Cancel = true; HideWorkspace(); }
                    };

                    ApplyWindowGeometry(compactMode);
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

                    // Auto-grant camera strictly to our isolated virtual host origin.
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

    private void ApplyWindowGeometry(bool compact)
    {
        if (host is null) return;
        var wa = SystemParameters.WorkArea;
        if (compact)
        {
            host.Width = 360;
            host.Height = 250;
            host.MinWidth = 280;
            host.MinHeight = 190;
            host.Left = Math.Max(wa.Left + 8, wa.Right - 376);
            host.Top = Math.Max(wa.Top + 8, wa.Bottom - 266);
            host.Topmost = true;
            host.ShowInTaskbar = false;
            host.ShowActivated = false;
        }
        else
        {
            var w = Math.Max(780, Math.Min(1380, wa.Width * 0.90));
            var h = Math.Max(540, Math.Min(880, wa.Height * 0.90));
            host.Width = w;
            host.Height = h;
            host.MinWidth = 640;
            host.MinHeight = 460;
            host.Left = wa.Left + (wa.Width - w) * 0.5;
            host.Top = wa.Top + (wa.Height - h) * 0.5;
            host.Topmost = false;
            host.ShowInTaskbar = true;
            host.ShowActivated = true;
        }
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
                compactMode = !compactMode;
                ApplyWindowGeometry(compactMode);
                _ = PushCompactStateAsync(compactMode);
                StateChanged?.Invoke();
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
                if (nowMs - lastMacroMs < 1200) return;
                if (root.TryGetProperty("gesture", out var geEl) && geEl.ValueKind == JsonValueKind.String)
                {
                    var g = geEl.GetString() ?? "";
                    if (settings.SpatialGestureMacros.TryGetValue(g, out var act) && act != AcousticActions.Off)
                    {
                        lastMacroMs = nowMs;
                        runAction(act);
                    }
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
                if (root.TryGetProperty("delta", out var dEl) && dEl.TryGetInt32(out var delta) && delta != 0)
                {
                    lastZoomMs = nowMs;
                    var pt = Input.Pointer;
                    var dir = delta > 0 ? 1 : -1;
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
        var html = SpatialWorkspaceProtocol.BuildSpatialHtml(
            settings.UiLanguage,
            settings.HudTheme,
            settings.SpatialOsControlEnabled,
            settings.SpatialEyeTrackingEnabled,
            bindingsJson,
            graphJson);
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

    public void Dispose()
    {
        disposing = true;
        open = false;
        try { SaveGraph(graph); } catch { }
        try { web?.Dispose(); } catch { }
        try { host?.Close(); } catch { }
        initGate.Dispose();
    }
}
