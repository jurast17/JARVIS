using System.Text.Json;
using System.Text.Json.Serialization;
using JARVIS.Core;

namespace JARVIS.Core.Tests;

public class Wave2UxIntercomTests
{
    private static readonly int[] MaxBytesL = { 17, 32, 53, 78, 106, 134, 154, 192, 230, 271 };
    private static readonly int[] MaxBytesM = { 14, 26, 42, 62, 84, 106, 122, 152, 180, 213 };

    private static readonly int[][] ExpectedAlignmentCoords =
    {
        Array.Empty<int>(),
        new[] { 6, 18 },
        new[] { 6, 22 },
        new[] { 6, 26 },
        new[] { 6, 30 },
        new[] { 6, 34 },
        new[] { 6, 22, 38 },
        new[] { 6, 24, 42 },
        new[] { 6, 26, 46 },
        new[] { 6, 28, 50 },
    };

    // ---- QrCodeEncoder (ISO/IEC 18004 Byte Mode Versions 1..10, ECC L & M) -------------------------------------

    [Theory]
    [InlineData(QrEccLevel.L)]
    [InlineData(QrEccLevel.M)]
    public void QrCodeEncoder_Versions1Through10_MatchIsoGeometryAndFunctionPatterns(QrEccLevel ecc)
    {
        var maxBytes = ecc == QrEccLevel.L ? MaxBytesL : MaxBytesM;

        for (int version = 1; version <= 10; version++)
        {
            var payload = new string('A', maxBytes[version - 1]);
            var qr = QrCodeEncoder.Encode(payload, ecc);

            int expectedSize = 17 + 4 * version;
            Assert.Equal(expectedSize, qr.Size);
            Assert.Equal(expectedSize, qr.Modules.GetLength(0));
            Assert.Equal(expectedSize, qr.Modules.GetLength(1));

            // Out-of-bounds helper safety
            Assert.False(qr.Get(-1, 0));
            Assert.False(qr.Get(0, -1));
            Assert.False(qr.Get(qr.Size, 0));
            Assert.False(qr.Get(0, qr.Size));

            // 3 Finder patterns + 1-module white separator
            AssertFinderPattern(qr, 0, 0);
            AssertFinderPattern(qr, 0, qr.Size - 7);
            AssertFinderPattern(qr, qr.Size - 7, 0);

            // Timing patterns (row 6 and col 6 alternating dark/light)
            for (int i = 8; i < qr.Size - 8; i++)
            {
                bool expectedDark = (i & 1) == 0;
                Assert.Equal(expectedDark, qr.Get(6, i));
                Assert.Equal(expectedDark, qr.Get(i, 6));
            }

            // Alignment patterns (Versions 2..10)
            var coords = ExpectedAlignmentCoords[version - 1];
            for (int ai = 0; ai < coords.Length; ai++)
            {
                for (int aj = 0; aj < coords.Length; aj++)
                {
                    if ((ai == 0 && aj == 0)
                        || (ai == 0 && aj == coords.Length - 1)
                        || (ai == coords.Length - 1 && aj == 0))
                        continue;

                    int cr = coords[ai], cc = coords[aj];
                    for (int dr = -2; dr <= 2; dr++)
                    {
                        for (int dc = -2; dc <= 2; dc++)
                        {
                            bool expectedDark = Math.Max(Math.Abs(dr), Math.Abs(dc)) != 1;
                            Assert.Equal(expectedDark, qr.Get(cr + dr, cc + dc));
                        }
                    }
                }
            }

            // Fixed dark module
            Assert.True(qr.Get(qr.Size - 8, 8));

            // Format info Copy 1 & Copy 2 match bit-for-bit and pass BCH(15,5) + ECC check
            int fmt1 = ReadFormatCopy1(qr);
            int fmt2 = ReadFormatCopy2(qr);
            Assert.Equal(fmt1, fmt2);

            int unmasked = fmt1 ^ 0x5412;
            int expectedEccIndicator = ecc == QrEccLevel.L ? 0b01 : 0b00;
            Assert.Equal(expectedEccIndicator, (unmasked >> 13) & 0b11);
            Assert.Equal(0, Bch15Remainder(unmasked));

            // Version info (Versions 7..10): BL and TR blocks are exact transposes and valid BCH(18,6)
            if (version >= 7)
            {
                int vBl = 0, vTr = 0;
                for (int i = 0; i < 18; i++)
                {
                    int a = qr.Size - 11 + (i % 3);
                    int b = i / 3;
                    if (qr.Get(a, b)) vBl |= 1 << i;
                    if (qr.Get(b, a)) vTr |= 1 << i;
                }
                Assert.Equal(vBl, vTr);
                Assert.Equal(version, vBl >> 12);
                Assert.Equal(0, Bch18Remainder(vBl));
            }
        }
    }

    [Fact]
    public void QrCodeEncoder_PairingUrlsAndUnicode_AreDeterministicDistinctAndValidated()
    {
        const string lanUrl = "http://192.168.1.42:8787/?pair=482910";
        const string tsUrl = "https://stark-workstation.tail9a2f1.ts.net/?pair=482910";
        const string tsUrlAlt = "https://stark-workstation.tail9a2f1.ts.net/?pair=991024";

        var qr1 = QrCodeEncoder.Encode(lanUrl, QrEccLevel.M);
        var qr2 = QrCodeEncoder.Encode(lanUrl, QrEccLevel.M);
        Assert.Equal(qr1.Size, qr2.Size);
        Assert.True(MatricesEqual(qr1, qr2));

        var qrTs1 = QrCodeEncoder.Encode(tsUrl, QrEccLevel.M);
        var qrTs2 = QrCodeEncoder.Encode(tsUrlAlt, QrEccLevel.M);
        Assert.Equal(qrTs1.Size, qrTs2.Size);
        Assert.False(MatricesEqual(qrTs1, qrTs2));

        // ECC L uses smaller or equal version than ECC M for identical URL
        var qrL = QrCodeEncoder.Encode(tsUrl, QrEccLevel.L);
        Assert.True(qrL.Size <= qrTs1.Size);

        // Empty string and UTF-8 Ukrainian text encode cleanly
        var emptyQr = QrCodeEncoder.Encode("", QrEccLevel.M);
        Assert.Equal(21, emptyQr.Size);
        var ukQr = QrCodeEncoder.Encode("https://jarvis.ts.net/?msg=Привіт", QrEccLevel.M);
        Assert.True(ukQr.Size >= 25);

        // Overflow beyond Version 10 capacity throws ArgumentException
        Assert.Throws<ArgumentException>(() => QrCodeEncoder.Encode(new string('x', 214), QrEccLevel.M));
        Assert.Throws<ArgumentException>(() => QrCodeEncoder.Encode(new string('x', 272), QrEccLevel.L));
    }

    // ---- 0-LLM EN + Ukrainian Instant Voice Commands (Utterance + Router) --------------------------------------

    [Theory]
    // snip
    [InlineData("snip screen", "snip")]
    [InlineData("snip and ask", "snip")]
    [InlineData("Hey Jarvis, snip screen please!", "snip")]
    [InlineData("зроби сніп", "snip")]
    [InlineData("виріж екран", "snip")]
    [InlineData("виділи область", "snip")]
    [InlineData("Джарвіс, зроби сніп будь ласка", "snip")]
    // radial
    [InlineData("open radial", "radial")]
    [InlineData("command wheel", "radial")]
    [InlineData("радіальне меню", "radial")]
    [InlineData("колесо команд", "radial")]
    [InlineData("відкрий радіальне меню", "radial")]
    // translate_screen
    [InlineData("translate screen", "translate_screen")]
    [InlineData("translate this screen", "translate_screen")]
    [InlineData("переклади екран", "translate_screen")]
    [InlineData("переклади це", "translate_screen")]
    // subtitles
    [InlineData("toggle subtitles", "subtitles_toggle")]
    [InlineData("live subtitles", "subtitles_toggle")]
    [InlineData("субтитри", "subtitles_toggle")]
    [InlineData("turn on subtitles", "subtitles_on")]
    [InlineData("увімкни субтитри", "subtitles_on")]
    [InlineData("turn off subtitles", "subtitles_off")]
    [InlineData("вимкни субтитри", "subtitles_off")]
    // meeting
    [InlineData("start meeting", "meeting_start")]
    [InlineData("stop meeting", "meeting_stop")]
    [InlineData("export meeting", "meeting_export")]
    [InlineData("почни мітинг", "meeting_start")]
    [InlineData("зупини мітинг", "meeting_stop")]
    [InlineData("експорт мітингу", "meeting_export")]
    [InlineData("почни зустріч", "meeting_start")]
    [InlineData("зупини зустріч", "meeting_stop")]
    [InlineData("toggle meeting notes", "meeting_toggle")]
    // undo_jarvis
    [InlineData("undo jarvis", "undo_jarvis")]
    [InlineData("Hey Jarvis, undo jarvis please", "undo_jarvis")]
    [InlineData("revert last jarvis action", "undo_jarvis")]
    [InlineData("скасуй дію джарвіса", "undo_jarvis")]
    [InlineData("відкоти останню зміну", "undo_jarvis")]
    // browser
    [InlineData("show jarvis browser", "browser_show")]
    [InlineData("hide jarvis browser", "browser_hide")]
    [InlineData("покажи браузер джарвіса", "browser_show")]
    [InlineData("сховай браузер джарвіса", "browser_hide")]
    // workflow
    [InlineData("record workflow", "workflow_record")]
    [InlineData("watch me", "workflow_record")]
    [InlineData("запиши сценарій", "workflow_record")]
    [InlineData("запам'ятай мої дії", "workflow_record")]
    [InlineData("запам’ятай мої дії", "workflow_record")]
    [InlineData("stop recording workflow", "workflow_stop")]
    [InlineData("зупини запис сценарію", "workflow_stop")]
    public void UtteranceAndRouter_MatchAllV3V4InstantCommandsInEnglishAndUkrainian(string spoken, string expectedCmd)
    {
        Assert.Equal(expectedCmd, Utterance.SystemCommand(spoken));
        Assert.True(Router.IsAppFeatureCommand(expectedCmd));

        var router = new Router();
        var matched = router.Match(spoken, 0);
        var steps = Assert.IsType<Local.Steps>(matched);
        Assert.Single(steps.Items);
        Assert.Equal(new Step.SystemControl(expectedCmd), steps.Items[0]);
    }

    [Fact]
    public void UtteranceAndRouter_PreserveActiveAppUndoStopOpenAndSelectAll()
    {
        var router = new Router();

        // Active-app Ctrl+Z must remain distinct from undo_jarvis
        foreach (var activeUndo in new[] { "undo", "undo please", "undo, jarvis" })
        {
            Assert.Null(Utterance.SystemCommand(activeUndo));
            var res = Assert.IsType<Local.Steps>(router.Match(activeUndo, 0));
            Assert.Equal(new Step.Key(new[] { "ctrl", "z" }), res.Items[0]);
        }

        // Stop words remain Local.Stop
        Assert.IsType<Local.Stop>(router.Match("stop", 0));
        Assert.IsType<Local.Stop>(router.Match("скасуй", 0));

        // Regular app opening & Ukrainian select-all still work
        var openNotes = Assert.IsType<Local.Steps>(router.Match("open Notes", 0));
        Assert.Equal(new Step.Open("Notes"), openNotes.Items[0]);

        var selAll = Assert.IsType<Local.Steps>(router.Match("виділи все", 0));
        Assert.Equal(new Step.Key(new[] { "ctrl", "a" }), selAll.Items[0]);

        // Expanded sysinfo triggers
        Assert.Equal("sysinfo", Utterance.SystemCommand("cpu usage"));
        Assert.Equal("sysinfo", Utterance.SystemCommand("disk space"));
        Assert.Equal("sysinfo", Utterance.SystemCommand("завантаження процесора"));
        Assert.Equal("sysinfo", Utterance.SystemCommand("вільне місце на диску"));
        Assert.False(Router.IsAppFeatureCommand("sysinfo"));
    }

    // ---- Bilingual Localization EN + UA Coverage ---------------------------------------------------------------

    [Fact]
    public void Localization_CoversAllV3V4SurfacesInEnglishAndUkrainian()
    {
        var prevLang = Localization.Lang;
        try
        {
            Assert.True(Localization.Entries.Count >= 55);

            var expectedPrefixes = new[]
            {
                "radial.", "ask.", "tray.", "hud.", "sub.", "snip.",
                "remote.", "voice.", "brain.", "health.", "settings.",
            };
            foreach (var prefix in expectedPrefixes)
            {
                Assert.Contains(Localization.Entries.Keys, k => k.StartsWith(prefix, StringComparison.Ordinal));
            }

            foreach (var (key, pair) in Localization.Entries)
            {
                Assert.False(string.IsNullOrWhiteSpace(pair.En), $"Missing EN for '{key}'");
                Assert.False(string.IsNullOrWhiteSpace(pair.Uk), $"Missing UK for '{key}'");
                Assert.Equal(pair.En, Localization.T(key, "en"));
                Assert.Equal(pair.Uk, Localization.T(key, "uk"));
            }

            Localization.Lang = "en";
            Assert.False(Localization.IsUk);
            Assert.Equal("Snip & Ask", Localization.T("radial.snip"));
            Assert.Equal("English", Localization.Pick("English", "Українська"));

            Localization.Lang = "uk";
            Assert.True(Localization.IsUk);
            Assert.Equal("Сніп і запит", Localization.T("radial.snip"));
            Assert.Equal("Українська", Localization.Pick("English", "Українська"));

            // Unknown key falls back cleanly to key itself
            Assert.Equal("unknown.missing.key", Localization.T("unknown.missing.key"));
        }
        finally
        {
            Localization.Lang = prevLang;
        }
    }

    // ---- Settings JSON Round-Trip (Nullable SubtitleLeft/Top & Named NaN Literals) -----------------------------

    private sealed class Wave2SettingsSnapshot
    {
        [JsonPropertyName("widgetX")] public double WidgetX { get; set; } = double.NaN;
        [JsonPropertyName("widgetY")] public double WidgetY { get; set; } = double.NaN;
        [JsonPropertyName("subtitleLeft")] public double? SubtitleLeft { get; set; }
        [JsonPropertyName("subtitleTop")] public double? SubtitleTop { get; set; }
        [JsonPropertyName("subtitleClickThrough")] public bool SubtitleClickThrough { get; set; }
        [JsonPropertyName("tailscaleHttpsEnabled")] public bool TailscaleHttpsEnabled { get; set; }
        [JsonPropertyName("semanticSearchEnabled")] public bool SemanticSearchEnabled { get; set; } = true;
    }

    [Fact]
    public void SettingsJsonContract_NullableSubtitlePositionAndNamedNaN_RoundTripCleanly()
    {
        var opts = new JsonSerializerOptions
        {
            WriteIndented = true,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        };

        // Defaults (null subtitle coordinates + NaN widget coordinates) serialize without throwing
        var defaults = new Wave2SettingsSnapshot();
        var jsonDefault = JsonSerializer.Serialize(defaults, opts);
        Assert.Contains("\"subtitleLeft\": null", jsonDefault);
        Assert.Contains("\"subtitleTop\": null", jsonDefault);
        Assert.Contains("\"subtitleClickThrough\": false", jsonDefault);
        Assert.Contains("\"tailscaleHttpsEnabled\": false", jsonDefault);
        Assert.Contains("\"semanticSearchEnabled\": true", jsonDefault);

        var rtDefault = JsonSerializer.Deserialize<Wave2SettingsSnapshot>(jsonDefault, opts)!;
        Assert.Null(rtDefault.SubtitleLeft);
        Assert.Null(rtDefault.SubtitleTop);
        Assert.True(double.IsNaN(rtDefault.WidgetX));
        Assert.True(double.IsNaN(rtDefault.WidgetY));
        Assert.False(rtDefault.SubtitleClickThrough);
        Assert.False(rtDefault.TailscaleHttpsEnabled);
        Assert.True(rtDefault.SemanticSearchEnabled);

        // Negative multi-monitor coordinates round-trip with exact precision
        var custom = new Wave2SettingsSnapshot
        {
            WidgetX = -1280.5,
            WidgetY = -120.25,
            SubtitleLeft = -1640.75,
            SubtitleTop = 890.5,
            SubtitleClickThrough = true,
            TailscaleHttpsEnabled = true,
            SemanticSearchEnabled = false,
        };
        var jsonCustom = JsonSerializer.Serialize(custom, opts);
        var rtCustom = JsonSerializer.Deserialize<Wave2SettingsSnapshot>(jsonCustom, opts)!;
        Assert.Equal(-1280.5, rtCustom.WidgetX);
        Assert.Equal(-120.25, rtCustom.WidgetY);
        Assert.Equal(-1640.75, rtCustom.SubtitleLeft);
        Assert.Equal(890.5, rtCustom.SubtitleTop);
        Assert.True(rtCustom.SubtitleClickThrough);
        Assert.True(rtCustom.TailscaleHttpsEnabled);
        Assert.False(rtCustom.SemanticSearchEnabled);
    }

    // ---- Helpers -----------------------------------------------------------------------------------------------

    private static void AssertFinderPattern(QrMatrix qr, int top, int left)
    {
        for (int dr = -1; dr <= 7; dr++)
        {
            int r = top + dr;
            if (r < 0 || r >= qr.Size) continue;
            for (int dc = -1; dc <= 7; dc++)
            {
                int c = left + dc;
                if (c < 0 || c >= qr.Size) continue;
                bool inOuter = dr is >= 0 and <= 6 && dc is >= 0 and <= 6;
                bool expectedDark = inOuter && (
                    dr is 0 or 6 || dc is 0 or 6 || (dr is >= 2 and <= 4 && dc is >= 2 and <= 4));
                Assert.Equal(expectedDark, qr.Get(r, c));
            }
        }
    }

    private static int ReadFormatCopy1(QrMatrix qr)
    {
        int fmt = 0;
        for (int i = 0; i <= 5; i++) if (qr.Get(i, 8)) fmt |= 1 << i;
        if (qr.Get(7, 8)) fmt |= 1 << 6;
        if (qr.Get(8, 8)) fmt |= 1 << 7;
        if (qr.Get(8, 7)) fmt |= 1 << 8;
        for (int i = 9; i <= 14; i++) if (qr.Get(8, 14 - i)) fmt |= 1 << i;
        return fmt;
    }

    private static int ReadFormatCopy2(QrMatrix qr)
    {
        int fmt = 0;
        for (int i = 0; i <= 7; i++) if (qr.Get(8, qr.Size - 1 - i)) fmt |= 1 << i;
        for (int i = 8; i <= 14; i++) if (qr.Get(qr.Size - 15 + i, 8)) fmt |= 1 << i;
        return fmt;
    }

    private static int Bch15Remainder(int value)
    {
        int v = value;
        for (int bit = 14; bit >= 10; bit--)
            if (((v >> bit) & 1) != 0) v ^= 0x537 << (bit - 10);
        return v;
    }

    private static int Bch18Remainder(int value)
    {
        int v = value;
        for (int bit = 17; bit >= 12; bit--)
            if (((v >> bit) & 1) != 0) v ^= 0x1F25 << (bit - 12);
        return v;
    }

    private static bool MatricesEqual(QrMatrix a, QrMatrix b)
    {
        if (a.Size != b.Size) return false;
        for (int r = 0; r < a.Size; r++)
            for (int c = 0; c < a.Size; c++)
                if (a.Get(r, c) != b.Get(r, c)) return false;
        return true;
    }
}
