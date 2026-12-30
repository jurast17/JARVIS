using JARVIS.Core;
using Xunit;

namespace JARVIS.Core.Tests;

public sealed class Phase42SpatialAndAcousticTests
{
    private const int Sr = 16_000;

    private static float[] MakeSilence(int ms) => new float[Sr * ms / 1000];

    private static float[] MakeHighFreqImpulse(int ms, float amp)
    {
        var buf = new float[Sr * ms / 1000];
        for (int i = 0; i < buf.Length; i++)
        {
            var env = MathF.Exp(-i / MathF.Max(1f, buf.Length * 0.14f));
            buf[i] = (i % 2 == 0 ? 1f : -1f) * amp * env;
        }
        return buf;
    }

    private static float[] MakeLowFreqTone(int ms, float freqHz, float amp)
    {
        var buf = new float[Sr * ms / 1000];
        for (int i = 0; i < buf.Length; i++)
            buf[i] = MathF.Sin(2f * MathF.PI * freqHz * i / Sr) * amp;
        return buf;
    }

    private static AcousticTriggerKind Feed(AcousticTriggerDetector det, float[] audio, ref long nowMs)
    {
        const int chunkMs = 20;
        var chunkSamples = Sr * chunkMs / 1000;
        var hit = AcousticTriggerKind.None;
        for (int i = 0; i < audio.Length; i += chunkSamples)
        {
            var len = Math.Min(chunkSamples, audio.Length - i);
            nowMs += (long)Math.Round(len * 1000.0 / Sr);
            var res = det.Process(audio.AsSpan(i, len), Sr, nowMs);
            if (res != AcousticTriggerKind.None) hit = res;
        }
        return hit;
    }

    [Fact]
    public void AcousticDetector_DetectsDoubleClap()
    {
        var det = new AcousticTriggerDetector();
        long t = 0;

        Assert.Equal(AcousticTriggerKind.None, Feed(det, MakeSilence(100), ref t));
        Assert.Equal(AcousticTriggerKind.None, Feed(det, MakeHighFreqImpulse(25, 0.78f), ref t));
        Assert.Equal(AcousticTriggerKind.None, Feed(det, MakeSilence(235), ref t));
        var clap = Feed(det, MakeHighFreqImpulse(25, 0.78f), ref t);
        if (clap == AcousticTriggerKind.None) clap = Feed(det, MakeSilence(40), ref t);
        Assert.Equal(AcousticTriggerKind.DoubleClap, clap);
    }

    [Fact]
    public void AcousticDetector_RejectsModerateKeyboardLikeDoubleTaps()
    {
        var det = new AcousticTriggerDetector();
        long t = 0;

        Assert.Equal(AcousticTriggerKind.None, Feed(det, MakeSilence(100), ref t));
        Assert.Equal(AcousticTriggerKind.None, Feed(det, MakeHighFreqImpulse(25, 0.25f), ref t));
        Assert.Equal(AcousticTriggerKind.None, Feed(det, MakeSilence(235), ref t));
        Assert.Equal(AcousticTriggerKind.None, Feed(det, MakeHighFreqImpulse(25, 0.25f), ref t));
        Assert.Equal(AcousticTriggerKind.None, Feed(det, MakeSilence(40), ref t));
    }

    [Fact]
    public void AcousticDetector_DetectsSingleFingerSnapAfterSettle()
    {
        var det = new AcousticTriggerDetector();
        long t = 0;

        Assert.Equal(AcousticTriggerKind.None, Feed(det, MakeSilence(80), ref t));
        Assert.Equal(AcousticTriggerKind.None, Feed(det, MakeHighFreqImpulse(20, 0.72f), ref t));
        Assert.Equal(AcousticTriggerKind.None, Feed(det, MakeSilence(120), ref t));
        var snap = Feed(det, MakeSilence(560), ref t);
        Assert.Equal(AcousticTriggerKind.FingerSnap, snap);
    }

    [Fact]
    public void AcousticDetector_RejectsSustainedLowFrequencySpeech()
    {
        var det = new AcousticTriggerDetector();
        long t = 0;

        Assert.Equal(AcousticTriggerKind.None, Feed(det, MakeSilence(80), ref t));
        Assert.Equal(AcousticTriggerKind.None, Feed(det, MakeLowFreqTone(180, 220f, 0.45f), ref t));
        Assert.Equal(AcousticTriggerKind.None, Feed(det, MakeSilence(650), ref t));
    }

    [Fact]
    public void AcousticDetector_EnforcesRefractoryCooldown()
    {
        var det = new AcousticTriggerDetector();
        long t = 0;

        Feed(det, MakeSilence(80), ref t);
        Feed(det, MakeHighFreqImpulse(25, 0.78f), ref t);
        Feed(det, MakeSilence(220), ref t);
        var firstClap = Feed(det, MakeHighFreqImpulse(25, 0.78f), ref t);
        if (firstClap == AcousticTriggerKind.None) firstClap = Feed(det, MakeSilence(40), ref t);
        Assert.Equal(AcousticTriggerKind.DoubleClap, firstClap);

        // Repeat within 1800 ms cooldown -> must be ignored.
        Feed(det, MakeSilence(400), ref t);
        Assert.Equal(AcousticTriggerKind.None, Feed(det, MakeHighFreqImpulse(25, 0.78f), ref t));
        Assert.Equal(AcousticTriggerKind.None, Feed(det, MakeSilence(220), ref t));
        Assert.Equal(AcousticTriggerKind.None, Feed(det, MakeHighFreqImpulse(25, 0.78f), ref t));
        Assert.Equal(AcousticTriggerKind.None, Feed(det, MakeSilence(40), ref t));
    }

    [Fact]
    public void SpatialWorkspaceProtocol_BuildsBilingualHtmlWithMediaPipeAndNoSetInterval()
    {
        var enHtml = SpatialWorkspaceProtocol.BuildSpatialHtml("en", "stark", true, true, "{}", "{\"nodes\":[],\"edges\":[]}", "[]");
        Assert.Contains("HandLandmarker", enHtml);
        Assert.Contains("FaceLandmarker", enHtml);
        Assert.Contains("trashVortex", enHtml);
        Assert.Contains("os_scroll", enHtml);
        Assert.Contains("os_zoom", enHtml);
        Assert.Contains("os_swipe", enHtml);
        Assert.Contains("os_volume", enHtml);
        Assert.Contains("airDial", enHtml);
        Assert.Contains("extractPoseVector", enHtml);
        Assert.Contains("setCameraActive", enHtml);
        Assert.Contains("setVolumeFeedback", enHtml);
        Assert.Contains("setActiveApp", enHtml);
        Assert.Contains("thumbs_down", enHtml);
        Assert.Contains("ok_sign", enHtml);
        Assert.Contains("rock_on", enHtml);
        Assert.Contains("shaka_call", enHtml);
        Assert.Contains("gesture_macro", enHtml);
        Assert.Contains("custom_gesture_macro", enHtml);
        Assert.Contains("expand_node", enHtml);
        Assert.Contains("attention_state", enHtml);
        Assert.Contains("btnMusicMode", enHtml);
        Assert.Contains("synthesizeKarplusStrong", enHtml);
        Assert.Contains("Heavy Metal", enHtml);
        Assert.Contains("Air-Dial", enHtml);
        Assert.DoesNotContain("BMW", enHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("i7", enHtml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Mouse & Touch Mode", enHtml);
        Assert.DoesNotContain("setInterval(", enHtml);

        var ukHtml = SpatialWorkspaceProtocol.BuildSpatialHtml("uk", "gold", false, false, "{}", "{\"nodes\":[],\"edges\":[]}", "[]");
        Assert.Contains("<html lang=\"uk\">", ukHtml);
        Assert.Contains("КИНУТИ ДЛЯ ВИДАЛЕННЯ", ukHtml);
        Assert.Contains("#FFD166", ukHtml);
        Assert.DoesNotContain("BMW", ukHtml, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RemoteCompanionProtocol_IncludesAudioUnlockAndLiveScreenMirror()
    {
        var html = RemoteCompanionProtocol.BuildMobileHtml("en");
        Assert.Contains("icPlayer", html);
        Assert.Contains("unlockPhoneAudio", html);
        Assert.Contains("liveScreenBtn", html);
        Assert.DoesNotContain("setInterval(", html);
    }

    [Fact]
    public void SpatialWorkspaceProtocol_ParsesJsonChartsAndFallsBackToBullets()
    {
        const string jsonReply = """
            ```json
            {"nodes":[
              {"title":"Power Core","body":"Arc output stable","accent":"cyan","chart":{"type":"bar","unit":"%","points":[{"label":"A","value":90},{"label":"B","value":75}]}},
              {"title":"Thermal","body":"Nominal range","accent":"emerald","chart":{"type":"radial","unit":"%","points":[{"label":"T","value":62},{"label":"Max","value":100}]}}
            ]}
            ```
            """;
        var (nodes, edges) = SpatialWorkspaceProtocol.ParseExpansionResponse(jsonReply, "root", 10, 20);
        Assert.Equal(2, nodes.Count);
        Assert.Equal(2, edges.Count);
        Assert.All(edges, e => Assert.Equal("root", e.From));
        Assert.NotNull(nodes[0].Chart);
        Assert.Equal("bar", nodes[0].Chart!.Type);
        Assert.Equal(2, nodes[0].Chart!.Points.Count);
        Assert.Equal("radial", nodes[1].Chart!.Type);

        const string bulletReply = """
            - Concept One: First idea
            - Concept Two: Second idea
            - Concept Three: Third idea
            """;
        var (bNodes, bEdges) = SpatialWorkspaceProtocol.ParseExpansionResponse(bulletReply, "p1", 0, 0);
        Assert.Equal(3, bNodes.Count);
        Assert.Equal(3, bEdges.Count);
        Assert.Equal("Concept One", bNodes[0].Title);
    }

    [Fact]
    public void SpatialWorkspaceProtocol_DefaultBindingsCoverAllEightPostures()
    {
        var b = SpatialWorkspaceProtocol.DefaultGestureBindings();
        Assert.Equal(8, b.Count);
        foreach (var g in SpatialWorkspaceProtocol.SupportedGestures)
            Assert.True(b.ContainsKey(g));
    }

    [Fact]
    public void AcousticActions_SupportsCustomKeysAndSayAndBlocksDangerousCombos()
    {
        Assert.Equal("vol_up", AcousticActions.Normalize("VOL_UP"));
        Assert.Equal("vol_mute", AcousticActions.Normalize("vol_mute"));
        Assert.Equal("media_next", AcousticActions.Normalize("media_next"));
        Assert.Equal("toggle_live", AcousticActions.Normalize("toggle_live"));
        Assert.Equal("keys:ctrl+shift+t", AcousticActions.Normalize("keys:Ctrl + Shift + T"));
        Assert.Equal("say:summarize this page", AcousticActions.Normalize("say:  summarize this page  "));

        // Dangerous OS combos must be rejected back to fallback.
        Assert.Equal(AcousticActions.Off, AcousticActions.Normalize("keys:win+r", AcousticActions.Off));
        Assert.Equal(AcousticActions.Off, AcousticActions.Normalize("keys:ctrl+alt+delete", AcousticActions.Off));
        Assert.False(AcousticActions.TryParseKeyCombo("keys:win+x", out _));
        Assert.True(AcousticActions.TryParseKeyCombo("keys:ctrl+z", out var keys));
        Assert.Equal(new[] { "ctrl", "z" }, keys);
    }

    [Fact]
    public void CustomGestureRules_SerializeAndPreferAppSpecificOverWildcard()
    {
        var vec = Enumerable.Range(0, SpatialWorkspaceProtocol.PoseVectorLength).Select(i => i * 0.1).ToArray();
        var rules = new List<CustomGestureRule>
        {
            new("r-global", "Global Fist", "snip", "*", SpatialWorkspaceProtocol.GestureFist, null),
            new("r-ps", "Photoshop Undo", "keys:ctrl+z", "Photoshop.exe", SpatialWorkspaceProtocol.GestureFist, null),
            new("r-pose", "My Pose", "say:status report", "chrome.exe", null, vec),
        };

        var json = SpatialWorkspaceProtocol.SerializeCustomGestures(rules);
        var loaded = SpatialWorkspaceProtocol.DeserializeCustomGestures(json);
        Assert.Equal(3, loaded.Count);

        // App-specific rule beats wildcard.
        Assert.Equal("keys:ctrl+z", SpatialWorkspaceProtocol.ResolveCustomGestureAction(loaded, "fist", null, "C:\\Apps\\Photoshop.exe"));
        Assert.Equal("snip", SpatialWorkspaceProtocol.ResolveCustomGestureAction(loaded, "fist", null, "notepad.exe"));
        Assert.Equal("say:status report", SpatialWorkspaceProtocol.ResolveCustomGestureAction(loaded, null, "r-pose", "chrome.exe"));
        Assert.Null(SpatialWorkspaceProtocol.ResolveCustomGestureAction(loaded, null, "r-pose", "notepad.exe"));
    }

    [Fact]
    public void DesktopAndIntentToolSelector_ExposeSpatialHotkeyAndTriggers()
    {
        var order = Desktop.SpatialComboOrder("ctrl+alt+h").ToList();
        Assert.Equal("ctrl+alt+h", order[0].Id);
        Assert.Equal(4, order.Count);

        var enCard = IntentToolSelector.SelectToolCards("open spatial lab mind map with hand gestures", "explorer.exe", "Desktop");
        Assert.Contains("toggle_spatial", enCard);
        Assert.Contains("spatial_spawn", enCard);

        var ukCard = IntentToolSelector.SelectToolCards("відкрий просторовий інтерфейс і жести", "explorer.exe", "Desktop");
        Assert.Contains("toggle_spatial", ukCard);
    }

    [Fact]
    public void SystemTelemetryRules_AdapterAwarePickerIgnoresCgnatAndVirtualAdapters()
    {
        var realWorld = new[]
        {
            ("VMware Network Adapter VMnet8", "VMware Virtual Ethernet Adapter", "192.168.93.1"),
            ("VMware Network Adapter VMnet1", "VMware Virtual Ethernet Adapter", "192.168.210.1"),
            ("Radmin VPN", "Famatech Radmin VPN Ethernet Adapter", "26.90.248.199"),
            ("Ethernet", "Realtek PCIe GbE Family Controller", "100.64.10.90"),
            ("Tailscale", "Tailscale Tunnel", "100.66.152.103"),
        };
        var (ts1, lan1) = SystemTelemetryRules.SelectPreferredRemoteAddresses(realWorld);
        Assert.Equal("100.66.152.103", ts1);
        Assert.NotEqual("192.168.210.1", lan1);
        Assert.NotEqual("192.168.93.1", lan1);
        Assert.Equal("100.64.10.90", lan1); // fallback only when no non-virtual RFC1918 exists

        var withWifi = realWorld.Append(("Wi-Fi", "Intel Wi-Fi 6", "192.168.1.42")).ToArray();
        var (ts2, lan2) = SystemTelemetryRules.SelectPreferredRemoteAddresses(withWifi);
        Assert.Equal("100.66.152.103", ts2);
        Assert.Equal("192.168.1.42", lan2);
    }
}
