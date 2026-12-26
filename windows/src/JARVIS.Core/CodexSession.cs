using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;

namespace JARVIS.Core;

/// <summary>
/// Wraps OpenAI GPT Codex CLI (<c>codex.exe</c> / <c>codex.cmd</c>) on the owner's ChatGPT Codex subscription login.
/// Strips API-key environment variables so it never bills an ambient <c>OPENAI_API_KEY</c>.
/// </summary>
public sealed class CodexSession : IBrain, IDisposable
{
    public const string DefaultFastModel = "auto";
    public const string DefaultStrongModel = "auto";

    public const string InstallText =
        "GPT Codex CLI is not installed. Run: npm install -g @openai/codex && codex login";
    public const string SignInText =
        "Sign in to GPT Codex first: run 'codex login' in a terminal.";

    public static readonly string[] Drops = { "OPENAI_API_KEY", "OPENAI_BASE_URL" };

    private sealed record Exchange(string Turn, string Reply);

    private readonly object gate = new();
    private readonly string model;
    private readonly string folder;
    private readonly string system;
    private readonly string? executableOverride;
    private readonly List<Exchange> history = new();
    private Process? activeProcess;

    public string Model => model;

    public CodexSession(string model, string folder, IEnumerable<string>? apps = null, string? executable = null)
    {
        this.model = string.IsNullOrWhiteSpace(model) ? DefaultFastModel : model.Trim();
        this.folder = folder;
        executableOverride = executable;
        system = Prompt.Instructions(apps ?? Array.Empty<string>());
    }

    /// <summary>Candidate paths for the Codex CLI on Windows, checked in priority order.</summary>
    public static List<string> Candidates(string? userProfile, string? localAppData, string? appData, string? pathEnv, char separator = ';')
    {
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(appData))
        {
            list.Add(Path.Combine(appData, "npm", "codex.cmd"));
            list.Add(Path.Combine(appData, "npm", "codex.exe"));
        }
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            list.Add(Path.Combine(localAppData, "Programs", "codex", "codex.exe"));
        }
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            list.Add(Path.Combine(userProfile, ".codex", "bin", "codex.exe"));
        }
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var raw in pathEnv.Split(separator, StringSplitOptions.RemoveEmptyEntries))
            {
                var dir = raw.Trim().Trim('"');
                if (dir.Length == 0) continue;
                list.Add(Path.Combine(dir, "codex.exe"));
                list.Add(Path.Combine(dir, "codex.cmd"));
            }
        }
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static string? Locate(string? userProfile, string? localAppData, string? appData, string? pathEnv, Func<string, bool> exists, char separator = ';') =>
        Candidates(userProfile, localAppData, appData, pathEnv, separator).FirstOrDefault(exists);

    public static string? Executable()
    {
        var envOverride = Environment.GetEnvironmentVariable("JARVIS_CODEX");
        if (!string.IsNullOrWhiteSpace(envOverride) && File.Exists(envOverride))
            return envOverride;

        var profile = Environment.GetEnvironmentVariable("USERPROFILE");
        if (string.IsNullOrEmpty(profile)) profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (string.IsNullOrEmpty(local)) local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appData = Environment.GetEnvironmentVariable("APPDATA");
        if (string.IsNullOrEmpty(appData)) appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Locate(profile, local, appData, Environment.GetEnvironmentVariable("PATH"), File.Exists, Path.PathSeparator);
    }

    public void Warm() { }

    public void Forget()
    {
        lock (gate) history.Clear();
    }

    public void Stop()
    {
        Process? proc;
        lock (gate)
        {
            proc = activeProcess;
            activeProcess = null;
        }
        Kill(proc);
    }

    public void Dispose() => Stop();

    private static void Kill(Process? p)
    {
        if (p is null) return;
        try { if (!p.HasExited) p.Kill(true); } catch { }
        try { p.Dispose(); } catch { }
    }

    public async IAsyncEnumerable<string> Lines(string turn, Glimpse? picture = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var exe = executableOverride ?? Executable();
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            throw new BrainError(InstallText);

        var channel = Channel.CreateUnbounded<string>();
        _ = Task.Run(async () =>
        {
            string? tempImage = null;
            Process? proc = null;
            try
            {
                Directory.CreateDirectory(folder);
                if (picture is not null)
                {
                    tempImage = Path.Combine(folder, $"codex-{Guid.NewGuid():N}.jpg");
                    await File.WriteAllBytesAsync(tempImage, picture.Jpeg, cancellationToken).ConfigureAwait(false);
                }

                var args = new StringBuilder();
                args.Append("exec --skip-git-repo-check --sandbox read-only --ephemeral --ignore-user-config --web-search disabled -c approval_policy=never --color never");
                if (!string.IsNullOrWhiteSpace(model) && !string.Equals(model, "auto", StringComparison.OrdinalIgnoreCase))
                {
                    args.Append(" --model ");
                    args.Append(QuoteArg(model));
                }
                if (tempImage is not null)
                {
                    args.Append(" -i ");
                    args.Append(QuoteArg(tempImage));
                }
                args.Append(" -");

                var isCmd = exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
                            || exe.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

                var psi = new ProcessStartInfo
                {
                    FileName = isCmd ? "cmd.exe" : exe,
                    Arguments = isCmd ? $"/c \"\"{exe}\" {args}\"" : args.ToString(),
                    WorkingDirectory = folder,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardInputEncoding = new UTF8Encoding(false),
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };

                foreach (var key in Drops)
                    psi.Environment.Remove(key);

                proc = new Process { StartInfo = psi };
                lock (gate) activeProcess = proc;

                if (!proc.Start())
                    throw new BrainError("Could not launch GPT Codex CLI.");

                using var cancelReg = cancellationToken.Register(() => Kill(proc));

                var prompt = BuildPrompt(turn);
                await proc.StandardInput.WriteAsync(prompt.AsMemory(), cancellationToken).ConfigureAwait(false);
                await proc.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
                proc.StandardInput.Close();

                var stderrSb = new StringBuilder();
                var errTask = Task.Run(async () =>
                {
                    try
                    {
                        while (await proc.StandardError.ReadLineAsync(CancellationToken.None).ConfigureAwait(false) is { } el)
                        {
                            if (stderrSb.Length < 2000) stderrSb.AppendLine(el);
                        }
                    }
                    catch { }
                }, CancellationToken.None);

                var replyFilter = new Reply();
                var collected = new StringBuilder();
                var lineCount = 0;

                while (await proc.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
                {
                    foreach (var clean in replyFilter.Add(line + "\n"))
                    {
                        lineCount++;
                        collected.AppendLine(clean);
                        channel.Writer.TryWrite(clean);
                    }
                }
                foreach (var clean in replyFilter.End())
                {
                    lineCount++;
                    collected.AppendLine(clean);
                    channel.Writer.TryWrite(clean);
                }

                await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                await errTask.ConfigureAwait(false);

                if (proc.ExitCode != 0 && lineCount == 0)
                {
                    var err = stderrSb.ToString().Trim();
                    if (err.Contains("login", StringComparison.OrdinalIgnoreCase)
                        || err.Contains("auth", StringComparison.OrdinalIgnoreCase)
                        || err.Contains("unauthorized", StringComparison.OrdinalIgnoreCase)
                        || err.Contains("401", StringComparison.OrdinalIgnoreCase))
                        throw new BrainError(SignInText);
                    var lines = err.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    var errLine = lines.LastOrDefault(l => l.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase));
                    var snippet = errLine ?? string.Join(" ", lines.TakeLast(2));
                    if (snippet.Length > 260) snippet = snippet[..260];
                    throw new BrainError(snippet.Length == 0
                        ? $"GPT Codex exited with code {proc.ExitCode}."
                        : $"GPT Codex error ({proc.ExitCode}): {snippet}");
                }

                if (collected.Length > 0)
                {
                    lock (gate)
                    {
                        history.Add(new Exchange(turn, collected.ToString().Trim()));
                        while (history.Count > 4) history.RemoveAt(0);
                    }
                }

                channel.Writer.TryComplete();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                channel.Writer.TryComplete(new OperationCanceledException(cancellationToken));
            }
            catch (Exception e)
            {
                channel.Writer.TryComplete(e);
            }
            finally
            {
                lock (gate)
                {
                    if (ReferenceEquals(activeProcess, proc)) activeProcess = null;
                }
                Kill(proc);
                if (tempImage is not null)
                {
                    try { File.Delete(tempImage); } catch { }
                }
            }
        }, CancellationToken.None);

        await foreach (var line in channel.Reader.ReadAllAsync(CancellationToken.None))
            yield return line;
    }

    private string BuildPrompt(string turn)
    {
        var sb = new StringBuilder();
        sb.AppendLine(system);
        sb.AppendLine();
        List<Exchange> recent;
        lock (gate) recent = history.ToList();
        if (recent.Count > 0)
        {
            sb.AppendLine("Recent conversation context:");
            foreach (var ex in recent)
            {
                sb.Append("User turn:\n").AppendLine(ex.Turn);
                sb.Append("Assistant reply:\n").AppendLine(ex.Reply);
                sb.AppendLine("---");
            }
            sb.AppendLine();
        }
        sb.AppendLine(turn);
        return sb.ToString();
    }

    private static string QuoteArg(string arg) =>
        arg.Contains(' ') || arg.Contains('"') ? "\"" + arg.Replace("\"", "\\\"") + "\"" : arg;
}
