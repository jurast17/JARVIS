#pragma warning disable CS0618
using System.IO;
using System.Threading.Channels;
using JARVIS.Core;
using NAudio.Wave;

namespace JARVIS.App;

/// <summary>
/// Dual-stream local audio hub powering Meeting/Call/Lecture Co-Pilot AND Live Floating Subtitles.
/// Captures speaker/system audio via <see cref="WasapiLoopbackCapture"/> (zero extra mic contention),
/// receives owner mic transcripts via <see cref="RecordUserSpoken"/>, and transcribes locally
/// through the shared <see cref="Speech"/> Parakeet v3 / Whisper recognizer (0 API keys).
/// </summary>
internal sealed class AudioCaptureHub : IDisposable
{
    private const float SpeechRmsCutoff = 0.008f;
    private const double MinChunkSec = 0.9;
    private const double SilenceEndSec = 0.65;
    private const double MaxChunkSec = 6.5;

    private readonly Speech speech;
    private readonly Settings settings;
    private readonly object gate = new();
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
    private volatile bool subtitlesActive;
    private volatile bool disposed;

    public MeetingSessionBuffer Session { get; } = new();
    public bool MeetingActive => Session.IsActive;
    public bool SubtitlesActive => subtitlesActive;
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
        Session.Start(title);
        EnsureLoopbackState();
        Changed?.Invoke();
    }

    public void StopMeeting()
    {
        FlushChunkLocked();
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

    private void EnsureLoopbackState()
    {
        lock (gate)
        {
            var want = !disposed && (Session.IsActive || subtitlesActive);
            if (want && loopback is null)
            {
                try
                {
                    loopback = new WasapiLoopbackCapture();
                    var fmt = loopback.WaveFormat;
                    loopRate = Math.Max(8000, fmt.SampleRate);
                    loopChannels = Math.Max(1, fmt.Channels);
                    loopKind = fmt.Encoding == WaveFormatEncoding.IeeeFloat
                        ? SampleKind.Float32
                        : fmt.BitsPerSample switch { 16 => SampleKind.Int16, 24 => SampleKind.Int24, _ => SampleKind.Int32 };
                    loopback.DataAvailable += OnLoopbackData;
                    loopback.StartRecording();
                    AppLog.Info("audio-hub", $"loopback started {loopRate}Hz {loopChannels}ch {loopKind}");
                }
                catch (Exception e)
                {
                    Native.Log("loopback start", e);
                    StopLoopbackLocked();
                }
            }
            else if (!want && loopback is not null)
            {
                StopLoopbackLocked();
            }
        }
    }

    private void StopLoopbackLocked()
    {
        try
        {
            if (loopback is not null)
            {
                loopback.DataAvailable -= OnLoopbackData;
                loopback.StopRecording();
                loopback.Dispose();
                loopback = null;
                AppLog.Info("audio-hub", "loopback stopped");
            }
        }
        catch { loopback = null; }
        speechBuf.Clear();
        loopbackRaw.Clear();
        inSpeech = false;
        silenceSec = 0;
    }

    private void OnLoopbackData(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0 || disposed) return;
        lock (gate)
        {
            loopbackRaw.Clear();
            AudioMath.AppendMono(e.Buffer.AsSpan(0, e.BytesRecorded), loopKind, loopChannels, loopbackRaw);
            if (loopbackRaw.Count == 0) return;

            double sumSq = 0;
            for (int i = 0; i < loopbackRaw.Count; i++)
                sumSq += loopbackRaw[i] * loopbackRaw[i];
            var rms = (float)Math.Sqrt(sumSq / loopbackRaw.Count);
            var chunkSec = (double)loopbackRaw.Count / loopRate;

            if (rms >= SpeechRmsCutoff)
            {
                inSpeech = true;
                silenceSec = 0;
                speechBuf.AddRange(loopbackRaw);
            }
            else if (inSpeech)
            {
                silenceSec += chunkSec;
                speechBuf.AddRange(loopbackRaw);
                if (silenceSec >= SilenceEndSec)
                    FlushChunkLocked();
            }

            if (inSpeech && (double)speechBuf.Count / loopRate >= MaxChunkSec)
                FlushChunkLocked();
        }
    }

    private void FlushChunkLocked()
    {
        var dur = (double)speechBuf.Count / loopRate;
        if (dur >= MinChunkSec)
        {
            var resampled = AudioMath.Resample(speechBuf, loopRate, AudioMath.SpeechRate);
            queue.Writer.TryWrite(resampled);
        }
        speechBuf.Clear();
        inSpeech = false;
        silenceSec = 0;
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
                    var text = await speech.Transcribe(audio, settings.Speech, ct).ConfigureAwait(false);
                    var clean = (text ?? "").Trim();
                    if (clean.Length < 2) continue;
                    if (MeetingActive)
                        Session.AddSegment("System", clean, DateTimeOffset.UtcNow);
                    CaptionProduced?.Invoke("System", clean);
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
        Directory.CreateDirectory(notesDir);

        var safeStamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var isDocx = string.Equals(format, "docx", StringComparison.OrdinalIgnoreCase);
        var dest = string.IsNullOrWhiteSpace(outPath)
            ? Path.Combine(notesDir, $"notes_{safeStamp}.{(isDocx ? "docx" : "md")}")
            : Path.GetFullPath(Environment.ExpandEnvironmentVariables(outPath.Trim().Trim('"')));
        var destDir = Path.GetDirectoryName(dest);
        if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);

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
                return $"Meeting notes: {(MeetingActive ? "RECORDING" : "stopped")} | title='{Session.Title}' | segments={Session.Count} | subtitles={(SubtitlesActive ? "on" : "off")}";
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
            case "export":
                var fmt = map.TryGetValue("format", out var fv) ? fv : "md";
                map.TryGetValue("out", out var outPath);
                var addTodos = map.TryGetValue("add_todos", out var av) && av.ToLowerInvariant() is "true" or "1" or "yes";
                return await ExportNotesAsync(fmt, outPath, todos, addTodos).ConfigureAwait(false);
            case "clear":
                Session.Clear();
                Changed?.Invoke();
                return "Cleared meeting transcript.";
            default:
                throw new Miss($"Unknown meeting action '{act}'. Use start, stop, status, transcript, search, export, or clear.");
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
        lock (gate) StopLoopbackLocked();
        queue.Writer.TryComplete();
        lifetime.Dispose();
    }
}
