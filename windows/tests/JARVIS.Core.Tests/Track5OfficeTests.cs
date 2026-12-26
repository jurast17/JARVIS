using System.IO.Compression;
using JARVIS.Core;
using Xunit;

namespace JARVIS.Core.Tests;

public sealed class Track5OfficeTests
{
    [Fact]
    public void OpenXml_DocxXlsxPptx_WriteReadRoundTrip()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "jarvis_office_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            // DOCX round-trip.
            var docx = Path.Combine(tempDir, "report.docx");
            OfficeWriter.WriteDocx(
                docx,
                "Q4 Status Report",
                new[] { "# Overview", "Progress is on track.", "- Shipped Track 5" },
                new IReadOnlyList<string>[]
                {
                    new[] { "Metric", "Value" },
                    new[] { "Tests", "250+" },
                });
            using (var z = ZipFile.OpenRead(docx))
            {
                Assert.NotNull(z.GetEntry("[Content_Types].xml"));
                Assert.NotNull(z.GetEntry("_rels/.rels"));
                Assert.NotNull(z.GetEntry("word/document.xml"));
                Assert.DoesNotContain(z.Entries, e => e.FullName.Contains('\\'));
            }
            var docSum = OfficeReader.ReadDocx(docx);
            Assert.Equal(1, docSum.Tables);
            Assert.Contains("Q4 Status Report", docSum.Preview);
            Assert.Contains("• Shipped Track 5", docSum.Preview);
            Assert.Contains("250+", docSum.Preview);

            // XLSX round-trip with live formula.
            var xlsx = Path.Combine(tempDir, "budget.xlsx");
            OfficeWriter.WriteXlsx(xlsx, "Budget", new IReadOnlyList<string>[]
            {
                new[] { "Item", "Cost" },
                new[] { "Cloud", "10" },
                new[] { "Domain", "15" },
                new[] { "Total", "=SUM(B2:B3)" },
            });
            using (var z = ZipFile.OpenRead(xlsx))
            {
                Assert.NotNull(z.GetEntry("xl/workbook.xml"));
                Assert.NotNull(z.GetEntry("xl/worksheets/sheet1.xml"));
            }
            var xSum = OfficeReader.ReadXlsx(xlsx);
            Assert.Equal("Budget", xSum.ActiveSheet);
            Assert.Equal(4, xSum.Rows.Count);
            Assert.Equal("=SUM(B2:B3)", xSum.Rows[3][1]);

            // PPTX round-trip.
            var pptx = Path.Combine(tempDir, "deck.pptx");
            OfficeWriter.WritePptx(pptx, new[]
            {
                ("Intro", (IReadOnlyList<string>)new[] { "Welcome", "Roadmap" }),
                ("Summary", (IReadOnlyList<string>)new[] { "All green" }),
            });
            using (var z = ZipFile.OpenRead(pptx))
            {
                Assert.NotNull(z.GetEntry("ppt/slideMasters/slideMaster1.xml"));
                Assert.NotNull(z.GetEntry("ppt/slideLayouts/slideLayout1.xml"));
                Assert.NotNull(z.GetEntry("ppt/slides/slide1.xml"));
                Assert.NotNull(z.GetEntry("ppt/slides/slide2.xml"));
            }
            var pSum = OfficeReader.ReadPptx(pptx);
            Assert.Equal(2, pSum.SlideCount);
            Assert.Contains("Intro", pSum.Slides[0].Text);
            Assert.Contains("All green", pSum.Slides[1].Text);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void TableConverter_And_VaultHelper()
    {
        var csv = "Name,Note\n\"Alice, Jr.\",\"Says \"\"Hi\"\"\"\nBob,Plain";
        var rows = TableConverter.ParseCsv(csv);
        Assert.Equal(3, rows.Count);
        Assert.Equal("Alice, Jr.", rows[1][0]);
        Assert.Equal("Says \"Hi\"", rows[1][1]);
        var md = TableConverter.ToMarkdownTable(rows);
        Assert.Contains("| Name | Note |", md);
        Assert.Contains("| --- | --- |", md);
        Assert.Contains("\"Alice, Jr.\"", TableConverter.ToCsv(rows));

        var vault = Path.Combine(Path.GetTempPath(), "jarvis_vault_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(vault, ".obsidian"));
        try
        {
            File.WriteAllText(Path.Combine(vault, ".obsidian", "config.md"), "needle hidden");
            File.WriteAllText(Path.Combine(vault, "notes.md"), "line one\nHere is a needle match\n");
            var hits = VaultHelper.SearchVault(vault, "needle");
            Assert.Single(hits);
            Assert.Equal("notes.md", hits[0].RelativePath);
            Assert.Equal(2, hits[0].Line);

            var dailyPath = VaultHelper.AppendDailyNote(vault, "First entry", new DateOnly(2026, 12, 26));
            VaultHelper.AppendDailyNote(vault, "Second entry", new DateOnly(2026, 12, 26));
            var content = File.ReadAllText(dailyPath);
            Assert.Contains("date: 2026-12-26", content);
            Assert.Contains("First entry", content);
            Assert.Contains("Second entry", content);
        }
        finally
        {
            try { Directory.Delete(vault, recursive: true); } catch { }
        }
    }

    [Fact]
    public void AppExpertiseSafetyAndConnectors_Track5()
    {
        Assert.Equal("word", AppExpertise.DetectProfileKey("Microsoft Word", "WINWORD.EXE"));
        Assert.Equal("excel", AppExpertise.DetectProfileKey("Microsoft Excel", "EXCEL.EXE"));
        Assert.Equal("powerpoint", AppExpertise.DetectProfileKey("Microsoft PowerPoint", "POWERPNT.EXE"));
        Assert.Equal("google-workspace", AppExpertise.DetectProfileKey("Chrome", "chrome.exe", "Doc", "Browser URL: https://docs.google.com/document/d/1"));
        Assert.Equal("notion", AppExpertise.DetectProfileKey("Chrome", "chrome.exe", "Wiki", "Browser URL: https://www.notion.so/page"));
        Assert.Equal("obsidian", AppExpertise.DetectProfileKey("Obsidian", "Obsidian.exe"));
        Assert.Equal("libreoffice", AppExpertise.DetectProfileKey("LibreOffice", "soffice.bin"));

        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("office", "docx_read", "path=a.docx"), null, null, "WINWORD.EXE"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("office", "excel_write", "cell=A1 value=5"), null, null, "EXCEL.EXE"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("office", "ppt_add_slide", "title=Hi"), null, null, "POWERPNT.EXE"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("office", "word_replace", "find=a replace=b"), null, null, "WINWORD.EXE"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("office", "excel_export_pdf", "out=a.pdf"), null, null, "EXCEL.EXE"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("office", "ppt_export_pdf", "out=a.pdf"), null, null, "POWERPNT.EXE"));

        var emptyHome = Path.Combine(Path.GetTempPath(), "jarvis_oconn_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(emptyHome);
        try
        {
            var connectors = ConnectorCatalog.Discover(emptyHome);
            Assert.Contains(connectors, c => c.Id == "gslides");
            Assert.Equal("gslides", ConnectorCatalog.SuggestForRequest("create a presentation in google slides", connectors)?.Id);
        }
        finally
        {
            try { Directory.Delete(emptyHome, recursive: true); } catch { }
        }
    }
}
