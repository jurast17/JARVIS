using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace JARVIS.App;

/// <summary>
/// Zero-dependency native Windows app-context reader (UFO2-style).
/// Gives JARVIS instant structured context for File Explorer (exact folder path &amp; selected files),
/// OBS Studio (local WebSocket v5 availability), and Microsoft Office documents — strictly timeout-guarded.
/// </summary>
internal static class NativeBridge
{
    private const int TimeoutMs = 150;

    public static string? ReadContext(Front front)
    {
        if (front.Hwnd == 0 || string.IsNullOrEmpty(front.Exe)) return null;
        var exe = System.IO.Path.GetFileName(front.Exe).ToLowerInvariant();
        if (exe is not ("explorer.exe" or "obs64.exe" or "winword.exe" or "excel.exe" or "powerpnt.exe"))
            return null;

        try
        {
            var task = Task.Run(() => exe switch
            {
                "explorer.exe" => ReadExplorer(front.Hwnd),
                "obs64.exe" => ReadObs(front.Title),
                "winword.exe" => ReadOffice("Word", front.Title),
                "excel.exe" => ReadOffice("Excel", front.Title),
                "powerpnt.exe" => ReadOffice("PowerPoint", front.Title),
                _ => null,
            });
            return task.Wait(TimeoutMs) ? task.Result : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadExplorer(nint hwnd)
    {
        object? shellObj = null;
        object? windowsObj = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType is null) return null;
            shellObj = Activator.CreateInstance(shellType);
            if (shellObj is null) return null;

            dynamic shell = shellObj;
            windowsObj = shell.Windows();
            dynamic windows = windowsObj;
            int count = (int)windows.Count;
            for (int i = 0; i < count; i++)
            {
                dynamic? win = null;
                try
                {
                    win = windows.Item(i);
                    if (win is null) continue;
                    long winHwnd = Convert.ToInt64(win.HWND);
                    if (winHwnd != (long)hwnd) continue;

                    string path = "";
                    try { path = (string?)win.Document?.Folder?.Self?.Path ?? ""; } catch { }
                    if (string.IsNullOrWhiteSpace(path))
                    {
                        try
                        {
                            var url = (string?)win.LocationURL ?? "";
                            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsFile)
                                path = uri.LocalPath;
                        }
                        catch { }
                    }

                    var selected = new List<string>();
                    try
                    {
                        dynamic? sel = win.Document?.SelectedItems();
                        if (sel is not null)
                        {
                            int selCount = Math.Min(10, (int)sel.Count);
                            for (int s = 0; s < selCount; s++)
                            {
                                dynamic item = sel.Item(s);
                                string name = (string?)item?.Name ?? "";
                                if (name.Length > 0) selected.Add(name);
                                ReleaseCom(item);
                            }
                            ReleaseCom(sel);
                        }
                    }
                    catch { }

                    if (string.IsNullOrWhiteSpace(path) && selected.Count == 0) return null;
                    var selText = selected.Count == 0
                        ? ""
                        : $" | Selected ({selected.Count}): {string.Join(", ", selected)}";
                    return $"Explorer folder: {path}{selText}";
                }
                catch { }
                finally { ReleaseCom(win); }
            }
        }
        catch { }
        finally
        {
            ReleaseCom(windowsObj);
            ReleaseCom(shellObj);
        }
        return null;
    }

    private static string? ReadObs(string title)
    {
        bool wsOpen = false;
        try
        {
            using var tcp = new TcpClient();
            var ar = tcp.BeginConnect("127.0.0.1", 4455, null, null);
            if (ar.AsyncWaitHandle.WaitOne(120) && tcp.Connected)
            {
                tcp.EndConnect(ar);
                wsOpen = true;
            }
        }
        catch { }
        return wsOpen
            ? $"OBS Studio active (WebSocket v5 ready on 127.0.0.1:4455). Window: {title}"
            : null;
    }

    private static string? ReadOffice(string app, string title) =>
        string.IsNullOrWhiteSpace(title) ? null : $"{app} document: {title}";

    private static void ReleaseCom(object? o)
    {
        try
        {
            if (o is not null && Marshal.IsComObject(o))
                Marshal.ReleaseComObject(o);
        }
        catch { }
    }
}
