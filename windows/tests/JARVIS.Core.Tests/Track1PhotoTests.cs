using System.Xml.Linq;
using JARVIS.Core;
using Xunit;

namespace JARVIS.Core.Tests;

public sealed class Track1PhotoTests
{
    [Fact]
    public void StepParse_AppTool_ValidAndInvalidCases()
    {
        var s1 = Step.Parse("apptool photo info");
        Assert.Equal(new Step.AppTool("photo", "info", ""), s1);

        var s2 = Step.Parse("apptool photo camera_raw \"exposure=0.4 clarity=20\"");
        Assert.Equal(new Step.AppTool("photo", "camera_raw", "exposure=0.4 clarity=20"), s2);

        var s3 = Step.Parse("apptool photo jsx \"alert(\\\"hi\\\")\"");
        Assert.Equal(new Step.AppTool("photo", "jsx", "alert(\"hi\")"), s3);

        var s4 = Step.Parse("apptool PHOTO Grade portrait");
        Assert.Equal(new Step.AppTool("photo", "grade", "portrait"), s4);

        Assert.Null(Step.Parse("apptool"));
        Assert.Null(Step.Parse("apptool photo"));
        Assert.Null(Step.Parse("apptool bad!domain info"));
    }

    [Fact]
    public void Safety_AppTool_ClassifiesReadSafeConfirmAndDeny()
    {
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("photo", "info", ""), null, null, "Photoshop.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("photo", "presets", ""), null, null, "Photoshop.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("photo", "camera_raw", "exposure=0.3"), null, null, "Photoshop.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("photo", "freq_sep", "radius=5"), null, null, "Photoshop.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("photo", "dodge_burn", ""), null, null, "Photoshop.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("photo", "grade", "portrait"), null, null, "Photoshop.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("photo", "xmp", "path=a.dng preset=cinematic"), null, null, "Lightroom.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("photo", "retouch", "path=a.jpg preset=portrait"), null, null, "explorer.exe"));

        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("photo", "export", "format=jpg"), null, null, "Photoshop.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("photo", "layer", "delete Background"), null, null, "Photoshop.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("photo", "retouch", "path=a.jpg overwrite=true"), null, null, "explorer.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("photo", "jsx", "app.activeDocument.name"), null, null, "Photoshop.exe"));

        Assert.IsType<Verdict.Deny>(Safety.Check(new Step.AppTool("photo", "jsx", "app.system('calc')"), null, null, "Photoshop.exe"));
        Assert.IsType<Verdict.Deny>(Safety.Check(new Step.AppTool("photo", "jsx", "new File('a.exe').execute()"), null, null, "Photoshop.exe"));
    }

    [Fact]
    public void AppExpertise_DetectsPhotoEditorsAndPhotopea()
    {
        Assert.Equal("photoshop", AppExpertise.DetectProfileKey("Photoshop", "Photoshop.exe"));
        Assert.NotEmpty(AppExpertise.RulesFor("Photoshop", "Photoshop.exe"));

        Assert.Equal("lightroom", AppExpertise.DetectProfileKey("Adobe Lightroom Classic", "Lightroom.exe"));
        Assert.NotEmpty(AppExpertise.RulesFor("Adobe Lightroom Classic", "Lightroom.exe"));

        Assert.Equal("affinity-photo", AppExpertise.DetectProfileKey("Affinity Photo 2", "Photo.exe", "portrait.afphoto - Affinity Photo 2"));
        Assert.NotEmpty(AppExpertise.RulesFor("Affinity Photo 2", "Photo.exe"));

        Assert.Equal("gimp", AppExpertise.DetectProfileKey("GIMP", "gimp-3.0.exe"));
        Assert.NotEmpty(AppExpertise.RulesFor("GIMP", "gimp-3.0.exe"));

        Assert.Equal("paintdotnet", AppExpertise.DetectProfileKey("paint.net", "paintdotnet.exe"));
        Assert.NotEmpty(AppExpertise.RulesFor("paint.net", "paintdotnet.exe"));

        Assert.Equal("photopea", AppExpertise.DetectProfileKey("Google Chrome", "chrome.exe", "Photopea", "Browser URL: https://www.photopea.com/"));
        Assert.NotEmpty(AppExpertise.RulesFor("Google Chrome", "chrome.exe", "New Tab", "Browser URL: https://www.photopea.com/"));

        Assert.Equal("", AppExpertise.DetectProfileKey("Notepad", "notepad.exe"));
        Assert.Empty(AppExpertise.RulesFor("Notepad", "notepad.exe"));
    }

    [Fact]
    public void AppExpertise_MergePlaybooks_PrioritizesUserAndDeduplicates()
    {
        var user = new[] { "Use Ctrl+Shift+Q for custom macro", "Rule B" };
        var builtIn = new[] { "rule b", "Rule C", "Rule D" };
        var merged = AppExpertise.MergePlaybooks(user, builtIn, max: 3);

        Assert.Equal(new[] { "Use Ctrl+Shift+Q for custom macro", "Rule B", "Rule C" }, merged);
    }

    [Fact]
    public void XmpSidecar_CreatesUpdatesPreservingMetadataAndBatches()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "jarvis_xmp_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var dng = Path.Combine(tempDir, "portrait.dng");
            File.WriteAllBytes(dng, new byte[] { 1, 2, 3 });

            var spec = PhotoGradeSpec.ParseArgs("preset=cinematic exposure=0.35 blacks=-15", out var extras);
            Assert.Empty(extras);
            var created = XmpSidecar.ApplyToFile(dng, spec);
            Assert.True(created.Created);
            Assert.True(File.Exists(created.XmpPath));

            var xml = XDocument.Load(created.XmpPath);
            var desc = xml.Descendants(XmpSidecar.RdfNs + "Description").First();
            Assert.Equal("+0.35", desc.Attribute(XmpSidecar.CrsNs + "Exposure2012")?.Value);
            Assert.Equal("-15", desc.Attribute(XmpSidecar.CrsNs + "Blacks2012")?.Value);
            Assert.Equal("True", desc.Attribute(XmpSidecar.CrsNs + "HasSettings")?.Value);

            // Preserve unrelated metadata (xmp:Rating and dc:subject) when updating an existing XMP.
            var existingRaw = Path.Combine(tempDir, "rated.cr3");
            var existingXmp = Path.Combine(tempDir, "rated.xmp");
            File.WriteAllBytes(existingRaw, new byte[] { 4, 5, 6 });
            File.WriteAllText(existingXmp, """
                <x:xmpmeta xmlns:x="adobe:ns:meta/">
                  <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
                    <rdf:Description rdf:about="" xmlns:xmp="http://ns.adobe.com/xap/1.0/" xmlns:dc="http://purl.org/dc/elements/1.1/" xmp:Rating="5">
                      <dc:subject><rdf:Bag><rdf:li>editorial</rdf:li></rdf:Bag></dc:subject>
                    </rdf:Description>
                  </rdf:RDF>
                </x:xmpmeta>
                """);

            var updated = XmpSidecar.ApplyToFile(existingRaw, PhotoGradeSpec.Preset("portrait")!);
            Assert.False(updated.Created);
            var updatedXml = XDocument.Load(updated.XmpPath);
            var updatedDesc = updatedXml.Descendants(XmpSidecar.RdfNs + "Description").First();
            XNamespace xmpNs = "http://ns.adobe.com/xap/1.0/";
            XNamespace dcNs = "http://purl.org/dc/elements/1.1/";
            Assert.Equal("5", updatedDesc.Attribute(xmpNs + "Rating")?.Value);
            Assert.Equal("editorial", updatedDesc.Descendants(dcNs + "subject").Descendants(XmpSidecar.RdfNs + "li").First().Value);
            Assert.Equal("+12", updatedDesc.Attribute(XmpSidecar.CrsNs + "Vibrance")?.Value);

            // Batch directory test skips non-image files and deduplicates RAW+JPG pair.
            File.WriteAllBytes(Path.Combine(tempDir, "portrait.jpg"), new byte[] { 7, 8, 9 });
            File.WriteAllBytes(Path.Combine(tempDir, "extra.nef"), new byte[] { 10, 11 });
            File.WriteAllText(Path.Combine(tempDir, "notes.txt"), "ignore me");

            var batch = XmpSidecar.ApplyToDirectory(tempDir, PhotoGradeSpec.Preset("vivid")!);
            Assert.Equal(2, batch.UpdatedCount); // portrait + rated
            Assert.Equal(1, batch.CreatedCount); // extra
            Assert.Equal(1, batch.SkippedCount); // portrait.jpg shares portrait.xmp
            Assert.False(File.Exists(Path.Combine(tempDir, "notes.xmp")));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ConnectorCatalog_IncludesPhotoshopAndMatchesKeywords()
    {
        var emptyHome = Path.Combine(Path.GetTempPath(), "jarvis_conn_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(emptyHome);
        try
        {
            var connectors = ConnectorCatalog.Discover(emptyHome);
            Assert.Contains(connectors, c => c.Id == "photoshop");

            var suggested = ConnectorCatalog.SuggestForRequest("retouch this portrait in photoshop", connectors);
            Assert.NotNull(suggested);
            Assert.Equal("photoshop", suggested!.Id);
        }
        finally
        {
            try { Directory.Delete(emptyHome, recursive: true); } catch { }
        }
    }
}
