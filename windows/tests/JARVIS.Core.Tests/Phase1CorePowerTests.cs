using JARVIS.Core;

namespace JARVIS.Core.Tests;

public class Phase1CorePowerTests
{
    [Fact]
    public void MissionPlanParserExtractsNumberedSteps()
    {
        var commas = MissionPlanParser.ParsePlanNote("plan: 1 Open CapCut, 2 import clip, 3 export 9:16 video");
        Assert.Equal(3, commas.Count);
        Assert.Equal("Open CapCut", commas[0]);
        Assert.Equal("import clip", commas[1]);
        Assert.Equal("export 9:16 video", commas[2]);

        var semicolons = MissionPlanParser.ParsePlanNote("Steps: 1) Check git status; 2) Read logs; 3) Summarize");
        Assert.Equal(3, semicolons.Count);
        Assert.Equal("Check git status", semicolons[0]);
        Assert.Equal("Summarize", semicolons[2]);

        var newlines = MissionPlanParser.ParsePlanNote("checklist:\n1. Gather files\n2. Zip archive\n3. Verify size");
        Assert.Equal(3, newlines.Count);
        Assert.Equal("Gather files", newlines[0]);

        Assert.Empty(MissionPlanParser.ParsePlanNote("just a normal note without steps"));
        Assert.Empty(MissionPlanParser.ParsePlanNote("plan: 1 only one step"));
    }

    [Fact]
    public void MissionTrackerManagesParallelLanesAndChecklist()
    {
        var tracker = new MissionTracker();
        Assert.Equal(0, tracker.ActiveCount);

        tracker.Start(1, "Draw horse in Paint", MissionLane.Foreground);
        tracker.Start(2, "Check weather in Kyiv", MissionLane.Background);
        tracker.Start(3, "Search Documents for contract", MissionLane.Background);

        Assert.Equal(3, tracker.ActiveCount);
        Assert.Equal(2, tracker.ActiveBackgroundCount);

        tracker.SetPlan(1, new[] { "Open Paint", "Sketch body", "Add shading" });
        var fg = tracker.SnapshotActive().Single(m => m.Id == 1);
        Assert.Equal(MissionStepState.Active, fg.Checklist[0].State);
        Assert.Equal(MissionStepState.Pending, fg.Checklist[1].State);

        tracker.AdvanceChecklist(1);
        fg = tracker.SnapshotActive().Single(m => m.Id == 1);
        Assert.Equal(MissionStepState.Done, fg.Checklist[0].State);
        Assert.Equal(MissionStepState.Active, fg.Checklist[1].State);

        tracker.SetState(2, MissionState.Paused, "Paused");
        Assert.Equal(MissionState.Paused, tracker.SnapshotActive().Single(m => m.Id == 2).State);

        tracker.SetState(2, MissionState.Completed, "Sunny, 18C");
        Assert.Equal(1, tracker.ActiveBackgroundCount);
        Assert.Single(tracker.SnapshotRecent());
        Assert.Equal(MissionState.Completed, tracker.SnapshotRecent()[0].State);

        tracker.SetState(1, MissionState.Failed, "Closed unexpectedly");
        Assert.Equal(MissionStepState.Failed, tracker.SnapshotRecent().Single(m => m.Id == 1).Checklist[1].State);
    }

    [Fact]
    public void BackgroundTaskClassifierRoutesCorrectly()
    {
        Assert.True(BackgroundTaskClassifier.IsExplicitBackground("check weather in the background"));
        Assert.True(BackgroundTaskClassifier.IsExplicitBackground("пошукай це у фоні"));
        Assert.False(BackgroundTaskClassifier.IsExplicitBackground("open chrome"));

        Assert.True(BackgroundTaskClassifier.CanRunInBackground("check my unread gmail emails"));
        Assert.True(BackgroundTaskClassifier.CanRunInBackground("search my documents for invoice"));
        Assert.True(BackgroundTaskClassifier.CanRunInBackground("compress video to 9:16"));
        Assert.True(BackgroundTaskClassifier.CanRunInBackground("check git status"));
        Assert.True(BackgroundTaskClassifier.CanRunInBackground("знайди дублікати в завантаженнях"));

        Assert.False(BackgroundTaskClassifier.CanRunInBackground("draw a cat in paint"));
        Assert.False(BackgroundTaskClassifier.CanRunInBackground("click the submit button"));
        Assert.False(BackgroundTaskClassifier.CanRunInBackground("highlight that paragraph on screen"));
        Assert.False(BackgroundTaskClassifier.CanRunInBackground("намалюй коло на екрані"));
    }

    [Fact]
    public void UndoJournalRevertsSwapCyclesOrganizeAndWrites()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"jarvis-undo-test-{Guid.NewGuid():N}");
        var workDir = Path.Combine(tempRoot, "work");
        var journalDir = Path.Combine(tempRoot, "journal");
        Directory.CreateDirectory(workDir);
        try
        {
            var journal = new UndoJournal(journalDir);

            // 1. Move batch with A <-> B swap cycle
            var a = Path.Combine(workDir, "a.txt");
            var b = Path.Combine(workDir, "b.txt");
            File.WriteAllText(a, "ALPHA");
            File.WriteAllText(b, "BETA");
            var tmp = Path.Combine(workDir, "tmp.txt");
            File.Move(a, tmp);
            File.Move(b, a);
            File.Move(tmp, b);
            journal.RecordMoveBatch("files", "Swap A and B", new[] { (a, b), (b, a) });

            var (swapOk, _) = journal.Revert();
            Assert.True(swapOk);
            Assert.Equal("ALPHA", File.ReadAllText(a));
            Assert.Equal("BETA", File.ReadAllText(b));

            // 2. Organize move + empty category folder cleanup
            var img = Path.Combine(workDir, "photo.png");
            var catDir = Path.Combine(workDir, "Images");
            Directory.CreateDirectory(catDir);
            var imgMoved = Path.Combine(catDir, "photo.png");
            File.WriteAllText(img, "PNGDATA");
            File.Move(img, imgMoved);
            journal.RecordMoveBatch("files", "Organize work", new[] { (img, imgMoved) });

            var (orgOk, _) = journal.Revert();
            Assert.True(orgOk);
            Assert.True(File.Exists(img));
            Assert.False(File.Exists(imgMoved));
            if (!FileAutomation.IsProtectedDirectory(catDir))
                Assert.False(Directory.Exists(catDir));
            else
                Assert.Empty(Directory.EnumerateFileSystemEntries(catDir));

            // 3. Overwrite snapshot restore
            var doc = Path.Combine(workDir, "report.docx");
            File.WriteAllText(doc, "ORIGINAL");
            journal.SnapshotBeforeWrite("office", "Overwrite report", doc);
            File.WriteAllText(doc, "NEW_CONTENT");
            var (owOk, _) = journal.Revert();
            Assert.True(owOk);
            Assert.Equal("ORIGINAL", File.ReadAllText(doc));

            // 4. Create snapshot deletes newly created file on revert
            var created = Path.Combine(workDir, "new.xlsx");
            journal.SnapshotBeforeWrite("office", "Create new.xlsx", created);
            File.WriteAllText(created, "CREATED");
            var (crOk, _) = journal.Revert();
            Assert.True(crOk);
            Assert.False(File.Exists(created));

            // 5. Clear removes journal entries & blobs
            journal.Clear();
            Assert.Empty(journal.Snapshot());
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void AutonomousBrowserProtocolBuildsSafeScriptsAndParsesSnapshots()
    {
        var extract = AutonomousBrowserProtocol.BuildDomExtractScript(40, 1200);
        Assert.Contains("data-jarvis-id", extract);
        Assert.Contains("JSON.stringify", extract);

        var typeJs = AutonomousBrowserProtocol.BuildTypeScript(3, "quote \"test\"\nline2", submit: true);
        Assert.Contains("\"quote \\u0022test\\u0022\\nline2\"", typeJs);
        Assert.Contains("requestSubmit", typeJs);

        var selectJs = AutonomousBrowserProtocol.BuildSelectScript(5, "USD");
        Assert.Contains("\"USD\"", selectJs);

        // Simulate WebView2 double-JSON-encoded output
        const string inner = """{"url":"https://example.com","title":"Example","elements":[{"index":1,"tag":"input","role":"searchbox","text":"","type":"search","placeholder":"Search","href":""},{"index":2,"tag":"button","role":"","text":"Go","type":"submit","placeholder":"","href":""}],"textPreview":"Welcome to Example"}""";
        var doubleEncoded = System.Text.Json.JsonSerializer.Serialize(inner);
        var snap = AutonomousBrowserProtocol.ParseSnapshotJson(doubleEncoded);
        Assert.NotNull(snap);
        Assert.Equal("https://example.com", snap!.Url);
        Assert.Equal(2, snap.Elements.Count);

        var formatted = AutonomousBrowserProtocol.FormatSnapshot(snap);
        Assert.Contains("[1] searchbox \"Search\"", formatted);
        Assert.Contains("[2] button(submit) \"Go\"", formatted);
        Assert.Contains("Welcome to Example", formatted);
    }

    [Fact]
    public void BrowserAndUndoSafetyRulesWork()
    {
        var bOpen = Assert.IsType<Step.AppTool>(Step.Parse("apptool browser open \"url=https://example.com\""));
        Assert.IsType<Verdict.Allow>(Safety.Check(bOpen, null, null, "explorer.exe"));

        var bClickSafe = Assert.IsType<Step.AppTool>(Step.Parse("apptool browser click \"id=3\""));
        Assert.IsType<Verdict.Allow>(Safety.Check(bClickSafe, null, null, "explorer.exe"));

        var bClickRisky = Assert.IsType<Step.AppTool>(Step.Parse("apptool browser click \"id=4 delete account\""));
        Assert.IsType<Verdict.Confirm>(Safety.Check(bClickRisky, null, null, "explorer.exe"));

        var uList = Assert.IsType<Step.AppTool>(Step.Parse("apptool undo list"));
        Assert.IsType<Verdict.Allow>(Safety.Check(uList, null, null, "explorer.exe"));

        var uRevert = Assert.IsType<Step.AppTool>(Step.Parse("apptool undo revert"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(uRevert, null, null, "explorer.exe"));
    }
}
