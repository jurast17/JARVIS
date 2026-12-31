using System.Collections;
using System.IO;
using System.Runtime.InteropServices;
using JARVIS.Core;
using NAudio.Wave;
using PiperPhonemize;
using SherpaOnnx;

namespace JARVIS.App;

internal sealed record LocalTtsRequest(
    string Text,
    string Engine,
    bool Ukrainian,
    string LanguageMode,
    string? KokoroVoice,
    int SupertonicVoice,
    int SupertonicSteps,
    float Speed,
    string? PocketRefWavPath);

/// <summary>
/// Lazy-loaded offline neural TTS host powered by the bundled <c>sherpa-onnx 2.0.4</c> runtime:
/// <list type="bullet">
///   <item><b>Supertonic 3 INT8</b> — 31 languages including English AND Ukrainian in one fast CPU flow-matching model.</item>
///   <item><b>Kyutai Pocket TTS INT8</b> — 100% local CPU zero-shot voice cloning from any 3–10 s WAV clip.</item>
///   <item><b>Kokoro-82M INT8</b> — v1.0 Multi-Lang (53 voices, built-in GB/US lexicons) or legacy v0.19 (with <c>piper-phonemize</c>).</item>
///   <item><b>Piper VITS</b> — British English (Alan) + Ukrainian (Medium INT8 / legacy Lada) with <c>piper-phonemize</c> frontend.</item>
/// </list>
/// Uses real-time <see cref="OfflineTts.GenerateWithConfig"/> streaming with lock-free instant barge-in abort
/// and synchronized synthesis/dispose locking so native ONNX handles can never suffer use-after-free.
/// </summary>
internal sealed class PiperTts : IDisposable
{
    public sealed record KokoroVoiceOption(string Id, string Label);

    public const string DefaultKokoroVoice = "bm_george";

    public static readonly IReadOnlyList<KokoroVoiceOption> KokoroVoices = new[]
    {
        new KokoroVoiceOption("bm_george", "George (EN-UK · Butler)"),
        new KokoroVoiceOption("bm_lewis", "Lewis (EN-UK · Crisp)"),
        new KokoroVoiceOption("bm_daniel", "Daniel (EN-UK · News)"),
        new KokoroVoiceOption("bm_fable", "Fable (EN-UK · Story)"),
        new KokoroVoiceOption("bf_emma", "Emma (EN-UK · Refined)"),
        new KokoroVoiceOption("am_michael", "Michael (EN-US · Deep)"),
        new KokoroVoiceOption("af_heart", "Heart (EN-US · Warm)"),
    };

    private static readonly object phonemizeGate = new();
    private static bool phonemizeReady;
    private static bool phonemizeFailed;

    private readonly object synthLock = new();
    private OfflineTts? enTts, ukTts, kokoroTts, supertonicTts, pocketTts;
    private bool kokoroLoadedIsV1;
    private bool enFailed, ukFailed, kokoroFailed, supertonicFailed, pocketFailed;
    private string? cachedRefPath;
    private DateTime cachedRefWriteUtc;
    private float[]? cachedRefSamples;
    private int cachedRefRate;
    private int canceled;
    private volatile bool disposed;

    public static bool EnInstalled => IsInstalled(SpeechModels.PiperEn);
    public static bool UkMedInstalled => IsInstalled(SpeechModels.PiperUk);
    public static bool UkLegacyInstalled => IsInstalled(SpeechModels.PiperUkLegacy);
    public static bool UkInstalled => UkMedInstalled || UkLegacyInstalled;
    public static bool KokoroV1Installed => IsKokoroV1Installed();
    public static bool KokoroLegacyInstalled => IsKokoroLegacyInstalled();
    public static bool KokoroInstalled => KokoroV1Installed || KokoroLegacyInstalled;
    public static bool SupertonicInstalled => IsSupertonicInstalled();
    public static bool PocketInstalled => IsPocketInstalled();
    public static bool AnyInstalled => SupertonicInstalled || PocketInstalled || KokoroInstalled || EnInstalled || UkInstalled;

    public static bool IsInstalled(AuxiliaryModel m)
    {
        var dir = Path.Combine(SpeechSetup.ModelsFolder, m.TargetSubfolder);
        if (!Directory.Exists(dir)) return false;
        foreach (var f in m.Files)
            if (!File.Exists(Path.Combine(dir, f))) return false;
        return m.AllowSubfolder != "espeak-ng-data" || Directory.Exists(Path.Combine(dir, "espeak-ng-data"));
    }

    public static bool IsKokoroV1Installed() => IsInstalled(SpeechModels.KokoroMultiLang);

    public static bool IsKokoroLegacyInstalled()
    {
        var dir = Path.Combine(SpeechSetup.ModelsFolder, SpeechSetup.KokoroEnModel.TargetSubfolder);
        if (!Directory.Exists(dir)) return false;
        var hasModel = File.Exists(Path.Combine(dir, "model.int8.onnx")) || File.Exists(Path.Combine(dir, "model.onnx"));
        return hasModel
            && File.Exists(Path.Combine(dir, "voices.bin"))
            && File.Exists(Path.Combine(dir, "tokens.txt"));
    }

    public static bool IsSupertonicInstalled() => IsInstalled(SpeechModels.Supertonic3);

    public static bool IsPocketInstalled() => IsInstalled(SpeechModels.PocketTts);

    public static string? DefaultPocketReferenceWav
    {
        get
        {
            var dir = Path.Combine(SpeechSetup.ModelsFolder, SpeechModels.PocketTts.TargetSubfolder, "test_wavs");
            var bria = Path.Combine(dir, "bria.wav");
            if (File.Exists(bria)) return bria;
            if (Directory.Exists(dir))
                return Directory.EnumerateFiles(dir, "*.wav").FirstOrDefault();
            return null;
        }
    }

    /// <summary>Signals any in-flight native generation to abort immediately on the next callback chunk.</summary>
    public void CancelActive() => Interlocked.Exchange(ref canceled, 1);

    public void Reset()
    {
        Interlocked.Exchange(ref canceled, 1);
        lock (synthLock)
        {
            enTts?.Dispose(); enTts = null; enFailed = false;
            ukTts?.Dispose(); ukTts = null; ukFailed = false;
            kokoroTts?.Dispose(); kokoroTts = null; kokoroFailed = false;
            supertonicTts?.Dispose(); supertonicTts = null; supertonicFailed = false;
            pocketTts?.Dispose(); pocketTts = null; pocketFailed = false;
            cachedRefPath = null; cachedRefSamples = null;
        }
    }

    /// <summary>Pre-warms the active local TTS engine in the background so turn 1 has 0 ms cold-load stall.</summary>
    public Task PreWarmAsync(string mode, bool kokoroEnabled) => Task.Run(() =>
    {
        if (disposed) return;
        lock (synthLock)
        {
            if (disposed) return;
            var norm = LocalVoiceProtocol.NormalizeTtsMode(mode);
            switch (norm)
            {
                case LocalVoiceProtocol.ModeSupertonic:
                    _ = GetOrLoadSupertonicLocked();
                    break;
                case LocalVoiceProtocol.ModePocket:
                    _ = GetOrLoadPocketLocked();
                    break;
                case LocalVoiceProtocol.ModeKokoro:
                    _ = GetOrLoadKokoroLocked();
                    break;
                case LocalVoiceProtocol.ModePiper:
                    _ = GetOrLoadEnLocked();
                    _ = GetOrLoadUkLocked();
                    break;
                case LocalVoiceProtocol.ModeCloud when kokoroEnabled && KokoroInstalled:
                    _ = GetOrLoadKokoroLocked();
                    break;
            }
        }
    });

    /// <summary>Maps a Kokoro voice name cleanly across v0.19 (11 speakers) and v1.0 (53 speakers).</summary>
    public static int ResolveKokoroSpeakerId(string? voice, int numSpeakers)
    {
        int maxSid = Math.Max(0, numSpeakers - 1);
        var clean = (voice ?? "").Trim().ToLowerInvariant();
        if (int.TryParse(clean, out var rawSid))
            return Math.Clamp(rawSid, 0, maxSid);

        if (numSpeakers <= 11)
        {
            return Math.Clamp(clean switch
            {
                "af" => 0,
                "af_bella" => 1,
                "af_nicole" => 2,
                "af_sarah" => 3,
                "af_sky" => 4,
                "am_adam" => 5,
                "am_michael" => 6,
                "bf_emma" => 7,
                "bf_isabella" => 8,
                "bm_lewis" => 10,
                _ => 9, // bm_george
            }, 0, maxSid);
        }

        // Kokoro multi-lang-v1_0 (53 speakers)
        return Math.Clamp(clean switch
        {
            "af_bella" => 2,
            "af_heart" => 3,
            "af_nicole" => 6,
            "af_sarah" => 9,
            "af_sky" => 10,
            "am_adam" => 11,
            "am_michael" => 16,
            "bf_alice" => 20,
            "bf_emma" => 21,
            "bf_isabella" => 22,
            "bf_lily" => 23,
            "bm_daniel" => 24,
            "bm_fable" => 25,
            "bm_lewis" => 27,
            _ => 26, // bm_george
        }, 0, maxSid);
    }

    public bool SynthesizeStream(
        LocalTtsRequest req,
        Func<float[], int, bool> onChunk,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(onChunk);
        if (string.IsNullOrWhiteSpace(req.Text) || disposed || token.IsCancellationRequested)
            return false;

        var wantsUk = req.Ukrainian || EdgeTts.HasCyrillic(req.Text);
        var engine = LocalVoiceProtocol.NormalizeTtsMode(req.Engine);
        var speed = LocalVoiceProtocol.NormalizeSpeechSpeed(req.Speed);

        lock (synthLock)
        {
            if (disposed || token.IsCancellationRequested) return false;
            Interlocked.Exchange(ref canceled, 0);

            OfflineTts? tts = null;
            var genConfig = new OfflineTtsGenerationConfig
            {
                Speed = speed,
                SilenceScale = 0.2f,
            };
            var textToSend = req.Text;

            if (engine == LocalVoiceProtocol.ModeSupertonic)
            {
                tts = GetOrLoadSupertonicLocked();
                if (tts is null) return false;
                genConfig.Sid = LocalVoiceProtocol.NormalizeSupertonicVoice(req.SupertonicVoice);
                genConfig.NumSteps = LocalVoiceProtocol.NormalizeSupertonicSteps(req.SupertonicSteps);
                genConfig.Extra = new Hashtable
                {
                    ["lang"] = LocalVoiceProtocol.SelectSupertonicLang(req.Text, req.LanguageMode),
                };
            }
            else if (engine == LocalVoiceProtocol.ModePocket)
            {
                if (wantsUk) return false; // Route Ukrainian away from English Pocket TTS.
                tts = GetOrLoadPocketLocked();
                if (tts is null) return false;
                var refAudio = LoadReferenceAudioLocked(req.PocketRefWavPath);
                if (refAudio is null)
                {
                    AppLog.Info("pocket", "no reference WAV available for voice cloning");
                    return false;
                }
                genConfig.ReferenceAudio = refAudio.Value.Samples;
                genConfig.ReferenceSampleRate = refAudio.Value.SampleRate;
                genConfig.Extra = new Hashtable { ["max_reference_audio_len"] = 12 };
            }
            else if (engine == LocalVoiceProtocol.ModeKokoro)
            {
                if (wantsUk)
                {
                    tts = GetOrLoadUkLocked();
                    if (tts is null) return false;
                    if (!TryPhonemizeForConfig(req.Text, "uk", genConfig, ref textToSend))
                        return false;
                }
                else
                {
                    tts = GetOrLoadKokoroLocked();
                    if (tts is null) return false;
                    genConfig.Sid = ResolveKokoroSpeakerId(req.KokoroVoice, tts.NumSpeakers);
                    if (!kokoroLoadedIsV1)
                    {
                        // sherpa-onnx 2.0.x removed built-in espeak-ng; legacy v0.19 MUST use piper-phonemize codepoints.
                        var lang = string.IsNullOrWhiteSpace(tts.Lang) ? "en-gb" : tts.Lang;
                        if (!TryPhonemizeForConfig(req.Text, lang, genConfig, ref textToSend))
                            return false;
                    }
                }
            }
            else if (engine == LocalVoiceProtocol.ModePiper)
            {
                if (wantsUk)
                {
                    tts = GetOrLoadUkLocked();
                    if (tts is null) return false;
                    if (!TryPhonemizeForConfig(req.Text, "uk", genConfig, ref textToSend))
                        return false;
                }
                else
                {
                    tts = GetOrLoadEnLocked();
                    if (tts is null) return false;
                    if (!TryPhonemizeForConfig(req.Text, "en-gb", genConfig, ref textToSend))
                        return false;
                }
            }
            else
            {
                return false;
            }

            var rate = tts.SampleRate;
            if (rate <= 0) return false;

            var anyChunk = false;
            var aborted = false;

            OfflineTtsCallbackProgressWithArg callback = (samplesPtr, n, _, _) =>
            {
                if (disposed || Volatile.Read(ref canceled) != 0 || token.IsCancellationRequested)
                {
                    aborted = true;
                    return 0;
                }
                if (samplesPtr == IntPtr.Zero || n <= 0)
                    return 1;
                try
                {
                    var chunk = new float[n];
                    Marshal.Copy(samplesPtr, chunk, 0, n);
                    anyChunk = true;
                    if (!onChunk(chunk, rate))
                    {
                        aborted = true;
                        return 0;
                    }
                    return 1;
                }
                catch
                {
                    aborted = true;
                    return 0;
                }
            };

            try
            {
                var audio = tts.GenerateWithConfig(textToSend, genConfig, callback);
                GC.KeepAlive(callback);
                try
                {
                    if (!anyChunk && !aborted && !disposed && Volatile.Read(ref canceled) == 0 && !token.IsCancellationRequested && audio is not null)
                    {
                        var fallback = audio.Samples;
                        var audioRate = audio.SampleRate > 0 ? audio.SampleRate : rate;
                        if (fallback is { Length: > 0 })
                        {
                            anyChunk = true;
                            onChunk(fallback, audioRate);
                        }
                    }
                }
                finally
                {
                    audio?.Dispose();
                }

                return anyChunk;
            }
            catch (Exception e)
            {
                Native.Log("tts stream synth", e);
                return anyChunk;
            }
        }
    }

    public (float[] Samples, int SampleRate)? SynthesizePcm(LocalTtsRequest req, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(req.Text)) return null;
        var pcm = new List<float>(16384);
        int sampleRate = 0;

        var ok = SynthesizeStream(req, (chunk, rate) =>
        {
            if (token.IsCancellationRequested) return false;
            sampleRate = rate;
            pcm.AddRange(chunk);
            return true;
        }, token);

        if (!ok || pcm.Count == 0 || sampleRate <= 0) return null;
        return (pcm.ToArray(), sampleRate);
    }

    public byte[]? SynthesizeWav(LocalTtsRequest req, CancellationToken token = default)
    {
        var pcm = SynthesizePcm(req, token);
        return pcm is null ? null : EncodePcm16Wav(pcm.Value.Samples, pcm.Value.SampleRate);
    }

    // Backwards-compatible wrapper used by existing callers.
    public byte[]? SynthesizeWav(
        string text,
        bool ukrainian,
        bool preferKokoro = false,
        string? kokoroVoice = null,
        CancellationToken token = default) =>
        SynthesizeWav(new LocalTtsRequest(
            Text: text,
            Engine: preferKokoro && !ukrainian && KokoroInstalled ? LocalVoiceProtocol.ModeKokoro : LocalVoiceProtocol.ModePiper,
            Ukrainian: ukrainian,
            LanguageMode: ukrainian ? "uk" : "en",
            KokoroVoice: kokoroVoice,
            SupertonicVoice: LocalVoiceProtocol.DefaultSupertonicVoice,
            SupertonicSteps: LocalVoiceProtocol.DefaultSupertonicSteps,
            Speed: 1.0f,
            PocketRefWavPath: null), token);

    private static bool TryPhonemizeForConfig(string text, string lang, OfflineTtsGenerationConfig genConfig, ref string textToSend)
    {
        if (!EnsurePhonemizerInitialized())
            return false;
        try
        {
            using var res = PiperPhonemizeApi.Text(text, lang);
            if (res is null || res.NumSentences <= 0)
                return false;
            var cps = new int[res.NumSentences][];
            for (int i = 0; i < res.NumSentences; i++)
            {
                var ipa = res.GetPhonemesAsString(i) ?? "";
                var row = new int[ipa.Length];
                for (int j = 0; j < ipa.Length; j++)
                    row[j] = ipa[j];
                cps[i] = row;
            }
            genConfig.PhonemeCodepoints = cps;
            textToSend = "";
            return true;
        }
        catch (Exception ex)
        {
            Native.Log("piper phonemize", ex);
            return false;
        }
    }

    private static bool EnsurePhonemizerInitialized()
    {
        lock (phonemizeGate)
        {
            if (phonemizeReady) return true;
            if (phonemizeFailed) return false;
            var dataDir = FindEspeakNgDataDir();
            if (dataDir is null)
            {
                phonemizeFailed = true;
                AppLog.Info("piper-phonemize", "espeak-ng-data directory not found");
                return false;
            }
            try
            {
                var rc = PiperPhonemizeApi.Initialize(Recognizers.NativePath(dataDir));
                if (rc < 0)
                {
                    phonemizeFailed = true;
                    AppLog.Info("piper-phonemize", $"Initialize failed rc={rc}");
                    return false;
                }
                phonemizeReady = true;
                AppLog.Info("piper-phonemize", $"initialized from {dataDir} (rate={rc})");
                return true;
            }
            catch (Exception ex)
            {
                phonemizeFailed = true;
                Native.Log("piper-phonemize init", ex);
                return false;
            }
        }
    }

    private static string? FindEspeakNgDataDir()
    {
        var exeDir = AppDomain.CurrentDomain.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(exeDir, "espeak-ng-data"),
            Path.Combine(SpeechSetup.ModelsFolder, SpeechModels.PiperEn.TargetSubfolder, "espeak-ng-data"),
            Path.Combine(SpeechSetup.ModelsFolder, SpeechModels.PiperUk.TargetSubfolder, "espeak-ng-data"),
            Path.Combine(SpeechSetup.ModelsFolder, SpeechModels.PiperUkLegacy.TargetSubfolder, "espeak-ng-data"),
            Path.Combine(SpeechSetup.ModelsFolder, SpeechSetup.KokoroEnModel.TargetSubfolder, "espeak-ng-data"),
        };
        foreach (var c in candidates)
        {
            if (Directory.Exists(c) && File.Exists(Path.Combine(c, "phontab")))
                return Path.GetFullPath(c);
        }
        return null;
    }

    private (float[] Samples, int SampleRate)? LoadReferenceAudioLocked(string? preferredPath)
    {
        var path = !string.IsNullOrWhiteSpace(preferredPath) && File.Exists(preferredPath)
            ? preferredPath
            : DefaultPocketReferenceWav;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;

        try
        {
            var writeUtc = File.GetLastWriteTimeUtc(path);
            if (cachedRefSamples is not null
                && string.Equals(cachedRefPath, path, StringComparison.OrdinalIgnoreCase)
                && cachedRefWriteUtc == writeUtc)
                return (cachedRefSamples, cachedRefRate);

            using var reader = new WaveFileReader(path);
            var sp = reader.ToSampleProvider();
            var channels = sp.WaveFormat.Channels;
            var rate = sp.WaveFormat.SampleRate;
            // Limit reference clip to ~12 seconds to keep Pocket voice conditioning fast and crisp.
            var maxFrames = Math.Max(rate, rate * 12);
            var floatBuf = new float[Math.Min(maxFrames * channels, 48000 * 12 * 2)];
            var mono = new List<float>(Math.Min(maxFrames, rate * 12));
            int read;
            while (mono.Count < maxFrames && (read = sp.Read(floatBuf.AsSpan(0, Math.Min(floatBuf.Length, (maxFrames - mono.Count) * channels)))) > 0)
            {
                if (channels == 1)
                {
                    for (int i = 0; i < read; i++) mono.Add(floatBuf[i]);
                }
                else
                {
                    for (int i = 0; i + channels - 1 < read; i += channels)
                    {
                        float sum = 0f;
                        for (int c = 0; c < channels; c++) sum += floatBuf[i + c];
                        mono.Add(sum / channels);
                    }
                }
            }
            if (mono.Count < rate / 2)
                return null;

            cachedRefPath = path;
            cachedRefWriteUtc = writeUtc;
            cachedRefSamples = mono.ToArray();
            cachedRefRate = rate;
            return (cachedRefSamples, cachedRefRate);
        }
        catch (Exception ex)
        {
            Native.Log("pocket ref wav", ex);
            return null;
        }
    }

    private OfflineTts? GetOrLoadUkLocked()
    {
        if (ukTts is not null) return ukTts;
        if (ukFailed || !UkInstalled) return null;
        ukTts = UkMedInstalled ? TryLoadPiper(SpeechModels.PiperUk) : TryLoadPiper(SpeechModels.PiperUkLegacy);
        if (ukTts is null) ukFailed = true;
        return ukTts;
    }

    private OfflineTts? GetOrLoadEnLocked()
    {
        if (enTts is not null) return enTts;
        if (enFailed || !EnInstalled) return null;
        enTts = TryLoadPiper(SpeechModels.PiperEn);
        if (enTts is null) enFailed = true;
        return enTts;
    }

    private OfflineTts? GetOrLoadKokoroLocked()
    {
        if (kokoroTts is not null) return kokoroTts;
        if (kokoroFailed || !KokoroInstalled) return null;
        if (KokoroV1Installed)
        {
            kokoroTts = TryLoadKokoroV1();
            if (kokoroTts is not null) { kokoroLoadedIsV1 = true; return kokoroTts; }
        }
        if (KokoroLegacyInstalled)
        {
            kokoroTts = TryLoadKokoroLegacy();
            if (kokoroTts is not null) { kokoroLoadedIsV1 = false; return kokoroTts; }
        }
        kokoroFailed = true;
        return null;
    }

    private OfflineTts? GetOrLoadSupertonicLocked()
    {
        if (supertonicTts is not null) return supertonicTts;
        if (supertonicFailed || !SupertonicInstalled) return null;
        supertonicTts = TryLoadSupertonic();
        if (supertonicTts is null) supertonicFailed = true;
        return supertonicTts;
    }

    private OfflineTts? GetOrLoadPocketLocked()
    {
        if (pocketTts is not null) return pocketTts;
        if (pocketFailed || !PocketInstalled) return null;
        pocketTts = TryLoadPocket();
        if (pocketTts is null) pocketFailed = true;
        return pocketTts;
    }

    private static OfflineTts? TryLoadPiper(AuxiliaryModel m)
    {
        try
        {
            var dir = Path.Combine(SpeechSetup.ModelsFolder, m.TargetSubfolder);
            var onnx = m.Files.First(f => f.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase));
            var cfg = new OfflineTtsConfig
            {
                Model = new OfflineTtsModelConfig
                {
                    Vits = new OfflineTtsVitsModelConfig
                    {
                        Model = Recognizers.NativePath(Path.Combine(dir, onnx)),
                        Tokens = Recognizers.NativePath(Path.Combine(dir, "tokens.txt")),
                        DataDir = "",
                        NoiseScale = 0.667f,
                        NoiseScaleW = 0.8f,
                        LengthScale = 1.0f,
                    },
                    NumThreads = 2,
                    Debug = 0,
                    Provider = "cpu",
                },
                RuleFsts = "",
                RuleFars = "",
                MaxNumSentences = 1,
                SilenceScale = 0.2f,
            };
            var tts = new OfflineTts(cfg);
            AppLog.Info("piper", $"loaded {m.Id} rate={tts.SampleRate}");
            return tts;
        }
        catch (Exception e)
        {
            Native.Log("piper load", e);
            return null;
        }
    }

    private static OfflineTts? TryLoadKokoroV1()
    {
        try
        {
            var dir = Path.Combine(SpeechSetup.ModelsFolder, SpeechModels.KokoroMultiLang.TargetSubfolder);
            var lexGb = Recognizers.NativePath(Path.Combine(dir, "lexicon-gb-en.txt"));
            var lexUs = Recognizers.NativePath(Path.Combine(dir, "lexicon-us-en.txt"));
            var dictDir = Path.Combine(dir, "dict");
            var cfg = new OfflineTtsConfig
            {
                Model = new OfflineTtsModelConfig
                {
                    Kokoro = new OfflineTtsKokoroModelConfig
                    {
                        Model = Recognizers.NativePath(Path.Combine(dir, "model.int8.onnx")),
                        Voices = Recognizers.NativePath(Path.Combine(dir, "voices.bin")),
                        Tokens = Recognizers.NativePath(Path.Combine(dir, "tokens.txt")),
                        DataDir = "",
                        LengthScale = 1.0f,
                        DictDir = Directory.Exists(dictDir) ? Recognizers.NativePath(dictDir) : "",
                        Lexicon = $"{lexGb},{lexUs}",
                        Lang = "",
                    },
                    NumThreads = AudioMath.ParakeetThreads(Environment.ProcessorCount),
                    Debug = 0,
                    Provider = "cpu",
                },
                RuleFsts = "",
                RuleFars = "",
                MaxNumSentences = 1,
                SilenceScale = 0.2f,
            };
            var tts = new OfflineTts(cfg);
            AppLog.Info("kokoro", $"loaded v1.0 multi-lang INT8 rate={tts.SampleRate} speakers={tts.NumSpeakers}");
            return tts;
        }
        catch (Exception e)
        {
            Native.Log("kokoro v1 load", e);
            return null;
        }
    }

    private static OfflineTts? TryLoadKokoroLegacy()
    {
        try
        {
            var dir = Path.Combine(SpeechSetup.ModelsFolder, SpeechSetup.KokoroEnModel.TargetSubfolder);
            var modelFile = File.Exists(Path.Combine(dir, "model.int8.onnx"))
                ? Path.Combine(dir, "model.int8.onnx")
                : Path.Combine(dir, "model.onnx");

            var cfg = new OfflineTtsConfig
            {
                Model = new OfflineTtsModelConfig
                {
                    Kokoro = new OfflineTtsKokoroModelConfig
                    {
                        Model = Recognizers.NativePath(modelFile),
                        Voices = Recognizers.NativePath(Path.Combine(dir, "voices.bin")),
                        Tokens = Recognizers.NativePath(Path.Combine(dir, "tokens.txt")),
                        DataDir = "",
                        LengthScale = 1.0f,
                        DictDir = "",
                        Lexicon = "",
                        Lang = "",
                    },
                    NumThreads = AudioMath.ParakeetThreads(Environment.ProcessorCount),
                    Debug = 0,
                    Provider = "cpu",
                },
                RuleFsts = "",
                RuleFars = "",
                MaxNumSentences = 1,
                SilenceScale = 0.2f,
            };
            var tts = new OfflineTts(cfg);
            AppLog.Info("kokoro", $"loaded legacy {Path.GetFileName(modelFile)} (piper-phonemize) rate={tts.SampleRate} speakers={tts.NumSpeakers}");
            return tts;
        }
        catch (Exception e)
        {
            Native.Log("kokoro load", e);
            return null;
        }
    }

    private static OfflineTts? TryLoadSupertonic()
    {
        try
        {
            var dir = Path.Combine(SpeechSetup.ModelsFolder, SpeechModels.Supertonic3.TargetSubfolder);
            var cfg = new OfflineTtsConfig
            {
                Model = new OfflineTtsModelConfig
                {
                    Supertonic = new OfflineTtsSupertonicModelConfig
                    {
                        DurationPredictor = Recognizers.NativePath(Path.Combine(dir, "duration_predictor.int8.onnx")),
                        TextEncoder = Recognizers.NativePath(Path.Combine(dir, "text_encoder.int8.onnx")),
                        VectorEstimator = Recognizers.NativePath(Path.Combine(dir, "vector_estimator.int8.onnx")),
                        Vocoder = Recognizers.NativePath(Path.Combine(dir, "vocoder.int8.onnx")),
                        TtsJson = Recognizers.NativePath(Path.Combine(dir, "tts.json")),
                        UnicodeIndexer = Recognizers.NativePath(Path.Combine(dir, "unicode_indexer.bin")),
                        VoiceStyle = Recognizers.NativePath(Path.Combine(dir, "voice.bin")),
                    },
                    NumThreads = AudioMath.ParakeetThreads(Environment.ProcessorCount),
                    Debug = 0,
                    Provider = "cpu",
                },
                RuleFsts = "",
                RuleFars = "",
                MaxNumSentences = 1,
                SilenceScale = 0.2f,
            };
            var tts = new OfflineTts(cfg);
            AppLog.Info("supertonic", $"loaded supertonic-3 INT8 rate={tts.SampleRate} speakers={tts.NumSpeakers}");
            return tts;
        }
        catch (Exception e)
        {
            Native.Log("supertonic load", e);
            return null;
        }
    }

    private static OfflineTts? TryLoadPocket()
    {
        try
        {
            var dir = Path.Combine(SpeechSetup.ModelsFolder, SpeechModels.PocketTts.TargetSubfolder);
            var cfg = new OfflineTtsConfig
            {
                Model = new OfflineTtsModelConfig
                {
                    Pocket = new OfflineTtsPocketModelConfig
                    {
                        LmFlow = Recognizers.NativePath(Path.Combine(dir, "lm_flow.int8.onnx")),
                        LmMain = Recognizers.NativePath(Path.Combine(dir, "lm_main.int8.onnx")),
                        Encoder = Recognizers.NativePath(Path.Combine(dir, "encoder.onnx")),
                        Decoder = Recognizers.NativePath(Path.Combine(dir, "decoder.int8.onnx")),
                        TextConditioner = Recognizers.NativePath(Path.Combine(dir, "text_conditioner.onnx")),
                        VocabJson = Recognizers.NativePath(Path.Combine(dir, "vocab.json")),
                        TokenScoresJson = Recognizers.NativePath(Path.Combine(dir, "token_scores.json")),
                        VoiceEmbeddingCacheCapacity = 50,
                    },
                    NumThreads = Math.Max(2, AudioMath.ParakeetThreads(Environment.ProcessorCount)),
                    Debug = 0,
                    Provider = "cpu",
                },
                RuleFsts = "",
                RuleFars = "",
                MaxNumSentences = 1,
                SilenceScale = 0.2f,
            };
            var tts = new OfflineTts(cfg);
            AppLog.Info("pocket", $"loaded pocket-tts INT8 rate={tts.SampleRate}");
            return tts;
        }
        catch (Exception e)
        {
            Native.Log("pocket load", e);
            return null;
        }
    }

    public static byte[] EncodePcm16Wav(float[] samples, int sampleRate) =>
        EncodePcm16Wav(samples.AsSpan(), sampleRate);

    public static byte[] EncodePcm16Wav(ReadOnlySpan<float> samples, int sampleRate)
    {
        var dataBytes = samples.Length * 2;
        using var ms = new MemoryStream(44 + dataBytes);
        using var bw = new BinaryWriter(ms);
        bw.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataBytes);
        bw.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));
        bw.Write(System.Text.Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write((short)1); // Mono
        bw.Write(sampleRate);
        bw.Write(sampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write(System.Text.Encoding.ASCII.GetBytes("data"));
        bw.Write(dataBytes);
        for (int i = 0; i < samples.Length; i++)
        {
            var clamped = Math.Clamp(samples[i], -1f, 1f);
            bw.Write((short)Math.Round(clamped * short.MaxValue));
        }
        return ms.ToArray();
    }

    public void Dispose()
    {
        disposed = true;
        Interlocked.Exchange(ref canceled, 1);
        lock (synthLock)
        {
            enTts?.Dispose(); enTts = null;
            ukTts?.Dispose(); ukTts = null;
            kokoroTts?.Dispose(); kokoroTts = null;
            supertonicTts?.Dispose(); supertonicTts = null;
            pocketTts?.Dispose(); pocketTts = null;
        }
    }
}
