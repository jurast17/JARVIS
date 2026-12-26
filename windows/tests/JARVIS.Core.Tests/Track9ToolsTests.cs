using System.Security.Cryptography;
using System.Text;
using JARVIS.Core;
using Xunit;

namespace JARVIS.Core.Tests;

public sealed class Track9ToolsTests
{
    // -------------------------------------------------------------------------
    // Part A: Windows 10 Hardware AEC gating & error classification
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData(19045, false)] // Windows 10 22H2
    [InlineData(22000, false)] // Windows 11 21H2
    [InlineData(22621, true)]  // Windows 11 22H2 (minimum for AEC reference control)
    [InlineData(26100, true)]  // Windows 11 24H2
    public void SupportsHardwareAec_ChecksBuildThreshold(int build, bool expected)
    {
        Assert.Equal(expected, AudioQuirks.SupportsHardwareAec(build));
    }

    [Theory]
    [InlineData(true, false, 19045, false)]
    [InlineData(true, false, 22000, false)]
    [InlineData(true, false, 22621, true)]
    [InlineData(false, false, 26100, false)]
    [InlineData(true, true, 26100, false)]
    public void ShouldTryHardwareAec_RespectsToggleHeadsetAndBuild(bool enabled, bool isHeadset, int build, bool expected)
    {
        Assert.Equal(expected, AudioQuirks.ShouldTryHardwareAec(enabled, isHeadset, build));
    }

    [Fact]
    public void ClassifyMicError_ExplainsWindows10AecRequirement()
    {
        var msg = AudioQuirks.ClassifyMicError(
            unchecked((int)0x80131515),
            "The capture endpoint does not support controlling the acoustic echo cancellation reference endpoint. This requires Windows 11 build 22621 or later.");
        Assert.Contains("Windows 11", msg);
        Assert.Contains("22621", msg);
        Assert.Contains("Voice & Audio", msg);
    }

    // -------------------------------------------------------------------------
    // Part B1: FileAutomation
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData(@"C:\", true)]
    [InlineData(@"C:\Windows", true)]
    [InlineData(@"C:\Windows\System32", true)]
    [InlineData(@"C:\Program Files", true)]
    [InlineData(@"C:\Program Files (x86)\App", true)]
    [InlineData(@"C:\ProgramData\Foo", true)]
    [InlineData(@"C:\Users\Alice\AppData\Local", true)]
    [InlineData(@"C:\Users\Alice\Downloads", false)]
    [InlineData(@"D:\Projects\JARVIS", false)]
    public void IsProtectedDirectory_BlocksSystemRootsAndAllowsUserFolders(string? path, bool expected)
    {
        Assert.Equal(expected, FileAutomation.IsProtectedDirectory(path));
    }

    [Theory]
    [InlineData("photo.JPG", "Images")]
    [InlineData("clip.mp4", "Videos")]
    [InlineData("track.flac", "Audio")]
    [InlineData("report.docx", "Documents")]
    [InlineData("budget.xlsx", "Spreadsheets")]
    [InlineData("deck.pptx", "Presentations")]
    [InlineData("backup.zip", "Archives")]
    [InlineData("setup.exe", "Installers")]
    [InlineData("Program.cs", "Code")]
    [InlineData("model.blend", "3D & Design")]
    [InlineData("notes.xyz", "Other")]
    public void ClassifyCategory_MapsKnownExtensions(string fileName, string expected)
    {
        Assert.Equal(expected, FileAutomation.ClassifyCategory(fileName));
    }

    [Fact]
    public void PlanOrganize_SkipsHiddenAndSystemMetadataFiles()
    {
        var plans = FileAutomation.PlanOrganize(new[] { "a.png", "b.mp3", "desktop.ini", "Thumbs.db", ".gitignore" });
        Assert.Equal(2, plans.Count);
        Assert.Contains(plans, p => p.SourceName == "a.png" && p.Category == "Images" && p.RelativeDestination == Path.Combine("Images", "a.png"));
        Assert.Contains(plans, p => p.SourceName == "b.mp3" && p.Category == "Audio");
    }

    [Fact]
    public void PlanBulkRename_SupportsReplacePrefixSuffixNumberAndDetectsCollisions()
    {
        var plan = FileAutomation.PlanBulkRename(
            new[] { "IMG_2.png", "IMG_1.png" },
            find: "IMG_",
            replace: "shot_",
            prefix: "pre_",
            suffix: "_v2",
            number: true,
            startAt: 1,
            useRegex: false);
        Assert.Empty(plan.Warnings);
        Assert.Equal(2, plan.Changes.Count);
        Assert.Equal("001_pre_shot_1_v2.png", plan.Changes[0].TargetName);
        Assert.Equal("002_pre_shot_2_v2.png", plan.Changes[1].TargetName);

        var regexPlan = FileAutomation.PlanBulkRename(
            new[] { "doc-01.txt", "doc-02.txt" },
            find: @"-\d+",
            replace: "-final",
            prefix: null,
            suffix: null,
            number: false,
            startAt: 1,
            useRegex: true);
        Assert.Single(regexPlan.Changes);
        Assert.NotEmpty(regexPlan.Warnings);
        Assert.Contains(regexPlan.Warnings, w => w.Contains("Collision", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void IsSafeZipEntryPath_BlocksTraversalAndAbsolutePaths()
    {
        var root = Path.Combine(Path.GetTempPath(), "jarvis_zip_test");
        Assert.True(FileAutomation.IsSafeZipEntryPath(root, "sub/file.txt", out var resolved));
        Assert.StartsWith(Path.GetFullPath(root), resolved, StringComparison.OrdinalIgnoreCase);

        Assert.False(FileAutomation.IsSafeZipEntryPath(root, @"..\..\evil.exe", out _));
        Assert.False(FileAutomation.IsSafeZipEntryPath(root, "../escape.txt", out _));
        Assert.False(FileAutomation.IsSafeZipEntryPath(root, @"\Windows\System32\cmd.exe", out _));
        Assert.False(FileAutomation.IsSafeZipEntryPath(root, @"C:\evil.txt", out _));
    }

    [Theory]
    [InlineData(512, "512 B")]
    [InlineData(2048, "2 KB")]
    [InlineData(5 * 1024 * 1024, "5 MB")]
    public void FormatBytes_FormatsCleanly(long bytes, string expected)
    {
        Assert.Equal(expected, FileAutomation.FormatBytes(bytes));
    }

    // -------------------------------------------------------------------------
    // Part B2: ObsWebSocketProtocol
    // -------------------------------------------------------------------------

    [Fact]
    public void ObsWebSocketProtocol_ComputesExactSpecAuthAndRoundTripsJson()
    {
        // Known OBS v5 spec algorithm check
        const string password = "supersecretpassword";
        const string salt = "lM1GME3Z";
        const string challenge = "+IxH4CnCiqpX1rM9";
        var secret = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(password + salt)));
        var expected = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(secret + challenge)));
        Assert.Equal(expected, ObsWebSocketProtocol.ComputeAuthResponse(password, salt, challenge));

        var hello = ObsWebSocketProtocol.ParseHello(
            """{"op":0,"d":{"obsWebSocketVersion":"5.5.0","rpcVersion":1,"authentication":{"challenge":"abc","salt":"xyz"}}}""");
        Assert.True(hello.RequiresAuth);
        Assert.Equal("xyz", hello.Salt);
        Assert.Equal("abc", hello.Challenge);
        Assert.Equal("5.5.0", hello.ObsWebSocketVersion);

        var idJson = ObsWebSocketProtocol.BuildIdentifyJson("tok123");
        Assert.Contains("\"op\":1", idJson);
        Assert.Contains("\"authentication\":\"tok123\"", idJson);

        var reqJson = ObsWebSocketProtocol.BuildRequestJson("SetCurrentProgramScene", "r1", """{"sceneName":"Cam"}""");
        Assert.Contains("\"op\":6", reqJson);
        Assert.Contains("\"requestType\":\"SetCurrentProgramScene\"", reqJson);
        Assert.Contains("\"sceneName\":\"Cam\"", reqJson);

        var resp = ObsWebSocketProtocol.ParseRequestResponse(
            """{"op":7,"d":{"requestType":"GetVersion","requestId":"v1","requestStatus":{"result":true,"code":100},"responseData":{"obsVersion":"31.0.0"}}}""");
        Assert.True(resp.Ok);
        Assert.Equal(100, resp.Code);
        Assert.Contains("31.0.0", resp.DataJson);
    }

    // -------------------------------------------------------------------------
    // Part B3: GitOutputFormatter
    // -------------------------------------------------------------------------

    [Fact]
    public void GitOutputFormatter_ParsesPorcelainStacksAndScrubsCreds()
    {
        const string sample = "## main...origin/main [ahead 1]\nM  staged.cs\n M unstaged.cs\nMM both.cs\n?? newfile.txt\n";
        var st = GitOutputFormatter.ParsePorcelainV1(sample);
        Assert.Equal("main", st.Branch);
        Assert.Equal(2, st.Staged);
        Assert.Equal(2, st.Modified);
        Assert.Equal(1, st.Untracked);
        Assert.Equal(4, st.Files.Count);

        var stacks = GitOutputFormatter.SummarizeProjectFiles(new[] { "JARVIS.slnx", "package.json", "tsconfig.json", "Dockerfile" });
        Assert.Contains(".NET / C#", stacks);
        Assert.Contains("Node.js / TypeScript", stacks);
        Assert.Contains("Docker", stacks);

        Assert.Equal("https://github.com/user/repo.git",
            GitOutputFormatter.ScrubRemoteUrl("https://ghp_secretToken@github.com/user/repo.git"));
    }

    // -------------------------------------------------------------------------
    // Part B4: AppExpertise, Connectors & Safety for Track 9
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("FL Studio 2024", "FL64.exe", "", "", "fl-studio")]
    [InlineData("Ableton Live 12", "Ableton Live 12 Suite.exe", "", "", "ableton")]
    [InlineData("Audacity", "audacity.exe", "", "", "audacity")]
    [InlineData("REAPER", "reaper.exe", "", "", "reaper")]
    [InlineData("OBS Studio", "obs64.exe", "", "", "obs")]
    [InlineData("Visual Studio Code", "Code.exe", "", "", "vscode")]
    [InlineData("Cursor", "Cursor.exe", "", "", "vscode")]
    [InlineData("JetBrains Rider", "rider64.exe", "", "", "jetbrains")]
    [InlineData("PyCharm", "pycharm64.exe", "", "", "jetbrains")]
    [InlineData("Windows Terminal", "WindowsTerminal.exe", "", "", "terminal")]
    [InlineData("Telegram", "Telegram.exe", "", "", "telegram")]
    [InlineData("Google Chrome", "chrome.exe", "Telegram", "Browser URL: https://web.telegram.org/k/", "telegram")]
    [InlineData("Google Chrome", "chrome.exe", "Discord", "Browser URL: https://discord.com/channels/@me", "discord")]
    [InlineData("Google Chrome", "chrome.exe", "Slack", "Browser URL: https://app.slack.com/client", "slack")]
    [InlineData("Google Chrome", "chrome.exe", "Inbox - Gmail", "Browser URL: https://mail.google.com/mail/u/0/", "gmail")]
    [InlineData("File Explorer", "explorer.exe", "Downloads", "", "explorer")]
    public void AppExpertise_DetectsTrack9ProfilesBeforeGenericBrowser(string app, string exe, string title, string nativeCtx, string expectedKey)
    {
        Assert.Equal(expectedKey, AppExpertise.DetectProfileKey(app, exe, title, nativeCtx));
        Assert.NotEmpty(AppExpertise.RulesFor(app, exe, title, nativeCtx));
    }

    [Fact]
    public void Safety_GatesTrack9ActionsAccurately()
    {
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("dev", "git_status", "path=C:\\repo"), null, null, "code.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("audio", "obs_status", ""), null, null, "obs64.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("audio", "clean", "path=C:\\a.wav"), null, null, "audacity.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("files", "folder_summary", "path=C:\\Downloads"), null, null, "explorer.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("files", "bulk_rename", "path=C:\\Downloads prefix=x_"), null, null, "explorer.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("files", "organize", "path=C:\\Downloads"), null, null, "explorer.exe"));

        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("audio", "obs_record", "mode=start"), null, null, "obs64.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("audio", "obs_stream", "mode=start"), null, null, "obs64.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("files", "zip_extract", "path=C:\\a.zip"), null, null, "explorer.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("files", "bulk_rename", "path=C:\\Downloads prefix=x_ apply=true"), null, null, "explorer.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("files", "organize", "path=C:\\Downloads apply=true"), null, null, "explorer.exe"));
    }

    [Fact]
    public void ConnectorCatalog_IncludesDiscordConnector()
    {
        var all = ConnectorCatalog.Discover(Path.Combine(Path.GetTempPath(), "jarvis_no_home_" + Guid.NewGuid().ToString("N")));
        Assert.Contains(all, c => c.Id == "discord" && c.Category == "Messaging");
    }

    // -------------------------------------------------------------------------
    // v2.0.2: KiCad & Classic Win32 #32768 Menu Popup Protection
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("#32768", true)]
    [InlineData("ComboLBox", true)]
    [InlineData("Chrome_WidgetWin_1", false)]
    [InlineData("wxWindowNR", false)]
    public void Desktop_IsMenuPopupClass_IdentifiesClassicWin32Popups(string className, bool expected)
    {
        Assert.Equal(expected, Desktop.IsMenuPopupClass(className));
    }

    [Theory]
    [InlineData("kicad.exe", true)]
    [InlineData("eeschema.exe", true)]
    [InlineData("pcbnew.exe", true)]
    [InlineData("gerbview.exe", true)]
    [InlineData("pl_editor.exe", true)]
    [InlineData("mspaint.exe", true)]
    [InlineData("chrome.exe", false)]
    public void Launch_AvoidFastUiaScan_CoversKiCadAndPaint(string exe, bool expected)
    {
        Assert.Equal(expected, Launch.AvoidFastUiaScan(exe));
    }

    [Fact]
    public void Launch_PreferPhysicalClick_ForcesPhysicalClickForKiCadMenus()
    {
        Assert.True(Launch.PreferPhysicalClick("eeschema.exe", "menu", "Інструменти"));
        Assert.True(Launch.PreferPhysicalClick("kicad.exe", "menuitem", "Оновити плату зі схеми..."));
    }

    [Fact]
    public void AppExpertise_DetectsKiCadProfileWithF8HotkeyRule()
    {
        Assert.Equal("kicad", AppExpertise.DetectProfileKey("Редактор схем", "eeschema.exe", "12 — Редактор схем", ""));
        Assert.Equal("kicad", AppExpertise.DetectProfileKey("KiCad", "kicad.exe", "KiCad 8.0", ""));
        var rules = AppExpertise.RulesFor("Редактор схем", "eeschema.exe", "12 — Редактор схем", "");
        Assert.Contains(rules, r => r.Contains("F8", StringComparison.Ordinal));
    }
}
