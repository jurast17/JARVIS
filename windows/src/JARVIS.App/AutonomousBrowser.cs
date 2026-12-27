using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using JARVIS.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace JARVIS.App;

/// <summary>
/// Persistent off-screen autonomous WebView2 browser with saved logins, numbered DOM control interaction,
/// off-screen PNG screenshots, and 1-click pop-out visibility for manual sign-in.
/// Keeps <c>WindowStyle.None</c> + <c>AllowsTransparency = true</c> permanently so toggling visible/hidden
/// never hits WPF's post-Show transparency restriction.
/// </summary>
internal sealed class AutonomousBrowser : IDisposable
{
    private static readonly string ProfileDir = Path.Combine(Settings.LocalFolder, "browser-profile");
    private static readonly string ShotsDir = Path.Combine(Settings.LocalFolder, "browser-shots");

    private readonly Dispatcher ui;
    private readonly SemaphoreSlim gate = new(1, 1);
    private Window? host;
    private WebView2? web;
    private TextBlock? urlLabel;
    private bool ready;
    private bool disposing;
    private volatile bool visibleToUser;

    public bool IsVisibleToUser => visibleToUser;
    public event Action? StateChanged;

    public AutonomousBrowser(Dispatcher ui) => this.ui = ui;

    public async Task<string> RunToolAsync(string action, string args, CancellationToken ct)
    {
        var act = (action ?? "").Trim().ToLowerInvariant();
        var map = JarvisControlBridge.ParseArgs(args);

        if (act == "hide")
        {
            await ui.InvokeAsync(HideWindow);
            return "Autonomous browser hidden back to background.";
        }
        if (act == "close")
        {
            await CloseAsync();
            return "Autonomous browser closed (profile & logins remain saved).";
        }

        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureReadyAsync(ct).ConfigureAwait(false);

            switch (act)
            {
                case "show":
                    await ui.InvokeAsync(ShowWindow);
                    return "Popped out autonomous browser for manual viewing/sign-in.";

                case "open":
                {
                    var rawUrl = map.TryGetValue("url", out var u) ? u : args.Trim().Trim('"');
                    if (string.IsNullOrWhiteSpace(rawUrl))
                        throw new Miss("Missing url=... parameter for browser open.");
                    if (!rawUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !rawUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                        rawUrl = "https://" + rawUrl;
                    if (!BackgroundBrowser.IsSafePublicUrl(rawUrl, out var safe) || safe is null)
                        throw new Miss("Blocked non-public URL. Autonomous browser only opens public http/https addresses.");
                    await NavigateAsync(safe.AbsoluteUri, ct).ConfigureAwait(false);
                    return await CaptureSnapshotTextAsync(ct).ConfigureAwait(false);
                }

                case "state":
                    return await CaptureSnapshotTextAsync(ct).ConfigureAwait(false);

                case "click":
                {
                    var id = RequireId(map, args);
                    var raw = await ExecScriptAsync(AutonomousBrowserProtocol.BuildClickScript(id), ct).ConfigureAwait(false);
                    if (Unquote(raw) == "not_found")
                        throw new Miss($"Element [{id}] not found. Run apptool browser state to refresh IDs.");
                    await Task.Delay(750, ct).ConfigureAwait(false);
                    return await CaptureSnapshotTextAsync(ct).ConfigureAwait(false);
                }

                case "type":
                {
                    var id = RequireId(map, args);
                    var text = map.TryGetValue("text", out var t) ? t : "";
                    var submit = IsTrue(map, "submit");
                    var raw = await ExecScriptAsync(AutonomousBrowserProtocol.BuildTypeScript(id, text, submit), ct).ConfigureAwait(false);
                    if (Unquote(raw) == "not_found")
                        throw new Miss($"Element [{id}] not found. Run apptool browser state to refresh IDs.");
                    await Task.Delay(submit ? 1000 : 400, ct).ConfigureAwait(false);
                    return await CaptureSnapshotTextAsync(ct).ConfigureAwait(false);
                }

                case "select":
                {
                    var id = RequireId(map, args);
                    var value = map.TryGetValue("value", out var v) ? v : "";
                    var raw = await ExecScriptAsync(AutonomousBrowserProtocol.BuildSelectScript(id, value), ct).ConfigureAwait(false);
                    var res = Unquote(raw);
                    if (res == "not_found") throw new Miss($"Select element [{id}] not found.");
                    if (res == "option_not_found") throw new Miss($"Option '{value}' not found in select [{id}].");
                    await Task.Delay(450, ct).ConfigureAwait(false);
                    return await CaptureSnapshotTextAsync(ct).ConfigureAwait(false);
                }

                case "scroll":
                {
                    var dir = map.TryGetValue("dir", out var d) ? d.Trim().ToLowerInvariant() : "down";
                    var amt = map.TryGetValue("amount", out var a) && int.TryParse(a, out var n) ? Math.Clamp(n, 100, 3000) : 650;
                    var delta = dir == "up" ? -amt : amt;
                    await ExecScriptAsync(AutonomousBrowserProtocol.BuildScrollScript(delta), ct).ConfigureAwait(false);
                    await Task.Delay(350, ct).ConfigureAwait(false);
                    return await CaptureSnapshotTextAsync(ct).ConfigureAwait(false);
                }

                case "extract":
                {
                    map.TryGetValue("selector", out var sel);
                    var max = map.TryGetValue("max", out var m) && int.TryParse(m, out var n) ? Math.Clamp(n, 200, 8000) : 2400;
                    var raw = await ExecScriptAsync(AutonomousBrowserProtocol.BuildExtractTextScript(sel, max), ct).ConfigureAwait(false);
                    var txt = Unquote(raw).Trim();
                    return txt.Length == 0 ? "(no matching text)" : txt;
                }

                case "screenshot":
                {
                    Directory.CreateDirectory(ShotsDir);
                    var outPath = map.TryGetValue("out", out var op) && !string.IsNullOrWhiteSpace(op)
                        ? Path.GetFullPath(Environment.ExpandEnvironmentVariables(op.Trim().Trim('"')))
                        : Path.Combine(ShotsDir, $"browser_{DateTime.Now:yyyyMMdd_HHmmss}.png");
                    var dir = Path.GetDirectoryName(outPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    await CaptureScreenshotAsync(outPath, ct).ConfigureAwait(false);
                    PainterBridge.LastAttachedImagePath = outPath;
                    return $"Saved browser screenshot to {outPath}";
                }

                case "back":
                    await ui.InvokeAsync(() => { if (web?.CoreWebView2?.CanGoBack == true) web.CoreWebView2.GoBack(); });
                    await Task.Delay(700, ct).ConfigureAwait(false);
                    return await CaptureSnapshotTextAsync(ct).ConfigureAwait(false);

                case "forward":
                    await ui.InvokeAsync(() => { if (web?.CoreWebView2?.CanGoForward == true) web.CoreWebView2.GoForward(); });
                    await Task.Delay(700, ct).ConfigureAwait(false);
                    return await CaptureSnapshotTextAsync(ct).ConfigureAwait(false);

                case "reload":
                    await ui.InvokeAsync(() => web?.CoreWebView2?.Reload());
                    await Task.Delay(850, ct).ConfigureAwait(false);
                    return await CaptureSnapshotTextAsync(ct).ConfigureAwait(false);

                default:
                    throw new Miss($"Unknown browser action '{act}'. Use open, state, click, type, select, scroll, extract, screenshot, back, forward, reload, show, hide, or close.");
            }
        }
        finally
        {
            gate.Release();
        }
    }

    public void ShowWindow()
    {
        if (host is null)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await gate.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        await EnsureReadyAsync(CancellationToken.None).ConfigureAwait(false);
                        await ui.InvokeAsync(ApplyShow);
                    }
                    finally { gate.Release(); }
                }
                catch (Exception e) { Native.Log("browser show", e); }
            });
            return;
        }
        ApplyShow();
    }

    private void ApplyShow()
    {
        if (host is null) return;
        host.Left = Math.Max(20, (SystemParameters.PrimaryScreenWidth - host.Width) * 0.5);
        host.Top = Math.Max(20, (SystemParameters.PrimaryScreenHeight - host.Height) * 0.5);
        host.Opacity = 1;
        host.ShowInTaskbar = true;
        host.ShowActivated = true;
        host.Show();
        host.Activate();
        visibleToUser = true;
        StateChanged?.Invoke();
    }

    public void HideWindow()
    {
        if (host is null) return;
        host.Left = -32000;
        host.Top = -32000;
        host.Opacity = 0;
        host.ShowInTaskbar = false;
        host.ShowActivated = false;
        visibleToUser = false;
        StateChanged?.Invoke();
    }

    private async Task EnsureReadyAsync(CancellationToken ct)
    {
        if (ready && web?.CoreWebView2 is not null && host is not null) return;

        var initDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = ui.BeginInvoke(async () =>
        {
            try
            {
                if (ready && web?.CoreWebView2 is not null && host is not null)
                {
                    initDone.TrySetResult(true);
                    return;
                }
                Directory.CreateDirectory(ProfileDir);
                web = new WebView2();
                urlLabel = new TextBlock
                {
                    Text = "about:blank",
                    FontFamily = Look.Mono,
                    FontSize = 11,
                    Foreground = Look.Soft,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(10, 0, 10, 0),
                };

                var bar = new DockPanel { LastChildFill = true, Margin = new Thickness(8, 6, 8, 6), Cursor = Cursors.SizeAll };
                var navBtns = new StackPanel { Orientation = Orientation.Horizontal };
                var backBtn = new Button { Content = "◀", Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 4, 0) };
                backBtn.Click += (_, _) => { if (web?.CoreWebView2?.CanGoBack == true) web.CoreWebView2.GoBack(); };
                var fwdBtn = new Button { Content = "▶", Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 4, 0) };
                fwdBtn.Click += (_, _) => { if (web?.CoreWebView2?.CanGoForward == true) web.CoreWebView2.GoForward(); };
                var relBtn = new Button { Content = "↻", Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 6, 0) };
                relBtn.Click += (_, _) => web?.CoreWebView2?.Reload();
                navBtns.Children.Add(backBtn);
                navBtns.Children.Add(fwdBtn);
                navBtns.Children.Add(relBtn);
                DockPanel.SetDock(navBtns, Dock.Left);

                var hideBtn = new Button { Content = L.T("Hide to Background", "Сховати у фон"), Padding = new Thickness(10, 3, 10, 3), BorderBrush = Look.Accent };
                hideBtn.Click += (_, _) => HideWindow();
                DockPanel.SetDock(hideBtn, Dock.Right);

                bar.Children.Add(navBtns);
                bar.Children.Add(hideBtn);
                bar.Children.Add(urlLabel);
                bar.MouseLeftButtonDown += (_, e) =>
                {
                    if (visibleToUser && e.ButtonState == MouseButtonState.Pressed)
                        try { host?.DragMove(); } catch { }
                };

                var layout = new DockPanel { LastChildFill = true };
                var topChrome = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(0xEE, 0x07, 0x10, 0x1D)),
                    BorderBrush = Look.Line,
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Child = bar,
                };
                DockPanel.SetDock(topChrome, Dock.Top);
                layout.Children.Add(topChrome);
                layout.Children.Add(web);

                var frame = new HudGlassCard
                {
                    CornerRadius = new CornerRadius(12),
                    BorderThickness = new Thickness(1),
                    BorderBrush = Look.Accent,
                    Background = new SolidColorBrush(Color.FromRgb(0x06, 0x0C, 0x16)),
                    Child = layout,
                };

                host = new Window
                {
                    Title = "J.A.R.V.I.S // Autonomous Browser",
                    Left = -32000,
                    Top = -32000,
                    Width = 1220,
                    Height = 820,
                    WindowStyle = WindowStyle.None,
                    AllowsTransparency = true,
                    Background = Brushes.Transparent,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Opacity = 0,
                    Content = frame,
                };
                host.Closing += (_, e) =>
                {
                    if (!disposing) { e.Cancel = true; HideWindow(); }
                };
                host.Show();

                var env = await CoreWebView2Environment.CreateAsync(null, ProfileDir);
                await web.EnsureCoreWebView2Async(env);
                web.CoreWebView2.Settings.AreDevToolsEnabled = false;
                web.CoreWebView2.Settings.IsStatusBarEnabled = false;
                web.CoreWebView2.SourceChanged += (_, _) =>
                {
                    if (urlLabel is not null && web?.CoreWebView2 is not null)
                        urlLabel.Text = web.CoreWebView2.Source;
                };
                ready = true;
                initDone.TrySetResult(true);
            }
            catch (Exception e)
            {
                initDone.TrySetException(e);
            }
        });

        using var reg = ct.Register(() => initDone.TrySetCanceled(ct));
        await initDone.Task.ConfigureAwait(false);
    }

    private async Task NavigateAsync(string url, CancellationToken ct)
    {
        var navDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        using var reg = timeout.Token.Register(() => navDone.TrySetResult(false));

        EventHandler<CoreWebView2NavigationCompletedEventArgs>? handler = null;
        await ui.InvokeAsync(() =>
        {
            if (web?.CoreWebView2 is null) { navDone.TrySetResult(false); return; }
            handler = (_, e) => navDone.TrySetResult(e.IsSuccess);
            web.CoreWebView2.NavigationCompleted += handler;
            web.CoreWebView2.Navigate(url);
        });

        try
        {
            await navDone.Task.ConfigureAwait(false);
        }
        finally
        {
            if (handler is not null)
                await ui.InvokeAsync(() => { if (web?.CoreWebView2 is not null) web.CoreWebView2.NavigationCompleted -= handler; });
        }

        // Brief SPA hydration settle.
        try { await Task.Delay(700, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
    }

    private async Task<string> ExecScriptAsync(string script, CancellationToken ct)
    {
        var op = await ui.InvokeAsync(() =>
        {
            if (web?.CoreWebView2 is null)
                return Task.FromResult("");
            return web.CoreWebView2.ExecuteScriptAsync(script);
        });
        return await op.WaitAsync(ct).ConfigureAwait(false);
    }

    private async Task<string> CaptureSnapshotTextAsync(CancellationToken ct)
    {
        var raw = await ExecScriptAsync(AutonomousBrowserProtocol.BuildDomExtractScript(), ct).ConfigureAwait(false);
        var snap = AutonomousBrowserProtocol.ParseSnapshotJson(raw);
        return snap is null ? "Browser ready (no readable DOM yet)." : AutonomousBrowserProtocol.FormatSnapshot(snap);
    }

    private async Task CaptureScreenshotAsync(string outPath, CancellationToken ct)
    {
        await ui.InvokeAsync(async () =>
        {
            if (web?.CoreWebView2 is null) return;
            using var fs = File.Create(outPath);
            await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
        }).Task.Unwrap().WaitAsync(ct).ConfigureAwait(false);
    }

    private async Task CloseAsync()
    {
        await ui.InvokeAsync(() =>
        {
            disposing = true;
            ready = false;
            visibleToUser = false;
            try { web?.Dispose(); } catch { }
            try { host?.Close(); } catch { }
            web = null;
            host = null;
            disposing = false;
            StateChanged?.Invoke();
        });
    }

    private static int RequireId(Dictionary<string, string> map, string raw)
    {
        if (map.TryGetValue("id", out var s) && int.TryParse(s.TrimStart('#'), out var n) && n > 0) return n;
        if (int.TryParse(raw.Trim().Trim('#'), out var bare) && bare > 0) return bare;
        throw new Miss("Missing numeric element id=... (run apptool browser state first).");
    }

    private static bool IsTrue(Dictionary<string, string> map, string key) =>
        map.TryGetValue(key, out var v) && v.Trim().ToLowerInvariant() is "true" or "1" or "yes";

    private static string Unquote(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var t = raw.Trim();
        if (t.StartsWith('"'))
        {
            try { return JsonSerializer.Deserialize<string>(t) ?? t; }
            catch { return t.Trim('"'); }
        }
        return t;
    }

    public void Dispose()
    {
        disposing = true;
        ready = false;
        try
        {
            ui.Invoke(() =>
            {
                try { web?.Dispose(); } catch { }
                try { host?.Close(); } catch { }
                web = null;
                host = null;
            });
        }
        catch { }
        gate.Dispose();
    }
}
