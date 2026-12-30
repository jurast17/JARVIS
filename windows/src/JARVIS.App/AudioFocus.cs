using System.IO;
using System.Text.Json;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Whispr Flow-style per-app audio muter powered by Windows Core Audio (WASAPI AudioSessionManager).
/// Instantly mutes all other PC audio sessions (music, browsers, games) while keeping J.A.R.V.I.S.'s
/// own spoken output 100% audible, respects manual unmutes in Windows Settings, always unmutes on
/// app closure, and recovers leftover muted apps automatically if a previous run was force-killed.
/// </summary>
internal sealed class AudioFocus : IDisposable
{
    private sealed class Ledger
    {
        public string[] InstanceKeys { get; set; } = Array.Empty<string>();
        public string[] GroupKeys { get; set; } = Array.Empty<string>();
    }

    private static readonly string LedgerPath = Path.Combine(Settings.LocalFolder, "muted-audio.json");
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = false };

    private readonly object gate = new();
    private readonly object comGate = new();
    private readonly AudioFocusState state = new();
    private readonly HashSet<string> seenInstanceKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> mutedInstanceKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> mutedGroupKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly int selfPid = Environment.ProcessId;
    private System.Threading.Timer? watchTimer;
    private string? cachedCallApp;
    private long cachedCallAt;
    private bool disposed;

    private static readonly HashSet<string> IgnoredCaptureExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "audiodg", "svchost", "system", "idle", "explorer", "searchhost", "startmenuexperiencehost",
        "nvidia broadcast", "nvcontainer", "speechruntime",
        "obs64", "obs32", "obs", "streamlabs", "streamlabs obs", "xsplit",
        "voicemeeter", "voicemeeterpro", "voicemeeter8", "audacity",
        "javaw", "java", "minecraft", "minecraft.windows",
        "gamebar", "xboxgamebar", "amdsoftware", "geforceexperience",
    };

    /// <summary>Returns the name of another running app actively capturing microphone audio (e.g. Discord, Zoom, Telegram), or null.</summary>
    public string? ActiveExternalMicApp()
    {
        var now = Environment.TickCount64;
        if (now - Volatile.Read(ref cachedCallAt) < 1500)
            return Volatile.Read(ref cachedCallApp);
        string? found = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
            foreach (var device in devices)
            {
                try
                {
                    var sessions = device.AudioSessionManager.Sessions;
                    for (int i = 0; i < sessions.Count; i++)
                    {
                        AudioSessionControl? session = null;
                        try
                        {
                            session = sessions[i];
                            if (session.State != AudioSessionState.AudioSessionStateActive) continue;
                            var pid = (int)session.GetProcessID;
                            if (pid <= 4 || pid == selfPid) continue;
                            var exe = Path.GetFileNameWithoutExtension(Front.ExePathOf(pid) ?? "");
                            if (!string.IsNullOrWhiteSpace(exe) && !IgnoredCaptureExes.Contains(exe))
                            {
                                found = exe;
                                break;
                            }
                        }
                        catch { }
                        finally { try { session?.Dispose(); } catch { } }
                    }
                    if (found is not null) break;
                }
                catch { }
                finally { try { device.Dispose(); } catch { } }
            }
        }
        catch { found = null; }
        Volatile.Write(ref cachedCallApp, found);
        Volatile.Write(ref cachedCallAt, now);
        return found;
    }

    public event Action? Changed;

    public AudioFocus()
    {
        RecoverLeftoverLedger();
    }

    public bool IsManualMuted { get { lock (gate) return state.IsManualMuted; } }
    public bool IsVoiceMuted { get { lock (gate) return state.IsVoiceMuted; } }
    public bool IsMutingOthers { get { lock (gate) return state.IsMutingOthers; } }

    public void SetVoiceMute(bool on)
    {
        bool shouldSweep;
        lock (gate)
        {
            if (disposed) return;
            var before = state.IsMutingOthers;
            var after = state.SetVoiceMute(on);
            // Always re-sweep when enabling voice mute so newly active media apps are muted immediately.
            shouldSweep = (on && after) || (before != after);
            UpdateTimerLocked(after);
        }
        if (shouldSweep) TriggerTransition();
        Changed?.Invoke();
    }

    public bool ToggleMute()
    {
        bool next;
        lock (gate)
        {
            if (disposed) return false;
            next = state.ToggleUserMute();
            UpdateTimerLocked(next);
        }
        TriggerTransition();
        Changed?.Invoke();
        return next;
    }

    /// <summary>Synchronously restores every audio session J.A.R.V.I.S. muted (safe for exit, crash, lock, sleep). Idempotent.</summary>
    public void RestoreAll()
    {
        lock (gate)
        {
            state.ClearAll();
            StopTimerLocked();
        }
        lock (comGate)
        {
            RestoreLocked();
        }
        Changed?.Invoke();
    }

    private void RecoverLeftoverLedger()
    {
        try
        {
            if (!File.Exists(LedgerPath)) return;
            var ledger = JsonSerializer.Deserialize<Ledger>(File.ReadAllText(LedgerPath), JsonOpts);
            lock (comGate)
            {
                if (ledger is not null)
                {
                    foreach (var k in ledger.InstanceKeys)
                        if (!string.IsNullOrWhiteSpace(k)) mutedInstanceKeys.Add(k);
                    foreach (var k in ledger.GroupKeys)
                        if (!string.IsNullOrWhiteSpace(k)) mutedGroupKeys.Add(k);
                }
                if (mutedInstanceKeys.Count > 0 || mutedGroupKeys.Count > 0)
                {
                    AppLog.Info("audio-focus", $"recovering leftover muted sessions from previous exit ({mutedInstanceKeys.Count} instance, {mutedGroupKeys.Count} group)");
                    RestoreLocked();
                }
                else
                {
                    DeleteLedger();
                }
            }
        }
        catch (Exception e)
        {
            Native.Log("audio focus recover", e);
            DeleteLedger();
        }
    }

    private void SaveLedgerLocked()
    {
        try
        {
            if (mutedInstanceKeys.Count == 0 && mutedGroupKeys.Count == 0)
            {
                DeleteLedger();
                return;
            }
            Directory.CreateDirectory(Settings.LocalFolder);
            var payload = new Ledger
            {
                InstanceKeys = mutedInstanceKeys.ToArray(),
                GroupKeys = mutedGroupKeys.ToArray(),
            };
            var tmp = LedgerPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(payload, JsonOpts));
            File.Move(tmp, LedgerPath, true);
        }
        catch (Exception e) { Native.Log("audio focus save ledger", e); }
    }

    private static void DeleteLedger()
    {
        try { if (File.Exists(LedgerPath)) File.Delete(LedgerPath); }
        catch (Exception e) { Native.Log("audio focus delete ledger", e); }
    }

    private void UpdateTimerLocked(bool active)
    {
        if (active)
        {
            // Only catch newly created audio streams; never fight manual unmutes in Windows Settings.
            watchTimer ??= new System.Threading.Timer(_ =>
            {
                bool shouldMute;
                lock (gate) shouldMute = !disposed && state.IsMutingOthers;
                if (!shouldMute) return;
                lock (comGate) SweepMuteLocked(onlyNew: true);
            }, null, 1500, 1500);
        }
        else
        {
            StopTimerLocked();
        }
    }

    private void StopTimerLocked()
    {
        watchTimer?.Dispose();
        watchTimer = null;
    }

    private void TriggerTransition()
    {
        _ = Task.Run(() =>
        {
            lock (comGate)
            {
                // Re-read authoritative state inside comGate so rapid toggles always settle cleanly.
                bool active;
                lock (gate) active = !disposed && state.IsMutingOthers;
                if (active) SweepMuteLocked(onlyNew: false);
                else RestoreLocked();
            }
        });
    }

    private static string InstanceKey(MMDevice device, AudioSessionControl session, int pid)
    {
        try
        {
            var id = session.GetSessionInstanceIdentifier;
            if (!string.IsNullOrWhiteSpace(id)) return $"{device.ID}|{id}";
        }
        catch { }
        return $"{device.ID}|pid:{pid}";
    }

    private static string? GroupKey(MMDevice device, AudioSessionControl session)
    {
        try
        {
            var id = session.GetSessionIdentifier;
            if (!string.IsNullOrWhiteSpace(id)) return $"{device.ID}|{id}";
        }
        catch { }
        return null;
    }

    private void SweepMuteLocked(bool onlyNew)
    {
        int mutedCount = 0;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
            foreach (var device in devices)
            {
                try
                {
                    var sessions = device.AudioSessionManager.Sessions;
                    for (int i = 0; i < sessions.Count; i++)
                    {
                        AudioSessionControl? session = null;
                        try
                        {
                            session = sessions[i];
                            var pid = (int)session.GetProcessID;
                            if (pid == selfPid) continue; // Keep J.A.R.V.I.S. audible!
                            if (onlyNew && session.State != AudioSessionState.AudioSessionStateActive) continue;
                            var instKey = InstanceKey(device, session, pid);
                            if (onlyNew && seenInstanceKeys.Contains(instKey)) continue;
                            seenInstanceKeys.Add(instKey);

                            var vol = session.SimpleAudioVolume;
                            if (!vol.Mute)
                            {
                                vol.Mute = true;
                                mutedInstanceKeys.Add(instKey);
                                var grpKey = GroupKey(device, session);
                                if (grpKey is not null) mutedGroupKeys.Add(grpKey);
                                mutedCount++;
                            }
                        }
                        catch { }
                        finally
                        {
                            try { session?.Dispose(); } catch { }
                        }
                    }
                }
                catch (Exception e) { Native.Log("audio focus device", e); }
                finally
                {
                    try { device.Dispose(); } catch { }
                }
            }
            if (mutedCount > 0)
            {
                SaveLedgerLocked();
                AppLog.Info("audio-focus", $"muted {mutedCount} session(s) (onlyNew={onlyNew})");
            }
        }
        catch (Exception e) { Native.Log("audio focus mute", e); }
    }

    private void RestoreLocked()
    {
        if (mutedInstanceKeys.Count == 0 && mutedGroupKeys.Count == 0)
        {
            seenInstanceKeys.Clear();
            DeleteLedger();
            return;
        }
        int restoredCount = 0;
        bool hadTransientError = false;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            hadTransientError = false;
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
                foreach (var device in devices)
                {
                    try
                    {
                        var sessions = device.AudioSessionManager.Sessions;
                        for (int i = 0; i < sessions.Count; i++)
                        {
                            AudioSessionControl? session = null;
                            try
                            {
                                session = sessions[i];
                                var pid = (int)session.GetProcessID;
                                if (pid == selfPid) continue;
                                var instKey = InstanceKey(device, session, pid);
                                var grpKey = GroupKey(device, session);
                                var match = mutedInstanceKeys.Contains(instKey)
                                    || (grpKey is not null && mutedGroupKeys.Contains(grpKey));
                                if (match)
                                {
                                    var vol = session.SimpleAudioVolume;
                                    if (vol.Mute)
                                    {
                                        vol.Mute = false;
                                        restoredCount++;
                                    }
                                }
                            }
                            catch { hadTransientError = true; }
                            finally
                            {
                                try { session?.Dispose(); } catch { }
                            }
                        }
                    }
                    catch (Exception e) { hadTransientError = true; Native.Log("audio focus restore device", e); }
                    finally
                    {
                        try { device.Dispose(); } catch { }
                    }
                }
                if (!hadTransientError) break;
                if (attempt == 0) Thread.Sleep(60);
            }
            catch (Exception e)
            {
                hadTransientError = true;
                Native.Log("audio focus restore", e);
                if (attempt == 0) Thread.Sleep(60);
            }
        }
        AppLog.Info("audio-focus", $"restored {restoredCount} session(s)");
        mutedInstanceKeys.Clear();
        mutedGroupKeys.Clear();
        seenInstanceKeys.Clear();
        DeleteLedger();
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            state.ClearAll();
            StopTimerLocked();
        }
        lock (comGate)
        {
            RestoreLocked();
        }
    }
}
