using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PdfReader.App.Models;
using PdfReader.App.Services;
using PdfReader.Core.Pdf;

namespace PdfReader.App.Controls;

/// <summary>
/// The page canvas. Lays pages out vertically, renders them asynchronously as tiles with a
/// previous-zoom fallback, and handles text selection, links, notes and annotation authoring.
/// </summary>
public sealed class DocumentView : FrameworkElement
{
    private const double TileDip = 512;
    private const double MarginX = 44;
    private const double MarginY = 34;
    private const double PageGap = 20;
    private const int MaxTiles = 140;

    private readonly Dictionary<TileKey, LinkedListNode<TileEntry>> _tiles = new();
    private readonly LinkedList<TileEntry> _lru = new();
    private readonly HashSet<TileKey> _requested = new();
    private readonly Dictionary<int, int> _annotVersion = new();
    private readonly HashSet<int> _dataLoaded = new();
    private readonly HashSet<int> _dataLoading = new();
    private readonly HashSet<int> _renderErrorPages = new();
    private readonly Dictionary<int, List<SearchDisplay>> _searchByPage = new();

    private DocumentSession? _session;
    private ScrollViewer? _scroll;

    // layout
    private double[] _uw = Array.Empty<double>();
    private double[] _uh = Array.Empty<double>();
    private double[] _rw = Array.Empty<double>();
    private double[] _rh = Array.Empty<double>();
    private double[] _pageTop = Array.Empty<double>();
    private double[] _pageLeft = Array.Empty<double>();
    private double _docWidth;
    private double _docHeight;
    private double _zoom = 1.0;
    private double _dipPerPoint = 96.0 / 72.0;
    private ZoomMode _zoomMode = ZoomMode.FitWidth;
    private PageLayout _pageLayout = PageLayout.Continuous;
    private int _layoutRotation;
    private int _zoomEpoch;
    private int _currentPage;
    private Size _lastViewport;
    private bool _inFitAdjust;
    private bool _suppressPageSync;

    // interaction
    private Point _panStart;
    private double _panStartH, _panStartV;
    private bool _panning;
    private bool _spaceHeld;

    private bool _marqueeDragging;
    private Point _marqueeStartDoc;
    private Point _marqueeEndDoc;
    private int _marqueeStartPage = -1;

    private int _speechPage = -1;
    private int _speechStart = -1;
    private int _speechEnd = -1;

    private int _selectPage = -1;
    private int _selectAnchor = -1;
    private int _selectFocus = -1;
    private bool _selectDragging;
    private bool _selectKeepOnUp;
    private Point _dragStartDoc;
    private SelectionRange? _selection;

    private int _markupPage = -1;
    private int _markupAnchor = -1;
    private int _markupFocus = -1;
    private ToolKind _markupTool;
    private Color _markupColor;
    private bool _markupDragging;

    private int _inkPage = -1;
    private readonly List<PdfPoint> _inkPoints = new();
    private bool _inking;

    private int _pendingLinkPage = -1;
    private LinkInfo? _pendingLink;
    private int _pendingNotePage = -1;
    private int _pendingNoteIndex = -1;

    private int _hoverLinkPage = -1;
    private LinkInfo? _hoverLink;
    private int _hoverAnnotPage = -1;
    private int _hoverAnnotIndex = -1;
    private int _hoverWidgetPage = -1;
    private int _hoverWidgetIndex = -1;
    private int _pendingWidgetPage = -1;
    private int _pendingWidgetIndex = -1;

    private ToolKind _activeTool = ToolKind.Select;

    // Drag-to-size placement for the typewriter and stamp tools.
    private ToolKind _boxTool;
    private int _boxPage = -1;
    private bool _boxDragging;
    private PdfPoint _boxStart;
    private PdfPoint _boxEnd;

    private ContextMenu? _annotMenu;

    // Fill & Sign placement and the annotation pinned from the Comments panel.
    private SignatureProfile? _pendingSignature;
    private int _pinnedAnnotPage = -1;
    private int _pinnedAnnotIndex = -1;

    private readonly record struct ViewLocation(int Page, double X, double Y, double Zoom, ZoomMode Mode);
    private readonly List<ViewLocation> _backHistory = new();
    private readonly List<ViewLocation> _forwardHistory = new();
    private bool _restoringHistory;

    public DocumentView()
    {
        Focusable = true;
        ClipToBounds = true;
        FocusVisualStyle = null;
        SnapsToDevicePixels = true;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    // ------------------------------------------------------------------ public surface

    public DocumentSession? Session => _session;
    public ToolKind ActiveTool
    {
        get => _activeTool;
        set
        {
            if (_activeTool == value) return;
            _activeTool = value;
            if (value != ToolKind.Signature) _pendingSignature = null;
            CancelInteraction();
            if (_session is not null) UpdateHover(new Point(-10000, -10000), _session);
            UpdateCursor();
            InvalidateVisual();
        }
    }
    public AnnotationColor MarkupColor { get; set; } = AnnotationColor.Yellow;
    public AnnotationColor InkColor { get; set; } = AnnotationColor.InkRed;
    public AnnotationColor NoteColor { get; set; } = AnnotationColor.Yellow;
    public AnnotationColor FreeTextColor { get; set; } = AnnotationColor.InkBlue;
    public double FreeTextSize { get; set; } = 14;
    public string StampName { get; set; } = "Approved";
    /// <summary>The saved signature/mark that the Signature tool will place on the next click or drag.</summary>
    public SignatureProfile? PendingSignature
    {
        get => _pendingSignature;
        set { _pendingSignature = value; InvalidateVisual(); }
    }
    public float InkWidth { get; set; } = 2.0f;
    public double Zoom => _zoom;
    public ZoomMode ZoomMode => _zoomMode;
    public PageLayout PageLayout => _pageLayout;
    public int CurrentPage => _currentPage;
    public bool HasSelection => _selection is not null && !string.IsNullOrWhiteSpace(SelectedText);
    /// <summary>The selected page and inclusive character range, when a text selection exists.</summary>
    public (int Page, int Start, int End)? SelectionBounds
        => _selection is { } sel && _session is not null && _session.TryGetText(sel.Page, out _) ? (sel.Page, sel.Start, sel.End) : null;
    public bool CanGoBack => _backHistory.Count > 0;
    public bool CanGoForward => _forwardHistory.Count > 0;
    /// <summary>True when the given page is currently laid out on the canvas.</summary>
    public bool IsPageVisible(int page) => page >= 0 && page < _pageLeft.Length && _pageLeft[page] >= 0;
    private bool IsTwoPageLayout => _pageLayout is PageLayout.TwoPage or PageLayout.TwoPageCover;

    public bool SpaceHeld
    {
        get => _spaceHeld;
        set
        {
            if (_spaceHeld == value) return;
            _spaceHeld = value;
            UpdateCursor();
        }
    }

    /// <summary>Builds the context menu for a user annotation at (page, annotation index); assigned by the shell.</summary>
    public Func<int, int, ContextMenu?>? AnnotationMenuFactory { get; set; }

    public event EventHandler? ZoomChanged;
    public event EventHandler? CurrentPageChanged;
    public event EventHandler? HistoryChanged;
    public event Action<LinkInfo>? LinkActivated;
    public event Action<int, int>? NoteActivated;
    public event Action<int, PdfPoint>? NoteCreateRequested;
    public event Action<int, PdfRect>? FreeTextCreateRequested;
    public event Action<int, PdfRect>? StampCreateRequested;
    public event Action<int, PdfRect>? SignatureCreateRequested;
    public event Action<int, PdfRect>? RedactionRequested;
    public event Action<int, PdfRect>? FormFieldRequested;
    public event Action<int, int>? FreeTextActivated;
    public event Action<int, int, FormFieldInfo>? FormFieldActivated;
    public event Action<string>? ErrorOccurred;

    public void SetSession(DocumentSession? session)
    {
        if (ReferenceEquals(_session, session)) return;
        if (_session is not null)
        {
            _session.PageMutated -= OnPageMutated;
            _session.PagesChanged -= OnPagesChanged;
        }
        _session = session;
        _backHistory.Clear();
        _forwardHistory.Clear();
        _pinnedAnnotPage = -1;
        _pinnedAnnotIndex = -1;
        ClearInteraction();
        HistoryChanged?.Invoke(this, EventArgs.Empty);
        ClearAllTiles();
        _annotVersion.Clear();
        _dataLoaded.Clear();
        _dataLoading.Clear();
        _renderErrorPages.Clear();
        _zoomEpoch++;
        if (_session is not null)
        {
            _session.PageMutated += OnPageMutated;
            _session.PagesChanged += OnPagesChanged;
        }

        _layoutRotation = _session?.ViewRotation ?? 0;
        _zoom = _session?.Zoom ?? 1.0;
        _dipPerPoint = _zoom * 96.0 / 72.0;
        _zoomMode = _session?.ZoomMode ?? ZoomMode.Custom;
        _currentPage = _session?.CurrentPage ?? 0;
        RebuildLayout();

        if (_session is not null && _zoomMode != ZoomMode.Custom)
        {
            double z = ComputeFitZoom(_zoomMode);
            _zoom = z;
            _dipPerPoint = z * 96.0 / 72.0;
            _session.Zoom = z;
            RebuildLayout();
            ZoomChanged?.Invoke(this, EventArgs.Empty);
        }
        InvalidateVisual();
    }

    public void SetZoom(double zoom, ZoomMode mode = ZoomMode.Custom)
    {
        zoom = Math.Clamp(zoom, 0.25, 5.0);
        bool keepCenter = _scroll is not null && _scroll.ViewportHeight > 0;
        int anchorPage = -1;
        Point anchorNorm = default;
        Point centerDoc = default;
        if (keepCenter && _session is not null)
        {
            centerDoc = new Point(_scroll!.HorizontalOffset + _scroll.ViewportWidth / 2, _scroll.VerticalOffset + _scroll.ViewportHeight / 2);
            if (TryDocToPage(centerDoc, out int p, out Point unrotDip))
            {
                anchorPage = p;
                anchorNorm = new Point(unrotDip.X / _dipPerPoint, unrotDip.Y / _dipPerPoint);
            }
        }

        ApplyZoom(zoom, mode);

        if (keepCenter && _session is not null)
        {
            if (anchorPage >= 0 && anchorPage < _pageTop.Length)
            {
                var nd = PagePointToDoc(anchorPage, anchorNorm.X, anchorNorm.Y);
                double tx = _scroll!.HorizontalOffset + (nd.X - centerDoc.X);
                double ty = _scroll.VerticalOffset + (nd.Y - centerDoc.Y);
                double w = Math.Max(centerDoc.X - _scroll.HorizontalOffset, 1), h = Math.Max(centerDoc.Y - _scroll.VerticalOffset, 1);
                // Keep the same relative viewport position rather than forcing the anchor to the exact centre.
                _scroll.ScrollToHorizontalOffset(nd.X - (centerDoc.X - _scroll.HorizontalOffset));
                _scroll.ScrollToVerticalOffset(nd.Y - (centerDoc.Y - _scroll.VerticalOffset));
            }
        }
        InvalidateVisual();
    }

    public void SetZoomMode(ZoomMode mode)
    {
        if (mode == ZoomMode.Custom) return;
        SetZoom(ComputeFitZoom(mode), mode);
    }

    public void ZoomIn()
    {
        double z = _zoom;
        foreach (var step in ZoomSteps) { if (step > _zoom + 0.005) { z = step; break; } z = step; }
        SetZoom(Math.Min(5.0, z), ZoomMode.Custom);
    }

    public void ZoomOut()
    {
        double z = _zoom;
        foreach (var step in ZoomSteps) { if (step >= _zoom - 0.005) break; z = step; }
        SetZoom(Math.Max(0.25, z), ZoomMode.Custom);
    }

    private static readonly double[] ZoomSteps = { 0.25, 0.33, 0.5, 0.67, 0.75, 0.9, 1.0, 1.1, 1.25, 1.5, 1.75, 2.0, 2.5, 3.0, 4.0, 5.0 };

    public void ScrollToPage(int page, bool alignTop = true)
    {
        if (_session is null || _pageTop.Length == 0) return;
        page = Math.Clamp(page, 0, _pageTop.Length - 1);
        if (_pageLayout == PageLayout.SinglePage)
        {
            if (EnterSinglePage(page) && _zoomMode != ZoomMode.Custom && _scroll is { ActualWidth: > 100, ActualHeight: > 100 })
            {
                double z = ComputeFitZoom(_zoomMode);
                if (Math.Abs(z - _zoom) > 0.0005)
                {
                    _zoomEpoch++;
                    ClearAllTiles();
                }
                _zoom = z;
                _dipPerPoint = z * 96.0 / 72.0;
                _session.Zoom = z;
                RebuildLayout();
                UpdateLayout();
                ZoomChanged?.Invoke(this, EventArgs.Empty);
            }
            _scroll?.ScrollToHorizontalOffset(0);
            _scroll?.ScrollToVerticalOffset(0);
            return;
        }

        int first = page, last = page;
        if (IsTwoPageLayout) (first, last) = SpreadFor(page);
        double vh = ViewportHeight;
        double rowTop = _pageTop[first];
        double rowH = _rh[first];
        double rowLeft = _pageLeft[first], rowRight = _pageLeft[first] + _rw[first];
        if (last != first)
        {
            rowH = Math.Max(rowH, _rh[last]);
            rowLeft = Math.Min(rowLeft, _pageLeft[last]);
            rowRight = Math.Max(rowRight, _pageLeft[last] + _rw[last]);
        }
        double offset = alignTop ? rowTop - 14 : rowTop - Math.Max(0, (vh - rowH) / 2);
        _scroll?.ScrollToVerticalOffset(Math.Max(0, offset));
        if (_scroll is not null)
        {
            double targetX = Math.Max(0, (rowLeft + rowRight) / 2 - _scroll.ViewportWidth / 2);
            _scroll.ScrollToHorizontalOffset(targetX);
        }
        UpdateCurrentPage();
    }

    /// <summary>Switches a single-page layout to <paramref name="page"/>; returns true when the displayed page changed.</summary>
    private bool EnterSinglePage(int page)
    {
        page = Math.Clamp(page, 0, Math.Max(0, _pageTop.Length - 1));
        if (_pageLeft.Length > page && _pageLeft[page] >= 0)
        {
            if (_currentPage != page)
            {
                _currentPage = page;
                if (_session is not null) _session.CurrentPage = page;
                CurrentPageChanged?.Invoke(this, EventArgs.Empty);
            }
            return false;
        }
        _currentPage = page;
        if (_session is not null) _session.CurrentPage = page;
        RebuildLayout();
        UpdateLayout();
        CurrentPageChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void NavigateToPage(int page)
    {
        if (_session is null) return;
        page = Math.Clamp(page, 0, _session.PageCount - 1);
        if (page != _currentPage) RecordHistory();
        UpdateLayout();
        ScrollToPage(page, alignTop: true);
        InvalidateVisual();
    }

    /// <summary>Jumps to a page and, when a normalized destination point is known, aligns it near the top of the viewport.</summary>
    public void NavigateToDestination(int page, double? x, double? y)
    {
        if (_session is null) return;
        page = Math.Clamp(page, 0, _session.PageCount - 1);
        RecordHistory();
        UpdateLayout();
        if (x is { } nx && y is { } ny && _scroll is not null && ny > 0.02)
        {
            if (_pageLayout == PageLayout.SinglePage) ScrollToPage(page, alignTop: true);
            var doc = PagePointToDoc(page, Math.Clamp(nx, 0, 1), Math.Clamp(ny, 0, 1));
            if (_pageLayout == PageLayout.SinglePage)
                _scroll.ScrollToHorizontalOffset(Math.Max(0, doc.X - _scroll.ViewportWidth / 2));
            else
                _scroll.ScrollToHorizontalOffset(Math.Max(0, _pageLeft[page] - Math.Max(0, (_scroll.ViewportWidth - _rw[page]) / 2)));
            _scroll.ScrollToVerticalOffset(Math.Max(0, doc.Y - 14));
            UpdateCurrentPage();
            InvalidateVisual();
            return;
        }
        ScrollToPage(page, alignTop: true);
        InvalidateVisual();
    }

    /// <summary>Scrolls the given normalized page point to the centre of the viewport.</summary>
    public void ScrollToPoint(int page, double x, double y)
    {
        if (_session is null || page < 0 || page >= _pageTop.Length) return;
        RecordHistory();
        if (_pageLayout == PageLayout.SinglePage) ScrollToPage(page, alignTop: true);
        var doc = PagePointToDoc(page, x, y);
        if (_scroll is null) return;
        _scroll.ScrollToHorizontalOffset(Math.Max(0, doc.X - _scroll.ViewportWidth * 0.5));
        _scroll.ScrollToVerticalOffset(Math.Max(0, doc.Y - _scroll.ViewportHeight * 0.42));
        UpdateCurrentPage();
    }

    public void ClearSelection()
    {
        if (_selection is null) return;
        _selection = null;
        InvalidateVisual();
    }

    /// <summary>Scrolls the canvas to an annotation and rings it so it stands out (used by the Comments panel).</summary>
    public void FocusAnnotation(int page, int index)
    {
        if (_session is null) return;
        page = Math.Clamp(page, 0, Math.Max(0, _session.PageCount - 1));
        _pinnedAnnotPage = page;
        _pinnedAnnotIndex = index;
        NavigateToPage(page);
        if (_session.TryGetAnnotations(page, out var list) && _scroll is not null)
        {
            var info = list.FirstOrDefault(a => a.Index == index);
            if (info is not null)
            {
                double cx = info.Rect.X + info.Rect.Width / 2, cy = info.Rect.Y + info.Rect.Height / 2;
                var doc = PagePointToDoc(page, cx, cy);
                bool visible = doc.X >= _scroll.HorizontalOffset && doc.X <= _scroll.HorizontalOffset + _scroll.ViewportWidth
                    && doc.Y >= _scroll.VerticalOffset && doc.Y <= _scroll.VerticalOffset + _scroll.ViewportHeight;
                if (!visible) ScrollToPoint(page, cx, cy);
            }
        }
        InvalidateVisual();
    }

    public string SelectedText
    {
        get
        {
            if (_selection is not { } sel || _session is null) return string.Empty;
            if (!_session.TryGetText(sel.Page, out var text)) return string.Empty;
            return ExtractText(text, sel.Start, sel.End);
        }
    }

    public void RotateView(int delta)
    {
        if (_session is null) return;
        int anchorPage = -1;
        Point anchorNorm = default;
        Point centerDoc = default;
        bool keep = _scroll is not null && _scroll.ViewportHeight > 0;
        if (keep)
        {
            centerDoc = new Point(_scroll!.HorizontalOffset + _scroll.ViewportWidth / 2, _scroll.VerticalOffset + _scroll.ViewportHeight / 2);
            if (TryDocToPage(centerDoc, out int p, out Point unrotDip))
            {
                anchorPage = p;
                anchorNorm = new Point(unrotDip.X / _dipPerPoint, unrotDip.Y / _dipPerPoint);
            }
        }

        ClearInteraction();
        _session.ViewRotation = ((_session.ViewRotation + delta) % 4 + 4) % 4;
        _layoutRotation = _session.ViewRotation;
        double newZoom = _zoomMode == ZoomMode.Custom ? _zoom : ComputeFitZoom(_zoomMode);
        bool zoomChanged = Math.Abs(newZoom - _zoom) > 0.0005;
        _zoom = newZoom;
        _dipPerPoint = _zoom * 96.0 / 72.0;
        _session.Zoom = _zoom;
        if (zoomChanged) _zoomEpoch++;
        RebuildLayout();
        if (keep && anchorPage >= 0 && anchorPage < _pageTop.Length)
        {
            var nd = PagePointToDoc(anchorPage, anchorNorm.X, anchorNorm.Y);
            _scroll!.ScrollToHorizontalOffset(Math.Max(0, nd.X - (centerDoc.X - _scroll.HorizontalOffset)));
            _scroll.ScrollToVerticalOffset(Math.Max(0, nd.Y - (centerDoc.Y - _scroll.VerticalOffset)));
        }
        ZoomChanged?.Invoke(this, EventArgs.Empty);
        UpdateCurrentPage();
        InvalidateVisual();
    }

    public void OnDpiChanged()
    {
        _zoomEpoch++;
        ClearAllTiles();
        InvalidateMeasure();
        InvalidateVisual();
    }

    public void RefreshLayout()
    {
        if (_session is null) return;
        RebuildLayout();
        InvalidateVisual();
    }

    public void SetSearchHighlights(IReadOnlyList<SearchDisplay>? items)
    {
        _searchByPage.Clear();
        if (items is not null)
        {
            foreach (var item in items)
            {
                if (!_searchByPage.TryGetValue(item.Page, out var list)) _searchByPage[item.Page] = list = new();
                list.Add(item);
            }
        }
        InvalidateVisual();
    }

    /// <summary>Highlights the word currently being spoken by Read Aloud.</summary>
    public void SetSpeechHighlight(int page, int startChar, int endChar)
    {
        if (page < 0 || startChar < 0 || endChar < startChar)
        {
            if (_speechPage < 0) return;
            _speechPage = -1; _speechStart = -1; _speechEnd = -1;
        }
        else
        {
            if (_speechPage == page && _speechStart == startChar && _speechEnd == endChar) return;
            _speechPage = page; _speechStart = startChar; _speechEnd = endChar;
        }
        InvalidateVisual();
    }

    /// <summary>Scrolls just enough to bring a page rectangle (points) comfortably inside the viewport.</summary>
    public void EnsureVisible(int page, PdfRect rect)
    {
        if (_session is null || _scroll is null || page < 0 || page >= _pageTop.Length || _pageLeft[page] < 0) return;
        var p1 = PagePointToDoc(page, rect.X, rect.Y);
        var p2 = PagePointToDoc(page, rect.Right, rect.Bottom);
        var dr = new Rect(Math.Min(p1.X, p2.X), Math.Min(p1.Y, p2.Y), Math.Abs(p2.X - p1.X), Math.Abs(p2.Y - p1.Y));
        double top = _scroll.VerticalOffset, bottom = top + _scroll.ViewportHeight;
        double margin = Math.Min(90, Math.Max(24, _scroll.ViewportHeight * 0.14));
        if (dr.Top < top + margin || dr.Bottom > bottom - margin)
        {
            double target = Math.Max(0, dr.Top - _scroll.ViewportHeight * 0.3);
            _scroll.ScrollToVerticalOffset(target);
        }
        double left = _scroll.HorizontalOffset, right = left + _scroll.ViewportWidth;
        if (dr.Left < left + 16 || dr.Right > right - 16)
        {
            double targetX = Math.Max(0, dr.Left - _scroll.ViewportWidth * 0.2);
            _scroll.ScrollToHorizontalOffset(targetX);
        }
    }

    // ------------------------------------------------------------------ navigation history

    private ViewLocation CaptureLocation() => new(_currentPage, _scroll?.HorizontalOffset ?? 0, _scroll?.VerticalOffset ?? 0, _zoom, _zoomMode);

    private void RecordHistory()
    {
        if (_restoringHistory || _session is null || _scroll is null) return;
        var loc = CaptureLocation();
        if (_backHistory.Count > 0 && _backHistory[^1] == loc) return;
        _backHistory.Add(loc);
        if (_backHistory.Count > 60) _backHistory.RemoveAt(0);
        _forwardHistory.Clear();
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    public void GoBack()
    {
        if (_backHistory.Count == 0 || _session is null) return;
        var loc = _backHistory[^1];
        _backHistory.RemoveAt(_backHistory.Count - 1);
        _forwardHistory.Add(CaptureLocation());
        RestoreLocation(loc);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    public void GoForward()
    {
        if (_forwardHistory.Count == 0 || _session is null) return;
        var loc = _forwardHistory[^1];
        _forwardHistory.RemoveAt(_forwardHistory.Count - 1);
        _backHistory.Add(CaptureLocation());
        RestoreLocation(loc);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RestoreLocation(ViewLocation loc)
    {
        if (_session is null) return;
        int page = Math.Clamp(loc.Page, 0, Math.Max(0, _session.PageCount - 1));
        _restoringHistory = true;
        try
        {
            // Restore zoom too, so Back returns from a marquee zoom (or other zoom change) to the previous scale.
            double targetZoom = Math.Clamp(loc.Zoom, 0.25, 5.0);
            bool zoomChanged = loc.Mode != _zoomMode || Math.Abs(targetZoom - _zoom) > 0.0005;
            if (zoomChanged)
            {
                _zoom = targetZoom;
                _zoomMode = loc.Mode;
                _dipPerPoint = _zoom * 96.0 / 72.0;
                _session.Zoom = _zoom;
                _session.ZoomMode = _zoomMode;
                _zoomEpoch++;
                ClearAllTiles();
            }
            if (_pageLayout == PageLayout.SinglePage)
            {
                _currentPage = page;
                _session.CurrentPage = page;
                RebuildLayout();
                UpdateLayout();
                _scroll?.ScrollToHorizontalOffset(0);
                _scroll?.ScrollToVerticalOffset(0);
            }
            else
            {
                RebuildLayout();
                UpdateLayout();
                _suppressPageSync = true;
                try
                {
                    _scroll?.ScrollToHorizontalOffset(Math.Max(0, loc.X));
                    _scroll?.ScrollToVerticalOffset(Math.Max(0, loc.Y));
                }
                finally { _suppressPageSync = false; }
                _currentPage = page;
                _session.CurrentPage = page;
            }
            if (zoomChanged) ZoomChanged?.Invoke(this, EventArgs.Empty);
            CurrentPageChanged?.Invoke(this, EventArgs.Empty);
            InvalidateVisual();
        }
        finally { _restoringHistory = false; }
    }

    private void ClearHistory()
    {
        if (_backHistory.Count == 0 && _forwardHistory.Count == 0) return;
        _backHistory.Clear();
        _forwardHistory.Clear();
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Scrolls vertically by the given DIP amount. Returns false when the document end was reached.</summary>
    public bool AutoScrollBy(double delta)
    {
        if (_scroll is null || _session is null) return false;
        double max = Math.Max(0, _docHeight - _scroll.ViewportHeight);
        if (delta > 0 && _scroll.VerticalOffset >= max - 0.5) return false;
        if (delta < 0 && _scroll.VerticalOffset <= 0.5) return false;
        double next = Math.Clamp(_scroll.VerticalOffset + delta, 0, max);
        _scroll.ScrollToVerticalOffset(next);
        return delta > 0 ? next < max - 0.5 : next > 0.5;
    }

    /// <summary>Changes the page layout (single, continuous, two-page or two-page with cover) and keeps the current page in view.</summary>
    public void SetPageLayout(PageLayout layout)
    {
        if (_pageLayout == layout) return;
        int page = _currentPage;
        CancelInteraction();
        _pageLayout = layout;
        ClearInteraction();
        ClearAllTiles();
        _zoomEpoch++;
        RebuildLayout();
        UpdateLayout();
        if (_session is not null)
        {
            if (_zoomMode != ZoomMode.Custom && _scroll is { ActualWidth: > 100, ActualHeight: > 100 })
            {
                double z = ComputeFitZoom(_zoomMode);
                if (Math.Abs(z - _zoom) > 0.0005)
                {
                    // A render may already have been queued with the previous scale under the new layout;
                    // start a fresh tile epoch so those stale tiles can never be drawn into the new rects.
                    _zoomEpoch++;
                    ClearAllTiles();
                }
                _zoom = z;
                _dipPerPoint = z * 96.0 / 72.0;
                _session.Zoom = z;
                RebuildLayout();
                UpdateLayout();
            }
            ScrollToPage(Math.Clamp(page, 0, _session.PageCount - 1), alignTop: true);
        }
        ZoomChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    // ------------------------------------------------------------------ layout helpers

    private const double SpreadGap = 12;

    /// <summary>Returns the first and last page indices of the row containing <paramref name="page"/>.</summary>
    private (int First, int Last) SpreadFor(int page)
    {
        int n = _pageTop.Length;
        if (n <= 0) return (0, 0);
        page = Math.Clamp(page, 0, n - 1);
        if (!IsTwoPageLayout) return (page, page);
        if (_pageLayout == PageLayout.TwoPageCover)
        {
            if (page == 0) return (0, 0);
            int first = page - ((page - 1) % 2);
            return (first, Math.Min(n - 1, first + 1));
        }
        int start = page - (page % 2);
        return (start, Math.Min(n - 1, start + 1));
    }

    private void RebuildLayout()
    {
        var s = _session;
        _dipPerPoint = _zoom * 96.0 / 72.0;
        _layoutRotation = s?.ViewRotation ?? 0;
        int n = s?.PageCount ?? 0;
        _uw = new double[n]; _uh = new double[n]; _rw = new double[n]; _rh = new double[n];
        _pageTop = new double[n]; _pageLeft = new double[n];
        double maxW = 0;
        for (int i = 0; i < n; i++)
        {
            var pg = s!.Info.Pages[i];
            double uw = Math.Max(1, pg.Width * _dipPerPoint);
            double uh = Math.Max(1, pg.Height * _dipPerPoint);
            _uw[i] = uw; _uh[i] = uh;
            bool odd = (_layoutRotation & 1) == 1;
            _rw[i] = odd ? uh : uw;
            _rh[i] = odd ? uw : uh;
            if (_rw[i] > maxW) maxW = _rw[i];
        }

        if (_pageLayout == PageLayout.SinglePage)
        {
            int active = n > 0 ? Math.Clamp(_currentPage, 0, n - 1) : 0;
            for (int i = 0; i < n; i++) { _pageLeft[i] = -1_000_000; _pageTop[i] = -1_000_000; }
            if (n > 0)
            {
                _docWidth = _rw[active] + 2 * MarginX;
                _docHeight = _rh[active] + 2 * MarginY;
                _pageLeft[active] = MarginX;
                _pageTop[active] = MarginY;
            }
            else { _docWidth = 0; _docHeight = 0; }
            InvalidateMeasure();
            return;
        }

        if (IsTwoPageLayout)
        {
            // Build rows (single page 0 in cover mode, then pairs) and centre each row.
            double maxRowW = 0;
            for (int first = 0; first < n;)
            {
                var (_, last) = SpreadFor(first);
                double rowW = 0;
                for (int i = first; i <= last; i++) rowW += _rw[i];
                if (last > first) rowW += SpreadGap;
                if (rowW > maxRowW) maxRowW = rowW;
                first = last + 1;
            }
            _docWidth = maxRowW + 2 * MarginX;
            double y = MarginY;
            for (int first = 0; first < n;)
            {
                var (_, last) = SpreadFor(first);
                double rowW = 0, rowH = 0;
                for (int i = first; i <= last; i++) { rowW += _rw[i]; rowH = Math.Max(rowH, _rh[i]); }
                if (last > first) rowW += SpreadGap;
                double x = Math.Max(0, (_docWidth - rowW) / 2);
                for (int i = first; i <= last; i++)
                {
                    _pageLeft[i] = x;
                    _pageTop[i] = y;
                    x += _rw[i] + SpreadGap;
                }
                y += rowH + PageGap;
                first = last + 1;
            }
            _docHeight = n > 0 ? y - PageGap + MarginY : 0;
            InvalidateMeasure();
            return;
        }

        _docWidth = maxW + 2 * MarginX;
        double cy = MarginY;
        for (int i = 0; i < n; i++)
        {
            _pageTop[i] = cy;
            _pageLeft[i] = Math.Max(0, (_docWidth - _rw[i]) / 2);
            cy += _rh[i] + PageGap;
        }
        _docHeight = n > 0 ? cy - PageGap + MarginY : 0;
        InvalidateMeasure();
    }

    private double ComputeFitZoom(ZoomMode mode)
    {
        if (_session is null) return 1.0;
        double vw = _scroll is { ActualWidth: > 100 } ? _scroll.ActualWidth : 900;
        double vh = _scroll is { ActualHeight: > 100 } ? _scroll.ActualHeight : 700;
        int page = Math.Clamp(_currentPage, 0, _session.PageCount - 1);
        int n = _session.PageCount;
        int first = page, last = page;
        if (IsTwoPageLayout)
        {
            if (_pageLayout == PageLayout.TwoPageCover)
            {
                if (page == 0) { first = last = 0; }
                else { first = page - ((page - 1) % 2); last = Math.Min(n - 1, first + 1); }
            }
            else
            {
                first = page - (page % 2);
                last = Math.Min(n - 1, first + 1);
            }
        }
        double uw = 0, uh = 0;
        for (int i = first; i <= last; i++)
        {
            var pg = _session.Info.Pages[i];
            double w = pg.Width * 96.0 / 72.0, h = pg.Height * 96.0 / 72.0;
            if ((_session.ViewRotation & 1) == 1) (w, h) = (h, w);
            uw += w;
            if (h > uh) uh = h;
        }
        if (last > first) uw += SpreadGap;
        double availW = Math.Max(80, vw - 2 * MarginX - 16);
        double availH = Math.Max(80, vh - 2 * MarginY - 10);
        double z = mode == ZoomMode.FitPage ? Math.Min(availW / uw, availH / uh) : availW / uw;
        return Math.Clamp(z, 0.25, 5.0);
    }

    private void ApplyZoom(double zoom, ZoomMode mode)
    {
        _zoom = Math.Clamp(zoom, 0.25, 5.0);
        _zoomMode = mode;
        _dipPerPoint = _zoom * 96.0 / 72.0;
        _zoomEpoch++;
        if (_session is not null)
        {
            _session.Zoom = _zoom;
            _session.ZoomMode = mode;
        }
        RebuildLayout();
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    private double ViewportHeight => _scroll is { ViewportHeight: > 0 } ? _scroll.ViewportHeight : Math.Max(ActualHeight, 1);
    private double ViewportWidth => _scroll is { ViewportWidth: > 0 } ? _scroll.ViewportWidth : Math.Max(ActualWidth, 1);

    /// <summary>Maps a point in unrotated local DIPs to document coordinates.</summary>
    private Point UnrotLocalToDoc(int page, double ux, double uy)
    {
        var m = LocalToDoc(page);
        return new Point(ux * m.M11 + uy * m.M21 + m.OffsetX, ux * m.M12 + uy * m.M22 + m.OffsetY);
    }

    private Matrix LocalToDoc(int page)
    {
        double ox = _pageLeft[page], oy = _pageTop[page];
        return (_layoutRotation & 3) switch
        {
            1 => new Matrix(0, 1, -1, 0, ox + _rw[page], oy),
            2 => new Matrix(-1, 0, 0, -1, ox + _rw[page], oy + _rh[page]),
            3 => new Matrix(0, -1, 1, 0, ox, oy + _rh[page]),
            _ => new Matrix(1, 0, 0, 1, ox, oy),
        };
    }

    private bool TryDocToPage(Point doc, out int page, out Point unrotDip)
    {
        for (int i = 0; i < _pageTop.Length; i++)
        {
            if (doc.X < _pageLeft[i] || doc.X > _pageLeft[i] + _rw[i] || doc.Y < _pageTop[i] || doc.Y > _pageTop[i] + _rh[i]) continue;
            page = i;
            double dx = doc.X - _pageLeft[i], dy = doc.Y - _pageTop[i];
            double uw = _uw[i], uh = _uh[i];
            (double ux, double uy) = (_layoutRotation & 3) switch
            {
                1 => (dy, uw - dx),
                2 => (uw - dx, uh - dy),
                3 => (uw - dy, dx),
                _ => (dx, dy),
            };
            unrotDip = new Point(Math.Clamp(ux, 0, uw), Math.Clamp(uy, 0, uh));
            return true;
        }
        page = -1; unrotDip = default;
        return false;
    }

    private Point PagePointToDoc(int page, double px, double py)
    {
        double ux = px * _dipPerPoint, uy = py * _dipPerPoint;
        double uw = _uw[page], uh = _uh[page];
        (double rx, double ry) = (_layoutRotation & 3) switch
        {
            1 => (uw - uy, ux),
            2 => (uw - ux, uh - uy),
            3 => (uy, uw - ux),
            _ => (ux, uy),
        };
        return new Point(_pageLeft[page] + rx, _pageTop[page] + ry);
    }

    /// <summary>Maps an arbitrary document point into a page, clamping to the page bounds.</summary>
    private PdfPoint DocToClampedPagePoint(int page, Point doc)
    {
        double dx = Math.Clamp(doc.X - _pageLeft[page], 0, _rw[page]);
        double dy = Math.Clamp(doc.Y - _pageTop[page], 0, _rh[page]);
        double uw = _uw[page], uh = _uh[page];
        (double ux, double uy) = (_layoutRotation & 3) switch
        {
            1 => (dy, uw - dx),
            2 => (uw - dx, uh - dy),
            3 => (uw - dy, dx),
            _ => (dx, dy),
        };
        return new PdfPoint(ux / _dipPerPoint, uy / _dipPerPoint);
    }

    private PdfPoint DocToPagePoint(int page, Point doc)
    {
        double dx = doc.X - _pageLeft[page], dy = doc.Y - _pageTop[page];
        double uw = _uw[page];
        (double ux, double uy) = (_layoutRotation & 3) switch
        {
            1 => (dy, uw - dx),
            2 => (uw - dx, _uh[page] - dy),
            3 => (uw - dy, dx),
            _ => (dx, dy),
        };
        return new PdfPoint(ux / _dipPerPoint, uy / _dipPerPoint);
    }

    // ------------------------------------------------------------------ element lifecycle / scrolling

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_session is null) return new Size(0, 0);
        return new Size(Math.Max(_docWidth, 1), Math.Max(_docHeight, 1));
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_scroll is not null) _scroll.ScrollChanged -= OnScrollChanged;
        _scroll = FindAncestor<ScrollViewer>(this);
        if (_scroll is not null)
        {
            _scroll.ScrollChanged += OnScrollChanged;
            _lastViewport = new Size(_scroll.ActualWidth, _scroll.ActualHeight);
        }
        if (_session is not null && _zoomMode != ZoomMode.Custom && _scroll is { ActualWidth: > 100 })
        {
            double z = ComputeFitZoom(_zoomMode);
            if (Math.Abs(z - _zoom) > 0.001)
            {
                _inFitAdjust = true;
                try { ApplyZoom(z, _zoomMode); ScrollToPage(_session.CurrentPage); }
                finally { _inFitAdjust = false; }
            }
            else ScrollToPage(_session.CurrentPage);
        }
        InvalidateVisual();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_scroll is not null) _scroll.ScrollChanged -= OnScrollChanged;
        _scroll = null;
    }

    private static T? FindAncestor<T>(DependencyObject start) where T : DependencyObject
    {
        var cur = VisualTreeHelper.GetParent(start);
        while (cur is not null)
        {
            if (cur is T t) return t;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return null;
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_scroll is null) return;
        if (_session is null) return;
        bool viewportChanged = Math.Abs(_scroll.ActualWidth - _lastViewport.Width) > 0.5 || Math.Abs(_scroll.ActualHeight - _lastViewport.Height) > 0.5;
        _lastViewport = new Size(_scroll.ActualWidth, _scroll.ActualHeight);
        if (viewportChanged && _zoomMode != ZoomMode.Custom && !_inFitAdjust && _scroll is { ActualWidth: > 100, ActualHeight: > 100 })
        {
            double z = ComputeFitZoom(_zoomMode);
            if (Math.Abs(z - _zoom) > 0.002)
            {
                _inFitAdjust = true;
                try
                {
                    int anchorPage = -1;
                    Point anchorNorm = default;
                    Point centerDoc = new(_scroll.HorizontalOffset + _scroll.ViewportWidth / 2, _scroll.VerticalOffset + _scroll.ViewportHeight / 2);
                    if (TryDocToPage(centerDoc, out int p, out Point unrot))
                    {
                        anchorPage = p;
                        anchorNorm = new Point(unrot.X / _dipPerPoint, unrot.Y / _dipPerPoint);
                    }
                    ApplyZoom(z, _zoomMode);
                    if (anchorPage >= 0 && anchorPage < _pageTop.Length && _scroll is not null)
                    {
                        var nd = PagePointToDoc(anchorPage, anchorNorm.X, anchorNorm.Y);
                        _scroll.ScrollToHorizontalOffset(Math.Max(0, nd.X - (centerDoc.X - _scroll.HorizontalOffset)));
                        _scroll.ScrollToVerticalOffset(Math.Max(0, nd.Y - (centerDoc.Y - _scroll.VerticalOffset)));
                    }
                }
                finally { _inFitAdjust = false; }
            }
        }
        UpdateCurrentPage();
        InvalidateVisual();
    }

    private void UpdateCurrentPage()
    {
        if (_session is null || _pageTop.Length == 0 || _suppressPageSync) return;
        if (_pageLayout == PageLayout.SinglePage) return;
        double centerY = _scroll is not null ? _scroll.VerticalOffset + _scroll.ViewportHeight * 0.5 : ViewportHeight * 0.5;
        int page = _pageTop.Length - 1;
        for (int i = 0; i < _pageTop.Length;)
        {
            int first = i, last = IsTwoPageLayout ? SpreadFor(i).Last : i;
            double bottom = _pageTop[first] + _rh[first];
            if (last != first) bottom = Math.Max(bottom, _pageTop[last] + _rh[last]);
            if (centerY <= bottom + PageGap * 0.5) { page = first; break; }
            i = last + 1;
        }
        if (page != _currentPage)
        {
            _currentPage = page;
            _session.CurrentPage = page;
            CurrentPageChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // ------------------------------------------------------------------ rendering

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var s = _session;
        if (s is null || dc is null || _pageTop.Length == 0) return;

        double vx = _scroll?.HorizontalOffset ?? 0, vy = _scroll?.VerticalOffset ?? 0;
        double vw = ViewportWidth, vh = ViewportHeight;
        var vp = new Rect(vx - 96, vy - 96, vw + 192, vh + 192);

        var visible = new List<int>();
        for (int i = 0; i < _pageTop.Length; i++)
        {
            var r = new Rect(_pageLeft[i], _pageTop[i], _rw[i], _rh[i]);
            if (r.IntersectsWith(vp)) visible.Add(i);
        }
        if (visible.Count == 0) { DrawMarquee(dc); return; }

        var shadow = Res("App.PageShadow", 0x38000000);
        var border = Res("App.PageBorder", 0x1A000000);

        // Pass 1: soft page shadows in document space.
        foreach (int i in visible)
        {
            dc.DrawRoundedRectangle(shadow, null, new Rect(_pageLeft[i] + 3, _pageTop[i] + 6, Math.Max(1, _rw[i] - 2), _rh[i]), 5, 5);
        }

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (dpi <= 0.1) dpi = 1.0;
        int tilePx = Math.Max(64, (int)Math.Round(TileDip * dpi));
        double tileDip = tilePx / dpi;

        foreach (int i in visible)
        {
            var page = s.Info.Pages[i];
            double uw = _uw[i], uh = _uh[i];
            var mat = LocalToDoc(i);
            dc.PushTransform(new MatrixTransform(mat));
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, uw, uh), 2.5, 2.5));
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, uw, uh));

            int fullPxW = Math.Max(1, (int)Math.Ceiling(page.Width * _dipPerPoint * dpi));
            int fullPxH = Math.Max(1, (int)Math.Ceiling(page.Height * _dipPerPoint * dpi));
            int cols = Math.Max(1, (int)Math.Ceiling(fullPxW / (double)tilePx));
            int rows = Math.Max(1, (int)Math.Ceiling(fullPxH / (double)tilePx));
            int ver = _annotVersion.GetValueOrDefault(i);

            // Visible unrotated local DIP range.
            Rect pageDoc = new(_pageLeft[i], _pageTop[i], _rw[i], _rh[i]);
            Rect inter = Rect.Intersect(pageDoc, vp);
            if (inter.IsEmpty) { dc.Pop(); dc.Pop(); continue; }
            var inv = mat; inv.Invert();
            Point[] corners = { inter.TopLeft, inter.TopRight, inter.BottomLeft, inter.BottomRight };
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (var c in corners)
            {
                var lc = inv.Transform(c);
                minX = Math.Min(minX, lc.X); maxX = Math.Max(maxX, lc.X);
                minY = Math.Min(minY, lc.Y); maxY = Math.Max(maxY, lc.Y);
            }
            minX = Math.Clamp(minX, 0, uw); maxX = Math.Clamp(maxX, 0, uw);
            minY = Math.Clamp(minY, 0, uh); maxY = Math.Clamp(maxY, 0, uh);
            int tx0 = Math.Clamp((int)Math.Floor(minX / tileDip), 0, cols - 1);
            int tx1 = Math.Clamp((int)Math.Floor(Math.Max(minX, maxX - 0.01) / tileDip), 0, cols - 1);
            int ty0 = Math.Clamp((int)Math.Floor(minY / tileDip), 0, rows - 1);
            int ty1 = Math.Clamp((int)Math.Floor(Math.Max(minY, maxY - 0.01) / tileDip), 0, rows - 1);

            // Previous-zoom fallback tiles underneath (oldest zoom epoch first).
            List<TileEntry>? fallback = null;
            foreach (var node in _lru)
            {
                var te = node;
                if (te.Key.Page != i || te.AnnotVersion != ver || te.ZoomEpoch == _zoomEpoch) continue;
                (fallback ??= new()).Add(te);
            }
            if (fallback is not null)
            {
                fallback.Sort((a, b) => a.ZoomEpoch.CompareTo(b.ZoomEpoch));
                foreach (var te in fallback)
                {
                    var dr = new Rect(te.DestDip.X * uw / te.PageUw, te.DestDip.Y * uh / te.PageUh,
                                      te.DestDip.Width * uw / te.PageUw, te.DestDip.Height * uh / te.PageUh);
                    dc.DrawImage(te.Image, dr);
                }
            }

            for (int ty = ty0; ty <= ty1; ty++)
            {
                for (int tx = tx0; tx <= tx1; tx++)
                {
                    var key = new TileKey(i, tx, ty, _zoomEpoch, ver);
                    if (_tiles.TryGetValue(key, out var node))
                    {
                        var te = node.Value;
                        _lru.Remove(node); _lru.AddFirst(node);
                        dc.DrawImage(te.Image, te.DestDip);
                    }
                    else if (_requested.Add(key))
                    {
                        RequestTile(s, i, tx, ty, key, tilePx, dpi, fullPxW, fullPxH, uw, uh);
                    }
                }
            }

            // Overlays in unrotated local DIP coordinates.
            DrawOverlays(dc, s, i, page, uw, uh);

            dc.Pop();
            dc.Pop();
            // Page border on top (unrotated local rectangle maps to the rotated page outline).
            dc.PushTransform(new MatrixTransform(mat));
            dc.DrawRoundedRectangle(null, new Pen(border, 1), new Rect(0.5, 0.5, Math.Max(1, uw - 1), Math.Max(1, uh - 1)), 2, 2);
            dc.Pop();

            RequestPageData(i);
        }
        DrawMarquee(dc);
    }

    private void DrawOverlays(DrawingContext dc, DocumentSession s, int page, PageInfo info, double uw, double uh)
    {
        // Search matches.
        if (_searchByPage.TryGetValue(page, out var hits))
        {
            var fill = Res("App.SearchFill", 0x66FFD43B);
            var curFill = Res("App.SearchCurrentFill", 0x99FFA726);
            var curPen = new Pen(Res("App.SearchCurrentBorder", 0xFFE65100), 1.6);
            foreach (var h in hits)
            {
                if (h.IsCurrent) continue;
                foreach (var r in h.Rects) dc.DrawRoundedRectangle(fill, null, ToDip(r), 2, 2);
            }
            foreach (var h in hits)
            {
                if (!h.IsCurrent) continue;
                foreach (var r in h.Rects) dc.DrawRoundedRectangle(curFill, curPen, ToDip(r), 2, 2);
            }
        }

        // Persistent text selection.
        if (_selection is { } sel && sel.Page == page && s.TryGetText(page, out var text))
        {
            var selBrush = Res("App.SelectionFill", 0x4A2563EB);
            foreach (var r in BuildRangeRects(text, sel.Start, sel.End, 0.6, 0.5))
                dc.DrawRoundedRectangle(selBrush, null, ToDip(r), 1.5, 1.5);
        }

        // Read Aloud word highlight.
        if (_speechPage == page && s.TryGetText(page, out var speechText))
        {
            var speechBrush = new SolidColorBrush(Color.FromArgb(150, 255, 196, 64));
            foreach (var r in BuildRangeRects(speechText, _speechStart, _speechEnd, 0.8, 0.7))
                dc.DrawRoundedRectangle(speechBrush, null, ToDip(r), 2.5, 2.5);
        }

        // Markup drag preview.
        if (_markupDragging && _markupPage == page && s.TryGetText(page, out var mtext))
        {
            int a = Math.Min(_markupAnchor, _markupFocus), b = Math.Max(_markupAnchor, _markupFocus);
            if (a >= 0 && b >= a)
            {
                var rects = BuildRangeRects(mtext, a, b, 0.8, 0.5);
                var col = _markupColor;
                if (_markupTool == ToolKind.Highlight)
                {
                    var br = new SolidColorBrush(Color.FromArgb(112, col.R, col.G, col.B));
                    foreach (var r in rects) dc.DrawRoundedRectangle(br, null, ToDip(r), 2, 2);
                }
                else
                {
                    var pen = MakeInkPen(Color.FromRgb(col.R, col.G, col.B), Math.Max(1.1, 1.15 * _dipPerPoint));
                    foreach (var r in rects)
                    {
                        var d = ToDip(r);
                        double y = _markupTool == ToolKind.Underline ? d.Bottom - 0.5 : d.Top + d.Height * 0.52;
                        dc.DrawLine(pen, new Point(d.Left, y), new Point(d.Right, y));
                    }
                }
            }
        }

        // Live ink preview.
        if (_inking && _inkPage == page && _inkPoints.Count > 0)
        {
            var col = InkColor;
            var pen = MakeInkPen(Color.FromRgb(col.R, col.G, col.B), Math.Max(1.2, InkWidth * _dipPerPoint));
            if (_inkPoints.Count == 1)
            {
                var p = _inkPoints[0];
                dc.DrawEllipse(pen.Brush, null, new Point(p.X * _dipPerPoint, p.Y * _dipPerPoint), pen.Thickness * 0.5, pen.Thickness * 0.5);
            }
            else
            {
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    ctx.BeginFigure(new Point(_inkPoints[0].X * _dipPerPoint, _inkPoints[0].Y * _dipPerPoint), false, false);
                    for (int k = 1; k < _inkPoints.Count; k++)
                        ctx.LineTo(new Point(_inkPoints[k].X * _dipPerPoint, _inkPoints[k].Y * _dipPerPoint), true, true);
                }
                geo.Freeze();
                dc.DrawGeometry(null, pen, geo);
            }
        }

        // Typewriter / stamp / signature placement preview.
        if (_boxPage == page && _boxDragging)
        {
            var br = PdfRect.FromPoints(_boxStart.X, _boxStart.Y, _boxEnd.X, _boxEnd.Y);
            var d = ToDip(br);
            if (_boxTool == ToolKind.Redact)
            {
                var red = Res("App.Danger", 0xFFDC2626);
                var rpen = new Pen(red, 1.6) { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) };
                dc.DrawRoundedRectangle(Res("App.DangerBannerBackground", 0x26DC2626), rpen, d, 2, 2);
                var xpen = new Pen(red, 1.0) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                dc.DrawLine(xpen, new Point(d.Left + 2, d.Top + 2), new Point(d.Right - 2, d.Bottom - 2));
                dc.DrawLine(xpen, new Point(d.Right - 2, d.Top + 2), new Point(d.Left + 2, d.Bottom - 2));
                if (d.Width > 64 && d.Height > 22)
                {
                    var label = new FormattedText("Redact on release", System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        new Typeface("Segoe UI"), 11, red, VisualTreeHelper.GetDpi(this).PixelsPerDip);
                    dc.DrawText(label, new Point(d.Left + 4, d.Top + 2));
                }
            }
            else
            {
                var pen = new Pen(Res("App.Accent", 0xFF2563EB), 1.4) { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) };
                dc.DrawRoundedRectangle(Res("App.AccentSubtle", 0x242563EB), pen, d, 3, 3);
                if (_boxTool == ToolKind.FormField && d.Width > 70 && d.Height > 22)
                {
                    var label = new FormattedText("New form field", System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        new Typeface("Segoe UI"), 11, Res("App.Accent", 0xFF2563EB), VisualTreeHelper.GetDpi(this).PixelsPerDip);
                    dc.DrawText(label, new Point(d.Left + 5, d.Top + 2));
                }
            }
            if (_boxTool == ToolKind.Signature && _pendingSignature is { } previewSig)
            {
                // Ghost preview of the signature fitted inside the dragged box.
                var fit = SignatureGeometry.FitInside(previewSig.Aspect, br, 0.06);
                var col = previewSig.Color;
                var inkPen = MakeInkPen(Color.FromArgb(150, col.R, col.G, col.B),
                    Math.Clamp(Math.Max(1.0, previewSig.Weight * fit.Height) * _dipPerPoint, 1.0, 12.0 * _dipPerPoint));
                foreach (var stroke in SignatureGeometry.Place(previewSig, fit))
                {
                    if (stroke.Count < 2) continue;
                    var geo = new StreamGeometry();
                    using (var ctx = geo.Open())
                    {
                        ctx.BeginFigure(new Point(stroke[0].X * _dipPerPoint, stroke[0].Y * _dipPerPoint), false, false);
                        for (int k = 1; k < stroke.Count; k++)
                            ctx.LineTo(new Point(stroke[k].X * _dipPerPoint, stroke[k].Y * _dipPerPoint), true, true);
                    }
                    geo.Freeze();
                    dc.DrawGeometry(null, inkPen, geo);
                }
            }
        }

        // Annotation pinned from the Comments panel.
        if (_pinnedAnnotPage == page && _pinnedAnnotIndex >= 0 && s.TryGetAnnotations(page, out var pinnedList))
        {
            var pinned = pinnedList.FirstOrDefault(a => a.Index == _pinnedAnnotIndex);
            if (pinned is not null)
            {
                var d = ToDip(pinned.Rect.Inflate(2.5));
                var pen = new Pen(Res("App.Accent", 0xFF2563EB), 2.0);
                dc.DrawRoundedRectangle(Res("App.AccentSubtle", 0x242563EB), pen, d, 5, 5);
            }
        }

        // Hovered link, annotation or form widget.
        if (_hoverLinkPage == page && _hoverLink is { } link)
            dc.DrawRoundedRectangle(Res("App.AccentSubtle", 0x242563EB), null, ToDip(link.Rect), 3, 3);
        if (_hoverAnnotPage == page && _hoverAnnotIndex >= 0 && s.TryGetAnnotations(page, out var annots))
        {
            var hovered = annots.FirstOrDefault(a => a.Index == _hoverAnnotIndex);
            if (hovered is not null)
            {
                var d = ToDip(hovered.Rect.Inflate(1.5));
                var pen = new Pen(Res("App.Accent", 0xFF2563EB), 1.6);
                dc.DrawRoundedRectangle(Res("App.AccentSubtle", 0x242563EB), pen, d, 4, 4);
            }
        }
        if (_hoverWidgetPage == page && _hoverWidgetIndex >= 0 && s.TryGetAnnotations(page, out var wan))
        {
            var widget = wan.FirstOrDefault(a => a.Index == _hoverWidgetIndex);
            if (widget is not null)
            {
                var d = ToDip(widget.Rect.Inflate(1));
                var pen = new Pen(Res("App.Accent", 0xFF2563EB), 1.4);
                dc.DrawRoundedRectangle(Res("App.AccentSubtle", 0x2E2563EB), pen, d, 2, 2);
            }
        }
    }

    private void DrawMarquee(DrawingContext dc)
    {
        if (!_marqueeDragging) return;
        var r = PdfRect.FromPoints(_marqueeStartDoc.X, _marqueeStartDoc.Y, _marqueeEndDoc.X, _marqueeEndDoc.Y);
        var rect = new Rect(r.X, r.Y, Math.Max(1, r.Width), Math.Max(1, r.Height));
        var fill = Res("App.AccentSubtle", 0x242563EB);
        var pen = new Pen(Res("App.Accent", 0xFF2563EB), 1.5) { DashStyle = new DashStyle(new double[] { 5, 3 }, 0) };
        dc.DrawRectangle(fill, pen, rect);
    }

    private void ApplyMarqueeZoom(Point start, Point end, int startPage)
    {
        if (_scroll is null || _session is null) return;
        var r = PdfRect.FromPoints(start.X, start.Y, end.X, end.Y);
        if (r.Width < 12 || r.Height < 12) return;
        var center = new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
        int anchorPage = startPage;
        if (anchorPage < 0 || anchorPage >= _pageTop.Length)
        {
            for (int i = 0; i < _pageTop.Length; i++)
            {
                if (center.Y >= _pageTop[i] && center.Y <= _pageTop[i] + _rh[i]) { anchorPage = i; break; }
            }
        }
        if (anchorPage < 0) return;
        var anchorPdf = DocToClampedPagePoint(anchorPage, center);
        double vw = Math.Max(100, _scroll.ViewportWidth), vh = Math.Max(100, _scroll.ViewportHeight);
        double target = _zoom * Math.Min(vw / r.Width, vh / r.Height);
        target = Math.Clamp(target, 0.25, 5.0);
        if (Math.Abs(target - _zoom) < 0.002) target = Math.Min(5.0, _zoom * 1.25);
        RecordHistory();
        ApplyZoom(target, ZoomMode.Custom);
        UpdateLayout();
        // Recompute the anchor in the new layout; use the anchor page even if the view is in a spread.
        if (anchorPage < _pageTop.Length)
        {
            var nd = PagePointToDoc(anchorPage, anchorPdf.X, anchorPdf.Y);
            _scroll.ScrollToHorizontalOffset(Math.Max(0, nd.X - vw / 2));
            _scroll.ScrollToVerticalOffset(Math.Max(0, nd.Y - vh / 2));
        }
        UpdateCurrentPage();
        InvalidateVisual();
    }

    private Rect ToDip(PdfRect r) => new(r.X * _dipPerPoint, r.Y * _dipPerPoint, Math.Max(0.1, r.Width * _dipPerPoint), Math.Max(0.1, r.Height * _dipPerPoint));

    private static Pen MakeInkPen(Color color, double width)
    {
        var pen = new Pen(new SolidColorBrush(color), width)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };
        pen.Freeze();
        return pen;
    }

    private Brush Res(string key, uint fallbackArgb)
    {
        if (TryFindResource(key) is Brush b) return b;
        var fb = new SolidColorBrush(Color.FromArgb((byte)(fallbackArgb >> 24), (byte)(fallbackArgb >> 16), (byte)(fallbackArgb >> 8), (byte)fallbackArgb));
        fb.Freeze();
        return fb;
    }

    // ------------------------------------------------------------------ tiles

    private readonly record struct TileKey(int Page, int Tx, int Ty, int ZoomEpoch, int AnnotVersion);

    private sealed class TileEntry
    {
        public TileKey Key;
        public Rect DestDip;
        public BitmapSource Image = null!;
        public double PageUw;
        public double PageUh;
        public int ZoomEpoch;
        public int AnnotVersion;
    }

    private void RequestTile(DocumentSession s, int page, int tx, int ty, TileKey key, int tilePx, double dpi, int fullPxW, int fullPxH, double uw, double uh)
    {
        int x0 = tx * tilePx, y0 = ty * tilePx;
        int w = Math.Min(tilePx, fullPxW - x0), h = Math.Min(tilePx, fullPxH - y0);
        if (w <= 0 || h <= 0) { _requested.Remove(key); return; }
        double scale = _dipPerPoint * dpi;
        _ = RenderTileAsync(s, page, key, tx, ty, x0, y0, w, h, scale, dpi, uw, uh);
    }

    private async Task RenderTileAsync(DocumentSession s, int page, TileKey key, int tx, int ty, int x0, int y0, int w, int h, double scale, double dpi, double uw, double uh)
    {
        try
        {
            var tb = await PdfEngine.Instance.RenderRegionAsync(s.DocumentId, page, scale, x0, y0, w, h);
            if (_session != s || key.ZoomEpoch != _zoomEpoch || key.AnnotVersion != _annotVersion.GetValueOrDefault(page))
            {
                return;
            }
            if (tb.Width <= 0 || tb.Height <= 0) return;
            var bmp = BitmapSource.Create(tb.Width, tb.Height, 96, 96, PixelFormats.Bgr32, null, tb.Pixels, tb.Width * 4);
            bmp.Freeze();
            var entry = new TileEntry
            {
                Key = key,
                DestDip = new Rect(x0 / dpi, y0 / dpi, tb.Width / dpi, tb.Height / dpi),
                Image = bmp,
                PageUw = uw,
                PageUh = uh,
                ZoomEpoch = key.ZoomEpoch,
                AnnotVersion = key.AnnotVersion,
            };
            AddTile(entry);
            InvalidateVisual();
        }
        catch (Exception)
        {
            if (_renderErrorPages.Add(page))
                ErrorOccurred?.Invoke($"Page {page + 1} could not be rendered.");
        }
        finally
        {
            _requested.Remove(key);
        }
    }

    private void AddTile(TileEntry entry)
    {
        if (_tiles.TryGetValue(entry.Key, out var old)) { _lru.Remove(old); _tiles.Remove(entry.Key); }
        var node = new LinkedListNode<TileEntry>(entry);
        _lru.AddFirst(node);
        _tiles[entry.Key] = node;
        while (_lru.Count > MaxTiles)
        {
            var last = _lru.Last!;
            _lru.RemoveLast();
            _tiles.Remove(last.Value.Key);
        }
    }

    private void ClearAllTiles()
    {
        _tiles.Clear();
        _lru.Clear();
        _requested.Clear();
    }

    private void EvictPage(int page)
    {
        var node = _lru.First;
        while (node is not null)
        {
            var next = node.Next;
            if (node.Value.Key.Page == page)
            {
                _tiles.Remove(node.Value.Key);
                _lru.Remove(node);
            }
            node = next;
        }
    }

    private void OnPageMutated(int page)
    {
        if (page < 0)
        {
            ClearAllTiles();
            _annotVersion.Clear();
            _dataLoaded.Clear();
            }
        else
        {
            EvictPage(page);
            _annotVersion[page] = _annotVersion.GetValueOrDefault(page) + 1;
            _dataLoaded.Remove(page);
            _renderErrorPages.Remove(page);
        }
        _requested.Clear();
        // The annotation under the pointer may have changed (or vanished); refresh hover feedback next move.
        if (_hoverAnnotPage >= 0 || _hoverWidgetPage >= 0)
        {
            _hoverAnnotPage = -1; _hoverAnnotIndex = -1;
            _hoverWidgetPage = -1; _hoverWidgetIndex = -1;
        }
        if (page < 0 || page == _pinnedAnnotPage)
        {
            _pinnedAnnotPage = -1;
            _pinnedAnnotIndex = -1;
        }
        InvalidateVisual();
    }

    private void OnPagesChanged()
    {
        var s = _session;
        if (s is null) return;
        // While the new layout is being built the ScrollViewer still reports the old offset, and a
        // transient ScrollChanged would otherwise promote the wrong page into the session.
        ClearHistory();
        int targetPage = Math.Clamp(s.CurrentPage, 0, Math.Max(0, s.PageCount - 1));
        _suppressPageSync = true;
        try
        {
            CancelInteraction();
            ClearAllTiles();
            _annotVersion.Clear();
            _dataLoaded.Clear();
            _dataLoading.Clear();
            _renderErrorPages.Clear();
            _zoomEpoch++;
            _currentPage = targetPage;
            _dipPerPoint = _zoom * 96.0 / 72.0;
            if (_zoomMode != ZoomMode.Custom && _scroll is { ActualWidth: > 100, ActualHeight: > 100 })
            {
                _zoom = ComputeFitZoom(_zoomMode);
                _dipPerPoint = _zoom * 96.0 / 72.0;
                _zoomEpoch++;
                s.Zoom = _zoom;
            }
            RebuildLayout();
            UpdateLayout();
            _currentPage = targetPage;
            ScrollToPage(targetPage, alignTop: true);
        }
        finally { _suppressPageSync = false; }
        ZoomChanged?.Invoke(this, EventArgs.Empty);
        // The scroll offset applies asynchronously; ScrollChanged promotes the page from the final
        // offset. Calling UpdateCurrentPage here would read the stale offset and flip the page.
        InvalidateVisual();
    }

    // ------------------------------------------------------------------ lazy page data

    private void RequestPageData(int page)
    {
        if (_session is null || _dataLoaded.Contains(page) || _dataLoading.Contains(page)) return;
        _ = LoadPageDataAsync(page);
    }

    private async Task LoadPageDataAsync(int page)
    {
        if (!_dataLoading.Add(page)) return;
        var s = _session;
        try
        {
            if (s is null) return;
            await s.GetTextAsync(page);
            await s.GetLinksAsync(page);
            await s.GetAnnotationsAsync(page);
            if (_session == s)
            {
                _dataLoaded.Add(page);
                InvalidateVisual();
            }
        }
        catch { }
        finally { _dataLoading.Remove(page); }
    }

    // ------------------------------------------------------------------ text selection helpers

    private sealed record SelectionRange(int Page, int Start, int End);

    private static string ExtractText(PageText text, int start, int end)
    {
        var sb = new System.Text.StringBuilder();
        start = Math.Clamp(start, 0, text.Chars.Length - 1);
        end = Math.Clamp(end, start, text.Chars.Length - 1);
        for (int i = start; i <= end; i++)
        {
            var c = text.Chars[i];
            if (c.IsLineBreak)
            {
                if (sb.Length > 0 && sb[^1] != ' ' && sb[^1] != '\n') sb.Append(' ');
                continue;
            }
            sb.Append(c.AsString());
        }
        return sb.ToString().Trim();
    }

    /// <summary>Merges a character range into a few rectangles, one per visual line/fragment.</summary>
    public static List<PdfRect> BuildRangeRects(PageText text, int start, int end, double padX = 0.8, double padY = 0.5)
    {
        var rects = new List<PdfRect>();
        start = Math.Clamp(start, 0, text.Chars.Length - 1);
        end = Math.Clamp(end, start, text.Chars.Length - 1);
        if (text.Chars.Length == 0) return rects;
        for (int i = start; i <= end; i++)
        {
            var c = text.Chars[i];
            if (c.IsLineBreak) continue;
            if (c.Right - c.Left <= 0.01 || c.Bottom - c.Top <= 0.01) continue;
            var r = PdfRect.FromEdges(c.Left, c.Top, c.Right, c.Bottom).Inflate(padX, padY);
            if (rects.Count > 0)
            {
                var last = rects[^1];
                double h = Math.Max(1, Math.Min(last.Height, r.Height));
                double cyLast = last.Y + last.Height / 2, cy = r.Y + r.Height / 2;
                bool sameLine = Math.Abs(cyLast - cy) < h * 0.72;
                double gap = r.X - last.Right;
                double fontRef = Math.Max(c.FontSize, h * 0.85);
                if (sameLine && gap > -fontRef * 1.5 && gap < Math.Max(6, fontRef * 1.6) && r.X >= last.X - 2)
                {
                    rects[^1] = last.Union(r);
                    continue;
                }
            }
            rects.Add(r);
        }
        return rects;
    }

    private static bool IsWordChar(PageChar c)
    {
        if (c.IsWhitespace || c.IsLineBreak || c.Unicode <= 0) return false;
        if (c.Unicode == '\'' || c.Unicode == '\u2019' || c.Unicode == '-' || c.Unicode == '_') return true;
        string s;
        try { s = char.ConvertFromUtf32(c.Unicode); } catch { return false; }
        foreach (var ch in s) if (!char.IsLetterOrDigit(ch)) return false;
        return true;
    }

    private static bool IsSelectable(PageChar c) => !c.IsLineBreak && c.Right > c.Left && c.Bottom > c.Top;

    private static int HitTestChar(PageText text, PdfPoint pt)
    {
        int best = -1;
        double bestScore = double.MaxValue;
        for (int i = 0; i < text.Chars.Length; i++)
        {
            var c = text.Chars[i];
            if (!IsSelectable(c)) continue;
            double dx = pt.X < c.Left ? c.Left - pt.X : pt.X > c.Right ? pt.X - c.Right : 0;
            double dy = pt.Y < c.Top ? c.Top - pt.Y : pt.Y > c.Bottom ? pt.Y - c.Bottom : 0;
            double cx = (c.Left + c.Right) * 0.5, cy = (c.Top + c.Bottom) * 0.5;
            double score = dy * 12 + dx * 2.2;
            if (dy == 0) score += Math.Abs(pt.X - cx) * 0.25 + Math.Abs(pt.Y - cy) * 0.8;
            if (score < bestScore) { bestScore = score; best = i; }
        }
        return best;
    }

    private static (int Start, int End) WordAt(PageText text, int index)
    {
        if (index < 0 || index >= text.Chars.Length) return (index, index);
        if (!IsWordChar(text.Chars[index])) return (index, index);
        int a = index, b = index;
        while (a > 0 && IsWordChar(text.Chars[a - 1])) a--;
        while (b < text.Chars.Length - 1 && IsWordChar(text.Chars[b + 1])) b++;
        return (a, b);
    }

    private static (int Start, int End) LineAt(PageText text, int index)
    {
        if (index < 0 || index >= text.Chars.Length) return (index, index);
        double cy = (text.Chars[index].Top + text.Chars[index].Bottom) * 0.5;
        double h = Math.Max(1, text.Chars[index].Height);
        int a = index, b = index;
        while (a > 0 && !text.Chars[a - 1].IsLineBreak && Math.Abs((text.Chars[a - 1].Top + text.Chars[a - 1].Bottom) * 0.5 - cy) < h * 0.7) a--;
        while (b < text.Chars.Length - 1 && !text.Chars[b + 1].IsLineBreak && Math.Abs((text.Chars[b + 1].Top + text.Chars[b + 1].Bottom) * 0.5 - cy) < h * 0.7) b++;
        return (a, b);
    }

    // ------------------------------------------------------------------ hit testing helpers

    private bool TryHitLink(int page, PdfPoint pt, out LinkInfo? link)
    {
        link = null;
        if (_session is null || !_session.TryGetLinks(page, out var links)) return false;
        foreach (var l in links)
        {
            if (l.Rect.Inflate(1.2).Contains(pt.X, pt.Y)) { link = l; return true; }
        }
        return false;
    }

    private bool TryHitWidget(int page, PdfPoint pt, out AnnotationInfo widget)
    {
        widget = null!;
        if (_session is null || !_session.TryGetAnnotations(page, out var annots)) return false;
        for (int i = annots.Count - 1; i >= 0; i--)
        {
            var a = annots[i];
            if (a.Subtype != 20 /* widget */) continue;
            if (a.Rect.Inflate(1).Contains(pt.X, pt.Y)) { widget = a; return true; }
        }
        return false;
    }

    /// <summary>Notes and typewriter text boxes open for editing when clicked with the Select tool.</summary>
    private bool TryHitNote(int page, PdfPoint pt, out int index)
    {
        index = -1;
        if (_session is null || !_session.TryGetAnnotations(page, out var annots)) return false;
        for (int i = annots.Count - 1; i >= 0; i--)
        {
            var a = annots[i];
            // Replies are hidden bookkeeping annotations: they only live in the Comments panel.
            if (a.IsStamp || a.IsReply) continue;
            if (a.Subtype != 1 && a.Subtype != 3) continue;
            if (a.Rect.Inflate(2.5).Contains(pt.X, pt.Y)) { index = a.Index; return true; }
        }
        return false;
    }

    private bool TryHitUserAnnotation(int page, PdfPoint pt, out AnnotationInfo info)
    {
        info = null!;
        if (_session is null || !_session.TryGetAnnotations(page, out var annots)) return false;
        for (int i = annots.Count - 1; i >= 0; i--)
        {
            var a = annots[i];
            if (!DocumentSession.IsUserAnnotation(a) || a.IsReply) continue;
            if (a.Rect.Inflate(3).Contains(pt.X, pt.Y)) { info = a; return true; }
        }
        return false;
    }

    // ------------------------------------------------------------------ mouse input

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        var s = _session;
        if (s is null) return;

        if (e.ChangedButton == MouseButton.Middle)
        {
            BeginPan(e);
            e.Handled = true;
            return;
        }
        if (e.ChangedButton != MouseButton.Left) return;

        var doc = e.GetPosition(this);
        bool onPage = TryDocToPage(doc, out int page, out Point unrotDip);
        var pt = onPage ? new PdfPoint(unrotDip.X / _dipPerPoint, unrotDip.Y / _dipPerPoint) : default;

        if (ActiveTool == ToolKind.MarqueeZoom && !SpaceHeld)
        {
            _marqueeDragging = true;
            _marqueeStartDoc = doc;
            _marqueeEndDoc = doc;
            _marqueeStartPage = onPage ? page : -1;
            CaptureMouse();
            e.Handled = true;
            return;
        }

        // The Hand tool still lets you click links and form fields; drag anywhere else to pan.
        if (SpaceHeld || (ActiveTool == ToolKind.Hand && !(onPage && (TryHitWidget(page, pt, out _) || TryHitLink(page, pt, out _)))))
        {
            BeginPan(e);
            e.Handled = true;
            return;
        }
        if (!onPage)
        {
            if (ActiveTool == ToolKind.Select) ClearSelection();
            return;
        }

        switch (ActiveTool)
        {
            case ToolKind.Select:
                HandleSelectDown(e, s, page, pt, doc);
                break;
            case ToolKind.Hand:
                if (TryHitWidget(page, pt, out var handWidget))
                {
                    _pendingWidgetPage = page;
                    _pendingWidgetIndex = handWidget.Index;
                    CaptureMouse();
                }
                else if (TryHitLink(page, pt, out var handLink))
                {
                    _pendingLink = handLink;
                    _pendingLinkPage = page;
                    CaptureMouse();
                }
                break;
            case ToolKind.Highlight:
            case ToolKind.Underline:
            case ToolKind.Strikeout:
                if (!EnsureCanAnnotate(s)) return;
                if (!s.TryGetText(page, out var text)) { RequestPageData(page); return; }
                int idx = HitTestChar(text, pt);
                if (idx < 0) return;
                _markupTool = ActiveTool;
                _markupColor = ToColor(MarkupColor);
                _markupPage = page;
                _markupAnchor = idx;
                _markupFocus = idx;
                _markupDragging = false;
                _dragStartDoc = doc;
                CaptureMouse();
                break;
            case ToolKind.Ink:
                if (!EnsureCanAnnotate(s)) return;
                _inkPage = page;
                _inkPoints.Clear();
                _inkPoints.Add(pt);
                _inking = true;
                CaptureMouse();
                InvalidateVisual();
                break;
            case ToolKind.Note:
                if (!EnsureCanAnnotate(s)) return;
                double nx = Math.Clamp(pt.X, 1, Math.Max(1, s.Info.Pages[page].Width - 21));
                double ny = Math.Clamp(pt.Y, 1, Math.Max(1, s.Info.Pages[page].Height - 21));
                NoteCreateRequested?.Invoke(page, new PdfPoint(nx, ny));
                break;
            case ToolKind.Erase:
                if (!EnsureCanAnnotate(s)) return;
                _ = EraseAtAsync(s, page, pt);
                break;
            case ToolKind.Typewriter:
            case ToolKind.Stamp:
            case ToolKind.Redact:
            case ToolKind.FormField:
                if (!EnsureCanAnnotate(s)) return;
                _boxTool = ActiveTool;
                _boxPage = page;
                _boxStart = pt;
                _boxEnd = pt;
                _boxDragging = false;
                CaptureMouse();
                break;
            case ToolKind.Form:
                if (TryHitWidget(page, pt, out var formWidget))
                {
                    _pendingWidgetPage = page;
                    _pendingWidgetIndex = formWidget.Index;
                    CaptureMouse();
                }
                break;
            case ToolKind.Signature:
                if (!EnsureCanAnnotate(s)) return;
                if (_pendingSignature is null)
                {
                    ErrorOccurred?.Invoke("Choose a signature from Fill & Sign first.");
                    return;
                }
                _boxTool = ActiveTool;
                _boxPage = page;
                _boxStart = pt;
                _boxEnd = pt;
                _boxDragging = false;
                CaptureMouse();
                break;
        }
    }

    private static Color ToColor(AnnotationColor c) => Color.FromRgb(c.R, c.G, c.B);

    private bool EnsureCanAnnotate(DocumentSession s)
    {
        if (s.CanAnnotate) return true;
        ErrorOccurred?.Invoke("This document's security settings do not allow adding annotations.");
        return false;
    }

    private void HandleSelectDown(MouseButtonEventArgs e, DocumentSession s, int page, PdfPoint pt, Point doc)
    {
        if (TryHitWidget(page, pt, out var widget))
        {
            _pendingWidgetPage = page;
            _pendingWidgetIndex = widget.Index;
            _pendingLink = null;
            _pendingNoteIndex = -1;
            CaptureMouse();
            return;
        }
        if (TryHitNote(page, pt, out int noteIdx))
        {
            _pendingNotePage = page;
            _pendingNoteIndex = noteIdx;
            _pendingLink = null;
            CaptureMouse();
            return;
        }
        if (TryHitLink(page, pt, out var link))
        {
            _pendingLink = link;
            _pendingLinkPage = page;
            _pendingNoteIndex = -1;
            CaptureMouse();
            return;
        }
        bool wasShift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 && _selection is { } prior && prior.Page == page;
        if (!wasShift) ClearSelection();
        if (!s.TryGetText(page, out var text)) { RequestPageData(page); return; }
        int idx = HitTestChar(text, pt);
        if (idx < 0) return;

        _selectPage = page;
        _dragStartDoc = doc;
        _selectDragging = false;
        _selectKeepOnUp = false;
        if (e.ClickCount >= 3)
        {
            var (a, b) = LineAt(text, idx);
            SetSelection(page, a, b);
            _selectKeepOnUp = true;
            return;
        }
        if (e.ClickCount == 2)
        {
            var (a, b) = WordAt(text, idx);
            SetSelection(page, a, b);
            _selectKeepOnUp = true;
            return;
        }
        if (wasShift)
        {
            var old = _selection!;
            int a = Math.Min(old.Start, idx), b = Math.Max(old.End, idx);
            if (idx < old.Start) { a = idx; b = old.End; }
            else if (idx > old.End) { a = old.Start; b = idx; }
            SetSelection(page, a, b);
            _selectAnchor = idx < old.Start ? old.End : old.Start;
            _selectKeepOnUp = true;
        }
        else
        {
            _selectAnchor = idx;
            _selectFocus = idx;
        }
        CaptureMouse();
    }

    private void SetSelection(int page, int start, int end)
    {
        _selection = new SelectionRange(page, Math.Min(start, end), Math.Max(start, end));
        InvalidateVisual();
    }

    private void BeginPan(MouseButtonEventArgs e)
    {
        if (_scroll is null) return;
        _panning = true;
        _panStart = e.GetPosition(_scroll);
        _panStartH = _scroll.HorizontalOffset;
        _panStartV = _scroll.VerticalOffset;
        CaptureMouse();
        Cursor = Cursors.SizeAll;
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var s = _session;
        if (s is null) return;
        var winPos = e.GetPosition(this);

        if (_marqueeDragging && e.LeftButton == MouseButtonState.Pressed)
        {
            _marqueeEndDoc = winPos;
            InvalidateVisual();
            return;
        }

        if (_panning && _scroll is not null)
        {
            var cur = e.GetPosition(_scroll);
            _scroll.ScrollToHorizontalOffset(Math.Max(0, _panStartH - (cur.X - _panStart.X)));
            _scroll.ScrollToVerticalOffset(Math.Max(0, _panStartV - (cur.Y - _panStart.Y)));
            return;
        }

        if (_selectPage >= 0 && !_selectKeepOnUp && e.LeftButton == MouseButtonState.Pressed)
        {
            if (!_selectDragging && (Math.Abs(winPos.X - _dragStartDoc.X) > 3 || Math.Abs(winPos.Y - _dragStartDoc.Y) > 3)) _selectDragging = true;
            if (_selectDragging && s.TryGetText(_selectPage, out var text))
            {
                var pt = DocToClampedPagePoint(_selectPage, winPos);
                int idx = HitTestChar(text, new PdfPoint(pt.X, pt.Y));
                if (idx >= 0)
                {
                    _selectFocus = idx;
                    SetSelection(_selectPage, _selectAnchor, _selectFocus);
                }
            }
            return;
        }
        if (_selectKeepOnUp) return;

        if (_markupPage >= 0 && e.LeftButton == MouseButtonState.Pressed)
        {
            if (!_markupDragging && (Math.Abs(winPos.X - _dragStartDoc.X) > 4 || Math.Abs(winPos.Y - _dragStartDoc.Y) > 4)) _markupDragging = true;
            if (_markupDragging && s.TryGetText(_markupPage, out var text))
            {
                var pt = DocToClampedPagePoint(_markupPage, winPos);
                int idx = HitTestChar(text, new PdfPoint(pt.X, pt.Y));
                if (idx >= 0)
                {
                    _markupFocus = idx;
                    InvalidateVisual();
                }
            }
            return;
        }

        if (_inking && e.LeftButton == MouseButtonState.Pressed && _inkPage >= 0)
        {
            var pt = DocToClampedPagePoint(_inkPage, winPos);
            var last = _inkPoints[^1];
            double dx = pt.X - last.X, dy = pt.Y - last.Y;
            if (dx * dx + dy * dy > 0.36) // ~0.6pt sampling distance
            {
                _inkPoints.Add(pt);
                InvalidateVisual();
            }
            return;
        }

        if (_boxPage >= 0 && e.LeftButton == MouseButtonState.Pressed)
        {
            var pt = DocToClampedPagePoint(_boxPage, winPos);
            if (!_boxDragging && (Math.Abs(pt.X - _boxStart.X) * _dipPerPoint > 4 || Math.Abs(pt.Y - _boxStart.Y) * _dipPerPoint > 4))
                _boxDragging = true;
            if (_boxDragging)
            {
                _boxEnd = pt;
                InvalidateVisual();
            }
            return;
        }

        // Hover feedback.
        UpdateHover(winPos, s);
    }

    private void UpdateHover(Point doc, DocumentSession s)
    {
        int newLinkPage = -1, newNotePage = -1, newNoteIndex = -1, newWidgetPage = -1, newWidgetIndex = -1;
        LinkInfo? newLink = null;
        if (_boxPage < 0 && _pendingLink is null && _pendingNoteIndex < 0 && _pendingWidgetIndex < 0 && TryDocToPage(doc, out int page, out Point unrot))
        {
            var pt = new PdfPoint(unrot.X / _dipPerPoint, unrot.Y / _dipPerPoint);
            if (ActiveTool == ToolKind.Select)
            {
                if (TryHitWidget(page, pt, out var w)) { newWidgetPage = page; newWidgetIndex = w.Index; }
                else if (TryHitNote(page, pt, out int ni)) { newNotePage = page; newNoteIndex = ni; }
                else if (TryHitUserAnnotation(page, pt, out var ua)) { newNotePage = page; newNoteIndex = ua.Index; }
                else if (TryHitLink(page, pt, out var l)) { newLinkPage = page; newLink = l; }
            }
            else if (ActiveTool == ToolKind.Hand)
            {
                if (TryHitWidget(page, pt, out var w)) { newWidgetPage = page; newWidgetIndex = w.Index; }
                else if (TryHitLink(page, pt, out var l)) { newLinkPage = page; newLink = l; }
            }
            else if (ActiveTool == ToolKind.Form)
            {
                if (TryHitWidget(page, pt, out var w)) { newWidgetPage = page; newWidgetIndex = w.Index; }
            }
            else if (ActiveTool == ToolKind.Erase)
            {
                if (TryHitUserAnnotation(page, pt, out var ua)) { newNotePage = page; newNoteIndex = ua.Index; }
            }
        }
        if (newLinkPage != _hoverLinkPage || !Equals(newLink, _hoverLink)
            || newNotePage != _hoverAnnotPage || newNoteIndex != _hoverAnnotIndex
            || newWidgetPage != _hoverWidgetPage || newWidgetIndex != _hoverWidgetIndex)
        {
            _hoverLinkPage = newLinkPage; _hoverLink = newLink;
            _hoverAnnotPage = newNotePage; _hoverAnnotIndex = newNoteIndex;
            _hoverWidgetPage = newWidgetPage; _hoverWidgetIndex = newWidgetIndex;
            InvalidateVisual();
        }
        UpdateCursor();
    }

    private void UpdateCursor()
    {
        Cursor desired;
        if (_panning) desired = Cursors.SizeAll;
        else if (SpaceHeld) desired = Cursors.Hand;
        else if (_hoverLink is not null || _hoverAnnotIndex >= 0 || _hoverWidgetIndex >= 0) desired = Cursors.Hand;
        else
        {
            desired = ActiveTool switch
            {
                ToolKind.Hand => Cursors.Hand,
                ToolKind.Select => Cursors.IBeam,
                ToolKind.Ink => Cursors.Pen,
                ToolKind.Note => Cursors.Cross,
                ToolKind.Erase => Cursors.Cross,
                ToolKind.Typewriter => Cursors.IBeam,
                ToolKind.Stamp => Cursors.Cross,
                ToolKind.Form => Cursors.Arrow,
                ToolKind.Redact => Cursors.Cross,
                ToolKind.FormField => Cursors.Cross,
                ToolKind.MarqueeZoom => Cursors.Cross,
                ToolKind.Signature => Cursors.Cross,
                _ => Cursors.IBeam,
            };
        }
        if (!ReferenceEquals(Cursor, desired)) Cursor = desired;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        var s = _session;
        if (s is null) { ReleaseMouseCapture(); return; }

        if (_marqueeDragging)
        {
            var start = _marqueeStartDoc;
            var end = e.GetPosition(this);
            int startPage = _marqueeStartPage;
            _marqueeDragging = false;
            _marqueeStartPage = -1;
            ReleaseMouseCapture();
            InvalidateVisual();
            ApplyMarqueeZoom(start, end, startPage);
            return;
        }

        if (_panning)
        {
            _panning = false;
            ReleaseMouseCapture();
            UpdateCursor();
            return;
        }

        if (_pendingLink is not null && _pendingLinkPage >= 0)
        {
            var link = _pendingLink;
            _pendingLink = null; _pendingLinkPage = -1;
            ReleaseMouseCapture();
            LinkActivated?.Invoke(link);
            return;
        }
        if (_pendingNoteIndex >= 0 && _pendingNotePage >= 0)
        {
            int p = _pendingNotePage, idx = _pendingNoteIndex;
            _pendingNotePage = -1; _pendingNoteIndex = -1;
            ReleaseMouseCapture();
            AnnotationInfo? info = null;
            if (s.TryGetAnnotations(p, out var anns)) info = anns.FirstOrDefault(a => a.Index == idx);
            if (info?.Subtype == 3) FreeTextActivated?.Invoke(p, idx);
            else NoteActivated?.Invoke(p, idx);
            return;
        }
        if (_pendingWidgetIndex >= 0 && _pendingWidgetPage >= 0)
        {
            int p = _pendingWidgetPage, idx = _pendingWidgetIndex;
            _pendingWidgetPage = -1; _pendingWidgetIndex = -1;
            ReleaseMouseCapture();
            _ = ActivateWidgetAsync(s, p, idx);
            return;
        }
        if (_boxPage >= 0)
        {
            int page = _boxPage;
            var tool = _boxTool;
            bool dragged = _boxDragging;
            var start = _boxStart;
            var end = _boxEnd;
            _boxPage = -1; _boxDragging = false;
            ReleaseMouseCapture();
            InvalidateVisual();
            var rect = ComputeBoxRect(s, page, tool, start, end, dragged);
            if (rect is { } box)
            {
                if (tool == ToolKind.Typewriter) FreeTextCreateRequested?.Invoke(page, box);
                else if (tool == ToolKind.Signature) SignatureCreateRequested?.Invoke(page, box);
                else if (tool == ToolKind.Redact) RedactionRequested?.Invoke(page, box);
                else if (tool == ToolKind.FormField) FormFieldRequested?.Invoke(page, box);
                else StampCreateRequested?.Invoke(page, box);
            }
            return;
        }

        if (_selectPage >= 0)
        {
            int page = _selectPage;
            bool dragged = _selectDragging, keep = _selectKeepOnUp;
            _selectPage = -1; _selectDragging = false; _selectKeepOnUp = false;
            ReleaseMouseCapture();
            if (dragged && s.TryGetText(page, out _))
            {
                SetSelection(page, _selectAnchor, _selectFocus);
            }
            else if (!keep)
            {
                ClearSelection();
            }
            return;
        }

        if (_markupPage >= 0)
        {
            int page = _markupPage;
            bool dragged = _markupDragging;
            int a = Math.Min(_markupAnchor, _markupFocus), b = Math.Max(_markupAnchor, _markupFocus);
            _markupPage = -1; _markupDragging = false;
            ReleaseMouseCapture();
            InvalidateVisual();
            if (dragged && a >= 0 && b > a && s.TryGetText(page, out var text))
            {
                var rects = BuildRangeRects(text, a, b, 0.8, 0.5);
                if (rects.Count > 0)
                {
                    int subtype = _markupTool switch { ToolKind.Underline => 10, ToolKind.Strikeout => 11, _ => 9 };
                    _ = AddMarkupAsync(s, page, subtype, _markupColor, rects);
                }
            }
            else if (a == b && dragged && s.TryGetText(page, out var t2))
            {
                // A short drag inside one character should still mark that character.
                int maxI = Math.Max(a, _markupFocus);
                var rects = BuildRangeRects(t2, a, Math.Max(b, a), 0.8, 0.5);
                if (rects.Count > 0)
                {
                    int subtype = _markupTool switch { ToolKind.Underline => 10, ToolKind.Strikeout => 11, _ => 9 };
                    _ = AddMarkupAsync(s, page, subtype, _markupColor, rects);
                }
            }
            return;
        }

        if (_inking)
        {
            int page = _inkPage;
            _inkPage = -1; _inking = false;
            var pts = new List<PdfPoint>(_inkPoints);
            _inkPoints.Clear();
            ReleaseMouseCapture();
            InvalidateVisual();
            if (pts.Count >= 2)
                _ = AddInkAsync(s, page, InkColor, InkWidth, pts);
            return;
        }

        ReleaseMouseCapture();
    }

    private PdfRect? ComputeBoxRect(DocumentSession s, int page, ToolKind tool, PdfPoint start, PdfPoint end, bool dragged)
    {
        if (page < 0 || page >= s.PageCount) return null;
        var info = s.Info.Pages[page];
        double pw = Math.Max(20, info.Width - 4), ph = Math.Max(16, info.Height - 4);
        double x, y, w, h;
        if (dragged)
        {
            var r = PdfRect.FromPoints(start.X, start.Y, end.X, end.Y);
            x = r.X; y = r.Y; w = r.Width; h = r.Height;
            double minW = tool == ToolKind.Typewriter ? 60 : tool == ToolKind.Signature ? 46
                : tool == ToolKind.Redact ? 10 : tool == ToolKind.FormField ? 24 : 110;
            double minH = tool == ToolKind.Typewriter ? 26 : tool == ToolKind.Signature ? 20
                : tool == ToolKind.Redact ? 8 : tool == ToolKind.FormField ? 16 : 40;
            if (w < minW) w = minW;
            if (h < minH) h = minH;
        }
        else if (tool == ToolKind.Signature)
        {
            // A plain click drops a signature at a comfortable default height, keeping the profile's proportions.
            double aspect = Math.Clamp(_pendingSignature?.Aspect ?? 2.2, 0.2, 10.0);
            h = 46;
            w = Math.Clamp(h * aspect, 24, Math.Min(260, pw));
            h = w / aspect;
            x = start.X;
            y = start.Y;
        }
        else
        {
            w = tool == ToolKind.Typewriter ? 220 : tool == ToolKind.Redact ? 120 : tool == ToolKind.FormField ? 170 : 150;
            h = tool == ToolKind.Typewriter ? 44 : tool == ToolKind.Redact ? 20 : tool == ToolKind.FormField ? 24 : 48;
            x = start.X;
            y = start.Y;
        }
        w = Math.Min(w, pw);
        h = Math.Min(h, ph);
        x = Math.Clamp(x, 2, Math.Max(2, pw - w));
        y = Math.Clamp(y, 2, Math.Max(2, ph - h));
        return new PdfRect(x, y, w, h);
    }

    private async Task ActivateWidgetAsync(DocumentSession s, int page, int index)
    {
        try
        {
            // Widgets that are not AcroForm fields (plain Link annotations etc.) have no field handle.
            var info = await s.GetFormFieldAsync(page, index);
            if (info is not null) FormFieldActivated?.Invoke(page, index, info);
        }
        catch (Exception ex) { ErrorOccurred?.Invoke("Could not read the form field: " + ex.Message); }
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        var s = _session;
        if (s is null || AnnotationMenuFactory is null) return;
        if (!TryDocToPage(e.GetPosition(this), out int page, out Point unrot)) return;
        var pt = new PdfPoint(unrot.X / _dipPerPoint, unrot.Y / _dipPerPoint);
        if (TryHitWidget(page, pt, out _)) return; // form widgets behave normally on right click too
        AnnotationInfo? target = null;
        if (TryHitNote(page, pt, out int ni))
        {
            if (s.TryGetAnnotations(page, out var list)) target = list.FirstOrDefault(a => a.Index == ni);
        }
        else if (TryHitUserAnnotation(page, pt, out var ua)) target = ua;
        if (target is null) return;
        var menu = AnnotationMenuFactory(page, target.Index);
        if (menu is null) return;
        _annotMenu = menu;
        menu.PlacementTarget = this;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private async Task AddMarkupAsync(DocumentSession s, int page, int subtype, Color color, List<PdfRect> rects)
    {
        try
        {
            await s.AddMarkupAsync(page, subtype, new AnnotationColor(color.R, color.G, color.B), rects);
        }
        catch (Exception ex) { ErrorOccurred?.Invoke("Could not add annotation: " + ex.Message); }
    }

    private async Task AddInkAsync(DocumentSession s, int page, AnnotationColor color, float width, List<PdfPoint> pts)
    {
        try
        {
            await s.AddInkAsync(page, color, width, new IReadOnlyList<PdfPoint>[] { pts });
        }
        catch (Exception ex) { ErrorOccurred?.Invoke("Could not add ink: " + ex.Message); }
    }

    private async Task EraseAtAsync(DocumentSession s, int page, PdfPoint pt)
    {
        try
        {
            var annots = await s.GetAnnotationsAsync(page);
            for (int i = annots.Count - 1; i >= 0; i--)
            {
                var a = annots[i];
                if (!DocumentSession.IsUserAnnotation(a) || a.IsReply) continue;
                if (!a.Rect.Inflate(3).Contains(pt.X, pt.Y)) continue;
                await s.RemoveAnnotationAsync(page, a.Index);
                return;
            }
        }
        catch (Exception ex) { ErrorOccurred?.Invoke("Could not erase annotation: " + ex.Message); }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverLink is not null || _hoverAnnotIndex >= 0 || _hoverWidgetIndex >= 0)
        {
            _hoverLink = null; _hoverLinkPage = -1; _hoverAnnotIndex = -1; _hoverAnnotPage = -1;
            _hoverWidgetIndex = -1; _hoverWidgetPage = -1;
            InvalidateVisual();
        }
        UpdateCursor();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && _session is not null && _scroll is not null)
        {
            double factor = e.Delta > 0 ? 1.1 : 1.0 / 1.1;
            double target = Math.Clamp(_zoom * factor, 0.25, 5.0);
            var mouseInScroll = e.GetPosition(_scroll);
            var mouseDoc = new Point(_scroll.HorizontalOffset + mouseInScroll.X, _scroll.VerticalOffset + mouseInScroll.Y);
            int anchorPage = -1;
            Point norm = default;
            if (TryDocToPage(mouseDoc, out int p, out Point unrot))
            {
                anchorPage = p;
                norm = new Point(unrot.X / _dipPerPoint, unrot.Y / _dipPerPoint);
            }
            ApplyZoom(target, ZoomMode.Custom);
            if (anchorPage >= 0 && anchorPage < _pageTop.Length)
            {
                var nd = PagePointToDoc(anchorPage, norm.X, norm.Y);
                _scroll.ScrollToHorizontalOffset(Math.Max(0, nd.X - mouseInScroll.X));
                _scroll.ScrollToVerticalOffset(Math.Max(0, nd.Y - mouseInScroll.Y));
            }
            InvalidateVisual();
            e.Handled = true;
            return;
        }
        base.OnMouseWheel(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_scroll is null || _session is null) return;
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0)
        {
            double vh = _scroll.ViewportHeight, vw = _scroll.ViewportWidth;
            switch (e.Key)
            {
                case Key.PageDown: _scroll.ScrollToVerticalOffset(_scroll.VerticalOffset + vh * 0.9); e.Handled = true; break;
                case Key.PageUp: _scroll.ScrollToVerticalOffset(Math.Max(0, _scroll.VerticalOffset - vh * 0.9)); e.Handled = true; break;
                case Key.Down: _scroll.ScrollToVerticalOffset(_scroll.VerticalOffset + 48); e.Handled = true; break;
                case Key.Up: _scroll.ScrollToVerticalOffset(Math.Max(0, _scroll.VerticalOffset - 48)); e.Handled = true; break;
                case Key.Right: _scroll.ScrollToHorizontalOffset(_scroll.HorizontalOffset + 48); e.Handled = true; break;
                case Key.Left: _scroll.ScrollToHorizontalOffset(Math.Max(0, _scroll.HorizontalOffset - 48)); e.Handled = true; break;
                case Key.Home: _scroll.ScrollToVerticalOffset(0); e.Handled = true; break;
                case Key.End: _scroll.ScrollToVerticalOffset(Math.Max(0, _docHeight - vh)); e.Handled = true; break;
            }
        }
        else if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && e.Key == Key.Home)
        {
            _scroll.ScrollToVerticalOffset(0); e.Handled = true;
        }
        else if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && e.Key == Key.End)
        {
            _scroll.ScrollToVerticalOffset(Math.Max(0, _docHeight - _scroll.ViewportHeight)); e.Handled = true;
        }
    }

    private void CancelInteraction()
    {
        _selectPage = -1; _selectDragging = false; _selectKeepOnUp = false;
        _markupPage = -1; _markupDragging = false;
        _inking = false; _inkPage = -1; _inkPoints.Clear();
        _pendingLink = null; _pendingLinkPage = -1;
        _pendingNoteIndex = -1; _pendingNotePage = -1;
        _pendingWidgetPage = -1; _pendingWidgetIndex = -1;
        _boxPage = -1; _boxDragging = false;
        _hoverLink = null; _hoverLinkPage = -1; _hoverAnnotIndex = -1; _hoverAnnotPage = -1;
        _hoverWidgetPage = -1; _hoverWidgetIndex = -1;
        _panning = false;
        _marqueeDragging = false;
        _marqueeStartPage = -1;
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (_annotMenu is { IsOpen: true }) _annotMenu.IsOpen = false;
        InvalidateVisual();
    }

    private void ClearInteraction()
    {
        _selection = null;
        CancelInteraction();
    }
}
