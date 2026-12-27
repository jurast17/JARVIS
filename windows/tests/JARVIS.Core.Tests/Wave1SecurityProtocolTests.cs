using System.Text.Json;
using JARVIS.Core;

namespace JARVIS.Core.Tests;

public class Wave1SecurityProtocolTests
{
    [Fact]
    public void SafetyValidateConnectorIdEnforcesStrictAllowlist()
    {
        Assert.True(Safety.ValidateConnectorId("gmail"));
        Assert.True(Safety.ValidateConnectorId("gcalendar"));
        Assert.True(Safety.ValidateConnectorId("after-effects"));
        Assert.True(Safety.ValidateConnectorId("tripo_3d"));
        Assert.True(Safety.ValidateConnectorId("A"));
        Assert.True(Safety.ValidateConnectorId(new string('a', 40)));

        Assert.False(Safety.ValidateConnectorId(null));
        Assert.False(Safety.ValidateConnectorId(""));
        Assert.False(Safety.ValidateConnectorId("   "));
        Assert.False(Safety.ValidateConnectorId(new string('a', 41)));
        Assert.False(Safety.ValidateConnectorId("gcal & calc"));
        Assert.False(Safety.ValidateConnectorId("gcal;whoami"));
        Assert.False(Safety.ValidateConnectorId("gcal|dir"));
        Assert.False(Safety.ValidateConnectorId("gcal\" -i"));
        Assert.False(Safety.ValidateConnectorId("../etc"));
        Assert.False(Safety.ValidateConnectorId("gcal\n"));
        Assert.False(Safety.ValidateConnectorId("gcal space"));
    }

    [Fact]
    public void SafetyJarvisRulesGateSensitiveActionsAndSettings()
    {
        // auth_connector: valid ID requires Confirm; invalid/injection/missing ID is Denied.
        var authValid = new Step.AppTool("jarvis", "action", "name=auth_connector connector=gcalendar");
        Assert.IsType<Verdict.Confirm>(Safety.Check(authValid, null, null, "explorer.exe"));

        var authInject = new Step.AppTool("jarvis", "action", "name=auth_connector connector=\"gcal & calc.exe\"");
        Assert.IsType<Verdict.Deny>(Safety.Check(authInject, null, null, "explorer.exe"));

        var authPipe = new Step.AppTool("jarvis", "action", "name=auth_connector connector=gcal;whoami");
        Assert.IsType<Verdict.Deny>(Safety.Check(authPipe, null, null, "explorer.exe"));

        var authMissing = new Step.AppTool("jarvis", "action", "name=auth_connector");
        Assert.IsType<Verdict.Deny>(Safety.Check(authMissing, null, null, "explorer.exe"));

        // undo_last via jarvis action requires Confirm (no longer bypasses undo revert guard).
        var undoAction = new Step.AppTool("jarvis", "action", "name=undo_last");
        Assert.IsType<Verdict.Confirm>(Safety.Check(undoAction, null, null, "explorer.exe"));

        // Safe action still allowed.
        var toggleMic = new Step.AppTool("jarvis", "action", "name=toggle_mic");
        Assert.IsType<Verdict.Allow>(Safety.Check(toggleMic, null, null, "explorer.exe"));

        // Enabling remote_web, timeline, or disabling asks requires Confirm.
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("jarvis", "set", "asks=false"), null, null, "explorer.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("jarvis", "set", "remote_web=true"), null, null, "explorer.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("jarvis", "set", "remote_web=1"), null, null, "explorer.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("jarvis", "set", "timeline=true"), null, null, "explorer.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("jarvis", "set", "timeline=on"), null, null, "explorer.exe"));

        // Disabling remote_web/timeline or benign appearance settings stay Allow.
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("jarvis", "set", "remote_web=false"), null, null, "explorer.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("jarvis", "set", "timeline=false"), null, null, "explorer.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("jarvis", "set", "hud_theme=gold"), null, null, "explorer.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("jarvis", "status", ""), null, null, "explorer.exe"));
    }

    [Fact]
    public void UndoJournalDoesNotMarkRevertedWhenZeroRestoredAndSkipped()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"jarvis-undo-guard-{Guid.NewGuid():N}");
        var workDir = Path.Combine(tempRoot, "work");
        var journalDir = Path.Combine(tempRoot, "journal");
        Directory.CreateDirectory(workDir);
        try
        {
            var journal = new UndoJournal(journalDir);
            var orig = Path.Combine(workDir, "note.txt");
            var moved = Path.Combine(workDir, "moved_note.txt");
            File.WriteAllText(orig, "ORIGINAL");
            File.Move(orig, moved);
            journal.RecordMoveBatch("files", "Move note.txt", new[] { (orig, moved) });

            // Place a conflicting file at original destination so revert skips it (restored == 0, skipped == 1).
            File.WriteAllText(orig, "BLOCKER");

            var (firstOk, firstSummary) = journal.Revert();
            Assert.False(firstOk);
            Assert.Contains("0 restored", firstSummary);
            Assert.False(journal.Snapshot()[0].Reverted);
            Assert.True(File.Exists(moved));

            // Remove blocker and retry: now revert must succeed and mark Reverted = true.
            File.Delete(orig);
            var (retryOk, _) = journal.Revert();
            Assert.True(retryOk);
            Assert.True(journal.Snapshot()[0].Reverted);
            Assert.Equal("ORIGINAL", File.ReadAllText(orig));
            Assert.False(File.Exists(moved));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task UndoJournalConcurrentRevertPreventsCollisionOnSameEntry()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"jarvis-undo-race-{Guid.NewGuid():N}");
        var workDir = Path.Combine(tempRoot, "work");
        var subDir = Path.Combine(workDir, "Batch");
        var journalDir = Path.Combine(tempRoot, "journal");
        Directory.CreateDirectory(subDir);
        try
        {
            var journal = new UndoJournal(journalDir);
            var moves = new List<(string OldPath, string NewPath)>();
            for (int i = 0; i < 12; i++)
            {
                var src = Path.Combine(workDir, $"f{i}.txt");
                var dst = Path.Combine(subDir, $"f{i}.txt");
                File.WriteAllText(src, $"CONTENT_{i}");
                File.Move(src, dst);
                moves.Add((src, dst));
            }
            journal.RecordMoveBatch("files", "Batch move", moves);

            using var barrier = new Barrier(4);
            var tasks = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
            {
                barrier.SignalAndWait();
                return journal.Revert();
            })).ToArray();
            var results = await Task.WhenAll(tasks);

            Assert.Equal(1, results.Count(r => r.Ok));
            Assert.Equal(3, results.Count(r => !r.Ok));
            Assert.True(journal.Snapshot()[0].Reverted);
            for (int i = 0; i < 12; i++)
            {
                var src = Path.Combine(workDir, $"f{i}.txt");
                Assert.True(File.Exists(src));
                Assert.Equal($"CONTENT_{i}", File.ReadAllText(src));
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void AutonomousBrowserProtocolBuildsViewportAndShadowIframeScripts()
    {
        var extractDefault = AutonomousBrowserProtocol.BuildDomExtractScript();
        Assert.Contains("Math.min(candidates.length, 80)", extractDefault);
        Assert.Contains("getBoundingClientRect", extractDefault);
        Assert.Contains("window.innerHeight", extractDefault);
        Assert.Contains("window.innerWidth", extractDefault);
        Assert.Contains("inViewport", extractDefault);
        Assert.Contains("shadowRoot", extractDefault);
        Assert.Contains("contentDocument", extractDefault);
        Assert.Contains("data-jarvis-id", extractDefault);
        Assert.Contains("JSON.stringify", extractDefault);

        var clickJs = AutonomousBrowserProtocol.BuildClickScript(9);
        Assert.Contains("shadowRoot", clickJs);
        Assert.Contains("contentDocument", clickJs);
        Assert.Contains("findEl(9)", clickJs);

        var typeJs = AutonomousBrowserProtocol.BuildTypeScript(4, "привіт", submit: false);
        Assert.Contains("shadowRoot", typeJs);
        Assert.Contains("contentDocument", typeJs);
        Assert.Contains("findEl(4)", typeJs);

        var selectJs = AutonomousBrowserProtocol.BuildSelectScript(6, "EUR");
        Assert.Contains("shadowRoot", selectJs);
        Assert.Contains("contentDocument", selectJs);
        Assert.Contains("findEl(6)", selectJs);
    }

    [Fact]
    public void RemoteCompanionProtocolBuildsBilingualPwaPairingAndManifest()
    {
        var enHtml = RemoteCompanionProtocol.BuildMobileHtml("en");
        Assert.Contains("<html lang=\"en\">", enHtml);
        Assert.Contains("let lang='en'", enHtml);
        Assert.Contains("/manifest.json", enHtml);
        Assert.Contains("/icon.svg", enHtml);
        Assert.Contains("params.get('pair')", enHtml);
        Assert.Contains("history.replaceState({}, '', '/')", enHtml);
        Assert.Contains("/api/pair", enHtml);
        Assert.Contains("/api/upload", enHtml);
        Assert.Contains("/api/quick", enHtml);
        Assert.Contains("/api/ws-ticket", enHtml);
        Assert.Contains("/ws/intercom", enHtml);
        Assert.Contains("window.isSecureContext", enHtml);
        Assert.Contains("URL.revokeObjectURL", enHtml);
        Assert.Contains("vol_down", enHtml);
        Assert.Contains("vol_up", enHtml);
        Assert.Contains("vol_mute", enHtml);
        Assert.Contains("media_toggle", enHtml);
        Assert.Contains("undo_last", enHtml);
        Assert.Contains("subtitles_toggle", enHtml);
        Assert.Contains("meeting_toggle", enHtml);
        Assert.DoesNotContain("setInterval(", enHtml);

        var ukHtml = RemoteCompanionProtocol.BuildMobileHtml("uk");
        Assert.Contains("<html lang=\"uk\">", ukHtml);
        Assert.Contains("let lang='uk'", ukHtml);
        Assert.Contains("ШВИДКЕ КЕРУВАННЯ", ukHtml);
        Assert.Contains("Фото / Файл на ПК", ukHtml);

        var manifestJson = RemoteCompanionProtocol.BuildManifestJson();
        using var doc = JsonDocument.Parse(manifestJson);
        var root = doc.RootElement;
        Assert.Equal("standalone", root.GetProperty("display").GetString());
        Assert.Equal("/", root.GetProperty("start_url").GetString());
        Assert.Equal("/icon.svg", root.GetProperty("icons")[0].GetProperty("src").GetString());

        var svg = RemoteCompanionProtocol.BuildIconSvg().Trim();
        Assert.StartsWith("<svg", svg);
        Assert.EndsWith("</svg>", svg);
        Assert.Contains("http://www.w3.org/2000/svg", svg);
    }
}
