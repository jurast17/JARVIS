// WasapiCapture is marked obsolete in NAudio 3.4 in favour of the newer WasapiRecorder. WasapiCapture is the long-tested
// path and does all JARVIS needs; moving is a later change once Windows testing has a baseline.
#pragma warning disable CS0618
using NAudio.CoreAudioApi;
using NAudio.Wave;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>A recording device as the settings window lists it.</summary>
internal sealed record MicDevice(string Id, string Name, bool IsDefault);

/// <summary>
/// The microphone through WASAPI shared mode, on the Windows default recording device or a chosen one.
/// Every WASAPI and MMDevice call runs on worker (MTA) threads, never on the WPF (STA) thread: COM objects made in one
/// apartment do not work from the other. Audio arrives in the device's own format (usually 48 kHz float stereo) and is
/// kept as mono at the device rate; <see cref="End"/> turns it into 16 kHz mono for the speech models.
/// </summary>
internal sealed class Mic : IDisposable
{
    /// <summary>Recording goes on this long after the key comes up, so the last word is not cut.</summary>
    public const int TailMs = 250;
    /// <summary>With pre-roll on, this much sound from before the key press is kept.</summary>
    public const int PreRollMs = 300;

    private readonly object gate = new();
    private MMDeviceEnumerator? enumerator;
    private MMDeviceNotificationClient? notices;
    private WasapiCapture? capture;
    private MMDevice? device;
    /// <summary>The open device's ID, read once when it opens. Notification callbacks compare against it without COM calls.</summary>
    private volatile string? openId;
    /// <summary>Counts takes, so an End that is still in its tail cannot stop the next take's device.</summary>
    private int takeId;
    private TaskCompletionSource? stopped;
    private SampleKind kind;
    private int channels, rate;
    private readonly List<float> take = new();
    private readonly Queue<float> ring = new();
    private readonly List<float> scratch = new();
    private float loudest;
    private bool taking, stale;
    private DateTime began;
    private string? deviceId;
    private bool preRoll;

    public bool Taking { get { lock (gate) return taking; } }

    /// <summary>Null follows the Windows default recording device, also when it changes. Otherwise a device ID from <see cref="Devices"/>.</summary>
    public string? DeviceId
    {
        get => deviceId;
        set { if (value == deviceId) return; deviceId = value; Reopen(); }
    }

    /// <summary>
    /// Off by default. On: the device stays open while idle and the last 300 ms before the key press are kept, so the
    /// first syllable is never lost. Windows then shows the microphone as in use the whole time.
    /// </summary>
    public bool PreRoll
    {
        get => preRoll;
        set
        {
            if (value == preRoll) return;
            preRoll = value;
            if (value) _ = Task.Run(() => { lock (gate) if (capture is null) OpenLocked(); });
            else if (!Taking) _ = Task.Run(CloseDevice);
        }
    }

    private MMDeviceEnumerator Enumerator()
    {
        if (enumerator is not null) return enumerator;
        enumerator = new MMDeviceEnumerator();
        try
        {
            // false: events arrive on the audio service's thread. The handler only marks state and hands work to the pool,
            // because it must not call back into the audio stack there.
            notices = enumerator.CreateNotificationClient(false);
            // Handlers never take the gate or touch COM here: the audio service holds its own lock while it calls them.
            notices.DefaultDeviceChanged += (_, e) =>
            {
                if (e.Flow != DataFlow.Capture || e.Role is not (Role.Console or Role.Communications) || deviceId is not null) return;
                _ = Task.Run(Reopen);
            };
            notices.DeviceStateChanged += (_, e) => { if (e.DeviceId == openId) _ = Task.Run(Reopen); };
        }
        catch (Exception e) { Native.Log("mic notices", e); }
        return enumerator;
    }

    /// <summary>The device changed: the next take opens the new one. An idle pre-roll stream moves at once.</summary>
    private void Reopen()
    {
        lock (gate)
        {
            if (capture is null) return;
            stale = true;
            if (taking) return;
        }
        _ = Task.Run(() =>
        {
            CloseDevice();
            if (preRoll) lock (gate) if (capture is null) OpenLocked();
        });
    }

    /// <summary>Active recording devices. Runs on a worker thread; call it from any thread.</summary>
    public List<MicDevice> Devices() => Task.Run(() =>
    {
        var list = new List<MicDevice>();
        try
        {
            lock (gate)
            {
                var en = Enumerator();
                string? fallback = null;
                if (en.TryGetDefaultAudioEndpoint(DataFlow.Capture, Role.Console, out var d)) using (d) fallback = d.ID;
                using var all = en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
                foreach (var m in all) using (m) list.Add(new MicDevice(m.ID, m.FriendlyName, m.ID == fallback));
            }
        }
        catch (Exception e) { Native.Log("mic list", e); }
        return list;
    }).GetAwaiter().GetResult();

    /// <summary>Starts a take. Opens the device unless pre-roll keeps it open. False when there is no device or privacy settings block it.</summary>
    public bool Begin()
    {
        // WASAPI is opened on a worker thread. The WPF thread waits for it: opening takes tens of milliseconds.
        return Task.Run(() =>
        {
            bool moved;
            lock (gate) moved = capture is not null && stale && !preRoll;
            if (moved) CloseDevice();
            lock (gate)
            {
                if (capture is null && !OpenLocked()) return false;
                take.Clear();
                loudest = 0;
                if (preRoll) { take.AddRange(ring); foreach (var v in ring) loudest = Math.Max(loudest, Math.Abs(v)); }
                ring.Clear();
                taking = true;
                takeId++;
                began = DateTime.UtcNow;
                return true;
            }
        }).GetAwaiter().GetResult();
    }

    /// <summary>Ends the take after the tail and returns its audio as 16 kHz mono, the loudest sample and how long the key was held.</summary>
    public async Task<(float[] Audio, float Loudest, TimeSpan Held)?> End()
    {
        TimeSpan held; int id;
        lock (gate) { if (!taking) return null; held = DateTime.UtcNow - began; id = takeId; }
        await Task.Delay(TailMs);
        lock (gate) if (!taking || takeId != id) return null;   // stopped, or a new take began, during the tail
        if (!preRoll) await Task.Run(StopDeviceAsync);
        List<float> audio; int from; float loud;
        lock (gate)
        {
            if (!taking || takeId != id) return null;
            taking = false;
            audio = new List<float>(take);
            take.Clear();
            from = rate; loud = loudest;
        }
        if (!preRoll) await Task.Run(CloseDevice);
        else if (stale) Reopen();
        var resampled = from <= 0 ? Array.Empty<float>() : await Task.Run(() => AudioMath.Resample(audio, from));
        return (resampled, loud, held);
    }

    /// <summary>Drops the take. The device closes unless pre-roll keeps it open.</summary>
    public void Abort()
    {
        lock (gate) { taking = false; takeId++; take.Clear(); }
        if (!preRoll) Task.Run(CloseDevice).Wait(1000);
    }

    // ---- the device ----------------------------------------------------------------------------------------------

    /// <summary>Must hold the gate and run on a worker thread.</summary>
    private bool OpenLocked()
    {
        try
        {
            var en = Enumerator();
            MMDevice? d = null;
            if (deviceId is not null)
            {
                try { d = en.GetDevice(deviceId); if (d.State != DeviceState.Active) { d.Dispose(); d = null; } }
                catch (Exception e) { Native.Log("mic chosen", e); d = null; }
            }
            // The chosen device is gone: use the default rather than fail.
            if (d is null && !en.TryGetDefaultAudioEndpoint(DataFlow.Capture, Role.Console, out d)
                && !en.TryGetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications, out d)) return false;
            WasapiCapture? c = null;
            try
            {
                // Event-driven with 20 ms buffers: low delay, and nothing to poll.
                c = new WasapiCapture(d, true, 20);
                var f = c.WaveFormat;
                if (Kind(f) is not { } k) throw new NotSupportedException("Recording format " + f);
                kind = k; channels = f.Channels; rate = f.SampleRate;
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                // Set before StartRecording: the first buffer checks that it comes from the current stream.
                capture = c; device = d; stopped = done; stale = false; openId = d.ID;
                c.DataAvailable += OnData;
                c.RecordingStopped += (_, e) => { if (e.Exception is not null) Native.Log("mic stopped", e.Exception); done.TrySetResult(); };
                c.StartRecording();
                return true;
            }
            catch
            {
                // Access denied (privacy settings), a device that vanished or an odd format: free it and report no mic.
                capture = null; device = null; stopped = null; openId = null;
                try { c?.Dispose(); } catch (Exception e) { Native.Log("mic dispose", e); }
                d.Dispose();
                throw;
            }
        }
        catch (Exception e) { Native.Log("mic", e); return false; }
    }

    /// <summary>Called on the capture thread for every buffer.</summary>
    private void OnData(object? sender, WaveInEventArgs e)
    {
        lock (gate)
        {
            if (!ReferenceEquals(sender, capture)) return;
            scratch.Clear();
            var loud = AudioMath.AppendMono(e.Buffer.AsSpan(0, e.BytesRecorded), kind, channels, scratch);
            if (taking)
            {
                AudioMeter.PushMic(scratch);
                take.AddRange(scratch);
                if (loud > loudest) loudest = loud;
            }
            else if (preRoll)
            {
                foreach (var v in scratch) ring.Enqueue(v);
                var keep = rate * PreRollMs / 1000;
                while (ring.Count > keep) ring.Dequeue();
            }
        }
    }

    /// <summary>Stops the stream and waits for the last buffer (at most half a second, so a stuck device cannot hang).</summary>
    private async Task StopDeviceAsync()
    {
        WasapiCapture? c; TaskCompletionSource? done;
        lock (gate) { c = capture; done = stopped; }
        if (c is null) return;
        try { c.StopRecording(); } catch (Exception e) { Native.Log("mic stop", e); done?.TrySetResult(); }
        if (done is not null) await Task.WhenAny(done.Task, Task.Delay(500));
    }

    /// <summary>
    /// Detaches the stream under the gate, then stops and frees it outside the gate: disposing waits for the capture
    /// thread, and that thread may be waiting for the gate in <see cref="OnData"/>.
    /// </summary>
    private void CloseDevice()
    {
        WasapiCapture? c; MMDevice? d;
        lock (gate)
        {
            c = capture; d = device;
            capture = null; device = null; stopped = null; openId = null;
            ring.Clear();
        }
        if (c is null) return;
        try { c.DataAvailable -= OnData; c.StopRecording(); } catch (Exception e) { Native.Log("mic stop", e); }
        try { c.Dispose(); } catch (Exception e) { Native.Log("mic dispose", e); }
        try { d?.Dispose(); } catch (Exception e) { Native.Log("mic dispose", e); }
    }

    private static readonly Guid FloatFormat = new("00000003-0000-0010-8000-00aa00389b71");
    private static readonly Guid PcmFormat = new("00000001-0000-0010-8000-00aa00389b71");

    private static SampleKind? Kind(WaveFormat f)
    {
        var encoding = f.Encoding;
        if (f is WaveFormatExtensible x) encoding = x.SubFormat == FloatFormat ? WaveFormatEncoding.IeeeFloat : x.SubFormat == PcmFormat ? WaveFormatEncoding.Pcm : encoding;
        return (encoding, f.BitsPerSample) switch
        {
            (WaveFormatEncoding.IeeeFloat, 32) => SampleKind.Float32,
            (WaveFormatEncoding.Pcm, 16) => SampleKind.Int16,
            (WaveFormatEncoding.Pcm, 24) => SampleKind.Int24,
            (WaveFormatEncoding.Pcm, 32) => SampleKind.Int32,
            _ => null,
        };
    }

    public void Dispose()
    {
        Task.Run(() =>
        {
            CloseDevice();
            try { notices?.Dispose(); enumerator?.Dispose(); } catch (Exception e) { Native.Log("mic dispose", e); }
        }).Wait(1500);
    }
}
