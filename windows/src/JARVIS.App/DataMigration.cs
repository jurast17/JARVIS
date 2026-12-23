using System.IO;

namespace JARVIS.App;

/// <summary>
/// One-time, zero-data-loss migration from legacy <c>OsmoDiveAntigravity</c> data folders to <c>JARVIS</c>.
/// Copies <c>settings.json</c>/<c>memory.json</c>/<c>muted-audio.json</c> only when absent in the target,
/// and moves the large <c>models/</c> directory instantaneously on the same drive so nothing needs re-downloading.
/// </summary>
internal static class DataMigration
{
    private const string LegacyFolderName = "OsmoDiveAntigravity";

    public static void EnsureMigrated()
    {
        try
        {
            var oldRoaming = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), LegacyFolderName);
            var newRoaming = Settings.Folder;
            if (Directory.Exists(oldRoaming))
            {
                Directory.CreateDirectory(newRoaming);
                CopyFileIfMissing(Path.Combine(oldRoaming, "settings.json"), Path.Combine(newRoaming, "settings.json"));
                CopyFileIfMissing(Path.Combine(oldRoaming, "memory.json"), Path.Combine(newRoaming, "memory.json"));
                var oldPlaybooks = Path.Combine(oldRoaming, "playbooks");
                if (Directory.Exists(oldPlaybooks))
                    CopyDirectoryMissing(oldPlaybooks, Path.Combine(newRoaming, "playbooks"));
            }

            var oldLocal = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), LegacyFolderName);
            var newLocal = Settings.LocalFolder;
            if (Directory.Exists(oldLocal))
            {
                Directory.CreateDirectory(newLocal);
                CopyFileIfMissing(Path.Combine(oldLocal, "muted-audio.json"), Path.Combine(newLocal, "muted-audio.json"));

                var oldModels = Path.Combine(oldLocal, "models");
                var newModels = Path.Combine(newLocal, "models");
                if (Directory.Exists(oldModels))
                {
                    if (!Directory.Exists(newModels))
                    {
                        try { Directory.Move(oldModels, newModels); }
                        catch { MoveMissingFiles(oldModels, newModels); }
                    }
                    else
                    {
                        // Merge into an existing models folder (e.g. older format) without overwriting newer files.
                        MoveMissingFiles(oldModels, newModels);
                    }
                }
            }
        }
        catch
        {
            // Migration is best-effort and must never block app launch.
        }
    }

    private static void MoveMissingFiles(string srcDir, string dstDir)
    {
        try
        {
            Directory.CreateDirectory(dstDir);
            foreach (var file in Directory.GetFiles(srcDir))
            {
                var dst = Path.Combine(dstDir, Path.GetFileName(file));
                if (File.Exists(dst)) continue;
                try { File.Move(file, dst); }
                catch { CopyFileIfMissing(file, dst); }
            }
            foreach (var sub in Directory.GetDirectories(srcDir))
                MoveMissingFiles(sub, Path.Combine(dstDir, Path.GetFileName(sub)));
        }
        catch { }
    }

    private static void CopyFileIfMissing(string src, string dst)
    {
        try
        {
            if (File.Exists(src) && !File.Exists(dst))
                File.Copy(src, dst, overwrite: false);
        }
        catch { }
    }

    private static void CopyDirectoryMissing(string srcDir, string dstDir)
    {
        try
        {
            Directory.CreateDirectory(dstDir);
            foreach (var file in Directory.GetFiles(srcDir))
                CopyFileIfMissing(file, Path.Combine(dstDir, Path.GetFileName(file)));
            foreach (var sub in Directory.GetDirectories(srcDir))
                CopyDirectoryMissing(sub, Path.Combine(dstDir, Path.GetFileName(sub)));
        }
        catch { }
    }
}
