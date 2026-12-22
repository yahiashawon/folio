using System.Globalization;
using System.Text;

namespace PdfReader.Core.Pdf;

// ---------------------------------------------------------------------------------------------------
// Page organizer: reorder, delete, duplicate, rotate, insert blank/imported pages, extract.
// ---------------------------------------------------------------------------------------------------

/// <summary>One output page in a page organizer plan. SourceIndex is a 0-based page index; Blank ignores it.</summary>
public sealed record PagePlanEntry(int SourceIndex, int RotateDelta = 0, bool Blank = false, double Width = 612, double Height = 792);

public static class PageOrganizer
{
    private static readonly string[] InheritableKeys = { "MediaBox", "CropBox", "Resources", "Rotate" };

    public static int NormalizeRotation(double raw)
    {
        int deg = (int)Math.Round(raw / 90.0) * 90;
        deg %= 360;
        if (deg < 0) deg += 360;
        return deg;
    }

    private static List<(PdfDict Page, PdfRef? Ref)> WalkPages(PdfFile file)
    {
        var list = new List<(PdfDict, PdfRef?)>();
        var seen = new HashSet<int>();
        void Walk(PdfObj? nodeRef)
        {
            if (nodeRef is PdfRef r && !seen.Add(r.Num)) return;
            if (file.Resolve(nodeRef) is not PdfDict node) return;
            var type = (node["Type"] as PdfName)?.Value;
            var kids = file.Resolve(node["Kids"]) as PdfArray;
            if (type == "Pages" && kids is not null)
            {
                foreach (var kid in kids.Items) Walk(kid);
            }
            else list.Add((node, nodeRef as PdfRef));
        }
        Walk(file.Catalog?["Pages"]);
        return list;
    }

    private static PdfObj? Inherited(PdfFile file, PdfDict page, string key)
    {
        PdfObj? node = page;
        int guard = 0;
        while (node is not null && guard++ < 64)
        {
            var d = file.Resolve(node) as PdfDict;
            if (d is null) break;
            if (d[key] is { } value) return value;
            node = d["Parent"];
        }
        return null;
    }

    /// <summary>The page's effective /Rotate in degrees (0, 90, 180 or 270), including inherited values.</summary>
    public static int RotationOf(PdfFile file, PdfDict page)
    {
        var raw = page["Rotate"] ?? Inherited(file, page, "Rotate");
        double deg = file.Resolve(raw) is PdfNum n ? n.Value : 0;
        return NormalizeRotation(deg);
    }

    public static void RotatePage(PdfFile file, int pageIndex, int deltaDegrees)
    {
        var pages = file.GetPages();
        if (pageIndex < 0 || pageIndex >= pages.Count) throw new PdfException("Page not found.");
        var page = pages[pageIndex];
        page["Rotate"] = new PdfNum(NormalizeRotation(RotationOf(file, page) + deltaDegrees));
    }

    private sealed class Snapshot
    {
        public required List<PdfDict> Pages { get; init; }
        public required List<PdfRef> Refs { get; init; }
        public required List<Dictionary<string, PdfObj>> Inherited { get; init; }
    }

    private static Snapshot TakeSnapshot(PdfFile file)
    {
        var walked = WalkPages(file);
        var pages = new List<PdfDict>();
        var refs = new List<PdfRef>();
        var inherited = new List<Dictionary<string, PdfObj>>();
        foreach (var (page, pageRef) in walked)
        {
            pages.Add(page);
            if (pageRef is not null) refs.Add(pageRef);
            else refs.Add(new PdfRef(file.AddObject(page)));
            var own = new Dictionary<string, PdfObj>();
            foreach (var key in InheritableKeys)
                if (!page.ContainsKey(key) && Inherited(file, page, key) is { } v) own[key] = v;
            inherited.Add(own);
        }
        return new Snapshot { Pages = pages, Refs = refs, Inherited = inherited };
    }

    private static void RebuildTree(PdfFile file, IReadOnlyList<PdfDict> pages, IReadOnlyList<PdfRef> refs, IReadOnlyList<Dictionary<string, PdfObj>> ownAttrs)
    {
        if (pages.Count == 0) throw new PdfException("A PDF must contain at least one page.");
        var root = new PdfDict().SetName("Type", "Pages").Set("Count", pages.Count);
        var kids = new PdfArray();
        foreach (var r in refs) kids.Add(r);
        root["Kids"] = kids;
        var rootRef = new PdfRef(file.AddObject(root));
        for (int i = 0; i < pages.Count; i++)
        {
            var page = pages[i];
            foreach (var kv in ownAttrs[i])
                if (!page.ContainsKey(kv.Key)) page[kv.Key] = kv.Value;
            page["Parent"] = rootRef;
        }
        file.EnsureCatalogDict()["Pages"] = rootRef;
    }

    private static PdfDict BlankPage(double width, double height)
        => new PdfDict().SetName("Type", "Page")
            .Set("MediaBox", new PdfArray(new PdfObj[] { new PdfNum(0), new PdfNum(0), new PdfNum(width), new PdfNum(height) }))
            .Set("Resources", new PdfDict());

    /// <summary>Deep-clones pages (and every object they reference) between PDFs, sharing cloned resources across the selection.</summary>
    private sealed class PageCloner
    {
        private readonly PdfFile _target;
        private readonly PdfFile _source;
        private readonly List<PdfDict> _sourcePages;
        private readonly List<PdfRef?> _sourceRefs;
        private readonly HashSet<int> _sourcePageNums = new();
        private readonly Dictionary<int, PdfObj> _memo = new();

        public PageCloner(PdfFile target, PdfFile source)
        {
            _target = target;
            _source = source;
            var walked = WalkPages(source);
            _sourcePages = walked.Select(w => w.Page).ToList();
            _sourceRefs = walked.Select(w => w.Ref).ToList();
            foreach (var r in _sourceRefs) if (r is not null) _sourcePageNums.Add(r.Num);
        }

        public List<(PdfDict Page, PdfRef Ref)> Clone(IReadOnlyList<int> indexes)
        {
            var results = new List<(PdfDict Page, PdfRef Ref)>(indexes.Count);
            foreach (int idx in indexes)
            {
                if (idx < 0 || idx >= _sourcePages.Count) throw new PdfException("A page selected for copying does not exist.");
                var page = new PdfDict();
                var r = new PdfRef(_target.AddObject(page));
                var srcNum = _sourceRefs[idx]?.Num ?? -1;
                if (srcNum > 0) _memo[srcNum] = r;
                results.Add((page, r));
            }
            for (int i = 0; i < indexes.Count; i++)
            {
                var src = _sourcePages[indexes[i]];
                var dst = results[i].Page;
                FillDict(dst, src, isPage: true);
                foreach (var key in InheritableKeys)
                    if (!src.ContainsKey(key) && Inherited(_source, src, key) is { } v)
                        dst[key] = CloneValue(v);
            }
            return results;
        }

        /// <summary>Clones one standalone value (for example the trailer's Info reference) using the same memo.</summary>
        public PdfObj CloneSingle(PdfObj value) => CloneValue(value);

        private void FillDict(PdfDict dest, PdfDict source, bool isPage)
        {
            foreach (var kv in source.Items)
            {
                if (isPage && kv.Key == "Parent") continue;
                // Drop back-references/destinations that point at pages outside the copied selection.
                if ((kv.Key is "P" or "Dest" or "D") && kv.Value is PdfRef pr && _sourcePageNums.Contains(pr.Num) && !_memo.ContainsKey(pr.Num))
                    continue;
                dest[kv.Key] = CloneValue(kv.Value);
            }
        }

        private PdfObj CloneValue(PdfObj? obj)
        {
            switch (obj)
            {
                case null:
                    return PdfNull.Instance;
                case PdfRef r:
                    if (_memo.TryGetValue(r.Num, out var mapped)) return mapped;
                    if (_sourcePageNums.Contains(r.Num)) return PdfNull.Instance;
                    var srcObj = _source.GetObject(r.Num);
                    if (srcObj is null or PdfNull) return PdfNull.Instance;
                    if (srcObj is PdfStream st)
                    {
                        var dict = new PdfDict();
                        foreach (var kv in st.Dict.Items) dict[kv.Key] = CloneValue(kv.Value);
                        dict["Length"] = new PdfNum(st.RawLength);
                        var ns = new PdfStream(dict, st);
                        var nr = new PdfRef(_target.AddObject(ns));
                        _memo[r.Num] = nr;
                        return nr;
                    }
                    if (srcObj is PdfDict sd)
                    {
                        var nd = new PdfDict();
                        var nr = new PdfRef(_target.AddObject(nd));
                        _memo[r.Num] = nr;
                        FillDict(nd, sd, isPage: false);
                        return nr;
                    }
                    {
                        var cloned = CloneDirect(srcObj);
                        var nr = new PdfRef(_target.AddObject(cloned));
                        _memo[r.Num] = nr;
                        return nr;
                    }
                default:
                    return CloneDirect(obj);
            }
        }

        private PdfObj CloneDirect(PdfObj obj)
        {
            switch (obj)
            {
                case PdfDict d:
                {
                    var nd = new PdfDict();
                    FillDict(nd, d, isPage: false);
                    return nd;
                }
                case PdfArray a:
                {
                    var na = new PdfArray();
                    foreach (var item in a.Items) na.Add(CloneValue(item));
                    return na;
                }
                case PdfStream s:
                {
                    var dict = new PdfDict();
                    foreach (var kv in s.Dict.Items) dict[kv.Key] = CloneValue(kv.Value);
                    dict["Length"] = new PdfNum(s.RawLength);
                    return new PdfStream(dict, s);
                }
                case PdfStr str:
                    return new PdfStr((byte[])str.Bytes.Clone(), str.Hex);
                case PdfName name:
                    return new PdfName(name.Value);
                case PdfNum num:
                    return new PdfNum(num.Value);
                case PdfBool flag:
                    return PdfBool.Of(flag.Value);
                case PdfNull:
                    return PdfNull.Instance;
                default:
                    return obj;
            }
        }
    }

    /// <summary>Applies an output-page plan. A source page used more than once is cloned for the extra occurrences; unused pages are removed.</summary>
    public static void ApplyPlan(PdfFile file, IReadOnlyList<PagePlanEntry> plan)
    {
        if (plan.Count == 0) throw new PdfException("A PDF must contain at least one page.");
        var snap = TakeSnapshot(file);
        var baseRot = snap.Pages.Select(p => RotationOf(file, p)).ToList();
        var used = new HashSet<int>();
        var cloner = new PageCloner(file, file);
        var pages = new List<PdfDict>();
        var refs = new List<PdfRef>();
        var attrs = new List<Dictionary<string, PdfObj>>();
        foreach (var entry in plan)
        {
            int delta = NormalizeRotation(entry.RotateDelta);
            if (entry.Blank)
            {
                var blank = BlankPage(Math.Max(1, entry.Width), Math.Max(1, entry.Height));
                pages.Add(blank);
                refs.Add(new PdfRef(file.AddObject(blank)));
                attrs.Add(new Dictionary<string, PdfObj>());
                continue;
            }
            int idx = entry.SourceIndex;
            if (idx < 0 || idx >= snap.Pages.Count) throw new PdfException("The page plan refers to a page that does not exist.");
            if (used.Add(idx))
            {
                var page = snap.Pages[idx];
                page["Rotate"] = new PdfNum(NormalizeRotation(baseRot[idx] + delta));
                pages.Add(page);
                refs.Add(snap.Refs[idx]);
                attrs.Add(snap.Inherited[idx]);
            }
            else
            {
                var clone = cloner.Clone(new[] { idx })[0];
                clone.Page["Rotate"] = new PdfNum(NormalizeRotation(baseRot[idx] + delta));
                pages.Add(clone.Page);
                refs.Add(clone.Ref);
                attrs.Add(new Dictionary<string, PdfObj>());
            }
        }
        RebuildTree(file, pages, refs, attrs);
    }

    /// <summary>Inserts blank pages after <paramref name="insertAfter"/> (use -1 to insert at the front). Returns the index of the first inserted page.</summary>
    public static int InsertBlankPages(PdfFile file, int insertAfter, int count, double width = 612, double height = 792)
    {
        if (count < 1) return -1;
        var snap = TakeSnapshot(file);
        var pages = new List<PdfDict>(snap.Pages);
        var refs = new List<PdfRef>(snap.Refs);
        var attrs = new List<Dictionary<string, PdfObj>>(snap.Inherited);
        int at = Math.Clamp(insertAfter + 1, 0, pages.Count);
        for (int i = 0; i < count; i++)
        {
            var blank = BlankPage(Math.Max(1, width), Math.Max(1, height));
            pages.Insert(at + i, blank);
            refs.Insert(at + i, new PdfRef(file.AddObject(blank)));
            attrs.Insert(at + i, new Dictionary<string, PdfObj>());
        }
        RebuildTree(file, pages, refs, attrs);
        return at;
    }

    /// <summary>Inserts copies of pages from <paramref name="source"/> after <paramref name="insertAfter"/> (-1 inserts at the front). Returns the first inserted index.</summary>
    public static int InsertPages(PdfFile target, PdfFile source, IReadOnlyList<int> sourceIndexes, int insertAfter)
    {
        if (sourceIndexes.Count == 0) return -1;
        var snap = TakeSnapshot(target);
        var cloned = new PageCloner(target, source).Clone(sourceIndexes);
        var pages = new List<PdfDict>(snap.Pages);
        var refs = new List<PdfRef>(snap.Refs);
        var attrs = new List<Dictionary<string, PdfObj>>(snap.Inherited);
        int at = Math.Clamp(insertAfter + 1, 0, pages.Count);
        for (int i = 0; i < cloned.Count; i++)
        {
            pages.Insert(at + i, cloned[i].Page);
            refs.Insert(at + i, cloned[i].Ref);
            attrs.Insert(at + i, new Dictionary<string, PdfObj>());
        }
        RebuildTree(target, pages, refs, attrs);
        return at;
    }

    /// <summary>Creates a new PDF containing copies of the selected pages (the source file is not modified).</summary>
    public static PdfFile ExtractPages(PdfFile source, IReadOnlyList<int> sourceIndexes)
    {
        if (sourceIndexes.Count == 0) throw new PdfException("Select at least one page to extract.");
        var output = PdfFile.CreateEmpty();
        try
        {
            var cloner = new PageCloner(output, source);
            var cloned = cloner.Clone(sourceIndexes);
            RebuildTree(output, cloned.Select(c => c.Page).ToList(), cloned.Select(c => c.Ref).ToList(),
                cloned.Select(_ => new Dictionary<string, PdfObj>()).ToList());
            if (source.Trailer["Info"] is { } info)
            {
                var copy = cloner.CloneSingle(info);
                if (copy is not PdfNull) output.Trailer["Info"] = copy;
            }
            if (source.Catalog?["Lang"] is PdfStr lang) output.EnsureCatalogDict()["Lang"] = new PdfStr(lang.Bytes.ToArray());
            return output;
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }

    public static List<string> SplitToFiles(PdfFile source, IReadOnlyList<(string Path, IReadOnlyList<int> Pages)> parts)
    {
        var written = new List<string>();
        foreach (var part in parts)
        {
            using var extracted = ExtractPages(source, part.Pages);
            extracted.CollectGarbage();
            PdfWriter.WriteFull(extracted, part.Path);
            written.Add(part.Path);
        }
        return written;
    }

    internal static bool HasPage(PdfFile file, int index)
    {
        var pages = file.GetPages();
        return index >= 0 && index < pages.Count;
    }
}

// ---------------------------------------------------------------------------------------------------
// Metadata / document properties
// ---------------------------------------------------------------------------------------------------

public sealed record PdfDocumentProperties(
    string Title, string Author, string Subject, string Keywords,
    string Creator, string Producer, string CreationDate, string ModificationDate, string Language)
{
    public static readonly PdfDocumentProperties Empty = new("", "", "", "", "", "", "", "", "");
}

public static class DocumentPropertiesTool
{
    public static PdfDocumentProperties Read(PdfFile file)
    {
        var info = file.Info;
        string Get(string key) => info is not null && file.Resolve(info[key]) is PdfStr s ? s.Text : "";
        var lang = file.Catalog is not null && file.Resolve(file.Catalog["Lang"]) is PdfStr ls ? ls.Text : "";
        return new PdfDocumentProperties(
            Get("Title"), Get("Author"), Get("Subject"), Get("Keywords"),
            Get("Creator"), Get("Producer"), Get("CreationDate"), Get("ModDate"), lang);
    }

    public static PdfDocumentProperties Read(string path, string? password = null) => Read(PdfFile.Load(path, password));

    public static void Apply(PdfFile file, PdfDocumentProperties props)
    {
        var info = file.Info;
        if (info is null)
        {
            info = new PdfDict();
            file.Trailer["Info"] = new PdfRef(file.AddObject(info));
        }
        Set(info, "Title", props.Title);
        Set(info, "Author", props.Author);
        Set(info, "Subject", props.Subject);
        Set(info, "Keywords", props.Keywords);
        Set(info, "Creator", props.Creator);
        Set(info, "Producer", props.Producer);
        Set(info, "CreationDate", props.CreationDate);
        Set(info, "ModDate", props.ModificationDate);
        var cat = file.EnsureCatalogDict();
        if (string.IsNullOrWhiteSpace(props.Language)) cat["Lang"] = null;
        else cat["Lang"] = new PdfStr(props.Language.Trim());
    }

    private static void Set(PdfDict info, string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) info[key] = null;
        else info[key] = new PdfStr(value.Trim());
    }

    /// <summary>Formats a date as a PDF date string, for example D:20261223153000+06'00'.</summary>
    public static string FormatPdfDate(DateTimeOffset date)
    {
        var offset = date.Offset;
        string sign = offset < TimeSpan.Zero ? "-" : "+";
        offset = offset.Duration();
        return $"D:{date:yyyyMMddHHmmss}{sign}{offset.Hours:00}'{offset.Minutes:00}'";
    }

    public static void Save(string inputPath, string outputPath, PdfDocumentProperties props, string? password = null)
    {
        using var file = PdfFile.Load(inputPath, password);
        Apply(file, props);
        file.CollectGarbage();
        PdfWriter.WriteFull(file, outputPath);
    }
}

// ---------------------------------------------------------------------------------------------------
// Bookmarks (PDF outlines)
// ---------------------------------------------------------------------------------------------------

public sealed record BookmarkEntry(string Title, int PageIndex, int Level, bool Bold = false, bool Italic = false, bool Open = false);

public static class BookmarkTools
{
    public static List<BookmarkEntry> List(PdfFile file)
    {
        var result = new List<BookmarkEntry>();
        var cat = file.Catalog;
        if (cat is null || file.Resolve(cat["Outlines"]) is not PdfDict root) return result;
        var pageIndexByRef = new Dictionary<int, int>();
        var pageRefs = CollectPageRefs(file);
        for (int i = 0; i < pageRefs.Count; i++) pageIndexByRef[pageRefs[i]] = i;
        var visited = new HashSet<int>();

        void Walk(PdfDict parent, int level)
        {
            PdfObj? cur = parent["First"];
            int guard = 0;
            while (cur is not null && guard++ < 100000)
            {
                if (cur is PdfRef cr && !visited.Add(cr.Num)) break;
                if (file.Resolve(cur) is not PdfDict item) break;
                string title = file.Resolve(item["Title"]) is PdfStr ts ? ts.Text : "";
                int page = ResolvePageIndex(file, item, pageIndexByRef);
                int flags = file.Resolve(item["F"]) is PdfNum fn ? (int)fn.Value : 0;
                bool open = file.Resolve(item["Count"]) is PdfNum cn && cn.Value > 0;
                result.Add(new BookmarkEntry(title, page, level, (flags & 2) != 0, (flags & 1) != 0, open));
                Walk(item, level + 1);
                cur = item["Next"];
            }
        }
        Walk(root, 0);
        return result;
    }

    public static List<BookmarkEntry> List(string path, string? password = null)
    {
        using var file = PdfFile.Load(path, password);
        return List(file);
    }

    private static List<int> CollectPageRefs(PdfFile file)
    {
        var refs = new List<int>();
        var rootRef = file.Catalog?["Pages"];
        void Walk(PdfObj? nodeRef)
        {
            var node = file.Resolve(nodeRef) as PdfDict;
            if (node is null) return;
            var type = (node["Type"] as PdfName)?.Value;
            var kids = file.Resolve(node["Kids"]) as PdfArray;
            if (type == "Pages" && kids is not null)
            {
                foreach (var kid in kids.Items) Walk(kid);
            }
            else refs.Add(nodeRef is PdfRef r ? r.Num : -1);
        }
        Walk(rootRef);
        return refs;
    }

    private static int ResolvePageIndex(PdfFile file, PdfDict item, Dictionary<int, int> pageIndexByRef)
    {
        PdfObj? dest = item["Dest"];
        if (dest is null && file.Resolve(item["A"]) is PdfDict action)
        {
            var s = (file.Resolve(action["S"]) as PdfName)?.Value;
            if (s == "GoTo") dest = action["D"];
        }
        for (int guard = 0; guard < 8 && dest is not null; guard++)
        {
            if (dest is PdfRef dr && file.Resolve(dest) is not PdfArray) { dest = file.Resolve(dest); continue; }
            var arr = file.Resolve(dest) as PdfArray;
            if (arr is null || arr.Count == 0) return -1;
            var first = arr[0];
            if (first is PdfRef pr && pageIndexByRef.TryGetValue(pr.Num, out int pi)) return pi;
            if (file.Resolve(first) is PdfDict named && named["D"] is not null) { dest = named["D"]; continue; }
            return -1;
        }
        return -1;
    }

    private sealed class OutlineNode
    {
        public required string Title;
        public required int PageIndex;
        public bool Bold, Italic, Open;
        public int Level;
        public int ObjectNumber;
        public PdfRef Ref => new(ObjectNumber);
        public OutlineNode? Parent;
        public List<OutlineNode> Children = new();
    }

    /// <summary>Replaces the document's bookmark tree with the supplied flat list (levels define nesting).</summary>
    public static void Apply(PdfFile file, IReadOnlyList<BookmarkEntry> entries)
    {
        var cat = file.EnsureCatalogDict();
        var pageRefs = CollectPageRefs(file);
        if (entries.Count == 0)
        {
            cat["Outlines"] = null;
            return;
        }
        // Normalise levels: first at 0, and never skip more than one level in one step.
        var norm = new List<BookmarkEntry>();
        int prevLevel = 0;
        foreach (var e in entries)
        {
            int page = e.PageIndex;
            if (page < 0 || page >= pageRefs.Count || pageRefs[page] < 0)
                throw new PdfException($"Bookmark '{e.Title}' points to a page that does not exist.");
            int level = norm.Count == 0 ? 0 : Math.Clamp(e.Level, 0, prevLevel + 1);
            norm.Add(e with { Title = string.IsNullOrWhiteSpace(e.Title) ? "Bookmark" : e.Title.Trim(), PageIndex = page, Level = level });
            prevLevel = level;
        }

        var roots = new List<OutlineNode>();
        var stack = new Stack<OutlineNode>();
        var all = new List<OutlineNode>();
        foreach (var e in norm)
        {
            while (stack.Count > e.Level) stack.Pop();
            var node = new OutlineNode { Title = e.Title, PageIndex = e.PageIndex, Bold = e.Bold, Italic = e.Italic, Open = e.Open, Level = e.Level };
            if (stack.Count > 0 && stack.Peek().Level == e.Level - 1)
            {
                node.Parent = stack.Peek();
                node.Parent.Children.Add(node);
            }
            else
            {
                if (e.Level > 0) throw new PdfException("Bookmark levels must start at the first level and rise one at a time.");
                roots.Add(node);
            }
            stack.Push(node);
            all.Add(node);
        }

        foreach (var node in all) node.ObjectNumber = file.AddObject(new PdfDict());
        var rootDict = new PdfDict().SetName("Type", "Outlines").Set("Count", all.Count);
        var rootNum = file.AddObject(rootDict);
        var rootRef = new PdfRef(rootNum);

        int Descendants(OutlineNode n)
        {
            int count = 0;
            foreach (var c in n.Children) count += 1 + Descendants(c);
            return count;
        }

        void Build(IReadOnlyList<OutlineNode> children, PdfRef parentRef)
        {
            for (int i = 0; i < children.Count; i++)
            {
                var node = children[i];
                var dict = (PdfDict)file.Objects[node.ObjectNumber];
                dict["Title"] = new PdfStr(node.Title);
                dict["Parent"] = parentRef;
                if (i > 0) dict["Prev"] = children[i - 1].Ref;
                if (i + 1 < children.Count) dict["Next"] = children[i + 1].Ref;
                int flags = (node.Italic ? 1 : 0) | (node.Bold ? 2 : 0);
                if (flags != 0) dict["F"] = new PdfNum(flags);
                var box = PageBox.From(file, file.GetPages()[node.PageIndex]);
                dict["Dest"] = new PdfArray(new PdfObj[]
                {
                    new PdfRef(pageRefs[node.PageIndex]), new PdfName("XYZ"), new PdfNum(0), new PdfNum(box.T), PdfNull.Instance
                });
                if (node.Children.Count > 0)
                {
                    int desc = Descendants(node);
                    dict["Count"] = new PdfNum(node.Open ? desc : -desc);
                    dict["First"] = node.Children[0].Ref;
                    dict["Last"] = node.Children[^1].Ref;
                    Build(node.Children, node.Ref);
                }
            }
        }
        rootDict["First"] = roots[0].Ref;
        rootDict["Last"] = roots[^1].Ref;
        Build(roots, rootRef);
        cat["Outlines"] = rootRef;
    }

    public static void Save(string inputPath, string outputPath, IReadOnlyList<BookmarkEntry> entries, string? password = null)
    {
        using var file = PdfFile.Load(inputPath, password);
        Apply(file, entries);
        file.CollectGarbage();
        PdfWriter.WriteFull(file, outputPath);
    }
}

// ---------------------------------------------------------------------------------------------------
// Header & footer, watermark and Bates numbering overlays
// ---------------------------------------------------------------------------------------------------

public sealed class HeaderFooterOptions
{
    public string LeftHeader { get; set; } = "";
    public string CenterHeader { get; set; } = "";
    public string RightHeader { get; set; } = "";
    public string LeftFooter { get; set; } = "";
    public string CenterFooter { get; set; } = "";
    public string RightFooter { get; set; } = "";
    public double FontSize { get; set; } = 9;
    public AnnotationColor Color { get; set; } = new(64, 64, 64);
    public bool Bold { get; set; }
    public double Margin { get; set; } = 28;
    public double Opacity { get; set; } = 1;
    public int FirstPage { get; set; }
    public int LastPage { get; set; } = -1;
    public DateTimeOffset? Timestamp { get; set; }
    public string FileName { get; set; } = "";
}

public sealed class WatermarkOptions
{
    public string Text { get; set; } = "";
    public double FontSize { get; set; } = 72;
    public AnnotationColor Color { get; set; } = new(128, 128, 128);
    public bool Bold { get; set; }
    public double Opacity { get; set; } = 0.15;
    /// <summary>Counter-clockwise rotation in degrees on screen; 45 is the classic bottom-left to top-right diagonal.</summary>
    public double Angle { get; set; } = 45;
    public bool Tile { get; set; }
    public double TileSpacing { get; set; }
    public bool BehindContent { get; set; }
    public int FirstPage { get; set; }
    public int LastPage { get; set; } = -1;
}

public sealed class BatesOptions
{
    public string Prefix { get; set; } = "";
    public string Suffix { get; set; } = "";
    public long StartNumber { get; set; } = 1;
    public int Digits { get; set; } = 6;
    public string Position { get; set; } = "BottomRight";
    public double FontSize { get; set; } = 9;
    public AnnotationColor Color { get; set; } = new(0, 0, 0);
    public bool Bold { get; set; }
    public double Margin { get; set; } = 28;
    public double Opacity { get; set; } = 1;
    public int FirstPage { get; set; }
    public int LastPage { get; set; } = -1;
}

public static class PageOverlay
{
    private static string Fmt(double v) => PdfWriter.FormatNumber(v);

    private static (double W, double H, double Rx, double Ry, double Ux, double Uy) DisplayFrame(PageBox box)
        => box.Rot switch
        {
            1 => (box.DispW, box.DispH, 0, 1, -1, 0),
            2 => (box.DispW, box.DispH, -1, 0, 0, -1),
            3 => (box.DispW, box.DispH, 0, -1, 1, 0),
            _ => (box.DispW, box.DispH, 1, 0, 0, 1),
        };

    private static string? EnsureOpacityState(PdfFile file, PdfDict page, double opacity)
    {
        if (opacity >= 0.999) return null;
        opacity = Math.Clamp(opacity, 0.01, 1);
        var res = file.GetPageResources(page);
        if (res is null) { res = new PdfDict(); page["Resources"] = res; }
        PdfDict gs;
        if (file.Resolve(res["ExtGState"]) is PdfDict existing) gs = existing;
        else { gs = new PdfDict(); res["ExtGState"] = gs; }
        string name = "FoGS"; int n = 1;
        while (gs.ContainsKey(name)) name = "FoGS" + (n++);
        var state = new PdfDict().SetName("Type", "ExtGState").Set("ca", opacity).Set("CA", opacity);
        gs[name] = new PdfRef(file.AddObject(state));
        return name;
    }

    private static void AppendContent(PdfFile file, PdfDict page, string fragment, bool prepend = false)
    {
        var extra = Encoding.Latin1.GetBytes(fragment);
        var newRef = new PdfRef(file.AddObject(ContentEditor.MakeFlateStream(extra)));
        if (!prepend)
        {
            var existing = page["Contents"];
            if (existing is null) page["Contents"] = newRef;
            else if (existing is PdfArray arr) arr.Add(newRef);
            else if (existing is PdfRef r && file.Resolve(r) is PdfArray existingArr) existingArr.Add(newRef);
            else
            {
                var joined = new PdfArray();
                joined.Add(existing);
                joined.Add(newRef);
                page["Contents"] = joined;
            }
            return;
        }
        var first = new PdfArray();
        first.Add(newRef);
        var old = page["Contents"];
        if (old is null) { page["Contents"] = first; return; }
        if (old is PdfArray oldArr) { foreach (var o in oldArr.Items) first.Add(o); }
        else if (old is PdfRef oldRef && file.Resolve(oldRef) is PdfArray indirect) { foreach (var o in indirect.Items) first.Add(o); }
        else first.Add(old);
        page["Contents"] = first;
    }

    private static string Matrix(PageBox box, double x, double y, double angleCcw, out (double W, double H) frame)
    {
        var f = DisplayFrame(box);
        frame = (f.W, f.H);
        double a = angleCcw * Math.PI / 180.0;
        double cos = Math.Cos(a), sin = Math.Sin(a);
        // Screen (display, y down) text axes for a counter-clockwise angle: x = (cos, -sin), up = (-sin, -cos).
        double xdx = cos, xdy = -sin, udx = -sin, udy = -cos;
        double ax = xdx * f.Rx - xdy * f.Ux;
        double ay = xdx * f.Ry - xdy * f.Uy;
        double bx = udx * f.Rx - udy * f.Ux;
        double by = udx * f.Ry - udy * f.Uy;
        var (ox, oy) = box.InversePoint(x, y);
        return $"{Fmt(ax)} {Fmt(ay)} {Fmt(bx)} {Fmt(by)} {Fmt(ox)} {Fmt(oy)} Tm\n";
    }

    private static string TextBlock(string fontName, double fontSize, AnnotationColor color, string? gsName,
        string matrix, string literal)
    {
        var sb = new StringBuilder();
        sb.Append("q\n");
        if (gsName is not null) sb.Append('/').Append(gsName).Append(" gs\n");
        sb.Append(Fmt(color.R / 255.0)).Append(' ').Append(Fmt(color.G / 255.0)).Append(' ').Append(Fmt(color.B / 255.0)).Append(" rg\n");
        sb.Append("BT\n/").Append(fontName).Append(' ').Append(Fmt(fontSize)).Append(" Tf\n");
        sb.Append(matrix);
        sb.Append(literal).Append(" Tj\nET\nQ\n");
        return sb.ToString();
    }

    private static string ExpandTokens(string template, PdfFile file, int pageIndex, int pageCount, DateTimeOffset now, string fileName)
    {
        if (string.IsNullOrEmpty(template) || template.IndexOf('{') < 0) return template;
        var props = DocumentPropertiesTool.Read(file);
        string title = string.IsNullOrWhiteSpace(props.Title) ? Path.GetFileNameWithoutExtension(fileName) : props.Title;
        return template
            .Replace("{page}", (pageIndex + 1).ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{pages}", pageCount.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{date}", now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{time}", now.ToString("HH:mm", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{title}", title, StringComparison.OrdinalIgnoreCase)
            .Replace("{filename}", string.IsNullOrEmpty(fileName) ? title : fileName, StringComparison.OrdinalIgnoreCase)
            .Replace("{author}", props.Author, StringComparison.OrdinalIgnoreCase)
            .Replace("{subject}", props.Subject, StringComparison.OrdinalIgnoreCase);
    }

    private static (int First, int Last) PageRange(int pageCount, int first, int last)
    {
        int f = Math.Clamp(first, 0, Math.Max(0, pageCount - 1));
        int l = last < 0 ? pageCount - 1 : Math.Clamp(last, 0, Math.Max(0, pageCount - 1));
        return (f, Math.Max(f, l));
    }

    public static int AddHeaderFooter(PdfFile file, HeaderFooterOptions o)
    {
        var pages = file.GetPages();
        if (pages.Count == 0) return 0;
        if (string.IsNullOrWhiteSpace(o.LeftHeader + o.CenterHeader + o.RightHeader + o.LeftFooter + o.CenterFooter + o.RightFooter)) return 0;
        double fs = Math.Clamp(o.FontSize, 4, 144);
        var (first, last) = PageRange(pages.Count, o.FirstPage, o.LastPage);
        var now = o.Timestamp ?? DateTimeOffset.Now;
        int touched = 0;
        for (int i = first; i <= last; i++)
        {
            var page = pages[i];
            var box = PageBox.From(file, page);
            var f = DisplayFrame(box);
            double W = f.W, H = f.H;
            string font = ContentEditor.EnsureHelveticaFont(file, page, o.Bold);
            string? gs = string.IsNullOrEmpty(o.CenterHeader + o.LeftHeader + o.RightHeader + o.LeftFooter + o.CenterFooter + o.RightFooter) ? null : EnsureOpacityState(file, page, o.Opacity);
            var sb = new StringBuilder();
            void Place(string template, bool header, int align)
            {
                string text = ExpandTokens(template ?? "", file, i, pages.Count, now, o.FileName);
                if (text.Length == 0) return;
                double tw = ContentEditor.MeasureHelvetica(text, fs);
                double x = align == 0 ? o.Margin : align == 1 ? (W - tw) / 2.0 : W - o.Margin - tw;
                double y = header ? o.Margin + fs * 0.82 : H - o.Margin - fs * 0.22;
                string matrix = Matrix(box, x, y, 0, out _);
                string lit = ContentEditor.EscapePdfText(text, out _);
                sb.Append(TextBlock(font, fs, o.Color, gs, matrix, lit));
            }
            Place(o.LeftHeader, true, 0); Place(o.CenterHeader, true, 1); Place(o.RightHeader, true, 2);
            Place(o.LeftFooter, false, 0); Place(o.CenterFooter, false, 1); Place(o.RightFooter, false, 2);
            if (sb.Length > 0)
            {
                AppendContent(file, page, sb.ToString());
                touched++;
            }
        }
        return touched;
    }

    public static int AddWatermark(PdfFile file, WatermarkOptions o)
    {
        if (string.IsNullOrWhiteSpace(o.Text)) return 0;
        var pages = file.GetPages();
        if (pages.Count == 0) return 0;
        double fs = Math.Clamp(o.FontSize, 4, 500);
        var (first, last) = PageRange(pages.Count, o.FirstPage, o.LastPage);
        string text = o.Text.Trim();
        string literal = ContentEditor.EscapePdfText(text, out _);
        double tw = ContentEditor.MeasureHelvetica(text, fs);
        double angle = double.IsNaN(o.Angle) || double.IsInfinity(o.Angle) ? 45 : o.Angle;
        int touched = 0;
        for (int i = first; i <= last; i++)
        {
            var page = pages[i];
            var box = PageBox.From(file, page);
            var f = DisplayFrame(box);
            double W = f.W, H = f.H;
            string font = ContentEditor.EnsureHelveticaFont(file, page, o.Bold);
            string? gs = EnsureOpacityState(file, page, o.Opacity);
            double a = angle * Math.PI / 180.0;
            double xdx = Math.Cos(a), xdy = -Math.Sin(a);
            double udx = -Math.Sin(a), udy = -Math.Cos(a);
            var sb = new StringBuilder();
            void PlaceCenter(double cx, double cy)
            {
                double ox = cx - (tw / 2.0) * xdx + 0.35 * fs * udx;
                double oy = cy - (tw / 2.0) * xdy + 0.35 * fs * udy;
                string matrix = Matrix(box, ox, oy, angle, out _);
                sb.Append(TextBlock(font, fs, o.Color, gs, matrix, literal));
            }
            if (!o.Tile)
            {
                PlaceCenter(W / 2.0, H / 2.0);
            }
            else
            {
                double sx = o.TileSpacing > 8 ? o.TileSpacing : Math.Max(tw + 72, fs * 4);
                double sy = o.TileSpacing > 8 ? o.TileSpacing : Math.Max(fs * 2.4, 48);
                for (double gy = -H / 2.0 - sy; gy <= H / 2.0 + sy + 0.01; gy += sy)
                    for (double gx = -W / 2.0 - sx; gx <= W / 2.0 + sx + 0.01; gx += sx)
                        PlaceCenter(W / 2.0 + gx, H / 2.0 + gy);
            }
            AppendContent(file, page, sb.ToString(), prepend: o.BehindContent);
            touched++;
        }
        return touched;
    }

    public static int AddBates(PdfFile file, BatesOptions o)
    {
        var pages = file.GetPages();
        if (pages.Count == 0) return 0;
        double fs = Math.Clamp(o.FontSize, 4, 144);
        var (first, last) = PageRange(pages.Count, o.FirstPage, o.LastPage);
        int digits = Math.Clamp(o.Digits, 1, 12);
        string pos = (o.Position ?? "BottomRight").Trim();
        int hAlign = pos.EndsWith("Left", StringComparison.OrdinalIgnoreCase) ? 0 : pos.EndsWith("Right", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
        bool top = pos.StartsWith("Top", StringComparison.OrdinalIgnoreCase);
        bool middle = pos.StartsWith("Center", StringComparison.OrdinalIgnoreCase) || pos.StartsWith("Middle", StringComparison.OrdinalIgnoreCase);
        long number = o.StartNumber;
        int touched = 0;
        for (int i = first; i <= last; i++, number++)
        {
            var page = pages[i];
            var box = PageBox.From(file, page);
            var f = DisplayFrame(box);
            double W = f.W, H = f.H;
            string text = (o.Prefix ?? "") + number.ToString("D" + digits, CultureInfo.InvariantCulture) + (o.Suffix ?? "");
            double tw = ContentEditor.MeasureHelvetica(text, fs);
            double x = hAlign == 0 ? o.Margin : hAlign == 1 ? (W - tw) / 2.0 : W - o.Margin - tw;
            double y = middle ? H / 2.0 + fs * 0.35 : top ? o.Margin + fs * 0.82 : H - o.Margin - fs * 0.22;
            string font = ContentEditor.EnsureHelveticaFont(file, page, o.Bold);
            string? gs = EnsureOpacityState(file, page, o.Opacity);
            string matrix = Matrix(box, x, y, 0, out _);
            string lit = ContentEditor.EscapePdfText(text, out _);
            AppendContent(file, page, TextBlock(font, fs, o.Color, gs, matrix, lit));
            touched++;
        }
        return touched;
    }
}
