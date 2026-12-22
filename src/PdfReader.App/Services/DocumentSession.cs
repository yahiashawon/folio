using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using PdfReader.App.Models;
using PdfReader.Core.Pdf;

namespace PdfReader.App.Services;

/// <summary>All per-tab state: the open document, view settings, lazy page data caches and annotation history.</summary>
public sealed class DocumentSession : INotifyPropertyChanged
{
    private readonly PdfEngine _engine = PdfEngine.Instance;
    private readonly Dictionary<int, PageText> _texts = new();
    private readonly Dictionary<int, IReadOnlyList<AnnotationInfo>> _annotations = new();
    private readonly Dictionary<int, IReadOnlyList<LinkInfo>> _links = new();
    private readonly List<IAnnotationOp> _undo = new();
    private readonly List<IAnnotationOp> _redo = new();

    private double _zoom = 1.0;
    private ZoomMode _zoomMode = ZoomMode.FitWidth;
    private int _currentPage;
    private int _viewRotation;
    private bool _isDirty;

    public DocumentSession(DocumentInfo info, string? password)
    {
        Info = info;
        Password = password;
        _zoomMode = Enum.TryParse<ZoomMode>(AppState.Current.Settings.DefaultZoomMode, true, out var zm) ? zm : ZoomMode.FitWidth;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>Raised after annotations on a page changed; the page index is the affected page (-1 clears everything).</summary>
    public event Action<int>? PageMutated;
    /// <summary>Raised after pages were inserted, deleted, moved or rotated so the shell and canvas can rebuild.</summary>
    public event Action? PagesChanged;

    public DocumentInfo Info { get; private set; }
    public long DocumentId => Info.Id;
    public string? Password { get; private set; }
    public string FilePath => Info.FilePath;
    public string FileName => Info.FileName;
    public int PageCount => Info.PageCount;
    public bool CanAnnotate => Info.CanAnnotate;
    public bool IsRestricted => Info.IsRestricted;
    public string Author
    {
        get
        {
            var name = Environment.UserName;
            return string.IsNullOrWhiteSpace(name) ? "Folio" : name;
        }
    }

    public double Zoom { get => _zoom; set => SetField(ref _zoom, Math.Clamp(value, 0.25, 5.0)); }
    public ZoomMode ZoomMode { get => _zoomMode; set => SetField(ref _zoomMode, value); }
    public int CurrentPage { get => _currentPage; set => SetField(ref _currentPage, Math.Clamp(value, 0, Math.Max(0, PageCount - 1))); }
    /// <summary>Clockwise view rotation in quarter turns (0..3). Does not modify the document.</summary>
    public int ViewRotation { get => _viewRotation; set => SetField(ref _viewRotation, ((value % 4) + 4) % 4); }
    public bool IsDirty { get => _isDirty; private set => SetField(ref _isDirty, value); }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public string DisplayTitle
    {
        get
        {
            var t = Info.Metadata.Title;
            if (!string.IsNullOrWhiteSpace(t)) return t.Trim();
            return FileName;
        }
    }

    // ------------------------------------------------------------------ lazy per-page data

    public async Task<PageText> GetTextAsync(int page)
    {
        if (_texts.TryGetValue(page, out var cached)) return cached;
        var text = await _engine.GetPageTextAsync(DocumentId, page);
        _texts[page] = text;
        return text;
    }

    public async Task<IReadOnlyList<LinkInfo>> GetLinksAsync(int page)
    {
        if (_links.TryGetValue(page, out var cached)) return cached;
        var links = await _engine.GetLinksAsync(DocumentId, page);
        _links[page] = links;
        return links;
    }

    public bool TryGetLinks(int page, out IReadOnlyList<LinkInfo> links)
        => _links.TryGetValue(page, out links!);

    public bool TryGetText(int page, out PageText text)
        => _texts.TryGetValue(page, out text!);

    public async Task<IReadOnlyList<AnnotationInfo>> GetAnnotationsAsync(int page, bool force = false)
    {
        if (!force && _annotations.TryGetValue(page, out var cached)) return cached;
        var list = await _engine.GetAnnotationsAsync(DocumentId, page);
        _annotations[page] = list;
        return list;
    }

    public bool TryGetAnnotations(int page, out IReadOnlyList<AnnotationInfo> list)
        => _annotations.TryGetValue(page, out list!);

    public static bool IsUserAnnotation(AnnotationInfo a)
        => a.Subtype is 1 or 3 or 9 or 10 or 11 or 12 or 15;

    // ------------------------------------------------------------------ annotation mutations

    public async Task<int> AddMarkupAsync(int page, int subtype, AnnotationColor color, IReadOnlyList<PdfRect> rects, string? contents = null, string? subject = null)
    {
        EnsureCanAnnotate();
        var op = new AddMarkupOp(page, subtype, color, rects.ToArray(), contents, subject);
        await op.ExecuteAsync(this);
        PushNew(op);
        AfterMutation(page);
        return op.Index;
    }

    public async Task<int> AddInkAsync(int page, AnnotationColor color, float width, IReadOnlyList<IReadOnlyList<PdfPoint>> strokes)
    {
        EnsureCanAnnotate();
        var op = new AddInkOp(page, color, width, strokes.Select(s => s.ToArray()).ToArray());
        await op.ExecuteAsync(this);
        PushNew(op);
        AfterMutation(page);
        return op.Index;
    }

    public async Task<int> AddNoteAsync(int page, double x, double y, AnnotationColor color, string contents)
    {
        EnsureCanAnnotate();
        var op = new AddNoteOp(page, x, y, color, contents, "Note");
        await op.ExecuteAsync(this);
        PushNew(op);
        AfterMutation(page);
        return op.Index;
    }

    /// <summary>Adds a typewriter (FreeText) annotation inside a page-space rectangle. Returns the new annotation index.</summary>
    public async Task<int> AddFreeTextAsync(int page, PdfRect rect, AnnotationColor color, double fontSize, string contents)
    {
        EnsureCanAnnotate();
        var op = new AddFreeTextOp(page, rect, color, fontSize, contents);
        await op.ExecuteAsync(this);
        PushNew(op);
        AfterMutation(page);
        return op.Index;
    }

    /// <summary>Places a standard stamp. A stamp is a pair of annotations (an ink frame and a FreeText label); returns the label index.</summary>
    public async Task<int> AddStampAsync(int page, PdfRect rect, string stampName)
    {
        EnsureCanAnnotate();
        var before = await GetAnnotationsAsync(page);
        var op = new AddStampOp(page, rect, stampName, before.Count);
        await op.ExecuteAsync(this);
        PushNew(op);
        AfterMutation(page);
        return op.Index;
    }

    /// <summary>
    /// Adds a comment reply to the thread rooted at <paramref name="parentIndex"/>. Replies are hidden Text
    /// annotations linked to their parent by reference, so they never clutter the page canvas.
    /// </summary>
    public async Task<int> AddReplyAsync(int page, int parentIndex, string contents)
    {
        EnsureCanAnnotate();
        var list = await GetAnnotationsAsync(page);
        var parent = list.FirstOrDefault(a => a.Index == parentIndex);
        if (parent is null) throw new PdfException("The comment you are replying to no longer exists.");
        if (parent.IsStamp || parent.IsSignature || !IsUserAnnotation(parent))
            throw new PdfException("Replies can only be attached to comments.");
        string parentRef = parent.Ref;
        if (string.IsNullOrWhiteSpace(parentRef))
        {
            // Older notes may predate reference ids; assign one so replies can point at it.
            parentRef = await _engine.EnsureAnnotNameAsync(DocumentId, page, parentIndex);
            _annotations.Remove(page);
        }
        var op = new AddReplyOp(page, parentRef, parent.Rect.X, parent.Rect.Y,
            new AnnotationColor(parent.R, parent.G, parent.B), contents);
        await op.ExecuteAsync(this);
        PushNew(op);
        AfterMutation(page);
        return op.Index;
    }

    /// <summary>Sets a comment's review status (None, Accepted, Rejected, Completed or Cancelled). Returns the stored status.</summary>
    public async Task<string> SetAnnotationStatusAsync(int page, int index, string state)
    {
        EnsureCanAnnotate();
        string normalized = PdfEngine.ReviewStates.FirstOrDefault(s => string.Equals(s, state, StringComparison.OrdinalIgnoreCase)) ?? "None";
        var list = await GetAnnotationsAsync(page);
        var info = list.FirstOrDefault(a => a.Index == index);
        if (info is null) throw new PdfException("That annotation no longer exists.");
        if (!IsUserAnnotation(info) || info.IsStamp || info.IsSignature) throw new PdfException("Only comments can have a review status.");
        string oldState = info.ReviewState;
        if (string.Equals(oldState, normalized, StringComparison.OrdinalIgnoreCase)) return normalized;
        var op = new SetStatusOp(page, index, oldState, normalized);
        await op.ExecuteAsync(this);
        PushNew(op);
        AfterMutation(page);
        return normalized;
    }

    /// <summary>
    /// Places a saved signature (drawn ink, not a cryptographic signature) inside a page-space rectangle.
    /// The ink annotation carries the subject "Signature" so it is drawn but not treated as a sketch.
    /// </summary>
    public async Task<int> AddSignatureAsync(int page, PdfRect rect, SignatureProfile profile)
    {
        EnsureCanAnnotate();
        if (profile is null || profile.Strokes.Count == 0) throw new PdfException("That signature is empty.");
        if (rect.Width < 6 || rect.Height < 6) throw new PdfException("The signature area is too small.");
        var strokes = SignatureGeometry.Place(profile, rect);
        if (strokes.Count == 0) throw new PdfException("That signature is empty.");
        float width = (float)Math.Clamp(Math.Max(1.0, profile.Weight * rect.Height), 0.8, 12.0);
        var op = new AddSignatureOp(page, profile.Color, width, strokes, profile.Name);
        await op.ExecuteAsync(this);
        PushNew(op);
        AfterMutation(page);
        return op.Index;
    }

    /// <summary>Changes the colour and/or text of an existing note, highlight, underline, strikeout, ink stroke or typewriter text.</summary>
    public async Task UpdateAnnotationAsync(int page, int index, AnnotationColor? color, string? contents)
    {
        EnsureCanAnnotate();
        var list = await GetAnnotationsAsync(page);
        var info = list.FirstOrDefault(a => a.Index == index);
        if (info is null) throw new PdfException("That annotation no longer exists.");
        if (info.Subtype is not (1 or 3 or 9 or 10 or 11 or 12 or 15) || info.IsStamp)
            throw new PdfException("This annotation cannot be edited.");
        var oldColor = new AnnotationColor(info.R, info.G, info.B);
        bool colorChanged = color is not null && !color.Equals(oldColor);
        bool textChanged = contents is not null && !string.Equals(contents, info.Contents ?? "", StringComparison.Ordinal);
        if (!colorChanged && !textChanged) return;
        var op = new UpdateAnnotOp(page, index,
            colorChanged ? oldColor : null, colorChanged ? color : null,
            textChanged ? info.Contents : null, textChanged ? contents : null);
        await op.ExecuteAsync(this);
        PushNew(op);
        AfterMutation(page);
    }

    public async Task EditNoteAsync(int page, int index, string contents)
    {
        EnsureCanAnnotate();
        var list = await GetAnnotationsAsync(page);
        var info = list.FirstOrDefault(a => a.Index == index);
        if (info is null || info.Subtype != 1) throw new PdfException("That note no longer exists.");
        if (string.Equals(info.Contents, contents, StringComparison.Ordinal)) return;
        await UpdateAnnotationAsync(page, index, null, contents);
    }

    public async Task RemoveAnnotationAsync(int page, int index)
    {
        EnsureCanAnnotate();
        var list = await GetAnnotationsAsync(page);
        var info = list.FirstOrDefault(a => a.Index == index);
        if (info is null) throw new PdfException("That annotation no longer exists.");
        if (!IsUserAnnotation(info)) throw new PdfException("Only notes, highlights, ink, text boxes and stamps can be erased.");

        if (info.IsStamp)
        {
            // A stamp is drawn by two annotations sharing a reference id; remove (and later restore) them together.
            var parts = list.Where(a => a.IsStamp && (string.IsNullOrEmpty(info.Ref)
                    ? a.Index == index
                    : string.Equals(a.Ref, info.Ref, StringComparison.Ordinal)))
                .OrderBy(a => a.Index).ToList();
            if (parts.Count == 0) parts.Add(info);
            var stampOp = new RemoveStampOp(page, parts);
            await ApplyNewStampRemovalAsync(stampOp);
            AfterMutation(page);
            return;
        }

        IReadOnlyList<IReadOnlyList<PdfPoint>>? ink = null;
        PdfRect[]? rects = null;
        double? fontSize = null;
        if (info.Subtype == 15)
        {
            ink = await _engine.GetInkStrokesAsync(DocumentId, page, index);
            if (ink.Count == 0) ink = null;
        }
        else if (info.Subtype == 3)
        {
            fontSize = await _engine.GetFreeTextFontSizeAsync(DocumentId, page, index);
        }
        else if (info.IsMarkup)
        {
            // If we created this markup in this session, remember its exact line rectangles so undo is faithful.
            rects = FindKnownMarkupRects(page, index) ?? new[] { info.Rect };
        }

        // Threads are removed as a unit: deleting a comment also removes every reply beneath it.
        var replies = FindDescendants(list, info);
        var op = new RemoveAnnotOp(page, index, info, rects, ink, fontSize, replies);
        await ApplyNewRemovalAsync(op);
        AfterMutation(page);
    }

    /// <summary>Collects all transitive replies that belong to <paramref name="root"/>'s thread.</summary>
    private static List<AnnotationInfo> FindDescendants(IReadOnlyList<AnnotationInfo> list, AnnotationInfo root)
    {
        var picked = new List<AnnotationInfo>();
        if (string.IsNullOrEmpty(root.Ref)) return picked;
        var roots = new HashSet<string>(StringComparer.Ordinal) { root.Ref };
        bool grew = true;
        while (grew)
        {
            grew = false;
            foreach (var a in list)
            {
                if (!a.IsReply || string.IsNullOrEmpty(a.ParentRef) || !roots.Contains(a.ParentRef)) continue;
                if (picked.Any(p => ReferenceEquals(p, a) || (p.Index == a.Index && p.Subtype == a.Subtype))) continue;
                picked.Add(a);
                if (!string.IsNullOrEmpty(a.Ref) && roots.Add(a.Ref)) grew = true;
            }
        }
        return picked.OrderBy(a => a.Index).ToList();
    }

    // ------------------------------------------------------------------ form fields

    public Task<FormFieldInfo?> GetFormFieldAsync(int page, int annotIndex)
        => _engine.GetFormFieldAsync(DocumentId, page, annotIndex);

    /// <summary>Sets the value of a text field (or an editable combo box).</summary>
    public async Task SetFormTextAsync(int page, int annotIndex, string text)
    {
        EnsureCanFillForms();
        if (!await _engine.SetFormTextAsync(DocumentId, page, annotIndex, text))
            throw new PdfException("The form field could not be updated.");
        AfterFormMutation(page);
    }

    /// <summary>Clicks a check box, radio button or push button widget.</summary>
    public async Task ClickFormFieldAsync(int page, int annotIndex)
    {
        EnsureCanFillForms();
        if (!await _engine.ClickFormFieldAsync(DocumentId, page, annotIndex))
            throw new PdfException("The form field could not be updated.");
        AfterFormMutation(page);
    }

    /// <summary>Selects one option of a combo box or list box.</summary>
    public async Task SelectFormOptionAsync(int page, int annotIndex, int optionIndex)
    {
        EnsureCanFillForms();
        if (!await _engine.SelectFormOptionAsync(DocumentId, page, annotIndex, optionIndex))
            throw new PdfException("That option could not be selected.");
        AfterFormMutation(page);
    }

    // ------------------------------------------------------------------ page operations

    /// <summary>Rotates the page's own orientation by quarter turns (persisted in the document).</summary>
    public async Task RotatePageAsync(int page, int delta)
    {
        EnsureCanModifyPages();
        if (page < 0 || page >= PageCount) throw new PdfException("That page does not exist.");
        if (((delta % 4) + 4) % 4 == 0) return;
        await _engine.RotatePageAsync(DocumentId, page, delta);
        await RefreshPagesAsync(clearHistory: false, newCurrentPage: CurrentPage);
    }

    public async Task MovePageAsync(int fromIndex, int toIndex)
    {
        EnsureCanModifyPages();
        int n = PageCount;
        if (fromIndex < 0 || fromIndex >= n || toIndex < 0 || toIndex >= n) throw new PdfException("That page does not exist.");
        if (fromIndex == toIndex) return;
        await _engine.MovePageAsync(DocumentId, fromIndex, toIndex);
        int cur = CurrentPage;
        if (cur == fromIndex) cur = toIndex;
        else if (fromIndex < toIndex) { if (cur > fromIndex && cur <= toIndex) cur--; }
        else { if (cur >= toIndex && cur < fromIndex) cur++; }
        await RefreshPagesAsync(clearHistory: true, newCurrentPage: cur);
    }

    public async Task DeletePageAsync(int page)
    {
        EnsureCanModifyPages();
        int n = PageCount;
        if (n <= 1) throw new PdfException("A document must keep at least one page.");
        if (page < 0 || page >= n) throw new PdfException("That page does not exist.");
        await _engine.DeletePageAsync(DocumentId, page);
        int cur = CurrentPage;
        if (cur > page) cur--;
        else if (cur >= n - 1) cur = n - 2;
        await RefreshPagesAsync(clearHistory: true, newCurrentPage: cur);
    }

    /// <summary>Inserts an empty page after <paramref name="afterIndex"/> (-1 inserts at the front) and returns its index.</summary>
    public async Task<int> InsertBlankPageAsync(int afterIndex)
    {
        EnsureCanModifyPages();
        if (PageCount > 0 && (afterIndex < -1 || afterIndex >= PageCount)) throw new PdfException("That page does not exist.");
        await _engine.InsertBlankPageAsync(DocumentId, afterIndex);
        int inserted = Math.Clamp(afterIndex + 1, 0, Math.Max(0, PageCount - 1));
        await RefreshPagesAsync(clearHistory: true, newCurrentPage: inserted);
        return inserted;
    }

    /// <summary>Writes the given pages (in the given order) to a new PDF file.</summary>
    public async Task ExtractPagesAsync(IReadOnlyList<int> pageIndices, string targetPath)
    {
        if (pageIndices.Count == 0) throw new PdfException("Choose at least one page to extract.");
        await _engine.ExtractPagesAsync(DocumentId, pageIndices, targetPath);
    }

    /// <summary>
    /// Inserts pages copied from another PDF at <paramref name="insertAt"/> (the index of the first
    /// inserted page) and returns that index. Pass <c>null</c> indices to insert every page.
    /// </summary>
    public async Task<int> InsertPagesFromFileAsync(int insertAt, string sourcePath, string? password = null,
        IReadOnlyList<int>? pageIndices = null)
    {
        EnsureCanAnnotateOrModifyForImport();
        insertAt = Math.Clamp(insertAt, 0, PageCount);
        await _engine.InsertPagesFromFileAsync(DocumentId, insertAt, sourcePath, password, pageIndices);
        await RefreshPagesAsync(clearHistory: true, newCurrentPage: insertAt);
        return insertAt;
    }

    /// <summary>Appends every page of another PDF to the end of this document.</summary>
    public async Task MergeFromFileAsync(string sourcePath, string? password = null)
    {
        EnsureCanAnnotateOrModifyForImport();
        int firstInserted = PageCount;
        await _engine.AppendDocumentAsync(DocumentId, sourcePath, password);
        await RefreshPagesAsync(clearHistory: true, newCurrentPage: Math.Clamp(firstInserted, 0, Math.Max(0, PageCount - 1)));
    }

    private void EnsureCanAnnotateOrModifyForImport()
    {
        if (!Info.CanModify && !Info.CanAssemble && !Info.CanAnnotate)
            throw new PdfException("This document's security settings do not allow changing pages.");
    }

    /// <summary>Lists the files embedded in the document.</summary>
    public Task<IReadOnlyList<AttachmentInfo>> GetAttachmentsAsync()
        => _engine.GetAttachmentsAsync(DocumentId);

    /// <summary>Extracts the attachment at <paramref name="index"/> to <paramref name="targetPath"/>.</summary>
    public async Task ExtractAttachmentAsync(int index, string targetPath)
    {
        await _engine.ExtractAttachmentAsync(DocumentId, index, targetPath);
    }

    /// <summary>Embeds a file from disk as an attachment. The document must be saved to persist it.</summary>
    public async Task AddAttachmentAsync(string fileName, string sourcePath, string? description = null)
    {
        EnsureCanAnnotate();
        await _engine.AddAttachmentAsync(DocumentId, fileName, sourcePath, description);
        IsDirty = true;
        _annotations.Clear();
        PageMutated?.Invoke(-1);
    }

    /// <summary>Removes an embedded file. The document must be saved to persist the change.</summary>
    public async Task RemoveAttachmentAsync(int index)
    {
        EnsureCanAnnotate();
        await _engine.RemoveAttachmentAsync(DocumentId, index);
        IsDirty = true;
        _annotations.Clear();
        PageMutated?.Invoke(-1);
    }

    private async Task RefreshPagesAsync(bool clearHistory, int? newCurrentPage)
    {
        var pages = await _engine.GetPageInfosAsync(DocumentId);
        Info = Info with { Pages = pages, PageCount = pages.Count };
        _texts.Clear();
        _annotations.Clear();
        _links.Clear();
        if (clearHistory)
        {
            _undo.Clear();
            _redo.Clear();
        }
        CurrentPage = Math.Clamp(newCurrentPage ?? CurrentPage, 0, Math.Max(0, pages.Count - 1));
        IsDirty = true;
        OnPropertyChanged(nameof(Info));
        OnPropertyChanged(nameof(PageCount));
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(IsDirty));
        PagesChanged?.Invoke();
    }

    // ------------------------------------------------------------------ saving

    /// <summary>Saves the document, overwriting when <paramref name="targetPath"/> equals the open path.</summary>
    public Task SaveAsync(string targetPath) => SaveCoreAsync(targetPath, null, null, false);

    /// <summary>
    /// Saves through a post-processing step (encryption, signature, redaction, OCR, PDF/A, XFA, ...).
    /// The transform receives the serialized temp file and returns the file to install. When the new file uses a
    /// different password, pass <paramref name="newPassword"/> so the session can reopen it. Set
    /// <paramref name="clearPassword"/> when the transform removes encryption from the document.
    /// </summary>
    public Task SaveWithTransformAsync(Func<string, string> transform, string? newPassword = null, string? targetPath = null, bool clearPassword = false, bool allowPageCountChange = false)
        => SaveCoreAsync(targetPath ?? FilePath, transform, newPassword, clearPassword, allowPageCountChange);

    private async Task SaveCoreAsync(string targetPath, Func<string, string>? transform, string? newPassword, bool clearPassword, bool allowPageCountChange = false)
    {
        var engine = PdfEngine.Instance;
        await engine.SaveAsync(DocumentId, targetPath, transform, newPassword, clearPassword, allowPageCountChange);

        // The engine now operates on the saved file; refresh our document facts (same document id).
        var full = Path.GetFullPath(targetPath);
        string? password = clearPassword ? null : newPassword ?? Password;
        var info = await engine.OpenAsync(full, password); // cheap probe to pick up fresh metadata; immediately closed below
        await engine.CloseAsync(info.Id);
        Password = password;
        Info = info with { Id = DocumentId };
        _annotations.Clear();
        _links.Clear();
        _texts.Clear();
        IsDirty = false;
        CurrentPage = CurrentPage; // clamp to the (possibly changed) page count and notify the shell
        OnPropertyChanged(nameof(Info));
        OnPropertyChanged(nameof(FilePath));
        OnPropertyChanged(nameof(FileName));
        OnPropertyChanged(nameof(DisplayTitle));
        PageMutated?.Invoke(-1);
    }

    // ------------------------------------------------------------------ history plumbing

    private void EnsureCanAnnotate()
    {
        if (!CanAnnotate)
            throw new PdfException("This document's security settings do not allow adding annotations.");
    }

    private void EnsureCanFillForms()
    {
        if (!Info.CanFillForms)
            throw new PdfException("This document's security settings do not allow filling forms.");
    }

    private void EnsureCanModifyPages()
    {
        if (!Info.CanModify && !Info.CanAssemble)
            throw new PdfException("This document's security settings do not allow changing pages.");
    }

    private void AfterFormMutation(int page)
    {
        _annotations.Remove(page);
        IsDirty = true;
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        PageMutated?.Invoke(page);
    }

    private void PushNew(IAnnotationOp op)
    {
        _redo.Clear();
        _undo.Add(op);
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    private async Task ApplyNewRemovalAsync(RemoveAnnotOp op)
    {
        _redo.Clear();
        var targets = new List<AnnotationInfo> { op.Info };
        targets.AddRange(op.Replies);
        var removedIndices = targets.Select(a => a.Index).ToHashSet();
        // Any pending add/update/status op for one of the removed annotations is detached so it can be re-attached on undo.
        var refs = _undo.Where(o => o.Page == op.Page && o is not RemoveAnnotOp and not RemoveStampOp && removedIndices.Contains(o.Index)).ToList();
        op.DetachedRefs = refs;
        op.DetachedOldIndex = refs.ToDictionary(o => o, o => o.Index);

        var skip = new HashSet<IAnnotationOp>(refs) { op };
        foreach (var target in targets.OrderByDescending(a => a.Index))
        {
            await EngineRemoveAsync(op.Page, target.Index);
            AdjustIndices(op.Page, target.Index, skip);
        }
        foreach (var reference in refs) reference.Index = -1;
        op.Index = -1;
        op.RestoredIndices = new();
        _undo.Add(op);
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    private async Task ApplyNewStampRemovalAsync(RemoveStampOp op)
    {
        _redo.Clear();
        var partIndices = op.Parts.Select(p => p.Index).ToHashSet();
        var refs = _undo.Where(o => o.Page == op.Page && o is not RemoveAnnotOp and not RemoveStampOp && partIndices.Contains(o.Index)).ToList();
        op.DetachedRefs = refs;
        foreach (var reference in refs) reference.Index = -1;

        var skip = new HashSet<IAnnotationOp>(refs) { op };
        foreach (int idx in partIndices.OrderByDescending(i => i))
        {
            await EngineRemoveAsync(op.Page, idx);
            AdjustIndices(op.Page, idx, skip);
        }
        op.Index = -1;
        _undo.Add(op);
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    private void AdjustIndices(int page, int removedIndex, HashSet<IAnnotationOp> skip)
    {
        foreach (var op in _undo.Concat(_redo))
        {
            if (op.Page != page || skip.Contains(op)) continue;
            if (op.Index > removedIndex) op.Index--;
        }
    }

    private void DetachOpsAt(int page, int index, IAnnotationOp self)
    {
        foreach (var op in _undo.Concat(_redo))
        {
            if (ReferenceEquals(op, self) || op.Page != page || op.Index != index) continue;
            if (op is RemoveAnnotOp or RemoveStampOp) continue;
            op.Index = -1;
        }
    }

    private void RestoreRefsOf(IAnnotationOp add, int newIndex)
    {
        foreach (var op in _undo.Concat(_redo))
        {
            if (ReferenceEquals(op, add) || op.Page != add.Page) continue;
            if (op is RemoveAnnotOp ra && ra.DetachedRefs.Contains(add)) op.Index = newIndex;
            else if (op is RemoveStampOp rs && (rs.DetachedRefs.Contains(add) || ReferenceEquals(rs, add))) op.Index = newIndex;
        }
    }

    private async Task EngineRemoveAsync(int page, int index)
        => await _engine.RemoveAnnotationAsync(DocumentId, page, index);

    private PdfRect[]? FindKnownMarkupRects(int page, int index)
    {
        foreach (var op in _undo.AsEnumerable().Reverse())
        {
            if (op is AddMarkupOp add && add.Page == page && add.Index == index) return add.Rects;
            if (op is RemoveAnnotOp { DetachedRefs.Count: > 0 } rem && rem.Page == page)
            {
                foreach (var r in rem.DetachedRefs)
                    if (r is AddMarkupOp add2 && add2.Page == page && add2.Index == index) return add2.Rects;
            }
        }
        return null;
    }

    private async Task<int> ReAddAsync(RemoveAnnotOp op)
    {
        var i = op.Info;
        var color = new AnnotationColor(i.R, i.G, i.B);
        string author = string.IsNullOrEmpty(i.Author) ? Author : i.Author;
        string? contents = string.IsNullOrWhiteSpace(i.Contents) ? null : i.Contents;
        string? refId = string.IsNullOrWhiteSpace(i.Ref) ? null : i.Ref;
        // Replies keep their own hidden Reply form, pointing at the parent's preserved reference.
        if (i.IsReply)
            return await _engine.AddReplyAsync(DocumentId, op.Page, i.Rect.X, i.Rect.Y, color, i.Contents, author, i.ParentRef, refId);
        return i.Subtype switch
        {
            9 or 10 or 11 or 12 => await _engine.AddMarkupAsync(DocumentId, op.Page, i.Subtype, color,
                op.Rects ?? new[] { i.Rect }, author, contents, string.IsNullOrEmpty(i.Subject) ? null : i.Subject, refId),
            15 when i.IsSignature => await _engine.AddSignatureAsync(DocumentId, op.Page, color, Math.Max(0.5f, i.BorderWidth),
                op.InkStrokes ?? new IReadOnlyList<PdfPoint>[] { Array.Empty<PdfPoint>() }, author, contents, refId),
            15 => await _engine.AddInkAsync(DocumentId, op.Page, color, Math.Max(0.5f, i.BorderWidth),
                op.InkStrokes ?? new IReadOnlyList<PdfPoint>[] { Array.Empty<PdfPoint>() }, author,
                string.IsNullOrEmpty(i.Subject) ? "Ink" : i.Subject, refId, contents),
            1 => await _engine.AddTextNoteAsync(DocumentId, op.Page, i.Rect.X, i.Rect.Y, color, i.Contents, author,
                string.IsNullOrEmpty(i.Name) ? "Note" : i.Name, refId),
            3 => await _engine.AddFreeTextExAsync(DocumentId, op.Page, i.Rect, color, op.FontSize ?? 14, i.Contents, author,
                string.IsNullOrEmpty(i.Subject) ? "Typewriter" : i.Subject, refId),
            _ => throw new PdfException("This annotation type cannot be restored."),
        };
    }

    private async Task<int> ReAddReplyAsync(int page, AnnotationInfo reply)
    {
        var color = new AnnotationColor(reply.R, reply.G, reply.B);
        string author = string.IsNullOrEmpty(reply.Author) ? Author : reply.Author;
        return await _engine.AddReplyAsync(DocumentId, page, reply.Rect.X, reply.Rect.Y, color, reply.Contents, author,
            reply.ParentRef, string.IsNullOrWhiteSpace(reply.Ref) ? null : reply.Ref);
    }

    /// <summary>Undoes a removal: restores the annotation and every reply in its thread, preserving references.</summary>
    private async Task RestoreRemovedAsync(RemoveAnnotOp rem)
    {
        int newRoot = await ReAddAsync(rem);
        rem.Index = newRoot;
        if (rem.Info.HasState)
            await _engine.SetAnnotationStatusAsync(DocumentId, rem.Page, newRoot, rem.Info.ReviewState);
        var map = new Dictionary<int, int> { [rem.Info.Index] = newRoot };
        var restored = new List<(int OldIndex, int NewIndex)> { (rem.Info.Index, newRoot) };
        foreach (var reply in rem.Replies.OrderBy(r => r.Index))
        {
            int ni = await ReAddReplyAsync(rem.Page, reply);
            if (reply.HasState)
                await _engine.SetAnnotationStatusAsync(DocumentId, rem.Page, ni, reply.ReviewState);
            map[reply.Index] = ni;
            restored.Add((reply.Index, ni));
        }
        rem.RestoredIndices = restored;
        foreach (var reference in rem.DetachedRefs)
        {
            if (rem.DetachedOldIndex.TryGetValue(reference, out int oldIndex) && map.TryGetValue(oldIndex, out int ni))
                reference.Index = ni;
            else
                reference.Index = newRoot;
        }
    }

    /// <summary>Recovers the outer stamp box from its FreeText label rectangle (the label sits inset by a small padding).</summary>
    private static PdfRect StampOuterBox(AnnotationInfo label)
    {
        double m = Math.Min(label.Rect.Width, label.Rect.Height);
        double pad = m >= 50.667 ? 8 : 0.12 * m / 0.76;
        return label.Rect.Inflate(pad);
    }

    private async Task<int> ReAddStampAsync(RemoveStampOp op)
    {
        var label = op.Label;
        string name = string.IsNullOrWhiteSpace(label.Contents) ? "Approved" : label.Contents;
        string author = string.IsNullOrEmpty(label.Author) ? Author : label.Author;
        int labelIndex = await _engine.AddStampAsync(DocumentId, op.Page, StampOuterBox(label), name, author);
        var annots = await _engine.GetAnnotationsAsync(DocumentId, op.Page);
        var labelInfo = annots.FirstOrDefault(a => a.Index == labelIndex);
        var indices = new List<int> { labelIndex };
        if (labelInfo is not null && !string.IsNullOrEmpty(labelInfo.Ref))
        {
            foreach (var a in annots)
                if (a.IsStamp && a.Index != labelIndex && string.Equals(a.Ref, labelInfo.Ref, StringComparison.Ordinal)) indices.Add(a.Index);
        }
        op.Parts = indices.OrderBy(i => i).Select(i => annots.FirstOrDefault(a => a.Index == i)).Where(a => a is not null).Select(a => a!).ToList();
        return labelIndex;
    }

    public async Task UndoAsync()
    {
        if (_undo.Count == 0) return;
        var op = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        switch (op)
        {
            case AddMarkupOp add:
                await UndoAddAsync(add, add.Index);
                break;
            case AddInkOp add:
                await UndoAddAsync(add, add.Index);
                break;
            case AddNoteOp add:
                await UndoAddAsync(add, add.Index);
                break;
            case AddFreeTextOp add:
                await UndoAddAsync(add, add.Index);
                break;
            case AddReplyOp add:
                await UndoAddAsync(add, add.Index);
                break;
            case AddSignatureOp add:
                await UndoAddAsync(add, add.Index);
                break;
            case AddStampOp add:
                {
                    var skip = new HashSet<IAnnotationOp> { add };
                    foreach (int idx in add.Indices.Where(i => i >= 0).OrderByDescending(i => i).ToList())
                    {
                        await EngineRemoveAsync(add.Page, idx);
                        DetachOpsAt(add.Page, idx, add);
                        AdjustIndices(add.Page, idx, skip);
                    }
                    add.Indices = Array.Empty<int>();
                    add.Index = -1;
                    break;
                }
            case RemoveAnnotOp rem:
                await RestoreRemovedAsync(rem);
                break;
            case RemoveStampOp rem:
                {
                    int newIndex = await ReAddStampAsync(rem);
                    foreach (var reference in rem.DetachedRefs)
                        if (reference is not RemoveAnnotOp and not RemoveStampOp) reference.Index = newIndex;
                    rem.Index = newIndex;
                    break;
                }
            case UpdateAnnotOp upd:
                if (upd.Index >= 0)
                    await _engine.UpdateAnnotationAsync(DocumentId, upd.Page, upd.Index, upd.OldColor, upd.OldContents);
                break;
            case SetStatusOp st:
                if (st.Index >= 0)
                    await _engine.SetAnnotationStatusAsync(DocumentId, st.Page, st.Index, st.OldState);
                break;
        }
        _redo.Add(op);
        AfterMutation(op.Page);
    }

    private async Task UndoAddAsync(IAnnotationOp add, int index)
    {
        if (index >= 0)
        {
            await EngineRemoveAsync(add.Page, index);
            DetachOpsAt(add.Page, index, add);
            AdjustIndices(add.Page, index, new HashSet<IAnnotationOp> { add });
        }
        add.Index = -1;
    }

    public async Task RedoAsync()
    {
        if (_redo.Count == 0) return;
        var op = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        switch (op)
        {
            case AddMarkupOp add:
                await add.ExecuteAsync(this);
                RestoreRefsOf(add, add.Index);
                break;
            case AddInkOp add:
                await add.ExecuteAsync(this);
                RestoreRefsOf(add, add.Index);
                break;
            case AddNoteOp add:
                await add.ExecuteAsync(this);
                RestoreRefsOf(add, add.Index);
                break;
            case AddFreeTextOp add:
                await add.ExecuteAsync(this);
                RestoreRefsOf(add, add.Index);
                break;
            case AddStampOp add:
                await add.ExecuteAsync(this);
                RestoreRefsOf(add, add.Index);
                break;
            case AddReplyOp add:
                await add.ExecuteAsync(this);
                RestoreRefsOf(add, add.Index);
                break;
            case AddSignatureOp add:
                await add.ExecuteAsync(this);
                RestoreRefsOf(add, add.Index);
                break;
            case RemoveAnnotOp rem:
                {
                    var targets = rem.RestoredIndices.Count > 0
                        ? rem.RestoredIndices.Select(x => x.NewIndex).Distinct().OrderByDescending(i => i).ToList()
                        : new List<int> { rem.Index };
                    var skip = new HashSet<IAnnotationOp>(rem.DetachedRefs) { rem };
                    foreach (var reference in rem.DetachedRefs) reference.Index = -1;
                    foreach (int idx in targets)
                    {
                        await EngineRemoveAsync(rem.Page, idx);
                        AdjustIndices(rem.Page, idx, skip);
                    }
                    rem.Index = -1;
                    rem.RestoredIndices = new();
                    break;
                }
            case RemoveStampOp rem:
                {
                    var skip = new HashSet<IAnnotationOp>(rem.DetachedRefs) { rem };
                    foreach (var reference in rem.DetachedRefs)
                        if (reference is not RemoveAnnotOp and not RemoveStampOp) reference.Index = -1;
                    foreach (int idx in rem.Parts.Select(p => p.Index).OrderByDescending(i => i).ToList())
                    {
                        await EngineRemoveAsync(rem.Page, idx);
                        AdjustIndices(rem.Page, idx, skip);
                    }
                    rem.Index = -1;
                    break;
                }
            case UpdateAnnotOp upd:
                await _engine.UpdateAnnotationAsync(DocumentId, upd.Page, upd.Index, upd.NewColor, upd.NewContents);
                break;
            case SetStatusOp st:
                await _engine.SetAnnotationStatusAsync(DocumentId, st.Page, st.Index, st.NewState);
                break;
        }
        _undo.Add(op);
        AfterMutation(op.Page);
    }

    private void AfterMutation(int page)
    {
        if (page >= 0) _annotations.Remove(page);
        IsDirty = true;
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        PageMutated?.Invoke(page);
    }

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnPropertyChanged(name);
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    // ------------------------------------------------------------------ history operations

    private interface IAnnotationOp
    {
        int Page { get; }
        int Index { get; set; }
        Task ExecuteAsync(DocumentSession session);
    }

    private sealed class AddMarkupOp : IAnnotationOp
    {
        public AddMarkupOp(int page, int subtype, AnnotationColor color, PdfRect[] rects, string? contents, string? subject)
        {
            Page = page; Subtype = subtype; Color = color; Rects = rects; Contents = contents; Subject = subject;
        }
        public int Page { get; }
        public int Index { get; set; } = -1;
        public int Subtype { get; }
        public AnnotationColor Color { get; }
        public PdfRect[] Rects { get; }
        public string? Contents { get; }
        public string? Subject { get; }

        public Task ExecuteAsync(DocumentSession s) => Add(s);
        private async Task Add(DocumentSession s)
            => Index = await s._engine.AddMarkupAsync(s.DocumentId, Page, Subtype, Color, Rects, s.Author, Contents, Subject);
    }

    private sealed class AddInkOp : IAnnotationOp
    {
        public AddInkOp(int page, AnnotationColor color, float width, PdfPoint[][] strokes)
        {
            Page = page; Color = color; Width = width; Strokes = strokes;
        }
        public int Page { get; }
        public int Index { get; set; } = -1;
        public AnnotationColor Color { get; }
        public float Width { get; }
        public PdfPoint[][] Strokes { get; }

        public Task ExecuteAsync(DocumentSession s) => Add(s);
        private async Task Add(DocumentSession s)
            => Index = await s._engine.AddInkAsync(s.DocumentId, Page, Color, Width, Strokes, s.Author);
    }

    private sealed class AddNoteOp : IAnnotationOp
    {
        public AddNoteOp(int page, double x, double y, AnnotationColor color, string contents, string icon)
        {
            Page = page; X = x; Y = y; Color = color; Contents = contents; Icon = icon;
        }
        public int Page { get; }
        public int Index { get; set; } = -1;
        public double X { get; }
        public double Y { get; }
        public AnnotationColor Color { get; }
        public string Contents { get; }
        public string Icon { get; }

        public Task ExecuteAsync(DocumentSession s) => Add(s);
        private async Task Add(DocumentSession s)
            => Index = await s._engine.AddTextNoteAsync(s.DocumentId, Page, X, Y, Color, Contents, s.Author, Icon);
    }

    private sealed class AddFreeTextOp : IAnnotationOp
    {
        public AddFreeTextOp(int page, PdfRect rect, AnnotationColor color, double fontSize, string contents)
        {
            Page = page; Rect = rect; Color = color; FontSize = fontSize; Contents = contents;
        }
        public int Page { get; }
        public int Index { get; set; } = -1;
        public PdfRect Rect { get; }
        public AnnotationColor Color { get; }
        public double FontSize { get; }
        public string Contents { get; }

        public Task ExecuteAsync(DocumentSession s) => Add(s);
        private async Task Add(DocumentSession s)
            => Index = await s._engine.AddFreeTextAsync(s.DocumentId, Page, Rect, Color, FontSize, Contents, s.Author);
    }

    private sealed class AddStampOp : IAnnotationOp
    {
        public AddStampOp(int page, PdfRect rect, string stampName, int beforeCount)
        {
            Page = page; Rect = rect; StampName = stampName; BeforeCount = beforeCount;
        }
        public int Page { get; }
        public int Index { get; set; } = -1;
        public PdfRect Rect { get; }
        public string StampName { get; }
        public int BeforeCount { get; }
        /// <summary>Indices of every annotation making up the stamp (ink frame and label).</summary>
        public int[] Indices { get; set; } = Array.Empty<int>();

        public Task ExecuteAsync(DocumentSession s) => Add(s);
        private async Task Add(DocumentSession s)
        {
            int label = await s._engine.AddStampAsync(s.DocumentId, Page, Rect, StampName, s.Author);
            var annots = await s._engine.GetAnnotationsAsync(s.DocumentId, Page);
            var labelInfo = annots.FirstOrDefault(a => a.Index == label);
            List<int> parts;
            if (labelInfo is not null && !string.IsNullOrEmpty(labelInfo.Ref))
                parts = annots.Where(a => a.IsStamp && string.Equals(a.Ref, labelInfo.Ref, StringComparison.Ordinal)).Select(a => a.Index).ToList();
            else
                parts = annots.Where(a => a.Index >= BeforeCount && a.IsStamp).Select(a => a.Index).ToList();
            if (parts.Count == 0) parts.Add(label);
            Index = label;
            Indices = parts.ToArray();
        }
    }

    private sealed class UpdateAnnotOp : IAnnotationOp
    {
        public UpdateAnnotOp(int page, int index, AnnotationColor? oldColor, AnnotationColor? newColor, string? oldContents, string? newContents)
        {
            Page = page; Index = index; OldColor = oldColor; NewColor = newColor; OldContents = oldContents; NewContents = newContents;
        }
        public int Page { get; }
        public int Index { get; set; }
        public AnnotationColor? OldColor { get; }
        public AnnotationColor? NewColor { get; }
        public string? OldContents { get; }
        public string? NewContents { get; }

        public Task ExecuteAsync(DocumentSession s)
            => s._engine.UpdateAnnotationAsync(s.DocumentId, Page, Index, NewColor, NewContents);
    }

    private sealed class AddReplyOp : IAnnotationOp
    {
        public AddReplyOp(int page, string parentRef, double x, double y, AnnotationColor color, string contents)
        {
            Page = page; ParentRef = parentRef; X = x; Y = y; Color = color; Contents = contents;
        }
        public int Page { get; }
        public int Index { get; set; } = -1;
        public string ParentRef { get; }
        public double X { get; }
        public double Y { get; }
        public AnnotationColor Color { get; }
        public string Contents { get; }

        public Task ExecuteAsync(DocumentSession s) => Add(s);
        private async Task Add(DocumentSession s)
            => Index = await s._engine.AddReplyAsync(s.DocumentId, Page, X, Y, Color, Contents, s.Author, ParentRef);
    }

    private sealed class AddSignatureOp : IAnnotationOp
    {
        public AddSignatureOp(int page, AnnotationColor color, float width, List<List<PdfPoint>> strokes, string name)
        {
            Page = page; Color = color; Width = width; Strokes = strokes; Name = name;
        }
        public int Page { get; }
        public int Index { get; set; } = -1;
        public AnnotationColor Color { get; }
        public float Width { get; }
        public List<List<PdfPoint>> Strokes { get; }
        public string Name { get; }

        public Task ExecuteAsync(DocumentSession s) => Add(s);
        private async Task Add(DocumentSession s)
            => Index = await s._engine.AddSignatureAsync(s.DocumentId, Page, Color, Width, Strokes, s.Author, Name);
    }

    private sealed class SetStatusOp : IAnnotationOp
    {
        public SetStatusOp(int page, int index, string oldState, string newState)
        {
            Page = page; Index = index; OldState = oldState; NewState = newState;
        }
        public int Page { get; }
        public int Index { get; set; }
        public string OldState { get; }
        public string NewState { get; }

        public Task ExecuteAsync(DocumentSession s)
            => s._engine.SetAnnotationStatusAsync(s.DocumentId, Page, Index, NewState);
    }

    private sealed class RemoveAnnotOp : IAnnotationOp
    {
        public RemoveAnnotOp(int page, int index, AnnotationInfo info, PdfRect[]? rects, IReadOnlyList<IReadOnlyList<PdfPoint>>? ink, double? fontSize,
            List<AnnotationInfo>? replies = null)
        {
            Page = page; Index = index; Info = info; Rects = rects; InkStrokes = ink; FontSize = fontSize;
            Replies = replies ?? new List<AnnotationInfo>();
        }
        public int Page { get; }
        public int Index { get; set; }
        public AnnotationInfo Info { get; }
        public PdfRect[]? Rects { get; }
        public IReadOnlyList<IReadOnlyList<PdfPoint>>? InkStrokes { get; }
        public double? FontSize { get; }
        /// <summary>Reply annotations that belonged to this thread when it was removed (restored with it).</summary>
        public List<AnnotationInfo> Replies { get; }
        public List<IAnnotationOp> DetachedRefs { get; set; } = new();
        /// <summary>Each detached op's annotation index at the moment of removal.</summary>
        public Dictionary<IAnnotationOp, int> DetachedOldIndex { get; set; } = new();
        /// <summary>Old→new annotation indices from the last restore, used to redo the multi-annotation removal.</summary>
        public List<(int OldIndex, int NewIndex)> RestoredIndices { get; set; } = new();

        public Task ExecuteAsync(DocumentSession s)
            => s._engine.RemoveAnnotationAsync(s.DocumentId, Page, Index);
    }

    private sealed class RemoveStampOp : IAnnotationOp
    {
        public RemoveStampOp(int page, List<AnnotationInfo> parts)
        {
            Page = page;
            Parts = parts;
            Label = parts.FirstOrDefault(p => p.Subtype == 3) ?? parts[0];
            Index = Label.Index;
        }
        public int Page { get; }
        public int Index { get; set; }
        public List<AnnotationInfo> Parts { get; set; }
        public AnnotationInfo Label { get; }
        public List<IAnnotationOp> DetachedRefs { get; set; } = new();

        public Task ExecuteAsync(DocumentSession s)
            => s._engine.RemoveAnnotationAsync(s.DocumentId, Page, Index);
    }
}
