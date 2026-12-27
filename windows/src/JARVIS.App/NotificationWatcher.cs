using System.IO;
using Microsoft.Data.Sqlite;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Zero-API-key live Windows notification watcher reading <c>wpndatabase.db</c> safely via temp copy
/// only when the DB/WAL write timestamp changes (~0% idle CPU). Works for Telegram, Discord, WhatsApp,
/// Gmail web-push, Outlook, Steam, and every desktop app.
/// </summary>
internal sealed class NotificationWatcher : IDisposable
{
    private static readonly string DbPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Microsoft", "Windows", "Notifications", "wpndatabase.db");

    private readonly object gate = new();
    private readonly List<LiveNotification> recent = new();
    private System.Threading.Timer? timer;
    private long lastStampTicks;
    private long highWaterId;
    private bool seeded;
    private bool running;
    private int busy;

    public int Version { get; private set; }
    public event Action<LiveNotification>? Arrived;
    public event Action? Changed;

    public void Start()
    {
        lock (gate)
        {
            if (running) return;
            running = true;
            timer = new System.Threading.Timer(_ => Poll(), null, 800, 2500);
        }
    }

    public void Stop()
    {
        lock (gate)
        {
            running = false;
            timer?.Dispose();
            timer = null;
        }
    }

    public IReadOnlyList<LiveNotification> Snapshot(int max = 15)
    {
        lock (gate)
            return recent.Take(Math.Max(0, max)).ToList();
    }

    public void Clear()
    {
        lock (gate)
        {
            recent.Clear();
            Version++;
        }
        Changed?.Invoke();
    }

    private void Poll()
    {
        if (Interlocked.Exchange(ref busy, 1) != 0) return;
        try
        {
            if (!File.Exists(DbPath)) return;
            var walPath = DbPath + "-wal";
            var stamp = File.GetLastWriteTimeUtc(DbPath).Ticks
                ^ (File.Exists(walPath) ? File.GetLastWriteTimeUtc(walPath).Ticks : 0);
            if (seeded && stamp == lastStampTicks) return;
            lastStampTicks = stamp;

            var fetched = ReadSnapshotSafe();
            if (fetched.Count == 0 && seeded) return;

            bool changed = false;
            var newlyArrived = new List<LiveNotification>();
            lock (gate)
            {
                if (!running) return;
                if (!seeded)
                {
                    seeded = true;
                    recent.Clear();
                    recent.AddRange(fetched);
                    if (fetched.Count > 0)
                        highWaterId = fetched.Max(n => n.Id);
                    Version++;
                    changed = true;
                }
                else
                {
                    var maxId = highWaterId;
                    foreach (var n in fetched)
                    {
                        if (n.Id > highWaterId)
                        {
                            newlyArrived.Add(n);
                            if (n.Id > maxId) maxId = n.Id;
                        }
                    }
                    highWaterId = maxId;
                    if (newlyArrived.Count > 0)
                    {
                        recent.Clear();
                        recent.AddRange(fetched);
                        Version++;
                        changed = true;
                    }
                }
            }

            if (changed)
                Changed?.Invoke();

            // Cap spoken bursts to at most 3 notifications per poll cycle so reconnect floods never spam TTS.
            foreach (var n in newlyArrived.OrderBy(x => x.Id).TakeLast(3))
                Arrived?.Invoke(n);
        }
        catch (Exception e)
        {
            Native.Log("notif watcher", e);
        }
        finally
        {
            Interlocked.Exchange(ref busy, 0);
        }
    }

    private static List<LiveNotification> ReadSnapshotSafe()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"jarvis-wpn-{Guid.NewGuid():N}");
        var list = new List<LiveNotification>();
        try
        {
            Directory.CreateDirectory(tempDir);
            var tempDb = Path.Combine(tempDir, "wpn.db");
            File.Copy(DbPath, tempDb, overwrite: true);
            foreach (var suffix in new[] { "-wal", "-shm" })
            {
                var src = DbPath + suffix;
                if (File.Exists(src))
                    try { File.Copy(src, tempDb + suffix, overwrite: true); } catch { }
            }

            using var conn = new SqliteConnection($"Data Source={tempDb};Mode=ReadOnly;Pooling=False");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "SELECT n.Id, h.PrimaryId, n.Payload, n.ArrivalTime " +
                "FROM Notification n " +
                "JOIN NotificationHandler h ON n.HandlerId = h.RecordId " +
                "WHERE n.Type = 'toast' " +
                "ORDER BY n.ArrivalTime DESC LIMIT 25";

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var id = reader.GetInt64(0);
                var appId = reader.IsDBNull(1) ? "" : reader.GetString(1);
                string xml = "";
                if (!reader.IsDBNull(2))
                {
                    var val = reader.GetValue(2);
                    xml = val is byte[] bytes ? System.Text.Encoding.UTF8.GetString(bytes) : val?.ToString() ?? "";
                }
                var arrival = reader.IsDBNull(3) ? 0L : reader.GetInt64(3);
                if (NotificationParser.FromRaw(id, appId, xml, arrival) is { } parsed)
                    list.Add(parsed);
            }
        }
        catch { }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
        }
        return list;
    }

    public void Dispose() => Stop();
}
