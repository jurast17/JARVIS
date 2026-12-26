using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace JARVIS.Core;

public sealed record DocxSummary(int Paragraphs, int Words, int Tables, string Preview);
public sealed record XlsxSummary(IReadOnlyList<string> Sheets, string ActiveSheet, IReadOnlyList<IReadOnlyList<string>> Rows, string Preview);
public sealed record PptxSlideSummary(int Index, string Text, string Notes);
public sealed record PptxSummary(int SlideCount, IReadOnlyList<PptxSlideSummary> Slides, string Preview);
public sealed record VaultHit(string RelativePath, int Line, string Snippet);

/// <summary>
/// Pure zero-dependency OpenXML (.docx, .xlsx, .pptx) reader using ZipArchive + System.Xml.Linq.
/// </summary>
public static class OfficeReader
{
    private static readonly XNamespace WNs = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace SNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace RNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace RelNs = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace ANs = "http://schemas.openxmlformats.org/drawingml/2006/main";

    public static DocxSummary ReadDocx(string path, int maxChars = 12000)
    {
        using var zip = ZipFile.OpenRead(Path.GetFullPath(path));
        var docEntry = zip.GetEntry("word/document.xml")
            ?? throw new InvalidDataException("Invalid .docx: missing word/document.xml.");
        using var stream = docEntry.Open();
        var doc = XDocument.Load(stream);
        var body = doc.Root?.Element(WNs + "body");
        if (body is null) return new DocxSummary(0, 0, 0, "");

        var lines = new List<string>();
        int paraCount = 0, tableCount = 0, wordCount = 0;
        foreach (var el in body.Elements())
        {
            if (el.Name == WNs + "p")
            {
                var txt = string.Concat(el.Descendants(WNs + "t").Select(t => t.Value)).Trim();
                if (txt.Length == 0) continue;
                paraCount++;
                wordCount += txt.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
                lines.Add(txt);
            }
            else if (el.Name == WNs + "tbl")
            {
                tableCount++;
                foreach (var row in el.Elements(WNs + "tr"))
                {
                    var cells = row.Elements(WNs + "tc")
                        .Select(tc => string.Concat(tc.Descendants(WNs + "t").Select(t => t.Value)).Trim())
                        .ToList();
                    if (cells.Any(c => c.Length > 0))
                    {
                        var joined = "| " + string.Join(" | ", cells) + " |";
                        wordCount += cells.Sum(c => c.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length);
                        lines.Add(joined);
                    }
                }
            }
        }
        var full = string.Join("\n", lines);
        var preview = full.Length > maxChars ? full[..maxChars] + "\n... (truncated)" : full;
        return new DocxSummary(paraCount, wordCount, tableCount, preview);
    }

    public static XlsxSummary ReadXlsx(string path, string? sheetName = null, int maxRows = 120)
    {
        using var zip = ZipFile.OpenRead(Path.GetFullPath(path));

        // Load shared strings table if present.
        var shared = new List<string>();
        if (zip.GetEntry("xl/sharedStrings.xml") is { } sstEntry)
        {
            using var ss = sstEntry.Open();
            var sstDoc = XDocument.Load(ss);
            foreach (var si in sstDoc.Descendants(SNs + "si"))
                shared.Add(string.Concat(si.Descendants(SNs + "t").Select(t => t.Value)));
        }

        // Map relationship IDs -> worksheet paths.
        var relMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (zip.GetEntry("xl/_rels/workbook.xml.rels") is { } relEntry)
        {
            using var rs = relEntry.Open();
            var relDoc = XDocument.Load(rs);
            foreach (var r in relDoc.Descendants(RelNs + "Relationship"))
            {
                var id = r.Attribute("Id")?.Value ?? "";
                var target = (r.Attribute("Target")?.Value ?? "").TrimStart('/');
                if (!target.StartsWith("xl/", StringComparison.OrdinalIgnoreCase)) target = "xl/" + target;
                if (id.Length > 0) relMap[id] = target;
            }
        }

        var wbEntry = zip.GetEntry("xl/workbook.xml")
            ?? throw new InvalidDataException("Invalid .xlsx: missing xl/workbook.xml.");
        using var wbs = wbEntry.Open();
        var wbDoc = XDocument.Load(wbs);
        var sheets = new List<(string Name, string Path)>();
        foreach (var sh in wbDoc.Descendants(SNs + "sheet"))
        {
            var name = sh.Attribute("name")?.Value ?? "Sheet";
            var rid = sh.Attribute(RNs + "id")?.Value ?? "";
            var target = relMap.TryGetValue(rid, out var p) ? p : "xl/worksheets/sheet1.xml";
            sheets.Add((name, target));
        }
        if (sheets.Count == 0) return new XlsxSummary(Array.Empty<string>(), "", Array.Empty<IReadOnlyList<string>>(), "(empty workbook)");

        var chosen = string.IsNullOrWhiteSpace(sheetName)
            ? sheets[0]
            : sheets.FirstOrDefault(s => s.Name.Equals(sheetName.Trim(), StringComparison.OrdinalIgnoreCase));
        if (chosen.Path is null) chosen = sheets[0];

        var sheetEntry = zip.GetEntry(chosen.Path)
            ?? throw new InvalidDataException($"Worksheet entry not found: {chosen.Path}");
        using var shs = sheetEntry.Open();
        var shDoc = XDocument.Load(shs);

        var rows = new List<IReadOnlyList<string>>();
        foreach (var rowEl in shDoc.Descendants(SNs + "row").Take(Math.Max(1, maxRows)))
        {
            var cells = new List<string>();
            int colCursor = 0;
            foreach (var c in rowEl.Elements(SNs + "c"))
            {
                var cellRef = c.Attribute("r")?.Value ?? "";
                int targetCol = ParseColumnIndex(cellRef);
                while (targetCol > colCursor) { cells.Add(""); colCursor++; }

                var type = c.Attribute("t")?.Value ?? "";
                var formula = c.Element(SNs + "f")?.Value;
                var vText = c.Element(SNs + "v")?.Value ?? "";
                string value = type switch
                {
                    "s" => int.TryParse(vText, out var si) && si >= 0 && si < shared.Count ? shared[si] : vText,
                    "inlineStr" => string.Concat(c.Descendants(SNs + "t").Select(t => t.Value)),
                    "b" => vText == "1" ? "TRUE" : "FALSE",
                    _ => vText,
                };
                if (!string.IsNullOrEmpty(formula))
                    value = string.IsNullOrEmpty(value) ? "=" + formula : $"{value} (={formula})";

                cells.Add(value);
                colCursor++;
            }
            rows.Add(cells);
        }

        var md = TableConverter.ToMarkdownTable(rows);
        return new XlsxSummary(sheets.Select(s => s.Name).ToList(), chosen.Name, rows, md);
    }

    public static PptxSummary ReadPptx(string path)
    {
        using var zip = ZipFile.OpenRead(Path.GetFullPath(path));
        var slideEntries = zip.Entries
            .Where(e => Regex.IsMatch(e.FullName, @"^ppt/slides/slide\d+\.xml$", RegexOptions.IgnoreCase))
            .Select(e => (Entry: e, Num: int.Parse(Regex.Match(e.Name, @"\d+").Value, CultureInfo.InvariantCulture)))
            .OrderBy(x => x.Num)
            .ToList();

        var slides = new List<PptxSlideSummary>(slideEntries.Count);
        foreach (var (entry, num) in slideEntries)
        {
            using var s = entry.Open();
            var doc = XDocument.Load(s);
            var text = string.Join(" | ", doc.Descendants(ANs + "t").Select(t => t.Value.Trim()).Where(v => v.Length > 0));
            string notes = "";
            if (zip.GetEntry($"ppt/notesSlides/notesSlide{num}.xml") is { } nEntry)
            {
                using var ns = nEntry.Open();
                var nDoc = XDocument.Load(ns);
                notes = string.Join(" ", nDoc.Descendants(ANs + "t").Select(t => t.Value.Trim()).Where(v => v.Length > 0));
            }
            slides.Add(new PptxSlideSummary(num, text, notes));
        }
        var preview = string.Join("\n", slides.Select(sl =>
            $"Slide {sl.Index}: {sl.Text}{(sl.Notes.Length > 0 ? $" [Notes: {sl.Notes}]" : "")}"));
        return new PptxSummary(slides.Count, slides, preview);
    }

    private static int ParseColumnIndex(string cellRef)
    {
        if (string.IsNullOrEmpty(cellRef)) return 0;
        int col = 0;
        foreach (var ch in cellRef)
        {
            if (ch is >= 'A' and <= 'Z') col = col * 26 + (ch - 'A' + 1);
            else if (ch is >= 'a' and <= 'z') col = col * 26 + (ch - 'a' + 1);
            else break;
        }
        return Math.Max(0, col - 1);
    }
}

/// <summary>
/// Pure zero-dependency OpenXML (.docx, .xlsx, .pptx) writer producing standards-compliant OPC packages
/// that open cleanly in Microsoft Office and LibreOffice with zero repair warnings.
/// </summary>
public static class OfficeWriter
{
    public static void WriteDocx(string path, string title, IReadOnlyList<string> paragraphs, IReadOnlyList<IReadOnlyList<string>>? tableRows = null)
    {
        var full = Path.GetFullPath(path);
        EnsureParent(full);

        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var bodyChildren = new List<XElement>();

        if (!string.IsNullOrWhiteSpace(title))
            bodyChildren.Add(DocxPara(w, title, bold: true, sizeHalfPts: 36));

        foreach (var raw in paragraphs)
        {
            var line = raw?.TrimEnd() ?? "";
            if (line.Length == 0) { bodyChildren.Add(new XElement(w + "p")); continue; }
            if (line.StartsWith("## ", StringComparison.Ordinal))
                bodyChildren.Add(DocxPara(w, line[3..].Trim(), bold: true, sizeHalfPts: 26));
            else if (line.StartsWith("# ", StringComparison.Ordinal))
                bodyChildren.Add(DocxPara(w, line[2..].Trim(), bold: true, sizeHalfPts: 32));
            else if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
                bodyChildren.Add(DocxPara(w, "• " + line[2..].Trim(), bold: false, sizeHalfPts: 22));
            else
                bodyChildren.Add(DocxPara(w, line, bold: false, sizeHalfPts: 22));
        }

        if (tableRows is { Count: > 0 })
        {
            var tblPr = new XElement(w + "tblPr",
                new XElement(w + "tblBorders",
                    new XElement(w + "top", new XAttribute(w + "val", "single"), new XAttribute(w + "sz", "4"), new XAttribute(w + "color", "auto")),
                    new XElement(w + "left", new XAttribute(w + "val", "single"), new XAttribute(w + "sz", "4"), new XAttribute(w + "color", "auto")),
                    new XElement(w + "bottom", new XAttribute(w + "val", "single"), new XAttribute(w + "sz", "4"), new XAttribute(w + "color", "auto")),
                    new XElement(w + "right", new XAttribute(w + "val", "single"), new XAttribute(w + "sz", "4"), new XAttribute(w + "color", "auto")),
                    new XElement(w + "insideH", new XAttribute(w + "val", "single"), new XAttribute(w + "sz", "4"), new XAttribute(w + "color", "auto")),
                    new XElement(w + "insideV", new XAttribute(w + "val", "single"), new XAttribute(w + "sz", "4"), new XAttribute(w + "color", "auto"))));
            var rows = tableRows.Select((row, ri) =>
                new XElement(w + "tr",
                    row.Select(cell => new XElement(w + "tc", DocxPara(w, cell ?? "", bold: ri == 0, sizeHalfPts: 20)))));
            bodyChildren.Add(new XElement(w + "tbl", tblPr, rows));
        }

        bodyChildren.Add(new XElement(w + "sectPr"));

        var docXml = new XDocument(new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(w + "document", new XAttribute(XNamespace.Xmlns + "w", w.NamespaceName),
                new XElement(w + "body", bodyChildren)));

        const string contentTypes = """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
            </Types>
            """;
        const string rootRels = """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>
            </Relationships>
            """;
        const string docRels = """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"/>
            """;

        using var fs = File.Create(full);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        WriteEntry(zip, "[Content_Types].xml", contentTypes);
        WriteEntry(zip, "_rels/.rels", rootRels);
        WriteEntry(zip, "word/_rels/document.xml.rels", docRels);
        WriteEntry(zip, "word/document.xml", docXml.Declaration + "\n" + docXml.ToString(SaveOptions.DisableFormatting));
    }

    public static void WriteXlsx(string path, string sheetName, IReadOnlyList<IReadOnlyList<string>> rows)
    {
        var full = Path.GetFullPath(path);
        EnsureParent(full);
        var safeSheet = Regex.Replace(string.IsNullOrWhiteSpace(sheetName) ? "Sheet1" : sheetName.Trim(), @"[:\\/?*\[\]]", "");
        if (safeSheet.Length > 31) safeSheet = safeSheet[..31];
        if (safeSheet.Length == 0) safeSheet = "Sheet1";

        XNamespace s = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var sheetRows = new List<XElement>(rows.Count);
        for (int r = 0; r < rows.Count; r++)
        {
            var cells = new List<XElement>(rows[r].Count);
            for (int c = 0; c < rows[r].Count; c++)
            {
                var cellRef = ColumnLetters(c) + (r + 1).ToString(CultureInfo.InvariantCulture);
                var val = rows[r][c] ?? "";
                if (val.StartsWith('=') && val.Length > 1)
                {
                    cells.Add(new XElement(s + "c", new XAttribute("r", cellRef),
                        new XElement(s + "f", val[1..])));
                }
                else if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var num) && double.IsFinite(num))
                {
                    cells.Add(new XElement(s + "c", new XAttribute("r", cellRef),
                        new XElement(s + "v", num.ToString(CultureInfo.InvariantCulture))));
                }
                else
                {
                    cells.Add(new XElement(s + "c", new XAttribute("r", cellRef), new XAttribute("t", "inlineStr"),
                        new XElement(s + "is", new XElement(s + "t", val))));
                }
            }
            sheetRows.Add(new XElement(s + "row", new XAttribute("r", r + 1), cells));
        }

        var sheetXml = new XDocument(new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(s + "worksheet", new XAttribute(XNamespace.Xmlns + "s", s.NamespaceName),
                new XElement(s + "sheetData", sheetRows)));
        // Clean namespace prefix so Excel sees default spreadsheetml namespace.
        sheetXml.Root!.ReplaceAttributes(new XAttribute("xmlns", s.NamespaceName));

        var wbXml = $$"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
              <sheets><sheet name="{{System.Security.SecurityElement.Escape(safeSheet)}}" sheetId="1" r:id="rId1"/></sheets>
            </workbook>
            """;
        const string contentTypes = """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.workbook.main+xml"/>
              <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
            </Types>
            """;
        const string rootRels = """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
            </Relationships>
            """;
        const string wbRels = """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
            </Relationships>
            """;

        using var fs = File.Create(full);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        WriteEntry(zip, "[Content_Types].xml", contentTypes);
        WriteEntry(zip, "_rels/.rels", rootRels);
        WriteEntry(zip, "xl/_rels/workbook.xml.rels", wbRels);
        WriteEntry(zip, "xl/workbook.xml", wbXml);
        WriteEntry(zip, "xl/worksheets/sheet1.xml", sheetXml.Declaration + "\n" + sheetXml.ToString(SaveOptions.DisableFormatting));
    }

    public static void WritePptx(string path, IReadOnlyList<(string Title, IReadOnlyList<string> Bullets)> slides)
    {
        var full = Path.GetFullPath(path);
        EnsureParent(full);
        if (slides.Count == 0) slides = new[] { ("Untitled", (IReadOnlyList<string>)Array.Empty<string>()) };

        var ctOverrides = new StringBuilder();
        var presRels = new StringBuilder();
        var sldIdLst = new StringBuilder();

        for (int i = 0; i < slides.Count; i++)
        {
            int n = i + 1;
            ctOverrides.AppendLine($"  <Override PartName=\"/ppt/slides/slide{n}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.presentationml.slide+xml\"/>");
            presRels.AppendLine($"  <Relationship Id=\"rId{n + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/slide\" Target=\"slides/slide{n}.xml\"/>");
            sldIdLst.AppendLine($"    <p:sldId id=\"{256 + i}\" r:id=\"rId{n + 1}\"/>");
        }

        var contentTypes = $$"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/ppt/presentation.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml"/>
              <Override PartName="/ppt/slideMasters/slideMaster1.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.slideMaster+xml"/>
              <Override PartName="/ppt/slideLayouts/slideLayout1.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.slideLayout+xml"/>
            {{ctOverrides}}</Types>
            """;

        const string rootRels = """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="ppt/presentation.xml"/>
            </Relationships>
            """;

        var presentationXml = $$"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <p:presentation xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships" xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main">
              <p:sldMasterIdLst><p:sldMasterId id="2147483648" r:id="rId1"/></p:sldMasterIdLst>
              <p:sldIdLst>
            {{sldIdLst}}  </p:sldIdLst>
              <p:sldSz cx="12192000" cy="6858000"/>
              <p:notesSz cx="6858000" cy="9144000"/>
            </p:presentation>
            """;

        var presentationRelsXml = $$"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideMaster" Target="slideMasters/slideMaster1.xml"/>
            {{presRels}}</Relationships>
            """;

        const string slideMasterXml = """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <p:sldMaster xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships" xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main">
              <p:cSld><p:spTree><p:nvGrpSpPr><p:cNvPr id="1" name=""/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr/></p:spTree></p:cSld>
              <p:clrMap bg1="lt1" tx1="dk1" bg2="lt2" tx2="dk2" accent1="accent1" accent2="accent2" accent3="accent3" accent4="accent4" accent5="accent5" accent6="accent6" hlink="hlink" folHlink="folHlink"/>
              <p:sldLayoutIdLst><p:sldLayoutId id="2147483649" r:id="rId1"/></p:sldLayoutIdLst>
            </p:sldMaster>
            """;
        const string slideMasterRels = """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideLayout" Target="../slideLayouts/slideLayout1.xml"/>
            </Relationships>
            """;
        const string slideLayoutXml = """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <p:sldLayout xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships" xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main" type="blank">
              <p:cSld><p:spTree><p:nvGrpSpPr><p:cNvPr id="1" name=""/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr/></p:spTree></p:cSld>
            </p:sldLayout>
            """;
        const string slideLayoutRels = """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideMaster" Target="../slideMasters/slideMaster1.xml"/>
            </Relationships>
            """;
        const string slideRels = """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideLayout" Target="../slideLayouts/slideLayout1.xml"/>
            </Relationships>
            """;

        using var fs = File.Create(full);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        WriteEntry(zip, "[Content_Types].xml", contentTypes);
        WriteEntry(zip, "_rels/.rels", rootRels);
        WriteEntry(zip, "ppt/presentation.xml", presentationXml);
        WriteEntry(zip, "ppt/_rels/presentation.xml.rels", presentationRelsXml);
        WriteEntry(zip, "ppt/slideMasters/slideMaster1.xml", slideMasterXml);
        WriteEntry(zip, "ppt/slideMasters/_rels/slideMaster1.xml.rels", slideMasterRels);
        WriteEntry(zip, "ppt/slideLayouts/slideLayout1.xml", slideLayoutXml);
        WriteEntry(zip, "ppt/slideLayouts/_rels/slideLayout1.xml.rels", slideLayoutRels);

        for (int i = 0; i < slides.Count; i++)
        {
            int n = i + 1;
            var (title, bullets) = slides[i];
            var bulletXml = new StringBuilder();
            foreach (var b in bullets)
                bulletXml.AppendLine($"<a:p><a:r><a:rPr lang=\"en-US\" sz=\"2000\"/><a:t>• {System.Security.SecurityElement.Escape(b)}</a:t></a:r></a:p>");
            if (bulletXml.Length == 0) bulletXml.AppendLine("<a:p><a:endParaRPr lang=\"en-US\"/></a:p>");

            var slideXml = $$"""
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <p:sld xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships" xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main">
                  <p:cSld>
                    <p:spTree>
                      <p:nvGrpSpPr><p:cNvPr id="1" name=""/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr>
                      <p:grpSpPr/>
                      <p:sp>
                        <p:nvSpPr><p:cNvPr id="2" name="Title"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr>
                        <p:spPr><a:xfrm><a:off x="685800" y="457200"/><a:ext cx="10820400" cy="1143000"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom></p:spPr>
                        <p:txBody><a:bodyPr/><a:lstStyle/><a:p><a:r><a:rPr lang="en-US" sz="3600" b="1"/><a:t>{{System.Security.SecurityElement.Escape(title)}}</a:t></a:r></a:p></p:txBody>
                      </p:sp>
                      <p:sp>
                        <p:nvSpPr><p:cNvPr id="3" name="Content"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr>
                        <p:spPr><a:xfrm><a:off x="685800" y="1828800"/><a:ext cx="10820400" cy="4343400"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom></p:spPr>
                        <p:txBody><a:bodyPr/><a:lstStyle/>{{bulletXml}}</p:txBody>
                      </p:sp>
                    </p:spTree>
                  </p:cSld>
                </p:sld>
                """;
            WriteEntry(zip, $"ppt/slides/slide{n}.xml", slideXml);
            WriteEntry(zip, $"ppt/slides/_rels/slide{n}.xml.rels", slideRels);
        }
    }

    private static XElement DocxPara(XNamespace w, string text, bool bold, int sizeHalfPts)
    {
        var rPr = new XElement(w + "rPr", new XElement(w + "sz", new XAttribute(w + "val", sizeHalfPts)));
        if (bold) rPr.Add(new XElement(w + "b"));
        return new XElement(w + "p", new XElement(w + "r", rPr, new XElement(w + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text)));
    }

    public static string ColumnLetters(int zeroBasedCol)
    {
        int n = zeroBasedCol + 1;
        var sb = new StringBuilder();
        while (n > 0)
        {
            n--;
            sb.Insert(0, (char)('A' + (n % 26)));
            n /= 26;
        }
        return sb.ToString();
    }

    private static void WriteEntry(ZipArchive zip, string entryPath, string content)
    {
        var entry = zip.CreateEntry(entryPath, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(content);
    }

    private static void EnsureParent(string fullPath)
    {
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
    }
}

/// <summary>
/// RFC-4180 CSV parser/formatter and Markdown table converter.
/// </summary>
public static class TableConverter
{
    public static IReadOnlyList<IReadOnlyList<string>> ParseCsv(string content)
    {
        var rows = new List<IReadOnlyList<string>>();
        if (string.IsNullOrEmpty(content)) return rows;
        var row = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < content.Length; i++)
        {
            char c = content[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < content.Length && content[i + 1] == '"') { field.Append('"'); i++; }
                    else inQuotes = false;
                }
                else field.Append(c);
            }
            else if (c == '"') inQuotes = true;
            else if (c == ',') { row.Add(field.ToString()); field.Clear(); }
            else if (c == '\r' || c == '\n')
            {
                if (c == '\r' && i + 1 < content.Length && content[i + 1] == '\n') i++;
                row.Add(field.ToString()); field.Clear();
                if (row.Count > 1 || row[0].Length > 0) rows.Add(row);
                row = new List<string>();
            }
            else field.Append(c);
        }
        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            if (row.Count > 1 || row[0].Length > 0) rows.Add(row);
        }
        return rows;
    }

    public static string ToCsv(IReadOnlyList<IReadOnlyList<string>> rows)
    {
        static string Esc(string s) => s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0
            ? "\"" + s.Replace("\"", "\"\"") + "\""
            : s;
        return string.Join("\n", rows.Select(r => string.Join(",", r.Select(c => Esc(c ?? "")))));
    }

    public static string ToMarkdownTable(IReadOnlyList<IReadOnlyList<string>> rows)
    {
        if (rows.Count == 0) return "(empty table)";
        int cols = rows.Max(r => r.Count);
        if (cols == 0) return "(empty table)";
        var sb = new StringBuilder();
        for (int r = 0; r < rows.Count; r++)
        {
            sb.Append('|');
            for (int c = 0; c < cols; c++)
            {
                var cell = (c < rows[r].Count ? rows[r][c] : "").Replace("\r", " ").Replace("\n", " ").Replace("|", "\\|");
                sb.Append(' ').Append(cell).Append(" |");
            }
            sb.AppendLine();
            if (r == 0)
            {
                sb.Append('|');
                for (int c = 0; c < cols; c++) sb.Append(" --- |");
                sb.AppendLine();
            }
        }
        return sb.ToString().TrimEnd();
    }
}

/// <summary>
/// Local Obsidian / Markdown vault search and daily-note appender.
/// </summary>
public static class VaultHelper
{
    private static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".obsidian", ".git", ".trash", "node_modules",
    };

    public static IReadOnlyList<VaultHit> SearchVault(string vaultDir, string query, int maxHits = 15)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<VaultHit>();
        var root = Path.GetFullPath(vaultDir);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"Vault directory not found: {root}");

        var hits = new List<VaultHit>();
        var q = query.Trim();
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0 && hits.Count < maxHits)
        {
            var cur = stack.Pop();
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(cur))
                {
                    if (!SkipDirs.Contains(Path.GetFileName(sub))) stack.Push(sub);
                }
                foreach (var file in Directory.EnumerateFiles(cur, "*.md"))
                {
                    int lineNo = 0;
                    foreach (var line in File.ReadLines(file))
                    {
                        lineNo++;
                        if (line.Contains(q, StringComparison.OrdinalIgnoreCase))
                        {
                            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                            var snip = line.Trim();
                            if (snip.Length > 140) snip = snip[..140] + "...";
                            hits.Add(new VaultHit(rel, lineNo, snip));
                            if (hits.Count >= maxHits) break;
                        }
                    }
                    if (hits.Count >= maxHits) break;
                }
            }
            catch { }
        }
        return hits;
    }

    public static string AppendDailyNote(string vaultDir, string text, DateOnly? date = null)
    {
        var root = Path.GetFullPath(vaultDir);
        Directory.CreateDirectory(root);
        var d = date ?? DateOnly.FromDateTime(DateTime.Now);
        var file = Path.Combine(root, $"{d:yyyy-MM-dd}.md");
        var utf8 = new UTF8Encoding(false);
        if (!File.Exists(file))
        {
            File.WriteAllText(file, $"---\ndate: {d:yyyy-MM-dd}\ntags: [daily]\n---\n\n# {d:yyyy-MM-dd}\n\n", utf8);
        }
        File.AppendAllText(file, $"- {DateTime.Now:HH:mm} {text.Trim()}\n", utf8);
        return file;
    }
}
