using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PdfReader.App.Models;
using PdfReader.App.Services;
using PdfReader.Core.Pdf;

namespace PdfReader.App.Printing;

/// <summary>
/// Paginates a document for WPF printing. Supports one page per sheet, N-up grids and folded
/// booklets, page ranges, fit / actual / shrink / custom scaling, optional auto-rotation for
/// multi-page layouts, and printing with or without annotations. Pages are rasterised through
/// PDFium at 200 DPI, so the printed output matches the canvas.
/// </summary>
public sealed class FolioPrintPaginator : DocumentPaginator
{
    private const double RenderDpi = 200.0;
    private const double OneUpMargin = 24;   // DIP (1/96 inch) breathing room inside the printable area
    private const double GridMargin = 18;
    private const double BookletMargin = 14;
    private const double CellGap = 10;

    private readonly DocumentSession _session;
    private readonly PrintOptions _options;
    private readonly PdfEngine _engine = PdfEngine.Instance;

    private readonly List<List<Cell>> _sheets = new();
    private readonly Dictionary<int, BitmapSource> _bitmaps = new();
    private readonly List<int> _bitmapOrder = new();
    private readonly Dictionary<int, DocumentPage> _pages = new();
    private readonly LinkedList<int> _pageLru = new();

    private Size _pageSize;
    private bool _sheetsDirty = true;

    private readonly record struct Cell(int Page, Rect Bounds);

    public FolioPrintPaginator(DocumentSession session, Size pageSize, PrintOptions options)
    {
        _session = session;
        _options = options.Clone();
        _pageSize = pageSize;
    }

    public override bool IsPageCountValid => true;

    public override int PageCount
    {
        get { EnsureSheets(); return _sheets.Count; }
    }

    public override Size PageSize
    {
        get => _pageSize;
        set
        {
            if (_pageSize == value) return;
            _pageSize = value;
            _pages.Clear();
            _pageLru.Clear();
            _sheetsDirty = true;
        }
    }

    public override IDocumentPaginatorSource? Source => null;

    public override void ComputePageCount() { }

    // ------------------------------------------------------------------ sheet construction

    private List<int> SelectedPages()
    {
        int count = _session.PageCount;
        if (count <= 0) return new List<int>();
        int first = Math.Clamp(_options.FirstPage, 0, count - 1);
        int last = _options.LastPage < 0 ? count - 1 : Math.Clamp(_options.LastPage, first, count - 1);
        var pages = new List<int>(last - first + 1);
        for (int p = first; p <= last; p++) pages.Add(p);
        return pages;
    }

    private void EnsureSheets()
    {
        if (!_sheetsDirty) return;
        _sheetsDirty = false;
        _sheets.Clear();
        _pages.Clear();
        _pageLru.Clear();

        double w = Math.Max(72, _pageSize.Width), h = Math.Max(72, _pageSize.Height);
        var selected = SelectedPages();
        if (selected.Count == 0) return;

        if (_options.Layout == PrintLayoutMode.Booklet)
        {
            var sides = PrintImposition.BookletSides(selected);
            double m = BookletMargin;
            double cw = (w - m * 2 - CellGap) / 2, ch = h - m * 2;
            if (cw < 20 || ch < 20) { m = 0; cw = Math.Max(10, (w - CellGap) / 2); ch = Math.Max(10, h); }
            foreach (var side in sides)
            {
                var cells = new List<Cell>(2)
                {
                    new(side[0], new Rect(m, m, cw, ch)),
                    new(side[1], new Rect(m + cw + CellGap, m, cw, ch)),
                };
                _sheets.Add(cells);
            }
            return;
        }

        if (_options.Layout == PrintLayoutMode.NUp)
        {
            int perSheet = Math.Clamp(_options.NUp, 2, 16);
            var (cols, rows) = PrintImposition.NUpGrid(perSheet);
            perSheet = cols * rows;
            double m = GridMargin, gap = CellGap;
            double cw = (w - m * 2 - (cols - 1) * gap) / cols;
            double ch = (h - m * 2 - (rows - 1) * gap) / rows;
            if (cw < 24 || ch < 24) { m = 4; gap = 4; cw = Math.Max(10, (w - m * 2 - (cols - 1) * gap) / cols); ch = Math.Max(10, (h - m * 2 - (rows - 1) * gap) / rows); }
            for (int start = 0; start < selected.Count; start += perSheet)
            {
                var cells = new List<Cell>(perSheet);
                for (int i = 0; i < perSheet; i++)
                {
                    int col = i % cols, row = i / cols;
                    int page = start + i < selected.Count ? selected[start + i] : -1;
                    cells.Add(new Cell(page, new Rect(m + col * (cw + gap), m + row * (ch + gap), cw, ch)));
                }
                _sheets.Add(cells);
            }
            return;
        }

        // One page per sheet.
        double om = OneUpMargin;
        double ow = Math.Max(40, w - om * 2), oh = Math.Max(40, h - om * 2);
        foreach (int p in selected) _sheets.Add(new List<Cell>(1) { new(p, new Rect(om, om, ow, oh)) });
    }

    // ------------------------------------------------------------------ page rendering

    public override DocumentPage GetPage(int pageNumber)
    {
        EnsureSheets();
        if (pageNumber < 0 || pageNumber >= _sheets.Count) return DocumentPage.Missing;
        if (_pages.TryGetValue(pageNumber, out var cached)) return cached;

        var size = _pageSize;
        var canvas = new Canvas
        {
            Width = size.Width,
            Height = size.Height,
            Background = Brushes.White,
            ClipToBounds = true,
        };
        try
        {
            foreach (var cell in _sheets[pageNumber])
            {
                if (cell.Page >= 0) AddCell(canvas, cell);
            }
        }
        catch (Exception ex)
        {
            var tb = new TextBlock
            {
                Text = $"This sheet could not be prepared for printing.\n{ex.Message}",
                TextWrapping = TextWrapping.Wrap,
                Foreground = Brushes.DimGray,
                FontSize = 14,
                Width = Math.Max(40, size.Width - 96),
            };
            Canvas.SetLeft(tb, 48);
            Canvas.SetTop(tb, 48);
            canvas.Children.Add(tb);
        }

        canvas.Measure(size);
        canvas.Arrange(new Rect(size));
        canvas.UpdateLayout();

        var docPage = new DocumentPage(canvas, size, new Rect(size), new Rect(size));
        _pages[pageNumber] = docPage;
        _pageLru.AddLast(pageNumber);
        while (_pageLru.Count > 3)
        {
            int old = _pageLru.First!.Value;
            _pageLru.RemoveFirst();
            _pages.Remove(old);
        }
        return docPage;
    }

    private void AddCell(Canvas canvas, Cell cell)
    {
        var info = _session.Info.Pages[cell.Page];
        double naturalW = Math.Max(1, info.Width * 96.0 / 72.0);
        double naturalH = Math.Max(1, info.Height * 96.0 / 72.0);
        var bitmap = GetBitmap(cell.Page, info.Width, info.Height);
        var bounds = cell.Bounds;

        bool canRotate = _options.AutoRotate && _options.Layout != PrintLayoutMode.OnePerPage;
        bool rotate = canRotate && (
            (bounds.Width > bounds.Height * 1.03 && info.Width < info.Height * 0.97) ||
            (bounds.Height > bounds.Width * 1.03 && info.Width > info.Height * 0.97));

        double availW = rotate ? bounds.Height : bounds.Width;
        double availH = rotate ? bounds.Width : bounds.Height;
        double fit = Math.Min(availW / naturalW, availH / naturalH);
        double scale = _options.Scale switch
        {
            PrintScaleMode.Actual => 1.0,
            PrintScaleMode.ShrinkOversized => Math.Min(1.0, fit),
            PrintScaleMode.Custom => Math.Clamp(_options.CustomPercent, 10, 400) / 100.0,
            _ => fit,
        };
        double drawW = Math.Max(0.5, naturalW * scale);
        double drawH = Math.Max(0.5, naturalH * scale);

        var img = new Image
        {
            Source = bitmap,
            Width = drawW,
            Height = drawH,
            Stretch = Stretch.Fill,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = true,
        };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        if (rotate) img.LayoutTransform = new RotateTransform(90);

        var holder = new Grid
        {
            Width = bounds.Width,
            Height = bounds.Height,
            ClipToBounds = true,
            Background = Brushes.White,
        };
        holder.Children.Add(img);
        Canvas.SetLeft(holder, bounds.X);
        Canvas.SetTop(holder, bounds.Y);
        canvas.Children.Add(holder);
    }

    private BitmapSource GetBitmap(int pageIndex, double widthPt, double heightPt)
    {
        if (_bitmaps.TryGetValue(pageIndex, out var existing))
        {
            _bitmapOrder.Remove(pageIndex);
            _bitmapOrder.Add(pageIndex);
            return existing;
        }

        int pw = Math.Max(1, (int)Math.Ceiling(widthPt * RenderDpi / 72.0));
        int ph = Math.Max(1, (int)Math.Ceiling(heightPt * RenderDpi / 72.0));
        byte[] pixels = _engine.RenderPageAsync(_session.DocumentId, pageIndex, RenderDpi / 72.0,
            annotations: _options.PrintAnnotations, forPrint: true).GetAwaiter().GetResult();
        var bmp = BitmapSource.Create(pw, ph, RenderDpi, RenderDpi, PixelFormats.Bgr32, null, pixels, pw * 4);
        bmp.Freeze();
        _bitmaps[pageIndex] = bmp;
        _bitmapOrder.Add(pageIndex);
        // Keep a small pool of rendered pages: enough for the current and neighbouring sheets
        // even when every sheet repeats a booklet page.
        while (_bitmapOrder.Count > 16)
        {
            int old = _bitmapOrder[0];
            _bitmapOrder.RemoveAt(0);
            _bitmaps.Remove(old);
        }
        return bmp;
    }
}
