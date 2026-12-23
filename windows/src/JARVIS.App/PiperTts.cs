using System.IO;
using JARVIS.Core;
using SherpaOnnx;

namespace JARVIS.App;

/// <summary>
/// Optional lazy-loaded offline neural TTS powered by Piper VITS via the already-bundled <c>sherpa-onnx</c> runtime.
/// Zero API keys; generates crisp EN-GB and Ukrainian speech completely offline when installed.
/// </summary>
internal sealed class PiperTts : IDisposable
{
    private readonly object gate = new();
    private OfflineTts? enTts, ukTts;
    private bool enFailed, ukFailed;

    public static bool EnInstalled => IsInstalled(SpeechModels.PiperEn);
    public static bool UkInstalled => IsInstalled(SpeechModels.PiperUk);
    public static bool AnyInstalled => EnInstalled || UkInstalled;

    public static bool IsInstalled(AuxiliaryModel m)
    {
        var dir = Path.Combine(SpeechSetup.ModelsFolder, m.TargetSubfolder);
        if (!Directory.Exists(dir)) return false;
        foreach (var f in m.Files)
            if (!File.Exists(Path.Combine(dir, f))) return false;
        return Directory.Exists(Path.Combine(dir, "espeak-ng-data"));
    }

    public void Reset()
    {
        lock (gate)
        {
            enTts?.Dispose(); enTts = null; enFailed = false;
            ukTts?.Dispose(); ukTts = null; ukFailed = false;
        }
    }

    public byte[]? SynthesizeWav(string text, bool ukrainian)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var tts = GetOrLoad(ukrainian);
        if (tts is null && ukrainian) tts = GetOrLoad(false);
        if (tts is null) return null;

        try
        {
            var audio = tts.Generate(text, 1.0f, 0);
            try
            {
                var samples = audio.Samples;
                var rate = audio.SampleRate;
                if (samples is null || samples.Length == 0 || rate <= 0) return null;
                return EncodePcm16Wav(samples, rate);
            }
            finally { audio.Dispose(); }
        }
        catch (Exception e)
        {
            Native.Log("piper synth", e);
            return null;
        }
    }

    private OfflineTts? GetOrLoad(bool ukrainian)
    {
        lock (gate)
        {
            if (ukrainian)
            {
                if (ukTts is not null) return ukTts;
                if (ukFailed || !UkInstalled) return null;
                ukTts = TryLoad(SpeechModels.PiperUk);
                if (ukTts is null) ukFailed = true;
                return ukTts;
            }
            else
            {
                if (enTts is not null) return enTts;
                if (enFailed || !EnInstalled) return null;
                enTts = TryLoad(SpeechModels.PiperEn);
                if (enTts is null) enFailed = true;
                return enTts;
            }
        }
    }

    private static OfflineTts? TryLoad(AuxiliaryModel m)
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
                MaxNumSentences = 2,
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

    public static byte[] EncodePcm16Wav(float[] samples, int sampleRate)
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
        lock (gate)
        {
            enTts?.Dispose(); enTts = null;
            ukTts?.Dispose(); ukTts = null;
        }
    }
}
