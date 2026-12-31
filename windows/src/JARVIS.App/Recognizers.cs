using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using JARVIS.Core;
using SherpaOnnx;
using Whisper.net;

namespace JARVIS.App;

/// <summary>One loaded speech engine. Calls are serialized by <see cref="Speech"/>; each runs on a worker thread.</summary>
internal interface IRecognizer : IDisposable
{
    SpeechEngine Engine { get; }
    /// <summary>16 kHz mono audio in, words out. <paramref name="prompt"/> lists app names; engines that cannot use it ignore it.</summary>
    Task<string> Transcribe(float[] audio, string prompt, CancellationToken token);
}

internal static class Recognizers
{
    public static int Threads => AudioMath.Threads(Environment.ProcessorCount);

    /// <summary>Loads the engine's model. Native libraries that will not load become a message the owner can act on.</summary>
    public static IRecognizer Load(SpeechEngine engine, string whisperModel)
    {
        try
        {
            return engine switch
            {
                SpeechEngine.ParakeetMulti => new Parakeet(SpeechModels.ParakeetV3),
                SpeechEngine.Parakeet => new Parakeet(SpeechModels.Parakeet),
                _ => new WhisperEngine(SpeechModels.For(SpeechEngine.Whisper, whisperModel), SpeechSetup.Language),
            };
        }
        catch (Exception e) when (MissingRuntime(e))
        {
            Native.Log("speech runtime", e);
            throw new DiveError(SpeechSetup.RuntimeMessage);
        }
        catch (Exception e) when (UnsupportedCpu(e))
        {
            Native.Log("speech cpu", e);
            throw new DiveError("This CPU does not support the required speech runtime instructions for this engine. Try switching to Parakeet v3 or Whisper in Settings.");
        }
    }

    private static bool UnsupportedCpu(Exception e) => e switch
    {
        PlatformNotSupportedException => true,
        TypeInitializationException t when t.InnerException is not null => UnsupportedCpu(t.InnerException),
        _ => false,
    };

    /// <summary>The native speech library or one it needs (the Visual C++ runtime) is missing.</summary>
    public static bool MissingRuntime(Exception e) => e switch
    {
        DllNotFoundException or BadImageFormatException or EntryPointNotFoundException => true,
        TypeInitializationException t when t.InnerException is not null => MissingRuntime(t.InnerException),
        // Whisper.net reports a native library it could not load with a plain exception that says so.
        _ => e.Message.Contains("native", StringComparison.OrdinalIgnoreCase) && e.Message.Contains("librar", StringComparison.OrdinalIgnoreCase),
    };

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetShortPathNameW(string lpszLongPath, StringBuilder lpszShortPath, int cchBuffer);

    /// <summary>
    /// Converts only the non-ASCII portion of paths (e.g. Cyrillic Windows user folders) to 8.3 ASCII short paths
    /// while preserving original lowercase extensions so native C/C++ libraries like sherpa-onnx (which checks
    /// <c>.bin</c> case-sensitively) and whisper.cpp open model files reliably.
    /// </summary>
    public static string NativePath(string path) =>
        LocalVoiceProtocol.CombineAsciiNativePath(path, GetShortPathRaw);

    private static string? GetShortPathRaw(string path)
    {
        try
        {
            var sb = new StringBuilder(1024);
            var n = GetShortPathNameW(path, sb, sb.Capacity);
            if (n > 0 && n < sb.Capacity) return sb.ToString();
            if (n >= sb.Capacity)
            {
                sb = new StringBuilder(n + 1);
                if (GetShortPathNameW(path, sb, sb.Capacity) > 0) return sb.ToString();
            }
        }
        catch { }
        return null;
    }
}

/// <summary>NVIDIA Parakeet TDT 0.6B (v2 EN or v3 multilingual EN+UA) through sherpa-onnx's offline transducer recognizer.</summary>
internal sealed class Parakeet : IRecognizer
{
    private readonly OfflineRecognizer recognizer;
    public SpeechEngine Engine { get; }

    public Parakeet(SpeechModel model)
    {
        Engine = model.Engine;
        string P(string f) => SpeechSetup.PathOf(model, f);
        foreach (var f in model.Files)
            if (!File.Exists(P(f))) throw new FileNotFoundException("Parakeet model file missing", f);

        var config = new OfflineRecognizerConfig();
        config.FeatConfig.SampleRate = AudioMath.SpeechRate;
        // sherpa-onnx reads the real feature size of NeMo models from the model's metadata; 80 is its documented default.
        config.FeatConfig.FeatureDim = 80;
        config.ModelConfig.Transducer.Encoder = Recognizers.NativePath(P("encoder.int8.onnx"));
        config.ModelConfig.Transducer.Decoder = Recognizers.NativePath(P("decoder.int8.onnx"));
        config.ModelConfig.Transducer.Joiner = Recognizers.NativePath(P("joiner.int8.onnx"));
        config.ModelConfig.Tokens = Recognizers.NativePath(P("tokens.txt"));
        config.ModelConfig.ModelType = "nemo_transducer";
        config.ModelConfig.NumThreads = AudioMath.ParakeetThreads(Environment.ProcessorCount);
        config.ModelConfig.Provider = "cpu";
        config.ModelConfig.Debug = 0;
        config.DecodingMethod = "greedy_search";
        recognizer = new OfflineRecognizer(config);

        // sherpa-onnx can construct with a null native handle if decoding/loading failed; validate immediately.
        try
        {
            using var probe = recognizer.CreateStream();
            if (probe is null) throw new InvalidOperationException("Parakeet returned a null stream handle.");
            probe.AcceptWaveform(AudioMath.SpeechRate, new float[AudioMath.SpeechRate / 10]);
            recognizer.Decode(probe);
            var _ = probe.Result?.Text;
        }
        catch (Exception e)
        {
            recognizer.Dispose();
            throw new InvalidOperationException("Parakeet native recognizer failed validation: " + e.Message, e);
        }
    }

    public Task<string> Transcribe(float[] audio, string prompt, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Decode is one native call and cannot stop halfway. The caller stops waiting on cancel; the result is dropped.
        using var stream = recognizer.CreateStream();
        if (stream is null) throw new InvalidOperationException("Parakeet stream handle was null.");
        stream.AcceptWaveform(AudioMath.SpeechRate, audio);
        recognizer.Decode(stream);
        token.ThrowIfCancellationRequested();
        try
        {
            return Task.FromResult(stream.Result?.Text ?? "");
        }
        catch (NullReferenceException e)
        {
            throw new InvalidOperationException("Parakeet recognizer returned a null native result handle.", e);
        }
    }

    public void Dispose() => recognizer.Dispose();
}

/// <summary>whisper.cpp through Whisper.net: the fallback engine, and the only one until Parakeet is downloaded.</summary>
internal sealed class WhisperEngine : IRecognizer
{
    private readonly WhisperFactory factory;
    private readonly string modelId;
    private readonly string language;
    public SpeechEngine Engine => SpeechEngine.Whisper;

    public WhisperEngine(SpeechModel model, string language = "auto")
    {
        modelId = model.Id;
        this.language = language;
        var path = SpeechSetup.PathOf(model, model.Files[0]);
        if (!File.Exists(path)) throw new FileNotFoundException("Whisper model missing", path);
        factory = WhisperFactory.FromPath(Recognizers.NativePath(path));
    }

    public async Task<string> Transcribe(float[] audio, string prompt, CancellationToken token)
    {
        // Whisper needs at least a second of audio.
        if (audio.Length < AudioMath.SpeechRate * 1.1)
        {
            var padded = new float[(int)(AudioMath.SpeechRate * 1.1)];
            audio.CopyTo(padded, 0);
            audio = padded;
        }
        var lang = modelId.EndsWith(".en", StringComparison.OrdinalIgnoreCase)
            ? "en"
            : (language is "uk" or "en" ? language : "auto");
        var builder = factory.CreateBuilder()
            .WithLanguage(lang)
            .WithThreads(Recognizers.Threads)
            .WithNoContext()
            .WithSingleSegment();
        if (prompt.Length > 0) builder = builder.WithPrompt(prompt);
        await using var processor = builder.Build();
        var words = new List<string>();
        await foreach (var segment in processor.ProcessAsync(audio, token)) words.Add(segment.Text);
        return string.Join(" ", words);
    }

    public void Dispose() => factory.Dispose();
}
