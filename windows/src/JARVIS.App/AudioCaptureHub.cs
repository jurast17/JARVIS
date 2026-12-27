#pragma warning disable CS0618
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using JARVIS.Core;
using NAudio.Wave;

namespace JARVIS.App;

/// <summary>
/// Dual-stream local audio hub powering Meeting/Call/Lecture Co-Pilot AND Live Floating Subtitles.
/// Captures speaker/system audio via <see cref="WasapiLoopbackCapture"/> (or shared <see cref="OpenMic"/> loopback tap),
/// suppresses JARVIS self-echo during TTS playback, automatically recovers across audio-device changes,
/// performs online multi-speaker diarization ("You", "Speaker 1", "Speaker 2", ...) using <see cref="VoiceBiometrics"/>,
/// and transcribes locally through the shared <see cref="Speech"/> Parakeet v3 / Whisper recognizer (0 API keys).
/// </summary>
internal sealed class AudioCaptureHub : IDisposable
{
    private const float SpeechRmsCutoff = 0.008f;
    private const double MinChunkSec = 0.9;
    private const double SilenceEndSec = 0.65;
    private const double MaxChunkSec = 6.5;
    private const long SelfEchoTailMs = 250;
    private const float SpeakerClusterThreshold = 0.56f;
    private const int MaxDiarizedSpeakers = 12;

    private sealed class SpeakerCluster
    {
        public string Label { get; set; }
        public float[] Centroid { get; set; }
        public int Count { get; set; }

        public SpeakerCluster(string label, float[] centroid)
        {
            Label = label;
            Centroid = centroid;
            Count = 1;
        }
    }

    private readonly Speech speech;
    private readonly Settings settings;
    private readonly object gate = new();
    private readonly object clusterGate = new();
    private readonly List<SpeakerCluster> speakerClusters = new();
    private readonly Channel<float[]> queue = Channel.CreateBounded<float[]>(new BoundedChannelOptions(4)
    {
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleReader = true,
    });
    private readonly CancellationTokenSource lifetime = new();
    private readonly List<float> loopbackRaw = new();
    private WasapiLoopbackCapture? loopback;
    private SampleKind loopKind = SampleKind.Float32;
    private int loopRate = 48000;
    private int loopChannels = 2;
    private readonly List<float> speechBuf = new();
    private double silenceSec;
    private bool inSpeech;
    private int reopenScheduled;
    private long lastJarvisSpeakingTick;
    private volatile bool subtitlesActive;
    private volatile bool useExternalLoopback;
    private volatile bool disposed;

    public MeetingSessionBuffer Session { get; } = new();
    public bool MeetingActive => Session.IsActive;
    public bool SubtitlesActive => subtitlesActive;

    /// <summary>Optional delegate returning true while J.A.R.V.I.S. TTS is speaking so loopback self-echo is suppressed.</summary>
    public Func<bool>? IsJarvisSpeaking { get; set; }
    /// <summary>Optional speaker embedding provider powering online multi-speaker meeting diarization.</summary>
    public VoiceBiometrics? Biometrics { get; set; }
    /// <summary>When true, expects loopback PCM via <see cref="FeedLoopbackSamples"/> instead of opening its own WASAPI loopback.</summary>
    public bool UseExternalLoopback
    {
        get => useExternalLoopback;
        set
        {
            if (useExternalLoopback == value) return;
            useExternalLoopback = value;
            EnsureLoopbackState();
        }
    }

    public event Action<string, string>? CaptionProduced;
    public event Action? Changed;

    public AudioCaptureHub(Speech speech, Settings settings)
    {
        this.speech = speech;
        this.settings = settings;
        _ = Task.Run(() => WorkerLoopAsync(lifetime.Token));
    }

    public void StartMeeting(string title = "")
    {
        lock (clusterGate) speakerClusters.Clear();
        Session.Start(title);
        EnsureLoopbackState();
        Changed?.Invoke();
    }

    public void StopMeeting()
    {
        lock (gate) FlushChunkLocked();
        Session.Stop();
        EnsureLoopbackState();
        Changed?.Invoke();
    }

    public void SetSubtitles(bool on)
    {
        if (subtitlesActive == on) return;
        subtitlesActive = on;
        EnsureLoopbackState();
        Changed?.Invoke();
    }

    public void RecordUserSpoken(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (!MeetingActive && !SubtitlesActive) return;
        var clean = text.Trim();
        if (MeetingActive)
            Session.AddSegment("You", clean, DateTimeOffset.UtcNow);
        CaptionProduced?.Invoke("You", clean);
        Changed?.Invoke();
    }

    /// <summary>
    /// Renames a diarized speaker across both existing transcript segments and active online speaker clusters
    /// (e.g. <c>RenameSpeaker("Speaker 1", "Alex")</c>).
    /// </summary>
    public int RenameSpeaker(string oldLabel, string newName)
    {
        var oldClean = (oldLabel ?? "").Trim();
        var newClean = Native.Prefix((newName ?? "").Trim(), 40);
        if (oldClean.Length == 0 || newClean.Length == 0) return 0;

        lock (clusterGate)
        {
            foreach (var c in speakerClusters)
            {
                if (string.Equals(c.Label, oldClean, StringComparison.OrdinalIgnoreCase))
                    c.Label = newClean;
            }
        }

        var updated = Session.RenameSpeaker(oldClean, newClean);
        Changed?.Invoke();
        return updated;
    }

    /// <summary>Accepts shared loopback mono float32 frames from <see cref="OpenMic.LoopbackAudioReceived"/>.</summary>
    public void FeedLoopbackSamples(float[] monoSamples, int sampleRate)
    {
        if (disposed || monoSamples is null || monoSamples.Length == 0 || sampleRate <= 0) return;
        if (!Session.IsActive && !subtitlesActive) return;
        if (ShouldSuppressSelfEcho()) return;

        lock (gate)
        {
            if (disposed) return;
            if (loopRate != sampleRate && speechBuf.Count > 0)
                FlushChunkLocked();
            loopRate = sampleRate;
            ProcessMonoLoopbackLocked(monoSamples.AsSpan());
        }
    }

    private bool ShouldSuppressSelfEcho()
    {
        var now = Environment.TickCount64;
        if (IsJarvisSpeaking?.Invoke() == true)
        {
            Volatile.Write(ref lastJarvisSpeakingTick, now);
            return true;
        }
        var last = Volatile.Read(ref lastJarvisSpeakingTick);
        return last > 0 && (now - last) <= SelfEchoTailMs;
    }

    private void EnsureLoopbackState()
    {
        WasapiLoopbackCapture? toDispose = null;
        lock (gate)
        {
            var want = !disposed && !UseExternalLoopback && (Session.IsActive || subtitlesActive);
            if (want && loopback is null)
            {
                WasapiLoopbackCapture? lb = null;
                try
                {
                    lb = new WasapiLoopbackCapture();
                    var fmt = lb.WaveFormat;
                    loopRate = Math.Max(8000, fmt.SampleRate);
                    loopChannels = Math.Max(1, fmt.Channels);
                    loopKind = fmt.Encoding == WaveFormatEncoding.IeeeFloat
                        ? SampleKind.Float32
                        : fmt.BitsPerSample switch { 16 => SampleKind.Int16, 24 => SampleKind.Int24, _ => SampleKind.Int32 };
                    loopback = lb;
                    lb.DataAvailable += OnLoopbackData;
                    lb.RecordingStopped += OnLoopbackStopped;
                    lb.StartRecording();
                    AppLog.Info("audio-hub", $"loopback started {loopRate}Hz {loopChannels}ch {loopKind}");
                }
                catch (Exception e)
                {
                    Native.Log("loopback start", e);
                    if (ReferenceEquals(loopback, lb))
                        toDispose = DetachLoopbackLocked();
                    else
                        toDispose = lb;
                }
            }
            else if (!want && loopback is not null)
            {
                toDispose = DetachLoopbackLocked();
            }
        }

        // CRITICAL (P0 #3): StopRecording() and Dispose() MUST run strictly outside lock (gate) to prevent deadlock.
        StopLoopbackOutsideLock(toDispose);
    }

    private WasapiLoopbackCapture? DetachLoopbackLocked()
    {
        var lb = loopback;
        loopback = null;
        speechBuf.Clear();
        loopbackRaw.Clear();
        inSpeech = false;
        silenceSec = 0;
        return lb;
    }

    private void StopLoopbackOutsideLock(WasapiLoopbackCapture? lb)
    {
        if (lb is null) return;
        try { lb.DataAvailable -= OnLoopbackData; } catch { }
        try { lb.RecordingStopped -= OnLoopbackStopped; } catch { }
        try { lb.StopRecording(); } catch { }
        try { lb.Dispose(); } catch { }
        AppLog.Info("audio-hub", "loopback stopped");
    }

    private void OnLoopbackStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null)
            Native.Log("audio-hub loopback stopped", e.Exception);

        WasapiLoopbackCapture? detached = null;
        lock (gate)
        {
            if (ReferenceEquals(loopback, sender))
                detached = DetachLoopbackLocked();
        }
        StopLoopbackOutsideLock(detached);

        if (!disposed && !UseExternalLoopback && (Session.IsActive || subtitlesActive))
            ScheduleLoopbackReopen();
    }

    private void ScheduleLoopbackReopen()
    {
        if (Interlocked.CompareExchange(ref reopenScheduled, 1, 0) != 0) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(400, lifetime.Token).ConfigureAwait(false);
                if (!disposed && !UseExternalLoopback && (Session.IsActive || subtitlesActive))
                    EnsureLoopbackState();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Native.Log("audio-hub loopback reopen", ex); }
            finally { Interlocked.Exchange(ref reopenScheduled, 0); }
        });
    }

    private void OnLoopbackData(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0 || disposed) return;
        if (ShouldSuppressSelfEcho())
        {
            lock (gate)
            {
                if (inSpeech && speechBuf.Count > 0)
                    FlushChunkLocked();
            }
            return;
        }

        lock (gate)
        {
            if (!ReferenceEquals(sender, loopback) || disposed) return;
            loopbackRaw.Clear();
            AudioMath.AppendMono(e.Buffer.AsSpan(0, e.BytesRecorded), loopKind, loopChannels, loopbackRaw);
            if (loopbackRaw.Count == 0) return;
            ProcessMonoLoopbackLocked(CollectionsMarshal.AsSpan(loopbackRaw));
        }
    }

    private void ProcessMonoLoopbackLocked(ReadOnlySpan<float> mono)
    {
        if (mono.IsEmpty) return;
        var rms = AudioMath.ComputeRms(mono);
        var chunkSec = (double)mono.Length / Math.Max(1, loopRate);

        if (rms >= SpeechRmsCutoff)
        {
            inSpeech = true;
            silenceSec = 0;
            for (int i = 0; i < mono.Length; i++) speechBuf.Add(mono[i]);
        }
        else if (inSpeech)
        {
            silenceSec += chunkSec;
            for (int i = 0; i < mono.Length; i++) speechBuf.Add(mono[i]);
            if (silenceSec >= SilenceEndSec)
                FlushChunkLocked();
        }

        if (inSpeech && (double)speechBuf.Count / Math.Max(1, loopRate) >= MaxChunkSec)
            FlushChunkLocked();
    }

    private void FlushChunkLocked()
    {
        var dur = (double)speechBuf.Count / Math.Max(1, loopRate);
        if (dur >= MinChunkSec)
        {
            var resampled = AudioMath.Resample(CollectionsMarshal.AsSpan(speechBuf), loopRate, AudioMath.SpeechRate);
            if (resampled.Length > 0)
                queue.Writer.TryWrite(resampled);
        }
        speechBuf.Clear();
        inSpeech = false;
        silenceSec = 0;
    }

    private string AssignSpeakerCluster(float[]? emb)
    {
        if (emb is null || emb.Length == 0)
            return "System";

        lock (clusterGate)
        {
            SpeakerCluster? best = null;
            float bestSim = -1f;
            foreach (var c in speakerClusters)
            {
                if (c.Centroid.Length != emb.Length) continue;
                var sim = AudioMath.CosineSimilarity(emb, c.Centroid);
                if (sim > bestSim)
                {
                    bestSim = sim;
                    best = c;
                }
            }

            if (best is not null && bestSim >= SpeakerClusterThreshold)
            {
                // Update running centroid with unit re-normalization.
                int n = best.Count;
                var updated = new float[emb.Length];
                double normSq = 0;
                for (int i = 0; i < emb.Length; i++)
                {
                    var v = (best.Centroid[i] * n + emb[i]) / (n + 1);
                    updated[i] = v;
                    normSq += v * v;
                }
                if (normSq > 1e-12)
                {
                    var inv = (float)(1.0 / Math.Sqrt(normSq));
                    for (int i = 0; i < updated.Length; i++) updated[i] *= inv;
                    best.Centroid = updated;
                }
                best.Count++;
                return best.Label;
            }

            if (speakerClusters.Count < MaxDiarizedSpeakers)
            {
                var label = $"Speaker {speakerClusters.Count + 1}";
                speakerClusters.Add(new SpeakerCluster(label, emb));
                return label;
            }

            return best?.Label ?? "Speaker 1";
        }
    }

    private async Task WorkerLoopAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var audio in queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                if (!MeetingActive && !SubtitlesActive) continue;
                if (!SpeechSetup.Status.Ready) continue;
                try
                {
                    // Extract speaker embedding in parallel with STT (pure read-only); only mutate clusters if speech decoded.
                    var embTask = Task.Run(() =>
                        (Biometrics is { } bio && VoiceBiometrics.ModelInstalled && audio.Length >= AudioMath.SpeechRate)
                            ? bio.ExtractEmbedding(audio)
                            : null, ct);
                    var text = await speech.Transcribe(audio, settings.Speech, ct).ConfigureAwait(false);
                    var clean = (text ?? "").Trim();
                    if (clean.Length < 2) continue;
                    var emb = await embTask.ConfigureAwait(false);
                    var speaker = AssignSpeakerCluster(emb);
                    if (MeetingActive)
                        Session.AddSegment(speaker, clean, DateTimeOffset.UtcNow);
                    CaptionProduced?.Invoke(speaker, clean);
                    Changed?.Invoke();
                }
                catch (OperationCanceledException) { break; }
                catch (Exception e) { Native.Log("audio-hub transcribe", e); }
            }
        }
        catch (OperationCanceledException) { }
    }

    public Task<string> ExportNotesAsync(string format, string? outPath, TodoStore todos, bool addTodos, string? summary = null)
    {
        var segs = Session.Snapshot();
        if (segs.Count == 0)
            throw new Miss("No meeting transcript recorded yet. Start meeting notes first.");

        var title = string.IsNullOrWhiteSpace(Session.Title) ? $"JARVIS Notes {DateTime.Now:yyyy-MM-dd HH:mm}" : Session.Title;
        var started = (Session.StartedUtc ?? DateTimeOffset.UtcNow).LocalDateTime;
        var actions = MeetingNotesFormatter.ExtractActionItemCandidates(segs);
        var notesDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "JARVIS Notes");

        var safeStamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var isDocx = string.Equals(format, "docx", StringComparison.OrdinalIgnoreCase);
        var dest = string.IsNullOrWhiteSpace(outPath)
            ? Path.Combine(notesDir, $"notes_{safeStamp}.{(isDocx ? "docx" : "md")}")
            : Path.GetFullPath(Environment.ExpandEnvironmentVariables(outPath.Trim().Trim('"')));
        var destDir = Path.GetDirectoryName(dest);
        if (string.IsNullOrEmpty(destDir) || FileAutomation.IsProtectedDirectory(destDir))
            throw new Miss($"Refusing to export meeting notes into protected system directory: {dest}");

        Directory.CreateDirectory(destDir);
        UndoBridge.SnapshotBeforeWrite("meeting", $"Export meeting notes ({Path.GetFileName(dest)})", dest);

        if (isDocx)
        {
            var paras = new List<string>();
            if (!string.IsNullOrWhiteSpace(summary)) { paras.Add("Summary"); paras.Add(summary); }
            if (actions.Count > 0)
            {
                paras.Add("Action Items");
                foreach (var a in actions) paras.Add("• " + a);
            }
            paras.Add("Transcript");
            foreach (var s in segs)
                paras.Add($"[{s.TimestampUtc.LocalDateTime:HH:mm:ss}] {s.Speaker}: {s.Text}");
            OfficeWriter.WriteDocx(dest, title, paras);
        }
        else
        {
            var md = MeetingNotesFormatter.BuildMarkdown(title, started, segs, summary, actions);
            File.WriteAllText(dest, md);
        }

        int addedTodos = 0;
        if (addTodos)
        {
            foreach (var item in actions.Take(6))
            {
                if (todos.Add(item) is not null) addedTodos++;
            }
        }

        return Task.FromResult($"Exported {segs.Count} segments to {dest}{(addedTodos > 0 ? $" (+{addedTodos} to-do items)" : "")}.");
    }

    public async Task<string> RunMeetingToolAsync(string action, string args, TodoStore todos, CancellationToken ct)
    {
        var act = (action ?? "").Trim().ToLowerInvariant();
        var map = JarvisControlBridge.ParseArgs(args);
        switch (act)
        {
            case "start":
                var title = map.TryGetValue("title", out var t) ? t : "";
                StartMeeting(title);
                return $"Meeting notes started ('{Session.Title}'). Capturing both PC audio and your microphone locally.";
            case "stop":
                StopMeeting();
                return $"Meeting notes stopped. Total segments: {Session.Count}. Use apptool meeting export to save Markdown or DOCX.";
            case "status":
                var speakers = Session.Speakers();
                var spkText = speakers.Count > 0 ? $" | speakers=[{string.Join(", ", speakers)}]" : "";
                return $"Meeting notes: {(MeetingActive ? "RECORDING" : "stopped")} | title='{Session.Title}' | segments={Session.Count} | subtitles={(SubtitlesActive ? "on" : "off")}{spkText}";
            case "transcript":
                var limit = map.TryGetValue("limit", out var ls) && int.TryParse(ls, out var n) ? n : 16;
                var recent = Session.Recent(limit);
                if (recent.Count == 0) return "Meeting transcript is empty.";
                return string.Join("\n", recent.Select(s => $"[{s.TimestampUtc.LocalDateTime:HH:mm:ss}] {s.Speaker}: {s.Text}"));
            case "search":
                var q = map.TryGetValue("query", out var qv) ? qv : args.Trim().Trim('"');
                var hits = Session.Search(q, 10);
                if (hits.Count == 0) return $"No meeting transcript lines matched '{q}'.";
                return string.Join("\n", hits.Select(s => $"[{s.TimestampUtc.LocalDateTime:HH:mm:ss}] {s.Speaker}: {s.Text}"));
            case "rename":
                var oldLabel = map.TryGetValue("old", out var ov) ? ov : (map.TryGetValue("from", out var fv2) ? fv2 : "");
                var newName = map.TryGetValue("new", out var nv) ? nv : (map.TryGetValue("to", out var tv) ? tv : "");
                if (string.IsNullOrWhiteSpace(oldLabel) || string.IsNullOrWhiteSpace(newName))
                    throw new Miss("Use old=\"Speaker 1\" new=\"Name\" to rename a meeting speaker.");
                var count = RenameSpeaker(oldLabel, newName);
                return $"Renamed speaker '{oldLabel}' to '{newName}' ({count} segments updated).";
            case "export":
                var fmt = map.TryGetValue("format", out var fv) ? fv : "md";
                map.TryGetValue("out", out var outPath);
                var addTodos = map.TryGetValue("add_todos", out var av) && av.ToLowerInvariant() is "true" or "1" or "yes";
                return await ExportNotesAsync(fmt, outPath, todos, addTodos).ConfigureAwait(false);
            case "clear":
                lock (clusterGate) speakerClusters.Clear();
                Session.Clear();
                Changed?.Invoke();
                return "Cleared meeting transcript.";
            default:
                throw new Miss($"Unknown meeting action '{act}'. Use start, stop, status, transcript, search, rename, export, or clear.");
        }
    }

    public Task<string> RunSubtitlesToolAsync(string action, string args, Action<bool> setOverlayVisible, Action<string> setTranslateMode)
    {
        var act = (action ?? "").Trim().ToLowerInvariant();
        var map = JarvisControlBridge.ParseArgs(args);
        switch (act)
        {
            case "start":
                SetSubtitles(true);
                setOverlayVisible(true);
                return Task.FromResult("Live floating subtitles enabled (local loopback + Parakeet v3).");
            case "stop":
                SetSubtitles(false);
                setOverlayVisible(false);
                return Task.FromResult("Live floating subtitles stopped.");
            case "mode":
                var mode = (map.TryGetValue("mode", out var mv) ? mv : args.Trim().Trim('"')).ToLowerInvariant();
                if (mode is not ("off" or "to_uk" or "to_en"))
                    throw new Miss("Use mode=off, mode=to_uk, or mode=to_en.");
                setTranslateMode(mode);
                return Task.FromResult($"Subtitle translation mode set to '{mode}'.");
            case "status":
                return Task.FromResult($"Live subtitles: {(SubtitlesActive ? "on" : "off")} | translate={settings.SubtitleTranslate}");
            default:
                throw new Miss($"Unknown subtitles action '{act}'. Use start, stop, mode, or status.");
        }
    }

    public void Dispose()
    {
        disposed = true;
        try { lifetime.Cancel(); } catch { }
        WasapiLoopbackCapture? toDispose;
        lock (gate) toDispose = DetachLoopbackLocked();
        StopLoopbackOutsideLock(toDispose);
        queue.Writer.TryComplete();
        lifetime.Dispose();
    }
}
