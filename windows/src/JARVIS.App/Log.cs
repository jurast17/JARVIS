using System.IO;
using System.Text;

namespace JARVIS.App;

/// <summary>
/// %LOCALAPPDATA%\JARVIS\logs\app.log: what failed and where (type, message, stack). It never holds what the owner
/// said or typed. At 1 MB it moves to app.1.log and starts again, so it never grows past about 2 MB.
/// </summary>
internal static class AppLog
{
    private static readonly object Gate = new();
    private const long Most = 1_000_000;

    public static string Folder => Path.Combine(Settings.LocalFolder, "logs");
    public static string FilePath => Path.Combine(Folder, "app.log");

    public static void Info(string what, string text) => Write($"{what}: {Clip(text, 600)}");

    public static void Error(string what, Exception e)
    {
        var sb = new StringBuilder();
        sb.Append(what).Append(": ").Append(e.GetType().FullName).Append(": ").Append(Clip(e.Message, 300));
        for (var inner = e.InnerException; inner is not null; inner = inner.InnerException)
            sb.Append(" <- ").Append(inner.GetType().FullName).Append(": ").Append(Clip(inner.Message, 200));
        if (e.StackTrace is { Length: > 0 } stack) sb.Append('\n').Append(stack);
        Write(sb.ToString());
    }

    private static string Clip(string s, int n) => s.Length <= n ? s : s[..n] + "...";

    private static void Write(string line)
    {
        System.Diagnostics.Debug.WriteLine("JARVIS " + line);
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Folder);
                var file = new FileInfo(FilePath);
                if (file.Exists && file.Length > Most) File.Move(FilePath, Path.Combine(Folder, "app.1.log"), true);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.CurrentManagedThreadId}] {line}\n");
            }
        }
        catch (Exception) { /* A log that cannot be written must never break the app. */ }
    }
}
