using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Safe scoped bridge reusing the user's already-authenticated Antigravity MCP servers and plugins.
/// First attempts direct native JSON-RPC 2.0 calls via <see cref="DirectMcpClient"/> (~50-300 ms);
/// falls back to a warm <c>agy.exe --input-format stream-json</c> worker (with automatic one-shot
/// <c>agy -p</c> fallback) for free-form natural-language tasks and OAuth plugin CLIs.
/// </summary>
internal static class ConnectorBridge
{
    private static readonly string WorkDir = Path.Combine(Settings.LocalFolder, "mcp-work");
    private static readonly SemaphoreSlim WarmGate = new(1, 1);
    private static Process? warmProc;
    private static StreamWriter? warmIn;
    private static StreamReader? warmOut;
    private static string? warmModel;
    private static DateTimeOffset warmLastUsedUtc;
    private static volatile bool warmDirty;
    private static readonly TimeSpan WarmIdleTimeout = TimeSpan.FromMinutes(5);

    public static async Task<string> RunAsync(string connector, string task, string? modelId, CancellationToken ct)
    {
        // Fast path: direct native MCP JSON-RPC 2.0 call for tool discovery or structured tool=<name> {json}.
        try
        {
            if (await DirectMcpClient.TryDirectRunAsync(connector, task, ct).ConfigureAwait(false) is { } direct)
                return FormatConnectorOutput(connector, direct, ConnectorGuidance.IsLongRunningConnector(connector));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e)
        {
            AppLog.Info("mcp-direct", $"fallback connector={connector}: {e.Message}");
        }

        var agy = AntigravitySession.Executable();
        if (agy is null)
            throw new Miss("Antigravity CLI (agy.exe) is not installed, so MCP connectors are unavailable.");

        Directory.CreateDirectory(WorkDir);
        var isLong = ConnectorGuidance.IsLongRunningConnector(connector);
        var hint = ConnectorGuidance.PromptHintFor(connector);
        var maxLines = isLong ? 12 : 6;
        var scopedPrompt =
            $"Use ONLY the connected \"{connector}\" MCP server, plugin CLI, or skill (for Google Workspace plugins like gcalendar/gmail/gdrive/gdocs/gsheets/gslides or github/gh, run the installed plugin CLI directly) to complete this task: {task}. " +
            (hint is not null ? hint + " " : "") +
            $"Do not modify unrelated files or open desktop apps. Return ONLY a concise factual answer (max {maxLines} short lines, include any saved file paths/job IDs/URLs, no markdown fences).";

        var timeoutSec = isLong ? 300 : 45;
        string? output = null;

        // Warm persistent stream-json worker avoids 12-19s cold agy.exe boot on repeated connector calls.
        if (!isLong)
        {
            try
            {
                output = await TryRunWarmAsync(agy, scopedPrompt, modelId, timeoutSec, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e)
            {
                AppLog.Info("mcp-warm", $"fallback to one-shot: {e.Message}");
            }
        }

        output ??= await RunOneShotAsync(agy, connector, scopedPrompt, modelId, timeoutSec, ct).ConfigureAwait(false);
        return FormatConnectorOutput(connector, output, isLong);
    }

    private static async Task<string?> TryRunWarmAsync(string agy, string prompt, string? modelId, int timeoutSec, CancellationToken ct)
    {
        await WarmGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var normalizedModel = (modelId ?? "").Trim();
            if (warmDirty || warmProc is null || warmProc.HasExited || warmIn is null || warmOut is null
                || !string.Equals(warmModel, normalizedModel, StringComparison.Ordinal)
                || DateTimeOffset.UtcNow - warmLastUsedUtc > WarmIdleTimeout)
            {
                StopWarmLocked();
                warmDirty = false;
                var psi = BuildAgyPsi(agy, normalizedModel);
                psi.RedirectStandardInput = true;
                psi.StandardInputEncoding = new UTF8Encoding(false);
                psi.StandardOutputEncoding = new UTF8Encoding(false);
                psi.StandardErrorEncoding = new UTF8Encoding(false);
                psi.ArgumentList.Add("--input-format");
                psi.ArgumentList.Add("stream-json");
                psi.ArgumentList.Add("--output-format");
                psi.ArgumentList.Add("stream-json");
                psi.ArgumentList.Add("--mode");
                psi.ArgumentList.Add("auto");
                psi.ArgumentList.Add("--dangerously-skip-permissions");

                warmProc = Process.Start(psi);
                if (warmProc is null) return null;
                warmProc.ErrorDataReceived += (_, _) => { };
                warmProc.BeginErrorReadLine();
                warmIn = warmProc.StandardInput;
                warmOut = warmProc.StandardOutput;
                warmModel = normalizedModel;
                AppLog.Info("mcp-warm", $"started warm worker pid={warmProc.Id}");
            }

            warmLastUsedUtc = DateTimeOffset.UtcNow;
            var msg = new JsonObject
            {
                ["type"] = "user",
                ["message"] = new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonArray
                    {
                        new JsonObject { ["type"] = "text", ["text"] = prompt },
                    },
                },
            }.ToJsonString();

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSec));

            await warmIn.WriteLineAsync(msg.AsMemory(), timeout.Token).ConfigureAwait(false);
            await warmIn.FlushAsync(timeout.Token).ConfigureAwait(false);

            var sb = new StringBuilder();
            while (true)
            {
                var line = await warmOut.ReadLineAsync(timeout.Token).ConfigureAwait(false);
                if (line is null) throw new Miss("Warm worker closed stream.");
                var trimmed = line.Trim();
                if (trimmed.Length == 0 || !trimmed.StartsWith('{')) continue;

                JsonDocument doc;
                try
                {
                    doc = JsonDocument.Parse(trimmed);
                }
                catch (JsonException)
                {
                    continue;
                }

                using (doc)
                {
                    var root = doc.RootElement;
                    var type = root.TryGetProperty("type", out var tEl) && tEl.ValueKind == JsonValueKind.String ? tEl.GetString() : "";
                    if (type == "result")
                    {
                        var extracted = ExtractResponseText(trimmed);
                        if (!string.IsNullOrWhiteSpace(extracted)) return extracted;
                        return sb.Length > 0 ? sb.ToString().Trim() : null;
                    }
                    if (type == "error")
                    {
                        var errText = ExtractResponseText(trimmed);
                        throw new Miss(errText.Length > 0 ? errText : "Warm worker reported error.");
                    }
                    if (root.TryGetProperty("message", out var msgEl) && msgEl.ValueKind == JsonValueKind.Object
                        && msgEl.TryGetProperty("content", out var contentEl) && contentEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var c in contentEl.EnumerateArray())
                        {
                            if (c.ValueKind == JsonValueKind.Object
                                && c.TryGetProperty("type", out var ctEl) && ctEl.GetString() == "text"
                                && c.TryGetProperty("text", out var txEl) && txEl.GetString() is { Length: > 0 } tx)
                                sb.Append(tx);
                        }
                    }
                }
            }
        }
        catch
        {
            StopWarmLocked();
            warmDirty = false;
            throw;
        }
        finally
        {
            if (warmDirty)
            {
                StopWarmLocked();
                warmDirty = false;
            }
            WarmGate.Release();
        }
    }

    private static async Task<string> RunOneShotAsync(string agy, string connector, string scopedPrompt, string? modelId, int timeoutSec, CancellationToken ct)
    {
        var psi = BuildAgyPsi(agy, modelId);
        psi.ArgumentList.Add("-p");
        psi.ArgumentList.Add(scopedPrompt);
        psi.ArgumentList.Add("--output-format");
        psi.ArgumentList.Add("json");
        psi.ArgumentList.Add("--mode");
        psi.ArgumentList.Add("auto");
        psi.ArgumentList.Add("--dangerously-skip-permissions");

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
        return parsed.Length > 0 ? parsed : (stderr.Length > 0 ? stderr : "Connector returned no data.");
    }

    private static ProcessStartInfo BuildAgyPsi(string agy, string? modelId)
    {
        var psi = new ProcessStartInfo(agy)
        {
            WorkingDirectory = WorkDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        if (!string.IsNullOrWhiteSpace(modelId))
        {
            psi.ArgumentList.Add("--model");
            psi.ArgumentList.Add(modelId.Trim());
        }
        // Only drop GEMINI_API_KEY so agy's own LLM stays on the Antigravity cloud login,
        // while preserving GOOGLE_API_KEY / GOOGLE_APPLICATION_CREDENTIALS / OPENAI_API_KEY / ANTHROPIC_API_KEY
        // so user-configured stdio MCP servers (like youtube) inherit their credentials cleanly.
        foreach (var key in psi.Environment.Keys.ToList())
        {
            if (key.Equals("GEMINI_API_KEY", StringComparison.OrdinalIgnoreCase))
                psi.Environment.Remove(key);
        }
        return psi;
    }

    private static string FormatConnectorOutput(string connector, string output, bool isLong)
    {
        if (output.Contains("needs authentication", StringComparison.OrdinalIgnoreCase)
            || output.Contains("not signed in", StringComparison.OrdinalIgnoreCase))
        {
            AppLog.Info("mcp", $"auth required for connector={connector}");
            output += $"\n[Hint: agy CLI needs a one-time OAuth sign-in for '{connector}'. Open Settings -> 06 Connectors & Live -> Sign in (CLI), or run: apptool jarvis action \"name=auth_connector connector={connector}\"]";
        }
        else if (output.Contains("API key not valid", StringComparison.OrdinalIgnoreCase)
                 || output.Contains("API_KEY_INVALID", StringComparison.OrdinalIgnoreCase))
        {
            AppLog.Info("mcp", $"invalid api key for connector={connector}");
            output += $"\n[Hint: '{connector}' MCP server reported an invalid API key. Check its configured env/key in Antigravity MCP config (`agy mcp list`).]";
        }
        return Native.Prefix(output, isLong ? 2400 : 1200);
    }

    public static void Shutdown()
    {
        DirectMcpClient.ShutdownAll();
        StopWarmWorker();
    }

    private static void StopWarmWorker()
    {
        warmDirty = true;
        if (WarmGate.Wait(1500))
        {
            try
            {
                StopWarmLocked();
                warmDirty = false;
            }
            finally { WarmGate.Release(); }
            return;
        }
        // Timed out while another thread owns WarmGate: NEVER mutate shared fields unlocked.
        // warmDirty=true guarantees the owner recycles the worker under WarmGate on exit.
        AppLog.Info("mcp-warm", "StopWarmWorker timed out waiting for gate; deferred cleanup under lock");
    }

    private static void StopWarmLocked()
    {
        try { warmIn?.Dispose(); } catch { }
        try { warmOut?.Dispose(); } catch { }
        if (warmProc is not null)
        {
            try { if (!warmProc.HasExited) warmProc.Kill(entireProcessTree: true); } catch { }
            try { warmProc.Dispose(); } catch { }
            warmProc = null;
        }
        warmIn = null;
        warmOut = null;
        warmModel = null;
    }

    public static void LaunchPluginAuth(string connectorId, Action? onClosed = null)
    {
        var agy = AntigravitySession.Executable();
        if (agy is null)
        {
            Apps.Shell("https://antigravity.google/");
            return;
        }
        var cleanId = (connectorId ?? "").Trim();
        if (!Safety.ValidateConnectorId(cleanId))
        {
            AppLog.Info("mcp-auth", $"rejected invalid connector id '{Native.Prefix(cleanId, 40)}'");
            return;
        }
        try
        {
            Directory.CreateDirectory(WorkDir);
            var prompt = $"Run the {cleanId} plugin CLI to trigger sign-in and guide me through completing OAuth authentication.";
            var psi = new ProcessStartInfo(agy)
            {
                WorkingDirectory = WorkDir,
                UseShellExecute = false,
                CreateNoWindow = false,
            };
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(prompt);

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
        catch (Exception e) { Native.Log("mcp auth", e); }
    }

    public static void LaunchInstall(string installCommand, Action? onClosed = null)
    {
        var agy = AntigravitySession.Executable();
        if (agy is null)
        {
            Apps.Shell("https://antigravity.google/");
            return;
        }
        var trimmed = (installCommand ?? "").Trim();
        if (trimmed.Length == 0 || trimmed.IndexOfAny(new[] { '&', '|', ';', '<', '>', '`', '\r', '\n' }) >= 0)
        {
            AppLog.Info("mcp-install", "rejected invalid install command");
            return;
        }
        try
        {
            Directory.CreateDirectory(WorkDir);
            var psi = new ProcessStartInfo(agy)
            {
                WorkingDirectory = WorkDir,
                UseShellExecute = false,
                CreateNoWindow = false,
            };
            foreach (var arg in trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                psi.ArgumentList.Add(arg);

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
