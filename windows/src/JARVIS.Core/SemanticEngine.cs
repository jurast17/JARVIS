using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace JARVIS.Core;

/// <summary>
/// Pluggable local bilingual EN↔UA embedding provider (implemented by OnnxEmbedder in JARVIS.App
/// using Sherpa's already-bundled onnxruntime.dll, with pure-Core CharTrigramEmbeddingProvider fallback).
/// </summary>
public interface IEmbeddingProvider
{
    int Dimensions { get; }
    bool IsReady { get; }
    float[]? EmbedQuery(string text);
    float[]? EmbedPassage(string text);
}

/// <summary>
/// Packs/unpacks 384-dim float32 vectors to compact IEEE-754 Half (FP16) blobs (768 bytes)
/// for zero-extension SQLite BLOB storage and fast SIMD scanning.
/// </summary>
public static class Fp16VectorCodec
{
    public const int DefaultDimensions = 384;
    public const int DefaultBlobBytes = DefaultDimensions * 2;

    public static byte[] Pack(ReadOnlySpan<float> vector)
    {
        if (vector.IsEmpty) return Array.Empty<byte>();
        var blob = new byte[vector.Length * 2];
        for (int i = 0; i < vector.Length; i++)
        {
            var half = (Half)vector[i];
            var bits = BitConverter.HalfToUInt16Bits(half);
            BinaryPrimitives.WriteUInt16LittleEndian(blob.AsSpan(i * 2, 2), bits);
        }
        return blob;
    }

    public static float[] Unpack(ReadOnlySpan<byte> blob)
    {
        int dims = blob.Length / 2;
        if (dims == 0) return Array.Empty<float>();
        var result = new float[dims];
        UnpackInto(blob, result);
        return result;
    }

    public static int UnpackInto(ReadOnlySpan<byte> blob, Span<float> destination)
    {
        int dims = Math.Min(blob.Length / 2, destination.Length);
        for (int i = 0; i < dims; i++)
        {
            var bits = BinaryPrimitives.ReadUInt16LittleEndian(blob.Slice(i * 2, 2));
            destination[i] = (float)BitConverter.UInt16BitsToHalf(bits);
        }
        return dims;
    }

    public static void L2Normalize(Span<float> vector)
    {
        if (vector.IsEmpty) return;
        float sumSq = SemanticMath.Dot(vector, vector);
        if (!float.IsFinite(sumSq) || sumSq <= 1e-12f) return;
        float invNorm = 1.0f / MathF.Sqrt(sumSq);

        int i = 0;
        int width = Vector<float>.Count;
        if (Vector.IsHardwareAccelerated && vector.Length >= width)
        {
            var vScale = new Vector<float>(invNorm);
            for (; i <= vector.Length - width; i += width)
            {
                var v = new Vector<float>(vector.Slice(i, width));
                (v * vScale).CopyTo(vector.Slice(i, width));
            }
        }
        for (; i < vector.Length; i++)
            vector[i] *= invNorm;
    }
}

/// <summary>
/// Hardware-accelerated SIMD vector operations using inbox System.Numerics.Vector&lt;float&gt;
/// (AVX2 / AVX-512 on .NET 10, zero external NuGet dependencies in JARVIS.Core).
/// </summary>
public static class SemanticMath
{
    public static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        int n = Math.Min(a.Length, b.Length);
        if (n == 0) return 0f;

        float sum = 0f;
        int i = 0;
        int width = Vector<float>.Count;
        if (Vector.IsHardwareAccelerated && n >= width)
        {
            var acc = Vector<float>.Zero;
            for (; i <= n - width; i += width)
            {
                var va = new Vector<float>(a.Slice(i, width));
                var vb = new Vector<float>(b.Slice(i, width));
                acc += va * vb;
            }
            sum = Vector.Sum(acc);
        }
        for (; i < n; i++)
            sum += a[i] * b[i];
        return sum;
    }

    public static float CosineSimilarity(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        int n = Math.Min(a.Length, b.Length);
        if (n == 0) return 0f;

        float dot = 0f, normA = 0f, normB = 0f;
        int i = 0;
        int width = Vector<float>.Count;
        if (Vector.IsHardwareAccelerated && n >= width)
        {
            var vDot = Vector<float>.Zero;
            var vNormA = Vector<float>.Zero;
            var vNormB = Vector<float>.Zero;
            for (; i <= n - width; i += width)
            {
                var va = new Vector<float>(a.Slice(i, width));
                var vb = new Vector<float>(b.Slice(i, width));
                vDot += va * vb;
                vNormA += va * va;
                vNormB += vb * vb;
            }
            dot = Vector.Sum(vDot);
            normA = Vector.Sum(vNormA);
            normB = Vector.Sum(vNormB);
        }
        for (; i < n; i++)
        {
            float x = a[i], y = b[i];
            dot += x * y;
            normA += x * x;
            normB += y * y;
        }
        if (normA <= 1e-12f || normB <= 1e-12f) return 0f;
        float sim = dot / MathF.Sqrt(normA * normB);
        return float.IsFinite(sim) ? Math.Clamp(sim, -1f, 1f) : 0f;
    }

    public static float CosineSimilarityFp16(ReadOnlySpan<float> query, ReadOnlySpan<byte> packedFp16, Span<float> scratch)
    {
        int dims = packedFp16.Length / 2;
        if (dims == 0 || query.Length != dims || scratch.Length < dims) return 0f;
        Fp16VectorCodec.UnpackInto(packedFp16, scratch);
        return CosineSimilarity(query, scratch[..dims]);
    }
}

public sealed record FusedScore<TKey>(TKey Key, double Score, int? LexicalRank, int? SemanticRank);

/// <summary>
/// Reciprocal Rank Fusion (RRF) combining SQLite FTS5 BM25 lexical rankings with
/// dense SIMD vector cosine similarity rankings without requiring sqlite-vec.
/// </summary>
public static class ReciprocalRankFusion
{
    public const double DefaultK = 60.0;

    public static IReadOnlyList<FusedScore<TKey>> Fuse<TKey>(
        IReadOnlyList<TKey> lexicalOrderedIds,
        IReadOnlyList<(TKey Key, float Similarity)> semanticScoredIds,
        int limit = 8,
        double k = DefaultK,
        double lexicalWeight = 1.0,
        double semanticWeight = 1.0,
        float minSemanticSimilarity = 0.20f) where TKey : notnull
    {
        limit = Math.Clamp(limit, 1, 200);
        var scores = new Dictionary<TKey, (double Score, int? LexRank, int? SemRank)>();

        if (lexicalOrderedIds is not null)
        {
            for (int i = 0; i < lexicalOrderedIds.Count; i++)
            {
                var key = lexicalOrderedIds[i];
                int rank = i + 1;
                double contrib = lexicalWeight / (k + rank);
                if (scores.TryGetValue(key, out var cur))
                {
                    if (cur.LexRank is null)
                        scores[key] = (cur.Score + contrib, rank, cur.SemRank);
                }
                else
                {
                    scores[key] = (contrib, rank, null);
                }
            }
        }

        if (semanticScoredIds is not null)
        {
            int rank = 0;
            foreach (var (key, sim) in semanticScoredIds)
            {
                if (!float.IsFinite(sim) || sim < minSemanticSimilarity) continue;
                rank++;
                double contrib = semanticWeight / (k + rank);
                if (scores.TryGetValue(key, out var cur))
                {
                    if (cur.SemRank is null)
                        scores[key] = (cur.Score + contrib, cur.LexRank, rank);
                }
                else
                {
                    scores[key] = (contrib, null, rank);
                }
            }
        }

        return scores
            .Select(kv => new FusedScore<TKey>(kv.Key, kv.Value.Score, kv.Value.LexRank, kv.Value.SemRank))
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.LexicalRank ?? int.MaxValue)
            .ThenBy(x => x.SemanticRank ?? int.MaxValue)
            .Take(limit)
            .ToList();
    }
}

/// <summary>
/// Graceful zero-dependency bilingual EN + UA Cyrillic-aware character-trigram + word-prefix
/// feature-hashing embedder (384 dims). Used automatically whenever no local ONNX model is installed.
/// </summary>
public sealed class CharTrigramEmbeddingProvider : IEmbeddingProvider
{
    public static readonly CharTrigramEmbeddingProvider Instance = new();

    private static readonly Regex WordRx = new(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    public int Dimensions { get; }
    public bool IsReady => true;

    public CharTrigramEmbeddingProvider(int dimensions = Fp16VectorCodec.DefaultDimensions)
    {
        Dimensions = Math.Clamp(dimensions, 64, 1024);
    }

    public float[]? EmbedQuery(string text) => Embed(text);
    public float[]? EmbedPassage(string text) => Embed(text);

    public float[] Embed(string? text)
    {
        var vec = new float[Dimensions];
        if (string.IsNullOrWhiteSpace(text)) return vec;

        var norm = text.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        foreach (Match m in WordRx.Matches(norm))
        {
            var word = m.Value;
            if (word.Length == 0) continue;

            // Whole-word feature (higher weight)
            Accumulate(vec, "w:" + word, word.Length >= 3 ? 2.2f : 1.0f);

            // Morphological stem prefix (handles Ukrainian & English inflections)
            if (word.Length >= 5)
            {
                var stemLen = Math.Min(word.Length - 1, Math.Max(4, word.Length - 2));
                Accumulate(vec, "p:" + word[..stemLen], 1.4f);
            }

            // Padded character 3-grams (robust to Ukrainian case endings & minor typos)
            var padded = "^" + word + "$";
            for (int i = 0; i <= padded.Length - 3; i++)
                Accumulate(vec, padded.Substring(i, 3), 0.75f);
        }

        Fp16VectorCodec.L2Normalize(vec);
        return vec;
    }

    private void Accumulate(float[] vec, string feature, float weight)
    {
        uint h1 = Fnv1a(feature, 2166136261u);
        uint h2 = Fnv1a(feature, 2166136261u ^ 0x9E3779B9u);
        int idx = (int)(h1 % (uint)Dimensions);
        float sign = (h2 & 1u) == 0 ? 1f : -1f;
        vec[idx] += sign * weight;
    }

    private static uint Fnv1a(string s, uint seed)
    {
        uint hash = seed;
        foreach (var ch in s)
        {
            hash ^= ch;
            hash *= 16777619u;
        }
        return hash;
    }
}

public sealed record TokenizedInput(long[] InputIds, long[] AttentionMask, long[] TokenTypeIds);

/// <summary>
/// Pure-C# tokenizer supporting BOTH HuggingFace SentencePiece Unigram (<c>tokenizer.json</c> for
/// <c>intfloat/multilingual-e5-small</c> / XLM-RoBERTa with <c>▁</c> metaspace and Viterbi DP)
/// AND standard BERT WordPiece (<c>tokenizer.json</c> WordPiece / <c>vocab.txt</c> with <c>##</c>).
/// Automatically applies E5 <c>"query: "</c> and <c>"passage: "</c> prefixes.
/// </summary>
public sealed class WordPieceTokenizer
{
    public const char Metaspace = '\u2581';

    private readonly Dictionary<string, int> vocab;
    private readonly Dictionary<string, double>? unigramScores;
    private readonly bool isUnigram;
    private readonly bool lowercase;
    private readonly int maxTokenLen;

    public int VocabSize => vocab.Count;
    public bool IsUnigram => isUnigram;
    public int ClsTokenId { get; }
    public int SepTokenId { get; }
    public int PadTokenId { get; }
    public int UnkTokenId { get; }

    private WordPieceTokenizer(
        Dictionary<string, int> vocab,
        Dictionary<string, double>? unigramScores,
        bool isUnigram,
        bool lowercase,
        int clsId,
        int sepId,
        int padId,
        int unkId)
    {
        this.vocab = vocab;
        this.unigramScores = unigramScores;
        this.isUnigram = isUnigram;
        this.lowercase = lowercase;
        ClsTokenId = clsId;
        SepTokenId = sepId;
        PadTokenId = padId;
        UnkTokenId = unkId;
        int maxL = 1;
        foreach (var k in vocab.Keys)
            if (k.Length > maxL) maxL = k.Length;
        maxTokenLen = Math.Min(maxL, 64);
    }

    public static WordPieceTokenizer? LoadFromDirectory(string modelDir)
    {
        if (string.IsNullOrWhiteSpace(modelDir) || !Directory.Exists(modelDir)) return null;
        var tokJson = Path.Combine(modelDir, "tokenizer.json");
        if (File.Exists(tokJson))
            return LoadFromTokenizerJson(tokJson);
        var vocabTxt = Path.Combine(modelDir, "vocab.txt");
        if (File.Exists(vocabTxt))
            return LoadFromVocabTxt(vocabTxt);
        return null;
    }

    public static WordPieceTokenizer LoadFromTokenizerJson(string path) =>
        ParseTokenizerJson(File.ReadAllText(path, Encoding.UTF8));

    public static WordPieceTokenizer LoadFromVocabTxt(string path) =>
        ParseVocabTxt(File.ReadAllText(path, Encoding.UTF8));

    public static WordPieceTokenizer ParseVocabTxt(string vocabText, bool lowercase = true)
    {
        var vocab = new Dictionary<string, int>(StringComparer.Ordinal);
        int id = 0;
        using var reader = new StringReader(vocabText ?? "");
        while (reader.ReadLine() is { } line)
        {
            var tok = line.TrimEnd('\r');
            if (tok.Length > 0 && !vocab.ContainsKey(tok))
                vocab[tok] = id;
            id++;
        }
        int cls = Lookup(vocab, "[CLS]", "<s>") ?? 101;
        int sep = Lookup(vocab, "[SEP]", "</s>") ?? 102;
        int pad = Lookup(vocab, "[PAD]", "<pad>") ?? 0;
        int unk = Lookup(vocab, "[UNK]", "<unk>") ?? 100;
        return new WordPieceTokenizer(vocab, null, isUnigram: false, lowercase: lowercase, cls, sep, pad, unk);
    }

    public static WordPieceTokenizer ParseTokenizerJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var vocab = new Dictionary<string, int>(StringComparer.Ordinal);
        Dictionary<string, double>? scores = null;
        bool isUnigram = false;
        bool lowercase = false;

        if (root.TryGetProperty("normalizer", out var norm) && norm.ValueKind == JsonValueKind.Object)
        {
            if (norm.TryGetProperty("lowercase", out var lc) && lc.ValueKind == JsonValueKind.True)
                lowercase = true;
        }

        int unkFromModel = -1;
        if (root.TryGetProperty("model", out var model) && model.ValueKind == JsonValueKind.Object)
        {
            var mType = model.TryGetProperty("type", out var tEl) ? (tEl.GetString() ?? "") : "";
            isUnigram = mType.Equals("Unigram", StringComparison.OrdinalIgnoreCase);
            if (model.TryGetProperty("unk_id", out var uEl) && uEl.TryGetInt32(out var uid))
                unkFromModel = uid;

            if (model.TryGetProperty("vocab", out var vEl))
            {
                if (vEl.ValueKind == JsonValueKind.Array)
                {
                    // HuggingFace Unigram format: [["<s>", 0.0], ["<pad>", 0.0], ["▁query", -6.2], ...]
                    isUnigram = true;
                    scores = new Dictionary<string, double>(StringComparer.Ordinal);
                    int idx = 0;
                    foreach (var item in vEl.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.Array && item.GetArrayLength() >= 2)
                        {
                            var piece = item[0].GetString() ?? "";
                            var sc = item[1].TryGetDouble(out var d) ? d : -10.0;
                            if (!vocab.ContainsKey(piece)) vocab[piece] = idx;
                            scores[piece] = sc;
                        }
                        idx++;
                    }
                }
                else if (vEl.ValueKind == JsonValueKind.Object)
                {
                    // HuggingFace WordPiece / BPE format: { "[PAD]": 0, "[UNK]": 100, ... }
                    foreach (var prop in vEl.EnumerateObject())
                    {
                        if (prop.Value.TryGetInt32(out var vid))
                            vocab[prop.Name] = vid;
                    }
                }
            }
        }

        if (root.TryGetProperty("added_tokens", out var added) && added.ValueKind == JsonValueKind.Array)
        {
            foreach (var tok in added.EnumerateArray())
            {
                if (tok.TryGetProperty("content", out var cEl) && tok.TryGetProperty("id", out var iEl)
                    && cEl.GetString() is { Length: > 0 } content && iEl.TryGetInt32(out var aid))
                {
                    vocab[content] = aid;
                }
            }
        }

        int cls = isUnigram
            ? (Lookup(vocab, "<s>", "[CLS]") ?? 0)
            : (Lookup(vocab, "[CLS]", "<s>") ?? 101);
        int sep = isUnigram
            ? (Lookup(vocab, "</s>", "[SEP]") ?? 2)
            : (Lookup(vocab, "[SEP]", "</s>") ?? 102);
        int pad = isUnigram
            ? (Lookup(vocab, "<pad>", "[PAD]") ?? 1)
            : (Lookup(vocab, "[PAD]", "<pad>") ?? 0);
        int unk = unkFromModel >= 0
            ? unkFromModel
            : (isUnigram ? (Lookup(vocab, "<unk>", "[UNK]") ?? 3) : (Lookup(vocab, "[UNK]", "<unk>") ?? 100));

        return new WordPieceTokenizer(vocab, scores, isUnigram, lowercase, cls, sep, pad, unk);
    }

    public TokenizedInput EncodeQuery(string text, int maxLength = 256)
    {
        var clean = (text ?? "").Trim();
        if (!clean.StartsWith("query:", StringComparison.OrdinalIgnoreCase))
            clean = "query: " + clean;
        return Encode(clean, maxLength);
    }

    public TokenizedInput EncodePassage(string text, int maxLength = 256)
    {
        var clean = (text ?? "").Trim();
        if (!clean.StartsWith("passage:", StringComparison.OrdinalIgnoreCase))
            clean = "passage: " + clean;
        return Encode(clean, maxLength);
    }

    public TokenizedInput Encode(string? text, int maxLength = 256)
    {
        maxLength = Math.Clamp(maxLength, 4, 512);
        var ids = new List<long>(Math.Min(maxLength, 64)) { ClsTokenId };

        if (!string.IsNullOrWhiteSpace(text))
        {
            var normalized = text.Normalize(NormalizationForm.FormKC);
            if (lowercase) normalized = normalized.ToLowerInvariant();
            if (isUnigram)
                EncodeUnigram(normalized, ids, maxLength - 1);
            else
                EncodeWordPiece(normalized, ids, maxLength - 1);
        }

        ids.Add(SepTokenId);
        int len = ids.Count;
        var mask = new long[len];
        Array.Fill(mask, 1L);
        var typeIds = new long[len];
        return new TokenizedInput(ids.ToArray(), mask, typeIds);
    }

    private void EncodeUnigram(string text, List<long> output, int limit)
    {
        // Split on whitespace, prefix each word with SentencePiece metaspace '▁' and run Viterbi DP.
        int i = 0;
        while (i < text.Length && output.Count < limit)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length) break;
            int start = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
            var piece = Metaspace + text[start..i];
            SegmentUnigramViterbi(piece, output, limit);
        }
    }

    private void SegmentUnigramViterbi(string s, List<long> output, int limit)
    {
        int n = s.Length;
        if (n == 0) return;
        var bestScore = new double[n + 1];
        var bestPrev = new int[n + 1];
        var bestId = new int[n + 1];
        Array.Fill(bestScore, double.NegativeInfinity);
        bestScore[0] = 0.0;

        for (int pos = 0; pos < n; pos++)
        {
            if (double.IsNegativeInfinity(bestScore[pos])) continue;
            bool matchedAny = false;
            int maxEnd = Math.Min(n, pos + maxTokenLen);
            for (int end = pos + 1; end <= maxEnd; end++)
            {
                var sub = s[pos..end];
                if (vocab.TryGetValue(sub, out int tid))
                {
                    matchedAny = true;
                    double sc = unigramScores is not null && unigramScores.TryGetValue(sub, out var sVal) ? sVal : -8.0;
                    double cand = bestScore[pos] + sc;
                    if (cand > bestScore[end])
                    {
                        bestScore[end] = cand;
                        bestPrev[end] = pos;
                        bestId[end] = tid;
                    }
                }
            }
            if (!matchedAny)
            {
                // Advance one UTF-16 code unit (or surrogate pair) as UNK so Viterbi never stalls.
                int step = char.IsHighSurrogate(s[pos]) && pos + 1 < n ? 2 : 1;
                int end = pos + step;
                double cand = bestScore[pos] - 25.0;
                if (cand > bestScore[end])
                {
                    bestScore[end] = cand;
                    bestPrev[end] = pos;
                    bestId[end] = UnkTokenId;
                }
            }
        }

        // Backtrack
        var reversed = new List<int>();
        int cur = n;
        while (cur > 0)
        {
            reversed.Add(bestId[cur]);
            cur = bestPrev[cur];
        }
        for (int k = reversed.Count - 1; k >= 0 && output.Count < limit; k--)
            output.Add(reversed[k]);
    }

    private void EncodeWordPiece(string text, List<long> output, int limit)
    {
        foreach (var token in BasicTokenize(text))
        {
            if (output.Count >= limit) break;
            if (vocab.TryGetValue(token, out var exact))
            {
                output.Add(exact);
                continue;
            }
            int start = 0;
            bool bad = false;
            var subIds = new List<int>();
            while (start < token.Length)
            {
                int end = Math.Min(token.Length, start + maxTokenLen);
                int found = -1;
                while (end > start)
                {
                    var slice = token[start..end];
                    var candidate = start == 0 ? slice : "##" + slice;
                    if (vocab.TryGetValue(candidate, out var id))
                    {
                        found = id;
                        break;
                    }
                    end--;
                }
                if (found < 0)
                {
                    bad = true;
                    break;
                }
                subIds.Add(found);
                start = end;
            }
            if (bad)
            {
                output.Add(UnkTokenId);
            }
            else
            {
                foreach (var sid in subIds)
                {
                    if (output.Count >= limit) break;
                    output.Add(sid);
                }
            }
        }
    }

    private static IEnumerable<string> BasicTokenize(string text)
    {
        var sb = new StringBuilder();
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (sb.Length > 0) { yield return sb.ToString(); sb.Clear(); }
            }
            else if (IsPunctuation(ch))
            {
                if (sb.Length > 0) { yield return sb.ToString(); sb.Clear(); }
                yield return ch.ToString();
            }
            else
            {
                sb.Append(ch);
            }
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    private static bool IsPunctuation(char ch)
    {
        var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
        return cat is UnicodeCategory.ConnectorPunctuation
            or UnicodeCategory.DashPunctuation
            or UnicodeCategory.OpenPunctuation
            or UnicodeCategory.ClosePunctuation
            or UnicodeCategory.InitialQuotePunctuation
            or UnicodeCategory.FinalQuotePunctuation
            or UnicodeCategory.OtherPunctuation
            or UnicodeCategory.MathSymbol
            or UnicodeCategory.CurrencySymbol
            or UnicodeCategory.OtherSymbol;
    }

    private static int? Lookup(Dictionary<string, int> v, params string[] candidates)
    {
        foreach (var c in candidates)
            if (v.TryGetValue(c, out var id)) return id;
        return null;
    }
}

/// <summary>
/// High-level bilingual EN↔UA hybrid search utilities combining SIMD FP16 vector ranking,
/// lexical token similarity (for 5 ms Target-Snap and memory retrieval), and graceful fallback.
/// </summary>
public static class SemanticEngine
{
    private static readonly Regex TokenRx = new(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static IEmbeddingProvider DefaultFallbackProvider => CharTrigramEmbeddingProvider.Instance;

    /// <summary>
    /// Scans packed FP16 vector blobs using SIMD cosine similarity with a single reusable scratch buffer.
    /// Zero per-row heap allocations (&lt; 5 ms for 50k 384-dim vectors).
    /// </summary>
    public static IReadOnlyList<(TKey Key, float Similarity)> RankVectors<TKey>(
        ReadOnlySpan<float> queryVec,
        IEnumerable<(TKey Key, byte[]? EmbeddingBlob)> candidates,
        int topK = 32,
        float minSimilarity = 0.20f)
    {
        if (queryVec.IsEmpty || candidates is null) return Array.Empty<(TKey, float)>();
        topK = Math.Clamp(topK, 1, 500);
        var scratch = new float[queryVec.Length];
        var hits = new List<(TKey Key, float Sim)>();

        foreach (var (key, blob) in candidates)
        {
            if (blob is null || blob.Length != queryVec.Length * 2) continue;
            var sim = SemanticMath.CosineSimilarityFp16(queryVec, blob, scratch);
            if (sim >= minSimilarity)
                hits.Add((key, sim));
        }

        hits.Sort((a, b) => b.Sim.CompareTo(a.Sim));
        if (hits.Count > topK) hits.RemoveRange(topK, hits.Count - topK);
        return hits;
    }

    /// <summary>
    /// Bilingual EN + UA token similarity in [0, 1] used by 5 ms Local Target-Snap and Memory retrieval.
    /// Supports exact match, substring containment, and prefix overlap for Ukrainian morphological inflections.
    /// </summary>
    public static double TokenSimilarity(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return 0.0;
        var normA = a.Trim().ToLowerInvariant();
        var normB = b.Trim().ToLowerInvariant();
        if (normA == normB) return 1.0;

        var toksA = ExtractTokens(normA);
        var toksB = ExtractTokens(normB);
        if (toksA.Count == 0 || toksB.Count == 0)
            return normB.Contains(normA, StringComparison.Ordinal) || normA.Contains(normB, StringComparison.Ordinal) ? 0.8 : 0.0;

        double matchedA = 0.0;
        foreach (var ta in toksA)
        {
            double best = 0.0;
            foreach (var tb in toksB)
            {
                if (ta == tb) { best = 1.0; break; }
                if (ta.Length >= 3 && tb.Length >= 3)
                {
                    int minLen = Math.Min(ta.Length, tb.Length);
                    int maxLen = Math.Max(ta.Length, tb.Length);
                    if ((tb.StartsWith(ta, StringComparison.Ordinal) || ta.StartsWith(tb, StringComparison.Ordinal)) && minLen * 2 >= maxLen)
                        best = Math.Max(best, 0.85 * minLen / maxLen + 0.15);
                    else
                    {
                        int common = CommonPrefixLength(ta, tb);
                        if (common >= 4 && common * 3 >= maxLen * 2)
                            best = Math.Max(best, (double)common / maxLen);
                    }
                }
            }
            matchedA += best;
        }

        double recallA = matchedA / toksA.Count;
        double precision = matchedA / toksB.Count;
        if (recallA + precision <= 1e-9) return 0.0;
        double f1 = 2.0 * recallA * precision / (recallA + precision);
        // Strong boost when every query token matches a label token cleanly (e.g. "Save" -> "Save File").
        if (recallA >= 0.99 && toksA.Count <= toksB.Count)
            return Math.Max(f1, 0.85);
        return Math.Clamp(f1, 0.0, 1.0);
    }

    /// <summary>
    /// Fast pure-Core lexical + char-trigram similarity score in [0, 1] when no neural ONNX query vector is supplied.
    /// </summary>
    public static double HybridLexicalScore(string query, string document)
    {
        if (string.IsNullOrWhiteSpace(query) || string.IsNullOrWhiteSpace(document)) return 0.0;
        var tokSim = TokenSimilarity(query, document);
        var qVec = CharTrigramEmbeddingProvider.Instance.Embed(query);
        var dVec = CharTrigramEmbeddingProvider.Instance.Embed(document);
        var triSim = Math.Max(0.0, SemanticMath.CosineSimilarity(qVec, dVec));
        double substrBoost = document.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase) ? 0.25 : 0.0;
        return Math.Clamp(tokSim * 0.55 + triSim * 0.45 + substrBoost, 0.0, 1.0);
    }

    private static List<string> ExtractTokens(string normalized)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in TokenRx.Matches(normalized))
        {
            if (seen.Add(m.Value))
                list.Add(m.Value);
        }
        return list;
    }

    private static int CommonPrefixLength(string a, string b)
    {
        int n = Math.Min(a.Length, b.Length);
        int i = 0;
        while (i < n && a[i] == b[i]) i++;
        return i;
    }
}
