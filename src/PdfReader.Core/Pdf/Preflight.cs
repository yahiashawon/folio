using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace PdfReader.Core.Pdf;

public sealed class PreflightIssue
{
    public string Code { get; init; } = "";
    public string Severity { get; init; } = "Warning"; // Error, Warning, Info
    public string Message { get; init; } = "";
    public string Detail { get; init; } = "";
}

public sealed class PreflightReport
{
    public string Path { get; set; } = "";
    public string Version { get; set; } = "";
    public bool IsEncrypted { get; set; }
    public int PageCount { get; set; }
    public bool HasStructureTree { get; set; }
    public bool HasXmp { get; set; }
    public bool HasOutputIntent { get; set; }
    public bool Conforms { get; set; }
    public int ErrorCount { get; set; }
    public int WarningCount { get; set; }
    public int InfoCount { get; set; }
    public List<PreflightIssue> Issues { get; } = new();
    public string Summary => Conforms
        ? "No blocking PDF/A issues were found (best-effort check)."
        : $"{ErrorCount} error(s), {WarningCount} warning(s), {InfoCount} note(s).";
}

public sealed class PreflightOptions
{
    public string? Title { get; set; }
    public string? Author { get; set; }
    public string? Subject { get; set; }
    public string? Keywords { get; set; }
    public string Creator { get; set; } = "Folio";
    public string Producer { get; set; } = "Folio (PDF toolkit)";
    public string Language { get; set; } = "en-US";
    /// <summary>ICC output profile bytes (sRGB). When null the Windows sRGB profile is used if present.</summary>
    public byte[]? IccProfile { get; set; }
    public string OutputConditionIdentifier { get; set; } = "sRGB IEC61966-2.1";
    public string OutputCondition { get; set; } = "sRGB IEC61966-2.1";
}

/// <summary>Best-effort PDF/A-2b oriented validation and repair using Folio's own PDF toolkit.</summary>
public static class Preflight
{
    public static string DefaultSrgbProfilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "spool", "drivers", "color", "sRGB Color Space Profile.icm");

    public static PreflightReport Validate(string path, string? password = null) => Validate(PdfFile.Load(path, password), path);

    public static PreflightReport Validate(PdfFile file, string path = "")
    {
        var report = new PreflightReport { Path = path, Version = file.Version.ToString("0.0", CultureInfo.InvariantCulture) };
        file.LoadAllObjects();
        report.IsEncrypted = file.IsEncrypted;
        var pages = file.GetPages();
        report.PageCount = pages.Count;

        if (file.IsEncrypted)
            Add(report, "ENCRYPTION", "Error", "The document is encrypted. PDF/A forbids encryption; remove security before converting.");

        // Output intent
        var cat = file.Catalog;
        var intents = file.Resolve(cat?["OutputIntents"]) as PdfArray;
        bool hasIcc = false;
        if (intents is not null)
        {
            foreach (var it in intents.Items)
            {
                if (file.Resolve(it) is not PdfDict oi) continue;
                report.HasOutputIntent = true;
                if (oi["S"] is PdfName s && s.Value == "GTS_PDFA1" && file.Resolve(oi["DestOutputProfile"]) is PdfStream icc && icc.Raw.Length > 0) hasIcc = true;
            }
        }
        if (!hasIcc) Add(report, "OUTPUT_INTENT", "Error", "No PDF/A output intent with an embedded ICC profile was found.");
        else Add(report, "OUTPUT_INTENT", "Info", "PDF/A output intent present.");

        // XMP metadata
        var meta = cat is not null ? file.Resolve(cat["Metadata"]) as PdfStream : null;
        XDocument? xmp = null;
        if (meta is not null)
        {
            report.HasXmp = true;
            try
            {
                string xml;
                try { xml = Encoding.UTF8.GetString(PdfFilters.Decode(meta)); }
                catch { xml = Encoding.UTF8.GetString(meta.Raw); }
                xmp = XDocument.Parse(xml);
                var pdfaNs = XNamespace.Get("http://www.aiim.org/pdfa/ns/id/");
                string? part = xmp.Descendants(pdfaNs + "part").FirstOrDefault()?.Value;
                if (part is null) Add(report, "XMP_PDFA", "Error", "The XMP metadata has no pdfaid:part declaration.");
                else Add(report, "XMP_PDFA", "Info", $"XMP declares PDF/A part {part}.");
            }
            catch (Exception ex) { Add(report, "XMP_PARSE", "Error", "The XMP metadata stream could not be parsed: " + ex.Message); }
        }
        else Add(report, "METADATA", "Error", "The catalog has no XMP metadata stream (required by PDF/A).");

        var info = file.Info;
        if (info is null || info["Title"] is not PdfStr ts || string.IsNullOrWhiteSpace(ts.Text))
            Add(report, "TITLE", report.HasXmp ? "Warning" : "Error", "The document has no title in its document information dictionary.");
        if (info is null || info["Producer"] is not PdfStr pgs || string.IsNullOrWhiteSpace(pgs.Text))
            Add(report, "PRODUCER", "Warning", "The document information dictionary has no Producer entry.");

        // Catalog /Lang
        if (cat?["Lang"] is not PdfStr lang || string.IsNullOrWhiteSpace(lang.Text))
            Add(report, "LANG", "Warning", "The document language (/Lang) is not set, which screen readers need.");
        report.HasStructureTree = cat is not null && file.Resolve(cat["StructTreeRoot"]) is PdfDict;
        if (!report.HasStructureTree) Add(report, "TAG", "Warning", "The document is not tagged (no structure tree).");

        // Fonts: list non-embedded fonts
        var nonEmbedded = new SortedDictionary<string, int>(StringComparer.Ordinal);
        int fontCount = 0;
        foreach (var obj in file.Objects.Values)
        {
            if (obj is not PdfDict d) continue;
            if (d["Type"] is not PdfName tn || tn.Value != "Font") continue;
            fontCount++;
            string baseFont = d["BaseFont"] is PdfName bn ? bn.Value : "(unnamed)";
            bool embedded = false;
            if (d["Subtype"] is PdfName st && st.Value == "Type0")
            {
                if (file.Resolve(d["DescendantFonts"]) is PdfArray df && df.Count > 0 && file.Resolve(df[0]) is PdfDict dfd)
                    embedded = HasFontFile(file, dfd);
            }
            else embedded = HasFontFile(file, d);
            if (!embedded) nonEmbedded[baseFont] = nonEmbedded.GetValueOrDefault(baseFont) + 1;
        }
        if (nonEmbedded.Count > 0)
        {
            var list = string.Join(", ", nonEmbedded.Keys);
            Add(report, "FONTS", "Error", $"{nonEmbedded.Values.Sum()} font resource(s) are not embedded and cannot be repaired automatically: {list}.",
                "PDF/A requires every font to be embedded. Re-create the document with embedded fonts or use Acrobat's full font embedding.");
        }
        else if (fontCount > 0) Add(report, "FONTS", "Info", "All font resources are embedded.");

        // JavaScript, actions and embedded files
        int jsCount = 0, aaCount = 0, lzwCount = 0, transparency = 0;
        foreach (var kv in file.Objects)
        {
            var o = kv.Value;
            if (o is PdfDict d)
            {
                if (d["S"] is PdfName sn && sn.Value == "JavaScript") jsCount++;
                if (d.ContainsKey("JS")) jsCount++;
                if (d.ContainsKey("AA"))
                {
                    var aa = file.Resolve(d["AA"]);
                    if (aa is PdfDict aad)
                    {
                        if (aad.Items.Values.Any(v => file.Resolve(v) is PdfDict ad && ad["S"] is PdfName asn && asn.Value == "JavaScript")) jsCount++;
                        else aaCount++;
                    }
                }
                if (d["SMask"] is not null && d["SMask"] is not PdfName smn) transparency++;
                if (d["BM"] is PdfName bm && bm.Value is not ("Normal" or "Compatible")) transparency++;
                if (d["BM"] is PdfArray bma && bma.Items.Any(x => x is PdfName bmn && bmn.Value is not ("Normal" or "Compatible"))) transparency++;
            }
            else if (o is PdfStream s)
            {
                if (HasFilter(s.Dict["Filter"], "LZWDecode") || HasFilter(s.Dict["Filter"], "LZW")) lzwCount++;
            }
        }
        if (cat?["OpenAction"] is { } oa && file.Resolve(oa) is PdfDict oad && (oad.ContainsKey("JS") || (oad["S"] is PdfName os && os.Value == "JavaScript"))) jsCount++;
        if (jsCount > 0) Add(report, "JAVASCRIPT", "Error", $"The document contains {jsCount} JavaScript action(s), which PDF/A forbids.");
        if (aaCount > 0) Add(report, "ACTIONS", "Warning", $"{aaCount} additional-action dictionaries are present; PDF/A restricts actions.");
        if (lzwCount > 0) Add(report, "LZW", "Error", $"{lzwCount} stream(s) use LZW compression, which PDF/A forbids.");
        if (transparency > 0) Add(report, "TRANSPARENCY", "Warning", $"{transparency} transparency-related graphics state entries were found (allowed in PDF/A-2, not in PDF/A-1).");

        var names = file.Resolve(cat?["Names"]) as PdfDict;
        if (names is not null && file.Resolve(names["EmbeddedFiles"]) is PdfDict ef && file.Resolve(ef["Names"]) is PdfArray efa && efa.Count > 0)
            Add(report, "EMBEDDED_FILES", "Warning", "The document contains embedded files; PDF/A-2 only allows embedded PDF/A files.");

        report.ErrorCount = report.Issues.Count(i => i.Severity == "Error");
        report.WarningCount = report.Issues.Count(i => i.Severity == "Warning");
        report.InfoCount = report.Issues.Count(i => i.Severity == "Info");
        report.Conforms = report.ErrorCount == 0;
        return report;
    }

    private static bool HasFontFile(PdfFile file, PdfDict font)
    {
        var fd = file.Resolve(font["FontDescriptor"]) as PdfDict;
        if (fd is null) return false;
        return fd["FontFile"] is not null || fd["FontFile2"] is not null || fd["FontFile3"] is not null;
    }

    private static bool HasFilter(PdfObj? filter, string name)
    {
        if (filter is PdfName n) return n.Value == name;
        if (filter is PdfArray a) return a.Items.Any(x => x is PdfName nn && nn.Value == name);
        return false;
    }

    private static void Add(PreflightReport r, string code, string severity, string message, string detail = "")
        => r.Issues.Add(new PreflightIssue { Code = code, Severity = severity, Message = message, Detail = detail });

    /// <summary>Rewrites a PDF towards PDF/A-2b: removes encryption and JavaScript, re-encodes LZW streams, sets metadata + XMP and embeds an sRGB output intent.</summary>
    public static PreflightReport Repair(string inputPath, string outputPath, PreflightOptions? options = null, string? password = null)
    {
        options ??= new PreflightOptions();
        var file = PdfFile.Load(inputPath, password);
        file.LoadAllObjects();

        // Remove encryption dictionary (the rewrite is always unencrypted).
        if (file.Trailer["Encrypt"] is PdfRef oldEnc) file.Objects.Remove(oldEnc.Num);
        file.Trailer.Items.Remove("Encrypt");
        file.Trailer.Items.Remove("Prev");
        file.Trailer.Items.Remove("XRefStm");

        var cat = file.EnsureCatalogDict();
        cat.SetName("Type", "Catalog");

        // Strip JavaScript and automatic actions.
        RemoveJsActions(file, cat);
        if (cat["OpenAction"] is { } oa)
        {
            var oad = file.Resolve(oa);
            if (oad is PdfArray || (oad is PdfDict od && (od.ContainsKey("JS") || (od["S"] is PdfName s && s.Value is "JavaScript" or "GoToR" or "URI" or "Launch" or "Sound" or "Movie"))))
                cat.Items.Remove("OpenAction");
        }
        if (cat["AA"] is not null) cat.Items.Remove("AA");
        if (file.Resolve(cat["Names"]) is PdfDict names && file.Resolve(names["JavaScript"]) is not null)
        {
            names.Items.Remove("JavaScript");
            names.Items.Remove("EF"); // not required, but avoids stale references
        }
        // Remove actions on all dictionaries (annotations, form fields, outlines, pages).
        foreach (var o in file.Objects.Values)
        {
            if (o is not PdfDict d) continue;
            if (d["A"] is { } aobj)
            {
                var ad = file.Resolve(aobj);
                if (ad is PdfDict aad && aad["S"] is PdfName asn && asn.Value is "JavaScript" or "Launch" or "Sound" or "Movie" or "ResetForm" or "SubmitForm" or "ImportData")
                    d.Items.Remove("A");
                else if (ad is PdfDict ac && ac.ContainsKey("JS")) d.Items.Remove("A");
            }
            if (d["AA"] is not null) d.Items.Remove("AA");
        }

        // Re-encode LZW streams with Flate (keeps the decoded bytes, replaces filter).
        foreach (var kv in file.Objects.ToList())
        {
            if (kv.Value is not PdfStream s) continue;
            if (HasFilter(s.Dict["Filter"], "LZWDecode") || HasFilter(s.Dict["Filter"], "LZW"))
            {
                try
                {
                    var decoded = PdfFilters.Decode(s);
                    var raw = PdfFilters.Deflate(decoded);
                    s.Raw = raw;
                    s.Dict.Items.Remove("DecodeParms");
                    s.Dict.Items.Remove("DP");
                    s.Dict.SetName("Filter", "FlateDecode").Set("Length", raw.Length);
                }
                catch { }
            }
        }

        // Language + viewer preferences.
        cat["Lang"] = new PdfStr(options.Language);
        var vp = file.Resolve(cat["ViewerPreferences"]) as PdfDict ?? new PdfDict();
        vp["DisplayDocTitle"] = PdfBool.True;
        cat["ViewerPreferences"] = vp;

        // Document information dictionary.
        var infoRef = file.Trailer["Info"] as PdfRef;
        PdfDict info;
        if (infoRef is not null && file.GetObject(infoRef.Num) is PdfDict existing) info = existing;
        else
        {
            info = new PdfDict();
            int num = file.AddObject(info);
            file.Trailer["Info"] = new PdfRef(num);
        }
        string title = string.IsNullOrWhiteSpace(options.Title)
            ? (info["Title"] is PdfStr oldTitle && !string.IsNullOrWhiteSpace(oldTitle.Text) ? oldTitle.Text : "Untitled document")
            : options.Title!;
        string author = options.Author ?? (info["Author"] as PdfStr)?.Text ?? "";
        string subject = options.Subject ?? (info["Subject"] as PdfStr)?.Text ?? "";
        string keywords = options.Keywords ?? (info["Keywords"] as PdfStr)?.Text ?? "";
        info["Title"] = new PdfStr(title);
        info["Author"] = new PdfStr(author);
        info["Subject"] = new PdfStr(subject);
        info["Keywords"] = new PdfStr(keywords);
        info["Creator"] = new PdfStr(options.Creator);
        info["Producer"] = new PdfStr(options.Producer);
        var now = DateTimeOffset.Now;
        string pdfDate = DigitalSignatures.FormatPdfDate(now);
        if (info["CreationDate"] is not PdfStr) info["CreationDate"] = new PdfStr(pdfDate);
        info["ModDate"] = new PdfStr(pdfDate);

        // XMP metadata with PDF/A identification.
        string iso = now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
        string xmpXml =
            "<?xpacket begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n" +
            "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\" x:xmptk=\"" + EscapeXml(options.Producer) + "\">\n" +
            " <rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">\n" +
            "  <rdf:Description rdf:about=\"\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:xmp=\"http://ns.adobe.com/xap/1.0/\" xmlns:pdf=\"http://ns.adobe.com/pdf/1.3/\" xmlns:pdfaid=\"http://www.aiim.org/pdfa/ns/id/\">\n" +
            "   <dc:format>application/pdf</dc:format>\n" +
            $"   <dc:title><rdf:Alt><rdf:li xml:lang=\"x-default\">{EscapeXml(title)}</rdf:li></rdf:Alt></dc:title>\n" +
            $"   <dc:creator><rdf:Seq><rdf:li>{EscapeXml(author)}</rdf:li></rdf:Seq></dc:creator>\n" +
            $"   <dc:description><rdf:Alt><rdf:li xml:lang=\"x-default\">{EscapeXml(subject)}</rdf:li></rdf:Alt></dc:description>\n" +
            $"   <pdf:Keywords>{EscapeXml(keywords)}</pdf:Keywords>\n" +
            $"   <pdf:Producer>{EscapeXml(options.Producer)}</pdf:Producer>\n" +
            $"   <xmp:CreatorTool>{EscapeXml(options.Creator)}</xmp:CreatorTool>\n" +
            $"   <xmp:CreateDate>{iso}</xmp:CreateDate>\n" +
            $"   <xmp:ModifyDate>{iso}</xmp:ModifyDate>\n" +
            $"   <xmp:MetadataDate>{iso}</xmp:MetadataDate>\n" +
            $"   <pdfaid:part>2</pdfaid:part>\n" +
            $"   <pdfaid:conformance>B</pdfaid:conformance>\n" +
            "  </rdf:Description>\n" +
            " </rdf:RDF>\n" +
            "</x:xmpmeta>\n" +
            "<?xpacket end=\"w\"?>\n";
        var xmpBytes = Encoding.UTF8.GetBytes(xmpXml);
        var xmpRaw = PdfFilters.Deflate(xmpBytes);
        var xmpDict = new PdfDict().SetName("Type", "Metadata").SetName("Subtype", "XML").SetName("Filter", "FlateDecode").Set("Length", xmpRaw.Length);
        int xmpNum = file.AddObject(new PdfStream(xmpDict, xmpRaw));
        cat["Metadata"] = new PdfRef(xmpNum);

        // Output intent with sRGB ICC profile.
        byte[]? icc = options.IccProfile;
        if (icc is null || icc.Length == 0)
        {
            try { if (File.Exists(DefaultSrgbProfilePath)) icc = File.ReadAllBytes(DefaultSrgbProfilePath); }
            catch { icc = null; }
        }
        if (icc is { Length: > 0 })
        {
            var iccRaw = PdfFilters.Deflate(icc);
            var iccDict = new PdfDict().Set("N", 3).SetName("Filter", "FlateDecode").Set("Length", iccRaw.Length);
            int iccNum = file.AddObject(new PdfStream(iccDict, iccRaw));
            var oi = new PdfDict().SetName("Type", "OutputIntent").SetName("S", "GTS_PDFA1")
                .Set("OutputConditionIdentifier", options.OutputConditionIdentifier)
                .Set("OutputCondition", options.OutputCondition)
                .Set("RegistryName", "http://www.color.org")
                .Set("Info", options.OutputCondition)
                .Set("DestOutputProfile", new PdfRef(iccNum));
            int oiNum = file.AddObject(oi);
            cat["OutputIntents"] = new PdfArray(new PdfObj[] { new PdfRef(oiNum) });
        }

        file.Version = Math.Max(file.Version, 1.7);
        file.CollectGarbage();
        PdfWriter.WriteFull(file, outputPath);
        return Validate(outputPath);
    }

    private static void RemoveJsActions(PdfFile file, PdfDict cat)
    {
        var names = file.Resolve(cat["Names"]) as PdfDict;
        if (names is not null && names["JavaScript"] is not null) names.Items.Remove("JavaScript");
        var acro = file.Resolve(cat["AcroForm"]) as PdfDict;
        if (acro is not null) acro.Items.Remove("AA");
    }

    private static string EscapeXml(string s) => System.Security.SecurityElement.Escape(s) ?? "";
}
