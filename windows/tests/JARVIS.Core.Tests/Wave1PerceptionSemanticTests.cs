using System.IO.Compression;
using System.Text;
using JARVIS.Core;

namespace JARVIS.Core.Tests;

public class Wave1PerceptionSemanticTests
{
    // ---- 1. KnowledgeIndex.ExtractPdfTextLite: Ukrainian / Cyrillic Unicode PDFs ----------------------------

    [Fact]
    public void ExtractPdfTextLitePreservesUtf16BeCyrillicLiteralAndHexStreams()
    {
        var uaText = "Привіт Джарвіс — фінансовий звіт 2026";
        var utf16BeBytes = new byte[] { 0xFE, 0xFF }.Concat(Encoding.BigEndianUnicode.GetBytes(uaText)).ToArray();

        // Build literal PDF stream with UTF-16BE BOM bytes inside FlateDecode
        var literalStream = new List<byte>();
        literalStream.AddRange(Encoding.Latin1.GetBytes("BT /F1 12 Tf ("));
        foreach (var b in utf16BeBytes)
        {
            if (b is (byte)'(' or (byte)')' or (byte)'\\') literalStream.Add((byte)'\\');
            literalStream.Add(b);
        }
        literalStream.AddRange(Encoding.Latin1.GetBytes(") Tj ET"));

        var pdfLiteral = BuildFlatePdf(literalStream.ToArray());
        var extractedLiteral = KnowledgeIndex.ExtractPdfTextLite(pdfLiteral);
        Assert.Contains("Привіт Джарвіс", extractedLiteral);
        Assert.Contains("фінансовий звіт 2026", extractedLiteral);

        // Build hex PDF stream (<FEFF...> and BOM-less 2-byte Unicode Cyrillic <0417043204560442>)
        var hexWithBom = Convert.ToHexString(utf16BeBytes);
        var bomlessUa = Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes("Звітність"));
        var hexStream = Encoding.Latin1.GetBytes($"BT /F1 12 Tf <{hexWithBom}> Tj <{bomlessUa}> Tj ET");
        var pdfHex = BuildFlatePdf(hexStream);
        var extractedHex = KnowledgeIndex.ExtractPdfTextLite(pdfHex);
        Assert.Contains("Привіт Джарвіс", extractedHex);
        Assert.Contains("Звітність", extractedHex);
    }

    [Fact]
    public void ExtractPdfTextLitePreservesUtf8Cp1251AndToUnicodeCMapCyrillic()
    {
        // UTF-8 Ukrainian inside literal PDF stream
        var utf8Payload = Encoding.Latin1.GetBytes("BT (")
            .Concat(Encoding.UTF8.GetBytes("Київ налаштування мікрофона"))
            .Concat(Encoding.Latin1.GetBytes(") Tj ET"))
            .ToArray();
        var extractedUtf8 = KnowledgeIndex.ExtractPdfTextLite(BuildFlatePdf(utf8Payload));
        Assert.Contains("Київ налаштування мікрофона", extractedUtf8);

        // CP1251 Ukrainian bytes: "Звіт Україна" (ї = 0xBF, і = 0xB3)
        var cp1251Word = new byte[] { 0xC7, 0xE2, 0xB3, 0xF2, 0x20, 0xD3, 0xEA, 0xF0, 0xE0, 0xBF, 0xED, 0xE0 }; // "Звіт Україна"
        var cp1251Payload = Encoding.Latin1.GetBytes("BT (").Concat(cp1251Word).Concat(Encoding.Latin1.GetBytes(") Tj ET")).ToArray();
        var extractedCp1251 = KnowledgeIndex.ExtractPdfTextLite(BuildFlatePdf(cp1251Payload));
        Assert.Contains("Звіт", extractedCp1251);
        Assert.Contains("Україна", extractedCp1251);

        // ToUnicode CMap mapping 2-byte CIDs 0001..0004 -> "Тест"
        var cmap = "beginbfchar\n<0001> <0422>\n<0002> <0435>\n<0003> <0441>\n<0004> <0442>\nendbfchar";
        var content = "BT /F1 12 Tf <0001000200030004> Tj ET";
        var pdfCmap = Encoding.Latin1.GetBytes(
            $"%PDF-1.4\n1 0 obj << >>\nstream\n{cmap}\nendstream\nendobj\n2 0 obj << >>\nstream\n{content}\nendstream\nendobj\n");
        var extractedCmap = KnowledgeIndex.ExtractPdfTextLite(pdfCmap);
        Assert.Contains("Тест", extractedCmap);

        // Encrypted PDF must still return empty string
        var encrypted = Encoding.Latin1.GetBytes("%PDF-1.4\n/Encrypt 5 0 R\nstream\nBT (Secret) Tj ET\nendstream");
        Assert.Equal("", KnowledgeIndex.ExtractPdfTextLite(encrypted));
    }

    private static byte[] BuildFlatePdf(byte[] rawStream)
    {
        byte[] compressed;
        using (var ms = new MemoryStream())
        {
            using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                z.Write(rawStream);
            compressed = ms.ToArray();
        }
        var header = Encoding.Latin1.GetBytes("%PDF-1.4\n1 0 obj << /Filter /FlateDecode >>\nstream\n");
        var footer = Encoding.Latin1.GetBytes("\nendstream\nendobj\n");
        return header.Concat(compressed).Concat(footer).ToArray();
    }

    // ---- 2. SemanticEngine: FP16 Codec, SIMD Cosine, RRF, RankVectors & Tokenizer ---------------------------

    [Fact]
    public void Fp16CodecPacks384DimTo768BytesAndPreservesCosineAccuracy()
    {
        var rng = new Random(42);
        var a = new float[Fp16VectorCodec.DefaultDimensions];
        var b = new float[Fp16VectorCodec.DefaultDimensions];
        for (int i = 0; i < a.Length; i++)
        {
            a[i] = (float)(rng.NextDouble() * 2.0 - 1.0);
            b[i] = a[i] * 0.7f + (float)(rng.NextDouble() * 0.6 - 0.3);
        }
        Fp16VectorCodec.L2Normalize(a);
        Fp16VectorCodec.L2Normalize(b);

        var normA = MathF.Sqrt(SemanticMath.Dot(a, a));
        Assert.InRange(normA, 0.999f, 1.001f);

        var blob = Fp16VectorCodec.Pack(a);
        Assert.Equal(Fp16VectorCodec.DefaultBlobBytes, blob.Length); // exact 768 bytes

        var unpacked = Fp16VectorCodec.Unpack(blob);
        Assert.Equal(a.Length, unpacked.Length);
        for (int i = 0; i < a.Length; i++)
            Assert.True(MathF.Abs(a[i] - unpacked[i]) < 1e-3f, $"Mismatch at {i}: {a[i]} vs {unpacked[i]}");

        // Verify SIMD cosine matches scalar reference & FP16 zero-alloc path
        float expectedCos = 0f;
        for (int i = 0; i < a.Length; i++) expectedCos += a[i] * b[i];

        float simdCos = SemanticMath.CosineSimilarity(a, b);
        Assert.True(MathF.Abs(simdCos - expectedCos) < 1e-4f);

        var scratch = new float[a.Length];
        float fp16Cos = SemanticMath.CosineSimilarityFp16(b, blob, scratch);
        Assert.True(MathF.Abs(fp16Cos - expectedCos) < 2e-3f);
        Assert.Equal(1.0f, SemanticMath.CosineSimilarity(a, a), 3);
    }

    [Fact]
    public void ReciprocalRankFusionCombinesLexicalAndSemanticRankings()
    {
        var lexical = new[] { "doc-lex-only", "doc-both", "doc-third" };
        var semantic = new List<(string Key, float Similarity)>
        {
            ("doc-sem-only", 0.92f),
            ("doc-both", 0.88f),
            ("doc-below-cutoff", 0.10f),
        };

        var fused = ReciprocalRankFusion.Fuse(lexical, semantic, limit: 4, minSemanticSimilarity: 0.20f);
        Assert.Equal("doc-both", fused[0].Key); // Appears in both lists -> highest RRF score
        Assert.Equal(2, fused[0].LexicalRank);
        Assert.Equal(2, fused[0].SemanticRank);
        Assert.DoesNotContain(fused, x => x.Key == "doc-below-cutoff");
        Assert.Equal(4, fused.Count); // 4 unique surviving docs (doc-both, doc-lex-only, doc-sem-only, doc-third)
    }

    [Fact]
    public void RankVectorsAndCharTrigramHandleBilingualUkrainianInflections()
    {
        var provider = CharTrigramEmbeddingProvider.Instance;
        Assert.True(provider.IsReady);
        Assert.Equal(384, provider.Dimensions);

        var q = provider.EmbedQuery("налаштування мікрофону");
        var pGood = provider.EmbedPassage("інструкція налаштування мікрофона в системі");
        var pBad = provider.EmbedPassage("рецепт борщу з часником та сметаною");
        Assert.NotNull(q);
        Assert.NotNull(pGood);
        Assert.NotNull(pBad);

        var candidates = new (string Key, byte[]? Blob)[]
        {
            ("bad", Fp16VectorCodec.Pack(pBad!)),
            ("good", Fp16VectorCodec.Pack(pGood!)),
        };

        var ranked = SemanticEngine.RankVectors(q!, candidates, topK: 2, minSimilarity: 0.05f);
        Assert.NotEmpty(ranked);
        Assert.Equal("good", ranked[0].Key);
        Assert.True(SemanticMath.CosineSimilarity(q!, pGood!) > SemanticMath.CosineSimilarity(q!, pBad!));

        // Verify EN+UA TokenSimilarity used by 5 ms Target-Snap
        Assert.True(SemanticEngine.TokenSimilarity("Save", "Save File") >= 0.70);
        Assert.True(SemanticEngine.TokenSimilarity("Зберегти", "Зберегти файл") >= 0.70);
        Assert.True(SemanticEngine.TokenSimilarity("Settings", "Cancel") < 0.30);
    }

    [Fact]
    public void WordPieceTokenizerHandlesBothVocabTxtAndUnigramTokenizerJsonWithE5Prefixes()
    {
        // 1. Standard BERT WordPiece vocab.txt
        var vocabTxt = "[PAD]\n[UNK]\n[CLS]\n[SEP]\nquery\n:\npassage\nhello\nplay\n##ing\nпривіт\n";
        var wp = WordPieceTokenizer.ParseVocabTxt(vocabTxt);
        Assert.False(wp.IsUnigram);
        var wpQ = wp.EncodeQuery("hello playing привіт");
        Assert.Equal(wp.ClsTokenId, wpQ.InputIds[0]);
        Assert.Equal(wp.SepTokenId, wpQ.InputIds[^1]);
        Assert.Equal(wpQ.InputIds.Length, wpQ.AttentionMask.Length);
        Assert.Equal(wpQ.InputIds.Length, wpQ.TokenTypeIds.Length);
        Assert.Contains(4L, wpQ.InputIds); // "query" prefix auto-added
        Assert.Contains(8L, wpQ.InputIds); // "play"
        Assert.Contains(9L, wpQ.InputIds); // "##ing"
        Assert.Contains(10L, wpQ.InputIds); // "привіт"

        // 2. HuggingFace SentencePiece Unigram tokenizer.json (multilingual-e5-small XLM-RoBERTa format)
        var unigramJson = """
            {
              "model": {
                "type": "Unigram",
                "unk_id": 3,
                "vocab": [
                  ["<s>", 0.0],
                  ["<pad>", 0.0],
                  ["</s>", 0.0],
                  ["<unk>", 0.0],
                  ["\u2581query", -4.0],
                  [":", -2.0],
                  ["\u2581passage", -4.0],
                  ["\u2581Привіт", -3.0],
                  ["\u2581Джарвіс", -3.5],
                  ["\u2581При", -6.0],
                  ["віт", -6.0]
                ]
              }
            }
            """;
        var sp = WordPieceTokenizer.ParseTokenizerJson(unigramJson);
        Assert.True(sp.IsUnigram);
        Assert.Equal(0, sp.ClsTokenId);
        Assert.Equal(2, sp.SepTokenId);

        var qTok = sp.EncodeQuery("Привіт Джарвіс");
        // Viterbi DP must choose higher-score whole token "▁Привіт" (7) over "▁При"(9)+"віт"(10)
        Assert.Equal(new long[] { 0, 4, 5, 7, 8, 2 }, qTok.InputIds);
        Assert.All(qTok.AttentionMask, m => Assert.Equal(1L, m));

        var pTok = sp.EncodePassage("Привіт");
        Assert.Equal(new long[] { 0, 6, 5, 7, 2 }, pTok.InputIds);
    }

    // ---- 3. MemoryStore Archival + Semantic/Lexical Retrieval (no amnesia cliff) ----------------------------

    [Fact]
    public void MemoryStoreArchivesEvictedFactsAndTurnsAndRetrievesThemAfterReload()
    {
        var dir = Path.Combine(Path.GetTempPath(), "jarvis-mem-arc-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "memory.json");
        try
        {
            var store = MemoryStore.Load(path);
            store.Embedder = CharTrigramEmbeddingProvider.Instance;

            // Insert memorable early facts that will get pushed past the 40-fact hot window
            Assert.True(store.Remember("Owner's favorite Ukrainian restaurant is Пузата Хата in Kyiv"));
            Assert.True(store.Remember("Primary KiCad PCB design uses 4-layer stackup with 0.2mm vias"));
            for (int i = 0; i < MemoryStore.MaxFacts + 4; i++)
                Assert.True(store.Remember($"Routine preference number {i}"));

            // Hot working window stays strictly at 40 for instant Turn-1 injection
            Assert.Equal(MemoryStore.MaxFacts, store.FactCount);
            Assert.DoesNotContain(store.FactsForPrompt(), f => f.Contains("Пузата Хата"));
            Assert.True(store.ArchivedFactCount >= 6);

            // Record turns past MaxRecent (12) -> oldest turns move to searchable archive
            var t0 = DateTimeOffset.UtcNow.AddHours(-3);
            store.RecordTurn(new Done(1, "експортуй креслення корпусу в STEP", "FreeCAD", new[] { "exported" }, "Saved chassis.step", "done") { Title = "Chassis" }, t0);
            for (int i = 2; i <= MemoryStore.MaxRecent + 5; i++)
                store.RecordTurn(new Done(i, $"ordinary command {i}", "Notepad", new[] { $"step {i}" }, $"ok {i}", "done") { Title = "Notes" }, t0.AddMinutes(i));

            Assert.Equal(MemoryStore.MaxRecent, store.RecentCount);
            Assert.Equal(5, store.ArchivedTurnCount);
            Assert.Equal(MemoryStore.MaxRecent + 5, store.LastId);

            // Reload fresh instance from disk -> BOTH memory.json and memory-archive.json persist cleanly
            var reloaded = MemoryStore.Load(path);
            reloaded.Embedder = CharTrigramEmbeddingProvider.Instance;
            Assert.Equal(MemoryStore.MaxFacts, reloaded.FactCount);
            Assert.Equal(store.ArchivedFactCount, reloaded.ArchivedFactCount);
            Assert.Equal(MemoryStore.MaxRecent, reloaded.RecentCount);
            Assert.Equal(5, reloaded.ArchivedTurnCount);

            // Hybrid search retrieves evicted Ukrainian & technical facts and turns from archive!
            var qVec = CharTrigramEmbeddingProvider.Instance.EmbedQuery("Пузата Хата Kyiv restaurant");
            var hitsFact = reloaded.SearchRelevant("Пузата Хата Kyiv", qVec, topK: 5);
            Assert.Contains(hitsFact, h => h.FromArchive && h.Kind == "fact" && h.Text.Contains("Пузата Хата"));

            var hitsPcb = reloaded.SearchRelevant("KiCad 4-layer stackup", null, topK: 5);
            Assert.Contains(hitsPcb, h => h.FromArchive && h.Kind == "fact" && h.Text.Contains("KiCad"));

            var hitsTurn = reloaded.SearchRelevant("креслення корпусу STEP FreeCAD", null, topK: 5);
            Assert.Contains(hitsTurn, h => h.FromArchive && h.Kind == "turn" && h.Text.Contains("chassis.step"));

            // ForgetFact removes from archive too
            Assert.Equal(1, reloaded.ForgetFact("Пузата Хата"));
            Assert.DoesNotContain(reloaded.SearchRelevant("Пузата Хата", null, topK: 5), h => h.Text.Contains("Пузата Хата"));

            // ClearAll wipes both hot and archive
            reloaded.ClearAll();
            Assert.Equal(0, reloaded.FactCount);
            Assert.Equal(0, reloaded.ArchivedFactCount);
            Assert.Equal(0, reloaded.RecentCount);
            Assert.Equal(0, reloaded.ArchivedTurnCount);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    // ---- 4. Glimpse.Base64 Lazy Caching --------------------------------------------------------------------

    [Fact]
    public void GlimpseCachesBase64StringOncePerFrame()
    {
        var g = new Glimpse(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x01, 0x02 }, 100, 100, new RectD(0, 0, 100, 100), whole: false);
        var first = g.Base64;
        var second = g.Base64;
        Assert.True(ReferenceEquals(first, second));
        Assert.Equal("data:image/jpeg;base64," + first, g.Link);
    }
}
