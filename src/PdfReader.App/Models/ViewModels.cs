using System.ComponentModel;
using System.Windows;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PdfReader.App.Services;
using PdfReader.Core.Pdf;
using Wpf.Ui.Controls;

namespace PdfReader.App.Models;

/// <summary>Lazily rendered sidebar thumbnail for one page.</summary>
public sealed class PageThumbVm : INotifyPropertyChanged
{
    public const double ThumbWidth = 164;
    private BitmapSource? _image;
    private bool _loading;
    private bool _isCurrent;

    public PageThumbVm(DocumentSession session, int index)
    {
        Session = session;
        Index = index;
        var pg = session.Info.Pages[index];
        double ratio = pg.Height / Math.Max(1, pg.Width);
        ThumbHeight = Math.Clamp(Math.Round(ThumbWidth * ratio), 84, 224);
        Tooltip = $"Page {index + 1} · {pg.SizeLabel}";
    }

    public DocumentSession Session { get; }
    public int Index { get; }
    public int PageNumber => Index + 1;
    public string Label => Session.Info.Pages[Index].Label;
    public double ThumbHeight { get; }
    public string Tooltip { get; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public BitmapSource? Image
    {
        get => _image;
        private set { _image = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasImage)); }
    }

    public bool HasImage => _image is not null;

    public bool IsCurrent
    {
        get => _isCurrent;
        set { if (_isCurrent != value) { _isCurrent = value; OnPropertyChanged(); } }
    }

    public async Task EnsureLoadedAsync()
    {
        if (_image is not null || _loading) return;
        _loading = true;
        try
        {
            var pg = Session.Info.Pages[Index];
            // Render at roughly 2x display size so thumbnails stay crisp on high-DPI screens.
            double scale = Math.Min(320.0 / Math.Max(1, pg.Width), 440.0 / Math.Max(1, pg.Height));
            if (scale <= 0 || double.IsNaN(scale)) scale = 0.4;
            var pixels = await PdfEngine.Instance.RenderPageAsync(Session.DocumentId, Index, scale, annotations: true);
            int w = Math.Max(1, (int)Math.Ceiling(pg.Width * scale));
            int h = Math.Max(1, (int)Math.Ceiling(pg.Height * scale));
            if (pixels.Length < w * h * 4) return;
            var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, pixels, w * 4);
            bmp.Freeze();
            Image = bmp;
        }
        catch
        {
            // A failed thumbnail is non-fatal; the page stays as a blank card.
        }
        finally { _loading = false; }
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Flattened outline entry with indentation depth.</summary>
public sealed class OutlineItemVm
{
    public OutlineItemVm(string title, int depth, OutlineNode node, string? pageLabel)
    {
        Title = string.IsNullOrWhiteSpace(title) ? "(untitled)" : title.Trim();
        Depth = depth;
        Node = node;
        PageLabel = pageLabel;
    }

    public string Title { get; }
    public int Depth { get; }
    public OutlineNode Node { get; }
    public string? PageLabel { get; }
    public Thickness Indent => new(Depth * 14, 0, 0, 0);
    public bool HasPage => Node.PageIndex >= 0 || !string.IsNullOrEmpty(Node.Uri);
    public string KindIcon => string.IsNullOrEmpty(Node.Uri) ? "Document20" : "Link20";
}

/// <summary>One row in the Comments sidebar: either a page/group header or a comment (root or reply).</summary>
public sealed class CommentItemVm
{
    public bool IsHeader { get; init; }
    public string HeaderText { get; init; } = "";
    public Visibility HeaderVisibility => IsHeader ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ItemVisibility => IsHeader ? Visibility.Collapsed : Visibility.Visible;

    public int Page { get; init; }
    public int AnnotationIndex { get; init; } = -1;
    public string Author { get; init; } = "";
    public string Snippet { get; init; } = "";
    public string Meta { get; init; } = "";
    public string PageLabel { get; init; } = "";
    public string ReplyLabel { get; init; } = "";
    public Visibility ReplyVisibility => string.IsNullOrEmpty(ReplyLabel) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ReplyGlyphVisibility => IsReply ? Visibility.Visible : Visibility.Collapsed;
    public bool IsReply { get; init; }
    public Thickness RowMargin => new(IsReply ? 18 : 0, 0, 0, 0);
    public SymbolRegular Icon { get; init; } = SymbolRegular.Comment20;
    public Brush AccentBrush { get; init; } = Brushes.Transparent;

    public bool IsComment => !IsHeader && AnnotationIndex >= 0;
}
