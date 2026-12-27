using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using JARVIS.Core;
using SherpaOnnx;

namespace JARVIS.App;

/// <summary>
/// Local zero-key Owner Voiceprint Biometrics ("Voice Lock") and shared speaker embedding extractor
/// built on the already-bundled <c>sherpa-onnx 2.0.4</c> <see cref="SpeakerEmbeddingExtractor"/> and
/// <see cref="SpeakerEmbeddingManager"/>. Supports multi-profile owner enrollment (e.g. desk mic + Bluetooth HFP),
/// persists float vectors in <c>%LOCALAPPDATA%\JARVIS\voiceprint.json</c>, automatically bypasses short urgent
/// commands (&lt; 1.0 s), and exposes <see cref="ExtractEmbedding"/> for multi-speaker meeting diarization.
/// </summary>
internal sealed class VoiceBiometrics : IDisposable
{
    public const float DefaultThreshold = 0.52f;
    private const int MinExtractSamples = AudioMath.SpeechRate / 4;  // 0.25 s
    private const int MinEnrollSamples = AudioMath.SpeechRate * 4 / 5; // 0.80 s
    private const int ShortCommandBypassSamples = AudioMath.SpeechRate; // 1.00 s
    private const int MaxProfiles = 6;
    private const int MaxSamplesPerProfile = 12;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private sealed class VoiceprintStoreDto
    {
        [JsonPropertyName("version")] public int Version { get; set; } = 1;
        [JsonPropertyName("dim")] public int Dim { get; set; }
        [JsonPropertyName("profiles")] public List<VoiceprintProfileDto> Profiles { get; set; } = new();
    }

    private sealed class VoiceprintProfileDto
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "default";
        [JsonPropertyName("updatedUtc")] public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
        [JsonPropertyName("samples")] public List<float[]> Samples { get; set; } = new();
    }

    private readonly object gate = new();
    private readonly string storePath;
    private readonly Dictionary<string, List<float[]>> profiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, float[]> centroids = new(StringComparer.OrdinalIgnoreCase);
    private SpeakerEmbeddingExtractor? extractor;
    private SpeakerEmbeddingManager? manager;
    private int embeddingDim;
    private bool loadFailed;
    private volatile bool enabled;
    private volatile bool disposed;

    public bool Enabled
    {
        get => enabled;
        set => enabled = value;
    }

    public static string DefaultStorePath => Path.Combine(Settings.LocalFolder, "voiceprint.json");

    public static string? FindInstalledModelPath()
    {
        var dir = Path.Combine(SpeechSetup.ModelsFolder, SpeechSetup.SpeakerEmbeddingModel.TargetSubfolder);
        if (!Directory.Exists(dir)) return null;

        var preferred = Path.Combine(dir, SpeechSetup.SpeakerEmbeddingModel.Files[0]);
        if (File.Exists(preferred)) return preferred;

        try
        {
            return Directory.EnumerateFiles(dir, "*.onnx", SearchOption.TopDirectoryOnly).FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    public static bool ModelInstalled => FindInstalledModelPath() is not null;

    public bool IsEnrolled
    {
        get
        {
            lock (gate) return profiles.Values.Any(v => v.Count > 0);
        }
    }

    public int EnrolledSampleCount
    {
        get
        {
            lock (gate) return profiles.Values.Sum(v => v.Count);
        }
    }

    public IReadOnlyList<string> ProfileNames
    {
        get
        {
            lock (gate) return profiles.Keys.ToList();
        }
    }

    public VoiceBiometrics(string? customStorePath = null)
    {
        storePath = string.IsNullOrWhiteSpace(customStorePath) ? DefaultStorePath : customStorePath;
        LoadFromDiskLocked();
    }

    /// <summary>
    /// Extracts a unit-normalized speaker embedding vector from 16 kHz mono float32 PCM audio.
    /// Returns <see langword="null"/> if the speaker embedding model is not installed or audio is too short.
    /// </summary>
    public float[]? ExtractEmbedding(float[] pcm16k)
    {
        if (disposed || pcm16k is null || pcm16k.Length < MinExtractSamples)
            return null;

        lock (gate)
        {
            if (disposed) return null;
            var ext = EnsureExtractorLocked();
            if (ext is null) return null;

            try
            {
                using var stream = ext.CreateStream();
                if (stream is null) return null;
                stream.AcceptWaveform(AudioMath.SpeechRate, pcm16k);
                stream.InputFinished();
                if (!ext.IsReady(stream)) return null;
                var vec = ext.Compute(stream);
                if (vec is null || vec.Length == 0) return null;
                return NormalizeUnit(vec);
            }
            catch (Exception ex)
            {
                Native.Log("voice biometrics extract", ex);
                return null;
            }
        }
    }

    /// <summary>
    /// Enrolls a 16 kHz voice sample for the owner under the specified microphone profile
    /// (e.g. <c>"default"</c>, <c>"desk-mic"</c>, <c>"bluetooth-hfp"</c>) and persists to disk.
    /// </summary>
    public bool EnrollSample(float[] pcm16k, string profile = "default")
    {
        if (disposed || pcm16k is null || pcm16k.Length < MinEnrollSamples)
            return false;

        var emb = ExtractEmbedding(pcm16k);
        if (emb is null || emb.Length == 0)
            return false;

        var profileName = string.IsNullOrWhiteSpace(profile) ? "default" : profile.Trim();

        lock (gate)
        {
            if (disposed) return false;

            // If a different embedding dimension model was installed, reset incompatible vectors cleanly.
            if (embeddingDim > 0 && embeddingDim != emb.Length)
            {
                profiles.Clear();
                centroids.Clear();
            }
            embeddingDim = emb.Length;

            if (!profiles.TryGetValue(profileName, out var list))
            {
                if (profiles.Count >= MaxProfiles)
                {
                    var oldest = profiles.Keys.FirstOrDefault(k => !string.Equals(k, "default", StringComparison.OrdinalIgnoreCase));
                    if (oldest is not null) profiles.Remove(oldest);
                }
                list = new List<float[]>();
                profiles[profileName] = list;
            }

            list.Add(emb);
            if (list.Count > MaxSamplesPerProfile)
                list.RemoveAt(0);

            RebuildManagerLocked();
            SaveToDiskLocked();
            AppLog.Info("voice-lock", $"enrolled profile={profileName} samples={list.Count} dim={embeddingDim}");
            return true;
        }
    }

    /// <summary>
    /// Verifies whether a 16 kHz mono utterance matches any enrolled owner microphone profile.
    /// Automatically bypasses short commands (&lt; 1.0 s) so urgent "stop"/"next"/"cancel" never get blocked,
    /// and transparently passes when Voice Lock is disabled or not yet enrolled.
    /// </summary>
    public (bool IsOwner, float Score, bool BypassedShortCommand) Verify(float[] pcm16k, float threshold = DefaultThreshold)
    {
        if (pcm16k is null || pcm16k.Length == 0)
            return (true, 1f, true);

        // Short urgent commands (< 1.0s) are never blocked by biometric gating.
        if (pcm16k.Length < ShortCommandBypassSamples)
            return (true, 1f, true);

        if (!enabled || !ModelInstalled)
            return (true, 1f, false);

        bool hasEnrollment;
        lock (gate) hasEnrollment = profiles.Values.Any(v => v.Count > 0);
        if (!hasEnrollment)
            return (true, 1f, false);

        var probe = ExtractEmbedding(pcm16k);
        if (probe is null || probe.Length == 0)
            return (true, 0f, false);

        lock (gate)
        {
            if (disposed || profiles.Count == 0)
                return (true, 1f, false);

            var clampedThreshold = Math.Clamp(threshold, 0.25f, 0.95f);
            float bestScore = -1f;
            bool verified = false;

            foreach (var (name, centroid) in centroids)
            {
                if (centroid.Length != probe.Length) continue;
                var score = AudioMath.CosineSimilarity(probe, centroid);
                if (score > bestScore) bestScore = score;
                if (manager is not null)
                {
                    try
                    {
                        if (manager.Verify(name, probe, clampedThreshold))
                            verified = true;
                    }
                    catch { }
                }
            }

            // Also score against individual profile samples to remain resilient across mic posture changes.
            foreach (var list in profiles.Values)
            {
                foreach (var sample in list)
                {
                    if (sample.Length != probe.Length) continue;
                    var score = AudioMath.CosineSimilarity(probe, sample);
                    if (score > bestScore) bestScore = score;
                }
            }

            if (bestScore < 0f) bestScore = 0f;
            var isOwner = verified || bestScore >= clampedThreshold;
            return (isOwner, bestScore, false);
        }
    }

    public void ClearEnrollment(string? profile = null)
    {
        lock (gate)
        {
            if (string.IsNullOrWhiteSpace(profile))
                profiles.Clear();
            else
                profiles.Remove(profile.Trim());

            RebuildManagerLocked();
            SaveToDiskLocked();
        }
    }

    /// <summary>Resets cached load-failure flag after a new speaker model pack is downloaded.</summary>
    public void ResetModelState()
    {
        lock (gate)
        {
            loadFailed = false;
            extractor?.Dispose();
            extractor = null;
        }
    }

    private SpeakerEmbeddingExtractor? EnsureExtractorLocked()
    {
        if (extractor is not null) return extractor;
        if (loadFailed) return null;

        var modelPath = FindInstalledModelPath();
        if (modelPath is null) return null;

        try
        {
            var cfg = new SpeakerEmbeddingExtractorConfig
            {
                Model = Recognizers.NativePath(modelPath),
                NumThreads = 2,
                Debug = 0,
                Provider = "cpu",
            };
            extractor = new SpeakerEmbeddingExtractor(cfg);
            if (embeddingDim == 0 && extractor.Dim > 0)
                embeddingDim = extractor.Dim;
            if (profiles.Count > 0 && manager is null)
                RebuildManagerLocked();
            AppLog.Info("voice-lock", $"loaded speaker extractor {Path.GetFileName(modelPath)} dim={extractor.Dim}");
            return extractor;
        }
        catch (Exception ex)
        {
            Native.Log("voice biometrics load", ex);
            loadFailed = true;
            try { extractor?.Dispose(); } catch { }
            extractor = null;
            return null;
        }
    }

    private void RebuildManagerLocked()
    {
        centroids.Clear();
        try { manager?.Dispose(); } catch { }
        manager = null;

        int dim = embeddingDim;
        if (dim <= 0)
        {
            var first = profiles.Values.SelectMany(v => v).FirstOrDefault(v => v.Length > 0);
            if (first is null) return;
            dim = first.Length;
            embeddingDim = dim;
        }

        foreach (var (name, list) in profiles)
        {
            if (list.Count == 0) continue;
            var centroid = AverageNormalized(list, dim);
            if (centroid is not null)
                centroids[name] = centroid;
        }

        if (centroids.Count == 0) return;

        try
        {
            var mgr = new SpeakerEmbeddingManager(dim);
            foreach (var (name, list) in profiles)
            {
                var valid = list.Where(v => v.Length == dim).ToList();
                if (valid.Count > 0)
                    mgr.Add(name, valid);
            }
            manager = mgr;
        }
        catch (Exception ex)
        {
            Native.Log("voice biometrics manager", ex);
            manager = null;
        }
    }

    private void LoadFromDiskLocked()
    {
        try
        {
            if (!File.Exists(storePath)) return;
            var json = File.ReadAllText(storePath);
            var dto = JsonSerializer.Deserialize<VoiceprintStoreDto>(json, JsonOptions);
            if (dto is null || dto.Profiles is null) return;

            embeddingDim = dto.Dim;
            profiles.Clear();
            foreach (var p in dto.Profiles)
            {
                if (string.IsNullOrWhiteSpace(p.Name) || p.Samples is null || p.Samples.Count == 0) continue;
                var valid = p.Samples
                    .Where(s => s is { Length: > 0 } && (embeddingDim == 0 || s.Length == embeddingDim))
                    .Select(NormalizeUnit)
                    .TakeLast(MaxSamplesPerProfile)
                    .ToList();
                if (valid.Count > 0)
                {
                    if (embeddingDim == 0) embeddingDim = valid[0].Length;
                    profiles[p.Name.Trim()] = valid;
                }
            }

            RebuildManagerLocked();
        }
        catch (Exception ex)
        {
            Native.Log("voice biometrics load store", ex);
        }
    }

    private void SaveToDiskLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(storePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var dto = new VoiceprintStoreDto
            {
                Version = 1,
                Dim = embeddingDim,
                Profiles = profiles
                    .Where(kv => kv.Value.Count > 0)
                    .Select(kv => new VoiceprintProfileDto
                    {
                        Name = kv.Key,
                        UpdatedUtc = DateTimeOffset.UtcNow,
                        Samples = kv.Value.ToList(),
                    })
                    .ToList(),
            };
            var tmp = storePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(dto, JsonOptions));
            File.Move(tmp, storePath, true);
        }
        catch (Exception ex)
        {
            Native.Log("voice biometrics save store", ex);
        }
    }

    private static float[] NormalizeUnit(float[] v)
    {
        var norm = MathF.Sqrt(AudioMath.DotProduct(v, v));
        var copy = new float[v.Length];
        if (norm > 1e-12f)
        {
            var inv = 1f / norm;
            for (int i = 0; i < v.Length; i++) copy[i] = v[i] * inv;
        }
        return copy;
    }

    private static float[]? AverageNormalized(List<float[]> samples, int dim)
    {
        var acc = new float[dim];
        int used = 0;
        foreach (var s in samples)
        {
            if (s.Length != dim) continue;
            for (int i = 0; i < dim; i++) acc[i] += s[i];
            used++;
        }
        return used > 0 ? NormalizeUnit(acc) : null;
    }

    public void Dispose()
    {
        disposed = true;
        lock (gate)
        {
            try { manager?.Dispose(); } catch { }
            try { extractor?.Dispose(); } catch { }
            manager = null;
            extractor = null;
        }
    }
}
