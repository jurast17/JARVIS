using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Native Track 5 Documentation &amp; Office Bridge:
/// 1. Zero-dependency OpenXML (.docx, .xlsx, .pptx) read/create via <see cref="OfficeReader"/> &amp; <see cref="OfficeWriter"/>.
/// 2. Running-only Microsoft Word / Excel / PowerPoint live COM automation (never launches Office).
/// 3. CSV/Markdown conversion, Obsidian vault search &amp; daily note appender, and LibreOffice PDF export.
/// </summary>
internal static class OfficeBridge
{
    private const int ContextTimeoutMs = 200;
    private const int WdExportFormatPdf = 17;
    private const int XlTypePdf = 0;
    private const int PpSaveAsPdf = 32;
    private const int PpLayoutText = 2;

    [DllImport("ole32.dll", CharSet = CharSet.Unicode)]
    private static extern int CLSIDFromProgID(string lpszProgID, out Guid pclsid);

    [DllImport("oleaut32.dll", PreserveSig = true)]
    private static extern int GetActiveObject(ref Guid rclsid, nint pvReserved, [MarshalAs(UnmanagedType.IUnknown)] out object ppunk);

    private static object? TryAttachRunning(string processName, string progId)
    {
        try
        {
            if (Process.GetProcessesByName(processName).Length == 0) return null;
            if (CLSIDFromProgID(progId, out var clsid) != 0) return null;
            if (GetActiveObject(ref clsid, nint.Zero, out var obj) == 0 && obj is not null)
                return obj;
        }
        catch { }
        return null;
    }

    private static void Release(object? o)
    {
        try { if (o is not null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); } catch { }
    }

    // -------------------------------------------------------------------------
    // Fast Live Context Readers for NativeBridge (strictly running-only)
    // -------------------------------------------------------------------------

    public static string? TryReadWordContext()
    {
        var task = Task.Run(() =>
        {
            object? appObj = null;
            try
            {
                appObj = TryAttachRunning("WINWORD", "Word.Application");
                if (appObj is null) return null;
                dynamic app = appObj;
                if ((int)app.Documents.Count == 0) return "Word open (no active document)";
                dynamic doc = app.ActiveDocument;
                string name = (string)doc.Name;
                int words = 0, pages = 0;
                try { words = Convert.ToInt32(doc.ComputeStatistics(0)); } catch { }
                try { pages = Convert.ToInt32(doc.ComputeStatistics(2)); } catch { }
                string sel = "";
                try
                {
                    sel = ((string?)app.Selection?.Text ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
                    if (sel.Length > 60) sel = sel[..60] + "...";
                }
                catch { }
                Release(doc);
                return $"Word doc: \"{name}\" ({words} words, {pages} pages){(sel.Length > 0 ? $" | Selection: \"{sel}\"" : "")}";
            }
            catch { return null; }
            finally { Release(appObj); }
        });
        return task.Wait(ContextTimeoutMs) ? task.Result : null;
    }

    public static string? TryReadExcelContext()
    {
        var task = Task.Run(() =>
        {
            object? appObj = null;
            try
            {
                appObj = TryAttachRunning("EXCEL", "Excel.Application");
                if (appObj is null) return null;
                dynamic app = appObj;
                if ((int)app.Workbooks.Count == 0) return "Excel open (no active workbook)";
                dynamic wb = app.ActiveWorkbook;
                dynamic ws = app.ActiveSheet;
                dynamic cell = app.ActiveCell;
                string wbName = (string)wb.Name;
                int sheets = Convert.ToInt32(wb.Sheets.Count);
                string wsName = (string)ws.Name;
                string used = "";
                try { used = (string)ws.UsedRange.Address(false, false); } catch { }
                string addr = "", formula = "";
                try { addr = (string)cell.Address(false, false); } catch { }
                try { formula = Convert.ToString(cell.Formula) ?? ""; } catch { }
                if (formula.Length > 60) formula = formula[..60] + "...";
                Release(cell); Release(ws); Release(wb);
                return $"Excel: \"{wbName}\" | Sheet: \"{wsName}\" ({sheets} total) | Used: {used} | Cell {addr}: \"{formula}\"";
            }
            catch { return null; }
            finally { Release(appObj); }
        });
        return task.Wait(ContextTimeoutMs) ? task.Result : null;
    }

    public static string? TryReadPowerPointContext()
    {
        var task = Task.Run(() =>
        {
            object? appObj = null;
            try
            {
                appObj = TryAttachRunning("POWERPNT", "PowerPoint.Application");
                if (appObj is null) return null;
                dynamic app = appObj;
                if ((int)app.Presentations.Count == 0) return "PowerPoint open (no active presentation)";
                dynamic pres = app.ActivePresentation;
                string name = (string)pres.Name;
                int count = Convert.ToInt32(pres.Slides.Count);
                int curIdx = 0;
                string title = "";
                try
                {
                    dynamic slide = app.ActiveWindow.View.Slide;
                    curIdx = Convert.ToInt32(slide.SlideIndex);
                    try { title = ((string?)slide.Shapes.Title.TextFrame.TextRange.Text ?? "").Replace('\r', ' ').Trim(); } catch { }
                    Release(slide);
                }
                catch { }
                Release(pres);
                return $"PowerPoint: \"{name}\" ({count} slides{(curIdx > 0 ? $", active #{curIdx}" : "")}{(title.Length > 0 ? $" \"{title}\"" : "")})";
            }
            catch { return null; }
            finally { Release(appObj); }
        });
        return task.Wait(ContextTimeoutMs) ? task.Result : null;
    }

    // -------------------------------------------------------------------------
    // Action Dispatcher
    // -------------------------------------------------------------------------

    public static Task<string> RunAsync(string action, string args, Front front, CancellationToken ct)
    {
        var act = (action ?? "").Trim().ToLowerInvariant();
        return act switch
        {
            "presets" => Task.FromResult("Office Actions: presets, docx_read, docx_create, xlsx_read, xlsx_create, pptx_read, pptx_create, csv_to_md, csv_to_xlsx, vault_search, vault_daily, word_read, word_insert, word_replace, word_export_pdf, excel_info, excel_read, excel_write, excel_export_pdf, ppt_info, ppt_add_slide, ppt_export_pdf, office_pdf"),
            "docx_read" => Task.FromResult(RunDocxRead(args)),
            "docx_create" => Task.FromResult(RunDocxCreate(args)),
            "xlsx_read" => Task.FromResult(RunXlsxRead(args)),
            "xlsx_create" => Task.FromResult(RunXlsxCreate(args)),
            "pptx_read" => Task.FromResult(RunPptxRead(args)),
            "pptx_create" => Task.FromResult(RunPptxCreate(args)),
            "csv_to_md" => Task.FromResult(RunCsvToMd(args)),
            "csv_to_xlsx" => Task.FromResult(RunCsvToXlsx(args)),
            "vault_search" => Task.FromResult(RunVaultSearch(args)),
            "vault_daily" => Task.FromResult(RunVaultDaily(args)),
            "word_read" => Task.Run(() => RunWordRead(args), ct),
            "word_insert" => Task.Run(() => RunWordInsert(args), ct),
            "word_replace" => Task.Run(() => RunWordReplace(args), ct),
            "word_export_pdf" => Task.Run(() => RunWordExportPdf(args), ct),
            "excel_info" => Task.Run(RunExcelInfo, ct),
            "excel_read" => Task.Run(() => RunExcelRead(args), ct),
            "excel_write" => Task.Run(() => RunExcelWrite(args), ct),
            "excel_export_pdf" => Task.Run(() => RunExcelExportPdf(args), ct),
            "ppt_info" => Task.Run(RunPptInfo, ct),
            "ppt_add_slide" => Task.Run(() => RunPptAddSlide(args), ct),
            "ppt_export_pdf" => Task.Run(() => RunPptExportPdf(args), ct),
            "office_pdf" => RunLibreOfficePdfAsync(args, ct),
            _ => throw new Miss($"Unknown office action '{act}'."),
        };
    }

    // -------------------------------------------------------------------------
    // Zero-Dependency OpenXML / CSV / Obsidian Actions
    // -------------------------------------------------------------------------

    private static string RunDocxRead(string args)
    {
        var map = ParseMap(args);
        var path = RequireFile(map, "docx_read");
        var sum = OfficeReader.ReadDocx(path);
        return $"DOCX {Path.GetFileName(path)} ({sum.Paragraphs} paras, {sum.Words} words, {sum.Tables} tables):\n{sum.Preview}";
    }

    private static string RunDocxCreate(string args)
    {
        var map = ParseMap(args);
        var outPath = RequireOut(map, "jarvis_doc.docx");
        var title = map.TryGetValue("title", out var t) ? t : "";
        var body = (map.TryGetValue("body", out var b) ? b : "").Replace("\\n", "\n");
        var paras = body.Split('\n').ToList();
        IReadOnlyList<IReadOnlyList<string>>? tableRows = null;
        if (map.TryGetValue("table", out var tblRaw) && !string.IsNullOrWhiteSpace(tblRaw))
            tableRows = ParseInlineRows(tblRaw);
        UndoBridge.SnapshotBeforeWrite("office", $"Write {Path.GetFileName(outPath)}", outPath);
        OfficeWriter.WriteDocx(outPath, title, paras, tableRows);
        return $"Created DOCX -> {outPath}";
    }

    private static string RunXlsxRead(string args)
    {
        var map = ParseMap(args);
        var path = RequireFile(map, "xlsx_read");
        map.TryGetValue("sheet", out var sheet);
        var sum = OfficeReader.ReadXlsx(path, sheet);
        return $"XLSX {Path.GetFileName(path)} | Sheets: [{string.Join(", ", sum.Sheets)}] | Active: {sum.ActiveSheet} ({sum.Rows.Count} rows)\n{sum.Preview}";
    }

    private static string RunXlsxCreate(string args)
    {
        var map = ParseMap(args);
        var outPath = RequireOut(map, "jarvis_sheet.xlsx");
        var sheet = map.TryGetValue("sheet", out var s) && !string.IsNullOrWhiteSpace(s) ? s : "Sheet1";
        IReadOnlyList<IReadOnlyList<string>> rows;
        if (map.TryGetValue("csv_path", out var csvPath) && File.Exists(Environment.ExpandEnvironmentVariables(csvPath)))
            rows = TableConverter.ParseCsv(File.ReadAllText(Environment.ExpandEnvironmentVariables(csvPath)));
        else if (map.TryGetValue("rows", out var rowsRaw) && !string.IsNullOrWhiteSpace(rowsRaw))
            rows = ParseInlineRows(rowsRaw);
        else
            throw new Miss("xlsx_create requires rows=\"H1,H2;v1,v2\" or csv_path=<file.csv>.");
        UndoBridge.SnapshotBeforeWrite("office", $"Write {Path.GetFileName(outPath)}", outPath);
        OfficeWriter.WriteXlsx(outPath, sheet, rows);
        return $"Created XLSX ({rows.Count} rows, sheet '{sheet}') -> {outPath}";
    }

    private static string RunPptxRead(string args)
    {
        var map = ParseMap(args);
        var path = RequireFile(map, "pptx_read");
        var sum = OfficeReader.ReadPptx(path);
        return $"PPTX {Path.GetFileName(path)} ({sum.SlideCount} slides):\n{sum.Preview}";
    }

    private static string RunPptxCreate(string args)
    {
        var map = ParseMap(args);
        var outPath = RequireOut(map, "jarvis_deck.pptx");
        if (!map.TryGetValue("slides", out var raw) || string.IsNullOrWhiteSpace(raw))
            throw new Miss("pptx_create requires slides=\"Title 1|Bullet A;Bullet B||Title 2|Bullet C\".");
        var slides = new List<(string Title, IReadOnlyList<string> Bullets)>();
        foreach (var block in raw.Split("||", StringSplitOptions.RemoveEmptyEntries))
        {
            var bar = block.IndexOf('|');
            if (bar < 0) slides.Add((block.Trim(), Array.Empty<string>()));
            else
            {
                var t = block[..bar].Trim();
                var bullets = block[(bar + 1)..].Split(';', StringSplitOptions.RemoveEmptyEntries).Select(b => b.Trim()).ToList();
                slides.Add((t, bullets));
            }
        }
        UndoBridge.SnapshotBeforeWrite("office", $"Write {Path.GetFileName(outPath)}", outPath);
        OfficeWriter.WritePptx(outPath, slides);
        return $"Created PPTX ({slides.Count} slides) -> {outPath}";
    }

    private static string RunCsvToMd(string args)
    {
        var map = ParseMap(args);
        var path = RequireFile(map, "csv_to_md");
        var rows = TableConverter.ParseCsv(File.ReadAllText(path));
        return TableConverter.ToMarkdownTable(rows.Take(100).ToList());
    }

    private static string RunCsvToXlsx(string args)
    {
        var map = ParseMap(args);
        var path = RequireFile(map, "csv_to_xlsx");
        var rows = TableConverter.ParseCsv(File.ReadAllText(path));
        var outPath = map.TryGetValue("out", out var o) && !string.IsNullOrWhiteSpace(o)
            ? Path.GetFullPath(Environment.ExpandEnvironmentVariables(o))
            : Path.ChangeExtension(path, ".xlsx");
        OfficeWriter.WriteXlsx(outPath, Path.GetFileNameWithoutExtension(path), rows);
        return $"Converted CSV ({rows.Count} rows) -> {outPath}";
    }

    private static string RunVaultSearch(string args)
    {
        var map = ParseMap(args);
        if (!map.TryGetValue("path", out var p) || string.IsNullOrWhiteSpace(p))
            throw new Miss("vault_search requires path=<vaultDir> query=<text>.");
        if (!map.TryGetValue("query", out var q) || string.IsNullOrWhiteSpace(q))
            throw new Miss("vault_search requires query=<text>.");
        var hits = VaultHelper.SearchVault(Environment.ExpandEnvironmentVariables(p), q);
        if (hits.Count == 0) return $"No matches for '{q}'.";
        return $"Found {hits.Count} match(es):\n" + string.Join("\n", hits.Select(h => $"- {h.RelativePath}:{h.Line}: {h.Snippet}"));
    }

    private static string RunVaultDaily(string args)
    {
        var map = ParseMap(args);
        if (!map.TryGetValue("path", out var p) || string.IsNullOrWhiteSpace(p))
            throw new Miss("vault_daily requires path=<vaultDir> text=\"...\".");
        if (!map.TryGetValue("text", out var t) || string.IsNullOrWhiteSpace(t))
            throw new Miss("vault_daily requires text=\"...\".");
        var file = VaultHelper.AppendDailyNote(Environment.ExpandEnvironmentVariables(p), t);
        return $"Appended to daily note -> {file}";
    }

    // -------------------------------------------------------------------------
    // Running-Only Live Microsoft Word / Excel / PowerPoint COM Automation
    // -------------------------------------------------------------------------

    private static string RunWordRead(string args)
    {
        object? appObj = null;
        try
        {
            appObj = TryAttachRunning("WINWORD", "Word.Application")
                ?? throw new Miss("Microsoft Word is not running. Use apptool office docx_read path=<file.docx> instead.");
            dynamic app = appObj;
            if ((int)app.Documents.Count == 0) throw new Miss("No open Word document.");
            dynamic doc = app.ActiveDocument;
            string name = (string)doc.Name;
            string text = ((string?)doc.Content.Text ?? "").Replace('\r', '\n');
            if (text.Length > 6000) text = text[..6000] + "\n... (truncated)";
            Release(doc);
            return $"Word '{name}':\n{text}";
        }
        finally { Release(appObj); }
    }

    private static string RunWordInsert(string args)
    {
        var map = ParseMap(args);
        if (!map.TryGetValue("text", out var text) || string.IsNullOrEmpty(text))
            throw new Miss("word_insert requires text=\"...\".");
        text = text.Replace("\\n", "\r");
        bool atEnd = map.TryGetValue("at", out var at) && at.Equals("end", StringComparison.OrdinalIgnoreCase);

        object? appObj = null;
        try
        {
            appObj = TryAttachRunning("WINWORD", "Word.Application")
                ?? throw new Miss("Microsoft Word is not running.");
            dynamic app = appObj;
            if ((int)app.Documents.Count == 0) throw new Miss("No open Word document.");
            if (atEnd)
            {
                dynamic rng = app.ActiveDocument.Content;
                rng.InsertAfter(text);
                Release(rng);
            }
            else
            {
                dynamic sel = app.Selection;
                sel.TypeText(text);
                Release(sel);
            }
            return $"Inserted text into Word ({(atEnd ? "end of document" : "at cursor")}).";
        }
        finally { Release(appObj); }
    }

    private static string RunWordReplace(string args)
    {
        var map = ParseMap(args);
        if (!map.TryGetValue("find", out var find) || string.IsNullOrEmpty(find))
            throw new Miss("word_replace requires find=\"old\" replace=\"new\".");
        var replace = map.TryGetValue("replace", out var r) ? r : "";

        object? appObj = null;
        try
        {
            appObj = TryAttachRunning("WINWORD", "Word.Application")
                ?? throw new Miss("Microsoft Word is not running.");
            dynamic app = appObj;
            if ((int)app.Documents.Count == 0) throw new Miss("No open Word document.");
            dynamic findObj = app.ActiveDocument.Content.Find;
            findObj.ClearFormatting();
            findObj.Replacement.ClearFormatting();
            // wdReplaceAll = 2
            bool ok = findObj.Execute(find, false, false, false, false, false, true, 1, false, replace, 2);
            Release(findObj);
            return ok ? $"Replaced occurrences of \"{find}\" with \"{replace}\"." : $"No occurrences of \"{find}\" found.";
        }
        finally { Release(appObj); }
    }

    private static string RunWordExportPdf(string args)
    {
        var map = ParseMap(args);
        var outPath = RequireOut(map, "word_export.pdf");
        object? appObj = null;
        try
        {
            appObj = TryAttachRunning("WINWORD", "Word.Application")
                ?? throw new Miss("Microsoft Word is not running.");
            dynamic app = appObj;
            if ((int)app.Documents.Count == 0) throw new Miss("No open Word document.");
            dynamic doc = app.ActiveDocument;
            doc.ExportAsFixedFormat(outPath, WdExportFormatPdf);
            Release(doc);
            return $"Exported Word PDF -> {outPath}";
        }
        finally { Release(appObj); }
    }

    private static string RunExcelInfo()
    {
        object? appObj = null;
        try
        {
            appObj = TryAttachRunning("EXCEL", "Excel.Application")
                ?? throw new Miss("Microsoft Excel is not running. Use apptool office xlsx_read path=<file.xlsx> instead.");
            dynamic app = appObj;
            if ((int)app.Workbooks.Count == 0) throw new Miss("No open Excel workbook.");
            dynamic wb = app.ActiveWorkbook;
            var names = new List<string>();
            int count = Convert.ToInt32(wb.Sheets.Count);
            for (int i = 1; i <= count; i++)
            {
                dynamic sh = wb.Sheets.Item(i);
                names.Add((string)sh.Name);
                Release(sh);
            }
            string active = (string)app.ActiveSheet.Name;
            string used = (string)app.ActiveSheet.UsedRange.Address(false, false);
            string cell = (string)app.ActiveCell.Address(false, false);
            string wbName = (string)wb.Name;
            Release(wb);
            return $"Excel '{wbName}' | Active: '{active}' | Used: {used} | Cell: {cell} | Sheets: [{string.Join(", ", names)}]";
        }
        finally { Release(appObj); }
    }

    private static string RunExcelRead(string args)
    {
        var map = ParseMap(args);
        var rangeRef = map.TryGetValue("range", out var r) && !string.IsNullOrWhiteSpace(r) ? r : "A1:H20";
        object? appObj = null;
        try
        {
            appObj = TryAttachRunning("EXCEL", "Excel.Application")
                ?? throw new Miss("Microsoft Excel is not running.");
            dynamic app = appObj;
            if ((int)app.Workbooks.Count == 0) throw new Miss("No open Excel workbook.");
            dynamic ws = map.TryGetValue("sheet", out var shName) && !string.IsNullOrWhiteSpace(shName)
                ? app.ActiveWorkbook.Sheets.Item(shName)
                : app.ActiveSheet;
            dynamic rng = ws.Range(rangeRef);
            object? val = rng.Value2;
            var rows = new List<IReadOnlyList<string>>();
            if (val is object[,] arr)
            {
                int r0 = arr.GetLowerBound(0), r1 = arr.GetUpperBound(0);
                int c0 = arr.GetLowerBound(1), c1 = arr.GetUpperBound(1);
                for (int i = r0; i <= r1; i++)
                {
                    var row = new List<string>();
                    for (int j = c0; j <= c1; j++) row.Add(Convert.ToString(arr[i, j]) ?? "");
                    rows.Add(row);
                }
            }
            else rows.Add(new[] { Convert.ToString(val) ?? "" });
            Release(rng); Release(ws);
            return $"Excel {rangeRef}:\n" + TableConverter.ToMarkdownTable(rows);
        }
        finally { Release(appObj); }
    }

    private static string RunExcelWrite(string args)
    {
        var map = ParseMap(args);
        var startCell = map.TryGetValue("cell", out var c) && !string.IsNullOrWhiteSpace(c) ? c.Trim().ToUpperInvariant() : "A1";
        object? appObj = null;
        try
        {
            appObj = TryAttachRunning("EXCEL", "Excel.Application")
                ?? throw new Miss("Microsoft Excel is not running.");
            dynamic app = appObj;
            if ((int)app.Workbooks.Count == 0) throw new Miss("No open Excel workbook.");
            dynamic ws = map.TryGetValue("sheet", out var shName) && !string.IsNullOrWhiteSpace(shName)
                ? app.ActiveWorkbook.Sheets.Item(shName)
                : app.ActiveSheet;

            if (map.TryGetValue("rows", out var rowsRaw) && !string.IsNullOrWhiteSpace(rowsRaw))
            {
                var rows = ParseInlineRows(rowsRaw);
                dynamic anchor = ws.Range(startCell);
                int baseRow = Convert.ToInt32(anchor.Row);
                int baseCol = Convert.ToInt32(anchor.Column);
                Release(anchor);
                for (int r = 0; r < rows.Count; r++)
                {
                    for (int col = 0; col < rows[r].Count; col++)
                    {
                        dynamic target = ws.Cells.Item(baseRow + r, baseCol + col);
                        var v = rows[r][col];
                        if (v.StartsWith('=')) target.Formula = v;
                        else target.Value = v;
                        Release(target);
                    }
                }
                Release(ws);
                return $"Wrote {rows.Count} row(s) starting at {startCell}.";
            }

            if (!map.TryGetValue("value", out var single))
                throw new Miss("excel_write requires cell=A1 value=\"...\" or rows=\"...\".");
            dynamic cell = ws.Range(startCell);
            if (single.StartsWith('=')) cell.Formula = single;
            else cell.Value = single;
            Release(cell); Release(ws);
            return $"Set Excel {startCell} = \"{single}\".";
        }
        finally { Release(appObj); }
    }

    private static string RunExcelExportPdf(string args)
    {
        var map = ParseMap(args);
        var outPath = RequireOut(map, "excel_export.pdf");
        object? appObj = null;
        try
        {
            appObj = TryAttachRunning("EXCEL", "Excel.Application")
                ?? throw new Miss("Microsoft Excel is not running.");
            dynamic app = appObj;
            if ((int)app.Workbooks.Count == 0) throw new Miss("No open Excel workbook.");
            dynamic wb = app.ActiveWorkbook;
            wb.ExportAsFixedFormat(XlTypePdf, outPath);
            Release(wb);
            return $"Exported Excel PDF -> {outPath}";
        }
        finally { Release(appObj); }
    }

    private static string RunPptInfo()
    {
        object? appObj = null;
        try
        {
            appObj = TryAttachRunning("POWERPNT", "PowerPoint.Application")
                ?? throw new Miss("Microsoft PowerPoint is not running. Use apptool office pptx_read path=<file.pptx> instead.");
            dynamic app = appObj;
            if ((int)app.Presentations.Count == 0) throw new Miss("No open PowerPoint presentation.");
            dynamic pres = app.ActivePresentation;
            int count = Convert.ToInt32(pres.Slides.Count);
            var lines = new List<string> { $"PowerPoint '{(string)pres.Name}' ({count} slides):" };
            for (int i = 1; i <= count && i <= 40; i++)
            {
                dynamic sl = pres.Slides.Item(i);
                string title = "";
                try { title = ((string?)sl.Shapes.Title.TextFrame.TextRange.Text ?? "").Replace('\r', ' ').Trim(); } catch { }
                lines.Add($"  Slide {i}: {(title.Length > 0 ? title : "(untitled)")}");
                Release(sl);
            }
            Release(pres);
            return string.Join("\n", lines);
        }
        finally { Release(appObj); }
    }

    private static string RunPptAddSlide(string args)
    {
        var map = ParseMap(args);
        var title = map.TryGetValue("title", out var t) ? t : "New Slide";
        var bullets = map.TryGetValue("bullets", out var b)
            ? b.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToList()
            : new List<string>();

        object? appObj = null;
        try
        {
            appObj = TryAttachRunning("POWERPNT", "PowerPoint.Application")
                ?? throw new Miss("Microsoft PowerPoint is not running.");
            dynamic app = appObj;
            if ((int)app.Presentations.Count == 0) throw new Miss("No open PowerPoint presentation.");
            dynamic pres = app.ActivePresentation;
            int nextIdx = Convert.ToInt32(pres.Slides.Count) + 1;
            dynamic slide = pres.Slides.Add(nextIdx, PpLayoutText);
            try { slide.Shapes.Title.TextFrame.TextRange.Text = title; } catch { }
            if (bullets.Count > 0)
            {
                try { slide.Shapes.Placeholders.Item(2).TextFrame.TextRange.Text = string.Join("\r", bullets); } catch { }
            }
            Release(slide); Release(pres);
            return $"Added slide #{nextIdx} ('{title}') to PowerPoint.";
        }
        finally { Release(appObj); }
    }

    private static string RunPptExportPdf(string args)
    {
        var map = ParseMap(args);
        var outPath = RequireOut(map, "slides_export.pdf");
        object? appObj = null;
        try
        {
            appObj = TryAttachRunning("POWERPNT", "PowerPoint.Application")
                ?? throw new Miss("Microsoft PowerPoint is not running.");
            dynamic app = appObj;
            if ((int)app.Presentations.Count == 0) throw new Miss("No open PowerPoint presentation.");
            dynamic pres = app.ActivePresentation;
            // SaveAs with ppSaveAsPDF=32 avoids ExportAsFixedFormat null PrintRange COM crash.
            pres.SaveAs(outPath, PpSaveAsPdf);
            Release(pres);
            return $"Exported PowerPoint PDF -> {outPath}";
        }
        finally { Release(appObj); }
    }

    private static async Task<string> RunLibreOfficePdfAsync(string args, CancellationToken ct)
    {
        var map = ParseMap(args);
        var input = RequireFile(map, "office_pdf");
        var soffice = FindLibreOffice()
            ?? throw new Miss("LibreOffice soffice.exe was not found. If Word/Excel/PowerPoint is open, use word_export_pdf / excel_export_pdf / ppt_export_pdf instead.");
        var outDir = map.TryGetValue("outdir", out var od) && !string.IsNullOrWhiteSpace(od)
            ? Path.GetFullPath(Environment.ExpandEnvironmentVariables(od))
            : Path.GetDirectoryName(input) ?? ".";
        Directory.CreateDirectory(outDir);

        var psi = new ProcessStartInfo
        {
            FileName = soffice,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("--headless");
        psi.ArgumentList.Add("--convert-to");
        psi.ArgumentList.Add("pdf");
        psi.ArgumentList.Add("--outdir");
        psi.ArgumentList.Add(outDir);
        psi.ArgumentList.Add(input);
        using var proc = Process.Start(psi) ?? throw new Miss("Could not start LibreOffice.");
        var oT = proc.StandardOutput.ReadToEndAsync();
        var eT = proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync(ct);
        var _ = await oT;
        var err = await eT;
        if (proc.ExitCode != 0) throw new Miss($"LibreOffice PDF export failed: {err.Trim()}");
        return $"Converted to PDF -> {Path.Combine(outDir, Path.GetFileNameWithoutExtension(input) + ".pdf")}";
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static string? FindLibreOffice()
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim(), "soffice.exe");
                if (File.Exists(p)) return p;
            }
            catch { }
        }
        const string def = @"C:\Program Files\LibreOffice\program\soffice.exe";
        return File.Exists(def) ? def : null;
    }

    private static List<IReadOnlyList<string>> ParseInlineRows(string raw) =>
        raw.Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(r => (IReadOnlyList<string>)(TableConverter.ParseCsv(r).FirstOrDefault()?.ToList() ?? new List<string>()))
            .Where(r => r.Count > 0)
            .ToList();

    private static Dictionary<string, string> ParseMap(string args)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tok in PhotoGradeSpec.Tokenize(args ?? ""))
        {
            var eq = tok.IndexOf('=');
            if (eq <= 0) { map.TryAdd("value", tok.Trim('"', '\'')); continue; }
            map[tok[..eq].Trim().ToLowerInvariant()] = tok[(eq + 1)..].Trim().Trim('"', '\'');
        }
        return map;
    }

    private static string RequireFile(Dictionary<string, string> map, string action)
    {
        if (!map.TryGetValue("path", out var p) || string.IsNullOrWhiteSpace(p))
            throw new Miss($"{action} requires path=<file>.");
        p = Path.GetFullPath(Environment.ExpandEnvironmentVariables(p));
        if (!File.Exists(p)) throw new Miss($"File not found: {p}");
        return p;
    }

    private static string RequireOut(Dictionary<string, string> map, string defaultName)
    {
        var raw = map.TryGetValue("out", out var o) && !string.IsNullOrWhiteSpace(o)
            ? o
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), defaultName);
        var full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(raw));
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        return full;
    }
}
