using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PdfReader.App.Services;
using PdfReader.Core.Pdf;

namespace PdfReader.App.Printing;

/// <summary>Paginates a document for WPF printing, rendering pages through PDFium at print resolution.</summary>
public sealed class FolioPrintPaginator : DocumentPaginator
{
    private const double PrintScale = 200.0 / 72.0; // 200 DPI
    private const double PageMargin = 24;          // 0.25 inch breathing room inside the printable area

    private readonly DocumentSession _session;
    private readonly Dictionary<int, DocumentPage> _cache = new();
    private readonly LinkedList<int> _lru = new();
    private readonly PdfEngine _engine = PdfEngine.Instance;
    private readonly int _firstPage;
    private readonly int _lastPage;
    private Size _pageSize;

    public FolioPrintPaginator(DocumentSession session, Size pageSize, int firstPage = 0, int lastPage = -1)
    {
        _session = session;
        _pageSize = pageSize;
        _firstPage = Math.Clamp(firstPage, 0, Math.Max(0, session.PageCount - 1));
        _lastPage = lastPage < 0 ? session.PageCount - 1 : Math.Clamp(lastPage, _firstPage, Math.Max(0, session.PageCount - 1));
    }

    public override bool IsPageCountValid => true;
    public override int PageCount => Math.Max(0, _lastPage - _firstPage + 1);
    public override Size PageSize { get => _pageSize; set => _pageSize = value; }
    public override IDocumentPaginatorSource? Source => null;

    public override DocumentPage GetPage(int pageNumber)
    {
        int actualPage = _firstPage + pageNumber;
        if (pageNumber < 0 || pageNumber >= PageCount || actualPage >= _session.PageCount) return DocumentPage.Missing;
        if (_cache.TryGetValue(actualPage, out var cached)) return cached;

        var page = _session.Info.Pages[actualPage];
        var size = _pageSize;
        Visual visual;
        try
        {
            int pw = Math.Max(1, (int)Math.Ceiling(page.Width * PrintScale));
            int ph = Math.Max(1, (int)Math.Ceiling(page.Height * PrintScale));
            byte[] pixels = _engine.RenderPageAsync(_session.DocumentId, actualPage, PrintScale, annotations: true, forPrint: true)
                .GetAwaiter().GetResult();
            var bmp = BitmapSource.Create(pw, ph, 200, 200, PixelFormats.Bgr32, null, pixels, pw * 4);
            bmp.Freeze();
            var host = new Grid
            {
                Width = size.Width,
                Height = size.Height,
                Background = Brushes.White,
                ClipToBounds = true,
            };
            host.Children.Add(new Image
            {
                Source = bmp,
                Stretch = Stretch.Uniform,
                Margin = new Thickness(PageMargin),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
            host.Measure(size);
            host.Arrange(new Rect(size));
            host.UpdateLayout();
            visual = host;
        }
        catch (Exception ex)
        {
            var tb = new TextBlock
            {
                Text = $"Page {actualPage + 1} could not be prepared for printing.\n{ex.Message}",
                TextWrapping = TextWrapping.Wrap,
                Foreground = Brushes.DimGray,
                FontSize = 14,
                Margin = new Thickness(48),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var host = new Grid { Width = size.Width, Height = size.Height, Background = Brushes.White };
            host.Children.Add(tb);
            host.Measure(size);
            host.Arrange(new Rect(size));
            host.UpdateLayout();
            visual = host;
        }

        var docPage = new DocumentPage(visual, size, new Rect(size), new Rect(size));
        _cache[actualPage] = docPage;
        _lru.AddLast(actualPage);
        while (_lru.Count > 3)
        {
            int old = _lru.First!.Value;
            _lru.RemoveFirst();
            _cache.Remove(old);
        }
        return docPage;
    }

    public override void ComputePageCount() { }
}
