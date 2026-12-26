using System.Diagnostics;
using System.IO;
using System.Text.Json;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Safe scoped bridge reusing the user's already-authenticated Antigravity MCP servers and plugins.
/// Runs a short-lived <c>agy -p</c> worker with API-key env vars dropped (100% cloud login).
/// </summary>
internal static class ConnectorBridge
{
    private static readonly string WorkDir = Path.Combine(Settings.LocalFolder, "mcp-work");

    public static async Task<string> RunAsync(string connector, string task, string? modelId, CancellationToken ct)
    {
        var agy = AntigravitySession.Executable();
        if (agy is null)
            throw new Miss("Antigravity CLI (agy.exe) is not installed, so MCP connectors are unavailable.");

        Directory.CreateDirectory(WorkDir);
        var isLong = ConnectorGuidance.IsLongRunningConnector(connector);
        var hint = ConnectorGuidance.PromptHintFor(connector);
        var maxLines = isLong ? 12 : 6;
        var scopedPrompt =
            $"Use ONLY the connected \"{connector}\" MCP server or plugin to complete this task: {task}. " +
            (hint is not null ? hint + " " : "") +
            $"Do not modify unrelated files or open desktop apps. Return ONLY a concise factual answer (max {maxLines} short lines, include any saved file paths/job IDs/URLs, no markdown fences).";

        var psi = new ProcessStartInfo(agy)
        {
            WorkingDirectory = WorkDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-p");
        psi.ArgumentList.Add(scopedPrompt);
        psi.ArgumentList.Add("--output-format");
        psi.ArgumentList.Add("json");
        psi.ArgumentList.Add("--mode");
        psi.ArgumentList.Add("auto");
        psi.ArgumentList.Add("--dangerously-skip-permissions");
        if (!string.IsNullOrWhiteSpace(modelId))
        {
            psi.ArgumentList.Add("--model");
            psi.ArgumentList.Add(modelId.Trim());
        }

        // Preserve zero-API-key cloud boundary: strip ambient API keys from child env.
        foreach (var key in psi.Environment.Keys.ToList())
        {
            if (AntigravitySession.Drops(key))
                psi.Environment.Remove(key);
        }

        var timeoutSec = isLong ? 300 : 45;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSec));

        using var proc = Process.Start(psi) ?? throw new Miss("Could not start Antigravity MCP worker.");
        AppLog.Info("mcp", $"running connector={connector} pid={proc.Id}");
        var outTask = proc.StandardOutput.ReadToEndAsync(timeout.Token);
        var errTask = proc.StandardError.ReadToEndAsync(timeout.Token);

        try
        {
            await proc.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            if (ct.IsCancellationRequested) throw;
            throw new Miss($"The {connector} connector timed out after {timeoutSec} seconds.");
        }

        var stdout = (await outTask.ConfigureAwait(false)).Trim();
        var stderr = (await errTask.ConfigureAwait(false)).Trim();
        if (proc.ExitCode != 0 && stdout.Length == 0)
        {
            var reason = Native.Prefix(stderr.Replace('\r', ' ').Replace('\n', ' '), 180);
            throw new Miss($"Connector {connector} failed: {(reason.Length > 0 ? reason : $"exit {proc.ExitCode}")}");
        }

        var parsed = ExtractResponseText(stdout);
        AppLog.Info("mcp", $"done connector={connector} chars={parsed.Length}");
        return Native.Prefix(parsed.Length > 0 ? parsed : (stderr.Length > 0 ? stderr : "Connector returned no data."), isLong ? 2400 : 1200);
    }

    public static void LaunchInstall(string installCommand, Action? onClosed = null)
    {
        var agy = AntigravitySession.Executable();
        if (agy is null)
        {
            Apps.Shell("https://antigravity.google/");
            return;
        }
        if (string.IsNullOrWhiteSpace(installCommand)) return;
        try
        {
            var psi = new ProcessStartInfo("cmd.exe", $"/c \"\"{agy}\" {installCommand} & echo. & echo Finished. You can close this window. & pause\"")
            {
                UseShellExecute = true,
            };
            var proc = Process.Start(psi);
            if (proc is not null && onClosed is not null)
            {
                _ = Task.Run(async () =>
                {
                    try { await proc.WaitForExitAsync().ConfigureAwait(false); } catch { }
                    onClosed();
                });
            }
        }
        catch (Exception e) { Native.Log("mcp install", e); }
    }

    private static string ExtractResponseText(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            foreach (var field in new[] { "result", "response", "text", "output", "message" })
            {
                if (root.TryGetProperty(field, out var el) && el.ValueKind == JsonValueKind.String)
                {
                    var val = el.GetString()?.Trim();
                    if (!string.IsNullOrEmpty(val)) return val;
                }
            }
        }
        catch { }
        return raw;
    }
}
