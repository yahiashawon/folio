using System.Globalization;
using System.Text;

namespace PdfReader.Core.Pdf;

/// <summary>2D affine matrix using PDF row-vector convention: (x', y') = (x, y) * M.</summary>
public readonly record struct Mat2D(double A, double B, double C, double D, double E, double F)
{
    public static readonly Mat2D Identity = new(1, 0, 0, 1, 0, 0);
    public static Mat2D Translate(double tx, double ty) => new(1, 0, 0, 1, tx, ty);
    public static Mat2D Scale(double sx, double sy) => new(sx, 0, 0, sy, 0, 0);

    /// <summary>Returns this * m (this applied first, then m).</summary>
    public Mat2D Mul(Mat2D m) => new(
        A * m.A + B * m.C, A * m.B + B * m.D,
        C * m.A + D * m.C, C * m.B + D * m.D,
        E * m.A + F * m.C + m.E, E * m.B + F * m.D + m.F);

    public (double X, double Y) Apply(double x, double y) => (A * x + C * y + E, B * x + D * y + F);

    public double Det => A * D - B * C;

    public bool TryInvert(out Mat2D inv)
    {
        double det = Det;
        if (Math.Abs(det) < 1e-12) { inv = Identity; return false; }
        double a = D / det, b = -B / det, c = -C / det, d = A / det;
        inv = new Mat2D(a, b, c, d, -(E * a + F * c), -(E * b + F * d));
        return true;
    }
}

/// <summary>Page box (crop/media) and rotation helpers shared with PDFium's normalized display space (top-left origin, Y down).</summary>
public readonly record struct PageBox(double L, double B, double R, double T, int Rot)
{
    public double DispW => Rot is 1 or 3 ? T - B : R - L;
    public double DispH => Rot is 1 or 3 ? R - L : T - B;

    public static PageBox From(PdfFile file, PdfDict page)
    {
        var box = FindBox(file, page, "CropBox") ?? FindBox(file, page, "MediaBox");
        double l = 0, b = 0, r = 612, t = 792;
        if (box is { Count: 4 })
        {
            l = PdfFile.Num(box[0]); b = PdfFile.Num(box[1]); r = PdfFile.Num(box[2]); t = PdfFile.Num(box[3]);
        }
        if (r < l) (l, r) = (r, l);
        if (t < b) (b, t) = (t, b);
        double rot = 0;
        PdfObj? rotNode = page;
        for (int guard = 0; rotNode is not null && guard < 32; guard++)
        {
            var d = file.Resolve(rotNode) as PdfDict;
            if (d is null) break;
            if (d["Rotate"] is { } rv && file.Resolve(rv) is PdfNum rn) { rot = rn.Value; break; }
            rotNode = d["Parent"];
        }
        // /Rotate is stored in degrees (multiples of 90); keep it as quarter turns for the display-space helpers.
        int ri = (((int)Math.Round(rot / 90.0) % 4) + 4) % 4;
        return new PageBox(l, b, r, t, ri);
    }

    private static PdfArray? FindBox(PdfFile file, PdfDict page, string key)
    {
        PdfObj? node = page;
        int guard = 0;
        while (node is not null && guard++ < 32)
        {
            var d = file.Resolve(node) as PdfDict;
            if (d is null) break;
            if (d[key] is { } v && file.Resolve(v) is PdfArray arr && arr.Count >= 4) return arr;
            node = d["Parent"];
        }
        return null;
    }

    /// <summary>User-space rectangle (left, bottom, right, top) to normalized display rect.</summary>
    public PdfRect Forward(double xl, double yb, double xr, double yt)
    {
        switch (Rot)
        {
            case 1: return PdfRect.FromEdges(yb - B, xl - L, yt - B, xr - L);
            case 2: return PdfRect.FromEdges(R - xr, yt - B, R - xl, yb - B);
            case 3: return PdfRect.FromEdges(T - yt, R - xr, T - yb, R - xl);
            default: return PdfRect.FromEdges(xl - L, T - yt, xr - L, T - yb);
        }
    }

    /// <summary>Normalized display rect to user space (left, bottom, right, top).</summary>
    public (double L, double B, double R, double T) Inverse(PdfRect d)
    {
        double dl = d.Left, dt = d.Top, dr = d.Right, db = d.Bottom;
        switch (Rot)
        {
            case 1: return (dt + L, dl + B, db + L, dr + B);
            case 2: return (R - dr, db + B, R - dl, dt + B);
            case 3: return (R - db, T - dr, R - dt, T - dl);
            default: return (dl + L, T - db, dr + L, T - dt);
        }
    }

    public (double X, double Y) InversePoint(double x, double y)
    {
        return Rot switch
        {
            1 => (y + L, x + B),
            2 => (R - x, y + B),
            3 => (R - y, T - x),
            _ => (x + L, T - y),
        };
    }
    public (double X, double Y) ForwardPoint(double x, double y)
    {
        return Rot switch
        {
            1 => (y - B, x - L),
            2 => (R - x, y - B),
            3 => (T - y, R - x),
            _ => (x - L, T - y),
        };
    }
}

/// <summary>One operation parsed from a content stream, keeping its original byte slice so untouched streams round-trip exactly.</summary>
public sealed class ContentOp
{
    public string Op { get; init; } = "";
    public List<PdfObj> Args { get; init; } = new();
    public int Start { get; init; }
    public int End { get; init; }
    public double Num(int index, double fallback = 0) => index >= 0 && index < Args.Count && Args[index] is PdfNum n ? n.Value : fallback;
}

/// <summary>A parsed PDF content stream.</summary>
public sealed class ContentStreamDoc
{
    public byte[] Data { get; }
    public List<ContentOp> Ops { get; }

    private ContentStreamDoc(byte[] data, List<ContentOp> ops) { Data = data; Ops = ops; }

    public static ContentStreamDoc Parse(byte[] data)
    {
        var ops = new List<ContentOp>();
        var p = new PdfParser(data, 0);
        var args = new List<PdfObj>();
        int opStart = 0;
        while (true)
        {
            p.SkipWhitespace();
            if (p.Pos >= data.Length) break;
            int tokStart = p.Pos;
            byte c = data[p.Pos];
            bool operandStart = c == '/' || c == '(' || c == '<' || c == '[' || c == '+' || c == '-' || c == '.' || (c >= '0' && c <= '9');
            if (operandStart)
            {
                PdfObj? obj = null;
                try { obj = p.ReadObject(); } catch { obj = null; }
                if (p.Pos == tokStart) p.Pos++;
                args.Add(obj ?? PdfNull.Instance);
                continue;
            }
            string kw = p.ReadKeyword();
            if (kw.Length == 0)
            {
                // Stray delimiter (']' '>' ')' etc.): skip and resync the slice start.
                p.Pos++;
                opStart = p.Pos;
                args.Clear();
                continue;
            }
            if (kw is "true" or "false" or "null")
            {
                args.Add(kw == "true" ? PdfBool.True : kw == "false" ? PdfBool.False : PdfNull.Instance);
                continue;
            }
            if (kw == "BI")
            {
                SkipInlineImage(p, data);
                ops.Add(new ContentOp { Op = "BI", Args = new List<PdfObj>(), Start = opStart, End = p.Pos });
                args = new List<PdfObj>();
                opStart = p.Pos;
                continue;
            }
            ops.Add(new ContentOp { Op = kw, Args = args, Start = opStart, End = p.Pos });
            args = new List<PdfObj>();
            opStart = p.Pos;
        }
        return new ContentStreamDoc(data, ops);
    }

    private static void SkipInlineImage(PdfParser p, byte[] data)
    {
        while (p.Pos < data.Length)
        {
            p.SkipWhitespace();
            int before = p.Pos;
            string kw = p.ReadKeyword();
            if (kw == "ID") break;
            if (kw.Length == 0) { p.Pos++; continue; }
            p.SkipWhitespace();
            if (p.Pos < data.Length)
            {
                byte c = data[p.Pos];
                if (c == '/' || c == '(' || c == '<' || c == '[' || (c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.') p.ReadObject();
                else p.ReadKeyword();
            }
            if (p.Pos == before) p.Pos++;
        }
        // One whitespace byte follows ID, then binary data until whitespace + EI + delimiter/whitespace/end.
        if (p.Pos < data.Length) p.Pos++;
        int i = p.Pos;
        while (i + 1 < data.Length)
        {
            if (data[i] == (byte)'E' && data[i + 1] == (byte)'I'
                && (i == 0 || PdfParser.IsWhitespace(data[i - 1]))
                && (i + 2 >= data.Length || PdfParser.IsWhitespace(data[i + 2]) || PdfParser.IsDelimiter(data[i + 2])))
            {
                p.Pos = i + 2;
                return;
            }
            i++;
        }
        p.Pos = data.Length;
    }

    public string SliceText(int index)
    {
        var op = Ops[index];
        return Encoding.Latin1.GetString(Data, op.Start, Math.Max(0, op.End - op.Start));
    }

    /// <summary>Rebuilds the stream bytes. <paramref name="rewrite"/> returns null to keep the original slice, or replacement text ("" removes it).</summary>
    public byte[] Rebuild(Func<int, string?> rewrite)
    {
        var ms = new MemoryStream();
        var sep = new byte[] { (byte)'\n' };
        for (int i = 0; i < Ops.Count; i++)
        {
            var op = Ops[i];
            var replacement = rewrite(i);
            if (replacement is null)
            {
                int len = Math.Max(0, op.End - op.Start);
                ms.Write(Data, op.Start, len);
                ms.Write(sep, 0, 1);
            }
            else if (replacement.Length > 0)
            {
                var b = Encoding.Latin1.GetBytes(replacement);
                ms.Write(b, 0, b.Length);
                ms.Write(sep, 0, 1);
            }
        }
        return ms.ToArray();
    }
}

/// <summary>A run of text drawn by a single show operator.</summary>
public sealed class TextRun
{
    public int OpIndex { get; init; }
    public string Text { get; init; } = "";
    public PdfRect Rect { get; init; }
    public double FontSize { get; init; }
    public bool Invisible { get; init; }
    public string FontRes { get; init; } = "";
    // User-space text frame: unit x/y directions and baseline origin.
    public double Ux { get; init; } = 1;
    public double Uy { get; init; }
    public double Vx { get; init; }
    public double Vy { get; init; } = 1;
    public double Ox { get; init; }
    public double Oy { get; init; }
    public double UserFontSize { get; init; }
    public int BtOpIndex { get; init; } = -1;
    public int EtOpIndex { get; init; } = -1;
    /// <summary>Current non-stroking (fill) colour when the text was shown.</summary>
    public AnnotationColor FillColor { get; init; } = new(20, 20, 20);
    /// <summary>True when the original font was a bold face, so replacement text keeps the weight.</summary>
    public bool Bold { get; init; }
}

/// <summary>One visual line of text, grouped from show runs.</summary>
public sealed class TextLine
{
    public int PageIndex { get; set; }
    public string Text { get; set; } = "";
    public PdfRect Rect { get; set; }
    public double FontSize { get; set; }
    public List<int> RunIndices { get; } = new();
    public TextRun? FirstRun { get; internal set; }
    /// <summary>Fill colour of the line's first run, so replacement text keeps the original ink colour.</summary>
    public AnnotationColor Color { get; set; } = new(20, 20, 20);
}

/// <summary>Image XObject exposed on a page.</summary>
public sealed class PageImageInfo
{
    public string ResourceName { get; init; } = "";
    public int ObjectNum { get; init; }
    public int PixelWidth { get; init; }
    public int PixelHeight { get; init; }
    public string Filter { get; init; } = "";
    public string ColorSpace { get; init; } = "";
    public int PlacementCount { get; set; }
    public PdfRect? Placement { get; set; }
}

/// <summary>Decoded RGB image payload used to replace an image XObject.</summary>
public sealed class ImageData
{
    public int Width { get; init; }
    public int Height { get; init; }
    /// <summary>RGB, three bytes per pixel, tightly packed.</summary>
    public byte[] Rgb { get; init; } = Array.Empty<byte>();
    /// <summary>Optional 8-bit alpha mask (one byte per pixel).</summary>
    public byte[]? Alpha { get; init; }
}

public sealed class RedactionResult
{
    public int PageIndex { get; init; }
    public int TextRunsRemoved { get; set; }
    public int ImagesRemoved { get; set; }
    public int AnnotsRemoved { get; set; }
}

public sealed class TextEditResult
{
    public bool Changed { get; init; }
    public string Message { get; init; } = "";
    public int LinesRemoved { get; init; }
    public int LinesAdded { get; init; }
}

/// <summary>An OCR word in normalized display space (origin top-left, points).</summary>
public sealed class OcrWord
{
    public string Text { get; set; } = "";
    public PdfRect Rect { get; set; }
}

public sealed class ColorConversionReport
{
    public int PagesProcessed { get; set; }
    public int ColorOperatorsRewritten { get; set; }
    public int ImagesSkipped { get; set; }
    public int FormsSkipped { get; set; }
}

public sealed class SeparationReport
{
    public int PagesProcessed { get; set; }
    public int ImagesSkipped { get; set; }
    public int FormsSkipped { get; set; }
    public List<string> Files { get; } = new();
}

/// <summary>Content-stream tools: text listing/editing, true redaction, OCR text layers, image replacement, colour conversion and separations.</summary>
public static class ContentEditor
{
    // ------------------------------------------------------------------ stream analysis

    internal sealed class FormUse
    {
        public int OpIndex;
        public string Name = "";
        public PdfRect BBox;
        public bool IsImage;
        public bool IsForm;
        public int XObjectNum = -1;
        public PdfStream? FormStream;
        public StreamAnalysis? Child;
    }

    internal sealed class StreamAnalysis
    {
        public ContentStreamDoc Doc = null!;
        public PdfDict? Resources;
        public Mat2D Ctm;
        public List<TextRun> Runs = new();
        public List<FormUse> Uses = new();
    }

    internal static byte[] ReadPageContent(PdfFile file, PdfDict page, out List<int> streamNums)
    {
        streamNums = new List<int>();
        var c = page["Contents"];
        if (c is PdfRef r && file.Resolve(r) is PdfArray arr)
        {
            foreach (var it in arr.Items) if (it is PdfRef rr) streamNums.Add(rr.Num);
        }
        else if (c is PdfArray direct)
        {
            foreach (var it in direct.Items) if (it is PdfRef rr) streamNums.Add(rr.Num);
        }
        else if (c is PdfRef single) streamNums.Add(single.Num);
        var ms = new MemoryStream();
        bool any = false;
        foreach (int n in streamNums)
        {
            if (file.GetObject(n) is not PdfStream s) continue;
            byte[] bytes;
            try { bytes = s.Decode(); } catch { continue; }
            if (any) ms.WriteByte((byte)'\n');
            ms.Write(bytes, 0, bytes.Length);
            any = true;
        }
        return ms.ToArray();
    }

    internal static PdfStream MakeFlateStream(byte[] uncompressed)
    {
        var raw = PdfFilters.Deflate(uncompressed);
        var dict = new PdfDict().SetName("Filter", "FlateDecode").Set("Length", raw.Length);
        return new PdfStream(dict, raw);
    }

    internal static void SetPageContent(PdfFile file, PdfDict page, byte[] content)
    {
        var stream = MakeFlateStream(content);
        int num = file.AddObject(stream);
        page["Contents"] = new PdfRef(num);
    }

    internal static StreamAnalysis Analyze(PdfFile file, byte[] data, PdfDict? resources, Mat2D startCtm, PageBox box, int depth)
    {
        var doc = ContentStreamDoc.Parse(data);
        var a = new StreamAnalysis { Doc = doc, Resources = resources, Ctm = startCtm };
        var fonts = new Dictionary<string, FontMetrics>(StringComparer.Ordinal);
        if (resources is not null && file.Resolve(resources["Font"]) is PdfDict fontDict)
        {
            foreach (var kv in fontDict.Items)
                if (file.Resolve(kv.Value) is PdfDict fd) fonts[kv.Key] = FontMetrics.From(fd);
        }
        var gs = new GraphicsState { Ctm = startCtm };
        var stack = new Stack<GraphicsState>();
        var tm = Mat2D.Identity;
        var tlm = Mat2D.Identity;
        int btIndex = -1;
        // Last paint position for text ops that use ' (quote).
        for (int i = 0; i < doc.Ops.Count; i++)
        {
            var op = doc.Ops[i];
            switch (op.Op)
            {
                case "q": stack.Push(gs.Clone()); break;
                case "Q": if (stack.Count > 0) gs = stack.Pop(); break;
                case "cm":
                    if (op.Args.Count >= 6)
                    {
                        var m = new Mat2D(op.Num(0), op.Num(1), op.Num(2), op.Num(3), op.Num(4), op.Num(5));
                        gs.Ctm = m.Mul(gs.Ctm);
                    }
                    break;
                case "BT": tm = Mat2D.Identity; tlm = Mat2D.Identity; btIndex = i; break;
                case "ET": btIndex = -1; break;
                case "Tf":
                    if (op.Args.Count >= 2 && op.Args[0] is PdfName fn) { gs.Font = fn.Value; gs.FontSize = op.Num(1, 12); }
                    break;
                case "Tc": gs.CharSpace = op.Num(0); break;
                case "Tw": gs.WordSpace = op.Num(0); break;
                case "Tz": gs.HScale = op.Num(0, 100) / 100.0; break;
                case "TL": gs.Leading = op.Num(0); break;
                case "Ts": gs.Rise = op.Num(0); break;
                case "Tr": gs.Render = (int)op.Num(0); break;
                case "g":
                    gs.FillColor = FromColorOperand(op, 1);
                    break;
                case "rg":
                    gs.FillColor = FromColorOperand(op, 3);
                    break;
                case "k":
                    gs.FillColor = FromColorOperand(op, 4);
                    break;
                case "sc":
                case "scn":
                {
                    int n = op.Args.Count(a => a is PdfNum);
                    if (n is 1 or 3 or 4) gs.FillColor = FromColorOperand(op, n);
                    break;
                }
                case "Td":
                    tlm = Mat2D.Translate(op.Num(0), op.Num(1)).Mul(tlm);
                    tm = tlm;
                    break;
                case "TD":
                    gs.Leading = -op.Num(1);
                    tlm = Mat2D.Translate(op.Num(0), op.Num(1)).Mul(tlm);
                    tm = tlm;
                    break;
                case "Tm":
                    if (op.Args.Count >= 6)
                    {
                        tm = new Mat2D(op.Num(0), op.Num(1), op.Num(2), op.Num(3), op.Num(4), op.Num(5));
                        tlm = tm;
                    }
                    break;
                case "T*":
                    tlm = Mat2D.Translate(0, -gs.Leading).Mul(tlm);
                    tm = tlm;
                    break;
                case "Tj":
                case "'":
                case "\"":
                case "TJ":
                {
                    if (op.Op == "'") { tlm = Mat2D.Translate(0, -gs.Leading).Mul(tlm); tm = tlm; }
                    else if (op.Op == "\"")
                    {
                        gs.WordSpace = op.Num(0); gs.CharSpace = op.Num(1);
                        tlm = Mat2D.Translate(0, -gs.Leading).Mul(tlm); tm = tlm;
                    }
                    PdfObj? showArg = op.Op == "TJ" ? (op.Args.Count > 0 ? op.Args[0] : null)
                        : op.Op == "\"" ? (op.Args.Count > 2 ? op.Args[2] : null) : (op.Args.Count > 0 ? op.Args[0] : null);
                    var metrics = fonts.TryGetValue(gs.Font, out var fm) ? fm : FontMetrics.Default;
                    var run = InterpretShow(file, op, i, showArg, metrics, gs, tm, box, btIndex);
                    tm = Mat2D.Translate(run.Advance, 0).Mul(tm);
                    if (run.Run is not null) a.Runs.Add(run.Run);
                    break;
                }
                case "Do":
                {
                    if (op.Args.Count == 0 || op.Args[0] is not PdfName dn) break;
                    var (ux1, uy1) = gs.Ctm.Apply(0, 0);
                    var (ux2, uy2) = gs.Ctm.Apply(1, 1);
                    var use = new FormUse { OpIndex = i, Name = dn.Value };
                    if (resources is not null && file.Resolve(resources["XObject"]) is PdfDict xdict)
                    {
                        var resolved = file.Resolve(xdict[dn.Value]) as PdfStream;
                        if (resolved is not null)
                        {
                            if (xdumpNum(xdict[dn.Value]) is int xnum && xnum >= 0) use.XObjectNum = xnum;
                            var sub = resolved.Dict["Subtype"] as PdfName;
                            if (sub?.Value == "Image")
                            {
                                use.IsImage = true;
                                use.BBox = BBoxFromCorners(gs.Ctm, 0, 0, 1, 1, box);
                            }
                            else if (sub?.Value == "Form")
                            {
                                use.IsForm = true;
                                use.FormStream = resolved;
                                var fbox = file.Resolve(resolved.Dict["BBox"]) as PdfArray;
                                double bx0 = 0, by0 = 0, bx1 = 1, by1 = 1;
                                if (fbox is { Count: 4 }) { bx0 = PdfFile.Num(fbox[0]); by0 = PdfFile.Num(fbox[1]); bx1 = PdfFile.Num(fbox[2]); by1 = PdfFile.Num(fbox[3]); }
                                var fm = MatrixFromArray(file.Resolve(resolved.Dict["Matrix"]) as PdfArray);
                                var childCtm = fm.Mul(gs.Ctm);
                                use.BBox = BBoxFromCorners(gs.Ctm, bx0, by0, bx1, by1, box);
                                if (depth < 4)
                                {
                                    var childResources = file.Resolve(resolved.Dict["Resources"]) as PdfDict ?? resources;
                                    byte[] childBytes;
                                    try { childBytes = resolved.Decode(); } catch { childBytes = Array.Empty<byte>(); }
                                    use.Child = Analyze(file, childBytes, childResources, childCtm, box, depth + 1);
                                }
                            }
                        }
                    }
                    if (use.IsImage || use.IsForm) a.Uses.Add(use);
                    break;
                }
            }
        }
        return a;
    }

    private static int xdumpNum(PdfObj? o) => o is PdfRef r ? r.Num : -1;

    internal static Mat2D MatrixFromArray(PdfArray? arr)
    {
        if (arr is { Count: 6 }) return new Mat2D(PdfFile.Num(arr[0]), PdfFile.Num(arr[1]), PdfFile.Num(arr[2]), PdfFile.Num(arr[3]), PdfFile.Num(arr[4]), PdfFile.Num(arr[5]));
        return Mat2D.Identity;
    }

    internal static PdfRect BBoxFromCorners(Mat2D m, double x0, double y0, double x1, double y1, PageBox box)
    {
        var c1 = m.Apply(x0, y0); var c2 = m.Apply(x1, y0); var c3 = m.Apply(x1, y1); var c4 = m.Apply(x0, y1);
        double xl = Math.Min(Math.Min(c1.X, c2.X), Math.Min(c3.X, c4.X));
        double xr = Math.Max(Math.Max(c1.X, c2.X), Math.Max(c3.X, c4.X));
        double yb = Math.Min(Math.Min(c1.Y, c2.Y), Math.Min(c3.Y, c4.Y));
        double yt = Math.Max(Math.Max(c1.Y, c2.Y), Math.Max(c3.Y, c4.Y));
        return box.Forward(xl, yb, xr, yt);
    }

    private sealed class GraphicsState
    {
        public Mat2D Ctm = Mat2D.Identity;
        public string Font = "";
        public double FontSize = 12;
        public double CharSpace, WordSpace, HScale = 1, Leading, Rise;
        public int Render;
        public AnnotationColor FillColor = new(20, 20, 20);
        public GraphicsState Clone() => (GraphicsState)MemberwiseClone();
    }

    /// <summary>Converts gray / RGB / CMYK fill operands into display RGB (clamped 0..255).</summary>
    private static AnnotationColor FromColorOperand(ContentOp op, int components)
    {
        var nums = new List<double>(4);
        foreach (var a in op.Args) if (a is PdfNum n) nums.Add(n.Value);
        static byte B(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
        if (components == 1) { double g = nums.Count > 0 ? nums[0] : 0; return new AnnotationColor(B(g), B(g), B(g)); }
        if (components == 3) return nums.Count >= 3 ? new AnnotationColor(B(nums[0]), B(nums[1]), B(nums[2])) : new AnnotationColor(20, 20, 20);
        if (components == 4 && nums.Count >= 4)
        {
            double c = Math.Clamp(nums[0], 0, 1), m = Math.Clamp(nums[1], 0, 1), y = Math.Clamp(nums[2], 0, 1), k = Math.Clamp(nums[3], 0, 1);
            // Simple device-CMYK to sRGB approximation, adequate for re-drawing replacement text.
            double r = (1 - c) * (1 - k), g = (1 - m) * (1 - k), b = (1 - y) * (1 - k);
            return new AnnotationColor(B(r), B(g), B(b));
        }
        return new AnnotationColor(20, 20, 20);
    }

    private readonly record struct ShowResult(TextRun? Run, double Advance);

    private static ShowResult InterpretShow(PdfFile file, ContentOp op, int opIndex, PdfObj? arg, FontMetrics metrics, GraphicsState gs, Mat2D tm, PageBox box, int btIndex)
    {
        if (arg is null) return new ShowResult(null, 0);
        var M = tm.Mul(gs.Ctm);
        double fs = gs.FontSize;
        double th = gs.HScale;
        double pen = 0; // in text space units (already scaled by font size)
        var text = new StringBuilder();
        var minX = double.MaxValue; var maxX = double.MinValue;

        void ShowString(byte[] bytes)
        {
            int k = 0;
            while (k < bytes.Length)
            {
                if (metrics.TwoByte)
                {
                    if (k + 1 >= bytes.Length) break;
                    int code = (bytes[k] << 8) | bytes[k + 1];
                    k += 2;
                    double w = metrics.Width(code);
                    double dx = w / 1000.0 * fs * th + gs.CharSpace * th;
                    if (pen < minX) minX = pen;
                    pen += dx;
                    if (pen > maxX) maxX = pen;
                    text.Append(code >= 32 && code < 0xD800 ? char.ConvertFromUtf32(code) : "?");
                }
                else
                {
                    int code = bytes[k++];
                    double w = metrics.Width(code);
                    double dx = (w / 1000.0 * fs + gs.CharSpace + (code == 32 ? gs.WordSpace : 0)) * th;
                    if (pen < minX) minX = pen;
                    pen += dx;
                    if (pen > maxX) maxX = pen;
                    text.Append(WinAnsiChar(code));
                }
            }
        }

        if (arg is PdfStr s) ShowString(s.Bytes);
        else if (arg is PdfArray arr)
        {
            foreach (var item in arr.Items)
            {
                if (item is PdfStr ts) ShowString(ts.Bytes);
                else if (item is PdfNum num)
                {
                    double dx = -num.Value / 1000.0 * fs * th;
                    pen += dx;
                    if (dx < 0 && pen < minX) minX = pen;
                    if (dx > 0 && pen > maxX) maxX = pen;
                }
            }
        }
        double advance = pen;
        if (maxX < minX) { minX = 0; maxX = 0; }
        double asc = 0.80 * fs, desc = -0.22 * fs;
        double yLo = gs.Rise + desc, yHi = gs.Rise + asc;
        var p1 = M.Apply(minX, yLo); var p2 = M.Apply(maxX, yLo); var p3 = M.Apply(maxX, yHi); var p4 = M.Apply(minX, yHi);
        double xl = Math.Min(Math.Min(p1.X, p2.X), Math.Min(p3.X, p4.X));
        double xr = Math.Max(Math.Max(p1.X, p2.X), Math.Max(p3.X, p4.X));
        double yb = Math.Min(Math.Min(p1.Y, p2.Y), Math.Min(p3.Y, p4.Y));
        double yt = Math.Max(Math.Max(p1.Y, p2.Y), Math.Max(p3.Y, p4.Y));
        var rect = box.Forward(xl, yb, xr, yt);
        var origin = M.Apply(0, gs.Rise);
        // Unit directions of the text frame in user space.
        double ux = M.A, uy = M.B, vx = M.C, vy = M.D;
        double uLen = Math.Sqrt(ux * ux + uy * uy), vLen = Math.Sqrt(vx * vx + vy * vy);
        // Effective font size in display points from the matrix determinant.
        double detAbs = Math.Abs(M.Det);
        double effFs = fs * (detAbs > 1e-12 ? Math.Sqrt(detAbs) : (vLen > 1e-9 ? vLen : 1));
        if (uLen > 1e-9) { ux /= uLen; uy /= uLen; }
        if (vLen > 1e-9) { vx /= vLen; vy /= vLen; }
        var run = new TextRun
        {
            OpIndex = opIndex,
            Text = text.ToString(),
            Rect = rect,
            FontSize = effFs,
            Invisible = gs.Render == 3,
            FillColor = gs.FillColor,
            Bold = metrics.BoldScale > 1.01,
            FontRes = gs.Font,
            Ux = ux, Uy = uy, Vx = vx, Vy = vy,
            Ox = origin.X, Oy = origin.Y,
            UserFontSize = effFs,
            BtOpIndex = btIndex,
        };
        return new ShowResult(run, advance);
    }

    private static string WinAnsiChar(int code)
    {
        if (code < 0x20) return code == 9 ? " " : "";
        if (code < 0x7F) return ((char)code).ToString();
        if (code < 0xA0)
        {
            string[] map =
            {
                "\u20AC", "", "\u201A", "\u0192", "\u201E", "\u2026", "\u2020", "\u2021", "\u02C6", "\u2030", "\u0160", "\u2039", "\u0152", "", "\u017D", "",
                "", "\u2018", "\u2019", "\u201C", "\u201D", "\u2022", "\u2013", "\u2014", "\u02DC", "\u2122", "\u0161", "\u203A", "\u0153", "", "\u017E", "\u0178",
            };
            return map[code - 0x80];
        }
        return ((char)code).ToString();
    }

    /// <summary>Encodes text as WinAnsi (Latin-1 with typographic replacements) and escapes PDF literal string syntax.</summary>
    internal static string EscapePdfText(string text, out byte[] encoded)
    {
        var bytes = new List<byte>(text.Length);
        foreach (char ch in text)
        {
            if (ch == '\u20AC') bytes.Add(0x80);
            else if (ch == '\u201A') bytes.Add(0x82);
            else if (ch == '\u0192') bytes.Add(0x83);
            else if (ch == '\u201E') bytes.Add(0x84);
            else if (ch == '\u2026') bytes.Add(0x85);
            else if (ch == '\u2020') bytes.Add(0x86);
            else if (ch == '\u2021') bytes.Add(0x87);
            else if (ch == '\u2018') bytes.Add(0x91);
            else if (ch == '\u2019') bytes.Add(0x92);
            else if (ch == '\u201C') bytes.Add(0x93);
            else if (ch == '\u201D') bytes.Add(0x94);
            else if (ch == '\u2022') bytes.Add(0x95);
            else if (ch == '\u2013') bytes.Add(0x96);
            else if (ch == '\u2014') bytes.Add(0x97);
            else if (ch == '\u2122') bytes.Add(0x99);
            else if (ch <= 0xFF) bytes.Add((byte)ch);
            else bytes.Add((byte)'?');
        }
        encoded = bytes.ToArray();
        var sb = new StringBuilder("(");
        foreach (byte b in bytes)
        {
            if (b is (byte)'(' or (byte)')' or (byte)'\\') sb.Append('\\').Append((char)b);
            else if (b < 32 || b > 126) sb.Append('\\').Append(Convert.ToString(b, 8).PadLeft(3, '0'));
            else sb.Append((char)b);
        }
        return sb.Append(')').ToString();
    }

    private static string Clean(string text) => text.Replace("\u0000", "");

    // ------------------------------------------------------------------ fonts

    private sealed class FontMetrics
    {
        public static readonly FontMetrics Default = new() { Helvetica = true };
        public bool TwoByte;
        public bool Helvetica;
        public double BoldScale = 1;
        public double Missing = 500;
        public double[]? Widths;
        public int FirstChar;
        public double Type0Default = 1000;

        public double Width(int code)
        {
            if (TwoByte) return Type0Default;
            if (Widths is not null)
            {
                int idx = code - FirstChar;
                if (idx >= 0 && idx < Widths.Length && Widths[idx] > 0) return Widths[idx];
            }
            if (Helvetica)
            {
                if (code >= 32 && code <= 126) return HelveticaWidths[code - 32] * BoldScale;
                if (code >= 0xA0) return 556 * BoldScale;
            }
            return Missing;
        }

        public static FontMetrics From(PdfDict fd)
        {
            var m = new FontMetrics();
            var sub = (fd["Subtype"] as PdfName)?.Value ?? "";
            var baseFont = (fd["BaseFont"] as PdfName)?.Value ?? "";
            m.TwoByte = sub == "Type0";
            m.Helvetica = baseFont.Contains("Helvetica", StringComparison.OrdinalIgnoreCase) || baseFont.Contains("Arial", StringComparison.OrdinalIgnoreCase);
            if (baseFont.Contains("Bold", StringComparison.OrdinalIgnoreCase)) m.BoldScale = 1.06;
            if (baseFont.Contains("Oblique", StringComparison.OrdinalIgnoreCase) || baseFont.Contains("Italic", StringComparison.OrdinalIgnoreCase)) m.BoldScale *= 0.97;
            if (fd["FirstChar"] is PdfNum fc) m.FirstChar = (int)fc.Value;
            if (fd["Widths"] is PdfArray wa) m.Widths = wa.Items.Select(x => x is PdfNum n ? n.Value : 0).ToArray();
            if (fd["FontDescriptor"] is PdfDict desc && desc["MissingWidth"] is PdfNum mw) m.Missing = mw.Value;
            if (m.TwoByte)
            {
                if (fd["DescendantFonts"] is PdfArray df && df.Count > 0 && df[0] is PdfDict dfd && dfd["DW"] is PdfNum dw) m.Type0Default = dw.Value;
            }
            return m;
        }
    }

    // Standard Helvetica advance widths (1/1000 em) for ASCII 32..126.
    private static readonly double[] HelveticaWidths =
    {
        278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278,
        556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 278, 278, 584, 584, 584, 556,
        1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778,
        667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556,
        333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500, 222, 833, 556, 556,
        556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584,
    };

    /// <summary>Approximate advance width of text in Helvetica at the given size.</summary>
    public static double MeasureHelvetica(string text, double fontSize)
    {
        double total = 0;
        foreach (char ch in text)
        {
            if (ch >= 32 && ch <= 126) total += HelveticaWidths[ch - 32];
            else total += 556;
        }
        return total / 1000.0 * fontSize;
    }

    /// <summary>Wraps text into lines that fit <paramref name="maxWidth"/> at the given Helvetica size.</summary>
    public static List<string> WrapText(string text, double maxWidth, double fontSize)
    {
        var lines = new List<string>();
        var paragraphs = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        foreach (var para in paragraphs)
        {
            if (para.Length == 0) { lines.Add(""); continue; }
            var words = para.Split(' ');
            var cur = new StringBuilder();
            foreach (var w in words)
            {
                string candidate = cur.Length == 0 ? w : cur + " " + w;
                if (cur.Length > 0 && MeasureHelvetica(candidate, fontSize) > maxWidth)
                {
                    lines.Add(cur.ToString());
                    cur.Clear().Append(w);
                }
                else cur.Clear().Append(candidate);
            }
            lines.Add(cur.ToString());
        }
        return lines.Count == 0 ? new List<string> { "" } : lines;
    }

    // ------------------------------------------------------------------ text lines

    internal static List<TextLine> BuildLines(List<TextRun> runs, int pageIndex)
    {
        var lines = new List<TextLine>();
        TextLine? cur = null;
        for (int i = 0; i < runs.Count; i++)
        {
            var r = runs[i];
            if (r.Invisible || string.IsNullOrWhiteSpace(r.Text)) { cur = null; continue; }
            if (cur is not null && r.Rect.Width > 0 && r.FontSize > 0)
            {
                double overlap = Math.Min(cur.Rect.Bottom, r.Rect.Bottom) - Math.Max(cur.Rect.Top, r.Rect.Top);
                double minH = Math.Min(cur.Rect.Height, r.Rect.Height);
                double gap = r.Rect.Left - cur.Rect.Right;
                bool sameBaseline = minH > 0 && overlap >= 0.45 * minH;
                bool similarSize = Math.Abs(r.FontSize - cur.FontSize) <= 0.25 * Math.Max(cur.FontSize, r.FontSize);
                bool adjacent = gap > -2.0 * r.FontSize && gap < 4.0 * r.FontSize;
                if (sameBaseline && similarSize && adjacent)
                {
                    bool needSpace = gap > 0.22 * r.FontSize && !cur.Text.EndsWith(" ") && !r.Text.StartsWith(" ");
                    if (needSpace) cur.Text += " ";
                    cur.Text += r.Text;
                    cur.Rect = PdfRect.FromEdges(Math.Min(cur.Rect.Left, r.Rect.Left), Math.Min(cur.Rect.Top, r.Rect.Top), Math.Max(cur.Rect.Right, r.Rect.Right), Math.Max(cur.Rect.Bottom, r.Rect.Bottom));
                    cur.RunIndices.Add(i);
                    continue;
                }
            }
            cur = new TextLine { PageIndex = pageIndex, Text = Clean(r.Text), Rect = r.Rect, FontSize = r.FontSize, FirstRun = r, Color = r.FillColor };
            cur.RunIndices.Add(i);
            lines.Add(cur);
        }
        return lines;
    }

    /// <summary>Lists visual text lines (visible text on the page content, excluding form XObjects) with display-space bounding boxes.</summary>
    public static List<TextLine> ListTextLines(PdfFile file, int pageIndex)
    {
        var pages = file.GetPages();
        if (pageIndex < 0 || pageIndex >= pages.Count) return new List<TextLine>();
        var page = pages[pageIndex];
        var box = PageBox.From(file, page);
        var content = ReadPageContent(file, page, out _);
        var res = file.GetPageResources(page);
        var a = Analyze(file, content, res, Mat2D.Identity, box, 0);
        return BuildLines(a.Runs, pageIndex);
    }

    public static List<TextLine> ListTextLines(string path, int pageIndex, string? password = null)
        => ListTextLines(PdfFile.Load(path, password), pageIndex);

    // ------------------------------------------------------------------ text editing

    public static TextEditResult EditText(string inputPath, string outputPath, int pageIndex, PdfRect target, string newText,
        double? fontSize = null, AnnotationColor? color = null, string? password = null)
    {
        var file = PdfFile.Load(inputPath, password);
        var result = EditText(file, pageIndex, target, newText, fontSize, color);
        if (result.Changed)
        {
            file.CollectGarbage();
            PdfWriter.WriteFull(file, outputPath);
        }
        return result;
    }

    public static TextEditResult EditText(PdfFile file, int pageIndex, PdfRect target, string newText, double? fontSize = null, AnnotationColor? color = null)
    {
        var pages = file.GetPages();
        if (pageIndex < 0 || pageIndex >= pages.Count) return new TextEditResult { Changed = false, Message = "Page not found." };
        var page = pages[pageIndex];
        var box = PageBox.From(file, page);
        var content = ReadPageContent(file, page, out _);
        var root = Analyze(file, content, file.GetPageResources(page), Mat2D.Identity, box, 0);
        var lines = BuildLines(root.Runs, pageIndex);
        var chosen = lines.Where(l => l.Rect.Intersects(target) || target.Contains((l.Rect.Left + l.Rect.Right) / 2, (l.Rect.Top + l.Rect.Bottom) / 2)).ToList();
        if (chosen.Count == 0) return new TextEditResult { Changed = false, Message = "No editable text was found in the selected area." };
        var removeOps = new HashSet<int>();
        foreach (var l in chosen)
            foreach (int ri in l.RunIndices)
            {
                var r = root.Runs[ri];
                if (r.OpIndex >= 0) removeOps.Add(r.OpIndex);
            }
        var first = chosen[0].FirstRun!;
        double fs = Math.Clamp(fontSize ?? first.FontSize, 2, 400);
        if (fs <= 0.01) fs = 12;
        var col = color ?? first.FillColor;
        var fontRes = EnsureHelveticaFont(file, page, first.Bold);
        // Wrap inside the selection box when it covers a paragraph, otherwise keep single-line flow.
        double wrapWidth = Math.Max(fs * 2, chosen.Count > 1 || target.Width > 1.5 * first.Rect.Width ? target.Width : double.MaxValue);
        var textLines = WrapText(newText ?? "", wrapWidth, fs);
        double lineStep = fs * 1.22;
        var origin = (X: first.Ox, Y: first.Oy);
        var sb = new StringBuilder();
        sb.Append("q\n");
        for (int i = 0; i < textLines.Count; i++)
        {
            if (textLines[i].Length == 0) continue;
            string lit = EscapePdfText(textLines[i], out _);
            double ox = origin.X - first.Vx * lineStep * i;
            double oy = origin.Y - first.Vy * lineStep * i;
            sb.Append("BT\n");
            sb.Append('/').Append(fontRes).Append(' ').Append(PdfWriter.FormatNumber(fs)).Append(" Tf\n");
            sb.Append(Fmt(col.R / 255.0)).Append(' ').Append(Fmt(col.G / 255.0)).Append(' ').Append(Fmt(col.B / 255.0)).Append(" rg\n");
            sb.Append(Fmt(first.Ux)).Append(' ').Append(Fmt(first.Uy)).Append(' ').Append(Fmt(first.Vx)).Append(' ').Append(Fmt(first.Vy)).Append(' ')
              .Append(Fmt(ox)).Append(' ').Append(Fmt(oy)).Append(" Tm\n");
            sb.Append(lit).Append(" Tj\nET\n");
        }
        sb.Append("Q\n");
        var rebuilt = removeOps.Count == 0 ? content : root.Doc.Rebuild(i => removeOps.Contains(i) ? "" : null);
        var ms = new MemoryStream();
        ms.Write(rebuilt, 0, rebuilt.Length);
        ms.WriteByte((byte)'\n');
        var extra = Encoding.Latin1.GetBytes(sb.ToString());
        ms.Write(extra, 0, extra.Length);
        SetPageContent(file, page, ms.ToArray());
        return new TextEditResult { Changed = true, LinesRemoved = chosen.Count, LinesAdded = textLines.Count(l => l.Length > 0), Message = $"Replaced {chosen.Count} line(s) with {textLines.Count(l => l.Length > 0)} line(s)." };
    }

    private static string Fmt(double v) => PdfWriter.FormatNumber(v);

    /// <summary>Adds (or reuses) a Helvetica / Helvetica-Bold WinAnsi font resource on the page and returns its resource name.</summary>
    internal static string EnsureHelveticaFont(PdfFile file, PdfDict page, bool bold = false)
    {
        string baseFont = bold ? "Helvetica-Bold" : "Helvetica";
        var resources = file.GetPageResources(page);
        if (resources is null)
        {
            resources = new PdfDict();
            page["Resources"] = resources;
        }
        PdfDict fonts;
        if (file.Resolve(resources["Font"]) is PdfDict existing) fonts = existing;
        else { fonts = new PdfDict(); resources["Font"] = fonts; }
        foreach (var kv in fonts.Items)
            if (file.Resolve(kv.Value) is PdfDict fd && fd["BaseFont"] is PdfName bn && bn.Value == baseFont && fd["Subtype"] is PdfName st && st.Value == "Type1")
                return kv.Key;
        string name = bold ? "FoEditB" : "FoEdit"; int n = 1;
        while (fonts.ContainsKey(name)) name = (bold ? "FoEditB" : "FoEdit") + (n++);
        var font = new PdfDict().SetName("Type", "Font").SetName("Subtype", "Type1").SetName("BaseFont", baseFont).SetName("Encoding", "WinAnsiEncoding");
        int num = file.AddObject(font);
        fonts[name] = new PdfRef(num);
        return name;
    }

    // ------------------------------------------------------------------ redaction

    public static IReadOnlyDictionary<int, RedactionResult> ApplyRedactions(string inputPath, string outputPath,
        IReadOnlyDictionary<int, List<PdfRect>> rectsByPage, string? password = null)
    {
        var file = PdfFile.Load(inputPath, password);
        var results = new Dictionary<int, RedactionResult>();
        var pages = file.GetPages();
        foreach (var kv in rectsByPage.OrderBy(k => k.Key))
        {
            if (kv.Key < 0 || kv.Key >= pages.Count || kv.Value.Count == 0) continue;
            results[kv.Key] = RedactPage(file, kv.Key, kv.Value);
        }
        file.CollectGarbage();
        PdfWriter.WriteFull(file, outputPath);
        return results;
    }

    /// <summary>Permanently removes text runs, images (including those inside form XObjects) and annotations that intersect the rectangles, paints them black, then prunes removed objects.</summary>
    public static RedactionResult RedactPage(PdfFile file, int pageIndex, IReadOnlyList<PdfRect> rects)
    {
        var pages = file.GetPages();
        var result = new RedactionResult { PageIndex = pageIndex };
        if (pageIndex < 0 || pageIndex >= pages.Count || rects.Count == 0) return result;
        var page = pages[pageIndex];
        var box = PageBox.From(file, page);
        var content = ReadPageContent(file, page, out _);
        var root = Analyze(file, content, file.GetPageResources(page), Mat2D.Identity, box, 0);
        int removedText = 0, removedImages = 0;
        var newBytes = RedactStream(file, root, rects, 0, ref removedText, ref removedImages);
        result.TextRunsRemoved = removedText;
        result.ImagesRemoved = removedImages;
        var ms = new MemoryStream();
        if (newBytes is not null) ms.Write(newBytes, 0, newBytes.Length);
        ms.WriteByte((byte)'\n');
        var paint = new StringBuilder();
        paint.Append("q 0 0 0 rg 0 0 0 RG\n");
        foreach (var r in rects)
        {
            var (l, b, rgt, t) = box.Inverse(r);
            double w = Math.Max(0, rgt - l), h = Math.Max(0, t - b);
            if (w <= 0 || h <= 0) continue;
            paint.Append(Fmt(l)).Append(' ').Append(Fmt(b)).Append(' ').Append(Fmt(w)).Append(' ').Append(Fmt(h)).Append(" re f\n");
        }
        paint.Append("Q\n");
        var pb = Encoding.Latin1.GetBytes(paint.ToString());
        ms.Write(pb, 0, pb.Length);
        SetPageContent(file, page, ms.ToArray());

        // Remove annotations intersecting any redaction rectangle.
        var annotsObj = page["Annots"];
        var annots = file.Resolve(annotsObj) as PdfArray;
        if (annots is not null)
        {
            var keep = new PdfArray();
            var removedWidgets = new HashSet<int>();
            foreach (var item in annots.Items)
            {
                var ad = file.Resolve(item) as PdfDict;
                if (ad is not null && AnnotDisplayRect(file, ad, box) is { } ar && rects.Any(r => r.Intersects(ar)))
                {
                    result.AnnotsRemoved++;
                    if (item is PdfRef arRef && ad["Subtype"] is PdfName sn && sn.Value == "Widget") removedWidgets.Add(arRef.Num);
                    continue;
                }
                keep.Add(item);
            }
            if (result.AnnotsRemoved > 0)
            {
                page["Annots"] = keep;
                if (removedWidgets.Count > 0) RemoveWidgetFields(file, removedWidgets);
            }
        }
        return result;
    }

    internal static PdfRect? AnnotDisplayRect(PdfFile file, PdfDict annot, PageBox box)
    {
        if (file.Resolve(annot["Rect"]) is not PdfArray ra || ra.Count < 4) return null;
        double x1 = PdfFile.Num(ra[0]), y1 = PdfFile.Num(ra[1]), x2 = PdfFile.Num(ra[2]), y2 = PdfFile.Num(ra[3]);
        double xl = Math.Min(x1, x2), xr = Math.Max(x1, x2), yb = Math.Min(y1, y2), yt = Math.Max(y1, y2);
        return box.Forward(xl, yb, xr, yt);
    }

    private static void RemoveWidgetFields(PdfFile file, HashSet<int> widgetNums)
    {
        var cat = file.Catalog;
        var acro = file.Resolve(cat?["AcroForm"]) as PdfDict;
        if (acro?.ResolveFields(file) is { } fields)
        {
            static bool Prune(PdfFile f, PdfArray arr, HashSet<int> removed)
            {
                bool changed = false;
                for (int i = arr.Count - 1; i >= 0; i--)
                {
                    var item = arr[i];
                    if (item is PdfRef r && removed.Contains(r.Num)) { arr.Items.RemoveAt(i); changed = true; continue; }
                    if (f.Resolve(item) is PdfDict fd && f.Resolve(fd["Kids"]) is PdfArray kids)
                    {
                        if (Prune(f, kids, removed)) changed = true;
                        if (kids.Count == 0) { arr.Items.RemoveAt(i); changed = true; }
                    }
                }
                return changed;
            }
            Prune(file, fields, widgetNums);
        }
    }

    private static byte[]? RedactStream(PdfFile file, StreamAnalysis a, IReadOnlyList<PdfRect> rects, int depth, ref int removedText, ref int removedImages)
    {
        var remove = new HashSet<int>();
        foreach (var run in a.Runs)
            if (rects.Any(r => r.Intersects(run.Rect))) { remove.Add(run.OpIndex); removedText++; }
        foreach (var use in a.Uses)
        {
            if (use.IsImage && rects.Any(r => r.Intersects(use.BBox))) { remove.Add(use.OpIndex); removedImages++; }
            else if (use.IsForm && use.Child is not null)
            {
                var nb = RedactStream(file, use.Child, rects, depth + 1, ref removedText, ref removedImages);
                if (nb is not null && use.FormStream is not null)
                {
                    var fresh = MakeFlateStream(nb);
                    use.FormStream.Raw = fresh.Raw;
                    use.FormStream.Dict.Items.Clear();
                    foreach (var kv in fresh.Dict.Items) use.FormStream.Dict.Items[kv.Key] = kv.Value;
                }
            }
        }
        if (remove.Count == 0) return null;
        return a.Doc.Rebuild(i => remove.Contains(i) ? "" : null);
    }

    // ------------------------------------------------------------------ OCR text layer

    /// <summary>Adds an invisible (render mode 3) text layer of recognized words above the page content so the scan becomes searchable and selectable.</summary>
    public static int AddTextLayer(string inputPath, string outputPath, int pageIndex, IReadOnlyList<OcrWord> words, string? password = null)
    {
        var file = PdfFile.Load(inputPath, password);
        int added = AddTextLayer(file, pageIndex, words);
        if (added > 0)
        {
            file.CollectGarbage();
            PdfWriter.WriteFull(file, outputPath);
        }
        return added;
    }

    public static int AddTextLayer(PdfFile file, int pageIndex, IReadOnlyList<OcrWord> words)
    {
        var pages = file.GetPages();
        if (pageIndex < 0 || pageIndex >= pages.Count || words.Count == 0) return 0;
        var page = pages[pageIndex];
        var box = PageBox.From(file, page);
        var content = ReadPageContent(file, page, out _);
        var fontName = EnsureHelveticaFont(file, page);
        var sb = new StringBuilder();
        int added = 0;
        foreach (var w in words)
        {
            string text = (w.Text ?? "").Trim();
            if (text.Length == 0 || w.Rect.Width <= 0.5 || w.Rect.Height <= 1) continue;
            var p0 = box.InversePoint(w.Rect.Left, w.Rect.Bottom);
            var p1 = box.InversePoint(w.Rect.Right, w.Rect.Bottom);
            var p2 = box.InversePoint(w.Rect.Left, w.Rect.Top);
            double dx = p1.X - p0.X, dy = p1.Y - p0.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            double vx = p2.X - p0.X, vy = p2.Y - p0.Y;
            double vlen = Math.Sqrt(vx * vx + vy * vy);
            if (len < 0.5 || vlen < 0.5) continue;
            double ux = dx / len, uy = dy / len;
            double wvx = vx / vlen, wvy = vy / vlen;
            double fs = Math.Clamp(vlen * 0.86, 2, 400);
            double natural = MeasureHelvetica(text, fs);
            double tz = Math.Clamp(len / Math.Max(0.01, natural) * 100.0, 15, 500);
            // Lift the baseline slightly above the word's bottom edge so descenders fit the recognized box.
            double ox = p0.X + wvx * vlen * 0.14, oy = p0.Y + wvy * vlen * 0.14;
            string lit = EscapePdfText(text, out _);
            sb.Append("BT /").Append(fontName).Append(' ').Append(Fmt(fs)).Append(" Tf 3 Tr ")
              .Append(Fmt(tz)).Append(" Tz ")
              .Append(Fmt(ux)).Append(' ').Append(Fmt(uy)).Append(' ').Append(Fmt(wvx)).Append(' ').Append(Fmt(wvy)).Append(' ')
              .Append(Fmt(ox)).Append(' ').Append(Fmt(oy)).Append(" Tm ")
              .Append(lit).Append(" Tj ET\n");
            added++;
        }
        if (added == 0) return 0;
        var ms = new MemoryStream();
        ms.Write(content, 0, content.Length);
        ms.WriteByte((byte)'\n');
        var extra = Encoding.Latin1.GetBytes(sb.ToString());
        ms.Write(extra, 0, extra.Length);
        SetPageContent(file, page, ms.ToArray());
        return added;
    }

    // ------------------------------------------------------------------ images

    public static List<PageImageInfo> ListImages(PdfFile file, int pageIndex)
    {
        var list = new List<PageImageInfo>();
        var pages = file.GetPages();
        if (pageIndex < 0 || pageIndex >= pages.Count) return list;
        var page = pages[pageIndex];
        var box = PageBox.From(file, page);
        var content = ReadPageContent(file, page, out _);
        var root = Analyze(file, content, file.GetPageResources(page), Mat2D.Identity, box, 0);
        var res = file.GetPageResources(page);
        if (res is null || file.Resolve(res["XObject"]) is not PdfDict xdict) return list;
        // Images used inside form XObjects are listed too (placement count includes nested uses).
        var placements = new Dictionary<string, List<PdfRect>>();
        void Collect(StreamAnalysis a)
        {
            foreach (var u in a.Uses)
            {
                if (u.IsImage)
                {
                    if (!placements.TryGetValue(u.Name, out var l)) placements[u.Name] = l = new List<PdfRect>();
                    l.Add(u.BBox);
                }
                if (u.Child is not null) Collect(u.Child);
            }
        }
        Collect(root);
        foreach (var kv in xdict.Items)
        {
            if (file.Resolve(kv.Value) is not PdfStream s || s.Dict["Subtype"] is not PdfName sub || sub.Value != "Image") continue;
            string filter = s.Dict["Filter"] is PdfName fn ? fn.Value : s.Dict["Filter"] is PdfArray fa ? string.Join("+", fa.Items.OfType<PdfName>().Select(n => n.Value)) : "none";
            string cs = s.Dict["ColorSpace"] is PdfName cn ? cn.Value : s.Dict["ColorSpace"] is PdfArray ca ? (ca.Count > 0 && ca[0] is PdfName c0 ? c0.Value : "complex") : "unknown";
            var info = new PageImageInfo
            {
                ResourceName = kv.Key,
                ObjectNum = kv.Value is PdfRef r ? r.Num : -1,
                PixelWidth = (int)PdfFile.Num(s.Dict["Width"]),
                PixelHeight = (int)PdfFile.Num(s.Dict["Height"]),
                Filter = filter,
                ColorSpace = cs,
            };
            if (placements.TryGetValue(kv.Key, out var ps)) { info.PlacementCount = ps.Count; info.Placement = ps[0]; }
            list.Add(info);
        }
        return list;
    }

    public static List<PageImageInfo> ListImages(string path, int pageIndex, string? password = null)
        => ListImages(PdfFile.Load(path, password), pageIndex);

    /// <summary>Replaces the pixels of an image XObject used by the page (shared references update everywhere the object is used).</summary>
    public static void ReplaceImage(PdfFile file, int pageIndex, string resourceName, ImageData image)
    {
        var pages = file.GetPages();
        if (pageIndex < 0 || pageIndex >= pages.Count) throw new PdfException("Page not found.");
        if (image.Width <= 0 || image.Height <= 0 || image.Rgb.Length < image.Width * image.Height * 3) throw new PdfException("The replacement image data is invalid.");
        var page = pages[pageIndex];
        var res = file.GetPageResources(page) ?? throw new PdfException("The page has no resources.");
        if (file.Resolve(res["XObject"]) is not PdfDict xdict) throw new PdfException("The page has no images.");
        var entry = xdict[resourceName] ?? throw new PdfException("The image object no longer exists on this page.");
        var existing = file.Resolve(entry);
        if (existing is not PdfStream exStream || exStream.Dict["Subtype"] is not PdfName sn || sn.Value != "Image") throw new PdfException("The selected resource is not an image.");
        var stream = MakeImageStream(file, image);
        if (entry is PdfRef er)
        {
            var target = (PdfStream)file.GetObject(er.Num)!;
            target.Raw = stream.Raw;
            target.Dict.Items.Clear();
            foreach (var kv in stream.Dict.Items) target.Dict.Items[kv.Key] = kv.Value;
        }
        else
        {
            int num = file.AddObject(stream);
            xdict[resourceName] = new PdfRef(num);
        }
    }

    /// <summary>Image stream for RGB pixels (Flate), with an optional 8-bit soft mask for alpha.</summary>
    public static PdfStream MakeImageStream(PdfFile file, ImageData image)
    {
        var dict = new PdfDict().SetName("Type", "XObject").SetName("Subtype", "Image")
            .Set("Width", image.Width).Set("Height", image.Height)
            .SetName("ColorSpace", "DeviceRGB").Set("BitsPerComponent", 8);
        if (image.Alpha is { Length: > 0 } alpha && alpha.Length >= image.Width * image.Height)
        {
            var maskRaw = PdfFilters.Deflate(alpha.AsSpan(0, image.Width * image.Height).ToArray());
            var maskDict = new PdfDict().SetName("Type", "XObject").SetName("Subtype", "Image")
                .Set("Width", image.Width).Set("Height", image.Height)
                .SetName("ColorSpace", "DeviceGray").Set("BitsPerComponent", 8)
                .SetName("Filter", "FlateDecode").Set("Length", maskRaw.Length);
            int maskNum = file.AddObject(new PdfStream(maskDict, maskRaw));
            dict["SMask"] = new PdfRef(maskNum);
        }
        var rgbRaw = PdfFilters.Deflate(image.Rgb.AsSpan(0, image.Width * image.Height * 3).ToArray());
        dict.SetName("Filter", "FlateDecode").Set("Length", rgbRaw.Length);
        return new PdfStream(dict, rgbRaw);
    }

    /// <summary>Removes every placement of the named image from the page and drops the now-unused XObject; untouched pixels are not kept.</summary>
    public static int DeleteImage(PdfFile file, int pageIndex, string resourceName)
    {
        var pages = file.GetPages();
        if (pageIndex < 0 || pageIndex >= pages.Count) return 0;
        var page = pages[pageIndex];
        var box = PageBox.From(file, page);
        var content = ReadPageContent(file, page, out _);
        var root = Analyze(file, content, file.GetPageResources(page), Mat2D.Identity, box, 0);
        var removeOps = new HashSet<int>(root.Uses.Where(u => u.IsImage && u.Name == resourceName).Select(u => u.OpIndex));
        if (removeOps.Count == 0) return 0;
        var rebuilt = root.Doc.Rebuild(i => removeOps.Contains(i) ? "" : null);
        SetPageContent(file, page, rebuilt);
        // Detach the page's XObject dictionary so other pages sharing resources keep the image.
        var res = OwnResources(file, page);
        var xdict = OwnDictEntry(file, res, "XObject");
        xdict?.Items.Remove(resourceName);
        file.CollectGarbage();
        return removeOps.Count;
    }

    internal static PdfDict OwnResources(PdfFile file, PdfDict page)
    {
        if (page["Resources"] is PdfDict direct) return direct;
        var src = file.GetPageResources(page);
        var clone = new PdfDict();
        if (src is not null) foreach (var kv in src.Items) clone.Items[kv.Key] = kv.Value;
        int n = file.AddObject(clone);
        page["Resources"] = new PdfRef(n);
        return clone;
    }

    internal static PdfDict? OwnDictEntry(PdfFile file, PdfDict owner, string key)
    {
        if (owner[key] is PdfRef r && file.Resolve(r) is PdfDict src)
        {
            var clone = new PdfDict();
            foreach (var kv in src.Items) clone.Items[kv.Key] = kv.Value;
            int n = file.AddObject(clone);
            owner[key] = new PdfRef(n);
            return clone;
        }
        if (owner[key] is PdfDict direct) return direct;
        return null;
    }

    // ------------------------------------------------------------------ colour conversion & separations

    private static (double C, double M, double Y, double K) RgbToCmyk(double r, double g, double b)
    {
        r = Math.Clamp(r, 0, 1); g = Math.Clamp(g, 0, 1); b = Math.Clamp(b, 0, 1);
        double k = 1 - Math.Max(r, Math.Max(g, b));
        if (k >= 0.9999) return (0, 0, 0, 1);
        double inv = 1 - k;
        return (Math.Clamp((1 - r - k) / inv, 0, 1), Math.Clamp((1 - g - k) / inv, 0, 1), Math.Clamp((1 - b - k) / inv, 0, 1), k);
    }

    private static bool TryColor(ContentOp op, out (double C, double M, double Y, double K) cmyk)
    {
        cmyk = default;
        string kind = op.Op switch { "rg" or "RG" => "rg", "g" or "G" => "g", "k" or "K" => "k", _ => "" };
        switch (kind)
        {
            case "rg" when op.Args.Count >= 3:
                cmyk = RgbToCmyk(op.Num(0), op.Num(1), op.Num(2)); return true;
            case "g" when op.Args.Count >= 1:
                cmyk = RgbToCmyk(op.Num(0), op.Num(0), op.Num(0)); return true;
            case "k" when op.Args.Count >= 4:
                cmyk = (Math.Clamp(op.Num(0), 0, 1), Math.Clamp(op.Num(1), 0, 1), Math.Clamp(op.Num(2), 0, 1), Math.Clamp(op.Num(3), 0, 1)); return true;
        }
        return false;
    }

    private static bool IsFillColorOp(string op) => op is "rg" or "g" or "k";
    private static bool IsStrokeColorOp(string op) => op is "RG" or "G" or "K";

    /// <summary>Converts DeviceRGB and DeviceGray colour operators to DeviceCMYK across every page (vector/text colours; images are reported as skipped).</summary>
    public static ColorConversionReport ConvertToCmyk(string inputPath, string outputPath, string? password = null)
    {
        var file = PdfFile.Load(inputPath, password);
        var report = new ColorConversionReport();
        var pages = file.GetPages();
        foreach (var page in pages)
        {
            var box = PageBox.From(file, page);
            var content = ReadPageContent(file, page, out _);
            if (content.Length == 0) continue;
            var root = Analyze(file, content, file.GetPageResources(page), Mat2D.Identity, box, 0);
            bool changed = false;
            int skippedImg = 0, skippedForm = 0;
            var rebuilt = root.Doc.Rebuild(i =>
            {
                var op = root.Doc.Ops[i];
                if (IsFillColorOp(op.Op) && op.Op != "k" && TryColor(op, out var c))
                {
                    report.ColorOperatorsRewritten++; changed = true;
                    return $"{Fmt(c.C)} {Fmt(c.M)} {Fmt(c.Y)} {Fmt(c.K)} k";
                }
                if (IsStrokeColorOp(op.Op) && op.Op != "K" && TryColor(op, out var s))
                {
                    report.ColorOperatorsRewritten++; changed = true;
                    return $"{Fmt(s.C)} {Fmt(s.M)} {Fmt(s.Y)} {Fmt(s.K)} K";
                }
                if (op.Op == "BI") { skippedImg++; return null; }
                return null;
            });
            foreach (var u in root.Uses)
            {
                if (u.IsImage) skippedImg++;
                else if (u.IsForm)
                {
                    skippedForm++;
                    if (u.Child is not null) skippedImg += u.Child.Uses.Count(x => x.IsImage);
                }
            }
            report.ImagesSkipped += skippedImg;
            report.FormsSkipped += skippedForm;
            report.PagesProcessed++;
            if (changed) SetPageContent(file, page, rebuilt);
        }
        file.CollectGarbage();
        PdfWriter.WriteFull(file, outputPath);
        return report;
    }

    /// <summary>Writes four single-ink preview PDFs (Cyan/Magenta/Yellow/Black) where vector and text colours are reduced to ink density; images and form XObjects are omitted from the plates.</summary>
    public static SeparationReport ExportSeparations(string inputPath, string outputDir, string? password = null)
    {
        Directory.CreateDirectory(outputDir);
        var report = new SeparationReport();
        string[] names = { "Cyan", "Magenta", "Yellow", "Black" };
        for (int ch = 0; ch < 4; ch++)
        {
            var file = PdfFile.Load(inputPath, password);
            var pages = file.GetPages();
            foreach (var page in pages)
            {
                var box = PageBox.From(file, page);
                var content = ReadPageContent(file, page, out _);
                if (content.Length == 0) continue;
                var root = Analyze(file, content, file.GetPageResources(page), Mat2D.Identity, box, 0);
                var rebuilt = root.Doc.Rebuild(i =>
                {
                    var op = root.Doc.Ops[i];
                    bool fill = IsFillColorOp(op.Op);
                    bool stroke = IsStrokeColorOp(op.Op);
                    if ((fill || stroke) && TryColor(op, out var c))
                    {
                        double amount = ch switch { 0 => c.C, 1 => c.M, 2 => c.Y, _ => c.K };
                        double gray = 1 - Math.Clamp(amount, 0, 1);
                        return fill ? $"{Fmt(gray)} g" : $"{Fmt(gray)} G";
                    }
                    if (op.Op == "BI") return "";
                    return null;
                });
                // Remove image and form invocations from the plate (re-analyze because op indices shifted).
                var root2 = Analyze(file, rebuilt, file.GetPageResources(page), Mat2D.Identity, box, 0);
                int images = 0, forms = 0;
                var rebuilt2 = root2.Doc.Rebuild(j =>
                {
                    var u = root2.Uses.FirstOrDefault(x => x.OpIndex == j);
                    if (u is null) return null;
                    if (u.IsImage) { images++; return ""; }
                    if (u.IsForm) { forms++; return ""; }
                    return null;
                });
                report.ImagesSkipped += images;
                report.FormsSkipped += forms;
                SetPageContent(file, page, rebuilt2);
                report.PagesProcessed++;
            }
            file.CollectGarbage();
            string outPath = Path.Combine(outputDir, names[ch] + ".pdf");
            PdfWriter.WriteFull(file, outPath);
            report.Files.Add(outPath);
        }
        return report;
    }

    // ------------------------------------------------------------------ auto-tagging

    /// <summary>
    /// Adds a basic logical structure tree: every BT..ET text block becomes a /P marked-content element under a
    /// /Document element, with a /ParentTree, /MarkInfo, /Lang and a display title. Existing layout is untouched.
    /// </summary>
    public static int AutoTag(string inputPath, string outputPath, string language = "en-US", string? title = null, string? password = null)
    {
        var file = PdfFile.Load(inputPath, password);
        file.LoadAllObjects();
        int count = AutoTag(file, language, title);
        file.CollectGarbage();
        PdfWriter.WriteFull(file, outputPath);
        return count;
    }

    public static int AutoTag(PdfFile file, string language = "en-US", string? title = null)
    {
        var cat = file.EnsureCatalogDict();
        var pages = file.GetPages();
        if (cat["StructTreeRoot"] is PdfRef oldRoot) file.Objects.Remove(oldRoot.Num);

        var structRoot = new PdfDict().SetName("Type", "StructTreeRoot");
        int rootNum = file.AddObject(structRoot);
        var rootRef = new PdfRef(rootNum);
        var docElem = new PdfDict().SetName("Type", "StructElem").SetName("S", "Document").Set("P", rootRef);
        int docNum = file.AddObject(docElem);
        var docRef = new PdfRef(docNum);
        structRoot["K"] = new PdfArray(new PdfObj[] { docRef });
        var docKids = new PdfArray();
        docElem["K"] = docKids;

        var parentTreeNums = new PdfArray();
        int nextKey = 0, total = 0;
        for (int p = 0; p < pages.Count; p++)
        {
            var page = pages[p];
            int pageNum = file.GetPageObjectNumber(p);
            if (pageNum < 0) continue;
            var pageRef = new PdfRef(pageNum);
            var box = PageBox.From(file, page);
            var content = ReadPageContent(file, page, out _);
            var root = Analyze(file, content, file.GetPageResources(page), Mat2D.Identity, box, 0);
            var blocks = root.Runs.Where(r => !r.Invisible && !string.IsNullOrWhiteSpace(r.Text) && r.BtOpIndex >= 0 && r.OpIndex >= 0)
                .GroupBy(r => r.BtOpIndex).OrderBy(g => g.Key).ToList();
            if (blocks.Count == 0) continue;

            var mcids = new Dictionary<int, int>(); // BT op index -> mcid
            var closing = new Dictionary<int, int>(); // ET op index -> mcid
            var elemRefs = new PdfArray();
            foreach (var g in blocks)
            {
                // Locate the ET that closes this BT block.
                int etIndex = -1;
                for (int i = g.Key + 1; i < root.Doc.Ops.Count; i++)
                    if (root.Doc.Ops[i].Op == "ET") { etIndex = i; break; }
                if (etIndex < 0) continue;
                int mcid = mcids.Count;
                mcids[g.Key] = mcid;
                closing[etIndex] = mcid;
                var elem = new PdfDict().SetName("Type", "StructElem").SetName("S", "P")
                    .Set("P", docRef).Set("Pg", pageRef).Set("K", mcid);
                int elemNum = file.AddObject(elem);
                elemRefs.Add(new PdfRef(elemNum));
                docKids.Add(new PdfRef(elemNum));
                total++;
            }
            if (elemRefs.Count == 0) continue;
            var rebuilt = root.Doc.Rebuild(i =>
            {
                if (mcids.TryGetValue(i, out int mcid)) return $"/P <</MCID {mcid}>> BDC\n" + root.Doc.SliceText(i);
                if (closing.ContainsKey(i)) return root.Doc.SliceText(i) + "\nEMC";
                return null;
            });
            SetPageContent(file, page, rebuilt);
            int key = nextKey++;
            page["StructParents"] = new PdfNum(key);
            parentTreeNums.Add(new PdfNum(key));
            parentTreeNums.Add(elemRefs);
        }
        structRoot["ParentTree"] = new PdfDict().Set("Nums", parentTreeNums);
        structRoot["ParentTreeNextKey"] = new PdfNum(nextKey);
        docElem["Lang"] = new PdfStr(language);

        cat["StructTreeRoot"] = rootRef;
        cat["MarkInfo"] = new PdfDict().Set("Marked", true);
        cat["Lang"] = new PdfStr(language);
        var vp = file.Resolve(cat["ViewerPreferences"]) as PdfDict;
        if (vp is null) { vp = new PdfDict(); cat["ViewerPreferences"] = vp; }
        vp["DisplayDocTitle"] = PdfBool.True;

        var infoRef = file.Trailer["Info"] as PdfRef;
        PdfDict info;
        if (infoRef is not null && file.GetObject(infoRef.Num) is PdfDict existingInfo) info = existingInfo;
        else
        {
            info = new PdfDict();
            int infoNum = file.AddObject(info);
            file.Trailer["Info"] = new PdfRef(infoNum);
        }
        string finalTitle = title ?? ((info["Title"] as PdfStr)?.Text is { Length: > 0 } old ? old : "Untitled document");
        info["Title"] = new PdfStr(finalTitle);
        if (!(info["Producer"] is PdfStr)) info["Producer"] = new PdfStr("Folio");
        return total;
    }

    private static string FillStrokeGray(string originalOp, double gray)
    {
        bool stroke = IsStrokeColorOp(originalOp);
        return stroke ? $"{Fmt(gray)} G" : $"{Fmt(gray)} g";
    }
}

internal static class PdfDictFieldExtensions
{
    public static PdfArray? ResolveFields(this PdfDict acroForm, PdfFile file) => file.Resolve(acroForm["Fields"]) as PdfArray;
}
