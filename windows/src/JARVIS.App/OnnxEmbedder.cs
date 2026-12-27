using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Diagnostics;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Opt-in local bilingual EN↔UA semantic embedder (<c>multilingual-e5-small</c> INT8, ~120 MB, 384-dim).
/// ZERO NuGet collision: binds directly to the <c>onnxruntime.dll</c> (1.28.2) ALREADY bundled by
/// <c>org.k2fsa.sherpa.onnx</c> via <c>NativeLibrary.TryLoad</c> + <c>OrtGetApiBase()</c> C API v17+.
/// Cleanly disables itself (<see cref="IsReady"/> == false) with zero crash when the model or DLL is absent.
/// </summary>
internal sealed class OnnxEmbedder : IEmbeddingProvider, IDisposable
{
    public const int DefaultDimensions = 384;
    public const int DefaultMaxTokens = 256;
    private const uint OrtApiVersion = 17;
    private const int OrtLoggingLevelError = 3;
    private const int OrtEnableAll = 99;
    private const int OrtArenaAllocator = 1;
    private const int OrtMemTypeDefault = 0;
    private const int OnnxTensorElementDataTypeFloat = 1;
    private const int OnnxTensorElementDataTypeInt64 = 7;

    public static readonly string DefaultModelDir = Path.Combine(Settings.LocalFolder, "models", "multilingual-e5-small");
    public static readonly string ModelUrl = "https://huggingface.co/Xenova/multilingual-e5-small/resolve/main/onnx/model_quantized.onnx";
    public static readonly string TokenizerUrl = "https://huggingface.co/Xenova/multilingual-e5-small/resolve/main/tokenizer.json";

    private static readonly HttpClient DownloadHttp = new() { Timeout = TimeSpan.FromMinutes(15) };

    // Exact verified OrtApi struct slot indices from microsoft/onnxruntime onnxruntime_c_api.h (append-only ABI since v1.0).
    private const int SlotGetErrorMessage = 2;
    private const int SlotCreateEnv = 3;
    private const int SlotCreateSession = 7;
    private const int SlotRun = 9;
    private const int SlotCreateSessionOptions = 10;
    private const int SlotSetSessionGraphOptimizationLevel = 23;
    private const int SlotSetIntraOpNumThreads = 24;
    private const int SlotSessionGetInputCount = 30;
    private const int SlotSessionGetOutputCount = 31;
    private const int SlotSessionGetInputName = 36;
    private const int SlotSessionGetOutputName = 37;
    private const int SlotCreateTensorWithDataAsOrtValue = 49;
    private const int SlotGetTensorMutableData = 51;
    private const int SlotGetTensorElementType = 60;
    private const int SlotGetDimensionsCount = 61;
    private const int SlotGetDimensions = 62;
    private const int SlotGetTensorTypeAndShape = 65;
    private const int SlotCreateCpuMemoryInfo = 69;
    private const int SlotAllocatorFree = 76;
    private const int SlotGetAllocatorWithDefaultOptions = 78;
    private const int SlotReleaseEnv = 92;
    private const int SlotReleaseStatus = 93;
    private const int SlotReleaseMemoryInfo = 94;
    private const int SlotReleaseSession = 95;
    private const int SlotReleaseValue = 96;
    private const int SlotReleaseTensorTypeAndShapeInfo = 99;
    private const int SlotReleaseSessionOptions = 100;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint OrtGetApiBaseFn();

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint GetApiFn(uint version);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint GetVersionStringFn();

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint GetErrorMessageFn(nint status);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint CreateEnvFn(int logSeverityLevel, [MarshalAs(UnmanagedType.LPUTF8Str)] string logId, out nint env);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint CreateSessionOptionsFn(out nint options);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint SetSessionGraphOptimizationLevelFn(nint options, int graphOptimizationLevel);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint SetIntraOpNumThreadsFn(nint options, int intraOpNumThreads);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint CreateSessionFn(nint env, [MarshalAs(UnmanagedType.LPWStr)] string modelPath, nint options, out nint session);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint SessionGetCountFn(nint session, out nuint count);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint SessionGetNameFn(nint session, nuint index, nint allocator, out nint namePtr);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint GetAllocatorWithDefaultOptionsFn(out nint allocator);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint AllocatorFreeFn(nint allocator, nint ptr);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint CreateCpuMemoryInfoFn(int allocatorType, int memType, out nint memInfo);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint CreateTensorWithDataAsOrtValueFn(
        nint memInfo,
        nint dataPtr,
        nuint dataByteLen,
        [In] long[] shape,
        nuint shapeLen,
        int tensorElementDataType,
        out nint value);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint RunFn(
        nint session,
        nint runOptions,
        [In] nint[] inputNames,
        [In] nint[] inputs,
        nuint inputLen,
        [In] nint[] outputNames,
        nuint outputNamesLen,
        [In, Out] nint[] outputs);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint GetTensorTypeAndShapeFn(nint value, out nint info);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint GetTensorElementTypeFn(nint info, out int elementType);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint GetDimensionsCountFn(nint info, out nuint count);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint GetDimensionsFn(nint info, [Out] long[] dims, nuint dimsLen);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint GetTensorMutableDataFn(nint value, out nint dataPtr);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void ReleasePtrFn(nint ptr);

    private readonly object inferGate = new();
    private readonly string modelDir;

    private nint dllHandle;
    private bool ownsDllHandle;
    private nint ortApi;
    private nint env;
    private nint sessionOptions;
    private nint session;
    private nint memInfo;

    private GetErrorMessageFn? fnGetErrorMessage;
    private CreateEnvFn? fnCreateEnv;
    private CreateSessionOptionsFn? fnCreateSessionOptions;
    private SetSessionGraphOptimizationLevelFn? fnSetOptLevel;
    private SetIntraOpNumThreadsFn? fnSetIntraThreads;
    private CreateSessionFn? fnCreateSession;
    private SessionGetCountFn? fnGetInputCount;
    private SessionGetCountFn? fnGetOutputCount;
    private SessionGetNameFn? fnGetInputName;
    private SessionGetNameFn? fnGetOutputName;
    private GetAllocatorWithDefaultOptionsFn? fnGetAllocator;
    private AllocatorFreeFn? fnAllocatorFree;
    private CreateCpuMemoryInfoFn? fnCreateCpuMemInfo;
    private CreateTensorWithDataAsOrtValueFn? fnCreateTensor;
    private RunFn? fnRun;
    private GetTensorTypeAndShapeFn? fnGetTypeAndShape;
    private GetTensorElementTypeFn? fnGetElementType;
    private GetDimensionsCountFn? fnGetDimsCount;
    private GetDimensionsFn? fnGetDims;
    private GetTensorMutableDataFn? fnGetMutableData;
    private ReleasePtrFn? fnReleaseEnv;
    private ReleasePtrFn? fnReleaseStatus;
    private ReleasePtrFn? fnReleaseMemInfo;
    private ReleasePtrFn? fnReleaseSession;
    private ReleasePtrFn? fnReleaseValue;
    private ReleasePtrFn? fnReleaseTypeAndShape;
    private ReleasePtrFn? fnReleaseSessionOptions;

    private WordPieceTokenizer? tokenizer;
    private string[] inputNames = Array.Empty<string>();
    private string outputName = "last_hidden_state";
    private bool hasTokenTypeIds;
    private bool disposed;

    public int Dimensions => DefaultDimensions;
    public string OrtVersion { get; private set; } = "";
    public string? LastError { get; private set; }
    public bool IsOrtLoaded => ortApi != 0;
    public bool IsReady => !disposed && session != 0 && tokenizer is not null && memInfo != 0;

    public OnnxEmbedder(string? modelDir = null, bool autoLoad = true)
    {
        this.modelDir = string.IsNullOrWhiteSpace(modelDir) ? DefaultModelDir : modelDir;
        if (autoLoad)
            TryInitialize();
    }

    public static bool IsModelInstalled(string? modelDir = null)
    {
        var dir = string.IsNullOrWhiteSpace(modelDir) ? DefaultModelDir : modelDir;
        return FindModelFile(dir) is not null
            && (File.Exists(Path.Combine(dir, "tokenizer.json")) || File.Exists(Path.Combine(dir, "vocab.txt")));
    }

    private static string? FindModelFile(string dir)
    {
        if (!Directory.Exists(dir)) return null;
        var q = Path.Combine(dir, "model_quantized.onnx");
        if (File.Exists(q)) return q;
        var m = Path.Combine(dir, "model.onnx");
        if (File.Exists(m)) return m;
        return null;
    }

    /// <summary>Attempts to load Sherpa's bundled onnxruntime.dll and open the local E5-small session if installed.</summary>
    public bool TryInitialize()
    {
        lock (inferGate)
        {
            if (disposed) return false;
            if (IsReady) return true;

            LastError = null;
            var modelPath = FindModelFile(modelDir);
            if (modelPath is null)
            {
                LastError = $"Embedding model not installed in {modelDir}";
                return false;
            }

            if (!TryLoadOrtApi())
                return false;

            try
            {
                tokenizer = WordPieceTokenizer.LoadFromDirectory(modelDir);
                if (tokenizer is null)
                {
                    LastError = $"Tokenizer file (tokenizer.json or vocab.txt) not found in {modelDir}";
                    return false;
                }

                CheckStatus(fnCreateEnv!(OrtLoggingLevelError, "JARVIS.Embedder", out env));
                CheckStatus(fnCreateSessionOptions!(out sessionOptions));
                CheckStatus(fnSetOptLevel!(sessionOptions, OrtEnableAll));
                CheckStatus(fnSetIntraThreads!(sessionOptions, Math.Clamp(Environment.ProcessorCount / 2, 1, 4)));
                CheckStatus(fnCreateSession!(env, modelPath, sessionOptions, out session));
                CheckStatus(fnCreateCpuMemInfo!(OrtArenaAllocator, OrtMemTypeDefault, out memInfo));

                DiscoverSessionIo();
                return true;
            }
            catch (Exception e)
            {
                LastError = e.Message;
                Native.Log("onnx embedder init", e);
                ReleaseSessionResources();
                return false;
            }
        }
    }

    public float[]? EmbedQuery(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || !IsReady) return null;
        var tok = tokenizer!.EncodeQuery(text, DefaultMaxTokens);
        return RunInference(tok);
    }

    public float[]? EmbedPassage(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || !IsReady) return null;
        var tok = tokenizer!.EncodePassage(text, DefaultMaxTokens);
        return RunInference(tok);
    }

    /// <summary>
    /// Verifies native ORT C API ABI health and (when the model is installed) runs an EN + UA
    /// bilingual self-test checking 384-dim unit-norm output and latency.
    /// </summary>
    public (bool Ok, string Diagnostic) VerifySelf()
    {
        lock (inferGate)
        {
            if (disposed) return (false, "OnnxEmbedder is disposed.");
            if (!TryLoadOrtApi())
                return (false, $"onnxruntime.dll unavailable: {LastError ?? "not found"}");

            if (!IsReady && IsModelInstalled(modelDir))
                TryInitialize();

            if (!IsReady)
            {
                // Verify basic ORT C API calls work cleanly against the bundled DLL even before model download.
                nint testEnv = 0, testOpts = 0;
                try
                {
                    CheckStatus(fnCreateEnv!(OrtLoggingLevelError, "JARVIS.SelfTest", out testEnv));
                    CheckStatus(fnCreateSessionOptions!(out testOpts));
                    return (true, $"ONNX Runtime {OrtVersion} ABI OK (model not installed yet — opt-in download available).");
                }
                catch (Exception e)
                {
                    return (false, $"ONNX Runtime {OrtVersion} ABI check failed: {e.Message}");
                }
                finally
                {
                    if (testOpts != 0) fnReleaseSessionOptions?.Invoke(testOpts);
                    if (testEnv != 0) fnReleaseEnv?.Invoke(testEnv);
                }
            }
        }

        try
        {
            var sw = Stopwatch.StartNew();
            var q = EmbedQuery("search local documents");
            var p = EmbedPassage("пошук локальних документів");
            sw.Stop();
            if (q is null || p is null || q.Length != DefaultDimensions || p.Length != DefaultDimensions)
                return (false, $"Unexpected embedding dimensions (q={q?.Length ?? 0}, p={p?.Length ?? 0}).");
            float normQ = MathF.Sqrt(SemanticMath.Dot(q, q));
            float sim = SemanticMath.CosineSimilarity(q, p);
            if (!float.IsFinite(normQ) || MathF.Abs(normQ - 1.0f) > 0.05f || !float.IsFinite(sim))
                return (false, $"Invalid embedding norm/similarity (norm={normQ:0.###}, sim={sim:0.###}).");
            return (true, $"ONNX Runtime {OrtVersion} + multilingual-e5-small OK ({DefaultDimensions}d, EN↔UA sim={sim:0.00}, 2 embeds in {sw.ElapsedMilliseconds} ms).");
        }
        catch (Exception e)
        {
            return (false, $"Embedding self-test error: {e.Message}");
        }
    }

    /// <summary>Opt-in downloader for <c>Xenova/multilingual-e5-small</c> INT8 (~120 MB) + <c>tokenizer.json</c> from HuggingFace.</summary>
    public static async Task<bool> DownloadModelAsync(string? targetDir = null, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var dir = string.IsNullOrWhiteSpace(targetDir) ? DefaultModelDir : targetDir;
        Directory.CreateDirectory(dir);
        var tokDest = Path.Combine(dir, "tokenizer.json");
        var modelDest = Path.Combine(dir, "model_quantized.onnx");

        try
        {
            progress?.Report(0.02);
            if (!File.Exists(tokDest))
                await DownloadFileAtomicAsync(TokenizerUrl, tokDest, p => progress?.Report(0.02 + p * 0.08), ct).ConfigureAwait(false);
            progress?.Report(0.10);
            if (!File.Exists(modelDest))
                await DownloadFileAtomicAsync(ModelUrl, modelDest, p => progress?.Report(0.10 + p * 0.88), ct).ConfigureAwait(false);
            progress?.Report(1.0);
            return File.Exists(tokDest) && File.Exists(modelDest);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            Native.Log("onnx model download", e);
            return false;
        }
    }

    private static async Task DownloadFileAtomicAsync(string url, string destination, Action<double>? report, CancellationToken ct)
    {
        var part = destination + ".part";
        try
        {
            using var resp = await DownloadHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? -1L;
            await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                var buf = new byte[65536];
                long written = 0;
                int read;
                while ((read = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, read), ct).ConfigureAwait(false);
                    written += read;
                    if (total > 0) report?.Invoke(Math.Clamp((double)written / total, 0.0, 1.0));
                }
            }
            if (new FileInfo(part).Length < 64)
                throw new InvalidDataException($"Downloaded file was unexpectedly small: {url}");
            File.Move(part, destination, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(part)) File.Delete(part); } catch { }
            throw;
        }
    }

    private float[]? RunInference(TokenizedInput tok)
    {
        if (tok.InputIds.Length == 0) return null;
        lock (inferGate)
        {
            if (!IsReady) return null;

            int seqLen = tok.InputIds.Length;
            long[] shape = { 1L, seqLen };
            nuint byteLen = (nuint)(seqLen * sizeof(long));

            var handles = new List<GCHandle>(3);
            var inputVals = new List<nint>(3);
            var nativeInNames = new List<nint>(3);
            nint nativeOutName = 0;
            nint outVal = 0;
            nint shapeInfo = 0;

            try
            {
                nint CreateInt64Tensor(long[] data)
                {
                    var h = GCHandle.Alloc(data, GCHandleType.Pinned);
                    handles.Add(h);
                    CheckStatus(fnCreateTensor!(memInfo, h.AddrOfPinnedObject(), byteLen, shape, 2, OnnxTensorElementDataTypeInt64, out var val));
                    inputVals.Add(val);
                    return val;
                }

                CreateInt64Tensor(tok.InputIds);
                nativeInNames.Add(Marshal.StringToCoTaskMemUTF8(inputNames.Length > 0 ? inputNames[0] : "input_ids"));

                if (inputNames.Length >= 2)
                {
                    CreateInt64Tensor(tok.AttentionMask);
                    nativeInNames.Add(Marshal.StringToCoTaskMemUTF8(inputNames[1]));
                }
                if (hasTokenTypeIds && inputNames.Length >= 3)
                {
                    CreateInt64Tensor(tok.TokenTypeIds);
                    nativeInNames.Add(Marshal.StringToCoTaskMemUTF8(inputNames[2]));
                }

                nativeOutName = Marshal.StringToCoTaskMemUTF8(outputName);
                var outNamesArr = new[] { nativeOutName };
                var outValsArr = new nint[1];

                CheckStatus(fnRun!(
                    session,
                    0,
                    nativeInNames.ToArray(),
                    inputVals.ToArray(),
                    (nuint)inputVals.Count,
                    outNamesArr,
                    1,
                    outValsArr));

                outVal = outValsArr[0];
                if (outVal == 0) return null;

                CheckStatus(fnGetTypeAndShape!(outVal, out shapeInfo));
                CheckStatus(fnGetElementType!(shapeInfo, out var elemType));
                if (elemType != OnnxTensorElementDataTypeFloat)
                    return null;

                CheckStatus(fnGetDimsCount!(shapeInfo, out var rank));
                var dims = new long[Math.Max(1, (int)rank)];
                CheckStatus(fnGetDims!(shapeInfo, dims, rank));
                CheckStatus(fnGetMutableData!(outVal, out var dataPtr));
                if (dataPtr == 0) return null;

                if (dims.Length == 3)
                {
                    // [1, seqLen, hiddenSize] -> E5 attention-masked mean pooling + L2 normalization
                    int outSeq = (int)dims[1];
                    int hidden = (int)dims[2];
                    if (outSeq <= 0 || hidden <= 0 || hidden > 4096) return null;

                    int total = outSeq * hidden;
                    var raw = new float[total];
                    Marshal.Copy(dataPtr, raw, 0, total);

                    var pooled = new float[hidden];
                    int validTokens = 0;
                    int steps = Math.Min(outSeq, tok.AttentionMask.Length);
                    for (int t = 0; t < steps; t++)
                    {
                        if (tok.AttentionMask[t] == 0) continue;
                        validTokens++;
                        int rowOffset = t * hidden;
                        for (int d = 0; d < hidden; d++)
                            pooled[d] += raw[rowOffset + d];
                    }
                    if (validTokens > 0)
                    {
                        float inv = 1.0f / validTokens;
                        for (int d = 0; d < hidden; d++)
                            pooled[d] *= inv;
                    }
                    Fp16VectorCodec.L2Normalize(pooled);
                    return pooled;
                }

                if (dims.Length == 2)
                {
                    // [1, hiddenSize]
                    int hidden = (int)dims[1];
                    if (hidden <= 0 || hidden > 4096) return null;
                    var pooled = new float[hidden];
                    Marshal.Copy(dataPtr, pooled, 0, hidden);
                    Fp16VectorCodec.L2Normalize(pooled);
                    return pooled;
                }

                return null;
            }
            catch (Exception e)
            {
                LastError = e.Message;
                Native.Log("onnx embedder run", e);
                return null;
            }
            finally
            {
                if (shapeInfo != 0) fnReleaseTypeAndShape?.Invoke(shapeInfo);
                if (outVal != 0) fnReleaseValue?.Invoke(outVal);
                foreach (var v in inputVals)
                    if (v != 0) fnReleaseValue?.Invoke(v);
                foreach (var p in nativeInNames)
                    if (p != 0) Marshal.FreeCoTaskMem(p);
                if (nativeOutName != 0) Marshal.FreeCoTaskMem(nativeOutName);
                foreach (var h in handles)
                    if (h.IsAllocated) h.Free();
            }
        }
    }

    private void DiscoverSessionIo()
    {
        CheckStatus(fnGetAllocator!(out var allocator));
        CheckStatus(fnGetInputCount!(session, out var inCount));
        var ins = new List<string>((int)inCount);
        for (nuint i = 0; i < inCount; i++)
        {
            CheckStatus(fnGetInputName!(session, i, allocator, out var namePtr));
            try
            {
                var name = Marshal.PtrToStringUTF8(namePtr) ?? "";
                ins.Add(name);
            }
            finally
            {
                if (namePtr != 0) _ = fnAllocatorFree!(allocator, namePtr);
            }
        }

        // Order inputs canonically: input_ids, attention_mask, [token_type_ids]
        var ordered = new List<string>(3);
        var idName = ins.FirstOrDefault(n => n.Contains("input_ids", StringComparison.OrdinalIgnoreCase)) ?? (ins.Count > 0 ? ins[0] : "input_ids");
        ordered.Add(idName);
        var maskName = ins.FirstOrDefault(n => n.Contains("attention_mask", StringComparison.OrdinalIgnoreCase));
        if (maskName is not null) ordered.Add(maskName);
        var typeName = ins.FirstOrDefault(n => n.Contains("token_type_ids", StringComparison.OrdinalIgnoreCase));
        hasTokenTypeIds = typeName is not null;
        if (typeName is not null) ordered.Add(typeName);
        inputNames = ordered.ToArray();

        CheckStatus(fnGetOutputCount!(session, out var outCount));
        if (outCount > 0)
        {
            var outs = new List<string>((int)outCount);
            for (nuint i = 0; i < outCount; i++)
            {
                CheckStatus(fnGetOutputName!(session, i, allocator, out var namePtr));
                try
                {
                    var name = Marshal.PtrToStringUTF8(namePtr) ?? "";
                    if (name.Length > 0) outs.Add(name);
                }
                finally
                {
                    if (namePtr != 0) _ = fnAllocatorFree!(allocator, namePtr);
                }
            }
            outputName = outs.FirstOrDefault(n => n.Contains("sentence_embedding", StringComparison.OrdinalIgnoreCase))
                ?? outs.FirstOrDefault(n => n.Contains("last_hidden_state", StringComparison.OrdinalIgnoreCase))
                ?? outs.FirstOrDefault()
                ?? "last_hidden_state";
        }
    }

    private bool TryLoadOrtApi()
    {
        if (ortApi != 0) return true;
        try
        {
            if (dllHandle == 0)
            {
                // CRITICAL: NEVER pass bare "onnxruntime.dll" to NativeLibrary.TryLoad!
                // Windows 11 24H2+ ships an older C:\Windows\System32\onnxruntime.dll (1.17) which
                // would poison the process DLL table and crash sherpa-onnx-c-api.dll (0xC0000005).
                // Always resolve explicitly from the app-bundled directory / runtimes/<rid>/native.
                var rid = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64";
                var candidates = new[]
                {
                    Path.Combine(AppContext.BaseDirectory, "onnxruntime.dll"),
                    Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native", "onnxruntime.dll"),
                };
                foreach (var c in candidates)
                {
                    if (File.Exists(c) && NativeLibrary.TryLoad(c, out dllHandle))
                    {
                        ownsDllHandle = true;
                        break;
                    }
                }
            }

            if (dllHandle == 0)
            {
                LastError = "onnxruntime.dll not found in application directory.";
                return false;
            }

            if (!NativeLibrary.TryGetExport(dllHandle, "OrtGetApiBase", out var getApiBasePtr))
            {
                LastError = "OrtGetApiBase export missing from onnxruntime.dll.";
                return false;
            }

            var getApiBase = Marshal.GetDelegateForFunctionPointer<OrtGetApiBaseFn>(getApiBasePtr);
            var apiBase = getApiBase();
            if (apiBase == 0)
            {
                LastError = "OrtGetApiBase() returned null.";
                return false;
            }

            var getApiFn = Marshal.GetDelegateForFunctionPointer<GetApiFn>(Marshal.ReadIntPtr(apiBase, 0));
            var getVerFn = Marshal.GetDelegateForFunctionPointer<GetVersionStringFn>(Marshal.ReadIntPtr(apiBase, nint.Size));
            var verPtr = getVerFn();
            OrtVersion = verPtr != 0 ? (Marshal.PtrToStringUTF8(verPtr) ?? "unknown") : "unknown";

            foreach (var v in new[] { OrtApiVersion, 16u, 14u })
            {
                ortApi = getApiFn(v);
                if (ortApi != 0) break;
            }
            if (ortApi == 0)
            {
                LastError = $"ORT API version {OrtApiVersion} unsupported by onnxruntime.dll ({OrtVersion}).";
                return false;
            }

            T Bind<T>(int slot) where T : Delegate =>
                Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(ortApi, slot * nint.Size));

            fnGetErrorMessage = Bind<GetErrorMessageFn>(SlotGetErrorMessage);
            fnCreateEnv = Bind<CreateEnvFn>(SlotCreateEnv);
            fnCreateSession = Bind<CreateSessionFn>(SlotCreateSession);
            fnRun = Bind<RunFn>(SlotRun);
            fnCreateSessionOptions = Bind<CreateSessionOptionsFn>(SlotCreateSessionOptions);
            fnSetOptLevel = Bind<SetSessionGraphOptimizationLevelFn>(SlotSetSessionGraphOptimizationLevel);
            fnSetIntraThreads = Bind<SetIntraOpNumThreadsFn>(SlotSetIntraOpNumThreads);
            fnGetInputCount = Bind<SessionGetCountFn>(SlotSessionGetInputCount);
            fnGetOutputCount = Bind<SessionGetCountFn>(SlotSessionGetOutputCount);
            fnGetInputName = Bind<SessionGetNameFn>(SlotSessionGetInputName);
            fnGetOutputName = Bind<SessionGetNameFn>(SlotSessionGetOutputName);
            fnCreateTensor = Bind<CreateTensorWithDataAsOrtValueFn>(SlotCreateTensorWithDataAsOrtValue);
            fnGetMutableData = Bind<GetTensorMutableDataFn>(SlotGetTensorMutableData);
            fnGetElementType = Bind<GetTensorElementTypeFn>(SlotGetTensorElementType);
            fnGetDimsCount = Bind<GetDimensionsCountFn>(SlotGetDimensionsCount);
            fnGetDims = Bind<GetDimensionsFn>(SlotGetDimensions);
            fnGetTypeAndShape = Bind<GetTensorTypeAndShapeFn>(SlotGetTensorTypeAndShape);
            fnCreateCpuMemInfo = Bind<CreateCpuMemoryInfoFn>(SlotCreateCpuMemoryInfo);
            fnAllocatorFree = Bind<AllocatorFreeFn>(SlotAllocatorFree);
            fnGetAllocator = Bind<GetAllocatorWithDefaultOptionsFn>(SlotGetAllocatorWithDefaultOptions);
            fnReleaseEnv = Bind<ReleasePtrFn>(SlotReleaseEnv);
            fnReleaseStatus = Bind<ReleasePtrFn>(SlotReleaseStatus);
            fnReleaseMemInfo = Bind<ReleasePtrFn>(SlotReleaseMemoryInfo);
            fnReleaseSession = Bind<ReleasePtrFn>(SlotReleaseSession);
            fnReleaseValue = Bind<ReleasePtrFn>(SlotReleaseValue);
            fnReleaseTypeAndShape = Bind<ReleasePtrFn>(SlotReleaseTensorTypeAndShapeInfo);
            fnReleaseSessionOptions = Bind<ReleasePtrFn>(SlotReleaseSessionOptions);
            return true;
        }
        catch (Exception e)
        {
            LastError = e.Message;
            ortApi = 0;
            return false;
        }
    }

    private void CheckStatus(nint status)
    {
        if (status == 0) return;
        string msg = "Unknown ONNX Runtime error";
        try
        {
            var ptr = fnGetErrorMessage?.Invoke(status) ?? 0;
            if (ptr != 0) msg = Marshal.PtrToStringUTF8(ptr) ?? msg;
        }
        finally
        {
            fnReleaseStatus?.Invoke(status);
        }
        throw new InvalidOperationException("ONNX Runtime: " + msg);
    }

    private void ReleaseSessionResources()
    {
        if (memInfo != 0) { fnReleaseMemInfo?.Invoke(memInfo); memInfo = 0; }
        if (session != 0) { fnReleaseSession?.Invoke(session); session = 0; }
        if (sessionOptions != 0) { fnReleaseSessionOptions?.Invoke(sessionOptions); sessionOptions = 0; }
        if (env != 0) { fnReleaseEnv?.Invoke(env); env = 0; }
        tokenizer = null;
    }

    public void Dispose()
    {
        lock (inferGate)
        {
            if (disposed) return;
            disposed = true;
            ReleaseSessionResources();
            ortApi = 0;
            if (ownsDllHandle && dllHandle != 0)
            {
                try { NativeLibrary.Free(dllHandle); } catch { }
                dllHandle = 0;
                ownsDllHandle = false;
            }
        }
    }
}
