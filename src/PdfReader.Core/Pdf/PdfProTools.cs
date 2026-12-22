using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Jint;
using Jint.Native;
using Jint.Runtime;

namespace PdfReader.Core.Pdf;

// ====================================================================== accessibility

public sealed class AccessibilityIssue
{
    public string Code { get; init; } = "";
    public string Severity { get; init; } = "Warning";
    public string Message { get; init; } = "";
}

public sealed class AccessibilityReport
{
    public string Path { get; set; } = "";
    public bool Tagged { get; set; }
    public bool HasLanguage { get; set; }
    public string Language { get; set; } = "";
    public bool HasTitle { get; set; }
    public string Title { get; set; } = "";
    public bool DisplayDocTitle { get; set; }
    public bool HasStructTree { get; set; }
    public bool ParentTreeValid { get; set; }
    public int PageCount { get; set; }
    public int PagesTagged { get; set; }
    public int StructureElements { get; set; }
    public int FigureCount { get; set; }
    public int FiguresWithoutAlt { get; set; }
    public int HeadingCount { get; set; }
    public int MarkedContentRefs { get; set; }
    public int Score { get; set; }
    public List<AccessibilityIssue> Issues { get; } = new();
    public int ErrorCount => Issues.Count(i => i.Severity == "Error");
    public int WarningCount => Issues.Count(i => i.Severity == "Warning");
    public bool Conforms => ErrorCount == 0;
    public string Summary => Conforms
        ? $"Accessible structure found (score {Score}/100, {WarningCount} warning(s))."
        : $"{ErrorCount} accessibility error(s), {WarningCount} warning(s); score {Score}/100.";
}

/// <summary>Heuristic accessibility (tag/PDF-UA oriented) audit of a PDF's logical structure.</summary>
public static class AccessibilityAudit
{
    public static AccessibilityReport Audit(string path, string? password = null) => Audit(PdfFile.Load(path, password), path);

    public static AccessibilityReport Audit(PdfFile file, string path = "")
    {
        var r = new AccessibilityReport { Path = path };
        file.LoadAllObjects();
        var cat = file.Catalog;
        if (cat is null) { Add(r, "CATALOG", "Error", "The document has no catalog."); return Finish(r); }
        var pages = file.GetPages();
        r.PageCount = pages.Count;

        r.Language = (file.Resolve(cat["Lang"]) as PdfStr)?.Text ?? "";
        r.HasLanguage = !string.IsNullOrWhiteSpace(r.Language);
        if (!r.HasLanguage) Add(r, "LANG", "Error", "The document language (/Lang) is not set.");

        var info = file.Info;
        r.Title = info is not null ? (file.Resolve(info["Title"]) as PdfStr)?.Text ?? "" : "";
        r.HasTitle = !string.IsNullOrWhiteSpace(r.Title);
        if (!r.HasTitle) Add(r, "TITLE", "Error", "The document title is missing from the information dictionary.");

        var vp = file.Resolve(cat["ViewerPreferences"]) as PdfDict;
        r.DisplayDocTitle = vp is not null && file.Resolve(vp["DisplayDocTitle"]) is PdfBool dt && dt.Value;
        if (!r.DisplayDocTitle) Add(r, "DISPLAY_TITLE", "Warning", "ViewerPreferences /DisplayDocTitle is not enabled, so viewers may show the file name.");

        var markInfo = file.Resolve(cat["MarkInfo"]) as PdfDict;
        bool marked = markInfo is not null && file.Resolve(markInfo["Marked"]) is PdfBool mb && mb.Value;
        var root = file.Resolve(cat["StructTreeRoot"]) as PdfDict;
        r.HasStructTree = root is not null;
        r.Tagged = marked && root is not null;
        if (!r.Tagged)
        {
            Add(r, "TAGGED", "Error", root is null
                ? "The document has no structure tree, so it is untagged."
                : "MarkInfo /Marked is not true, so the structure tree is not exposed to assistive technology.");
        }

        var parentTreeArrays = new Dictionary<int, PdfArray>();
        if (root is not null)
        {
            var pt = file.Resolve(root["ParentTree"]) as PdfDict;
            if (pt is not null) CollectNumberTree(file, pt, parentTreeArrays);
            r.ParentTreeValid = parentTreeArrays.Count > 0;
            if (!r.ParentTreeValid) Add(r, "PARENT_TREE", "Warning", "The structure tree has no readable ParentTree mapping marked content to elements.");

            var visited = new HashSet<int>();
            WalkStructure(file, root["K"], r, visited, depth: 0);
            if (r.StructureElements == 0) Add(r, "STRUCT_EMPTY", "Error", "The structure tree contains no structure elements.");
        }

        int pagesWithKey = 0, pagesResolved = 0, validRefs = 0;
        foreach (var page in pages)
        {
            var sp = page["StructParents"];
            if (sp is not PdfNum spn) continue;
            pagesWithKey++;
            int key = (int)Math.Round(spn.Value);
            if (parentTreeArrays.TryGetValue(key, out var arr))
            {
                pagesResolved++;
                foreach (var refItem in arr.Items)
                {
                    if (refItem is not PdfRef er) continue;
                    var el = file.Resolve(er) as PdfDict;
                    if (el is null) continue;
                    var k = el["K"];
                    if (k is PdfNum || k is PdfArray)
                    {
                        validRefs++;
                        break;
                    }
                }
            }
        }
        r.PagesTagged = pagesResolved;
        r.MarkedContentRefs = validRefs;
        if (r.HasStructTree)
        {
            if (pagesWithKey == 0 && pages.Count > 0) Add(r, "PAGE_TAG", "Error", "No page carries a /StructParents key, so page content is not connected to the structure tree.");
            else if (pagesWithKey < pages.Count) Add(r, "PAGE_TAG", "Warning", $"{pages.Count - pagesWithKey} of {pages.Count} pages have no /StructParents key.");
            if (pagesWithKey > 0 && pagesResolved < pagesWithKey) Add(r, "PARENT_TREE", "Warning", $"{pagesWithKey - pagesResolved} page structure parent(s) could not be resolved in the ParentTree.");
            if (validRefs == 0) Add(r, "MARKED_CONTENT", "Warning", "No marked-content reference could be resolved through the ParentTree.");
        }

        if (r.FigureCount > 0)
        {
            int missing = r.FiguresWithoutAlt;
            if (missing > 0) Add(r, "ALT_TEXT", "Error", $"{missing} of {r.FigureCount} figure(s) have no alternate text (/Alt).");
            else Add(r, "ALT_TEXT", "Info", $"All {r.FigureCount} figure(s) provide alternate text.");
        }
        if (r.HeadingCount == 0 && r.Tagged) Add(r, "HEADINGS", "Warning", "No headings (/H, /H1../H6) were found in the structure tree.");

        return Finish(r);
    }

    private static void CollectNumberTree(PdfFile file, PdfDict node, Dictionary<int, PdfArray> into, int depth = 0)
    {
        if (depth > 12) return;
        if (file.Resolve(node["Nums"]) is PdfArray nums)
        {
            for (int i = 0; i + 1 < nums.Count; i += 2)
            {
                if (nums[i] is not PdfNum key || nums[i + 1] is null) continue;
                if (file.Resolve(nums[i + 1]) is PdfArray arr) into[(int)Math.Round(key.Value)] = arr;
            }
        }
        if (file.Resolve(node["Kids"]) is PdfArray kids)
            foreach (var kid in kids.Items)
                if (file.Resolve(kid) is PdfDict kd) CollectNumberTree(file, kd, into, depth + 1);
    }

    private static void WalkStructure(PdfFile file, PdfObj? k, AccessibilityReport r, HashSet<int> visited, int depth)
    {
        if (k is null || depth > 64) return;
        k = file.Resolve(k) ?? k;
        if (k is PdfArray arr)
        {
            foreach (var item in arr.Items) WalkStructure(file, item, r, visited, depth + 1);
            return;
        }
        if (k is PdfDict d)
        {
            if (d["S"] is PdfName sName)
            {
                string s = sName.Value;
                string id = (d["ID"] as PdfStr)?.Text ?? "";
                if (id.Length > 0 && !visited.Add(id.GetHashCode())) return;
                r.StructureElements++;
                if (s == "Figure")
                {
                    r.FigureCount++;
                    string alt = (d["Alt"] as PdfStr)?.Text ?? "";
                    if (string.IsNullOrWhiteSpace(alt) && !(d["ActualText"] is PdfStr)) r.FiguresWithoutAlt++;
                }
                if (s == "H" || (s.Length == 2 && s[0] == 'H' && s[1] >= '1' && s[1] <= '6')) r.HeadingCount++;
            }
            // Resolve /K via the owning reference where possible; recursion is depth-limited.
            if (d["K"] is { } inner) WalkStructure(file, inner, r, visited, depth + 1);
        }
    }

    private static void Add(AccessibilityReport r, string code, string severity, string message)
        => r.Issues.Add(new AccessibilityIssue { Code = code, Severity = severity, Message = message });

    private static AccessibilityReport Finish(AccessibilityReport r)
    {
        int score = 0;
        if (r.Tagged) score += 20;
        if (r.HasLanguage) score += 10;
        if (r.HasTitle) score += 10;
        if (r.DisplayDocTitle) score += 10;
        if (r.PageCount > 0) score += (int)Math.Round(15.0 * r.PagesTagged / r.PageCount);
        else score += 15;
        if (r.FigureCount == 0) score += 20;
        else score += (int)Math.Round(20.0 * (r.FigureCount - r.FiguresWithoutAlt) / r.FigureCount);
        score += r.HeadingCount > 0 ? 10 : (r.Tagged ? 0 : 0);
        if (!r.Tagged) score = Math.Min(score, 60);
        r.Score = Math.Clamp(score, 0, 100);
        return r;
    }
}

// ====================================================================== compare

public sealed class CompareTextChange
{
    public int PageIndex { get; init; }
    public string Kind { get; init; } = "Removed"; // Removed (only in A) or Added (only in B)
    public string Text { get; init; } = "";
}

public sealed class ComparePageResult
{
    public int PageIndex { get; init; }
    public bool OnlyInA { get; set; }
    public bool OnlyInB { get; set; }
    public double Similarity { get; set; }
    public double PixelDifference { get; set; }
    public bool VisuallyDifferent { get; set; }
    public int TextChanges { get; set; }
    public string? TextA { get; set; }
    public string? TextB { get; set; }
}

public sealed class ComparisonReport
{
    public string PathA { get; set; } = "";
    public string PathB { get; set; } = "";
    public int PagesA { get; set; }
    public int PagesB { get; set; }
    public int PagesCompared { get; set; }
    public int DifferingPages { get; set; }
    public double OverallSimilarity { get; set; }
    public bool Visual { get; set; }
    public List<ComparePageResult> Pages { get; } = new();
    public List<CompareTextChange> TextChanges { get; } = new();
    public bool Identical => PagesA == PagesB && DifferingPages == 0 && TextChanges.Count == 0 && (Pages.Count == 0 || Pages.All(p => p.PixelDifference < 1e-9));
    public string Summary => Identical
        ? "The two documents are identical."
        : $"{DifferingPages} of {PagesCompared} page(s) differ ({TextChanges.Count} text change(s), {OverallSimilarity * 100:0.0}% similarity).";
}

/// <summary>Compares two PDFs page by page using PDFium for text extraction and rendered pixel comparison.</summary>
public static class DocumentCompare
{
    public static async Task<ComparisonReport> CompareAsync(string pathA, string pathB, string? passwordA = null, string? passwordB = null,
        double scale = 0.5, bool visual = true, CancellationToken ct = default)
    {
        if (scale <= 0) scale = 0.5;
        var engine = PdfEngine.Instance;
        var report = new ComparisonReport { PathA = pathA, PathB = pathB, Visual = visual };
        var infoA = await engine.OpenAsync(pathA, passwordA, ct);
        var infoB = await engine.OpenAsync(pathB, passwordB, ct);
        try
        {
            report.PagesA = infoA.PageCount;
            report.PagesB = infoB.PageCount;
            int pages = Math.Max(infoA.PageCount, infoB.PageCount);
            report.PagesCompared = pages;
            double simSum = 0;
            for (int p = 0; p < pages; p++)
            {
                ct.ThrowIfCancellationRequested();
                var pr = new ComparePageResult { PageIndex = p, OnlyInA = p >= infoB.PageCount, OnlyInB = p >= infoA.PageCount };
                string textA = "", textB = "";
                if (!pr.OnlyInB) textA = NormalizeText((await engine.GetPageTextAsync(infoA.Id, p, ct)).Text);
                if (!pr.OnlyInA) textB = NormalizeText((await engine.GetPageTextAsync(infoB.Id, p, ct)).Text);
                pr.TextA = textA; pr.TextB = textB;

                int changes;
                if (pr.OnlyInA || pr.OnlyInB)
                {
                    var lines = (pr.OnlyInA ? textA : textB).Split('\n', StringSplitOptions.RemoveEmptyEntries);
                    foreach (var line in lines)
                        report.TextChanges.Add(new CompareTextChange { PageIndex = p, Kind = pr.OnlyInA ? "Removed" : "Added", Text = line });
                    changes = Math.Max(1, lines.Length);
                    pr.TextChanges = changes;
                    pr.PixelDifference = 1;
                    pr.VisuallyDifferent = true;
                    pr.Similarity = 0;
                }
                else
                {
                    var la = textA.Length == 0 ? Array.Empty<string>() : textA.Split('\n');
                    var lb = textB.Length == 0 ? Array.Empty<string>() : textB.Split('\n');
                    var (removed, added) = DiffLines(la, lb);
                    foreach (var line in removed) report.TextChanges.Add(new CompareTextChange { PageIndex = p, Kind = "Removed", Text = line });
                    foreach (var line in added) report.TextChanges.Add(new CompareTextChange { PageIndex = p, Kind = "Added", Text = line });
                    changes = removed.Count + added.Count;
                    pr.TextChanges = changes;
                    double textDiff = Math.Max(la.Length, lb.Length) == 0 ? 0 : (double)changes / Math.Max(la.Length, lb.Length);
                    double visualDiff = 0;
                    if (visual)
                    {
                        var a = await engine.RenderPageAsync(infoA.Id, p, scale, false, false, ct);
                        var b = await engine.RenderPageAsync(infoB.Id, p, scale, false, false, ct);
                        (visualDiff, pr.VisuallyDifferent) = PixelDiff(a, b, 32);
                    }
                    pr.PixelDifference = visualDiff;
                    double combined = visual ? 0.6 * Math.Min(1, visualDiff) + 0.4 * Math.Min(1, textDiff) : Math.Min(1, textDiff);
                    pr.Similarity = Math.Clamp(1 - combined, 0, 1);
                    if (!visual) pr.VisuallyDifferent = textDiff > 0;
                }
                if (pr.OnlyInA || pr.OnlyInB || pr.VisuallyDifferent || pr.TextChanges > 0)
                {
                    report.DifferingPages++;
                }
                report.Pages.Add(pr);
                simSum += pr.Similarity;
            }
            report.OverallSimilarity = pages == 0 ? 1.0 : simSum / pages;
        }
        finally
        {
            try { await engine.CloseAsync(infoB.Id); } catch { }
            try { await engine.CloseAsync(infoA.Id); } catch { }
        }
        return report;
    }

    private static string NormalizeText(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var sb = new StringBuilder();
        foreach (var raw in lines)
        {
            var line = string.Join(" ", raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (line.Length == 0) continue;
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(line);
        }
        return sb.ToString();
    }

    /// <summary>LCS-based line diff. Returns lines only in A and lines only in B.</summary>
    private static (List<string> Removed, List<string> Added) DiffLines(string[] a, string[] b)
    {
        var removed = new List<string>();
        var added = new List<string>();
        int n = a.Length, m = b.Length;
        if (n == 0) { added.AddRange(b.Where(x => x.Trim().Length > 0)); return (removed, added); }
        if (m == 0) { removed.AddRange(a.Where(x => x.Trim().Length > 0)); return (removed, added); }
        if ((long)n * m > 4_000_000)
        {
            // Fallback to bag-of-lines comparison for very long pages.
            var ca = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var line in a) ca[line] = ca.GetValueOrDefault(line) + 1;
            foreach (var line in b)
            {
                if (ca.TryGetValue(line, out int c) && c > 0) ca[line] = c - 1;
                else added.Add(line);
            }
            foreach (var kv in ca) for (int i = 0; i < kv.Value; i++) removed.Add(kv.Key);
            return (removed, added);
        }
        var dp = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; i--)
            for (int j = m - 1; j >= 0; j--)
                dp[i, j] = a[i] == b[j] ? dp[i + 1, j + 1] + 1 : Math.Max(dp[i + 1, j], dp[i, j + 1]);
        int x = 0, y = 0;
        while (x < n && y < m)
        {
            if (a[x] == b[y]) { x++; y++; }
            else if (dp[x + 1, y] >= dp[x, y + 1]) { if (a[x].Trim().Length > 0) removed.Add(a[x]); x++; }
            else { if (b[y].Trim().Length > 0) added.Add(b[y]); y++; }
        }
        while (x < n) { if (a[x].Trim().Length > 0) removed.Add(a[x]); x++; }
        while (y < m) { if (b[y].Trim().Length > 0) added.Add(b[y]); y++; }
        return (removed, added);
    }

    /// <summary>Fraction of pixels whose largest BGR channel difference exceeds the threshold (0..1).</summary>
    private static (double Ratio, bool Different) PixelDiff(byte[] a, byte[] b, int threshold)
    {
        if (a.Length == 0 && b.Length == 0) return (0, false);
        if (a.Length != b.Length) return (1, true);
        long diffPixels = 0;
        int total = a.Length / 4;
        for (int i = 0; i + 3 < a.Length; i += 4)
        {
            int db = Math.Abs(a[i] - b[i]);
            int dg = Math.Abs(a[i + 1] - b[i + 1]);
            int dr = Math.Abs(a[i + 2] - b[i + 2]);
            if (db > threshold || dg > threshold || dr > threshold) diffPixels++;
        }
        double ratio = total == 0 ? 0 : (double)diffPixels / total;
        return (ratio, ratio > 0.00002);
    }
}

// ====================================================================== XFA

/// <summary>Editor for the XFA datasets packet (data XML) of dynamic/live-cycle forms. Folio does not render XFA templates.</summary>
public sealed class XfaForm
{
    public bool HasXfa { get; private set; }
    public string DatasetsXml { get; private set; } = "";
    public List<XfaField> Fields { get; } = new();
    public bool HasTemplate { get; private set; }
    public int PacketCount { get; private set; }

    public const string XfaDataNamespace = "http://www.xfa.org/schema/xfa-data/1.0/";

    private XDocument? _doc;
    private XElement? _dataRoot;

    public sealed class XfaField
    {
        public string Name { get; init; } = "";
        public string Value { get; set; } = "";
    }

    public static bool IsXfa(string path, string? password = null)
    {
        try { return Load(path, password).HasXfa; } catch { return false; }
    }

    public static XfaForm Load(string path, string? password = null)
    {
        var file = PdfFile.Load(path, password);
        var form = new XfaForm();
        var acro = file.Resolve(file.Catalog?["AcroForm"]) as PdfDict;
        var xfa = acro is not null ? file.Resolve(acro["XFA"]) : null;
        IEnumerable<PdfStream> streams;
        if (xfa is PdfStream single) streams = new[] { single };
        else if (xfa is PdfArray arr) streams = arr.Items.Select(file.Resolve).OfType<PdfStream>().ToList();
        else return form;

        foreach (var s in streams)
        {
            string xml;
            try { xml = Encoding.UTF8.GetString(s.Decode()); } catch { continue; }
            form.PacketCount++;
            if (xml.Contains("<template", StringComparison.OrdinalIgnoreCase) || xml.Contains(":template", StringComparison.OrdinalIgnoreCase)) form.HasTemplate = true;
            if (xml.Contains("datasets", StringComparison.OrdinalIgnoreCase))
            {
                form.HasXfa = true;
                if (!TryParseDataset(xml, form)) continue;
            }
        }
        return form;
    }

    private static bool TryParseDataset(string xml, XfaForm form)
    {
        try
        {
            var doc = XDocument.Parse(xml, LoadOptions.PreserveWhitespace);
            var data = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "data" && (e.Name.NamespaceName.Length == 0 || e.Name.NamespaceName == XfaDataNamespace))
                       ?? doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "data");
            if (data is null) return false;
            form._doc = doc;
            form._dataRoot = data;
            form.DatasetsXml = xml;
            form.RefreshFields();
            return true;
        }
        catch { return false; }
    }

    private void RefreshFields()
    {
        Fields.Clear();
        if (_dataRoot is null) return;
        foreach (var child in _dataRoot.Elements()) Collect(child, child.Name.LocalName);
    }

    private void Collect(XElement el, string path)
    {
        var children = el.Elements().ToList();
        if (children.Count == 0)
        {
            Fields.Add(new XfaField { Name = path, Value = el.Value });
            return;
        }
        foreach (var child in children) Collect(child, path + "." + child.Name.LocalName);
    }

    public string GetValue(string name)
    {
        var el = FindElement(name);
        return el?.Value ?? "";
    }

    public bool SetValue(string name, string value)
    {
        if (_dataRoot is null || string.IsNullOrWhiteSpace(name)) return false;
        var parts = name.Split('.');
        var el = FindElement(name);
        if (el is null)
        {
            var parent = _dataRoot;
            int start = 0;
            if (parts.Length > 1 && _dataRoot.Elements().Any(e => e.Name.LocalName == parts[0])) { parent = _dataRoot.Elements().First(e => e.Name.LocalName == parts[0]); start = 1; }
            for (int i = start; i < parts.Length; i++)
            {
                var existing = parent.Elements().FirstOrDefault(e => e.Name.LocalName == parts[i]);
                if (existing is null)
                {
                    var created = new XElement(parent.Name.Namespace + parts[i]);
                    parent.Add(created);
                    existing = created;
                }
                parent = existing;
            }
            el = parent;
        }
        el.RemoveNodes();
        el.Value = value ?? "";
        if (_doc is not null) DatasetsXml = Serialize();
        RefreshFields();
        return true;
    }

    private XElement? FindElement(string name)
    {
        if (_dataRoot is null) return null;
        var parts = name.Split('.');
        var roots = _dataRoot.Elements().Where(e => e.Name.LocalName == parts[0]).ToList();
        if (parts.Length == 1) return roots.FirstOrDefault();
        foreach (var root in roots)
        {
            var el = root;
            bool ok = true;
            for (int i = 1; i < parts.Length; i++)
            {
                var next = el.Elements().FirstOrDefault(e => e.Name.LocalName == parts[i]);
                if (next is null) { ok = false; break; }
                el = next;
            }
            if (ok) return el;
        }
        return null;
    }

    private string Serialize() => _doc?.ToString(SaveOptions.DisableFormatting) ?? DatasetsXml;

    /// <summary>Writes the edited datasets packet back into the document (XFA data only; the template is preserved).</summary>
    public void Save(string inputPath, string outputPath, string? password = null)
    {
        if (!HasXfa) throw new PdfException("The document does not contain XFA datasets.");
        var file = PdfFile.Load(inputPath, password);
        file.LoadAllObjects();
        var acro = file.Resolve(file.Catalog?["AcroForm"]) as PdfDict ?? throw new PdfException("The document has no AcroForm.");
        var xfa = file.Resolve(acro["XFA"]);
        var streams = xfa is PdfStream single ? new List<PdfStream> { single } : xfa is PdfArray arr ? arr.Items.Select(file.Resolve).OfType<PdfStream>().ToList() : new List<PdfStream>();
        bool replaced = false;
        string xml = Serialize();
        if (!xml.Contains("<xfa:datasets", StringComparison.OrdinalIgnoreCase) && !xml.Contains("datasets", StringComparison.OrdinalIgnoreCase))
        {
            // Ensure the packet is wrapped in the xfa:datasets root.
            xml = $"<xfa:datasets xmlns:xfa=\"{XfaDataNamespace}\"><xfa:data>{_dataRoot?.ToString(SaveOptions.DisableFormatting)}</xfa:data></xfa:datasets>";
        }
        var bytes = Encoding.UTF8.GetBytes(xml);
        var raw = PdfFilters.Deflate(bytes);
        foreach (var s in streams)
        {
            string existing;
            try { existing = Encoding.UTF8.GetString(s.Decode()); } catch { continue; }
            if (!existing.Contains("datasets", StringComparison.OrdinalIgnoreCase)) continue;
            s.Raw = raw;
            s.Dict.Items.Remove("DecodeParms");
            s.Dict.SetName("Filter", "FlateDecode").Set("Length", raw.Length);
            if (s.Dict["Type"] is null) s.Dict.SetName("Type", "XFA");
            replaced = true;
            break;
        }
        if (!replaced) throw new PdfException("The XFA datasets packet could not be updated.");
        file.CollectGarbage();
        PdfWriter.WriteFull(file, outputPath);
    }
}

// ====================================================================== embedded files (media)

public sealed class PdfAttachment
{
    public int Index { get; init; }
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public long Size { get; init; }
    public byte[] Data { get; init; } = Array.Empty<byte>();
    public string MimeType { get; init; } = "";
}

/// <summary>Reads and extracts embedded files (attachments) from the catalog's EmbeddedFiles name tree.</summary>
public static class PdfMedia
{
    public static List<PdfAttachment> ListAttachments(string path, string? password = null) => ListAttachments(PdfFile.Load(path, password));

    public static List<PdfAttachment> ListAttachments(PdfFile file)
    {
        var list = new List<PdfAttachment>();
        var cat = file.Catalog;
        if (cat is null) return list;
        var names = file.Resolve(cat["Names"]) as PdfDict;
        if (names is null) return list;
        var ef = file.Resolve(names["EmbeddedFiles"]) as PdfDict;
        if (ef is null) return list;
        var entries = new List<(string Name, PdfObj Spec)>();
        CollectNameTree(file, ef, entries, 0);
        int index = 0;
        foreach (var (name, specObj) in entries)
        {
            var spec = file.Resolve(specObj) as PdfDict;
            if (spec is null) continue;
            string display = (file.Resolve(spec["UF"]) as PdfStr)?.Text ?? "";
            if (display.Length == 0) display = (file.Resolve(spec["F"]) as PdfStr)?.Text ?? name;
            if (string.IsNullOrEmpty(display)) display = name;
            string desc = (file.Resolve(spec["Desc"]) as PdfStr)?.Text ?? "";
            string mime = (file.Resolve(spec["Subtype"]) as PdfName)?.Value ?? "";
            if (mime.StartsWith("#", StringComparison.Ordinal) || mime.Contains('#'))
                mime = Uri.UnescapeDataString(mime.Replace("#2F", "/").Replace("#2f", "/"));
            var efDict = file.Resolve(spec["EF"]) as PdfDict;
            var stream = efDict is not null ? file.Resolve(efDict["UF"] ?? efDict["F"]) as PdfStream : null;
            if (stream is null) continue;
            byte[] data;
            try { data = stream.Decode(); } catch { data = stream.Raw; }
            list.Add(new PdfAttachment { Index = index++, Name = SanitizeFileName(display), Description = desc, Size = data.Length, Data = data, MimeType = mime });
        }
        return list;
    }

    private static void CollectNameTree(PdfFile file, PdfDict node, List<(string, PdfObj)> into, int depth)
    {
        if (depth > 16) return;
        if (file.Resolve(node["Names"]) is PdfArray arr)
        {
            for (int i = 0; i + 1 < arr.Count; i += 2)
            {
                string name = (file.Resolve(arr[i]) as PdfStr)?.Text ?? "";
                into.Add((name, arr[i + 1]));
            }
        }
        if (file.Resolve(node["Kids"]) is PdfArray kids)
            foreach (var kid in kids.Items)
                if (file.Resolve(kid) is PdfDict kd) CollectNameTree(file, kd, into, depth + 1);
    }

    /// <summary>Extracts every embedded file into <paramref name="outputDir"/> and returns the written paths.</summary>
    public static List<string> ExtractAttachments(string path, string outputDir, string? password = null)
        => ExtractAttachments(PdfFile.Load(path, password), outputDir);

    public static List<string> ExtractAttachments(PdfFile file, string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        var written = new List<string>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in ListAttachments(file))
        {
            string name = SanitizeFileName(a.Name);
            string target = Path.Combine(outputDir, name);
            int n = 1;
            while (!used.Add(target))
            {
                target = Path.Combine(outputDir, Path.GetFileNameWithoutExtension(name) + "_" + n++ + Path.GetExtension(name));
            }
            File.WriteAllBytes(target, a.Data);
            written.Add(target);
        }
        return written;
    }

    private static string SanitizeFileName(string name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0) name = "attachment.bin";
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        name = name.Replace('/', '_').Replace('\\', '_');
        if (name is "." or "..") name = "attachment.bin";
        return name;
    }
}

// ====================================================================== form authoring

public enum FormFieldKind { Text, CheckBox, Radio, ComboBox, ListBox }

public sealed class RadioOptionSpec
{
    public string Value { get; set; } = "";
    public PdfRect Rect { get; set; }
    public bool Selected { get; set; }
}

public sealed class FormFieldSpec
{
    public FormFieldKind Kind { get; set; } = FormFieldKind.Text;
    public string Name { get; set; } = "";
    public PdfRect Rect { get; set; }
    public string Value { get; set; } = "";
    public string DefaultValue { get; set; } = "";
    public bool Checked { get; set; }
    public string[] Options { get; set; } = Array.Empty<string>();
    public List<RadioOptionSpec> RadioOptions { get; set; } = new();
    public bool ReadOnly { get; set; }
    public bool Required { get; set; }
    public bool Multiline { get; set; }
    public double FontSize { get; set; } = 12;
    public string? Tooltip { get; set; }
    public AnnotationColor TextColor { get; set; } = new(0, 0, 0);
    public AnnotationColor BorderColor { get; set; } = new(0, 0, 0);
    public AnnotationColor FillColor { get; set; } = new(255, 255, 255);
}

/// <summary>Creates and removes AcroForm fields (text, checkbox, radio group, combo box, list box) with real widget appearance streams.</summary>
public static class FormAuthoring
{
    public static string AddField(string inputPath, string outputPath, int pageIndex, FormFieldSpec spec, string? password = null)
    {
        var file = PdfFile.Load(inputPath, password);
        string name = AddField(file, pageIndex, spec);
        file.CollectGarbage();
        PdfWriter.WriteFull(file, outputPath);
        return name;
    }

    public static int AddFields(string inputPath, string outputPath, IReadOnlyList<(int PageIndex, FormFieldSpec Spec)> fields, string? password = null)
    {
        var file = PdfFile.Load(inputPath, password);
        foreach (var (page, spec) in fields) AddField(file, page, spec);
        file.CollectGarbage();
        PdfWriter.WriteFull(file, outputPath);
        return fields.Count;
    }

    /// <summary>Adds one field to the in-memory document and returns its unique name.</summary>
    public static string AddField(PdfFile file, int pageIndex, FormFieldSpec spec)
    {
        var pages = file.GetPages();
        if (pageIndex < 0 || pageIndex >= pages.Count) throw new PdfException("Page not found.");
        var page = pages[pageIndex];
        var box = PageBox.From(file, page);
        string name = string.IsNullOrWhiteSpace(spec.Name) ? "Field" + (file.MaxObjectNumber() + 1) : spec.Name.Trim();
        name = UniqueName(file, name);
        var acro = EnsureAcroForm(file, page, out var helvRef);
        var pageRef = new PdfRef(file.GetPageObjectNumber(pageIndex));
        var annots = file.EnsurePageAnnots(page);
        var fields = EnsureFieldsArray(acro);

        if (spec.Kind == FormFieldKind.Radio)
        {
            var parent = new PdfDict().SetName("Type", "Annot").SetName("Subtype", "Widget")
                .SetName("FT", "Btn").Set("T", name).Set("Ff", 49152.0)
                .Set("V", new PdfName("Off")).Set("DA", "/Helv 0 Tf 0 g");
            if (!string.IsNullOrEmpty(spec.Tooltip)) parent.Set("TU", spec.Tooltip!);
            if (spec.ReadOnly) parent["Ff"] = new PdfNum(49152.0 + 1);
            int parentNum = file.AddObject(parent);
            var parentRef = new PdfRef(parentNum);
            var kids = new PdfArray();
            string selected = "";
            var opts = spec.RadioOptions.Count > 0
                ? spec.RadioOptions
                : spec.Options.Select((o, i) => new RadioOptionSpec { Value = o, Rect = new PdfRect(spec.Rect.X, spec.Rect.Y + i * (spec.Rect.Height + 2), spec.Rect.Width, spec.Rect.Height), Selected = i == 0 }).ToList();
            for (int i = 0; i < opts.Count; i++)
            {
                var opt = opts[i];
                string state = SafeName(opt.Value.Length > 0 ? opt.Value : "Choice" + (i + 1));
                if (state == "Off") state = "Choice" + (i + 1);
                var rect = BoxToRectArray(box, opt.Rect);
                double w = Math.Max(1, rect[2] - rect[0]), h = Math.Max(1, rect[3] - rect[1]);
                int apSel = AddAppearance(file, RadioAppearance(w, h, true), helvRef);
                int apOff = AddAppearance(file, RadioAppearance(w, h, false), helvRef);
                bool isSel = opt.Selected || (selected.Length == 0 && spec.Value.Length > 0 && spec.Value == opt.Value);
                var kid = new PdfDict().SetName("Type", "Annot").SetName("Subtype", "Widget")
                    .Set("Parent", parentRef)
                    .Set("Rect", new PdfArray(rect.Select(v => (PdfObj)new PdfNum(v))))
                    .Set("P", pageRef).Set("F", 4.0)
                    .SetName("AS", isSel ? state : "Off")
                    .Set("MK", new PdfDict().Set("BC", ColorArray(spec.BorderColor)).Set("BG", ColorArray(spec.FillColor)))
                    .Set("BS", new PdfDict().Set("W", 1.0).SetName("S", "S"))
                    .Set("AP", new PdfDict().Set("N", new PdfDict().Set(state, new PdfRef(apSel)).Set("Off", new PdfRef(apOff))));
                int kidNum = file.AddObject(kid);
                var kidRef = new PdfRef(kidNum);
                kids.Add(kidRef);
                annots.Add(kidRef);
                if (isSel) selected = state;
            }
            if (selected.Length > 0) parent["V"] = new PdfName(selected);
            parent["Kids"] = kids;
            fields.Add(parentRef);
            return name;
        }

        // Merged field + widget annotation.
        var rectArr = BoxToRectArray(box, spec.Rect);
        double rw = Math.Max(1, rectArr[2] - rectArr[0]), rh = Math.Max(1, rectArr[3] - rectArr[1]);
        var fdict = new PdfDict().SetName("Type", "Annot").SetName("Subtype", "Widget")
            .Set("Rect", new PdfArray(rectArr.Select(v => (PdfObj)new PdfNum(v))))
            .Set("P", pageRef).Set("F", 4.0).Set("T", name);
        if (!string.IsNullOrEmpty(spec.Tooltip)) fdict.Set("TU", spec.Tooltip!);
        double flags = spec.ReadOnly ? 1 : 0;
        if (spec.Required) flags += 2;
        int apNum;
        switch (spec.Kind)
        {
            case FormFieldKind.Text:
                flags += spec.Multiline ? 4096 : 0;
                fdict.SetName("FT", "Tx");
                fdict.Set("V", spec.Value ?? "");
                if (!string.IsNullOrEmpty(spec.DefaultValue)) fdict.Set("DV", spec.DefaultValue);
                apNum = AddAppearance(file, TextAppearance(rw, rh, spec.Value ?? "", spec.FontSize, spec.Multiline, spec.TextColor), helvRef);
                break;
            case FormFieldKind.CheckBox:
            {
                fdict.SetName("FT", "Btn");
                bool on = spec.Checked || string.Equals(spec.Value, "Yes", StringComparison.OrdinalIgnoreCase) || spec.Value == "On";
                fdict.SetName("V", on ? "Yes" : "Off");
                fdict.SetName("AS", on ? "Yes" : "Off");
                if (!spec.Checked && spec.DefaultValue is "Yes" or "On") fdict.Set("DV", new PdfName("Yes"));
                int apOn = AddAppearance(file, CheckAppearance(rw, rh, true, spec.BorderColor), helvRef);
                int apOff = AddAppearance(file, CheckAppearance(rw, rh, false, spec.BorderColor), helvRef);
                apNum = -1;
                fdict.Set("AP", new PdfDict().Set("N", new PdfDict().Set("Yes", new PdfRef(apOn)).Set("Off", new PdfRef(apOff))));
                break;
            }
            case FormFieldKind.ComboBox:
            case FormFieldKind.ListBox:
            {
                fdict.SetName("FT", "Ch");
                if (spec.Kind == FormFieldKind.ComboBox) flags += 131072;
                string val = spec.Value ?? "";
                if (val.Length == 0 && spec.Options.Length > 0) val = spec.Options[0];
                fdict.Set("V", val);
                if (spec.Options.Length > 0) fdict.Set("Opt", new PdfArray(spec.Options.Select(o => (PdfObj)new PdfStr(o ?? ""))));
                int selIdx = Array.FindIndex(spec.Options, o => o == val);
                if (selIdx >= 0) fdict.Set("I", new PdfArray(new PdfObj[] { new PdfNum(selIdx) }));
                apNum = AddAppearance(file, TextAppearance(rw, rh, val, spec.FontSize, false, spec.TextColor), helvRef);
                break;
            }
            case FormFieldKind.Radio:
                throw new PdfException("Radio groups are created above.");
            default:
                throw new PdfException("Unsupported field kind.");
        }
        if (flags > 0) fdict.Set("Ff", flags);
        fdict.Set("DA", $"/Helv {Fmt(Math.Max(4, spec.FontSize))} Tf {Fmt(spec.TextColor.R / 255.0)} {Fmt(spec.TextColor.G / 255.0)} {Fmt(spec.TextColor.B / 255.0)} rg");
        fdict.Set("MK", new PdfDict().Set("BC", ColorArray(spec.BorderColor)).Set("BG", ColorArray(spec.FillColor)));
        fdict.Set("BS", new PdfDict().Set("W", 1.0).SetName("S", "S"));
        if (spec.Kind != FormFieldKind.CheckBox) fdict.Set("AP", new PdfDict().Set("N", new PdfRef(apNum)));
        int objNum = file.AddObject(fdict);
        var objRef = new PdfRef(objNum);
        annots.Add(objRef);
        fields.Add(objRef);
        return name;
    }

    /// <summary>Removes a field by its fully qualified name, detaching its widget(s) from pages.</summary>
    public static bool RemoveField(string inputPath, string outputPath, string fieldName, string? password = null)
    {
        var file = PdfFile.Load(inputPath, password);
        bool removed = RemoveField(file, fieldName);
        if (removed)
        {
            file.CollectGarbage();
            PdfWriter.WriteFull(file, outputPath);
        }
        return removed;
    }

    public static bool RemoveField(PdfFile file, string fieldName)
    {
        var cat = file.Catalog;
        var acro = file.Resolve(cat?["AcroForm"]) as PdfDict;
        var fields = acro is not null ? file.Resolve(acro["Fields"]) as PdfArray : null;
        if (fields is null) return false;
        PdfRef? target = null;
        PdfDict? targetDict = null;
        foreach (var item in fields.Items)
        {
            if (file.Resolve(item) is not PdfDict fd) continue;
            string t = (file.Resolve(fd["T"]) as PdfStr)?.Text ?? "";
            if (t == fieldName) { target = item as PdfRef; targetDict = fd; break; }
        }
        if (targetDict is null) return false;
        var widgetRefs = new HashSet<int>();
        var widgetKeys = new HashSet<PdfDict>();
        if (target is not null) widgetRefs.Add(target.Num);
        widgetKeys.Add(targetDict);
        if (file.Resolve(targetDict["Kids"]) is PdfArray kids)
        {
            foreach (var kid in kids.Items)
            {
                if (kid is PdfRef kr) widgetRefs.Add(kr.Num);
                if (file.Resolve(kid) is PdfDict kd) widgetKeys.Add(kd);
            }
        }
        foreach (var page in file.GetPages())
        {
            if (file.Resolve(page["Annots"]) is not PdfArray annots) continue;
            for (int i = annots.Count - 1; i >= 0; i--)
            {
                if (annots[i] is PdfRef ar && widgetRefs.Contains(ar.Num)) { annots.Items.RemoveAt(i); continue; }
                var ad = file.Resolve(annots[i]) as PdfDict;
                if (ad is null) continue;
                if (widgetKeys.Contains(ad)) { annots.Items.RemoveAt(i); continue; }
                var parentRef = ad["Parent"] as PdfRef;
                if (parentRef is not null && target is not null && parentRef.Num == target.Num) annots.Items.RemoveAt(i);
                else if (parentRef is not null && file.Resolve(parentRef) is PdfDict pd && widgetKeys.Contains(pd)) annots.Items.RemoveAt(i);
            }
        }
        if (target is not null)
        {
            fields.Items.RemoveAll(x => x is PdfRef r && r.Num == target.Num);
            file.Objects.Remove(target.Num);
        }
        else fields.Items.Remove(targetDict);
        return true;
    }

    public static List<string> ListFieldNames(string path, string? password = null) => ListFieldNames(PdfFile.Load(path, password));

    public static List<string> ListFieldNames(PdfFile file)
    {
        var names = new List<string>();
        var acro = file.Resolve(file.Catalog?["AcroForm"]) as PdfDict;
        if (acro is not null && file.Resolve(acro["Fields"]) is PdfArray fields)
            foreach (var item in fields.Items)
                if (file.Resolve(item) is PdfDict fd && (file.Resolve(fd["T"]) as PdfStr)?.Text is { Length: > 0 } t) names.Add(t);
        return names;
    }

    private static string UniqueName(PdfFile file, string name)
    {
        var existing = new HashSet<string>(ListFieldNames(file), StringComparer.Ordinal);
        if (!existing.Contains(name)) return name;
        int n = 2;
        while (existing.Contains(name + "_" + n)) n++;
        return name + "_" + n;
    }

    private static double[] BoxToRectArray(PageBox box, PdfRect r)
    {
        var (l, b, rgt, t) = box.Inverse(r);
        return new[] { l, b, rgt, t };
    }

    private static PdfDict EnsureAcroForm(PdfFile file, PdfDict page, out PdfRef helvRef)
    {
        var cat = file.EnsureCatalogDict();
        var acro = file.Resolve(cat["AcroForm"]) as PdfDict;
        if (acro is null) { acro = new PdfDict(); cat["AcroForm"] = acro; }
        var dr = file.Resolve(acro["DR"]) as PdfDict;
        if (dr is null) { dr = new PdfDict(); acro["DR"] = dr; }
        var fonts = file.Resolve(dr["Font"]) as PdfDict;
        if (fonts is null) { fonts = new PdfDict(); dr["Font"] = fonts; }
        if (fonts["Helv"] is PdfRef existing && file.Resolve(existing) is PdfDict)
        {
            helvRef = existing;
        }
        else
        {
            var helv = new PdfDict().SetName("Type", "Font").SetName("Subtype", "Type1").SetName("BaseFont", "Helvetica").SetName("Encoding", "WinAnsiEncoding");
            int helvNum = file.AddObject(helv);
            helvRef = new PdfRef(helvNum);
            fonts["Helv"] = helvRef;
        }
        if (acro["DA"] is not PdfStr) acro["DA"] = new PdfStr("/Helv 0 Tf 0 g");
        return acro;
    }

    private static PdfArray EnsureFieldsArray(PdfDict acro)
    {
        if (acro["Fields"] is PdfArray existing) return existing;
        var arr = new PdfArray();
        acro["Fields"] = arr;
        return arr;
    }

    private static PdfArray ColorArray(AnnotationColor c) => new PdfArray(new PdfObj[] { new PdfNum(c.R / 255.0), new PdfNum(c.G / 255.0), new PdfNum(c.B / 255.0) });

    private static string Fmt(double v) => PdfWriter.FormatNumber(v);

    private static string SafeName(string value)
    {
        var sb = new StringBuilder();
        foreach (char c in value)
            if (char.IsLetterOrDigit(c) || c == '_' || c == '-') sb.Append(c);
        return sb.Length == 0 ? "Choice" : sb.ToString();
    }

    private static int AddAppearance(PdfFile file, string content, PdfRef helvRef)
    {
        double w = 1, h = 1;
        // Appearance dimensions are embedded on the first line as a comment "% w h".
        if (content.StartsWith("% ", StringComparison.Ordinal))
        {
            int nl = content.IndexOf('\n');
            var header = content.Substring(2, (nl < 0 ? content.Length : nl) - 2).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (header.Length == 2)
            {
                double.TryParse(header[0], NumberStyles.Float, CultureInfo.InvariantCulture, out w);
                double.TryParse(header[1], NumberStyles.Float, CultureInfo.InvariantCulture, out h);
            }
        }
        var bytes = Encoding.Latin1.GetBytes(content);
        var raw = PdfFilters.Deflate(bytes);
        var dict = new PdfDict().SetName("Type", "XObject").SetName("Subtype", "Form").Set("FormType", 1)
            .Set("BBox", new PdfArray(new PdfObj[] { new PdfNum(0), new PdfNum(0), new PdfNum(w), new PdfNum(h) }))
            .Set("Resources", new PdfDict().Set("Font", new PdfDict().Set("Helv", helvRef)))
            .SetName("Filter", "FlateDecode").Set("Length", raw.Length);
        return file.AddObject(new PdfStream(dict, raw));
    }

    private static string TextAppearance(double w, double h, string value, double fontSize, bool multiline, AnnotationColor color)
    {
        var sb = new StringBuilder();
        sb.Append("% ").Append(Fmt(w)).Append(' ').Append(Fmt(h)).Append('\n');
        sb.Append("q /Tx BMC\n0 0 ").Append(Fmt(w)).Append(' ').Append(Fmt(h)).Append(" re W n\n");
        sb.Append("BT\n/Helv ").Append(Fmt(Math.Max(4, Math.Min(fontSize, h * 0.72)))).Append(" Tf\n");
        sb.Append(Fmt(color.R / 255.0)).Append(' ').Append(Fmt(color.G / 255.0)).Append(' ').Append(Fmt(color.B / 255.0)).Append(" rg\n");
        double fs = Math.Max(4, Math.Min(fontSize, h * 0.72));
        double leading = fs * 1.25;
        var lines = multiline ? ContentEditor.WrapText(value ?? "", Math.Max(fs, w - 4), fs) : new List<string> { (value ?? "").Replace("\r", " ").Replace("\n", " ") };
        double y = h - 2 - fs * 0.82;
        int maxLines = Math.Max(1, (int)Math.Floor((h - 2) / leading));
        for (int i = 0; i < lines.Count && i < maxLines; i++)
        {
            if (lines[i].Length == 0) continue;
            string lit = ContentEditor.EscapePdfText(lines[i], out _);
            sb.Append("1 0 0 1 2 ").Append(Fmt(y)).Append(" Tm ").Append(lit).Append(" Tj\n");
            y -= leading;
        }
        sb.Append("ET\nEMC Q\n");
        return sb.ToString();
    }

    private static string CheckAppearance(double w, double h, bool on, AnnotationColor border)
    {
        var sb = new StringBuilder();
        sb.Append("% ").Append(Fmt(w)).Append(' ').Append(Fmt(h)).Append('\n');
        sb.Append("q 0 0 0 RG ").Append(Fmt(border.R / 255.0)).Append(' ').Append(Fmt(border.G / 255.0)).Append(' ').Append(Fmt(border.B / 255.0)).Append(" RG\n");
        sb.Append("0.8 w 0.4 0.4 ").Append(Fmt(w - 0.8)).Append(' ').Append(Fmt(h - 0.8)).Append(" re S\n");
        if (on)
        {
            sb.Append("0 0 0 RG 1.6 w ")
              .Append(Fmt(w * 0.22)).Append(' ').Append(Fmt(h * 0.52)).Append(" m ")
              .Append(Fmt(w * 0.42)).Append(' ').Append(Fmt(h * 0.24)).Append(" l ")
              .Append(Fmt(w * 0.80)).Append(' ').Append(Fmt(h * 0.80)).Append(" l S\n");
        }
        sb.Append("Q\n");
        return sb.ToString();
    }

    private static string RadioAppearance(double w, double h, bool on)
    {
        var sb = new StringBuilder();
        sb.Append("% ").Append(Fmt(w)).Append(' ').Append(Fmt(h)).Append('\n');
        double r = Math.Max(1, Math.Min(w, h) / 2 - 1);
        double cx = w / 2, cy = h / 2;
        sb.Append("q 0 0 0 RG 0.8 w\n");
        // Circle as four bezier arcs.
        double k = 0.5523 * r;
        sb.Append(Fmt(cx + r)).Append(' ').Append(Fmt(cy)).Append(" m ");
        sb.Append(Fmt(cx + r)).Append(' ').Append(Fmt(cy + k)).Append(' ').Append(Fmt(cx + k)).Append(' ').Append(Fmt(cy + r)).Append(' ').Append(Fmt(cx)).Append(' ').Append(Fmt(cy + r)).Append(" c\n");
        sb.Append(Fmt(cx - k)).Append(' ').Append(Fmt(cy + r)).Append(' ').Append(Fmt(cx - r)).Append(' ').Append(Fmt(cy + k)).Append(' ').Append(Fmt(cx - r)).Append(' ').Append(Fmt(cy)).Append(" c\n");
        sb.Append(Fmt(cx - r)).Append(' ').Append(Fmt(cy - k)).Append(' ').Append(Fmt(cx - k)).Append(' ').Append(Fmt(cy - r)).Append(' ').Append(Fmt(cx)).Append(' ').Append(Fmt(cy - r)).Append(" c\n");
        sb.Append(Fmt(cx + k)).Append(' ').Append(Fmt(cy - r)).Append(' ').Append(Fmt(cx + r)).Append(' ').Append(Fmt(cy - k)).Append(' ').Append(Fmt(cx + r)).Append(' ').Append(Fmt(cy)).Append(" c S\n");
        if (on)
        {
            sb.Append("0 0 0 rg ").Append(Fmt(cx + r * 0.5)).Append(' ').Append(Fmt(cy)).Append(" m ");
            sb.Append(Fmt(cx + r * 0.5)).Append(' ').Append(Fmt(cy + 0.276 * r)).Append(' ').Append(Fmt(cx + 0.276 * r)).Append(' ').Append(Fmt(cy + r * 0.5)).Append(' ').Append(Fmt(cx)).Append(' ').Append(Fmt(cy + r * 0.5)).Append(" c\n");
            sb.Append(Fmt(cx - 0.276 * r)).Append(' ').Append(Fmt(cy + r * 0.5)).Append(' ').Append(Fmt(cx - r * 0.5)).Append(' ').Append(Fmt(cy + 0.276 * r)).Append(' ').Append(Fmt(cx - r * 0.5)).Append(' ').Append(Fmt(cy)).Append(" c\n");
            sb.Append(Fmt(cx - r * 0.5)).Append(' ').Append(Fmt(cy - 0.276 * r)).Append(' ').Append(Fmt(cx - 0.276 * r)).Append(' ').Append(Fmt(cy - r * 0.5)).Append(' ').Append(Fmt(cx)).Append(' ').Append(Fmt(cy - r * 0.5)).Append(" c\n");
            sb.Append(Fmt(cx + 0.276 * r)).Append(' ').Append(Fmt(cy - r * 0.5)).Append(' ').Append(Fmt(cx + r * 0.5)).Append(' ').Append(Fmt(cy - 0.276 * r)).Append(' ').Append(Fmt(cx + r * 0.5)).Append(' ').Append(Fmt(cy)).Append(" c f\n");
        }
        sb.Append("Q\n");
        return sb.ToString();
    }
}

// ====================================================================== form JavaScript (Jint)

public sealed class FormJsEvent
{
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
    public string Type { get; set; } = "Calculate";
}

public sealed class FormJsResult
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public List<string> Logs { get; } = new();
    public Dictionary<string, string> Fields { get; } = new(StringComparer.Ordinal);
    public string EventValue { get; set; } = "";
    public bool EventValueChanged { get; set; }
}

/// <summary>Sandboxed Acrobat-style form JavaScript using the embedded Jint engine (no file, network or CLR access).</summary>
public static class FormJavaScript
{
    private const string Setup = @"
var __fieldCache = {};
function _Field(name) { this.name = name; }
Object.defineProperty(_Field.prototype, 'value', {
  get: function () { return __get(this.name); },
  set: function (v) { __set(this.name, (v === null || v === undefined) ? '' : String(v)); },
  enumerable: true
});
Object.defineProperty(_Field.prototype, 'valueAsString', { get: function () { return __get(this.name); }, enumerable: true });
function getField(name) { name = String(name); if (!__fieldCache[name]) __fieldCache[name] = new _Field(name); return __fieldCache[name]; }
var app = { alert: function (m) { __log('ALERT: ' + String(m)); }, beep: function () {} };
var console = { println: function (m) { __log(String(m)); } };
var event = { value: '', name: '', type: 'Calculate', target: null, source: null };
function AFSimple_Calculate(fn, fields) {
  var nums = [];
  for (var i = 0; i < fields.length; i++) { var v = parseFloat(getField(fields[i]).value); nums.push(isNaN(v) ? 0 : v); }
  var r = 0;
  if (fn === 'SUM') { r = 0; for (var j = 0; j < nums.length; j++) r += nums[j]; }
  else if (fn === 'PRD') { r = 1; for (var j = 0; j < nums.length; j++) r *= nums[j]; }
  else if (fn === 'AVG') { r = 0; for (var j = 0; j < nums.length; j++) r += nums[j]; if (nums.length) r /= nums.length; }
  else if (fn === 'MIN') { r = nums.length ? Math.min.apply(null, nums) : 0; }
  else if (fn === 'MAX') { r = nums.length ? Math.max.apply(null, nums) : 0; }
  event.value = r;
}
function AFPercent_Format(v) { return (Number(v) * 100).toFixed(2) + '%'; }
function AFNumber_Format(v, decimals) { return Number(v).toFixed(decimals === undefined ? 2 : Number(decimals)); }
function utilPrintf(fmt, args) {
  var i = 0; args = Array.prototype.slice.call(arguments, 1);
  return String(fmt).replace(/%[sdf]/g, function () { var a = args[i++]; return a === undefined ? '' : String(a); });
}
";

    public static FormJsResult Run(string script, IDictionary<string, string> fields, FormJsEvent? ev = null)
    {
        var result = new FormJsResult();
        var finalFields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var kv in fields) finalFields[kv.Key] = kv.Value ?? "";
        var localFields = new Dictionary<string, string>(finalFields, StringComparer.Ordinal);
        var logs = result.Logs;
        FormJsEvent? eventObj = ev;
        string initialEventValue = ev?.Value ?? "";
        try
        {
            var engine = new Engine(options =>
            {
                options.TimeoutInterval(TimeSpan.FromSeconds(2));
                options.MaxStatements(50_000);
                options.LimitMemory(16_000_000);
                options.Strict();
            });
            engine.SetValue("__get", new Func<string, string>(n => localFields.TryGetValue(n, out var v) ? v : ""));
            engine.SetValue("__set", new Action<string, string>((n, v) => localFields[n] = v ?? ""));
            engine.SetValue("__log", new Action<string>(m => { if (logs.Count < 200) logs.Add(m ?? ""); }));
            engine.Execute(Setup);
            if (eventObj is not null)
            {
                engine.SetValue("__evName", eventObj.Name ?? "");
                engine.SetValue("__evValue", eventObj.Value ?? "");
                engine.SetValue("__evType", eventObj.Type ?? "Calculate");
                engine.Execute("event.name = __evName; event.value = __evValue; event.type = __evType;");
            }
            engine.Execute(script ?? "");
            if (eventObj is not null)
            {
                var evVal = engine.Evaluate("String(event.value)");
                result.EventValue = evVal.IsNull() || evVal.IsUndefined() ? "" : evVal.ToString();
                result.EventValueChanged = result.EventValue != initialEventValue;
                if (result.EventValueChanged && !string.IsNullOrEmpty(eventObj.Name)) localFields[eventObj.Name] = result.EventValue;
            }
            result.Ok = true;
        }
        catch (JavaScriptException ex)
        {
            result.Ok = false;
            result.Error = "JavaScript error: " + ex.Message;
        }
        catch (Exception ex)
        {
            result.Ok = false;
            result.Error = "Script failed: " + ex.Message;
        }
        foreach (var kv in localFields) result.Fields[kv.Key] = kv.Value;
        return result;
    }
}
