using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using PdfReader.Core.Interop;
using static PdfReader.Core.Interop.PdfNative;

namespace PdfReader.Core.Pdf;

/// <summary>
/// Thread-safe facade over PDFium. Every native call is marshalled onto one dedicated worker thread,
/// because PDFium is not thread-safe. All coordinates returned to callers use normalized page space
/// (origin top-left, Y down, page rotation from the document applied), in points.
/// </summary>
public sealed class PdfEngine : IAsyncDisposable
{
    private static readonly Lazy<PdfEngine> LazyInstance = new(() => new PdfEngine());
    public static PdfEngine Instance => LazyInstance.Value;

    private const int MaxOpenPages = 10;
    private const int FormInfoBytes = 2048;
    private const int FPDF_PRINTING = 0x800;

    private readonly BlockingCollection<Action> _queue = new(new ConcurrentQueue<Action>());
    private readonly Thread _worker;
    private readonly Dictionary<long, DocEntry> _docs = new();
    private long _nextId = 1;
    private bool _shutdown;

    private static FileStream? _saveStream;

    private PdfEngine()
    {
        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "Folio.PdfEngine" };
        _worker.Start();
        RunSync(() =>
        {
            var cfg = new FPDF_LIBRARY_CONFIG { Version = 2 };
            FPDF_InitLibraryWithConfig(ref cfg);
            return 0;
        });
    }

    // ------------------------------------------------------------------ plumbing

    private void WorkerLoop()
    {
        foreach (var action in _queue.GetConsumingEnumerable())
        {
            try { action(); }
            catch { /* exceptions are forwarded through the task */ }
        }
    }

    private Task<T> Enqueue<T>(Func<T> func, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<T>(ct);
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_shutdown) { tcs.SetException(new ObjectDisposedException(nameof(PdfEngine))); return tcs.Task; }
        _queue.Add(() =>
        {
            if (ct.IsCancellationRequested) { tcs.TrySetCanceled(ct); return; }
            try { tcs.TrySetResult(func()); }
            catch (OperationCanceledException oce) { tcs.TrySetCanceled(oce.CancellationToken); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        return tcs.Task;
    }

    private Task Enqueue(Action action, CancellationToken ct = default)
        => Enqueue(() => { action(); return true; }, ct);

    private T RunSync<T>(Func<T> func)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Add(() =>
        {
            try { tcs.SetResult(func()); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task.GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync()
    {
        if (_shutdown) return;
        _shutdown = true;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Add(() =>
        {
            foreach (var entry in _docs.Values.ToList()) CloseDocEntry(entry);
            _docs.Clear();
            try { FPDF_DestroyLibrary(); } catch { }
            done.TrySetResult();
        });
        _queue.CompleteAdding();
        await done.Task.ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ document entries

    private sealed class DocEntry
    {
        public long Id;
        public string Path = "";
        public string? Password;
        public IntPtr Doc;
        public IntPtr FormHandle;
        public IntPtr FormInfo;
        public int PageCount;
        public double[] DispW = Array.Empty<double>();
        public double[] DispH = Array.Empty<double>();
        public readonly Dictionary<int, (IntPtr Page, LinkedListNode<int> Node)> Pages = new();
        public readonly LinkedList<int> PageLru = new();
        public readonly HashSet<int> TouchedPages = new();
        // FPDFAnnot_GetColor fails once an annotation has an appearance stream, so remember the
        // colours of annotations we create (indexed by page and annotation position).
        public readonly Dictionary<int, List<AnnotationColor?>> AnnotColors = new();
    }

    private static void RememberAnnotColor(DocEntry entry, int pageIndex, int index, AnnotationColor color)
    {
        if (!entry.AnnotColors.TryGetValue(pageIndex, out var list))
            entry.AnnotColors[pageIndex] = list = new List<AnnotationColor?>();
        while (list.Count < index) list.Add(null);
        if (list.Count == index) list.Add(color);
        else list[index] = color;
    }

    private static void ForgetAnnotColor(DocEntry entry, int pageIndex, int removedIndex)
    {
        if (entry.AnnotColors.TryGetValue(pageIndex, out var list) && removedIndex >= 0 && removedIndex < list.Count)
            list.RemoveAt(removedIndex);
    }

    private DocEntry GetEntry(long id)
    {
        if (!_docs.TryGetValue(id, out var entry) || entry.Doc == IntPtr.Zero)
            throw new PdfException("The document is no longer open.");
        return entry;
    }

    private static byte[] AsciiZ(string s)
    {
        var b = new byte[s.Length + 1];
        for (int i = 0; i < s.Length; i++) b[i] = (byte)s[i];
        return b;
    }

    private static byte[] Utf8Z(string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s);
        var b = new byte[bytes.Length + 1];
        Buffer.BlockCopy(bytes, 0, b, 0, bytes.Length);
        return b;
    }

    private static byte[] Utf16Z(string s)
    {
        var bytes = Encoding.Unicode.GetBytes(s);
        var b = new byte[bytes.Length + 2];
        Buffer.BlockCopy(bytes, 0, b, 0, bytes.Length);
        return b;
    }

    private static string DecodeUtf16(byte[] buffer, uint byteLength)
    {
        int len = (int)Math.Min(byteLength, (uint)buffer.Length);
        if (len <= 0) return string.Empty;
        string s = Encoding.Unicode.GetString(buffer, 0, len);
        int nul = s.IndexOf('\0');
        if (nul >= 0) s = s[..nul];
        return s;
    }

    private static string ReadUtf16Buffer(Func<byte[]?, uint, uint> call)
    {
        uint need = call(null, 0);
        if (need <= 2) return string.Empty;
        var buf = new byte[need];
        uint got = call(buf, need);
        return DecodeUtf16(buf, got);
    }

    private static string ReadUtf8String(Func<byte[]?, uint, uint> call)
    {
        uint need = call(null, 0);
        if (need == 0) return string.Empty;
        var buf = new byte[need];
        uint got = call(buf, need);
        int len = (int)Math.Min(got, (uint)buf.Length);
        while (len > 0 && buf[len - 1] == 0) len--;
        return Encoding.UTF8.GetString(buf, 0, len);
    }

    private static IntPtr LoadRaw(string path, string? password)
    {
        return FPDF_LoadDocument(Utf8Z(path), password is null ? null : Utf8Z(password));
    }

    private static PdfException CreateOpenException(uint err, bool hadPassword)
    {
        return err switch
        {
            FPDF_ERR_PASSWORD => new PdfPasswordException(hadPassword),
            FPDF_ERR_FILE => new PdfException("The file could not be found or opened.", err),
            FPDF_ERR_FORMAT => new PdfException("The file is damaged or is not a valid PDF document.", err),
            FPDF_ERR_SECURITY => new PdfException("The document uses an unsupported security scheme.", err),
            FPDF_ERR_PAGE => new PdfException("A page in the document could not be loaded.", err),
            _ => new PdfException("The document could not be opened because of an unknown error.", err),
        };
    }

    private static IntPtr LoadOrThrow(string path, string? password)
    {
        IntPtr doc = LoadRaw(path, password);
        if (doc == IntPtr.Zero)
        {
            uint err = FPDF_GetLastError();
            throw CreateOpenException(err, password is not null);
        }
        return doc;
    }

    private static void InitForms(DocEntry entry)
    {
        int formType = FPDF_GetFormType(entry.Doc);
        if (formType == 0) return;
        try
        {
            IntPtr info = Marshal.AllocHGlobal(FormInfoBytes);
            unsafe
            {
                new Span<byte>((void*)info, FormInfoBytes).Clear();
            }
            // version = 1 (stable interface). All callbacks are null: enough for rendering widgets.
            Marshal.WriteInt32(info, 1);
            IntPtr handle = FPDFDOC_InitFormFillEnvironment(entry.Doc, info);
            if (handle == IntPtr.Zero)
            {
                Marshal.FreeHGlobal(info);
                return;
            }
            entry.FormInfo = info;
            entry.FormHandle = handle;
        }
        catch
        {
            // Rendering without form support is still possible.
        }
    }

    // ------------------------------------------------------------------ pages (worker thread only)

    private IntPtr GetPage(DocEntry entry, int index)
    {
        if (index < 0 || index >= entry.PageCount)
            throw new PdfException($"Page {index + 1} does not exist.", FPDF_ERR_PAGE);

        if (entry.Pages.TryGetValue(index, out var slot))
        {
            entry.PageLru.Remove(slot.Node);
            entry.PageLru.AddFirst(slot.Node);
            return slot.Page;
        }

        IntPtr page = FPDF_LoadPage(entry.Doc, index);
        if (page == IntPtr.Zero) throw new PdfException($"Page {index + 1} could not be loaded.", FPDF_ERR_PAGE);
        if (entry.FormHandle != IntPtr.Zero) FORM_OnAfterLoadPage(page, entry.FormHandle);

        var node = new LinkedListNode<int>(index);
        entry.PageLru.AddFirst(node);
        entry.Pages[index] = (page, node);

        while (entry.Pages.Count > MaxOpenPages)
        {
            var last = entry.PageLru.Last;
            if (last is null) break;
            entry.PageLru.RemoveLast();
            if (entry.Pages.Remove(last.Value, out var old))
            {
                if (entry.FormHandle != IntPtr.Zero) FORM_OnBeforeClosePage(old.Page, entry.FormHandle);
                FPDF_ClosePage(old.Page);
            }
        }
        return page;
    }

    // ------------------------------------------------------------------ geometry

    /// <summary>Page geometry in PDF user space, including the document's own /Rotate.</summary>
    private readonly record struct PageGeom(double L, double B, double R, double T, int Rot)
    {
        public double DispW => Rot is 1 or 3 ? T - B : R - L;
        public double DispH => Rot is 1 or 3 ? R - L : T - B;
    }

    private static PageGeom GetGeom(IntPtr page)
    {
        FPDF_GetPageBoundingBox(page, out FS_RECTF bb);
        int rot = FPDFPage_GetRotation(page) & 3;
        double l = bb.Left, b = bb.Bottom, r = bb.Right, t = bb.Top;
        if (r < l) (l, r) = (r, l);
        if (t < b) (b, t) = (t, b);
        if (r - l <= 0.0001 || t - b <= 0.0001) throw new PdfException("The page has an invalid size.");
        return new PageGeom(l, b, r, t, rot);
    }

    /// <summary>Maps a user-space rectangle (left, bottom, right, top) to normalized display space.</summary>
    private static PdfRect Forward(in PageGeom g, double xl, double yb, double xr, double yt)
    {
        switch (g.Rot)
        {
            case 1: return PdfRect.FromEdges(yb - g.B, xl - g.L, yt - g.B, xr - g.L);
            case 2: return PdfRect.FromEdges(g.R - xr, yt - g.B, g.R - xl, yb - g.B);
            case 3: return PdfRect.FromEdges(g.T - yt, g.R - xr, g.T - yb, g.R - xl);
            default: return PdfRect.FromEdges(xl - g.L, g.T - yt, xr - g.L, g.T - yb);
        }
    }

    /// <summary>Maps a normalized display rect to user space: returns (left, bottom, right, top).</summary>
    private static (double L, double B, double R, double T) Inverse(in PageGeom g, PdfRect d)
    {
        double dl = d.Left, dt = d.Top, dr = d.Right, db = d.Bottom;
        switch (g.Rot)
        {
            case 1: return (dt + g.L, dl + g.B, db + g.L, dr + g.B);
            case 2: return (g.R - dr, db + g.B, g.R - dl, dt + g.B);
            case 3: return (g.R - db, g.T - dr, g.R - dt, g.T - dl);
            default: return (dl + g.L, g.T - db, dr + g.L, g.T - dt);
        }
    }

    private static PdfPoint InversePoint(in PageGeom g, double x, double y)
    {
        return g.Rot switch
        {
            1 => new PdfPoint(y + g.L, x + g.B),
            2 => new PdfPoint(g.R - x, y + g.B),
            3 => new PdfPoint(g.R - y, g.T - x),
            _ => new PdfPoint(x + g.L, g.T - y),
        };
    }

    private static FS_RECTF ToFsRect(double l, double b, double r, double t) => new() { Left = (float)l, Top = (float)t, Right = (float)r, Bottom = (float)b };

    // ------------------------------------------------------------------ open / close

    public Task<DocumentInfo> OpenAsync(string path, string? password = null, CancellationToken ct = default)
        => Enqueue(() => OpenCore(path, password), ct);

    public Task CloseAsync(long documentId) => Enqueue(() =>
    {
        if (_docs.Remove(documentId, out var entry)) CloseDocEntry(entry);
    });

    private DocumentInfo OpenCore(string path, string? password)
    {
        string fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
            throw new PdfException("The file could not be found: " + fullPath, FPDF_ERR_FILE);

        IntPtr doc = LoadOrThrow(fullPath, password);
        var entry = new DocEntry { Id = _nextId++, Path = fullPath, Password = password, Doc = doc };
        try
        {
            entry.PageCount = FPDF_GetPageCount(doc);
            if (entry.PageCount <= 0) throw new PdfException("The document does not contain any pages.", FPDF_ERR_FORMAT);
            entry.DispW = new double[entry.PageCount];
            entry.DispH = new double[entry.PageCount];

            for (int i = 0; i < entry.PageCount; i++)
            {
                if (FPDF_GetPageSizeByIndexF(doc, i, out FS_SIZEF size) != 0 && size.Width > 0 && size.Height > 0)
                {
                    entry.DispW[i] = size.Width;
                    entry.DispH[i] = size.Height;
                }
                else
                {
                    IntPtr page = FPDF_LoadPage(doc, i);
                    if (page != IntPtr.Zero)
                    {
                        entry.DispW[i] = FPDF_GetPageWidthF(page);
                        entry.DispH[i] = FPDF_GetPageHeightF(page);
                        FPDF_ClosePage(page);
                    }
                    else { entry.DispW[i] = 595; entry.DispH[i] = 842; }
                }
            }

            InitForms(entry);

            var pages = new List<PageInfo>(entry.PageCount);
            for (int i = 0; i < entry.PageCount; i++)
            {
                string label = ReadUtf16Buffer((buf, len) => FPDF_GetPageLabel(doc, i, buf, len)).Trim();
                if (string.IsNullOrWhiteSpace(label)) label = (i + 1).ToString(CultureInfo.InvariantCulture);
                pages.Add(new PageInfo(i, entry.DispW[i], entry.DispH[i], label));
            }

            string Meta(string tag) => ReadUtf16Buffer((buf, len) => FPDF_GetMetaText(doc, AsciiZ(tag), buf, len)).Trim();
            var meta = new DocumentMetadata(
                Meta("Title"), Meta("Author"), Meta("Subject"), Meta("Keywords"),
                Meta("Creator"), Meta("Producer"),
                FormatPdfDate(Meta("CreationDate")), FormatPdfDate(Meta("ModDate")));

            uint perms = FPDF_GetDocPermissions(doc);
            uint userPerms = FPDF_GetDocUserPermissions(doc);
            int secRev = FPDF_GetSecurityHandlerRevision(doc);
            bool encrypted = secRev >= 0;
            FPDF_GetFileVersion(doc, out int fileVersion);
            int formType = FPDF_GetFormType(doc);
            bool tagged = FPDFCatalog_IsTagged(doc) != 0;
            string lang = ReadUtf16Buffer((buf, len) => FPDFCatalog_GetLanguage(doc, buf, len)).Trim();
            long fileSize = 0;
            try { fileSize = new FileInfo(fullPath).Length; } catch { }

            _docs[entry.Id] = entry;

            return new DocumentInfo(
                entry.Id, fullPath, Path.GetFileName(fullPath), entry.PageCount, pages, meta,
                perms, userPerms, encrypted, secRev, fileVersion,
                formType, tagged, lang, fileSize);
        }
        catch
        {
            CloseDocEntry(entry);
            throw;
        }
    }

    private void CloseDocEntry(DocEntry entry)
    {
        foreach (var (_, slot) in entry.Pages)
        {
            try
            {
                if (entry.FormHandle != IntPtr.Zero) FORM_OnBeforeClosePage(slot.Page, entry.FormHandle);
                FPDF_ClosePage(slot.Page);
            }
            catch { }
        }
        entry.Pages.Clear();
        entry.PageLru.Clear();

        if (entry.FormHandle != IntPtr.Zero)
        {
            try { FPDFDOC_ExitFormFillEnvironment(entry.FormHandle); } catch { }
            entry.FormHandle = IntPtr.Zero;
        }
        if (entry.FormInfo != IntPtr.Zero)
        {
            try { Marshal.FreeHGlobal(entry.FormInfo); } catch { }
            entry.FormInfo = IntPtr.Zero;
        }
        if (entry.Doc != IntPtr.Zero)
        {
            try { FPDF_CloseDocument(entry.Doc); } catch { }
            entry.Doc = IntPtr.Zero;
        }
    }

    private static string FormatPdfDate(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string s = raw.Trim();
        if (s.StartsWith("D:", StringComparison.Ordinal)) s = s[2..];
        var m = Regex.Match(s, @"^(\d{4})(\d{2})?(\d{2})?(\d{2})?(\d{2})?(\d{2})?\s*(?:(Z)|([+-])(\d{2})'?(\d{2})?'?)?");
        if (!m.Success) return raw;
        try
        {
            int y = int.Parse(m.Groups[1].Value);
            int mo = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 1;
            int d = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 1;
            int h = m.Groups[4].Success ? int.Parse(m.Groups[4].Value) : 0;
            int mi = m.Groups[5].Success ? int.Parse(m.Groups[5].Value) : 0;
            int se = m.Groups[6].Success ? int.Parse(m.Groups[6].Value) : 0;
            if (mo < 1) mo = 1; if (mo > 12) mo = 12;
            if (d < 1) d = 1; if (d > DateTime.DaysInMonth(Math.Clamp(y, 1, 9999), mo)) d = DateTime.DaysInMonth(Math.Clamp(y, 1, 9999), mo);
            if (h > 23) h = 23; if (mi > 59) mi = 59; if (se > 59) se = 59;
            TimeSpan offset = TimeSpan.Zero;
            if (m.Groups[8].Success)
            {
                int oh = m.Groups[9].Success ? int.Parse(m.Groups[9].Value) : 0;
                int om = m.Groups[10].Success ? int.Parse(m.Groups[10].Value) : 0;
                offset = new TimeSpan(oh, om, 0);
                if (m.Groups[8].Value == "-") offset = -offset;
            }
            var dto = new DateTimeOffset(y, mo, d, h, mi, se, offset);
            return dto.ToLocalTime().ToString("d MMM yyyy, HH:mm", CultureInfo.CurrentCulture);
        }
        catch { return raw; }
    }

    // ------------------------------------------------------------------ rendering

    public Task<TileBitmap> RenderRegionAsync(long documentId, int pageIndex, double scale, int x, int y, int width, int height,
        bool annotations = true, bool forPrint = false, CancellationToken ct = default)
        => Enqueue(() => RenderCore(GetEntry(documentId), pageIndex, scale, x, y, width, height, annotations, forPrint), ct);

    public Task<byte[]> RenderPageAsync(long documentId, int pageIndex, double scale, bool annotations = true, bool forPrint = false, CancellationToken ct = default)
        => Enqueue(() =>
        {
            var e = GetEntry(documentId);
            int pw = Math.Max(1, (int)Math.Ceiling(e.DispW[pageIndex] * scale));
            int ph = Math.Max(1, (int)Math.Ceiling(e.DispH[pageIndex] * scale));
            var tile = RenderCore(e, pageIndex, scale, 0, 0, pw, ph, annotations, forPrint);
            return tile.Pixels;
        }, ct);

    private unsafe TileBitmap RenderCore(DocEntry entry, int pageIndex, double scale, int x, int y, int width, int height, bool annots, bool forPrint)
    {
        if (scale <= 0 || double.IsNaN(scale) || double.IsInfinity(scale)) throw new ArgumentOutOfRangeException(nameof(scale));
        IntPtr page = GetPage(entry, pageIndex);
        double dw = entry.DispW[pageIndex], dh = entry.DispH[pageIndex];
        int pw = Math.Max(1, (int)Math.Ceiling(dw * scale));
        int ph = Math.Max(1, (int)Math.Ceiling(dh * scale));

        int cx = Math.Max(0, x), cy = Math.Max(0, y);
        int cr = Math.Min(pw, x + width), cb = Math.Min(ph, y + height);
        int outW = cr - cx, outH = cb - cy;
        if (outW <= 0 || outH <= 0) return new TileBitmap(cx, cy, 0, 0, Array.Empty<byte>());
        if ((long)outW * outH > 96_000_000L) throw new PdfException("The requested render region is too large.");

        byte[] buf;
        try { buf = GC.AllocateUninitializedArray<byte>(outW * outH * 4); }
        catch (OutOfMemoryException) { throw new PdfException("There is not enough memory to render this page at the requested size. Lower the zoom level or close other documents."); }
        int flags = (annots ? FPDF_ANNOT : 0) |
                    (forPrint ? FPDF_PRINTING : (FPDF_LCD_TEXT | FPDF_RENDER_LIMITEDIMAGECACHE));

        fixed (byte* p = buf)
        {
            IntPtr bmp = FPDFBitmap_CreateEx(outW, outH, FPDFBitmap_BGRx, (IntPtr)p, outW * 4);
            if (bmp == IntPtr.Zero) throw new PdfException("Failed to allocate a rendering bitmap.");
            try
            {
                FPDFBitmap_FillRect(bmp, 0, 0, outW, outH, 0xFFFFFFFF);
                FPDF_RenderPageBitmap(bmp, page, -cx, -cy, pw, ph, 0, flags);
                if (entry.FormHandle != IntPtr.Zero && Environment.GetEnvironmentVariable("FOLIO_NO_FFL") != "1")
                {
                    FPDF_FFLDraw(entry.FormHandle, bmp, page, -cx, -cy, pw, ph, 0, flags);
                }
            }
            finally
            {
                FPDFBitmap_Destroy(bmp);
            }
        }
        return new TileBitmap(cx, cy, outW, outH, buf);
    }

    /// <summary>Renders the page once at a tiny size, which forces PDFium to build appearance streams for new annotations.</summary>
    private static unsafe void ForceAppearanceGeneration(DocEntry entry, IntPtr page)
    {
        byte[] buf = new byte[8 * 8 * 4];
        fixed (byte* p = buf)
        {
            IntPtr bmp = FPDFBitmap_CreateEx(8, 8, FPDFBitmap_BGRx, (IntPtr)p, 8 * 4);
            if (bmp == IntPtr.Zero) return;
            try
            {
                FPDFBitmap_FillRect(bmp, 0, 0, 8, 8, 0xFFFFFFFF);
                FPDF_RenderPageBitmap(bmp, page, 0, 0, 8, 8, 0, FPDF_ANNOT);
                if (entry.FormHandle != IntPtr.Zero && Environment.GetEnvironmentVariable("FOLIO_NO_FFL") != "1") FPDF_FFLDraw(entry.FormHandle, bmp, page, 0, 0, 8, 8, 0, FPDF_ANNOT);
            }
            finally { FPDFBitmap_Destroy(bmp); }
        }
    }

    // ------------------------------------------------------------------ text

    public Task<PageText> GetPageTextAsync(long documentId, int pageIndex, CancellationToken ct = default)
        => Enqueue(() => GetPageTextCore(GetEntry(documentId), pageIndex), ct);

    private PageText GetPageTextCore(DocEntry entry, int pageIndex)
    {
        IntPtr page = GetPage(entry, pageIndex);
        var geom = GetGeom(page);
        IntPtr tp = FPDFText_LoadPage(page);
        if (tp == IntPtr.Zero)
            return new PageText { PageIndex = pageIndex, PageWidth = geom.DispW, PageHeight = geom.DispH, Chars = Array.Empty<PageChar>(), Text = string.Empty };
        try
        {
            int n = FPDFText_CountChars(tp);
            if (n <= 0)
                return new PageText { PageIndex = pageIndex, PageWidth = geom.DispW, PageHeight = geom.DispH, Chars = Array.Empty<PageChar>(), Text = string.Empty };

            var chars = new PageChar[n];
            var sb = new StringBuilder(n + 16);
            for (int i = 0; i < n; i++)
            {
                uint u = FPDFText_GetUnicode(tp, i);
                double l = 0, r = 0, b = 0, t = 0;
                bool ok = FPDFText_GetCharBox(tp, i, out l, out r, out b, out t) != 0;
                double fs = ok ? FPDFText_GetFontSize(tp, i) : 0;
                PdfRect box;
                if (ok)
                {
                    if (r < l) (l, r) = (r, l);
                    if (t < b) (b, t) = (t, b);
                    box = Forward(geom, l, b, r, t);
                }
                else box = new PdfRect(0, 0, 0, 0);
                chars[i] = new PageChar((int)u, box.Left, box.Top, box.Right, box.Bottom, fs);
                if (u > 0 && u <= 0x10FFFF && !(u >= 0xD800 && u <= 0xDFFF))
                    sb.Append(char.ConvertFromUtf32((int)u));
            }
            return new PageText { PageIndex = pageIndex, PageWidth = geom.DispW, PageHeight = geom.DispH, Chars = chars, Text = sb.ToString() };
        }
        finally
        {
            FPDFText_ClosePage(tp);
        }
    }

    // ------------------------------------------------------------------ outline

    public Task<IReadOnlyList<OutlineNode>> GetOutlineAsync(long documentId, CancellationToken ct = default)
        => Enqueue(() => (IReadOnlyList<OutlineNode>)GetOutlineCore(GetEntry(documentId)), ct);

    private List<OutlineNode> GetOutlineCore(DocEntry entry)
    {
        var result = new List<OutlineNode>();
        int budget = 5000;
        IntPtr first = FPDFBookmark_GetFirstChild(entry.Doc, IntPtr.Zero);
        var visited = new HashSet<IntPtr>();
        ReadOutlineLevel(entry, first, result, 0, visited, ref budget);
        return result;
    }

    private void ReadOutlineLevel(DocEntry entry, IntPtr bookmark, List<OutlineNode> target, int depth, HashSet<IntPtr> visited, ref int budget)
    {
        if (depth > 24) return;
        IntPtr cur = bookmark;
        while (cur != IntPtr.Zero && budget > 0 && !visited.Contains(cur))
        {
            visited.Add(cur);
            budget--;
            var node = new OutlineNode();
            try
            {
                node.Title = ReadUtf16Buffer((buf, len) => FPDFBookmark_GetTitle(cur, buf, len)).Trim();
                int style = FPDFBookmark_GetStyle(cur);
                node.IsItalic = (style & 1) != 0;
                node.IsBold = (style & 2) != 0;

                IntPtr dest = FPDFBookmark_GetDest(entry.Doc, cur);
                IntPtr action = FPDFBookmark_GetAction(cur);
                if (dest == IntPtr.Zero && action != IntPtr.Zero)
                {
                    uint type = FPDFAction_GetType(action);
                    if (type == PDFACTION_GOTO || type == PDFACTION_REMOTEGOTO) dest = FPDFAction_GetDest(entry.Doc, action);
                    else if (type == PDFACTION_URI)
                        node.Uri = ReadUtf8String((buf, len) => FPDFAction_GetURIPath(entry.Doc, action, buf, len)).Trim();
                }
                if (dest != IntPtr.Zero)
                {
                    int pi = FPDFDest_GetDestPageIndex(entry.Doc, dest);
                    if (pi >= 0 && pi < entry.PageCount) node.PageIndex = pi;
                    if (FPDFDest_GetLocationInPage(dest, out int hx, out int hy, out int hz, out float x, out float y, out float zoom) != 0)
                    {
                        if (hx != 0) node.DestX = x;
                        if (hy != 0) node.DestY = y;
                        if (hz != 0 && zoom > 0) node.Zoom = zoom;
                    }
                    // Express the destination as a normalized display-space point (left-to-right, top-to-bottom).
                    if (node.PageIndex >= 0 && (node.DestX is not null || node.DestY is not null))
                    {
                        try
                        {
                            var dg = GetGeom(GetPage(entry, node.PageIndex));
                            double ux = node.DestX ?? dg.L + (dg.R - dg.L) * 0.5;
                            double uy = node.DestY ?? dg.T;
                            var dp = Forward(dg, ux, uy, ux, uy);
                            node.DestX = dp.X / dg.DispW;
                            node.DestY = dp.Y / dg.DispH;
                        }
                        catch { node.DestX = null; node.DestY = null; }
                    }
                }
                if (string.IsNullOrEmpty(node.Title)) node.Title = node.PageIndex >= 0 ? $"Page {node.PageIndex + 1}" : "(untitled)";

                IntPtr child = FPDFBookmark_GetFirstChild(entry.Doc, cur);
                if (child != IntPtr.Zero) ReadOutlineLevel(entry, child, node.Children, depth + 1, visited, ref budget);
            }
            catch { /* skip malformed bookmark */ }

            target.Add(node);
            cur = FPDFBookmark_GetNextSibling(entry.Doc, cur);
        }
    }

    // ------------------------------------------------------------------ links

    public Task<IReadOnlyList<LinkInfo>> GetLinksAsync(long documentId, int pageIndex, CancellationToken ct = default)
        => Enqueue(() => (IReadOnlyList<LinkInfo>)GetLinksCore(GetEntry(documentId), pageIndex), ct);

    private List<LinkInfo> GetLinksCore(DocEntry entry, int pageIndex)
    {
        var list = new List<LinkInfo>();
        IntPtr page = GetPage(entry, pageIndex);
        var geom = GetGeom(page);
        int start = 0;
        IntPtr link;
        int guard = 0;
        while (guard++ < 4000 && FPDFLink_Enumerate(page, ref start, out link) != 0)
        {
            if (link == IntPtr.Zero) continue;
            if (FPDFLink_GetAnnotRect(link, out FS_RECTF rc) == 0) continue;
            double l = Math.Min(rc.Left, rc.Right), r = Math.Max(rc.Left, rc.Right);
            double b = Math.Min(rc.Bottom, rc.Top), t = Math.Max(rc.Bottom, rc.Top);
            if (r - l <= 0.01 || t - b <= 0.01) continue;
            PdfRect rect = Forward(geom, l, b, r, t);

            int destPage = -1; double? dx = null, dy = null, zoom = null; string? uri = null;
            try
            {
                IntPtr dest = FPDFLink_GetDest(entry.Doc, link);
                IntPtr action = FPDFLink_GetAction(link);
                if (dest == IntPtr.Zero && action != IntPtr.Zero)
                {
                    uint type = FPDFAction_GetType(action);
                    if (type == PDFACTION_GOTO || type == PDFACTION_REMOTEGOTO) dest = FPDFAction_GetDest(entry.Doc, action);
                    else if (type == PDFACTION_URI)
                    {
                        string u = ReadUtf8String((buf, len) => FPDFAction_GetURIPath(entry.Doc, action, buf, len)).Trim();
                        if (!string.IsNullOrEmpty(u)) uri = u;
                    }
                }
                if (dest != IntPtr.Zero)
                {
                    int pi = FPDFDest_GetDestPageIndex(entry.Doc, dest);
                    if (pi >= 0 && pi < entry.PageCount) destPage = pi;
                    if (FPDFDest_GetLocationInPage(dest, out int hx, out int hy, out int hz, out float x, out float y, out float z) != 0)
                    {
                        if (hx != 0) dx = x;
                        if (hy != 0) dy = y;
                        if (hz != 0 && z > 0) zoom = z;
                    }
                    // Express the destination as a normalized display-space point (left-to-right, top-to-bottom).
                    if (destPage >= 0 && (dx is not null || dy is not null))
                    {
                        try
                        {
                            var dg = GetGeom(GetPage(entry, destPage));
                            double ux = dx ?? dg.L + (dg.R - dg.L) * 0.5;
                            double uy = dy ?? dg.T;
                            var dp = Forward(dg, ux, uy, ux, uy);
                            dx = dp.X / dg.DispW;
                            dy = dp.Y / dg.DispH;
                        }
                        catch { dx = null; dy = null; }
                    }
                }
                if (destPage < 0 && uri is null) continue;
                list.Add(new LinkInfo(rect, destPage, dx, dy, zoom, uri));
            }
            catch { }
        }
        return list;
    }

    // ------------------------------------------------------------------ annotations

    public Task<IReadOnlyList<AnnotationInfo>> GetAnnotationsAsync(long documentId, int pageIndex, CancellationToken ct = default)
        => Enqueue(() => (IReadOnlyList<AnnotationInfo>)GetAnnotationsCore(GetEntry(documentId), pageIndex), ct);

    private List<AnnotationInfo> GetAnnotationsCore(DocEntry entry, int pageIndex)
    {
        var list = new List<AnnotationInfo>();
        IntPtr page = GetPage(entry, pageIndex);
        var geom = GetGeom(page);
        int count = FPDFPage_GetAnnotCount(page);
        for (int i = 0; i < count; i++)
        {
            IntPtr a = FPDFPage_GetAnnot(page, i);
            if (a == IntPtr.Zero) continue;
            try
            {
                int subtype = FPDFAnnot_GetSubtype(a);
                PdfRect rect = new(0, 0, 0, 0);
                if (FPDFAnnot_GetRect(a, out FS_RECTF rc) != 0)
                {
                    double l = Math.Min(rc.Left, rc.Right), r = Math.Max(rc.Left, rc.Right);
                    double b = Math.Min(rc.Bottom, rc.Top), t = Math.Max(rc.Bottom, rc.Top);
                    rect = Forward(geom, l, b, r, t);
                }
                byte cr = 0, cg = 0, cb = 0, ca = 255;
                bool haveColor = false;
                if (subtype == FPDF_ANNOT_FREETEXT && TryParseDaColor(ReadAnnotString(a, "DA"), out cr, out cg, out cb))
                {
                    // For FreeText the /DA colour is the visible text colour; /C is only the box background.
                    haveColor = true;
                }
                if (!haveColor && entry.AnnotColors.TryGetValue(pageIndex, out var knownColors) && i < knownColors.Count && knownColors[i] is { } known)
                {
                    cr = known.R; cg = known.G; cb = known.B; ca = 255; haveColor = true;
                }
                // Only markup-style annotations are read this way. Widgets (form fields) must never have their
                // appearance stream touched: replacing a widget's /AP breaks form rendering for the whole page.
                if (!haveColor && IsMarkupLike(subtype) && TryReadAnnotColor(a, out cr, out cg, out cb, out ca)) { }
                string contents = ReadAnnotString(a, "Contents");
                string author = ReadAnnotString(a, "T");
                string subject = ReadAnnotString(a, "Subj");
                string name = ReadAnnotString(a, "Name");
                string reference = ReadAnnotString(a, "NM");
                string parentRef = ReadAnnotString(a, "FolioParent");
                string state = ReadAnnotString(a, "State");
                string stateModel = ReadAnnotString(a, "StateModel");
                DateTimeOffset? modified = TryParsePdfDate(ReadAnnotString(a, "M"));
                float bw = 0;
                if (FPDFAnnot_GetBorder(a, out _, out _, out float w) != 0) bw = w;
                int flags = FPDFAnnot_GetFlags(a);
                list.Add(new AnnotationInfo(i, subtype, rect, cr, cg, cb, ca, contents, author, subject, name, bw, reference,
                    parentRef, state, stateModel, modified, flags));
            }
            catch { }
            finally { FPDFPage_CloseAnnot(a); }
        }
        return list;
    }

    private static string ReadAnnotString(IntPtr annot, string key)
    {
        try
        {
            byte[] k = AsciiZ(key);
            uint need = FPDFAnnot_GetStringValue(annot, k, null, 0);
            if (need <= 2) return string.Empty;
            var buf = new byte[need];
            uint got = FPDFAnnot_GetStringValue(annot, k, buf, need);
            return DecodeUtf16(buf, got);
        }
        catch { return string.Empty; }
    }

    private static bool TryParseDaColor(string da, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (string.IsNullOrEmpty(da)) return false;
        var m = Regex.Match(da, @"(\d*\.?\d+)\s+(\d*\.?\d+)\s+(\d*\.?\d+)\s+rg\b");
        if (!m.Success) return false;
        if (!double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double r1) ||
            !double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double g1) ||
            !double.TryParse(m.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double b1)) return false;
        r = (byte)Math.Clamp((int)Math.Round(r1 * 255), 0, 255);
        g = (byte)Math.Clamp((int)Math.Round(g1 * 255), 0, 255);
        b = (byte)Math.Clamp((int)Math.Round(b1 * 255), 0, 255);
        return true;
    }

    private static bool SetAnnotString(IntPtr annot, string key, string? value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        return FPDFAnnot_SetStringValue(annot, AsciiZ(key), Utf16Z(value)) != 0;
    }

    private static readonly string[] StatusStates = { "Accepted", "Rejected", "Completed", "Cancelled" };

    /// <summary>PDF dates: D:YYYYMMDDHHmmSS with an optional Z or ±HH'mm' zone, or Folio's compact yyyyMMddHHmmsszzz form.</summary>
    private static DateTimeOffset? TryParsePdfDate(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim();
        if (s.StartsWith("D:", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        var m = Regex.Match(s, @"^(\d{4})(\d{2})?(\d{2})?(\d{2})?(\d{2})?(\d{2})?(Z|[+-]\d{2}:?\d{2}|[+-]\d{2})?");
        if (!m.Success) return null;
        int I(int g) => m.Groups[g].Success ? int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture) : 0;
        try
        {
            var local = new DateTime(I(1), Math.Max(1, I(2)), Math.Max(1, I(3)), I(4), I(5), I(6), DateTimeKind.Unspecified);
            string zone = m.Groups[7].Value;
            if (zone.Length == 0)
                return new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Local));
            if (zone == "Z") return new DateTimeOffset(local, TimeSpan.Zero);
            string z = zone.Replace(":", "");
            int sign = z[0] == '-' ? -1 : 1;
            int hh = int.Parse(z.Substring(1, 2), CultureInfo.InvariantCulture);
            int mm = z.Length >= 5 ? int.Parse(z.Substring(3, 2), CultureInfo.InvariantCulture) : 0;
            var off = new TimeSpan(sign * hh, sign * mm, 0);
            return new DateTimeOffset(local, off);
        }
        catch { return null; }
    }

    /// <summary>Annotation subtypes whose /C colour we read. Widgets (20), links (2), popups (16) and the like are excluded.</summary>
    private static bool IsMarkupLike(int subtype) => subtype is
        FPDF_ANNOT_TEXT or FPDF_ANNOT_FREETEXT or 4 or 5 or 6 or 7 or 8 or
        FPDF_ANNOT_HIGHLIGHT or FPDF_ANNOT_UNDERLINE or FPDF_ANNOT_SQUIGGLY or FPDF_ANNOT_STRIKEOUT or
        13 or 14 or FPDF_ANNOT_INK or 17 or 18 or 19 or 29;

    /// <summary>
    /// Reads the main colour of a markup annotation. PDFium refuses to read /C once an annotation has an
    /// appearance stream (which is the case after rendering or after saving and reopening). In that case
    /// the stale appearance stream is dropped and PDFium rebuilds it from /C on the next render.
    /// It must never be re-attached through FPDFAnnot_SetAP: that API rewrites /BBox to the annotation
    /// rectangle and strips /Resources, /Matrix and /Font, which breaks rendering of the annotation
    /// (form widgets in particular lose their fonts and text entirely).
    /// Never call this for form widgets.
    /// </summary>
    private static bool TryReadAnnotColor(IntPtr annot, out byte r, out byte g, out byte b, out byte a)
    {
        r = g = b = 0; a = 255;
        if (FPDFAnnot_GetColor(annot, FPDFANNOT_COLORTYPE_Color, out uint ur, out uint ug, out uint ub, out uint ua) != 0)
        {
            r = (byte)Math.Clamp(ur, 0, 255); g = (byte)Math.Clamp(ug, 0, 255); b = (byte)Math.Clamp(ub, 0, 255); a = (byte)Math.Clamp(ua, 0, 255);
            return true;
        }
        if (FPDFAnnot_SetAP(annot, 0, null) == 0) return false;
        if (FPDFAnnot_GetColor(annot, FPDFANNOT_COLORTYPE_Color, out ur, out ug, out ub, out ua) == 0) return false;
        r = (byte)Math.Clamp(ur, 0, 255); g = (byte)Math.Clamp(ug, 0, 255); b = (byte)Math.Clamp(ub, 0, 255); a = (byte)Math.Clamp(ua, 0, 255);
        return true;
    }

    public Task<IReadOnlyList<IReadOnlyList<PdfPoint>>> GetInkStrokesAsync(long documentId, int pageIndex, int annotIndex, CancellationToken ct = default)
        => Enqueue(() =>
        {
            var entry = GetEntry(documentId);
            IntPtr page = GetPage(entry, pageIndex);
            var geom = GetGeom(page);
            var result = new List<IReadOnlyList<PdfPoint>>();
            IntPtr annot = FPDFPage_GetAnnot(page, annotIndex);
            if (annot == IntPtr.Zero) return (IReadOnlyList<IReadOnlyList<PdfPoint>>)result;
            try
            {
                uint count = FPDFAnnot_GetInkListCount(annot);
                for (uint i = 0; i < count; i++)
                {
                    uint n = FPDFAnnot_GetInkListPath(annot, i, null, 0);
                    if (n == 0) continue;
                    var buf = new FS_POINTF[n];
                    uint got = FPDFAnnot_GetInkListPath(annot, i, buf, n);
                    var pts = new List<PdfPoint>((int)got);
                    for (int k = 0; k < got; k++)
                    {
                        var box = Forward(geom, buf[k].X, buf[k].Y, buf[k].X, buf[k].Y);
                        pts.Add(new PdfPoint(box.X, box.Y));
                    }
                    result.Add(pts);
                }
            }
            finally { FPDFPage_CloseAnnot(annot); }
            return (IReadOnlyList<IReadOnlyList<PdfPoint>>)result;
        }, ct);

    public Task<int> AddMarkupAsync(long documentId, int pageIndex, int subtype, AnnotationColor color, IReadOnlyList<PdfRect> rects,
        string author, string? contents = null, string? subject = null, string? refId = null, CancellationToken ct = default)
        => Enqueue(() => AddMarkupCore(GetEntry(documentId), pageIndex, subtype, color, rects, author, contents, subject, refId), ct);

    private int AddMarkupCore(DocEntry entry, int pageIndex, int subtype, AnnotationColor color, IReadOnlyList<PdfRect> rects,
        string author, string? contents, string? subject, string? refId = null)
    {
            if (subtype is not (FPDF_ANNOT_HIGHLIGHT or FPDF_ANNOT_UNDERLINE or FPDF_ANNOT_STRIKEOUT or FPDF_ANNOT_SQUIGGLY))
                throw new ArgumentException("Unsupported markup subtype.", nameof(subtype));
            var clean = rects.Where(r => r.Width > 0.05 && r.Height > 0.05).ToList();
            if (clean.Count == 0) throw new PdfException("Nothing is selected.");
            if (clean.Count > 5000) clean = clean.Take(5000).ToList();

            IntPtr page = GetPage(entry, pageIndex);
            var geom = GetGeom(page);
            PdfRect bounds = clean[0];
            foreach (var r in clean.Skip(1)) bounds = bounds.Union(r);
            var (bl, bb, br, bt) = Inverse(geom, bounds);

            IntPtr annot = FPDFPage_CreateAnnot(page, subtype);
            if (annot == IntPtr.Zero) throw new PdfException("The annotation could not be created.");
            try
            {
                var rect = ToFsRect(bl, bb, br, bt);
                FPDFAnnot_SetRect(annot, ref rect);
                if (FPDFAnnot_SetColor(annot, FPDFANNOT_COLORTYPE_Color, color.R, color.G, color.B, 255) == 0)
                    throw new PdfException("The annotation colour could not be applied.");
                FPDFAnnot_SetFlags(annot, 4 /* print */);
                foreach (var r in clean)
                {
                    var (l, b, rr, t) = Inverse(geom, r);
                    var quad = new FS_QUADPOINTSF { X1 = (float)l, Y1 = (float)t, X2 = (float)rr, Y2 = (float)t, X3 = (float)l, Y3 = (float)b, X4 = (float)rr, Y4 = (float)b };
                    if (FPDFAnnot_AppendAttachmentPoints(annot, ref quad) == 0)
                        throw new PdfException("The annotation geometry could not be stored.");
                }
                SetAnnotString(annot, "T", author);
                SetAnnotString(annot, "Contents", contents);
                SetAnnotString(annot, "Subj", subject ?? "Highlight");
                SetAnnotString(annot, "NM", string.IsNullOrWhiteSpace(refId) ? "hl-" + Guid.NewGuid().ToString("N")[..12] : refId);
            }
            finally { FPDFPage_CloseAnnot(annot); }

            int index = FPDFPage_GetAnnotCount(page) - 1;
            RememberAnnotColor(entry, pageIndex, index, color);
            entry.TouchedPages.Add(pageIndex);
            ForceAppearanceGeneration(entry, page);
            InvalidatePage(entry, pageIndex);
            return index;
    }

    public Task<int> AddInkAsync(long documentId, int pageIndex, AnnotationColor color, float width,
        IReadOnlyList<IReadOnlyList<PdfPoint>> strokes, string author, CancellationToken ct = default)
        => Enqueue(() => AddInkCore(GetEntry(documentId), pageIndex, color, width, strokes, author), ct);

    /// <summary>Adds ink with explicit metadata (used to restore annotations and to give signatures their own kind).</summary>
    public Task<int> AddInkAsync(long documentId, int pageIndex, AnnotationColor color, float width,
        IReadOnlyList<IReadOnlyList<PdfPoint>> strokes, string author, string? subject, string? refId, string? contents,
        CancellationToken ct = default)
        => Enqueue(() => AddInkCore(GetEntry(documentId), pageIndex, color, width, strokes, author, subject, refId, contents), ct);

    /// <summary>
    /// Places a visual signature: an ink annotation with the subject "Signature", its own reference id and
    /// the signature's display name as contents. This is drawn ink, not a cryptographic digital signature.
    /// </summary>
    public Task<int> AddSignatureAsync(long documentId, int pageIndex, AnnotationColor color, float width,
        IReadOnlyList<IReadOnlyList<PdfPoint>> strokes, string author, string? name = null, string? refId = null,
        CancellationToken ct = default)
        => Enqueue(() => AddInkCore(GetEntry(documentId), pageIndex, color, width, strokes, author, "Signature",
            string.IsNullOrEmpty(refId) ? "sig-" + Guid.NewGuid().ToString("N")[..12] : refId,
            string.IsNullOrWhiteSpace(name) ? "Signature" : name), ct);

    private int AddInkCore(DocEntry entry, int pageIndex, AnnotationColor color, float width,
        IReadOnlyList<IReadOnlyList<PdfPoint>> strokes, string author, string? subject = null, string? refId = null, string? contents = null)
    {
            IntPtr page = GetPage(entry, pageIndex);
            var geom = GetGeom(page);
            var userStrokes = new List<List<FS_POINTF>>();
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (var stroke in strokes)
            {
                var pts = new List<FS_POINTF>();
                foreach (var pt in stroke)
                {
                    var up = InversePoint(geom, pt.X, pt.Y);
                    if (up.X < geom.L - 2 || up.X > geom.R + 2 || up.Y < geom.B - 2 || up.Y > geom.T + 2) continue;
                    pts.Add(new FS_POINTF { X = (float)up.X, Y = (float)up.Y });
                    minX = Math.Min(minX, up.X); maxX = Math.Max(maxX, up.X);
                    minY = Math.Min(minY, up.Y); maxY = Math.Max(maxY, up.Y);
                }
                if (pts.Count >= 2) userStrokes.Add(pts);
            }
            if (userStrokes.Count == 0) throw new PdfException("The ink stroke is too short.");
            float safeWidth = Math.Clamp(width, 0.5f, 48f);

            IntPtr annot = FPDFPage_CreateAnnot(page, FPDF_ANNOT_INK);
            if (annot == IntPtr.Zero) throw new PdfException("The ink annotation could not be created.");
            try
            {
                double pad = safeWidth / 2.0 + 1.5;
                var rect = ToFsRect(minX - pad, minY - pad, maxX + pad, maxY + pad);
                FPDFAnnot_SetRect(annot, ref rect);
                if (FPDFAnnot_SetColor(annot, FPDFANNOT_COLORTYPE_Color, color.R, color.G, color.B, 255) == 0)
                    throw new PdfException("The ink colour could not be applied.");
                FPDFAnnot_SetFlags(annot, 4);
                FPDFAnnot_SetBorder(annot, 0, 0, safeWidth);
                foreach (var pts in userStrokes)
                {
                    unsafe
                    {
                        fixed (FS_POINTF* ptr = pts.ToArray())
                        {
                            int res = FPDFAnnot_AddInkStroke(annot, ptr, (nuint)pts.Count);
                            if (res < 0) throw new PdfException("The ink stroke could not be stored.");
                        }
                    }
                }
                SetAnnotString(annot, "T", author);
                SetAnnotString(annot, "Subj", subject ?? "Ink");
                SetAnnotString(annot, "NM", refId);
                SetAnnotString(annot, "Contents", string.IsNullOrWhiteSpace(contents) ? null : contents);
                FPDFAnnot_SetStringValue(annot, AsciiZ("M"), Utf16Z(DateTimeOffset.Now.ToString("yyyyMMddHHmmsszzz", CultureInfo.InvariantCulture)));
            }
            finally { FPDFPage_CloseAnnot(annot); }

            int index = FPDFPage_GetAnnotCount(page) - 1;
            RememberAnnotColor(entry, pageIndex, index, color);
            entry.TouchedPages.Add(pageIndex);
            ForceAppearanceGeneration(entry, page);
            InvalidatePage(entry, pageIndex);
            return index;
    }

    public Task<int> AddTextNoteAsync(long documentId, int pageIndex, double x, double y, AnnotationColor color,
        string contents, string author, string iconName = "Note", string? refId = null, CancellationToken ct = default)
        => Enqueue(() => AddTextNoteCore(GetEntry(documentId), pageIndex, x, y, color, contents, author, iconName, refId), ct);

    private int AddTextNoteCore(DocEntry entry, int pageIndex, double x, double y, AnnotationColor color,
        string contents, string author, string iconName, string? refId = null)
    {
            IntPtr page = GetPage(entry, pageIndex);
            var geom = GetGeom(page);
            const double size = 20.0;
            x = Math.Clamp(x, 0, geom.DispW - size);
            y = Math.Clamp(y, 0, geom.DispH - size);
            // Bottom-left corner of the display-space rectangle mapped into user space.
            var bl = InversePoint(geom, x, y + size);
            // Preserve a 20x20 icon: the inverse mapping rotates axes, so compute both corners.
            var tr = InversePoint(geom, x + size, y);
            double ul = Math.Min(bl.X, tr.X), ur = Math.Max(bl.X, tr.X);
            double ub = Math.Min(bl.Y, tr.Y), ut = Math.Max(bl.Y, tr.Y);

            IntPtr annot = FPDFPage_CreateAnnot(page, FPDF_ANNOT_TEXT);
            if (annot == IntPtr.Zero) throw new PdfException("The note could not be created.");
            try
            {
                var rect = ToFsRect(ul, ub, ur, ut);
                FPDFAnnot_SetRect(annot, ref rect);
                if (FPDFAnnot_SetColor(annot, FPDFANNOT_COLORTYPE_Color, color.R, color.G, color.B, 255) == 0)
                    throw new PdfException("The note colour could not be applied.");
                FPDFAnnot_SetFlags(annot, 4);
                SetAnnotString(annot, "Contents", string.IsNullOrEmpty(contents) ? " " : contents);
                SetAnnotString(annot, "T", author);
                SetAnnotString(annot, "Subj", "Note");
                SetAnnotString(annot, "Name", iconName);
                SetAnnotString(annot, "NM", string.IsNullOrWhiteSpace(refId) ? "note-" + Guid.NewGuid().ToString("N")[..12] : refId);
                FPDFAnnot_SetStringValue(annot, AsciiZ("M"), Utf16Z(DateTimeOffset.Now.ToString("yyyyMMddHHmmsszzz", CultureInfo.InvariantCulture)));
            }
            finally { FPDFPage_CloseAnnot(annot); }

            int index = FPDFPage_GetAnnotCount(page) - 1;
            RememberAnnotColor(entry, pageIndex, index, color);
            entry.TouchedPages.Add(pageIndex);
            ForceAppearanceGeneration(entry, page);
            InvalidatePage(entry, pageIndex);
            return index;
    }

    /// <summary>
    /// Adds a comment reply: a hidden Text annotation that points at its parent through the custom
    /// /FolioParent key (the parent's /NM reference). It is stored in the PDF, prints nothing and never
    /// appears as a sticky note on the page.
    /// </summary>
    public Task<int> AddReplyAsync(long documentId, int pageIndex, double x, double y, AnnotationColor color,
        string contents, string author, string parentRef, string? refId = null, CancellationToken ct = default)
        => Enqueue(() =>
        {
            if (string.IsNullOrWhiteSpace(parentRef)) throw new PdfException("The comment being replied to no longer exists.");
            var entry = GetEntry(documentId);
            IntPtr page = GetPage(entry, pageIndex);
            var geom = GetGeom(page);
            const double size = 20.0;
            x = Math.Clamp(x, 0, Math.Max(0, geom.DispW - size));
            y = Math.Clamp(y, 0, Math.Max(0, geom.DispH - size));
            var bl = InversePoint(geom, x, y + size);
            var tr = InversePoint(geom, x + size, y);
            double ul = Math.Min(bl.X, tr.X), ur = Math.Max(bl.X, tr.X);
            double ub = Math.Min(bl.Y, tr.Y), ut = Math.Max(bl.Y, tr.Y);

            IntPtr annot = FPDFPage_CreateAnnot(page, FPDF_ANNOT_TEXT);
            if (annot == IntPtr.Zero) throw new PdfException("The reply could not be created.");
            try
            {
                var rect = ToFsRect(ul, ub, ur, ut);
                FPDFAnnot_SetRect(annot, ref rect);
                FPDFAnnot_SetColor(annot, FPDFANNOT_COLORTYPE_Color, color.R, color.G, color.B, 255);
                FPDFAnnot_SetFlags(annot, 2 /* hidden: replies show only in the Comments panel */);
                SetAnnotString(annot, "Contents", string.IsNullOrEmpty(contents) ? " " : contents);
                SetAnnotString(annot, "T", author);
                SetAnnotString(annot, "Subj", "Reply");
                SetAnnotString(annot, "NM", string.IsNullOrWhiteSpace(refId) ? "reply-" + Guid.NewGuid().ToString("N")[..12] : refId);
                SetAnnotString(annot, "FolioParent", parentRef);
                FPDFAnnot_SetStringValue(annot, AsciiZ("M"), Utf16Z(DateTimeOffset.Now.ToString("yyyyMMddHHmmsszzz", CultureInfo.InvariantCulture)));
            }
            finally { FPDFPage_CloseAnnot(annot); }

            int index = FPDFPage_GetAnnotCount(page) - 1;
            RememberAnnotColor(entry, pageIndex, index, color);
            entry.TouchedPages.Add(pageIndex);
            ForceAppearanceGeneration(entry, page);
            InvalidatePage(entry, pageIndex);
            return index;
        }, ct);

    /// <summary>Returns the annotation's /NM reference, assigning one first if the annotation predates Folio's references.</summary>
    public Task<string> EnsureAnnotNameAsync(long documentId, int pageIndex, int annotIndex, CancellationToken ct = default)
        => Enqueue(() =>
        {
            var entry = GetEntry(documentId);
            IntPtr page = GetPage(entry, pageIndex);
            IntPtr annot = FPDFPage_GetAnnot(page, annotIndex);
            if (annot == IntPtr.Zero) throw new PdfException("The annotation no longer exists.");
            try
            {
                string nm = ReadAnnotString(annot, "NM");
                if (!string.IsNullOrWhiteSpace(nm)) return nm;
                nm = "fol-" + Guid.NewGuid().ToString("N")[..12];
                FPDFAnnot_SetStringValue(annot, AsciiZ("NM"), Utf16Z(nm));
                entry.TouchedPages.Add(pageIndex);
                return nm;
            }
            finally { FPDFPage_CloseAnnot(annot); }
        }, ct);

    /// <summary>Valid review states for a comment thread. \"None\" clears the status.</summary>
    public static readonly IReadOnlyList<string> ReviewStates = new[] { "None", "Accepted", "Rejected", "Completed", "Cancelled" };

    /// <summary>
    /// Sets the review status of a comment (Acrobat-compatible /State + /StateModel keys, plus Folio's
    /// /State value of None when cleared). Returns the status stored.
    /// </summary>
    public Task<string> SetAnnotationStatusAsync(long documentId, int pageIndex, int annotIndex, string state, CancellationToken ct = default)
        => Enqueue(() =>
        {
            string normalized = ReviewStates.FirstOrDefault(s => string.Equals(s, state, StringComparison.OrdinalIgnoreCase)) ?? "None";
            var entry = GetEntry(documentId);
            IntPtr page = GetPage(entry, pageIndex);
            IntPtr annot = FPDFPage_GetAnnot(page, annotIndex);
            if (annot == IntPtr.Zero) throw new PdfException("The annotation no longer exists.");
            try
            {
                string model = normalized == "None" ? "Marked" : "Review";
                FPDFAnnot_SetStringValue(annot, AsciiZ("State"), Utf16Z(normalized));
                FPDFAnnot_SetStringValue(annot, AsciiZ("StateModel"), Utf16Z(model));
                FPDFAnnot_SetStringValue(annot, AsciiZ("M"), Utf16Z(DateTimeOffset.Now.ToString("yyyyMMddHHmmsszzz", CultureInfo.InvariantCulture)));
            }
            finally { FPDFPage_CloseAnnot(annot); }
            entry.TouchedPages.Add(pageIndex);
            // Status never changes an annotation's rendered appearance, so no appearance regeneration is needed.
            return normalized;
        }, ct);

    public Task SetAnnotationContentsAsync(long documentId, int pageIndex, int annotIndex, string contents, string? author = null, CancellationToken ct = default)
        => Enqueue(() =>
        {
            var entry = GetEntry(documentId);
            IntPtr page = GetPage(entry, pageIndex);
            IntPtr annot = FPDFPage_GetAnnot(page, annotIndex);
            if (annot == IntPtr.Zero) throw new PdfException("The annotation no longer exists.");
            try
            {
                // An empty value must still be stored, so write a space to keep the key present.
                FPDFAnnot_SetStringValue(annot, AsciiZ("Contents"), Utf16Z(string.IsNullOrEmpty(contents) ? " " : contents));
                if (!string.IsNullOrEmpty(author) && string.IsNullOrEmpty(ReadAnnotString(annot, "T")))
                    SetAnnotString(annot, "T", author);
                FPDFAnnot_SetStringValue(annot, AsciiZ("M"), Utf16Z(DateTimeOffset.Now.ToString("yyyyMMddHHmmsszzz").Replace(":", "")));
            }
            finally { FPDFPage_CloseAnnot(annot); }
            entry.TouchedPages.Add(pageIndex);
        }, ct);

    /// <summary>
    /// Changes the colour and/or text of a user-created markup, ink stroke, note or FreeText annotation.
    /// PDFium caches generated appearance streams, so the annotation is recreated with the same geometry and
    /// the new values. Returns the annotation's new index (it moves to the end of the page's annotation list).
    /// </summary>
    /// <summary>Reads the font size recorded in a FreeText annotation's default appearance string (falls back to 14 pt).</summary>
    public Task<double> GetFreeTextFontSizeAsync(long documentId, int pageIndex, int annotIndex, CancellationToken ct = default)
        => Enqueue(() =>
        {
            var entry = GetEntry(documentId);
            IntPtr page = GetPage(entry, pageIndex);
            IntPtr annot = FPDFPage_GetAnnot(page, annotIndex);
            if (annot == IntPtr.Zero) return 14.0;
            try
            {
                var da = ReadAnnotString(annot, "DA");
                var m = Regex.Match(da, @"(\d*\.?\d+)\s+Tf\b");
                if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double fs) && fs >= 4 && fs <= 144)
                    return fs;
                return 14.0;
            }
            finally { FPDFPage_CloseAnnot(annot); }
        }, ct);

    public Task<int> UpdateAnnotationAsync(long documentId, int pageIndex, int annotIndex, AnnotationColor? color, string? contents, CancellationToken ct = default)
        => Enqueue(() => UpdateAnnotationCore(GetEntry(documentId), pageIndex, annotIndex, color, contents), ct);

    private int UpdateAnnotationCore(DocEntry entry, int pageIndex, int annotIndex, AnnotationColor? newColor, string? newContents)
    {
        IntPtr page = GetPage(entry, pageIndex);
        IntPtr annot = FPDFPage_GetAnnot(page, annotIndex);
        if (annot == IntPtr.Zero) throw new PdfException("The annotation no longer exists.");
        bool remember = false;
        AnnotationColor? rememberedColor = null;
        try
        {
            int subtype = FPDFAnnot_GetSubtype(annot);
            if (subtype is not (FPDF_ANNOT_TEXT or FPDF_ANNOT_FREETEXT or FPDF_ANNOT_HIGHLIGHT or FPDF_ANNOT_UNDERLINE or FPDF_ANNOT_SQUIGGLY or FPDF_ANNOT_STRIKEOUT or FPDF_ANNOT_INK))
                throw new PdfException("This annotation cannot be edited.");
            if (newColor is null && newContents is null) return annotIndex;

            // Generated appearance streams go stale when the attributes change, so detach them.
            // PDFium rebuilds the appearance from the annotation dictionary on the next render.
            FPDFAnnot_SetAP(annot, 0, null);

            if (subtype == FPDF_ANNOT_FREETEXT)
            {
                // FreeText: /DA carries the visible text colour; /C (if any) is only the box background.
                var da = ReadAnnotString(annot, "DA");
                if (string.IsNullOrWhiteSpace(da)) da = "/Helv 12 Tf 0 0 0 rg";
                if (newColor is not null)
                {
                    var color = newColor;
                    string rgb = string.Create(CultureInfo.InvariantCulture, $"{color.R / 255.0:0.###} {color.G / 255.0:0.###} {color.B / 255.0:0.###} rg");
                    if (Regex.IsMatch(da, @"(\d*\.?\d+\s+){2}\d*\.?\d+\s+rg\b"))
                        da = Regex.Replace(da, @"(\d*\.?\d+\s+){2}\d*\.?\d+\s+rg\b", rgb);
                    else da = da.Trim() + " " + rgb;
                }
                SetAnnotString(annot, "DA", da);
            }
            else
            {
                byte cr = 0, cg = 0, cb = 0;
                bool haveColor = entry.AnnotColors.TryGetValue(pageIndex, out var known) && annotIndex >= 0 && annotIndex < known.Count && known[annotIndex] is not null;
                if (haveColor && known is not null && known[annotIndex] is { } kc) { cr = kc.R; cg = kc.G; cb = kc.B; }
                if (!haveColor) TryReadAnnotColor(annot, out cr, out cg, out cb, out _);
                var color = newColor ?? new AnnotationColor(cr, cg, cb);
                if (newColor is not null)
                {
                    if (FPDFAnnot_SetColor(annot, FPDFANNOT_COLORTYPE_Color, color.R, color.G, color.B, 255) == 0)
                        throw new PdfException("The annotation colour could not be applied.");
                }
                remember = true;
                rememberedColor = color;
            }
            if (newContents is not null)
                SetAnnotString(annot, "Contents", string.IsNullOrEmpty(newContents) ? " " : newContents);

            FPDFAnnot_SetStringValue(annot, AsciiZ("M"), Utf16Z(DateTimeOffset.Now.ToString("yyyyMMddHHmmsszzz", CultureInfo.InvariantCulture)));
            entry.TouchedPages.Add(pageIndex);
        }
        finally { FPDFPage_CloseAnnot(annot); }

        if (remember && rememberedColor is not null) RememberAnnotColor(entry, pageIndex, annotIndex, rememberedColor);
        ForceAppearanceGeneration(entry, page);
        InvalidatePage(entry, pageIndex);
        return annotIndex;
    }
    public Task RemoveAnnotationAsync(long documentId, int pageIndex, int annotIndex, CancellationToken ct = default)
        => Enqueue(() =>
        {
            var entry = GetEntry(documentId);
            IntPtr page = GetPage(entry, pageIndex);
            int count = FPDFPage_GetAnnotCount(page);
            if (annotIndex < 0 || annotIndex >= count) throw new PdfException("The annotation no longer exists.");
            if (FPDFPage_RemoveAnnot(page, annotIndex) == 0) throw new PdfException("The annotation could not be removed.");
            ForgetAnnotColor(entry, pageIndex, annotIndex);
            entry.TouchedPages.Add(pageIndex);
            InvalidatePage(entry, pageIndex);
        }, ct);

    // ------------------------------------------------------------------ free text (typewriter)

    /// <summary>Creates a FreeText (typewriter) annotation inside a normalized display-space rectangle.</summary>
    public Task<int> AddFreeTextAsync(long documentId, int pageIndex, PdfRect rect, AnnotationColor color, double fontSize,
        string contents, string author, CancellationToken ct = default)
        => Enqueue(() => AddFreeTextCore(GetEntry(documentId), pageIndex, rect, color, fontSize, contents, author, "Typewriter", null, null), ct);

    /// <summary>Re-creates a FreeText annotation with its original subject and reference (used by undo/restore).</summary>
    public Task<int> AddFreeTextExAsync(long documentId, int pageIndex, PdfRect rect, AnnotationColor color, double fontSize,
        string contents, string author, string subject, string? refId, CancellationToken ct = default)
        => Enqueue(() => AddFreeTextCore(GetEntry(documentId), pageIndex, rect, color, fontSize, contents, author,
            string.IsNullOrWhiteSpace(subject) ? "Typewriter" : subject, refId, null), ct);

    private int AddFreeTextCore(DocEntry entry, int pageIndex, PdfRect rect, AnnotationColor color, double fontSize,
        string contents, string author, string subject, string? refId, AnnotationColor? background)
    {
        IntPtr page = GetPage(entry, pageIndex);
        var geom = GetGeom(page);
        var (l, b, r, t) = Inverse(geom, rect);
        if (r - l < 8 || t - b < 8) throw new PdfException("The text box is too small.");
        IntPtr annot = FPDFPage_CreateAnnot(page, FPDF_ANNOT_FREETEXT);
        if (annot == IntPtr.Zero) throw new PdfException("The text box could not be created.");
        try
        {
            var fs = ToFsRect(l, b, r, t);
            FPDFAnnot_SetRect(annot, ref fs);
            // PDFium paints the /DA colour for the text and its thin frame, and the /C colour (when
            // present) as the box background. Leaving /C unset keeps the typewriter box transparent.
            if (background is not null && FPDFAnnot_SetColor(annot, FPDFANNOT_COLORTYPE_Color, background.R, background.G, background.B, 255) == 0)
                throw new PdfException("The background colour could not be applied.");
            FPDFAnnot_SetFlags(annot, 4);
            var da = string.Create(CultureInfo.InvariantCulture,
                $"/Helv {fontSize:0.##} Tf {color.R / 255.0:0.###} {color.G / 255.0:0.###} {color.B / 255.0:0.###} rg");
            SetAnnotString(annot, "DA", da);
            SetAnnotString(annot, "Q", "0");
            SetAnnotString(annot, "Contents", string.IsNullOrEmpty(contents) ? " " : contents);
            SetAnnotString(annot, "T", author);
            SetAnnotString(annot, "Subj", subject);
            SetAnnotString(annot, "NM", refId ?? ("ft-" + Guid.NewGuid().ToString("N")[..12]));
            FPDFAnnot_SetStringValue(annot, AsciiZ("M"), Utf16Z(DateTimeOffset.Now.ToString("yyyyMMddHHmmsszzz", CultureInfo.InvariantCulture)));
        }
        finally { FPDFPage_CloseAnnot(annot); }

        int index = FPDFPage_GetAnnotCount(page) - 1;
        entry.TouchedPages.Add(pageIndex);
        ForceAppearanceGeneration(entry, page);
        InvalidatePage(entry, pageIndex);
        return index;
    }

    // ------------------------------------------------------------------ stamps

    /// <summary>Standard rubber stamp labels offered by the stamp palette.</summary>
    public static readonly IReadOnlyList<string> StampNames = new[]
    {
        "Approved", "Draft", "Final", "Confidential", "For Comment", "For Public Release", "Not For Public Release", "Void",
    };

    /// <summary>
    /// Places a red rubber stamp inside a normalized display-space rectangle. A stamp is stored as a pair of native
    /// annotations that share the subject "Stamp" and the same reference id: an ink frame and a FreeText label.
    /// Returns the index of the FreeText label annotation.
    /// </summary>
    public Task<int> AddStampAsync(long documentId, int pageIndex, PdfRect rect, string stampName, string author, CancellationToken ct = default)
        => Enqueue(() => AddStampCore(GetEntry(documentId), pageIndex, rect, stampName, author), ct);

    private int AddStampCore(DocEntry entry, int pageIndex, PdfRect rect, string stampName, string author)
    {
        var geom = GetGeom(GetPage(entry, pageIndex));
        string label = (string.IsNullOrWhiteSpace(stampName) ? "Approved" : stampName.Trim()).ToUpperInvariant();
        double w = Math.Clamp(rect.Width, 110, Math.Max(110, geom.DispW));
        double h = Math.Clamp(rect.Height, 40, Math.Max(40, geom.DispH));
        double x = Math.Clamp(rect.X, 0, Math.Max(0, geom.DispW - w));
        double y = Math.Clamp(rect.Y, 0, Math.Max(0, geom.DispH - h));
        w = Math.Min(w, geom.DispW);
        h = Math.Min(h, geom.DispH);
        var box = new PdfRect(x, y, w, h);
        var red = new AnnotationColor(200, 32, 42);
        string stampRef = "stamp-" + Guid.NewGuid().ToString("N")[..12];

        // Ink frame just inside the box.
        double inset = 2.5;
        if (box.Width > 36 && box.Height > 18)
        {
            var r = box.Inflate(-inset, -inset);
            var loop = new List<PdfPoint>
            {
                new(r.Left, r.Top), new(r.Right, r.Top), new(r.Right, r.Bottom), new(r.Left, r.Bottom), new(r.Left, r.Top),
            };
            AddInkCore(entry, pageIndex, red, 2.4f, new IReadOnlyList<PdfPoint>[] { loop }, author, "Stamp", stampRef);
        }

        // Inner outline comes from the label's own FreeText frame (1 pt); the text is sized to fill it.
        double pad = Math.Min(8, Math.Min(box.Width, box.Height) * 0.12);
        var labelBox = new PdfRect(box.X + pad, box.Y + pad, Math.Max(10, box.Width - 2 * pad), Math.Max(10, box.Height - 2 * pad));
        double fontSize = Math.Clamp(Math.Min(labelBox.Height * 0.62, labelBox.Width / Math.Max(1, label.Length * 0.66)), 7, 44);
        return AddFreeTextCore(entry, pageIndex, labelBox, red, fontSize, label, author, "Stamp", stampRef, null);
    }
    // ------------------------------------------------------------------ interactive form fields

    private static (double X, double Y) WidgetCenter(IntPtr page, IntPtr annot)
    {
        _ = page;
        FPDFAnnot_GetRect(annot, out FS_RECTF rc);
        double l = Math.Min(rc.Left, rc.Right), r = Math.Max(rc.Left, rc.Right);
        double b = Math.Min(rc.Bottom, rc.Top), t = Math.Max(rc.Bottom, rc.Top);
        return ((l + r) * 0.5, (b + t) * 0.5);
    }

    public Task<FormFieldInfo?> GetFormFieldAsync(long documentId, int pageIndex, int annotIndex, CancellationToken ct = default)
        => Enqueue(() =>
        {
            var entry = GetEntry(documentId);
            if (entry.FormHandle == IntPtr.Zero) return null;
            IntPtr page = GetPage(entry, pageIndex);
            IntPtr a = FPDFPage_GetAnnot(page, annotIndex);
            if (a == IntPtr.Zero) return null;
            try
            {
                IntPtr form = entry.FormHandle;
                int type = FPDFAnnot_GetFormFieldType(form, a);
                int flags = FPDFAnnot_GetFormFieldFlags(form, a);
                string name = ReadUtf16Buffer((buf, len) => FPDFAnnot_GetFormFieldName(form, a, buf, len)).Trim();
                string value = ReadUtf16Buffer((buf, len) => FPDFAnnot_GetFormFieldValue(form, a, buf, len));
                bool isChecked = FPDFAnnot_IsChecked(form, a) != 0;
                var options = new List<FormFieldOption>();
                int count = Math.Clamp(FPDFAnnot_GetOptionCount(form, a), 0, 500);
                for (int i = 0; i < count; i++)
                {
                    string label = ReadUtf16Buffer((buf, len) => FPDFAnnot_GetOptionLabel(form, a, i, buf, len));
                    bool sel = FPDFAnnot_IsOptionSelected(form, a, i) != 0;
                    options.Add(new FormFieldOption(i, label, sel));
                }
                return new FormFieldInfo(annotIndex, type, flags, name, value, isChecked, options);
            }
            finally { FPDFPage_CloseAnnot(a); }
        }, ct);

    /// <summary>Replaces the text of a text field (or an editable combo box) through PDFium's form-fill engine.</summary>
    public Task<bool> SetFormTextAsync(long documentId, int pageIndex, int annotIndex, string text, CancellationToken ct = default)
        => Enqueue(() =>
        {
            var entry = GetEntry(documentId);
            if (entry.FormHandle == IntPtr.Zero) return false;
            IntPtr form = entry.FormHandle, page = GetPage(entry, pageIndex);
            IntPtr a = FPDFPage_GetAnnot(page, annotIndex);
            if (a == IntPtr.Zero) return false;
            try
            {
                var (ux, uy) = WidgetCenter(page, a);
                FORM_OnFocus(form, page, 0, ux, uy);
                FORM_SelectAllText(form, page);
                FORM_ReplaceSelection(form, page, Utf16Z(text ?? string.Empty));
                FORM_ForceToKillFocus(form);
                entry.TouchedPages.Add(pageIndex);
                ForceAppearanceGeneration(entry, page);
                InvalidatePage(entry, pageIndex);
                return true;
            }
            finally { FPDFPage_CloseAnnot(a); }
        }, ct);

    /// <summary>Clicks a button-style widget (check box, radio button, push button) at its centre.</summary>
    public Task<bool> ClickFormFieldAsync(long documentId, int pageIndex, int annotIndex, CancellationToken ct = default)
        => Enqueue(() =>
        {
            var entry = GetEntry(documentId);
            if (entry.FormHandle == IntPtr.Zero) return false;
            IntPtr form = entry.FormHandle, page = GetPage(entry, pageIndex);
            IntPtr a = FPDFPage_GetAnnot(page, annotIndex);
            if (a == IntPtr.Zero) return false;
            try
            {
                var (ux, uy) = WidgetCenter(page, a);
                FORM_OnFocus(form, page, 0, ux, uy);
                FORM_OnLButtonDown(form, page, 0, ux, uy);
                FORM_OnLButtonUp(form, page, 0, ux, uy);
                FORM_ForceToKillFocus(form);
                entry.TouchedPages.Add(pageIndex);
                ForceAppearanceGeneration(entry, page);
                InvalidatePage(entry, pageIndex);
                return true;
            }
            finally { FPDFPage_CloseAnnot(a); }
        }, ct);

    /// <summary>Selects the option at <paramref name="optionIndex"/> in a combo box or list box.</summary>
    public Task<bool> SelectFormOptionAsync(long documentId, int pageIndex, int annotIndex, int optionIndex, CancellationToken ct = default)
        => Enqueue(() =>
        {
            var entry = GetEntry(documentId);
            if (entry.FormHandle == IntPtr.Zero) return false;
            IntPtr form = entry.FormHandle, page = GetPage(entry, pageIndex);
            IntPtr a = FPDFPage_GetAnnot(page, annotIndex);
            if (a == IntPtr.Zero) return false;
            try
            {
                FORM_SetFocusedAnnot(form, a);
                bool ok = FORM_SetIndexSelected(form, page, optionIndex, 1) != 0;
                FORM_ForceToKillFocus(form);
                entry.TouchedPages.Add(pageIndex);
                ForceAppearanceGeneration(entry, page);
                InvalidatePage(entry, pageIndex);
                return ok;
            }
            finally { FPDFPage_CloseAnnot(a); }
        }, ct);

    // ------------------------------------------------------------------ page operations

    private static void CloseCachedPages(DocEntry entry)
    {
        foreach (var (_, slot) in entry.Pages)
        {
            try
            {
                if (entry.FormHandle != IntPtr.Zero) FORM_OnBeforeClosePage(slot.Page, entry.FormHandle);
                FPDF_ClosePage(slot.Page);
            }
            catch { }
        }
        entry.Pages.Clear();
        entry.PageLru.Clear();
    }

    /// <summary>
    /// Drops the cached page handle so the next access reloads it from the document. Needed after annotation
    /// edits because a cached PDFium page keeps rendering the annotation appearances it parsed earlier.
    /// </summary>
    private static void InvalidatePage(DocEntry entry, int pageIndex)
    {
        if (!entry.Pages.Remove(pageIndex, out var slot)) return;
        entry.PageLru.Remove(slot.Node);
        try
        {
            if (entry.FormHandle != IntPtr.Zero) FORM_OnBeforeClosePage(slot.Page, entry.FormHandle);
            FPDF_ClosePage(slot.Page);
        }
        catch { }
    }

    private static void RefreshPageMetrics(DocEntry entry)
    {
        entry.PageCount = FPDF_GetPageCount(entry.Doc);
        entry.DispW = new double[entry.PageCount];
        entry.DispH = new double[entry.PageCount];
        for (int i = 0; i < entry.PageCount; i++)
        {
            if (FPDF_GetPageSizeByIndexF(entry.Doc, i, out FS_SIZEF size) != 0 && size.Width > 0 && size.Height > 0)
            {
                entry.DispW[i] = size.Width;
                entry.DispH[i] = size.Height;
            }
            else
            {
                IntPtr p = FPDF_LoadPage(entry.Doc, i);
                if (p != IntPtr.Zero)
                {
                    if (entry.FormHandle != IntPtr.Zero) FORM_OnAfterLoadPage(p, entry.FormHandle);
                    entry.DispW[i] = FPDF_GetPageWidthF(p);
                    entry.DispH[i] = FPDF_GetPageHeightF(p);
                    if (entry.FormHandle != IntPtr.Zero) FORM_OnBeforeClosePage(p, entry.FormHandle);
                    FPDF_ClosePage(p);
                }
                else { entry.DispW[i] = 595; entry.DispH[i] = 842; }
            }
        }
        entry.AnnotColors.Clear();
        entry.TouchedPages.Clear();
    }

    /// <summary>Rotates a page's own /Rotate entry (persisted in the file), by 90-degree steps.</summary>
    public Task RotatePageAsync(long documentId, int pageIndex, int delta, CancellationToken ct = default)
        => Enqueue(() =>
        {
            var entry = GetEntry(documentId);
            IntPtr page = GetPage(entry, pageIndex);
            int current = FPDFPage_GetRotation(page);
            if (current < 0 || current > 3) current = 0;
            int next = (((current + delta) % 4) + 4) % 4;
            FPDFPage_SetRotation(page, next);
            CloseCachedPages(entry);
            RefreshPageMetrics(entry);
        }, ct);

    /// <summary>Moves the page at <paramref name="fromIndex"/> so that it ends up at <paramref name="toIndex"/>.</summary>
    public Task MovePageAsync(long documentId, int fromIndex, int toIndex, CancellationToken ct = default)
        => Enqueue(() =>
        {
            var entry = GetEntry(documentId);
            if (fromIndex == toIndex) return;
            if (fromIndex < 0 || fromIndex >= entry.PageCount || toIndex < 0 || toIndex >= entry.PageCount)
                throw new PdfException("That page does not exist.");
            CloseCachedPages(entry);
            if (FPDF_MovePages(entry.Doc, new[] { fromIndex }, 1, toIndex) == 0)
            {
                RefreshPageMetrics(entry);
                throw new PdfException("The page could not be moved.");
            }
            RefreshPageMetrics(entry);
        }, ct);

    public Task DeletePageAsync(long documentId, int pageIndex, CancellationToken ct = default)
        => Enqueue(() =>
        {
            var entry = GetEntry(documentId);
            if (entry.PageCount <= 1) throw new PdfException("A document must keep at least one page.");
            if (pageIndex < 0 || pageIndex >= entry.PageCount) throw new PdfException("That page does not exist.");
            CloseCachedPages(entry);
            FPDFPage_Delete(entry.Doc, pageIndex);
            RefreshPageMetrics(entry);
        }, ct);

    /// <summary>Inserts an empty page after <paramref name="afterIndex"/> (use -1 to insert at the front).</summary>
    public Task InsertBlankPageAsync(long documentId, int afterIndex, CancellationToken ct = default)
        => Enqueue(() =>
        {
            var entry = GetEntry(documentId);
            int at = Math.Clamp(afterIndex + 1, 0, entry.PageCount);
            double w = 595, h = 842;
            if (entry.PageCount > 0)
            {
                int reference = Math.Clamp(afterIndex, 0, entry.PageCount - 1);
                w = entry.DispW[reference];
                h = entry.DispH[reference];
            }
            CloseCachedPages(entry);
            IntPtr page = FPDFPage_New(entry.Doc, at, w, h);
            if (page == IntPtr.Zero)
            {
                RefreshPageMetrics(entry);
                throw new PdfException("The page could not be inserted.");
            }
            RefreshPageMetrics(entry);
        }, ct);

    /// <summary>Writes a new PDF containing the given pages (in the given order) and their annotations.</summary>
    public Task ExtractPagesAsync(long documentId, IReadOnlyList<int> pageIndices, string targetPath, CancellationToken ct = default)
        => Enqueue(() =>
        {
            var entry = GetEntry(documentId);
            if (pageIndices.Count == 0) throw new PdfException("Choose at least one page to extract.");
            var indices = new List<int>();
            foreach (int i in pageIndices)
                if (i >= 0 && i < entry.PageCount && !indices.Contains(i)) indices.Add(i);
            if (indices.Count == 0) throw new PdfException("Choose at least one page to extract.");

            string target = Path.GetFullPath(targetPath);
            string? dir = Path.GetDirectoryName(target);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) throw new PdfException("The destination folder does not exist.");
            if (Directory.Exists(target)) throw new PdfException("The destination is a folder, not a file.");
            if (string.Equals(target, entry.Path, StringComparison.OrdinalIgnoreCase))
                throw new PdfException("Choose a different file name for the extracted pages.");
            string temp = Path.Combine(dir, "." + Path.GetFileName(target) + "." + Guid.NewGuid().ToString("N")[..8] + ".folio.tmp");
            IntPtr dest = IntPtr.Zero;
            try
            {
                dest = FPDF_CreateNewDocument();
                if (dest == IntPtr.Zero) throw new PdfException("The new document could not be created.");
                if (FPDF_ImportPagesByIndex(dest, entry.Doc, indices.ToArray(), (uint)indices.Count, 0) == 0)
                    throw new PdfException("The pages could not be extracted.");
                using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
                {
                    _saveStream = fs;
                    unsafe
                    {
                        var fw = new FPDF_FILEWRITE
                        {
                            Version = 1,
                            WriteBlock = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint, int>)&WriteBlockCallback,
                        };
                        int ok = FPDF_SaveAsCopy(dest, (IntPtr)(&fw), FPDF_NO_INCREMENTAL);
                        fs.Flush(true);
                        if (ok == 0) throw new PdfException("The extracted pages could not be written.");
                    }
                }
                IntPtr check = LoadRaw(temp, null);
                if (check == IntPtr.Zero) throw new PdfException("The extracted file failed validation.");
                try
                {
                    if (FPDF_GetPageCount(check) != indices.Count)
                        throw new PdfException("The extracted file failed validation (page count mismatch).");
                }
                finally { FPDF_CloseDocument(check); }
                File.Move(temp, target, overwrite: true);
            }
            catch
            {
                _saveStream = null;
                TryDelete(temp);
                throw;
            }
            finally
            {
                _saveStream = null;
                if (dest != IntPtr.Zero) { try { FPDF_CloseDocument(dest); } catch { } }
            }
        }, ct);

    /// <summary>
    /// Imports pages from another PDF file into the open document, starting at <paramref name="insertAt"/>
    /// (0 inserts before the first page; the current page count appends at the end).
    /// </summary>
    public Task InsertPagesFromFileAsync(long documentId, int insertAt, string sourcePath, string? password = null,
        IReadOnlyList<int>? pageIndices = null, CancellationToken ct = default)
        => Enqueue(() =>
        {
            var entry = GetEntry(documentId);
            if (entry.Path is not null && IsSamePath(sourcePath, entry.Path))
                throw new PdfException("Choose a different PDF file to insert pages from.");
            InsertCore(entry, insertAt, sourcePath, password, pageIndices);
        }, ct);

    private static bool IsSamePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    /// <summary>Copies every page of another PDF into the end of the open document.</summary>
    public Task AppendDocumentAsync(long documentId, string sourcePath, string? password = null, CancellationToken ct = default)
        => Enqueue(() =>
        {
            var entry = GetEntry(documentId);
            if (entry.Path is not null && IsSamePath(sourcePath, entry.Path))
                throw new PdfException("Choose a different PDF file to merge.");
            InsertCore(entry, entry.PageCount, sourcePath, password, null);
        }, ct);

    private void InsertCore(DocEntry entry, int insertAt, string sourcePath, string? password, IReadOnlyList<int>? pageIndices)
    {
        string full = Path.GetFullPath(sourcePath);
        if (!File.Exists(full)) throw new PdfException("The source PDF could not be found: " + full);

        IntPtr src = FPDF_LoadDocument(Utf8Z(full), password is null ? null : Utf8Z(password));
        if (src == IntPtr.Zero)
        {
            uint err = FPDF_GetLastError();
            if (err == FPDF_ERR_PASSWORD) throw new PdfPasswordException(password is not null);
            throw new PdfException("The source PDF could not be opened. It may be damaged or protected.", err);
        }
        try
        {
            int srcCount = FPDF_GetPageCount(src);
            if (srcCount <= 0) throw new PdfException("The source PDF has no pages.");
            int[] indices;
            if (pageIndices is null)
            {
                indices = new int[srcCount];
                for (int i = 0; i < srcCount; i++) indices[i] = i;
            }
            else
            {
                if (pageIndices.Count == 0) throw new PdfException("Choose at least one page to insert.");
                indices = pageIndices.ToArray();
                foreach (int i in indices)
                    if (i < 0 || i >= srcCount) throw new PdfException($"The source PDF only has {srcCount} pages.");
            }
            int at = Math.Clamp(insertAt, 0, entry.PageCount);
            CloseCachedPages(entry);
            int ok = FPDF_ImportPagesByIndex(entry.Doc, src, indices, (uint)indices.Length, at);
            RefreshPageMetrics(entry);
            if (ok == 0) throw new PdfException("The pages could not be imported from that PDF.");
        }
        finally
        {
            try { FPDF_CloseDocument(src); } catch { }
        }
    }

    // ------------------------------------------------------------------ attachments

    private static string ReadWideAttachment(Func<byte[]?, uint, uint> call)
        => ReadUtf16Buffer(call);

    /// <summary>Lists the embedded files stored in the document.</summary>
    public Task<IReadOnlyList<AttachmentInfo>> GetAttachmentsAsync(long documentId, CancellationToken ct = default)
        => Enqueue(() =>
        {
            var entry = GetEntry(documentId);
            int count = FPDFDoc_GetAttachmentCount(entry.Doc);
            var list = new List<AttachmentInfo>(Math.Max(0, count));
            for (int i = 0; i < count; i++)
            {
                IntPtr att = FPDFDoc_GetAttachment(entry.Doc, i);
                if (att == IntPtr.Zero) continue;
                string name = ReadWideAttachment((buf, len) => FPDFAttachment_GetName(att, buf, len));
                string desc = ReadWideAttachment((buf, len) => FPDFAttachment_GetDescription(att, buf, len));
                string mime = ReadWideAttachment((buf, len) => FPDFAttachment_GetSubtype(att, buf, len));
                long size = 0;
                if (FPDFAttachment_GetFile(att, IntPtr.Zero, 0, out uint need) != 0) size = need;
                list.Add(new AttachmentInfo(i, string.IsNullOrWhiteSpace(name) ? $"Attachment {i + 1}" : name, size, desc, mime));
            }
            return (IReadOnlyList<AttachmentInfo>)list;
        }, ct);

    /// <summary>Extracts one embedded file to <paramref name="targetPath"/>.</summary>
    public Task ExtractAttachmentAsync(long documentId, int index, string targetPath, CancellationToken ct = default)
        => Enqueue(() =>
        {
            var entry = GetEntry(documentId);
            int count = FPDFDoc_GetAttachmentCount(entry.Doc);
            if (index < 0 || index >= count) throw new PdfException("That attachment no longer exists.");
            IntPtr att = FPDFDoc_GetAttachment(entry.Doc, index);
            if (att == IntPtr.Zero) throw new PdfException("That attachment could not be read.");
            string name = ReadWideAttachment((buf, len) => FPDFAttachment_GetName(att, buf, len));
            if (FPDFAttachment_GetFile(att, IntPtr.Zero, 0, out uint need) == 0 || need == 0 || need > int.MaxValue)
                throw new PdfException("This attachment has no readable file data.");
            var data = new byte[need];
            IntPtr buffer = Marshal.AllocHGlobal((int)need);
            try
            {
                if (FPDFAttachment_GetFile(att, buffer, need, out uint got) == 0 || got == 0)
                    throw new PdfException("The attachment data could not be extracted.");
                Marshal.Copy(buffer, data, 0, (int)Math.Min(got, need));
            }
            finally { Marshal.FreeHGlobal(buffer); }
            string target = Path.GetFullPath(targetPath);
            string? dir = Path.GetDirectoryName(target);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) throw new PdfException("The destination folder does not exist.");
            try { File.WriteAllBytes(target, data); }
            catch (Exception ex) { throw new PdfException("The attachment could not be saved: " + ex.Message, inner: ex); }
        }, ct);

    /// <summary>Embeds a file from disk as an attachment named <paramref name="fileName"/>.</summary>
    public Task AddAttachmentAsync(long documentId, string fileName, string sourcePath, string? description = null, CancellationToken ct = default)
        => Enqueue(() =>
        {
            var entry = GetEntry(documentId);
            string name = Path.GetFileName(string.IsNullOrWhiteSpace(fileName) ? sourcePath : fileName);
            if (string.IsNullOrWhiteSpace(name)) throw new PdfException("Enter a name for the attachment.");
            if (!File.Exists(sourcePath)) throw new PdfException("The file to attach could not be found.");
            byte[] data;
            try { data = File.ReadAllBytes(sourcePath); }
            catch (Exception ex) { throw new PdfException("The file could not be read: " + ex.Message, inner: ex); }
            if (data.LongLength > int.MaxValue) throw new PdfException("This file is too large to embed in a PDF.");
            IntPtr existing = IntPtr.Zero;
            int count = FPDFDoc_GetAttachmentCount(entry.Doc);
            for (int i = 0; i < count; i++)
            {
                IntPtr a = FPDFDoc_GetAttachment(entry.Doc, i);
                if (a == IntPtr.Zero) continue;
                string n = ReadWideAttachment((buf, len) => FPDFAttachment_GetName(a, buf, len));
                if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) { existing = a; break; }
            }
            IntPtr att = existing != IntPtr.Zero ? existing : FPDFDoc_AddAttachment(entry.Doc, Utf16Z(name));
            if (att == IntPtr.Zero) throw new PdfException("The attachment could not be added. A file with that name may already exist.");
            if (FPDFAttachment_SetFile(att, entry.Doc, data, (uint)data.Length) == 0)
                throw new PdfException("The attachment data could not be embedded.");
            if (!string.IsNullOrWhiteSpace(description))
            {
                try { FPDFAttachment_SetDescription(att, Utf16Z(description)); } catch { }
            }
        }, ct);

    /// <summary>Removes an embedded file from the document.</summary>
    public Task RemoveAttachmentAsync(long documentId, int index, CancellationToken ct = default)
        => Enqueue(() =>
        {
            var entry = GetEntry(documentId);
            if (index < 0 || index >= FPDFDoc_GetAttachmentCount(entry.Doc)) throw new PdfException("That attachment no longer exists.");
            if (FPDFDoc_DeleteAttachment(entry.Doc, index) == 0) throw new PdfException("The attachment could not be removed.");
        }, ct);

    public Task<IReadOnlyList<PageInfo>> GetPageInfosAsync(long documentId, CancellationToken ct = default)
        => Enqueue(() =>
        {
            var entry = GetEntry(documentId);
            var list = new List<PageInfo>(entry.PageCount);
            for (int i = 0; i < entry.PageCount; i++)
            {
                string label = ReadUtf16Buffer((buf, len) => FPDF_GetPageLabel(entry.Doc, i, buf, len)).Trim();
                if (string.IsNullOrWhiteSpace(label)) label = (i + 1).ToString(CultureInfo.InvariantCulture);
                list.Add(new PageInfo(i, entry.DispW[i], entry.DispH[i], label));
            }
            return (IReadOnlyList<PageInfo>)list;
        }, ct);

    // ------------------------------------------------------------------ saving

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    private static unsafe int WriteBlockCallback(IntPtr pThis, IntPtr data, uint size)
    {
        try
        {
            var stream = _saveStream;
            if (stream is null || data == IntPtr.Zero) return 0;
            stream.Write(new ReadOnlySpan<byte>((void*)data, checked((int)size)));
            return 1;
        }
        catch { return 0; }
    }

    public Task SaveAsync(long documentId, string targetPath, CancellationToken ct = default)
        => SaveAsync(documentId, targetPath, null, null, false, false, ct);

    /// <summary>
    /// Saves the document and, when <paramref name="transform"/> is supplied, lets the caller post-process the
    /// serialized file (input path → output path) before it is validated, swapped in and reopened. The input file
    /// may be modified in place when the callback returns the same path. Set <paramref name="clearPassword"/> when
    /// the transform removes encryption; otherwise <paramref name="reopenPassword"/> (or the current password)
    /// is used to reopen the saved file. Set <paramref name="allowPageCountChange"/> only for page-organizer
    /// transforms that legitimately add, remove or duplicate pages.
    /// </summary>
    public Task SaveAsync(long documentId, string targetPath, Func<string, string>? transform, string? reopenPassword = null, bool clearPassword = false, bool allowPageCountChange = false, CancellationToken ct = default)
        => Enqueue(() => SaveCore(GetEntry(documentId), targetPath, transform, reopenPassword, clearPassword, allowPageCountChange), ct);

    private unsafe void SaveCore(DocEntry entry, string targetPath, Func<string, string>? transform = null, string? reopenPassword = null, bool clearPassword = false, bool allowPageCountChange = false)
    {
        string target = Path.GetFullPath(targetPath);
        string? dir = Path.GetDirectoryName(target);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            throw new PdfException("The destination folder does not exist.");
        if (Directory.Exists(target))
            throw new PdfException("The destination is a folder, not a file.");
        bool samePath = string.Equals(target, entry.Path, StringComparison.OrdinalIgnoreCase);
        string temp = Path.Combine(dir, "." + Path.GetFileName(target) + "." + Guid.NewGuid().ToString("N")[..8] + ".folio.tmp");
        string source = temp;
        string? transformed = null;

        try
        {
            // 1. Serialize the in-memory document to a temp file on the same volume.
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            {
                _saveStream = fs;
                var fw = new FPDF_FILEWRITE
                {
                    Version = 1,
                    WriteBlock = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint, int>)&WriteBlockCallback,
                };
                int ok = FPDF_SaveAsCopy(entry.Doc, (IntPtr)(&fw), FPDF_NO_INCREMENTAL);
                fs.Flush(true);
                if (ok == 0) throw new PdfException("The document could not be written.");
            }

            // 1b. Optional caller post-processing (encryption, signatures, OCR, redaction, PDF/A, form data, ...).
            if (transform is not null)
            {
                transformed = transform(temp);
                if (!string.IsNullOrWhiteSpace(transformed))
                {
                    transformed = Path.GetFullPath(transformed);
                    if (!File.Exists(transformed)) throw new PdfException("The saved copy transformation did not produce a file.");
                    source = transformed;
                }
                else transformed = null;
            }
        }
        catch
        {
            _saveStream = null;
            TryDelete(temp);
            if (transformed is not null) TryDelete(transformed);
            throw;
        }
        finally { _saveStream = null; }

        string? backup = null;
        bool closed = false;
        string? validationPassword = clearPassword ? null : reopenPassword ?? entry.Password;
        try
        {
            // 2. Validate by opening the temp file in a fresh PDFium document.
            IntPtr check = LoadRaw(source, validationPassword);
            if (check == IntPtr.Zero)
                throw new PdfException("The saved copy failed validation and was discarded.");
            try
            {
                int pageCount = FPDF_GetPageCount(check);
                if (allowPageCountChange ? pageCount <= 0 : pageCount != entry.PageCount)
                    throw new PdfException(allowPageCountChange
                        ? "The saved copy failed validation (no pages)."
                        : "The saved copy failed validation (page count mismatch).");
            }
            finally { FPDF_CloseDocument(check); }

            // 3. Keep a backup of the original when overwriting in place.
            if (samePath && File.Exists(target))
            {
                backup = target + ".folio-backup";
                try { File.Copy(target, backup, overwrite: true); }
                catch { backup = null; }
            }

            // 4. Release the file handle, then atomically swap the files.
            CloseDocEntry(entry);
            closed = true;
            try
            {
                PdfWriter.MoveIntoPlace(source, target);
            }
            catch (Exception ex)
            {
                // Put the original document back in service.
                try
                {
                    if (backup is not null && !File.Exists(target)) File.Copy(backup, target, overwrite: true);
                    ReopenEntry(entry, entry.Path);
                }
                catch { }
                throw new PdfException("The document could not be saved: " + ex.Message, inner: ex);
            }

            // 5. Reopen the saved file under the same document id.
            try
            {
                if (clearPassword) entry.Password = null;
                else if (reopenPassword is not null) entry.Password = reopenPassword;
                ReopenEntry(entry, target);
                entry.Path = target;
                entry.TouchedPages.Clear();
            }
            catch (Exception ex)
            {
                throw new PdfException("The file was saved but could not be reopened: " + ex.Message, inner: ex);
            }
        }
        finally
        {
            if (!closed)
            {
                // Saving failed before the document was released; nothing to do.
            }
            TryDelete(temp);
            if (transformed is not null && !string.Equals(transformed, temp, StringComparison.OrdinalIgnoreCase)) TryDelete(transformed);
        }
    }

    private static void ReopenEntry(DocEntry entry, string path)
    {
        entry.Doc = LoadOrThrow(path, entry.Password);
        InitForms(entry);
        RefreshPageMetrics(entry);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
