using System.IO;
using JARVIS.Core;
using SherpaOnnx;

namespace JARVIS.App;

/// <summary>
/// Lazy-loaded local neural speech denoiser powered by GTCRN (<c>gtcrn_simple.onnx</c>, 535 KB)
/// via the bundled <c>sherpa-onnx 2.0.4</c> runtime. Strips fan, keyboard, and ambient hum before STT.
/// </summary>
internal sealed class NeuralDenoiser : IDisposable
{
    private readonly object gate = new();
    private OfflineSpeechDenoiser? denoiser;
    private bool loadFailed;
    private volatile bool disposed;

    public static bool ModelInstalled =>
        File.Exists(Path.Combine(SpeechSetup.ModelsFolder, SpeechModels.GtcrnDenoiser.TargetSubfolder, "gtcrn_simple.onnx"));

    public float[] Denoise(float[] pcm16k)
    {
        if (disposed || pcm16k.Length < 1600 || !ModelInstalled)
            return pcm16k;

        lock (gate)
        {
            if (disposed || loadFailed) return pcm16k;
            try
            {
                if (denoiser is null)
                {
                    var path = Path.Combine(SpeechSetup.ModelsFolder, SpeechModels.GtcrnDenoiser.TargetSubfolder, "gtcrn_simple.onnx");
                    var cfg = new OfflineSpeechDenoiserConfig();
                    cfg.Model.Gtcrn.Model = Recognizers.NativePath(path);
                    cfg.Model.NumThreads = 1;
                    cfg.Model.Debug = 0;
                    cfg.Model.Provider = "cpu";
                    denoiser = new OfflineSpeechDenoiser(cfg);
                    AppLog.Info("denoise", $"loaded gtcrn_simple.onnx rate={denoiser.SampleRate}");
                }

                var enhanced = denoiser.Run(pcm16k, AudioMath.SpeechRate);
                var samples = enhanced?.Samples;
                if (samples is { Length: > 0 })
                    return samples;
            }
            catch (Exception ex)
            {
                Native.Log("gtcrn denoise", ex);
                if (denoiser is null) loadFailed = true;
            }
        }
        return pcm16k;
    }

    public void Reset()
    {
        lock (gate)
        {
            denoiser?.Dispose();
            denoiser = null;
            loadFailed = false;
        }
    }

    public void Dispose()
    {
        disposed = true;
        Reset();
    }
}
