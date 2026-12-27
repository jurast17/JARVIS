using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Warm, isolated guest-profile off-screen WebView2 background fetcher for JavaScript-rendered SPAs
/// when static HTTP fetching in <see cref="BackgroundBrowser"/> returns thin/JS-gated HTML.
/// Reuses 1 warm guest tab (separate user-data folder from <see cref="AutonomousBrowser"/> so untrusted
/// URLs never touch logged-in cookies), auto-disposes after 5 minutes idle, waits for DOM readyState
/// instead of a hardcoded 900 ms sleep, and validates EVERY navigation/redirect via <see cref="BackgroundBrowser.IsSafePublicUrl"/>.
/// </summary>
internal static class WebViewFetcher
{
    private static readonly Regex SpaceRx = new(@"\s+", RegexOptions.Compiled);
    private static readonly string GuestUserDataDir = Path.Combine(Settings.LocalFolder, "webview2-guest");
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(5);
    private static readonly SemaphoreSlim FetchGate = new(1, 1);

    private static Window? warmHost;
    private static WebView2? warmWeb;
    private static CoreWebView2Environment? warmEnv;
    private static DispatcherTimer? idleTimer;
    private static DateTimeOffset lastUsedUtc = DateTimeOffset.MinValue;
    private static volatile bool activeFetch;

    public static async Task<IReadOnlyList<string>?> FetchRenderedTextAsync(string url, CancellationToken ct)
    {
        if (!BackgroundBrowser.IsSafePublicUrl(url, out var safe) || safe is null)
            return null;
        var app = Application.Current;
        if (app is null) return null;

        bool acquired = false;
        try
        {
            await FetchGate.WaitAsync(ct).ConfigureAwait(false);
            acquired = true;
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));

        var done = new TaskCompletionSource<IReadOnlyList<string>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = timeout.Token.Register(() => done.TrySetResult(null));

        try
        {
            activeFetch = true;
            _ = app.Dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    var core = await EnsureWarmGuestTabAsync(timeout.Token);
                    if (core is null || timeout.IsCancellationRequested)
                    {
                        done.TrySetResult(null);
                        return;
                    }

                    lastUsedUtc = DateTimeOffset.UtcNow;
                    TryClearGuestCookies(core);

                    var navDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    void OnNavCompleted(object? _, CoreWebView2NavigationCompletedEventArgs e) =>
                        navDone.TrySetResult(e.IsSuccess);

                    core.NavigationCompleted += OnNavCompleted;
                    try
                    {
                        using var navReg = timeout.Token.Register(() => navDone.TrySetResult(false));
                        core.Navigate(safe.AbsoluteUri);
                        var navOk = await navDone.Task;
                        if (!navOk || timeout.IsCancellationRequested)
                        {
                            done.TrySetResult(null);
                            return;
                        }
                    }
                    finally
                    {
                        core.NavigationCompleted -= OnNavCompleted;
                    }

                    // Wait for DOM readyState === 'complete' + short hydration settle (~180-300 ms) instead of 900 ms blind sleep.
                    await WaitForDomReadyAndSettleAsync(core, timeout.Token);
                    if (timeout.IsCancellationRequested)
                    {
                        done.TrySetResult(null);
                        return;
                    }

                    var rawJson = await core.ExecuteScriptAsync("document.body ? document.body.innerText : ''");
                    var text = JsonSerializer.Deserialize<string>(rawJson) ?? "";
                    var cleaned = SpaceRx.Replace(text, " ").Trim();
                    if (cleaned.Length == 0)
                    {
                        done.TrySetResult(null);
                        return;
                    }

                    var capped = Native.Prefix(cleaned, 2400);
                    var chunks = new List<string>();
                    for (int i = 0; i < capped.Length; i += 200)
                        chunks.Add(capped.Substring(i, Math.Min(200, capped.Length - i)));
                    done.TrySetResult(chunks);
                }
                catch (Exception e)
                {
                    Native.Log("webview2 fetch", e);
                    done.TrySetResult(null);
                }
                finally
                {
                    lastUsedUtc = DateTimeOffset.UtcNow;
                    TryResetGuestTabToBlank();
                    activeFetch = false;
                }
            });

            return await done.Task.ConfigureAwait(false);
        }
        finally
        {
            if (acquired) FetchGate.Release();
        }
    }

    /// <summary>Disposes the warm guest WebView2 tab cleanly (safe from any thread).</summary>
    public static void Shutdown()
    {
        var app = Application.Current;
        if (app is null) return;
        try
        {
            _ = app.Dispatcher.BeginInvoke(DisposeWarmTabOnUiThread);
        }
        catch { }
    }

    private static async Task<CoreWebView2?> EnsureWarmGuestTabAsync(CancellationToken ct)
    {
        if (warmWeb?.CoreWebView2 is { } existing)
            return existing;

        DisposeWarmTabOnUiThread();
        Directory.CreateDirectory(GuestUserDataDir);

        var web = new WebView2();
        var host = new Window
        {
            Left = -32000,
            Top = -32000,
            Width = 1280,
            Height = 800,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = false,
            Opacity = 0,
            AllowsTransparency = true,
            Content = web,
        };
        host.Show();

        try
        {
            warmEnv ??= await CoreWebView2Environment.CreateAsync(null, GuestUserDataDir);
            if (ct.IsCancellationRequested)
            {
                try { web.Dispose(); } catch { }
                try { host.Close(); } catch { }
                return null;
            }
            await web.EnsureCoreWebView2Async(warmEnv);
            if (ct.IsCancellationRequested || web.CoreWebView2 is null)
            {
                try { web.Dispose(); } catch { }
                try { host.Close(); } catch { }
                return null;
            }

            var core = web.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsWebMessageEnabled = false;

            // Enforce SSRF protection on EVERY navigation and redirect (initial, HTTP 3xx, JS window.location, meta-refresh).
            core.NavigationStarting += (_, e) =>
            {
                var uri = e.Uri ?? "";
                if (string.Equals(uri, "about:blank", StringComparison.OrdinalIgnoreCase))
                    return;
                if (!BackgroundBrowser.IsSafePublicUrl(uri, out Uri? _))
                    e.Cancel = true;
            };
            core.ProcessFailed += (_, _) => DisposeWarmTabOnUiThread();

            warmHost = host;
            warmWeb = web;
            lastUsedUtc = DateTimeOffset.UtcNow;
            EnsureIdleTimerOnUiThread();
            return core;
        }
        catch
        {
            try { web.Dispose(); } catch { }
            try { host.Close(); } catch { }
            throw;
        }
    }

    private static async Task WaitForDomReadyAndSettleAsync(CoreWebView2 core, CancellationToken ct)
    {
        for (int i = 0; i < 10 && !ct.IsCancellationRequested; i++)
        {
            try
            {
                var stateJson = await core.ExecuteScriptAsync(
                    "JSON.stringify({ready: document.readyState, len: document.body ? document.body.innerText.trim().length : 0})");
                var payload = JsonSerializer.Deserialize<string>(stateJson);
                if (!string.IsNullOrEmpty(payload))
                {
                    using var doc = JsonDocument.Parse(payload);
                    var ready = doc.RootElement.TryGetProperty("ready", out var rEl) ? rEl.GetString() : "";
                    var len = doc.RootElement.TryGetProperty("len", out var lEl) && lEl.TryGetInt32(out var n) ? n : 0;
                    if (string.Equals(ready, "complete", StringComparison.OrdinalIgnoreCase))
                    {
                        // Short idle settle for client-side SPA hydration (~160 ms if content present, ~280 ms if sparse).
                        int settleMs = len >= 120 ? 160 : 280;
                        try { await Task.Delay(settleMs, ct); }
                        catch (OperationCanceledException) { }
                        return;
                    }
                }
            }
            catch { }

            try { await Task.Delay(60, ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    private static void TryClearGuestCookies(CoreWebView2 core)
    {
        try { core.CookieManager.DeleteAllCookies(); } catch { }
    }

    private static void TryResetGuestTabToBlank()
    {
        try
        {
            if (warmWeb?.CoreWebView2 is { } core)
            {
                TryClearGuestCookies(core);
                core.Navigate("about:blank");
            }
        }
        catch { }
    }

    private static void EnsureIdleTimerOnUiThread()
    {
        if (idleTimer is not null) return;
        idleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        idleTimer.Tick += (_, _) =>
        {
            if (!activeFetch && warmWeb is not null && DateTimeOffset.UtcNow - lastUsedUtc >= IdleTimeout)
                DisposeWarmTabOnUiThread();
        };
        idleTimer.Start();
    }

    private static void DisposeWarmTabOnUiThread()
    {
        var w = warmWeb;
        var h = warmHost;
        warmWeb = null;
        warmHost = null;
        try { w?.Dispose(); } catch { }
        try { h?.Close(); } catch { }
        try { idleTimer?.Stop(); idleTimer = null; } catch { }
    }
}
