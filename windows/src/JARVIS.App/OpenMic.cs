#pragma warning disable CS0618
using System.Buffers;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using JARVIS.Core;
using SherpaOnnx;

namespace JARVIS.App;

/// <summary>
/// Continuous WASAPI microphone listener powered by <see cref="RoomEar"/> + optional local ONNX VAD/KWS.
/// Keeps the real-time WASAPI audio callback completely lock-free (decodes into pooled frames and dispatches
/// to a dedicated background DSP consumer so ONNX KWS/VAD never stalls audio capture).
/// Supports SIMD polyphase resampling via <see cref="AudioMath"/>, adaptive 0.24 s neural-VAD endpointing
/// on short commands, parallel owner voiceprint verification via <see cref="VoiceBiometrics"/>, and a shared
/// loopback audio tap for <see cref="AudioCaptureHub"/>. Audio stays strictly in memory.
/// </summary>
internal sealed class OpenMic : IDisposable
{
    public const int PreRollMs = 500;
    public const double ShortNoiseSec = 0.15;
    public const double NoiseQuietSec = 0.30;
    public const double FastVadEndPauseSec = 0.24;
    public const double ShortCommandSec = 2.4;
    public const double EndPauseSec = 0.42;
    public const double MaxUtteranceSec = 30.0;

    /// <summary>Actual silence endpointing pause (ms) that finalized the most recent utterance.</summary>
    public int LastEndpointingPauseMs { get; private set; }

    private readonly record struct CaptureFrame(float[] Buffer, int Count, int SampleRate, float Peak, int SessionId);

    /// <summary>Raised when speech starts (true) or the utterance ends/discards (false).</summary>
    public event Action<bool>? VoiceChanged;
    /// <summary>Raised with 16 kHz mono PCM samples when an utterance finishes after a natural pause.</summary>
    public event Action<float[]>? UtteranceReady;
    /// <summary>Raised when local sherpa-onnx KeywordSpotter detects the wake word in Standby mode.</summary>
    public event Action<string>? WakeWordDetected;
    /// <summary>Raised when the local DSP classifier hears a Double-Clap or Finger-Snap.</summary>
    public event Action<AcousticTriggerKind>? AcousticTriggerDetected;
    /// <summary>Raised if the microphone cannot open or disconnects while active.</summary>
    public event Action<string>? Failed;
    /// <summary>Raised when audio capture devices are plugged in, removed, or change default.</summary>
    public event Action? DevicesChanged;
    /// <summary>Shared desktop loopback tap emitting (mono float32 samples, sampleRate) for Meeting/Subtitles reuse.</summary>
    public event Action<float[], int>? LoopbackAudioReceived;

    private readonly object gate = new();
    private readonly object dspGate = new();
    private readonly CancellationTokenSource lifetimeCts = new();
    private readonly Channel<CaptureFrame> audioChannel;
    private readonly Task consumerTask;

    private MMDeviceEnumerator? enumerator;
    private MMDeviceNotificationClient? notices;
    private volatile string? openId;
    private int reopenScheduled;
    private int sessionId;

    private WasapiRecorder? recorder;
    private WasapiCapture? legacyCapture;
    private WasapiLoopbackCapture? loopback;
    private MMDevice? device, aecRenderDevice;

    // Lock-free snapshot fields read by real-time WASAPI capture callback (never takes gate/dspGate).
    private volatile object? activeCaptureRef;
    private volatile int captureRate;
    private volatile int captureChannels;
    private volatile SampleKind captureKind;
    private volatile bool activeFlag;
    private volatile bool mutedFlag;
    private volatile bool standbyFlag;

    private SampleKind loopKind;
    private int loopChannels, loopRate;
    private readonly List<float> loopScratch = new();
    private volatile float speakerRms;

    // DSP consumer state protected by dspGate (never touched by real-time WASAPI callback).
    private RoomEar ear = new();
    private readonly AcousticTriggerDetector acousticDetector = new();
    private readonly Queue<float> preRoll = new();
    private readonly List<float> utterance = new();
    private readonly List<float> rmsBuf = new();
    private bool open, playbackActive;
    private bool hardwareAecEnabled = true;
    private bool aecActive;
    private double clockSec, onsetSec, lastVoiceSec;
    private float loudest;
    private string? deviceId;
    private VoiceActivityDetector? vad;
    private float[]? vadFrame;
    private int vadFrameFill;
    private bool vadSpeech, vadHeardSpeech;
    private KeywordSpotter? kws;
    private OnlineStream? kwsStream;

    /// <summary>Optional owner voiceprint verifier run in parallel with STT on every utterance.</summary>
    public VoiceBiometrics? Biometrics { get; set; }
    /// <summary>True when the most recently completed utterance passed owner voiceprint verification (or Voice Lock was bypassed/disabled).</summary>
    public bool LastUtteranceOwnerVerified { get; private set; } = true;
    /// <summary>Cosine similarity score of the most recently verified utterance.</summary>
    public float LastUtteranceOwnerScore { get; private set; } = 1f;
    /// <summary>True when the most recent utterance bypassed voiceprint gating because it was a short urgent command (&lt; 1.0 s).</summary>
    public bool LastUtteranceBypassedShort { get; private set; }
    /// <summary>In-flight biometric verification task launched in parallel with STT for the latest utterance.</summary>
    public Task<(bool IsOwner, float Score, bool BypassedShortCommand)> LastVerificationTask { get; private set; } =
        Task.FromResult((true, 1f, true));

    /// <summary>True when an optional local ONNX VAD model (ten-vad / silero_vad) is loaded alongside <see cref="RoomEar"/>.</summary>
    public bool LocalVadActive { get { lock (dspGate) return vad is not null; } }
    /// <summary>True when local sherpa-onnx KeywordSpotter is loaded for ultra-low-CPU Standby wake-word detection.</summary>
    public bool LocalKwsActive { get { lock (dspGate) return kws is not null; } }
    /// <summary>True when KWS is actively handling Standby so full Parakeet transcription can stay asleep.</summary>
    public bool KwsHandlingStandby { get { lock (dspGate) return kws is not null && standbyFlag && !UseUkrainianFallback; } }
    /// <summary>When true (Ukrainian-only mode), Standby still routes utterances to Parakeet so "Привіт Джарвіс" works.</summary>
    public bool UseUkrainianFallback { get; set; }
    /// <summary>When true, listens locally on the open mic for Double-Clap and Finger-Snap triggers.</summary>
    public bool AcousticTriggersEnabled { get; set; }
    /// <summary>True to attempt Windows 11 22H2+ WASAPI Hardware Acoustic Echo Cancellation when supported.</summary>
    public bool HardwareAecEnabled { get => hardwareAecEnabled; set => hardwareAecEnabled = value; }
    /// <summary>True when Hardware Acoustic Echo Cancellation is currently active on the open capture stream.</summary>
    public bool HardwareAecActive { get { lock (gate) return aecActive; } }

    public OpenMic()
    {
        audioChannel = Channel.CreateBounded<CaptureFrame>(
            new BoundedChannelOptions(32)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false,
            },
            static dropped => ArrayPool<float>.Shared.Return(dropped.Buffer));
        consumerTask = Task.Run(() => ConsumerLoopAsync(lifetimeCts.Token));
    }

    public void SetStandbyMode(bool value)
    {
        standbyFlag = value;
        lock (dspGate)
        {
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
        lock (dspGate)
        {
            if (value && !playbackActive && !open)
                preRoll.Clear();
            playbackActive = value;
        }
    }

    /// <summary>Temporarily mutes incoming audio while J.A.R.V.I.S. is speaking to prevent feedback loops.</summary>
    public void SetMuted(bool value)
    {
        mutedFlag = value;
        bool wasOpen = false;
        if (value)
        {
            lock (dspGate)
            {
                wasOpen = open;
                open = false;
                preRoll.Clear();
                utterance.Clear();
                rmsBuf.Clear();
                ear = new RoomEar();
                acousticDetector.Reset();
                ResetVadLocked();
            }
        }
        if (wasOpen) VoiceChanged?.Invoke(false);
    }

    public bool Active => activeFlag;
    /// <summary>True when OpenMic currently holds an active desktop loopback stream that can feed <see cref="AudioCaptureHub"/>.</summary>
    public bool HasActiveLoopback { get { lock (gate) return activeFlag && loopback is not null; } }

    public string? DeviceId
    {
        get => deviceId;
        set
        {
            if (value == deviceId) return;
            deviceId = value;
            if (Active) _ = Task.Run(async () => { Stop(); await StartAsync().ConfigureAwait(false); });
        }
    }

    /// <summary>Asynchronous non-blocking startup so opening WASAPI/VAD/KWS never stalls the WPF UI thread.</summary>
    public Task<bool> StartAsync()
    {
        return Task.Run(() =>
        {
            lock (gate)
            {
                if (activeFlag) return true;
                var newSession = Interlocked.Increment(ref sessionId);
                lock (dspGate)
                {
                    open = false;
                    ear = new RoomEar();
                    acousticDetector.Reset();
                    preRoll.Clear();
                    utterance.Clear();
                    rmsBuf.Clear();
                    clockSec = 0;
                    onsetSec = 0;
                    lastVoiceSec = 0;
                    loudest = 0;
                }
                if (!OpenLocked(newSession)) return false;
                return true;
            }
        });
    }

    public bool Start() => StartAsync().GetAwaiter().GetResult();

    public void Stop()
    {
        Interlocked.Increment(ref sessionId);
        activeFlag = false;
        activeCaptureRef = null;

        WasapiRecorder? rec;
        WasapiCapture? leg;
        WasapiLoopbackCapture? lb;
        MMDevice? d, rd;

        lock (gate)
        {
            speakerRms = 0;
            aecActive = false;
            rec = recorder; leg = legacyCapture; lb = loopback; d = device; rd = aecRenderDevice;
            recorder = null; legacyCapture = null; loopback = null; device = null; aecRenderDevice = null; openId = null;
        }

        // Stop and dispose WASAPI devices strictly outside locks so capture threads exit without deadlocking.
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
        try { d?.Dispose(); } catch (Exception e) { Native.Log("openmic dispose", e); }
        try { rd?.Dispose(); } catch (Exception e) { Native.Log("openmic aec dispose", e); }

        VoiceActivityDetector? localVad;
        KeywordSpotter? localKws;
        OnlineStream? localKwsStream;
        bool wasOpen;

        lock (dspGate)
        {
            playbackActive = false;
            wasOpen = open;
            open = false;
            localVad = vad; localKws = kws; localKwsStream = kwsStream;
            vad = null; vadFrame = null; vadFrameFill = 0; vadSpeech = false; vadHeardSpeech = false;
            kws = null; kwsStream = null;
            preRoll.Clear();
            utterance.Clear();
            rmsBuf.Clear();
        }

        if (wasOpen) VoiceChanged?.Invoke(false);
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
                if (!activeFlag) return;
                Stop();
                await StartAsync().ConfigureAwait(false);
            }
            catch (Exception e) { Native.Log("openmic reopen", e); }
            finally { Interlocked.Exchange(ref reopenScheduled, 0); }
        });
    }

    private bool OpenLocked(int currentSession)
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
                string? vadName;
                bool kwsLoaded;
                lock (dspGate)
                {
                    vadName = TryLoadLocalVadLocked();
                    kwsLoaded = TryLoadLocalKwsLocked();
                }

                // Tier 1: Win11 22H2+ native WASAPI Acoustic Echo Cancellation + OS 16 kHz mono auto-convert.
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
                            captureKind = k1; captureChannels = f1.Channels; captureRate = f1.SampleRate;
                            recorder = rec; aecRenderDevice = rd; device = d; openId = d.ID;
                            activeCaptureRef = rec;
                            activeFlag = true;
                            rec.DataAvailable += OnRecorderData;
                            rec.StartRecording();
                            var startedRec = rec;
                            startedRec.RecordingStopped += (_, e) =>
                            {
                                if (e.Exception is not null)
                                {
                                    Native.Log("openmic stopped", e.Exception);
                                    lock (gate)
                                    {
                                        if (!ReferenceEquals(recorder, startedRec)) return;
                                        activeFlag = false; activeCaptureRef = null; aecActive = false;
                                        recorder = null; device = null; aecRenderDevice = null; openId = null;
                                    }
                                    lock (dspGate) open = false;
                                    Failed?.Invoke(AudioQuirks.ClassifyMicError(e.Exception.HResult, e.Exception.Message));
                                }
                            };
                            aecOn = true;
                        }
                    }
                    catch (Exception ex)
                    {
                        Native.Log("openmic aec fallback", ex);
                        activeFlag = false;
                        activeCaptureRef = null;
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
                        captureKind = k2; captureChannels = f2.Channels; captureRate = f2.SampleRate;
                        recorder = rec; device = d; openId = d.ID;
                        activeCaptureRef = rec;
                        activeFlag = true;
                        rec.DataAvailable += OnRecorderData;
                        rec.StartRecording();
                        var startedRec = rec;
                        startedRec.RecordingStopped += (_, e) =>
                        {
                            if (e.Exception is not null)
                            {
                                Native.Log("openmic stopped", e.Exception);
                                lock (gate)
                                {
                                    if (!ReferenceEquals(recorder, startedRec)) return;
                                    activeFlag = false; activeCaptureRef = null; aecActive = false;
                                    recorder = null; device = null; aecRenderDevice = null; openId = null;
                                }
                                lock (dspGate) open = false;
                                Failed?.Invoke(AudioQuirks.ClassifyMicError(e.Exception.HResult, e.Exception.Message));
                            }
                        };
                    }
                    catch (Exception ex)
                    {
                        Native.Log("openmic comm fallback", ex);
                        activeFlag = false;
                        activeCaptureRef = null;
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
                    captureKind = k3; captureChannels = f3.Channels; captureRate = f3.SampleRate;
                    legacyCapture = leg; device = d; openId = d.ID;
                    activeCaptureRef = leg;
                    activeFlag = true;
                    leg.DataAvailable += OnData;
                    leg.StartRecording();
                    var startedLeg = leg;
                    startedLeg.RecordingStopped += (_, e) =>
                    {
                        if (e.Exception is not null)
                        {
                            Native.Log("openmic stopped", e.Exception);
                            lock (gate)
                            {
                                if (!ReferenceEquals(legacyCapture, startedLeg)) return;
                                activeFlag = false; activeCaptureRef = null; aecActive = false;
                                legacyCapture = null; device = null; openId = null;
                            }
                            lock (dspGate) open = false;
                            Failed?.Invoke(AudioQuirks.ClassifyMicError(e.Exception.HResult, e.Exception.Message));
                        }
                    };
                }

                aecActive = aecOn;
                AppLog.Info("openmic", $"opened dev=\"{d.FriendlyName}\" headset={isHeadset} aec={aecOn} aecPref={hardwareAecEnabled} build={winBuild} rate={captureRate} ch={captureChannels} vad={vadName ?? "off"} kws={(kwsLoaded ? "on" : "off")} sid={currentSession}");
                if (!isHeadset) TryStartLoopbackLocked();
                return true;
            }
            catch
            {
                activeFlag = false;
                activeCaptureRef = null;
                recorder = null; legacyCapture = null; device = null; aecRenderDevice = null; openId = null; aecActive = false;
                lock (dspGate)
                {
                    try { vad?.Dispose(); } catch { }
                    try { kwsStream?.Dispose(); } catch { }
                    try { kws?.Dispose(); } catch { }
                    vad = null; vadFrame = null; vadFrameFill = 0; vadSpeech = false; vadHeardSpeech = false;
                    kws = null; kwsStream = null;
                }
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

    private void FeedVadSpanLocked(ReadOnlySpan<float> samples16k)
    {
        if (vad is null || vadFrame is null) return;
        for (int i = 0; i < samples16k.Length; i++)
        {
            vadFrame[vadFrameFill++] = samples16k[i];
            if (vadFrameFill < vadFrame.Length) continue;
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
                return;
            }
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
                loopRate = Math.Max(8000, lb.WaveFormat.SampleRate);
                loopback = lb;
                lb.DataAvailable += OnLoopbackData;
                lb.StartRecording();
            }
            else lb.Dispose();
        }
        catch (Exception e)
        {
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
            var span = CollectionsMarshal.AsSpan(loopScratch);
            var rms = AudioMath.ComputeRms(span);
            var smooth = speakerRms * 0.72f + Math.Max(rms, peak * 0.35f) * 0.28f;
            speakerRms = smooth;

            if (LoopbackAudioReceived is { } tap && span.Length > 0)
            {
                try { tap(span.ToArray(), loopRate); }
                catch (Exception ex) { Native.Log("openmic loopback tap", ex); }
            }
        }
        catch { }
    }

    private void OnRecorderData(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags, long devicePosition, long qpcPosition)
    {
        if (buffer.IsEmpty || (flags & AudioClientBufferFlags.Silent) != 0) return;
        EnqueueRealTimeSamples(recorder, buffer);
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0) return;
        EnqueueRealTimeSamples(sender, e.Buffer.AsSpan(0, e.BytesRecorded));
    }

    /// <summary>
    /// Lock-free real-time WASAPI producer: decodes bytes into a pooled float buffer and pushes onto the
    /// bounded ring channel in microseconds so ONNX VAD/KWS never stalls the OS audio thread.
    /// </summary>
    private void EnqueueRealTimeSamples(object? sender, ReadOnlySpan<byte> bytes)
    {
        if (!activeFlag || mutedFlag || sender is null || !ReferenceEquals(sender, activeCaptureRef)) return;
        var rate = captureRate;
        var ch = captureChannels;
        var kind = captureKind;
        if (rate <= 0 || ch <= 0) return;

        var frameBytes = AudioMath.BytesPerSample(kind) * ch;
        var maxFrames = bytes.Length / frameBytes;
        if (maxFrames <= 0) return;

        var rented = ArrayPool<float>.Shared.Rent(maxFrames);
        var count = AudioMath.DecodeMono(bytes, kind, ch, rented.AsSpan(0, maxFrames), out var peak);
        if (count <= 0)
        {
            ArrayPool<float>.Shared.Return(rented);
            return;
        }

        if (!standbyFlag)
            AudioMeter.PushMic(new ArraySegment<float>(rented, 0, count));

        var frame = new CaptureFrame(rented, count, rate, peak, Volatile.Read(ref sessionId));
        if (!audioChannel.Writer.TryWrite(frame))
            ArrayPool<float>.Shared.Return(rented);
    }

    private async Task ConsumerLoopAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var frame in audioChannel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    ProcessFrameOnConsumer(frame);
                }
                catch (Exception ex)
                {
                    Native.Log("openmic consumer", ex);
                }
                finally
                {
                    ArrayPool<float>.Shared.Return(frame.Buffer);
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private void ProcessFrameOnConsumer(CaptureFrame frame)
    {
        if (!activeFlag || mutedFlag || frame.SessionId != Volatile.Read(ref sessionId))
            return;

        float[]? readyAudio = null;
        int readyRate = 0;
        bool? voiceEvent = null;
        string? wakeHit = null;
        var acousticHit = AcousticTriggerKind.None;

        var samples = frame.Buffer.AsSpan(0, frame.Count);
        var rate = frame.SampleRate;
        var chunkPeak = frame.Peak;

        lock (dspGate)
        {
            if (!activeFlag || mutedFlag || frame.SessionId != Volatile.Read(ref sessionId) || rate <= 0)
                return;

            // Hands-free Double-Clap / Finger-Snap classifier runs in active & standby modes (never during playback or speech).
            if (AcousticTriggersEnabled && !playbackActive && !mutedFlag && !open && !vadSpeech)
            {
                acousticHit = acousticDetector.Process(samples, rate, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            }

            // Ultra-low-CPU local KWS Standby path: skip heavy Parakeet transcription while waiting for "Hey Jarvis".
            if (standbyFlag && kws is not null && kwsStream is not null && !playbackActive)
            {
                try
                {
                    var samples16k = rate == AudioMath.SpeechRate
                        ? samples.ToArray()
                        : AudioMath.Resample(samples, rate);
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

                if (wakeHit is not null)
                {
                    open = false;
                    preRoll.Clear();
                    utterance.Clear();
                    rmsBuf.Clear();
                }
                else if (kws is not null && !UseUkrainianFallback)
                {
                    return;
                }
            }

            if (wakeHit is null)
            {
                var winSamples = Math.Max(1, rate / 100); // ~10 ms RMS window
                var dt = (double)winSamples / rate;
                var keepPre = rate * PreRollMs / 1000;
                var maxSamples = (int)(rate * MaxUtteranceSec);

                // Feed optional local ONNX VAD at 16 kHz via zero-alloc pooled SIMD resampler when capture rate != 16 kHz.
                if (vad is not null && rate != AudioMath.SpeechRate)
                {
                    var need = AudioMath.ResampledLength(samples.Length, rate);
                    var resampledBuf = ArrayPool<float>.Shared.Rent(need);
                    try
                    {
                        var got = AudioMath.Resample(samples, resampledBuf.AsSpan(0, need), rate);
                        FeedVadSpanLocked(resampledBuf.AsSpan(0, got));
                    }
                    finally
                    {
                        ArrayPool<float>.Shared.Return(resampledBuf);
                    }
                }

                for (int si = 0; si < samples.Length; si++)
                {
                    var sample = samples[si];
                    if (vad is not null && rate == AudioMath.SpeechRate)
                        FeedVadSpanLocked(samples.Slice(si, 1));

                    rmsBuf.Add(sample);
                    if (open)
                    {
                        utterance.Add(sample);
                        var abs = MathF.Abs(sample);
                        if (abs > loudest) loudest = abs;
                    }
                    else
                    {
                        preRoll.Enqueue(sample);
                        while (preRoll.Count > keepPre) preRoll.Dequeue();
                    }

                    if (rmsBuf.Count < winSamples) continue;
                    var rms = AudioMath.ComputeRms(CollectionsMarshal.AsSpan(rmsBuf));
                    rmsBuf.Clear();
                    clockSec += dt;

                    var effectiveRms = rms;
                    if (playbackActive && !open)
                        effectiveRms = Math.Max(0f, rms - Math.Max(0.03f, speakerRms * 0.90f));
                    else if (speakerRms > 0.02f && !open)
                        effectiveRms = Math.Max(0f, rms - speakerRms * 0.25f);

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
                            LastEndpointingPauseMs = (int)Math.Round(ear.Quiet * 1000.0);
                        }
                        utterance.Clear();
                        open = false;
                        vadHeardSpeech = false;
                        voiceEvent = false;
                        continue;
                    }

                    if (ear.Voiced || (vad is not null && vadSpeech)) continue;

                    // Ignore brief clicks and key taps.
                    var spokenDurSec = Math.Max(0.0, (ear.LastVoice ?? lastVoiceSec) - onsetSec);
                    if (ear.Quiet >= NoiseQuietSec && spokenDurSec < ShortNoiseSec)
                    {
                        utterance.Clear();
                        open = false;
                        vadHeardSpeech = false;
                        voiceEvent = false;
                        continue;
                    }

                    // Adaptive endpointing: tighten pause to 0.24s on short commands (< 2.4s) when neural VAD is active.
                    var endPause = (vad is not null && spokenDurSec < ShortCommandSec) ? FastVadEndPauseSec : EndPauseSec;
                    if (ear.Quiet >= endPause)
                    {
                        if (loudest >= 0.01f && utterance.Count > 0 && (vad is null || vadHeardSpeech))
                        {
                            readyAudio = utterance.ToArray();
                            readyRate = rate;
                            LastEndpointingPauseMs = (int)Math.Round(ear.Quiet * 1000.0);
                        }
                        utterance.Clear();
                        open = false;
                        vadHeardSpeech = false;
                        voiceEvent = false;
                    }
                }
            }
        }

        if (acousticHit != AcousticTriggerKind.None)
        {
            AppLog.Info("acoustic", $"trigger detected: {acousticHit}");
            AcousticTriggerDetected?.Invoke(acousticHit);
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
                var resampled = readyRate == AudioMath.SpeechRate
                    ? raw
                    : AudioMath.Resample(raw.AsSpan(), readyRate);
                if (resampled.Length == 0) return;

                // Run VoiceBiometrics verification in parallel with Parakeet STT (0 ms added turn latency).
                var bio = Biometrics;
                if (bio is not null)
                {
                    var verifyTask = Task.Run(() =>
                    {
                        var res = bio.Verify(resampled);
                        LastUtteranceOwnerVerified = res.IsOwner;
                        LastUtteranceOwnerScore = res.Score;
                        LastUtteranceBypassedShort = res.BypassedShortCommand;
                        return res;
                    });
                    LastVerificationTask = verifyTask;
                }
                else
                {
                    LastUtteranceOwnerVerified = true;
                    LastUtteranceOwnerScore = 1f;
                    LastUtteranceBypassedShort = false;
                    LastVerificationTask = Task.FromResult((true, 1f, false));
                }

                UtteranceReady?.Invoke(resampled);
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
        audioChannel.Writer.TryComplete();
        try { lifetimeCts.Cancel(); } catch { }
        try { consumerTask.Wait(500); } catch { }
        lifetimeCts.Dispose();

        MMDeviceNotificationClient? n;
        MMDeviceEnumerator? en;
        lock (gate) { n = notices; en = enumerator; notices = null; enumerator = null; }
        try { n?.Dispose(); } catch { }
        try { en?.Dispose(); } catch { }
    }
}
