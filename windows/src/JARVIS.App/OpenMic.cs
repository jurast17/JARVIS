#pragma warning disable CS0618
using System.IO;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using JARVIS.Core;
using SherpaOnnx;

namespace JARVIS.App;

/// <summary>
/// Continuous WASAPI microphone listener powered by <see cref="RoomEar"/>.
/// Stays open after the user toggles voice mode on, emits complete 16 kHz mono utterances after natural pauses,
/// and ignores brief clicks/taps. Audio stays strictly in memory.
/// </summary>
internal sealed class OpenMic : IDisposable
{
    public const int PreRollMs = 500;
    public const double ShortNoiseSec = 0.15;
    public const double NoiseQuietSec = 0.30;
    public const double EndPauseSec = 0.48;
    public const double MaxUtteranceSec = 30.0;

    /// <summary>Raised when speech starts (true) or the utterance ends/discards (false).</summary>
    public event Action<bool>? VoiceChanged;
    /// <summary>Raised with 16 kHz mono PCM samples when an utterance finishes after a natural pause.</summary>
    public event Action<float[]>? UtteranceReady;
    /// <summary>Raised when local sherpa-onnx KeywordSpotter detects the wake word in Standby mode.</summary>
    public event Action<string>? WakeWordDetected;
    /// <summary>Raised if the microphone cannot open or disconnects while active.</summary>
    public event Action<string>? Failed;
    /// <summary>Raised when audio capture devices are plugged in, removed, or change default.</summary>
    public event Action? DevicesChanged;

    private readonly object gate = new();
    private MMDeviceEnumerator? enumerator;
    private MMDeviceNotificationClient? notices;
    private volatile string? openId;
    private int reopenScheduled;
    private WasapiRecorder? recorder;
    private WasapiCapture? legacyCapture;
    private WasapiLoopbackCapture? loopback;
    private MMDevice? device, aecRenderDevice;
    private SampleKind kind, loopKind;
    private int channels, rate, loopChannels;
    private RoomEar ear = new();
    private readonly Queue<float> preRoll = new();
    private readonly List<float> utterance = new();
    private readonly List<float> scratch = new();
    private readonly List<float> loopScratch = new();
    private readonly List<float> rmsBuf = new();
    private bool active, open, muted, playbackActive, standbyMode;
    private bool hardwareAecEnabled = true;
    private bool aecActive;
    private volatile float speakerRms;
    private double clockSec, onsetSec, lastVoiceSec;
    private float loudest;
    private string? deviceId;
    private VoiceActivityDetector? vad;
    private float[]? vadFrame;
    private int vadFrameFill;
    private bool vadSpeech, vadHeardSpeech;
    private KeywordSpotter? kws;
    private OnlineStream? kwsStream;

    /// <summary>True when an optional local ONNX VAD model (ten-vad / silero_vad) is loaded alongside <see cref="RoomEar"/>.</summary>
    public bool LocalVadActive { get { lock (gate) return vad is not null; } }
    /// <summary>True when local sherpa-onnx KeywordSpotter is loaded for ultra-low-CPU Standby wake-word detection.</summary>
    public bool LocalKwsActive { get { lock (gate) return kws is not null; } }
    /// <summary>True when KWS is actively handling Standby so full Parakeet transcription can stay asleep.</summary>
    public bool KwsHandlingStandby { get { lock (gate) return kws is not null && standbyMode && !UseUkrainianFallback; } }
    /// <summary>When true (Ukrainian-only mode), Standby still routes utterances to Parakeet so "Привіт Джарвіс" works.</summary>
    public bool UseUkrainianFallback { get; set; }
    /// <summary>True to attempt Windows 11 22H2+ WASAPI Hardware Acoustic Echo Cancellation when supported.</summary>
    public bool HardwareAecEnabled { get => hardwareAecEnabled; set => hardwareAecEnabled = value; }
    /// <summary>True when Hardware Acoustic Echo Cancellation is currently active on the open capture stream.</summary>
    public bool HardwareAecActive { get { lock (gate) return aecActive; } }

    public void SetStandbyMode(bool value)
    {
        lock (gate)
        {
            standbyMode = value;
            if (value && kws is not null && kwsStream is not null)
            {
                try { kws.Reset(kwsStream); } catch { }
            }
        }
    }

    /// <summary>True when desktop speakers are actively playing music, video, calls, or speech.</summary>
    public bool MediaPlaying => speakerRms > 0.015f;

    /// <summary>
    /// Marks whether J.A.R.V.I.S. TTS is currently playing. Does NOT deafen the microphone —
    /// instead raises the onset gate so quiet speaker bleed is ignored while user barge-in breaks through.
    /// </summary>
    public void SetPlaybackActive(bool value)
    {
        lock (gate)
        {
            if (value && !playbackActive && !open)
                preRoll.Clear();
            playbackActive = value;
        }
    }

    /// <summary>Temporarily mutes incoming audio while J.A.R.V.I.S. is speaking to prevent feedback loops.</summary>
    public void SetMuted(bool value)
    {
        bool wasOpen = false;
        lock (gate)
        {
            muted = value;
            if (value)
            {
                wasOpen = open;
                open = false;
                preRoll.Clear();
                utterance.Clear();
                rmsBuf.Clear();
                ear = new RoomEar();
                ResetVadLocked();
            }
        }
        if (wasOpen) VoiceChanged?.Invoke(false);
    }

    public bool Active { get { lock (gate) return active; } }

    public string? DeviceId
    {
        get => deviceId;
        set
        {
            if (value == deviceId) return;
            deviceId = value;
            if (Active) { Stop(); Start(); }
        }
    }

    public bool Start()
    {
        return Task.Run(() =>
        {
            lock (gate)
            {
                if (active) return true;
                if (!OpenLocked()) return false;
                active = true;
                open = false;
                ear = new RoomEar();
                preRoll.Clear();
                utterance.Clear();
                rmsBuf.Clear();
                clockSec = 0;
                onsetSec = 0;
                lastVoiceSec = 0;
                loudest = 0;
                ResetVadLocked();
                return true;
            }
        }).GetAwaiter().GetResult();
    }

    public void Stop()
    {
        WasapiRecorder? rec; WasapiCapture? leg; WasapiLoopbackCapture? lb; MMDevice? d, rd; VoiceActivityDetector? localVad; KeywordSpotter? localKws; OnlineStream? localKwsStream; bool wasOpen;
        lock (gate)
        {
            active = false;
            playbackActive = false;
            speakerRms = 0;
            aecActive = false;
            wasOpen = open;
            open = false;
            rec = recorder; leg = legacyCapture; lb = loopback; d = device; rd = aecRenderDevice; localVad = vad; localKws = kws; localKwsStream = kwsStream;
            recorder = null; legacyCapture = null; loopback = null; device = null; aecRenderDevice = null; openId = null;
            vad = null; vadFrame = null; vadFrameFill = 0; vadSpeech = false; vadHeardSpeech = false;
            kws = null; kwsStream = null;
            preRoll.Clear();
            utterance.Clear();
            rmsBuf.Clear();
        }
        if (wasOpen) VoiceChanged?.Invoke(false);
        if (lb is not null)
        {
            try { lb.DataAvailable -= OnLoopbackData; lb.StopRecording(); } catch { }
            try { lb.Dispose(); } catch { }
        }
        if (rec is not null)
        {
            try { rec.DataAvailable -= OnRecorderData; rec.StopRecording(); } catch (Exception e) { Native.Log("openmic stop", e); }
            try { rec.Dispose(); } catch (Exception e) { Native.Log("openmic dispose", e); }
        }
        if (leg is not null)
        {
            try { leg.DataAvailable -= OnData; leg.StopRecording(); } catch (Exception e) { Native.Log("openmic stop", e); }
            try { leg.Dispose(); } catch (Exception e) { Native.Log("openmic dispose", e); }
        }
        if (localVad is not null)
        {
            try { localVad.Dispose(); } catch (Exception e) { Native.Log("openmic vad dispose", e); }
        }
        if (localKwsStream is not null)
        {
            try { localKwsStream.Dispose(); } catch { }
        }
        if (localKws is not null)
        {
            try { localKws.Dispose(); } catch { }
        }
        try { d?.Dispose(); } catch (Exception e) { Native.Log("openmic dispose", e); }
        try { rd?.Dispose(); } catch (Exception e) { Native.Log("openmic aec dispose", e); }
    }

    private MMDeviceEnumerator EnsureEnumeratorLocked()
    {
        if (enumerator is not null) return enumerator;
        enumerator = new MMDeviceEnumerator();
        try
        {
            notices = enumerator.CreateNotificationClient(false);
            notices.DefaultDeviceChanged += (_, e) =>
            {
                if (e.Flow != DataFlow.Capture || e.Role is not (Role.Console or Role.Communications)) return;
                _ = Task.Run(() => DevicesChanged?.Invoke());
                if (deviceId is null && Active) ScheduleReopen();
            };
            notices.DeviceStateChanged += (_, e) =>
            {
                _ = Task.Run(() => DevicesChanged?.Invoke());
                if (e.DeviceId == openId && Active) ScheduleReopen();
            };
        }
        catch (Exception e) { Native.Log("openmic notices", e); }
        return enumerator;
    }

    private void ScheduleReopen()
    {
        if (Interlocked.CompareExchange(ref reopenScheduled, 1, 0) != 0) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(350).ConfigureAwait(false);
                bool wasActive;
                lock (gate) wasActive = active;
                if (!wasActive) return;
                Stop();
                if (!Start()) return;
            }
            catch (Exception e) { Native.Log("openmic reopen", e); }
            finally { Interlocked.Exchange(ref reopenScheduled, 0); }
        });
    }

    private bool OpenLocked()
    {
        try
        {
            var en = EnsureEnumeratorLocked();
            MMDevice? d = null;
            if (deviceId is not null)
            {
                try { d = en.GetDevice(deviceId); if (d.State != DeviceState.Active) { d.Dispose(); d = null; } }
                catch (Exception e) { Native.Log("openmic chosen", e); d = null; }
            }
            if (d is null && !en.TryGetDefaultAudioEndpoint(DataFlow.Capture, Role.Console, out d)
                && !en.TryGetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications, out d))
            {
                Failed?.Invoke("No microphone found. Check Windows Settings, Privacy, Microphone.");
                return false;
            }
            var isHeadset = AudioQuirks.IsBluetoothOrHeadset(d.FriendlyName, d.ID);
            var winBuild = Environment.OSVersion.Version.Build;
            var tryAec = AudioQuirks.ShouldTryHardwareAec(hardwareAecEnabled, isHeadset, winBuild);
            WasapiRecorder? rec = null;
            WasapiCapture? leg = null;
            MMDevice? rd = null;
            bool aecOn = false;
            try
            {
                var targetFmt = WaveFormat.CreateIeeeFloatWaveFormat(16000, 1);
                var vadName = TryLoadLocalVadLocked();
                var kwsLoaded = TryLoadLocalKwsLocked();

                // Tier 1: Win11 22H2+ native WASAPI Acoustic Echo Cancellation + OS 16 kHz mono auto-convert.
                // Build AND StartRecording() run inside this try/catch because Win10 only throws NotSupportedException on StartRecording().
                if (tryAec)
                {
                    try
                    {
                        if (en.TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Console, out var renderDev))
                        {
                            rd = renderDev;
                            rec = new WasapiRecorderBuilder()
                                .WithDevice(d)
                                .WithEventSync()
                                .WithBufferLength(20)
                                .WithCommunicationsMode()
                                .WithEchoCancellationReferenceEndpoint(rd)
                                .WithFormat(targetFmt)
                                .Build();
                            var f1 = rec.WaveFormat;
                            if (Kind(f1) is not { } k1) throw new NotSupportedException("Recording format " + f1);
                            kind = k1; channels = f1.Channels; rate = f1.SampleRate;
                            recorder = rec; aecRenderDevice = rd; device = d; openId = d.ID;
                            rec.DataAvailable += OnRecorderData;
                            rec.StartRecording();
                            var startedRec = rec;
                            startedRec.RecordingStopped += (_, e) =>
                            {
                                if (e.Exception is not null)
                                {
                                    Native.Log("openmic stopped", e.Exception);
                                    lock (gate) { if (!ReferenceEquals(recorder, startedRec)) return; active = false; open = false; aecActive = false; recorder = null; device = null; aecRenderDevice = null; openId = null; }
                                    Failed?.Invoke(AudioQuirks.ClassifyMicError(e.Exception.HResult, e.Exception.Message));
                                }
                            };
                            aecOn = true;
                        }
                    }
                    catch (Exception ex)
                    {
                        Native.Log("openmic aec fallback", ex);
                        if (rec is not null)
                        {
                            try { rec.DataAvailable -= OnRecorderData; } catch { }
                            try { rec.Dispose(); } catch { }
                            rec = null;
                        }
                        if (rd is not null)
                        {
                            try { rd.Dispose(); } catch { }
                            rd = null;
                        }
                        recorder = null; aecRenderDevice = null; aecOn = false;
                    }
                }

                // Tier 2: Communications mode + 16 kHz mono auto-convert (no hardware AEC loopback reference).
                if (!isHeadset && rec is null)
                {
                    try
                    {
                        rec = new WasapiRecorderBuilder()
                            .WithDevice(d)
                            .WithEventSync()
                            .WithBufferLength(20)
                            .WithCommunicationsMode()
                            .WithFormat(targetFmt)
                            .Build();
                        var f2 = rec.WaveFormat;
                        if (Kind(f2) is not { } k2) throw new NotSupportedException("Recording format " + f2);
                        kind = k2; channels = f2.Channels; rate = f2.SampleRate;
                        recorder = rec; device = d; openId = d.ID;
                        rec.DataAvailable += OnRecorderData;
                        rec.StartRecording();
                        var startedRec = rec;
                        startedRec.RecordingStopped += (_, e) =>
                        {
                            if (e.Exception is not null)
                            {
                                Native.Log("openmic stopped", e.Exception);
                                lock (gate) { if (!ReferenceEquals(recorder, startedRec)) return; active = false; open = false; aecActive = false; recorder = null; device = null; aecRenderDevice = null; openId = null; }
                                Failed?.Invoke(AudioQuirks.ClassifyMicError(e.Exception.HResult, e.Exception.Message));
                            }
                        };
                    }
                    catch (Exception ex)
                    {
                        Native.Log("openmic comm fallback", ex);
                        if (rec is not null)
                        {
                            try { rec.DataAvailable -= OnRecorderData; } catch { }
                            try { rec.Dispose(); } catch { }
                            rec = null;
                        }
                        recorder = null;
                    }
                }

                // Tier 3: Classic WasapiCapture fallback (used for Bluetooth HFP headsets and Win10 / fallback endpoints).
                if (rec is null)
                {
                    leg = new WasapiCapture(d, true, 20);
                    var f3 = leg.WaveFormat;
                    if (Kind(f3) is not { } k3) throw new NotSupportedException("Recording format " + f3);
                    kind = k3; channels = f3.Channels; rate = f3.SampleRate;
                    legacyCapture = leg; device = d; openId = d.ID;
                    leg.DataAvailable += OnData;
                    leg.StartRecording();
                    var startedLeg = leg;
                    startedLeg.RecordingStopped += (_, e) =>
                    {
                        if (e.Exception is not null)
                        {
                            Native.Log("openmic stopped", e.Exception);
                            lock (gate) { if (!ReferenceEquals(legacyCapture, startedLeg)) return; active = false; open = false; aecActive = false; legacyCapture = null; device = null; openId = null; }
                            Failed?.Invoke(AudioQuirks.ClassifyMicError(e.Exception.HResult, e.Exception.Message));
                        }
                    };
                }

                aecActive = aecOn;
                AppLog.Info("openmic", $"opened dev=\"{d.FriendlyName}\" headset={isHeadset} aec={aecOn} aecPref={hardwareAecEnabled} build={winBuild} rate={rate} ch={channels} vad={vadName ?? "off"} kws={(kwsLoaded ? "on" : "off")}");
                if (!isHeadset) TryStartLoopbackLocked();
                return true;
            }
            catch
            {
                recorder = null; legacyCapture = null; device = null; aecRenderDevice = null; openId = null; aecActive = false;
                try { vad?.Dispose(); } catch { }
                vad = null; vadFrame = null; vadFrameFill = 0; vadSpeech = false; vadHeardSpeech = false;
                try { rec?.Dispose(); } catch { }
                try { leg?.Dispose(); } catch { }
                try { rd?.Dispose(); } catch { }
                d.Dispose();
                throw;
            }
        }
        catch (Exception e)
        {
            Native.Log("openmic", e);
            Failed?.Invoke(AudioQuirks.ClassifyMicError(e.HResult, e.Message));
            return false;
        }
    }

    /// <summary>
    /// Optionally loads a local ONNX VAD model (<c>ten-vad.onnx</c> or <c>silero_vad.onnx</c>) if present in
    /// <c>%LOCALAPPDATA%\JARVIS\models\vad</c>. Zero downloads; seamlessly falls back to <see cref="RoomEar"/> when absent.
    /// </summary>
    private string? TryLoadLocalVadLocked()
    {
        try { vad?.Dispose(); } catch { }
        vad = null; vadFrame = null; vadFrameFill = 0; vadSpeech = false; vadHeardSpeech = false;

        try
        {
            var vadDir = Path.Combine(SpeechSetup.ModelsFolder, "vad");
            if (!Directory.Exists(vadDir)) return null;

            var tenPath = Path.Combine(vadDir, "ten-vad.onnx");
            var sileroPath = Path.Combine(vadDir, "silero_vad.onnx");
            bool useTen = File.Exists(tenPath);
            bool useSilero = !useTen && File.Exists(sileroPath);
            if (!useTen && !useSilero) return null;

            var config = new VadModelConfig
            {
                SampleRate = AudioMath.SpeechRate,
                NumThreads = 1,
                Provider = "cpu",
                Debug = 0,
            };

            int windowSize;
            string modelName;
            if (useTen)
            {
                windowSize = 256;
                modelName = "ten-vad";
                config.TenVad.Model = Recognizers.NativePath(tenPath);
                config.TenVad.Threshold = 0.5f;
                config.TenVad.MinSilenceDuration = 0.25f;
                config.TenVad.MinSpeechDuration = 0.15f;
                config.TenVad.WindowSize = windowSize;
                config.TenVad.MaxSpeechDuration = (float)MaxUtteranceSec;
            }
            else
            {
                windowSize = 512;
                modelName = "silero-vad";
                config.SileroVad.Model = Recognizers.NativePath(sileroPath);
                config.SileroVad.Threshold = 0.5f;
                config.SileroVad.MinSilenceDuration = 0.25f;
                config.SileroVad.MinSpeechDuration = 0.15f;
                config.SileroVad.WindowSize = windowSize;
                config.SileroVad.MaxSpeechDuration = (float)MaxUtteranceSec;
            }

            vad = new VoiceActivityDetector(config, 5.0f);
            vadFrame = new float[windowSize];
            return modelName;
        }
        catch (Exception ex)
        {
            Native.Log("openmic vad fallback", ex);
            try { vad?.Dispose(); } catch { }
            vad = null; vadFrame = null; vadFrameFill = 0; vadSpeech = false; vadHeardSpeech = false;
            return null;
        }
    }

    private bool TryLoadLocalKwsLocked()
    {
        try { kwsStream?.Dispose(); } catch { }
        try { kws?.Dispose(); } catch { }
        kwsStream = null; kws = null;

        if (!SpeechSetup.KwsInstalled) return false;
        try
        {
            var dir = Path.Combine(SpeechSetup.ModelsFolder, SpeechModels.KwsGigaSpeech.TargetSubfolder);
            var files = SpeechModels.KwsGigaSpeech.Files;
            var cfg = new KeywordSpotterConfig
            {
                FeatConfig = new FeatureConfig { SampleRate = AudioMath.SpeechRate, FeatureDim = 80 },
                ModelConfig = new OnlineModelConfig
                {
                    Transducer = new OnlineTransducerModelConfig
                    {
                        Encoder = Recognizers.NativePath(Path.Combine(dir, files[0])),
                        Decoder = Recognizers.NativePath(Path.Combine(dir, files[1])),
                        Joiner = Recognizers.NativePath(Path.Combine(dir, files[2])),
                    },
                    Tokens = Recognizers.NativePath(Path.Combine(dir, files[3])),
                    NumThreads = 1,
                    Provider = "cpu",
                    Debug = 0,
                },
                MaxActivePaths = 4,
                NumTrailingBlanks = 1,
                KeywordsScore = 1.5f,
                KeywordsThreshold = 0.25f,
                KeywordsFile = Recognizers.NativePath(Path.Combine(dir, "keywords.txt")),
            };
            kws = new KeywordSpotter(cfg);
            kwsStream = kws.CreateStream();
            return true;
        }
        catch (Exception ex)
        {
            Native.Log("openmic kws fallback", ex);
            try { kwsStream?.Dispose(); } catch { }
            try { kws?.Dispose(); } catch { }
            kwsStream = null; kws = null;
            return false;
        }
    }

    private void ResetVadLocked()
    {
        vadFrameFill = 0;
        vadSpeech = false;
        vadHeardSpeech = false;
        if (vad is not null)
        {
            try { vad.Reset(); } catch { }
        }
    }

    private void FeedVadSampleLocked(float sample)
    {
        if (vad is null || vadFrame is null) return;
        vadFrame[vadFrameFill++] = sample;
        if (vadFrameFill < vadFrame.Length) return;
        vadFrameFill = 0;
        try
        {
            vad.AcceptWaveform(vadFrame);
            vadSpeech = vad.IsSpeechDetected();
            if (vadSpeech && open) vadHeardSpeech = true;
            while (!vad.IsEmpty()) vad.Pop();
        }
        catch (Exception ex)
        {
            Native.Log("openmic vad runtime fallback", ex);
            try { vad.Dispose(); } catch { }
            vad = null; vadFrame = null; vadFrameFill = 0; vadSpeech = false; vadHeardSpeech = false;
        }
    }

    private void TryStartLoopbackLocked()
    {
        try
        {
            if (enumerator is not null && enumerator.TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Console, out var renderDev))
            {
                using (renderDev)
                {
                    if (AudioQuirks.IsBluetoothOrHeadset(renderDev.FriendlyName, renderDev.ID))
                        return;
                }
            }
            var lb = new WasapiLoopbackCapture();
            if (Kind(lb.WaveFormat) is { } k)
            {
                loopKind = k;
                loopChannels = lb.WaveFormat.Channels;
                loopback = lb;
                lb.DataAvailable += OnLoopbackData;
                lb.StartRecording();
            }
            else lb.Dispose();
        }
        catch (Exception e)
        {
            // Speaker loopback is strictly best-effort so audio driver quirks never break mic capture.
            Native.Log("loopback", e);
        }
    }

    private void OnLoopbackData(object? sender, WaveInEventArgs e)
    {
        try
        {
            if (e.BytesRecorded <= 0 || loopChannels <= 0)
            {
                speakerRms *= 0.85f;
                return;
            }
            loopScratch.Clear();
            var peak = AudioMath.AppendMono(e.Buffer.AsSpan(0, e.BytesRecorded), loopKind, loopChannels, loopScratch);
            double sum = 0;
            for (int i = 0; i < loopScratch.Count; i++) { var s = loopScratch[i]; sum += s * s; }
            var rms = loopScratch.Count > 0 ? (float)Math.Sqrt(sum / loopScratch.Count) : 0f;
            var smooth = speakerRms * 0.72f + Math.Max(rms, peak * 0.35f) * 0.28f;
            speakerRms = smooth;
        }
        catch { }
    }

    private void OnRecorderData(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags, long devicePosition, long qpcPosition)
    {
        if (buffer.IsEmpty || (flags & AudioClientBufferFlags.Silent) != 0) return;
        ProcessSamples(recorder, buffer);
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0) return;
        ProcessSamples(sender, e.Buffer.AsSpan(0, e.BytesRecorded));
    }

    private void ProcessSamples(object? sender, ReadOnlySpan<byte> bytes)
    {
        float[]? readyAudio = null;
        int readyRate = 0;
        bool? voiceEvent = null;
        string? wakeHit = null;

        lock (gate)
        {
            if (!active || muted || (!ReferenceEquals(sender, recorder) && !ReferenceEquals(sender, legacyCapture)) || rate <= 0) return;
            scratch.Clear();
            var chunkPeak = AudioMath.AppendMono(bytes, kind, channels, scratch);
            if (scratch.Count == 0) return;
            if (!standbyMode) AudioMeter.PushMic(scratch);

            // Ultra-low-CPU local KWS Standby path: skip heavy Parakeet transcription while waiting for "Hey Jarvis".
            if (standbyMode && kws is not null && kwsStream is not null && !playbackActive)
            {
                try
                {
                    var samples16k = rate == AudioMath.SpeechRate ? scratch.ToArray() : AudioMath.Resample(scratch.ToArray(), rate);
                    if (samples16k.Length > 0)
                    {
                        kwsStream.AcceptWaveform(AudioMath.SpeechRate, samples16k);
                        while (kws.IsReady(kwsStream))
                            kws.Decode(kwsStream);
                        var kw = kws.GetResult(kwsStream)?.Keyword;
                        if (!string.IsNullOrWhiteSpace(kw))
                        {
                            kws.Reset(kwsStream);
                            wakeHit = kw.Trim();
                        }
                    }
                }
                catch (Exception ex)
                {
                    Native.Log("openmic kws runtime", ex);
                    try { kwsStream?.Dispose(); } catch { }
                    try { kws?.Dispose(); } catch { }
                    kwsStream = null; kws = null;
                }
                if (wakeHit is not null || (kws is not null && !UseUkrainianFallback))
                {
                    if (wakeHit is not null)
                    {
                        // Fire outside lock below.
                    }
                    else
                    {
                        return;
                    }
                }
            }
            if (wakeHit is not null)
            {
                open = false;
                preRoll.Clear();
                utterance.Clear();
                rmsBuf.Clear();
            }
            else
            {

            var winSamples = Math.Max(1, rate / 100); // ~10 ms RMS window
            var dt = (double)winSamples / rate;
            var keepPre = rate * PreRollMs / 1000;
            var maxSamples = (int)(rate * MaxUtteranceSec);

            // Feed optional local ONNX VAD at 16 kHz if capture rate differs from 16 kHz.
            if (vad is not null && rate != AudioMath.SpeechRate)
            {
                var resampledForVad = AudioMath.Resample(scratch.ToArray(), rate);
                for (int vi = 0; vi < resampledForVad.Length; vi++) FeedVadSampleLocked(resampledForVad[vi]);
            }

            foreach (var sample in scratch)
            {
                if (vad is not null && rate == AudioMath.SpeechRate)
                    FeedVadSampleLocked(sample);

                rmsBuf.Add(sample);
                if (open)
                {
                    utterance.Add(sample);
                    var abs = Math.Abs(sample);
                    if (abs > loudest) loudest = abs;
                }
                else
                {
                    preRoll.Enqueue(sample);
                    while (preRoll.Count > keepPre) preRoll.Dequeue();
                }

                if (rmsBuf.Count < winSamples) continue;
                double sumSq = 0;
                for (int i = 0; i < rmsBuf.Count; i++) { var s = rmsBuf[i]; sumSq += s * s; }
                var rms = (float)Math.Sqrt(sumSq / rmsBuf.Count);
                rmsBuf.Clear();
                clockSec += dt;

                var effectiveRms = rms;
                // Strongly reject speaker bleed while J.A.R.V.I.S. is speaking, while still allowing loud close-mic interrupts.
                if (playbackActive && !open)
                    effectiveRms = Math.Max(0f, rms - Math.Max(0.03f, speakerRms * 0.90f));
                else if (speakerRms > 0.02f && !open)
                    effectiveRms = Math.Max(0f, rms - speakerRms * 0.25f);

                // When optional local ONNX VAD is active, attenuate non-speech onset energy so key taps/bumps do not open.
                if (vad is not null && !open && !vadSpeech)
                    effectiveRms *= 0.25f;

                var edge = ear.Hear(effectiveRms, dt, clockSec);
                if (edge == RoomEar.Edge.Began)
                {
                    if (!open)
                    {
                        open = true;
                        onsetSec = ear.Onset ?? clockSec;
                        lastVoiceSec = clockSec;
                        loudest = chunkPeak;
                        vadHeardSpeech = vadSpeech;
                        utterance.Clear();
                        utterance.AddRange(preRoll);
                        preRoll.Clear();
                        voiceEvent = true;
                    }
                    else
                    {
                        lastVoiceSec = clockSec;
                        if (vadSpeech) vadHeardSpeech = true;
                    }
                }
                else if (ear.Voiced || (vad is not null && vadSpeech))
                {
                    lastVoiceSec = clockSec;
                    if (vadSpeech) vadHeardSpeech = true;
                }

                if (!open) continue;

                if (utterance.Count >= maxSamples)
                {
                    if (loudest >= 0.01f && (vad is null || vadHeardSpeech))
                    {
                        readyAudio = utterance.ToArray();
                        readyRate = rate;
                    }
                    utterance.Clear();
                    open = false;
                    vadHeardSpeech = false;
                    voiceEvent = false;
                    continue;
                }

                if (ear.Voiced || (vad is not null && vadSpeech)) continue;

                // Ignore brief clicks and key taps.
                if (ear.Quiet >= NoiseQuietSec && (ear.LastVoice ?? lastVoiceSec) - onsetSec < ShortNoiseSec)
                {
                    utterance.Clear();
                    open = false;
                    vadHeardSpeech = false;
                    voiceEvent = false;
                    continue;
                }

                if (ear.Quiet >= EndPauseSec)
                {
                    if (loudest >= 0.01f && utterance.Count > 0 && (vad is null || vadHeardSpeech))
                    {
                        readyAudio = utterance.ToArray();
                        readyRate = rate;
                    }
                    utterance.Clear();
                    open = false;
                    vadHeardSpeech = false;
                    voiceEvent = false;
                }
            }
            }
        }

        if (wakeHit is { Length: > 0 } hit)
        {
            AppLog.Info("kws", $"wake detected: {hit}");
            WakeWordDetected?.Invoke(hit);
            return;
        }
        if (voiceEvent is { } v) VoiceChanged?.Invoke(v);
        if (readyAudio is { Length: > 0 } raw)
        {
            _ = Task.Run(() =>
            {
                var resampled = AudioMath.Resample(raw, readyRate);
                if (resampled.Length > 0) UtteranceReady?.Invoke(resampled);
            });
        }
    }

    private static readonly Guid FloatFormat = new("00000003-0000-0010-8000-00aa00389b71");
    private static readonly Guid PcmFormat = new("00000001-0000-0010-8000-00aa00389b71");

    private static SampleKind? Kind(WaveFormat f)
    {
        var encoding = f.Encoding;
        if (f is WaveFormatExtensible x)
            encoding = x.SubFormat == FloatFormat ? WaveFormatEncoding.IeeeFloat : x.SubFormat == PcmFormat ? WaveFormatEncoding.Pcm : encoding;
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
        Stop();
        MMDeviceNotificationClient? n;
        MMDeviceEnumerator? en;
        lock (gate) { n = notices; en = enumerator; notices = null; enumerator = null; }
        try { n?.Dispose(); } catch { }
        try { en?.Dispose(); } catch { }
    }
}
