using System.IO;
using System.Runtime.InteropServices;
using JARVIS.Core;
using SherpaOnnx;

namespace JARVIS.App;

/// <summary>
/// Lazy-loaded offline neural TTS powered by Kokoro-82M INT8 (British butler voices) and Piper VITS (EN-GB + uk_UA)
/// via the already-bundled <c>sherpa-onnx 2.0.4</c> runtime.
/// Uses real-time <see cref="OfflineTts.GenerateWithCallback"/> streaming with lock-free instant barge-in abort
/// and synchronized synthesis/dispose locking so native ONNX handles can never suffer use-after-free.
/// </summary>
internal sealed class PiperTts : IDisposable
{
    public sealed record KokoroVoiceOption(string Id, string Label);

    public const string DefaultKokoroVoice = "bm_george";

    public static readonly IReadOnlyList<KokoroVoiceOption> KokoroVoices = new[]
    {
        new KokoroVoiceOption("bm_george", "George (EN-UK · JARVIS Butler)"),
        new KokoroVoiceOption("bm_lewis", "Lewis (EN-UK · Crisp)"),
        new KokoroVoiceOption("bf_emma", "Emma (EN-UK · Refined)"),
        new KokoroVoiceOption("bf_isabella", "Isabella (EN-UK · Warm)"),
        new KokoroVoiceOption("am_michael", "Michael (EN-US · Deep)"),
        new KokoroVoiceOption("af_bella", "Bella (EN-US · Clear)"),
    };

    private readonly object synthLock = new();
    private OfflineTts? enTts, ukTts, kokoroTts;
    private bool enFailed, ukFailed, kokoroFailed;
    private int canceled;
    private volatile bool disposed;

    public static bool EnInstalled => IsInstalled(SpeechModels.PiperEn);
    public static bool UkInstalled => IsInstalled(SpeechModels.PiperUk);
    public static bool KokoroInstalled => IsKokoroInstalled();
    public static bool AnyInstalled => EnInstalled || UkInstalled || KokoroInstalled;

    public static bool IsInstalled(AuxiliaryModel m)
    {
        var dir = Path.Combine(SpeechSetup.ModelsFolder, m.TargetSubfolder);
        if (!Directory.Exists(dir)) return false;
        foreach (var f in m.Files)
            if (!File.Exists(Path.Combine(dir, f))) return false;
        return Directory.Exists(Path.Combine(dir, "espeak-ng-data"));
    }

    public static bool IsKokoroInstalled()
    {
        var dir = Path.Combine(SpeechSetup.ModelsFolder, SpeechSetup.KokoroEnModel.TargetSubfolder);
        if (!Directory.Exists(dir)) return false;
        var hasModel = File.Exists(Path.Combine(dir, "model.int8.onnx")) || File.Exists(Path.Combine(dir, "model.onnx"));
        return hasModel
            && File.Exists(Path.Combine(dir, "voices.bin"))
            && File.Exists(Path.Combine(dir, "tokens.txt"))
            && Directory.Exists(Path.Combine(dir, "espeak-ng-data"));
    }

    /// <summary>
    /// Signals any in-flight native <see cref="OfflineTts.GenerateWithCallback"/> to abort immediately on the next
    /// chunk callback without disposing or reloading the ONNX model. Lock-free and safe to call from any thread.
    /// </summary>
    public void CancelActive() => Interlocked.Exchange(ref canceled, 1);

    public void Reset()
    {
        Interlocked.Exchange(ref canceled, 1);
        lock (synthLock)
        {
            enTts?.Dispose(); enTts = null; enFailed = false;
            ukTts?.Dispose(); ukTts = null; ukFailed = false;
            kokoroTts?.Dispose(); kokoroTts = null; kokoroFailed = false;
        }
    }

    /// <summary>
    /// Maps a Kokoro voice name (e.g. <c>bm_george</c>, <c>bm_lewis</c>, <c>bf_emma</c>) or numeric ID
    /// cleanly across both Kokoro <c>en-v0_19</c> (11 speakers) and <c>multi-lang-v1_0</c> (53 speakers).
    /// </summary>
    public static int ResolveKokoroSpeakerId(string? voice, int numSpeakers)
    {
        int maxSid = Math.Max(0, numSpeakers - 1);
        var clean = (voice ?? "").Trim().ToLowerInvariant();
        if (int.TryParse(clean, out var rawSid))
            return Math.Clamp(rawSid, 0, maxSid);

        // Kokoro en-v0_19 (11 speakers: 0..6 US, 7 bf_emma, 8 bf_isabella, 9 bm_george, 10 bm_lewis)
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
                _ => 9, // bm_george (British Butler default)
            }, 0, maxSid);
        }

        // Kokoro multi-lang-v1_0 (53 speakers: 20..23 bf_*, 24 bm_daniel, 25 bm_fable, 26 bm_george, 27 bm_lewis)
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

    /// <summary>
    /// Streams synthesized float32 PCM chunks directly from <see cref="OfflineTts.GenerateWithCallback"/>.
    /// Automatically routes Cyrillic/Ukrainian text to Piper <c>uk_UA</c> (never English Kokoro), returning
    /// <see langword="false"/> when no suitable offline model is installed so callers can fall back to Edge/Windows.
    /// Returning <see langword="false"/> from <paramref name="onChunk"/> immediately aborts native C++ generation.
    /// </summary>
    public bool SynthesizeStream(
        string text,
        bool ukrainian,
        bool preferKokoro,
        string? kokoroVoice,
        Func<float[], int, bool> onChunk,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(onChunk);
        if (string.IsNullOrWhiteSpace(text) || disposed || token.IsCancellationRequested)
            return false;

        // Cyrillic text must NEVER be sent to the English Kokoro model.
        var wantsUk = ukrainian || EdgeTts.HasCyrillic(text);

        lock (synthLock)
        {
            if (disposed || token.IsCancellationRequested) return false;
            Interlocked.Exchange(ref canceled, 0);

            OfflineTts? tts = null;
            int speakerId = 0;

            if (wantsUk)
            {
                tts = GetOrLoadUkLocked();
                if (tts is null) return false;
            }
            else
            {
                if (preferKokoro)
                {
                    tts = GetOrLoadKokoroLocked();
                    if (tts is not null)
                        speakerId = ResolveKokoroSpeakerId(kokoroVoice, tts.NumSpeakers);
                }

                if (tts is null)
                {
                    tts = GetOrLoadEnLocked();
                    speakerId = 0;
                }

                if (tts is null && !preferKokoro)
                {
                    tts = GetOrLoadKokoroLocked();
                    if (tts is not null)
                        speakerId = ResolveKokoroSpeakerId(kokoroVoice, tts.NumSpeakers);
                }

                if (tts is null) return false;
            }

            var rate = tts.SampleRate;
            if (rate <= 0) return false;

            var anyChunk = false;
            var aborted = false;

            OfflineTtsCallback callback = (samplesPtr, n) =>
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
                var audio = tts.GenerateWithCallback(text, 1.0f, speakerId, callback);
                GC.KeepAlive(callback);
                try
                {
                    // Defensive fallback if an engine returns samples without invoking callback on tiny text.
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

    public byte[]? SynthesizeWav(
        string text,
        bool ukrainian,
        bool preferKokoro = false,
        string? kokoroVoice = null,
        CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var pcm = new List<float>(16384);
        int sampleRate = 0;

        var ok = SynthesizeStream(text, ukrainian, preferKokoro, kokoroVoice, (chunk, rate) =>
        {
            if (token.IsCancellationRequested) return false;
            sampleRate = rate;
            pcm.AddRange(chunk);
            return true;
        }, token);

        if (!ok || pcm.Count == 0 || sampleRate <= 0) return null;
        return EncodePcm16Wav(CollectionsMarshal.AsSpan(pcm), sampleRate);
    }

    private OfflineTts? GetOrLoadUkLocked()
    {
        if (ukTts is not null) return ukTts;
        if (ukFailed || !UkInstalled) return null;
        ukTts = TryLoadPiper(SpeechModels.PiperUk);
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
        kokoroTts = TryLoadKokoro();
        if (kokoroTts is null) kokoroFailed = true;
        return kokoroTts;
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
                        DataDir = Recognizers.NativePath(Path.Combine(dir, "espeak-ng-data")),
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

    private static OfflineTts? TryLoadKokoro()
    {
        try
        {
            var dir = Path.Combine(SpeechSetup.ModelsFolder, SpeechSetup.KokoroEnModel.TargetSubfolder);
            var modelFile = File.Exists(Path.Combine(dir, "model.int8.onnx"))
                ? Path.Combine(dir, "model.int8.onnx")
                : Path.Combine(dir, "model.onnx");

            // Support optional multi-lang lexicon/dict if the user installed kokoro-multi-lang-v1_0.
            var dictPath = Path.Combine(dir, "dict");
            var lexGb = Path.Combine(dir, "lexicon-gb-en.txt");
            var lexUs = Path.Combine(dir, "lexicon-us-en.txt");
            var lexicon = File.Exists(lexGb) ? Recognizers.NativePath(lexGb)
                : File.Exists(lexUs) ? Recognizers.NativePath(lexUs)
                : "";

            var cfg = new OfflineTtsConfig
            {
                Model = new OfflineTtsModelConfig
                {
                    Kokoro = new OfflineTtsKokoroModelConfig
                    {
                        Model = Recognizers.NativePath(modelFile),
                        Voices = Recognizers.NativePath(Path.Combine(dir, "voices.bin")),
                        Tokens = Recognizers.NativePath(Path.Combine(dir, "tokens.txt")),
                        DataDir = Recognizers.NativePath(Path.Combine(dir, "espeak-ng-data")),
                        LengthScale = 1.0f,
                        DictDir = Directory.Exists(dictPath) ? Recognizers.NativePath(dictPath) : "",
                        Lexicon = lexicon,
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
            AppLog.Info("kokoro", $"loaded {Path.GetFileName(modelFile)} rate={tts.SampleRate} speakers={tts.NumSpeakers}");
            return tts;
        }
        catch (Exception e)
        {
            Native.Log("kokoro load", e);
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
        }
    }
}
