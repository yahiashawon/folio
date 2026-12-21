using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using PdfReader.App.Controls;
using PdfReader.App.Models;
using PdfReader.App.Services;
using PdfReader.Core.Pdf;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace PdfReader.App;

// Comments panel (threaded comments, replies, review status) and Fill & Sign (typewriter, sign marks, signatures).
public partial class MainWindow
{
    // ------------------------------------------------------------------ comments panel state

    private sealed record PageComments(int Page, IReadOnlyList<AnnotationInfo> Items);

    private sealed class CommentThread
    {
        public int Page;
        public AnnotationInfo Root = null!;
        public List<AnnotationInfo> Replies = new();
        public List<AnnotationInfo> VisibleReplies = new();
        public int ReplyCount;
        public string GroupKey = "";
    }

    private List<PageComments>? _commentSnapshot;
    private DocumentSession? _commentSnapshotSession;
    private string _commentQuery = "";
    private bool _syncingComments;

    /// <summary>Called when the active session changes: drop any snapshot that belongs to another document.</summary>
    private void OnCommentsSessionActivated(DocumentSession? session)
    {
        _commentsVersion++;
        if (!ReferenceEquals(_commentSnapshotSession, session))
        {
            _commentSnapshot = null;
            _commentSnapshotSession = null;
        }
        _syncingComments = true;
        try
        {
            CommentsList.ItemsSource = null;
            if (session is not null) CommentsList.ItemsSource = _commentItems.GetValueOrDefault(session) ?? new List<CommentItemVm>();
        }
        finally { _syncingComments = false; }
        UpdateCommentsEmptyState();
    }

    /// <summary>Called when any annotation mutation happens in a session (add, edit, erase, undo, redo, status, reply).</summary>
    private void OnSessionPageMutated(DocumentSession s)
    {
        _commentItems.Remove(s);
        if (!ReferenceEquals(s, _active)) return;
        _commentSnapshot = null;
        _commentSnapshotSession = null;
        ScheduleCommentsRefresh();
    }

    private void ScheduleCommentsRefresh()
    {
        if (_commentsRefreshQueued || !_loaded) return;
        _commentsRefreshQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _commentsRefreshQueued = false;
            if (_active is not null && _sidebarTab == 3) _ = RefreshCommentsAsync();
            else UpdateCommentsEmptyState();
        }));
    }

    private async Task RefreshCommentsAsync()
    {
        var s = _active;
        int version = ++_commentsVersion;
        if (s is null)
        {
            _commentSnapshot = null;
            _commentSnapshotSession = null;
            _syncingComments = true;
            try { CommentsList.ItemsSource = null; }
            finally { _syncingComments = false; }
            UpdateCommentsEmptyState();
            return;
        }
        int pageCount = s.PageCount;
        var snapshot = new List<PageComments>(pageCount);
        try
        {
            for (int p = 0; p < pageCount; p++)
            {
                if (version != _commentsVersion || !ReferenceEquals(s, _active)) return;
                var list = await s.GetAnnotationsAsync(p);
                snapshot.Add(new PageComments(p, list));
            }
        }
        catch (Exception ex)
        {
            if (version == _commentsVersion) ShowToast(FriendlyError(ex), ToastKind.Warning);
            return;
        }
        if (version != _commentsVersion || !ReferenceEquals(s, _active)) return;
        _commentSnapshot = snapshot;
        _commentSnapshotSession = s;
        RenderComments();
    }

    /// <summary>Builds comment rows from the cached snapshot using the current search text and sort mode.</summary>
    private void RenderComments()
    {
        var s = _active;
        var rows = new List<CommentItemVm>();
        if (s is not null && _commentSnapshot is not null && ReferenceEquals(_commentSnapshotSession, s))
        {
            var threads = CollectThreads(_commentSnapshot, _commentQuery);
            SortThreads(threads, _commentSort);
            string? lastHeader = null;
            foreach (var thread in threads)
            {
                if (!string.Equals(lastHeader, thread.GroupKey, StringComparison.Ordinal))
                {
                    lastHeader = thread.GroupKey;
                    rows.Add(new CommentItemVm { IsHeader = true, HeaderText = thread.GroupKey });
                }
                rows.Add(BuildCommentRow(thread));
                foreach (var reply in thread.VisibleReplies) rows.Add(BuildReplyRow(reply, thread.Page));
            }
            _commentItems[s] = rows;
        }
        _syncingComments = true;
        try
        {
            CommentsList.ItemsSource = null;
            if (s is not null) CommentsList.ItemsSource = rows;
        }
        finally { _syncingComments = false; }
        UpdateCommentsEmptyState();
    }

    private void UpdateCommentsEmptyState()
    {
        if (CommentsEmptyText is null || CommentsList is null) return;
        bool hasRows = CommentsList.Items.Count > 0;
        bool hasComments = _active is not null && _commentSnapshot is not null
            && _commentSnapshot.Any(pc => pc.Items.Any(a => IsThreadRoot(a) || a.IsReply));
        bool filtering = !string.IsNullOrWhiteSpace(_commentQuery);
        CommentsEmptyText.Text = filtering && hasComments
            ? "No comments match your search."
            : "No comments yet. Add a note, highlight or typewriter text, or use Fill & Sign, and they will be listed here.";
        CommentsEmptyText.Visibility = _sidebarTab == 3 && !hasRows ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CommentsSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (CommentsList is null) return;
        _commentQuery = CommentsSearchBox.Text ?? "";
        RenderComments();
    }

    private void CommentsSortButton_Click(object sender, RoutedEventArgs e)
    {
        if (CommentsSortButton.ContextMenu is not { } menu) return;
        menu.PlacementTarget = CommentsSortButton;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void CommentsSort_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string tag }) return;
        _commentSort = tag is "Page" or "Date" or "Author" or "Type" or "Status" ? tag : "Page";
        CommentsSortButton.Content = _commentSort switch
        {
            "Date" => "By date",
            "Author" => "By author",
            "Type" => "By type",
            "Status" => "By status",
            _ => "By page",
        };
        RenderComments();
    }

    private void CommentsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingComments) return;
        if (CommentsList.SelectedItem is CommentItemVm item && item.IsComment)
            DocView.FocusAnnotation(item.Page, item.AnnotationIndex);
    }

    // ------------------------------------------------------------------ comment model helpers

    private static bool IsThreadRoot(AnnotationInfo a)
        => DocumentSession.IsUserAnnotation(a) && !a.IsReply && (a.IsCommentEntry || a.IsSignature);

    private static string AuthorLabel(AnnotationInfo a)
        => string.IsNullOrWhiteSpace(a.Author) ? "Unknown author" : a.Author.Trim();

    private static string CommentTypeLabel(AnnotationInfo a)
    {
        if (a.IsSignature) return "Signature";
        if (a.IsStamp) return "Stamp";
        return a.Subtype switch
        {
            1 => "Note",
            3 => "Typewriter",
            9 => "Highlight",
            10 => "Underline",
            11 => "Strikeout",
            12 => "Squiggly",
            15 => "Ink",
            _ => "Comment",
        };
    }

    private static SymbolRegular CommentIcon(AnnotationInfo a)
    {
        if (a.IsSignature) return SymbolRegular.Signature20;
        if (a.IsStamp) return SymbolRegular.ApprovalsApp20;
        return a.Subtype switch
        {
            1 => SymbolRegular.Comment20,
            3 => SymbolRegular.TextFont20,
            9 or 10 or 11 or 12 => SymbolRegular.Highlight20,
            15 => SymbolRegular.Pen20,
            _ => SymbolRegular.Comment20,
        };
    }

    private static string ShortenText(string? text, int limit = 160)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        string clean = Regex.Replace(text, @"\s+", " ").Trim();
        return clean.Length <= limit ? clean : clean[..(limit - 1)].TrimEnd() + "…";
    }

    private static string CommentSnippet(AnnotationInfo a)
    {
        string text = ShortenText(a.Contents);
        if (text.Length > 0) return text;
        if (a.IsSignature) return "Signature";
        if (a.IsStamp) return "Stamp";
        if (a.IsReply) return "(Empty reply)";
        return a.Subtype switch
        {
            1 => "(Empty note)",
            3 => "(Empty text box)",
            9 => "Highlighted text",
            10 => "Underlined text",
            11 => "Struck-out text",
            12 => "Squiggly underline",
            15 => "Freehand ink",
            _ => "Comment",
        };
    }

    private static string CommentDate(DateTimeOffset? modified)
        => modified is { } d ? d.ToLocalTime().ToString("MMM d, yyyy · HH:mm", CultureInfo.InvariantCulture) : "";

    private static string CommentMeta(AnnotationInfo a, bool reply)
    {
        var parts = new List<string> { reply ? "Reply" : CommentTypeLabel(a) };
        if (a.HasState) parts.Add(a.ReviewState);
        string date = CommentDate(a.Modified);
        if (date.Length > 0) parts.Add(date);
        return string.Join(" · ", parts);
    }

    private static bool CommentMatches(AnnotationInfo a, int page, string query)
    {
        static bool Has(string? s, string q) => !string.IsNullOrEmpty(s) && s.Contains(q, StringComparison.OrdinalIgnoreCase);
        return Has(CommentSnippet(a), query)
            || Has(AuthorLabel(a), query)
            || Has(CommentTypeLabel(a), query)
            || Has(a.ReviewState, query)
            || Has(a.Contents, query)
            || Has($"page {page + 1}", query)
            || Has($"p. {page + 1}", query);
    }

    private static List<CommentThread> CollectThreads(List<PageComments> snapshot, string query)
    {
        string q = (query ?? "").Trim();
        bool hasQuery = q.Length > 0;
        var threads = new List<CommentThread>();
        foreach (var pc in snapshot)
        {
            var annots = pc.Items;
            if (annots.Count == 0) continue;
            var children = new Dictionary<string, List<AnnotationInfo>>(StringComparer.Ordinal);
            foreach (var a in annots)
            {
                if (!a.IsReply || string.IsNullOrEmpty(a.ParentRef)) continue;
                if (!children.TryGetValue(a.ParentRef, out var list)) children[a.ParentRef] = list = new List<AnnotationInfo>();
                list.Add(a);
            }
            foreach (var root in annots)
            {
                if (!IsThreadRoot(root)) continue;
                var thread = new CommentThread { Page = pc.Page, Root = root };
                if (!string.IsNullOrEmpty(root.Ref) && children.TryGetValue(root.Ref, out var direct))
                {
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    void Walk(List<AnnotationInfo> level)
                    {
                        foreach (var r in level)
                        {
                            thread.Replies.Add(r);
                            if (!string.IsNullOrEmpty(r.Ref) && seen.Add(r.Ref) && children.TryGetValue(r.Ref, out var grand))
                                Walk(grand);
                        }
                    }
                    Walk(direct);
                }
                thread.Replies.Sort((a, b) => a.Index.CompareTo(b.Index));
                thread.ReplyCount = thread.Replies.Count;
                if (hasQuery)
                {
                    bool rootMatches = CommentMatches(root, pc.Page, q);
                    var matching = thread.Replies.Where(r => CommentMatches(r, pc.Page, q)).ToList();
                    if (!rootMatches && matching.Count == 0) continue;
                    // If only replies match, keep the root as context but hide non-matching replies.
                    thread.VisibleReplies = rootMatches ? thread.Replies : matching;
                }
                else
                {
                    thread.VisibleReplies = thread.Replies;
                }
                threads.Add(thread);
            }
        }
        return threads;
    }

    private static string DateGroup(DateTimeOffset? modified)
    {
        if (modified is not { } d) return "Undated";
        var local = d.ToLocalTime().Date;
        var today = DateTimeOffset.Now.Date;
        if (local == today) return "Today";
        if (local == today.AddDays(-1)) return "Yesterday";
        if (local.Year == today.Year) return local.ToString("MMM d", CultureInfo.InvariantCulture);
        return local.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);
    }

    private static void SortThreads(List<CommentThread> threads, string sort)
    {
        switch (sort)
        {
            case "Date":
                foreach (var t in threads) t.GroupKey = DateGroup(t.Root.Modified);
                threads.Sort((a, b) =>
                {
                    int c = Nullable.Compare(b.Root.Modified, a.Root.Modified);
                    if (c != 0) return c;
                    c = a.Page.CompareTo(b.Page);
                    return c != 0 ? c : a.Root.Index.CompareTo(b.Root.Index);
                });
                break;
            case "Author":
                foreach (var t in threads) t.GroupKey = AuthorLabel(t.Root);
                threads.Sort((a, b) =>
                {
                    int c = string.Compare(a.GroupKey, b.GroupKey, StringComparison.OrdinalIgnoreCase);
                    if (c != 0) return c;
                    c = a.Page.CompareTo(b.Page);
                    return c != 0 ? c : a.Root.Index.CompareTo(b.Root.Index);
                });
                break;
            case "Type":
                foreach (var t in threads) t.GroupKey = CommentTypeLabel(t.Root);
                threads.Sort((a, b) =>
                {
                    int c = string.Compare(a.GroupKey, b.GroupKey, StringComparison.OrdinalIgnoreCase);
                    if (c != 0) return c;
                    c = a.Page.CompareTo(b.Page);
                    return c != 0 ? c : a.Root.Index.CompareTo(b.Root.Index);
                });
                break;
            case "Status":
                foreach (var t in threads) t.GroupKey = t.Root.HasState ? t.Root.ReviewState : "No status";
                threads.Sort((a, b) =>
                {
                    int c = string.Compare(a.GroupKey, b.GroupKey, StringComparison.OrdinalIgnoreCase);
                    if (c != 0) return c;
                    c = a.Page.CompareTo(b.Page);
                    return c != 0 ? c : a.Root.Index.CompareTo(b.Root.Index);
                });
                break;
            default:
                foreach (var t in threads) t.GroupKey = $"Page {t.Page + 1}";
                threads.Sort((a, b) =>
                {
                    int c = a.Page.CompareTo(b.Page);
                    return c != 0 ? c : a.Root.Index.CompareTo(b.Root.Index);
                });
                break;
        }
    }

    private static CommentItemVm BuildCommentRow(CommentThread thread)
    {
        var root = thread.Root;
        return new CommentItemVm
        {
            Page = thread.Page,
            AnnotationIndex = root.Index,
            Author = AuthorLabel(root),
            Snippet = CommentSnippet(root),
            Meta = CommentMeta(root, reply: false),
            PageLabel = $"p. {thread.Page + 1}",
            ReplyLabel = thread.ReplyCount switch { 0 => "", 1 => "1 reply", _ => $"{thread.ReplyCount} replies" },
            Icon = CommentIcon(root),
        };
    }

    private static CommentItemVm BuildReplyRow(AnnotationInfo reply, int page)
        => new()
        {
            IsReply = true,
            Page = page,
            AnnotationIndex = reply.Index,
            Author = AuthorLabel(reply),
            Snippet = CommentSnippet(reply),
            Meta = CommentMeta(reply, reply: true),
            Icon = SymbolRegular.Comment20,
        };

    // ------------------------------------------------------------------ comment actions

    private async Task ReplyToAnnotationAsync(int page, int index)
    {
        var s = _active;
        if (s is null) return;
        if (!s.CanAnnotate)
        {
            ShowToast("This document's security settings do not allow adding replies", ToastKind.Warning);
            return;
        }
        AnnotationInfo? info;
        try
        {
            var list = await s.GetAnnotationsAsync(page);
            info = list.FirstOrDefault(a => a.Index == index);
        }
        catch (Exception ex) { ShowToast(FriendlyError(ex), ToastKind.Warning); return; }
        if (info is null) return;
        string who = string.IsNullOrWhiteSpace(info.Author) ? "this comment" : info.Author.Trim();
        string excerpt = ShortenText(info.Contents, 70);
        string hint = excerpt.Length > 0
            ? $"Replying to {who}: “{excerpt}”. Replies are hidden from the page and appear beneath the comment in the Comments panel."
            : $"Replying to {who}. Replies are hidden from the page and appear beneath the comment in the Comments panel.";
        var text = await ShowOverlayAsync<string?>(Dialogs.BuildReply("Reply to comment", hint, r => CloseOverlay(r)));
        if (text is null) return;
        try
        {
            await s.AddReplyAsync(page, index, text);
            UpdateTitleUi();
            UpdateStatusBar();
            ShowToast("Reply posted");
        }
        catch (Exception ex) { await ShowAlertAsync("Couldn't post reply", FriendlyError(ex)); }
    }

    private async Task ChangeAnnotationStatusAsync(int page, int index, string state)
    {
        var s = _active;
        if (s is null) return;
        try
        {
            string stored = await s.SetAnnotationStatusAsync(page, index, state);
            UpdateTitleUi();
            UpdateStatusBar();
            bool cleared = string.Equals(stored, "None", StringComparison.OrdinalIgnoreCase);
            ShowToast(cleared ? "Review status cleared" : $"Review status: {stored}");
        }
        catch (Exception ex) { ShowToast(FriendlyError(ex), ToastKind.Warning); }
    }

    // ------------------------------------------------------------------ Fill & Sign

    private AnnotationColor _fillSignColor = SignatureColors.Black;

    private void FillSign_Click(object sender, RoutedEventArgs e) => ShowFillSignPalette();

    private (Button Button, Grid Icon) PaletteRow(string label, SymbolRegular icon, string hint, Action onClick)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var glyph = new Wpf.Ui.Controls.SymbolIcon { Symbol = icon, FontSize = 17, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        glyph.SetResourceReference(Wpf.Ui.Controls.SymbolIcon.ForegroundProperty, "App.Accent");
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5 };
        Grid.SetColumn(glyph, 0);
        Grid.SetColumn(text, 1);
        row.Children.Add(glyph);
        row.Children.Add(text);
        var b = new Button
        {
            Content = row,
            Height = 32,
            Margin = new Thickness(0, 0, 0, 4),
            Padding = new Thickness(9, 0, 9, 0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Style = (Style)FindResource("SecondaryButton"),
            ToolTip = hint,
        };
        b.Click += (_, _) => onClick();
        System.Windows.Automation.AutomationProperties.SetName(b, label);
        return (b, row);
    }

    private void ShowFillSignPalette()
    {
        ClosePalette();
        if (_active is null) return;
        var panel = new StackPanel { Width = 244 };
        var heading = new TextBlock { Text = "Fill & Sign", Margin = new Thickness(2, 0, 0, 8) };
        heading.SetResourceReference(FrameworkElement.StyleProperty, "DialogSectionHeader");
        panel.Children.Add(heading);

        panel.Children.Add(PaletteRow("Add text", SymbolRegular.TextFont20, "Place a typewriter text box on the page",
            () =>
            {
                ClosePalette();
                SetActiveTool(ToolKind.Typewriter);
                ShowToast("Click the page to add text", ToastKind.Info);
            }).Button);

        var divider = new Border { Height = 1, Margin = new Thickness(0, 6, 0, 9) };
        divider.SetResourceReference(Border.BackgroundProperty, "App.Divider");
        panel.Children.Add(divider);

        var markHeading = new TextBlock { Text = "Sign marks", Margin = new Thickness(2, 0, 0, 6) };
        markHeading.SetResourceReference(FrameworkElement.StyleProperty, "DialogSectionHeader");
        panel.Children.Add(markHeading);

        var colorRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
        foreach (var (key, name, color) in SignatureColors.All)
        {
            var swatch = color;
            bool selected = swatch.R == _fillSignColor.R && swatch.G == _fillSignColor.G && swatch.B == _fillSignColor.B;
            var b = new Button
            {
                Width = 26,
                Height = 26,
                Margin = new Thickness(0, 0, 4, 4),
                Padding = new Thickness(0),
                ToolTip = $"{name} mark",
                Style = (Style)FindResource("IconButtonSmall"),
            };
            var dotGrid = new Grid();
            if (selected)
            {
                var ring = new System.Windows.Shapes.Ellipse { Width = 22, Height = 22, StrokeThickness = 2 };
                ring.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "App.Accent");
                dotGrid.Children.Add(ring);
            }
            dotGrid.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = 13,
                Height = 13,
                Fill = new SolidColorBrush(Color.FromRgb(swatch.R, swatch.G, swatch.B)),
                Stroke = new SolidColorBrush(Color.FromArgb(46, 0, 0, 0)),
                StrokeThickness = 1,
            });
            b.Content = dotGrid;
            b.Click += (_, _) =>
            {
                _fillSignColor = swatch;
                // Refresh the popup so the ring moves to the chosen colour.
                ShowFillSignPalette();
            };
            colorRow.Children.Add(b);
        }
        panel.Children.Add(colorRow);

        var marks = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 4) };
        foreach (var (name, make, tip) in new (string Name, Func<AnnotationColor, SignatureProfile> Make, string Tip)[]
        {
            ("Check", SignatureShapes.Check, "Place a check mark"),
            ("Cross", SignatureShapes.Cross, "Place a cross mark"),
            ("Dot", SignatureShapes.Dot, "Place a dot mark"),
        })
        {
            var factory = make;
            var b = new Button
            {
                Content = name,
                Height = 28,
                Margin = new Thickness(0, 0, 4, 4),
                Padding = new Thickness(4, 0, 4, 0),
                FontSize = 11.5,
                ToolTip = tip,
                Style = (Style)FindResource("SecondaryButton"),
            };
            b.Click += (_, _) =>
            {
                var color = _fillSignColor;
                ActivateSignatureTool(factory(color), $"{name} mark ready — click on the page to place it");
            };
            marks.Children.Add(b);
        }
        panel.Children.Add(marks);

        panel.Children.Add(PaletteRow("Initials…", SymbolRegular.Person20, "Choose, create or place your initials",
            () => { ClosePalette(); _ = PickAndActivateSignatureAsync("Initials"); }).Button);
        panel.Children.Add(PaletteRow("Signature…", SymbolRegular.Signature20, "Choose, create or place your signature",
            () => { ClosePalette(); _ = PickAndActivateSignatureAsync("Signature"); }).Button);
        panel.Children.Add(PaletteRow("Manage signatures…", SymbolRegular.Options20, "Review or delete signatures saved on this computer",
            () => { ClosePalette(); _ = ManageSignaturesAsync(); }).Button);

        var hint = new TextBlock
        {
            Text = "Signatures and marks are drawn as ink on this computer — they are not cryptographic digital signatures.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 5, 6, 0),
            FontSize = 11,
        };
        hint.SetResourceReference(FrameworkElement.StyleProperty, "DialogBodyText");
        panel.Children.Add(hint);

        OpenPalettePopup(FillSignButton, panel);
    }

    private void ActivateSignatureTool(SignatureProfile profile, string? toast = null)
    {
        ClosePalette();
        DocView.PendingSignature = profile;
        SetActiveTool(ToolKind.Signature);
        if (!string.IsNullOrWhiteSpace(toast)) ShowToast(toast, ToastKind.Info);
    }

    private async Task PickAndActivateSignatureAsync(string kind)
    {
        string hint = kind == "Initials"
            ? "Choose the initials to place on the page, or create new ones."
            : "Choose the signature to place on the page, or create a new one.";
        var profile = await PickSignatureAsync(kind, hint);
        if (profile is null) return;
        ActivateSignatureTool(profile, $"{profile.Name} ready — click or drag on the page to place it");
    }

    /// <summary>Shows the saved-signature picker; creating a new one runs the signature pad and saves it locally.</summary>
    private async Task<SignatureProfile?> PickSignatureAsync(string kind, string hint, bool allowNew = true)
    {
        bool initials = string.Equals(kind, "Initials", StringComparison.OrdinalIgnoreCase);
        while (true)
        {
            var saved = SignatureStore.Load();
            var list = saved.Where(p => initials
                    ? string.Equals(p.Kind, "Initials", StringComparison.OrdinalIgnoreCase)
                    : !string.Equals(p.Kind, "Initials", StringComparison.OrdinalIgnoreCase)
                      && !string.Equals(p.Kind, "Symbol", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var pick = await ShowOverlayAsync<SignaturePick?>(Dialogs.BuildSignaturePicker(list, allowNew, hint, r => CloseOverlay(r),
                initials ? "Choose your initials" : "Choose a signature",
                initials ? (list.Count == 0 ? "Create initials" : "New initials…") : (list.Count == 0 ? "Create a signature" : "New signature…")));
            if (pick is null) return null;
            if (pick.Profile is not null) return pick.Profile;
            if (pick.CreateNew)
            {
                var created = await CreateSignatureAsync(initials);
                if (created is not null) return created;
                if (!allowNew) return null;
            }
        }
    }

    /// <summary>Runs the draw/type signature pad and saves the result in the local signature store.</summary>
    private async Task<SignatureProfile?> CreateSignatureAsync(bool initials)
    {
        string title = initials ? "Create initials" : "Create signature";
        string suggested = initials ? "Initials" : "Signature";
        var profile = await ShowOverlayAsync<SignatureProfile?>(Dialogs.BuildSignaturePad(
            title, initials ? "Initials" : "Signature", suggested, _fillSignColor, r => CloseOverlay(r)));
        if (profile is null) return null;
        try
        {
            var all = SignatureStore.Load();
            all.Add(profile);
            SignatureStore.Save(all);
        }
        catch (Exception ex)
        {
            await ShowAlertAsync("Couldn't save signature", FriendlyError(ex));
            return null;
        }
        ShowToast(initials ? "Initials saved on this computer" : "Signature saved on this computer");
        return profile;
    }

    private async Task ManageSignaturesAsync()
    {
        while (true)
        {
            var saved = SignatureStore.Load();
            if (saved.Count == 0)
            {
                ShowToast("No signatures are saved on this computer yet", ToastKind.Info);
                return;
            }
            var deleteId = await ShowOverlayAsync<string?>(Dialogs.BuildSignatureManager(saved, r => CloseOverlay(r)));
            if (string.IsNullOrEmpty(deleteId)) return;
            var remaining = saved.Where(p => !string.Equals(p.Id, deleteId, StringComparison.Ordinal)).ToList();
            try
            {
                SignatureStore.Save(remaining);
                ShowToast("Signature deleted");
            }
            catch (Exception ex)
            {
                await ShowAlertAsync("Couldn't delete signature", FriendlyError(ex));
                return;
            }
        }
    }

    /// <summary>Places the pending Fill & Sign signature (or picks one first) into the rectangle drawn on the page.</summary>
    private async Task CreateSignatureAsync(int page, PdfRect rect)
    {
        var s = _active;
        if (s is null) return;
        if (!s.CanAnnotate)
        {
            ShowToast("This document's security settings do not allow adding annotations", ToastKind.Warning);
            return;
        }
        var profile = DocView.PendingSignature;
        if (profile is null)
        {
            profile = await PickSignatureAsync("Signature", "Choose a signature to place on the page.");
            if (profile is null) return;
            DocView.PendingSignature = profile;
        }
        try
        {
            await s.AddSignatureAsync(page, rect, profile);
            UpdateTitleUi();
            UpdateStatusBar();
            ShowToast("Signature placed as drawn ink");
        }
        catch (Exception ex) { ShowToast(FriendlyError(ex), ToastKind.Warning); }
    }

    /// <summary>Fills a signature form field by placing the chosen signature as ink over the widget (visual only).</summary>
    private async Task FillSignatureFieldAsync(DocumentSession s, int page, int index, FormFieldInfo field)
    {
        if (!s.CanAnnotate)
        {
            ShowToast("This document's security settings do not allow adding annotations", ToastKind.Warning);
            return;
        }
        var list = await s.GetAnnotationsAsync(page);
        var widget = list.FirstOrDefault(a => a.Index == index && a.Subtype == 20);
        if (widget is null)
        {
            ShowToast("That signature field could not be located", ToastKind.Warning);
            return;
        }
        string hint = $"Choose a signature to place in “{field.DisplayName}”. It is drawn as ink over the field — Folio does not create cryptographic digital signatures.";
        var profile = await PickSignatureAsync("Signature", hint);
        if (profile is null) return;
        var fit = SignatureGeometry.FitInside(profile.Aspect, widget.Rect, 0.04);
        await s.AddSignatureAsync(page, fit, profile);
        UpdateTitleUi();
        UpdateStatusBar();
        ShowToast("Signature placed in field as drawn ink", ToastKind.Info);
    }
}
