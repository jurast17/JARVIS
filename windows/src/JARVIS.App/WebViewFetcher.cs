using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Hidden off-screen WebView2 background browser fallback for JavaScript-rendered SPAs
/// when static HTTP fetching in <see cref="BackgroundBrowser"/> returns thin/JS-gated HTML.
/// Strictly enforces public http/https URL validation and cleans up immediately.
/// </summary>
internal static class WebViewFetcher
{
    private static readonly Regex SpaceRx = new(@"\s+", RegexOptions.Compiled);
    private static readonly string UserDataDir = Path.Combine(Settings.LocalFolder, "webview2");

    public static async Task<IReadOnlyList<string>?> FetchRenderedTextAsync(string url, CancellationToken ct)
    {
        if (!BackgroundBrowser.IsSafePublicUrl(url, out var safe) || safe is null)
            return null;
        var app = Application.Current;
        if (app is null) return null;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));

        var done = new TaskCompletionSource<IReadOnlyList<string>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = timeout.Token.Register(() => done.TrySetResult(null));

        _ = app.Dispatcher.BeginInvoke(async () =>
        {
            Window? host = null;
            WebView2? web = null;
            try
            {
                Directory.CreateDirectory(UserDataDir);
                web = new WebView2();
                host = new Window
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

                var env = await CoreWebView2Environment.CreateAsync(null, UserDataDir);
                if (timeout.IsCancellationRequested) return;
                await web.EnsureCoreWebView2Async(env);
                if (timeout.IsCancellationRequested) return;

                var navDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
                web.CoreWebView2.Settings.AreDevToolsEnabled = false;
                web.CoreWebView2.Settings.IsStatusBarEnabled = false;
                web.CoreWebView2.NavigationCompleted += (_, e) => navDone.TrySetResult(e.IsSuccess);
                web.CoreWebView2.Navigate(safe.AbsoluteUri);

                using var navReg = timeout.Token.Register(() => navDone.TrySetResult(false));
                await navDone.Task;
                if (timeout.IsCancellationRequested) return;

                // Brief settle so client-side SPAs hydrate document.body.innerText.
                try { await Task.Delay(900, timeout.Token); }
                catch (OperationCanceledException) { return; }

                var rawJson = await web.CoreWebView2.ExecuteScriptAsync("document.body ? document.body.innerText : ''");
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
                try { web?.Dispose(); } catch { }
                try { host?.Close(); } catch { }
            }
        });

        return await done.Task.ConfigureAwait(false);
    }
}
