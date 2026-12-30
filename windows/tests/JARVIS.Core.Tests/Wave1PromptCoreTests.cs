using System.Text.Json;
using JARVIS.Core;

namespace JARVIS.Core.Tests;

public sealed class Wave1PromptCoreTests
{
    // -------------------------------------------------------------------------
    // 1. Prompt.WindowsSystem size, MostApps cap, HeadlessLiteSystem, New Steps,
    //    Cache-Stable Turn ordering, O(N^2) delta fix & conditional Time
    // -------------------------------------------------------------------------

    [Fact]
    public void PromptSystemIsSlimCacheStableAndContainsDomainDirectory()
    {
        var sys = Prompt.System();
        Assert.True(sys.Length < 12_500, $"Expected Prompt.System() < 12,500 chars, got {sys.Length}");
        Assert.Contains(IntentToolSelector.DomainDirectoryLine, sys);
        Assert.Contains("discover_tools", sys);
        Assert.Contains("handoff_foreground", sys);
        Assert.Equal(60, Prompt.MostApps);

        var headless = Prompt.HeadlessLiteSystem;
        Assert.True(headless.Length is > 200 and < 1_800, $"HeadlessLiteSystem size unexpected: {headless.Length}");
        Assert.DoesNotContain("\r", headless);
    }

    [Fact]
    public void NewStepsDiscoverToolsAndHandoffForegroundParseAndAllowSafety()
    {
        var dt = Assert.IsType<Step.DiscoverTools>(Step.Parse("discover_tools \"gmail unread\""));
        Assert.Equal("gmail unread", dt.Query);
        Assert.IsType<Verdict.Allow>(Safety.Check(dt, null, null, "chrome.exe"));
        Assert.Null(Step.Parse("discover_tools"));

        var hf = Assert.IsType<Step.HandoffForeground>(Step.Parse("handoff_foreground \"Need user captcha solve\""));
        Assert.Equal("Need user captcha solve", hf.Summary);
        Assert.IsType<Verdict.Allow>(Safety.Check(hf, null, null, "explorer.exe"));
        Assert.Null(Step.Parse("handoff_foreground"));
    }

    [Fact]
    public void PromptTurnOrdersStablePrefixBeforeVolatileAndAppliesTextDeltaAndConditionalTime()
    {
        var now = new DateTimeOffset(2026, 12, 27, 15, 30, 0, TimeSpan.FromHours(2));
        var lines = new[] { "Line 1", "Line 2", "Line 3", "Line 4" };

        var r1 = Prompt.Turn(
            "Chrome",
            new[] { new Target("button", "Submit") },
            "summarize this",
            new[] { "opened Chrome" },
            text: lines,
            talk: new[] { "Owner: open docs | You: opened Chrome (done)" },
            memory: new[] { "owner is Yura" },
            now: now,
            language: "English",
            instructions: "Be concise.",
            todos: new[] { "Finish report" },
            connectors: "gmail, github",
            monitors: "Monitors: M1 Primary (1920x1080) [Chrome*]",
            workflows: "Daily Brief (Chrome, 3 steps)",
            sentTextCount: 0,
            round: 1,
            toolCards: "[web] apptool web tables",
            mcpToolSchemas: "- mcp \"gmail\" \"tool=list {}\"",
            taskLedger: "Goal: summarize doc");

        // Session-stable prefix blocks precede volatile App / Targets / tail hints
        int iInstr = r1.IndexOf("Owner custom instructions", StringComparison.Ordinal);
        int iMem = r1.IndexOf("Saved memory", StringComparison.Ordinal);
        int iConn = r1.IndexOf("Connected AGY connectors", StringComparison.Ordinal);
        int iTalk = r1.IndexOf("Recent conversation", StringComparison.Ordinal);
        int iApp = r1.IndexOf("App: Chrome", StringComparison.Ordinal);
        int iTargets = r1.IndexOf("Targets:", StringComparison.Ordinal);
        int iLedger = r1.IndexOf("Task ledger:", StringComparison.Ordinal);
        int iCards = r1.IndexOf("Relevant tool schemas:", StringComparison.Ordinal);
        int iMcp = r1.IndexOf("Direct MCP tool schemas", StringComparison.Ordinal);
        int iReq = r1.IndexOf("Request: summarize this", StringComparison.Ordinal);

        Assert.True(iInstr >= 0 && iInstr < iMem && iMem < iConn && iConn < iTalk && iTalk < iApp);
        Assert.True(iApp < iTargets && iTargets < iLedger && iLedger < iCards && iCards < iMcp && iMcp < iReq);
        Assert.Contains("Time: 2026-12-27 15:30", r1);
        Assert.Contains("\"Line 1\"", r1);
        Assert.Contains("\"Line 4\"", r1);

        // Round 2 with sentTextCount=2 sends ONLY delta lines 3 & 4, and omits Time for non-temporal requests
        var r2 = Prompt.Turn(
            "Chrome",
            new[] { new Target("button", "Submit") },
            "summarize this",
            new[] { "opened Chrome", "read screen" },
            text: lines,
            now: now,
            sentTextCount: 2,
            round: 2);

        Assert.DoesNotContain("\"Line 1\"", r2);
        Assert.DoesNotContain("\"Line 2\"", r2);
        Assert.Contains("\"Line 3\"", r2);
        Assert.Contains("\"Line 4\"", r2);
        Assert.DoesNotContain("Time: 2026-12-27", r2);

        // Round 2 with sentTextCount == lines.Length omits the Text on screen block completely
        var r3 = Prompt.Turn("Chrome", Array.Empty<Target>(), "next", Array.Empty<string>(), text: lines, sentTextCount: 4, round: 3);
        Assert.DoesNotContain("Text on screen", r3);

        // Round 2 WITH temporal keyword includes Time
        var r2Time = Prompt.Turn("Chrome", Array.Empty<Target>(), "what time is my meeting tomorrow?", Array.Empty<string>(), now: now, round: 2);
        Assert.Contains("Time: 2026-12-27 15:30", r2Time);
        var r2TimeUa = Prompt.Turn("Chrome", Array.Empty<Target>(), "нагадай завтра о 9", Array.Empty<string>(), now: now, round: 2);
        Assert.Contains("Time: 2026-12-27 15:30", r2TimeUa);
    }

    // -------------------------------------------------------------------------
    // 2. IntentToolSelector (EN + UA across all 23 domains + 4 specialist cards)
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("apply camera raw contrast and frequency separation", "", "", "photo")]
    [InlineData("зроби ретуш портрета і кольорокорекцію", "", "", "photo")]
    [InlineData("cut silence and reframe this clip to 9:16", "", "", "video")]
    [InlineData("виріж тишу з відео і зроби монтаж", "", "", "video")]
    [InlineData("convert blend to glb and inspect stl mesh", "", "", "3d")]
    [InlineData("перевір схему kicad і модель в блендері", "", "", "3d")]
    [InlineData("create an svg badge and color harmony palette swatch", "", "", "draw")]
    [InlineData("створи векторний логотип і палітру кольорів", "", "", "draw")]
    [InlineData("create budget.xlsx spreadsheet and export to pdf", "", "", "office")]
    [InlineData("створи презентацію і таблицю в ексель", "", "", "office")]
    [InlineData("generate an ai video with veo 3 on google flow", "", "", "ai")]
    [InlineData("згенеруй відео і озвучку", "", "", "ai")]
    [InlineData("run my game macro combo and wait pixel trigger", "", "", "game")]
    [InlineData("запусти макрос в грі", "", "", "game")]
    [InlineData("extract tables and links from this webpage", "", "", "web")]
    [InlineData("витягни таблиці і посилання зі сторінки", "", "", "web")]
    [InlineData("switch obs scene and denoise audio voice.wav", "", "", "audio")]
    [InlineData("почисти звук і перемкни сцену в обс", "", "", "audio")]
    [InlineData("check git status and git diff in repo", "", "", "dev")]
    [InlineData("покажи статус git і історію комітів", "", "", "dev")]
    [InlineData("find duplicates and organize my downloads folder", "", "", "files")]
    [InlineData("знайди дублікати і організуй завантаження", "", "", "files")]
    [InlineData("change jarvis hud theme and transparency", "", "", "jarvis")]
    [InlineData("зміни тему джарвіс і відкрий налаштування джарвіс", "", "", "jarvis")]
    [InlineData("search my documents in the knowledge base", "", "", "knowledge")]
    [InlineData("пошукай у моїх документах в базі знань", "", "", "knowledge")]
    [InlineData("show clipboard history and what i copied earlier", "", "", "clipboard")]
    [InlineData("покажи історію буфера обміну", "", "", "clipboard")]
    [InlineData("record a workflow routine for my daily report", "", "", "workflow")]
    [InlineData("запиши сценарій рутини", "", "", "workflow")]
    [InlineData("use the invisible background browser without stealing focus", "", "", "browser")]
    [InlineData("відкрий у фоновому браузері не забираючи фокус", "", "", "browser")]
    [InlineData("undo last file rename from jarvis journal", "", "", "undo")]
    [InlineData("скасуй останню дію джарвіс і відкоти файли", "", "", "undo")]
    [InlineData("start meeting notes and transcribe this lecture", "", "", "meeting")]
    [InlineData("запиши конспект зустрічі", "", "", "meeting")]
    [InlineData("search visual timeline for what was on my screen earlier", "", "", "timeline")]
    [InlineData("пошукай в таймлайні що було на екрані", "", "", "timeline")]
    [InlineData("translate this window to Ukrainian on screen", "", "", "translate")]
    [InlineData("переклади це вікно на українську", "", "", "translate")]
    [InlineData("turn on live subtitles", "", "", "subtitles")]
    [InlineData("увімкни живі субтитри", "", "", "subtitles")]
    [InlineData("show top running processes and disk space", "", "", "system")]
    [InlineData("покажи навантаження цп і вільне місце на диску", "", "", "system")]
    [InlineData("add an automation rule whenever battery is low", "", "", "automation")]
    [InlineData("додай правило автоматизації кожного разу коли відкриваю програму", "", "", "automation")]
    [InlineData("highlight that paragraph and draw an arrow on screen", "chrome.exe", "Docs", "sketch")]
    [InlineData("підкресли цей рядок на екрані", "chrome.exe", "Docs", "sketch")]
    [InlineData("watch this render progress until it finishes", "blender.exe", "Blender", "watch")]
    [InlineData("hold down w key for 2 seconds and right-click", "game.exe", "Game", "holdkey")]
    public void IntentToolSelectorRoutesEnAndUaAcrossAllDomainsAndSpecialists(
        string request, string exe, string title, string expectedDomain)
    {
        var matched = IntentToolSelector.MatchDomains(request, exe, title, maxDomains: 2);
        Assert.Contains(expectedDomain, matched);

        var cards = IntentToolSelector.SelectToolCards(request, exe, title, maxDomains: 2);
        Assert.Contains($"[{expectedDomain}]", cards);
        Assert.True(cards.Length <= 1_400, $"Selected cards should stay compact, got {cards.Length} chars");
    }

    [Fact]
    public void IntentToolSelectorCoversAll23DomainsAndStaysSilentOnTrivialRequests()
    {
        Assert.Equal(24, IntentToolSelector.AllDomains.Count);
        foreach (var d in IntentToolSelector.AllDomains)
        {
            Assert.Contains(d, IntentToolSelector.DomainDirectoryLine);
            Assert.False(string.IsNullOrWhiteSpace(IntentToolSelector.GetDomainCard(d)));
        }

        // Active exe fallback works on ambiguous edit request, but stays empty on trivial command
        Assert.Contains("photo", IntentToolSelector.MatchDomains("make it brighter", "Photoshop.exe", "img.psd"));
        Assert.Empty(IntentToolSelector.MatchDomains("open notepad", "Photoshop.exe", "img.psd"));
        Assert.Empty(IntentToolSelector.SelectToolCards("what time is it", "chrome.exe", "New Tab"));

        // On-screen overlay prefers sketch and does not pull in Paint/draw card
        var overlayMatches = IntentToolSelector.MatchDomains("circle this button on screen", "chrome.exe", "Page");
        Assert.Contains("sketch", overlayMatches);
        Assert.DoesNotContain("draw", overlayMatches);

        // SearchCards powers discover_tools locally
        Assert.Contains("apptool photo", IntentToolSelector.SearchCards("photo"));
        Assert.Contains("capcut_drafts", IntentToolSelector.SearchCards("capcut"));
    }

    // -------------------------------------------------------------------------
    // 3. ToolIndexStore upsert, atomic persistence, BM25 search & compact formatting
    // -------------------------------------------------------------------------

    [Fact]
    public void ToolIndexStorePersistsSearchesAndFormatsDirectMcpSchemas()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"jarvis-toolidx-{Guid.NewGuid():N}");
        var dbPath = Path.Combine(dir, "tool-index.json");
        try
        {
            var store = new ToolIndexStore(dbPath);
            store.UpsertServerTools("gmail", new[]
            {
                new IndexedTool("gmail", "list_messages", "List unread emails from Gmail inbox", "query*:string, maxResults:int"),
                new IndexedTool("gmail", "send_email", "Send an email message to a recipient", "to*:string, subject*:string, body*:string"),
            });
            store.UpsertServerTools("github", new[]
            {
                new IndexedTool("github", "list_pull_requests", "List open pull requests in a GitHub repository", "repo*:string, state:enum[open|closed|all]"),
            });

            Assert.Equal(3, store.Count);
            Assert.Equal(2, store.ServerCount);
            Assert.NotNull(store.LastUpdatedUtc("gmail"));

            // Reload from disk verifies atomic persistence
            var reloaded = ToolIndexStore.Load(dbPath);
            Assert.Equal(3, reloaded.Count);

            // English BM25 search
            var enHits = reloaded.SearchTools("check unread gmail emails", limit: 4);
            Assert.NotEmpty(enHits);
            Assert.Equal("list_messages", enHits[0].ToolName);

            // Ukrainian synonym expansion hits English MCP tools
            var uaHits = reloaded.SearchTools("перевір непрочитані листи в пошті", limit: 4);
            Assert.NotEmpty(uaHits);
            Assert.Equal("gmail", uaHits[0].ServerId);

            // FormatCompactSchemas filters strictly to connected servers and builds direct-call JSON stubs
            var formatted = reloaded.FormatCompactSchemas("list open pull requests", new[] { "github" }, maxTools: 4);
            Assert.Contains("mcp \"github\" \"tool=list_pull_requests {\\\"repo\\\":\\\"...\\\"}\"", formatted);
            Assert.Contains("state:enum[open|closed|all]", formatted);
            Assert.DoesNotContain("gmail", formatted);

            // Formatted direct-call command parses cleanly through Step.Parse + McpProtocol.TryParseDirectCall
            var directLine = ToolIndexStore.FormatCompactToolLine(new IndexedTool("github", "list_pull_requests", "", "repo*:string"));
            var cmdOnly = directLine.Split(" (", 2)[0];
            var parsedMcp = Assert.IsType<Step.Mcp>(Step.Parse(cmdOnly));
            Assert.Equal("github", parsedMcp.Connector);
            Assert.True(McpProtocol.TryParseDirectCall(parsedMcp.Task, out var parsedTool, out var parsedArgs));
            Assert.Equal("list_pull_requests", parsedTool);
            Assert.Contains("\"repo\"", parsedArgs);

            // BuildParamsSchema extracts types, enums, and required*
            using var doc = JsonDocument.Parse("""
            {
              "name": "export_doc",
              "inputSchema": {
                "type": "object",
                "required": ["id", "format"],
                "properties": {
                  "id": { "type": "string" },
                  "format": { "type": "string", "enum": ["pdf", "docx"] },
                  "pages": { "type": "integer" }
                }
              }
            }
            """);
            var schema = ToolIndexStore.BuildParamsSchema(doc.RootElement);
            Assert.Contains("id*:string", schema);
            Assert.Contains("format*:enum[pdf|docx]", schema);
            Assert.Contains("pages:int", schema);
            Assert.Equal("{\"id\":\"...\",\"format\":\"pdf\"}", ToolIndexStore.BuildRequiredArgsStub(schema));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    // -------------------------------------------------------------------------
    // 4. StreamingSayExtractor incremental clause streaming (S2)
    // -------------------------------------------------------------------------

    [Fact]
    public void StreamingSayExtractorEmitsClausesIncrementallyAndSkipsNonSpeech()
    {
        var ext = new StreamingSayExtractor(minClauseChars: 40);
        var chunks = new[]
        {
            "<thi", "nk>Internal thought. Should not speak!\n</think>\n",
            "click 3 \"Inbox\"\n",
            "```json\n{\"debug\": true}\n```\n",
            "say \"You have three unread messages from Dr. Smith in your inbox today. ",
            "The first one is about the v3.1 release schedule! ",
            "Would you like me to summarize it?\"\n",
            "done\n",
        };

        var clauses = new List<string>();
        foreach (var ch in chunks)
            clauses.AddRange(ext.Feed(ch));
        clauses.AddRange(ext.Flush());

        Assert.Equal(3, clauses.Count);
        Assert.Equal("You have three unread messages from Dr. Smith in your inbox today.", clauses[0]);
        Assert.Equal("The first one is about the v3.1 release schedule!", clauses[1]);
        Assert.Equal("Would you like me to summarize it?", clauses[2]);
        Assert.True(ext.HasEmitted);
        Assert.True(ext.WasLineStreamed("You have three unread messages from Dr. Smith in your inbox today. The first one is about the v3.1 release schedule! Would you like me to summarize it?"));
        Assert.False(ext.WasLineStreamed("Something completely different."));
    }

    [Fact]
    public void StreamingSayExtractorHandlesShortRepliesAndEscapedQuotes()
    {
        var ext = new StreamingSayExtractor(minClauseChars: 40);
        var c1 = ext.Feed("say \"Done, saved as \\\"Report\\\".\"");
        var c2 = ext.Flush();
        var all = c1.Concat(c2).ToList();

        Assert.Single(all);
        Assert.Equal("Done, saved as \"Report\".", all[0]);
    }

    // -------------------------------------------------------------------------
    // 5. SmartRouting weighted complexity scorer & fast-path exclusions (S3)
    // -------------------------------------------------------------------------

    [Fact]
    public void SmartRoutingWeightedScoringCrossAppAnaphoraAndFastPathExclusions()
    {
        // On-screen annotate / highlight / sketch stay FAST (not escalated by "draw"/"sketch") while keeping screenshot ON
        var overlay1 = SmartRouting.Evaluate("highlight this paragraph and draw an arrow on screen", "chrome.exe");
        Assert.False(overlay1.UseStrongModel);
        Assert.True(overlay1.NeedsInitialScreenshot);

        var overlay2 = SmartRouting.Evaluate("sketch an arrow on screen", "chrome.exe");
        Assert.False(overlay2.UseStrongModel);
        Assert.True(overlay2.NeedsInitialScreenshot);

        var overlayUa = SmartRouting.Evaluate("підкресли цей рядок на екрані", "chrome.exe");
        Assert.False(overlayUa.UseStrongModel);
        Assert.True(overlayUa.NeedsInitialScreenshot);

        // Cross-app / connector >= 2 services escalates immediately to Strong Planner on Round 1
        var crossApp = SmartRouting.Evaluate("read my latest Gmail invoice and update the Excel spreadsheet", "chrome.exe", connectedConnectors: new[] { "gmail", "gsheets" });
        Assert.True(crossApp.UseStrongModel);
        Assert.True(crossApp.ComplexityScore >= SmartRouting.StrongComplexityThreshold);

        var crossAppUa = SmartRouting.Evaluate("перевір пошту і надішли підсумок у телеграм", "explorer.exe");
        Assert.True(crossAppUa.UseStrongModel);

        // Multi-clause chain (EN + UA)
        var multiClause = SmartRouting.Evaluate("open downloads, find the pdf, extract the table, and then paste it, finally save", "explorer.exe");
        Assert.True(multiClause.UseStrongModel);

        // Anaphora / semantic memory detection (EN + UA)
        var memEn = SmartRouting.Evaluate("format this document the same as yesterday", "winword.exe");
        Assert.True(memEn.NeedsSemanticMemory);
        Assert.True(SmartRouting.NeedsSemanticMemory("open that file from last time"));

        var memUa = SmartRouting.Evaluate("зроби той файл як вчора", "winword.exe");
        Assert.True(memUa.NeedsSemanticMemory);
        Assert.False(SmartRouting.NeedsSemanticMemory("open notepad"));

        // UIA density feature influences scoring
        var denseClick = SmartRouting.Evaluate("click Save", "notepad.exe", uiaTargetCount: 32);
        Assert.False(denseClick.UseStrongModel);
        Assert.Equal(0, denseClick.ComplexityScore);
    }

    // -------------------------------------------------------------------------
    // 6. TrajectoryGuard 1/2/3-cycle detection & TaskLedger compaction (S3)
    // -------------------------------------------------------------------------

    [Fact]
    public void TrajectoryGuardDetectsTwoCycleAndThreeCycleDespiteVolatileClocks()
    {
        // 2-step cycle: A -> B -> A -> B with changing clocks & percentages
        var guard2 = new TrajectoryGuard();
        Assert.Equal(LoopAction.Continue, guard2.Record("click", "Save", "App|12:01:05|Saving 10%|Save Button").Action);
        Assert.Equal(LoopAction.Continue, guard2.Record("key", "escape", "App|12:01:07|Loading 45%|Dialog").Action);
        Assert.Equal(LoopAction.Continue, guard2.Record("click", "Save", "App|12:01:09|Saving 80%|Save Button").Action);
        var v2 = guard2.Record("key", "escape", "App|12:01:11|Loading 99%|Dialog");
        Assert.Equal(LoopAction.Reflexion, v2.Action);
        Assert.Equal(2, v2.CycleLength);
        Assert.Contains("Reflexion", v2.Hint);

        // Persisting loop escalates, then aborts
        Assert.Equal(LoopAction.Escalate, guard2.Record("click", "Save", "App|12:01:13|Save Button").Action);
        Assert.Equal(LoopAction.Abort, guard2.Record("key", "escape", "App|12:01:15|Dialog").Action);

        // 3-step cycle: A -> B -> C -> A -> B -> C
        var guard3 = new TrajectoryGuard();
        var seq = new[]
        {
            ("click", "Tab1", "Chrome|10:00|Tab1"),
            ("click", "Tab2", "Chrome|10:01|Tab2"),
            ("click", "Tab3", "Chrome|10:02|Tab3"),
            ("click", "Tab1", "Chrome|10:03|Tab1"),
            ("click", "Tab2", "Chrome|10:04|Tab2"),
        };
        foreach (var (k, t, s) in seq)
            Assert.Equal(LoopAction.Continue, guard3.Record(k, t, s).Action);

        var v3 = guard3.Record("click", "Tab3", "Chrome|10:05|Tab3");
        Assert.Equal(LoopAction.Reflexion, v3.Action);
        Assert.Equal(3, v3.CycleLength);
    }

    [Fact]
    public void TaskLedgerCapsEntriesFormatsCompactlyAndRoundTripsJson()
    {
        var ledger = new TaskLedger();
        ledger.SetGoal("Prepare Q4 budget report and email team");
        ledger.SetCurrentSubgoal("Export Excel sheet to PDF");
        for (int i = 1; i <= 8; i++) ledger.AddMilestone($"Milestone {i}");
        for (int i = 1; i <= 6; i++) ledger.AddFailedApproach($"Failed try {i}");
        ledger.AddKeyFact("Budget total = $42,500");

        Assert.Equal(TaskLedger.MaxMilestones, ledger.CompletedMilestones.Count);
        Assert.Equal("Milestone 3", ledger.CompletedMilestones[0]);
        Assert.Equal(TaskLedger.MaxFailures, ledger.FailedApproaches.Count);
        Assert.Equal("Failed try 3", ledger.FailedApproaches[0]);

        var block = ledger.ToPromptBlock();
        var lines = block.Split('\n');
        Assert.InRange(lines.Length, 1, 4);
        Assert.True(block.Length <= 720, $"TaskLedger block too long: {block.Length}");
        Assert.Contains("Goal:", block);
        Assert.Contains("Next: Export Excel sheet to PDF", block);
        Assert.Contains("Avoid (failed):", block);
        Assert.Contains("Budget total = $42,500", block);

        var restored = TaskLedger.FromJson(ledger.ToJson());
        Assert.Equal(ledger.Goal, restored.Goal);
        Assert.Equal(ledger.CurrentSubgoal, restored.CurrentSubgoal);
        Assert.Equal(ledger.CompletedMilestones, restored.CompletedMilestones);
        Assert.Equal(ledger.FailedApproaches, restored.FailedApproaches);
        Assert.Equal(ledger.KeyFacts, restored.KeyFacts);
    }

    // -------------------------------------------------------------------------
    // 7. MissionControl P0 #12 non-BG undo + S3 ToPromptSummary & AdvanceByStep
    // -------------------------------------------------------------------------

    [Fact]
    public void MissionControlBlocksUndoFromBackgroundAndTracksGuiAndAppToolProgress()
    {
        // P0 #12: Undo must NEVER route to background workers
        Assert.False(BackgroundTaskClassifier.CanRunInBackground("undo last rename"));
        Assert.False(BackgroundTaskClassifier.CanRunInBackground("undo revert last file change"));
        Assert.False(BackgroundTaskClassifier.CanRunInBackground("скасуй останню зміну"));
        Assert.False(BackgroundTaskClassifier.CanRunInBackground("undo last change in the background"));

        // Existing background tasks still route cleanly
        Assert.True(BackgroundTaskClassifier.CanRunInBackground("check my unread gmail emails"));

        var tracker = new MissionTracker();
        tracker.Start(10, "Export report", MissionLane.Foreground);
        tracker.SetPlan(10, new[] { "Open Excel", "Export PDF", "Send link" });

        // Passive steps do NOT falsely advance checklist
        Assert.False(tracker.AdvanceByStep(10, new Step.Look()));
        Assert.False(tracker.AdvanceByStep(10, new Step.Read()));
        Assert.False(tracker.AdvanceByStep(10, new Step.Note("thinking")));

        // GUI action advances step 1 -> step 2
        Assert.True(tracker.AdvanceByStep(10, new Step.Open("Excel")));
        var summary1 = tracker.ToPromptSummary(10);
        Assert.NotNull(summary1);
        Assert.Contains("(1/3)", summary1!);
        Assert.Contains("[done] Open Excel", summary1);
        Assert.Contains("[ACTIVE] Export PDF", summary1);

        // AppTool action advances step 2 -> step 3
        Assert.True(tracker.AdvanceByStep(10, new Step.AppTool("office", "excel_export_pdf", "")));
        var summary2 = tracker.ToPromptSummary();
        Assert.NotNull(summary2);
        Assert.Contains("(2/3)", summary2!);
        Assert.Contains("[done] Export PDF", summary2);
        Assert.Contains("[ACTIVE] Send link", summary2);
    }

    // -------------------------------------------------------------------------
    // 8. UiAnchor T1–T4 matching, SIMD NCC, 2D search & WorkflowStore compat (A4)
    // -------------------------------------------------------------------------

    [Fact]
    public void UiAnchorSimdNccAndTieredMatchingT1ThroughT4Work()
    {
        // Build deterministic textured 16x16 grayscale patch
        var patch = new byte[UiAnchorMatcher.PatchLength];
        var inverted = new byte[UiAnchorMatcher.PatchLength];
        for (int i = 0; i < patch.Length; i++)
        {
            byte v = (byte)(((i * 37) + ((i / 16) * 29)) % 256);
            patch[i] = v;
            inverted[i] = (byte)(255 - v);
        }
        var flat = new byte[UiAnchorMatcher.PatchLength];
        Array.Fill(flat, (byte)128);

        Assert.InRange(UiAnchorMatcher.NormalizedCrossCorrelation(patch, patch), 0.999, 1.001);
        Assert.InRange(UiAnchorMatcher.NormalizedCrossCorrelation(patch, inverted), -1.001, -0.999);
        Assert.Equal(0.0, UiAnchorMatcher.NormalizedCrossCorrelation(patch, flat));

        var win = new RectD(0, 0, 1000, 800);
        var anchor = new UiAnchor(
            AutomationId: "btnExport",
            ControlType: "button",
            Name: "Export",
            ParentLandmark: "Toolbar",
            RelX: 0.80, RelY: 0.05, RelW: 0.10, RelH: 0.05,
            Patch16x16Base64: UiAnchor.EncodePatch(patch));

        // T1: AutomationId wins even if label changed language ("Експорт") and position shifted
        var t1Candidates = new[]
        {
            new UiAnchorCandidate(0, "btnCancel", "button", "Cancel", "Toolbar", new RectD(10, 40, 80, 30)),
            new UiAnchorCandidate(1, "btnExport", "button", "Експорт", "Toolbar", new RectD(700, 40, 100, 40)),
        };
        var m1 = UiAnchorMatcher.MatchBest(anchor, t1Candidates, win);
        Assert.NotNull(m1);
        Assert.Equal(UiAnchorTier.T1AutomationId, m1!.Tier);
        Assert.Equal(1, m1.CandidateIndex);

        // T2: ParentLandmark + ControlType when AutomationId is absent
        var t2Candidates = new[]
        {
            new UiAnchorCandidate(0, "", "field", "Search", "Header", new RectD(200, 40, 200, 30)),
            new UiAnchorCandidate(1, "", "button", "Експорт", "Toolbar", new RectD(790, 40, 100, 40)),
        };
        var m2 = UiAnchorMatcher.MatchBest(anchor, t2Candidates, win);
        Assert.NotNull(m2);
        Assert.Equal(UiAnchorTier.T2ParentLandmarkRole, m2!.Tier);
        Assert.Equal(1, m2.CandidateIndex);

        // T3: RelativeRect when AutomationId and ParentLandmark changed
        var t3Candidates = new[]
        {
            new UiAnchorCandidate(0, "", "button", "Other", "Footer", new RectD(50, 700, 100, 40)),
            new UiAnchorCandidate(1, "", "button", "Share", "TopBarNew", new RectD(805, 42, 98, 38)),
        };
        var m3 = UiAnchorMatcher.MatchBest(anchor, t3Candidates, win);
        Assert.NotNull(m3);
        Assert.Equal(UiAnchorTier.T3RelativeRect, m3!.Tier);
        Assert.Equal(1, m3.CandidateIndex);

        // T4: 16x16 VisualPatch NCC >= 0.78 when AutomationId, Parent, Role, and RelRect all drifted
        var t4Candidates = new[]
        {
            new UiAnchorCandidate(0, "", "custom", "IconA", "PanelX", new RectD(100, 400, 40, 40), Patch16x16: inverted),
            new UiAnchorCandidate(1, "", "custom", "IconB", "PanelY", new RectD(250, 500, 40, 40), Patch16x16: patch),
        };
        var m4 = UiAnchorMatcher.MatchBest(anchor, t4Candidates, win);
        Assert.NotNull(m4);
        Assert.Equal(UiAnchorTier.T4VisualPatch, m4!.Tier);
        Assert.Equal(1, m4.CandidateIndex);
        Assert.True(m4.Score >= UiAnchorMatcher.DefaultNccThreshold);

        // 2D search window locates embedded 16x16 patch accurately
        const int sw = 64, sh = 64;
        var img = new byte[sw * sh];
        for (int i = 0; i < img.Length; i++) img[i] = (byte)((i * 13) % 60);
        const int tx = 21, ty = 17;
        for (int row = 0; row < 16; row++)
            Array.Copy(patch, row * 16, img, (ty + row) * sw + tx, 16);

        var found = UiAnchorMatcher.FindBestPatchOffset(patch, img, sw, sh, stride: 2);
        Assert.NotNull(found);
        Assert.Equal(tx, found!.Value.BestX);
        Assert.Equal(ty, found.Value.BestY);
        Assert.True(found.Value.Score >= 0.99);

        // DownsampleGrayTo16x16 produces exact 256-byte patch
        var down = UiAnchorMatcher.DownsampleGrayTo16x16(img, sw, sh);
        Assert.Equal(UiAnchorMatcher.PatchLength, down.Length);
    }

    [Fact]
    public void WorkflowStorePreservesUiAnchorAndRemainsBackwardsCompatibleWithLegacyJson()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"jarvis-wf-anchor-{Guid.NewGuid():N}.json");
        try
        {
            // Legacy JSON without "anchor" property loads cleanly with Anchor == null
            const string legacyJson = """
            [
              {
                "id": "abc12345",
                "name": "Legacy Routine",
                "description": "Old format",
                "app": "Notepad",
                "actions": [
                  { "kind": "click", "app": "Notepad", "targetRole": "button", "targetLabel": "Save", "keys": "", "text": "", "delayMs": 50 }
                ],
                "createdUtc": "2026-01-01T00:00:00Z"
              }
            ]
            """;
            File.WriteAllText(tmp, legacyJson);
            var loadedLegacy = WorkflowStore.Load(tmp);
            Assert.Equal(1, loadedLegacy.Count);
            Assert.Null(loadedLegacy.Find("Legacy Routine")!.Actions[0].Anchor);

            // New workflow with UiAnchor round-trips faithfully
            var anchor = new UiAnchor("btnSave", "button", "Save", "Toolbar", 0.1, 0.05, 0.08, 0.04, null);
            loadedLegacy.AddOrUpdate("Anchored Routine", "With anchor", "Notepad", new[]
            {
                new WorkflowAction("click", "Notepad", "button", "Save", "", "", 50, anchor),
            });

            var reloaded = WorkflowStore.Load(tmp);
            var saved = reloaded.Find("Anchored Routine");
            Assert.NotNull(saved);
            Assert.Equal(anchor, saved!.Actions[0].Anchor);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }
}
