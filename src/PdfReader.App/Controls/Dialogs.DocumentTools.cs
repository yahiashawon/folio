using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PdfReader.Core.Pdf;

namespace PdfReader.App.Controls;

public sealed record OrganizePagesRequest(IReadOnlyList<PagePlanEntry> Plan);
public sealed record BookmarksRequest(IReadOnlyList<BookmarkEntry> Entries);
public sealed record MetadataRequest(PdfDocumentProperties Properties);
public sealed record HeaderFooterRequest(HeaderFooterOptions Options);
public sealed record WatermarkRequest(WatermarkOptions Options);
public sealed record BatesRequest(BatesOptions Options);

public static partial class Dialogs
{
    // ------------------------------------------------------------------ shared document-tool helpers

    // Numeric boxes get enough room for 3-4 digit values (100, 144, 2000, page 1000) after the 10 px input padding.
    private static TextBox ProNumber(string text, double width = 68)
        => ProInput(text, false, 32).WithWidth(width);

    private static TextBox WithWidth(this TextBox tb, double width) { tb.Width = width; return tb; }

    private static FrameworkElement CompactField(string label, FrameworkElement input, double width)
    {
        var p = ProField(label, input, 8);
        p.Width = width;
        p.Margin = new Thickness(0, 0, 12, 8);
        return p;
    }

    private static (WrapPanel Panel, Func<AnnotationColor> Selected) ProColorPills(string group, AnnotationColor initial)
    {
        AnnotationColor selected = initial;
        var panel = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        var options = new (string Label, AnnotationColor Color)[]
        {
            ("Black", new AnnotationColor(0, 0, 0)),
            ("Dark gray", new AnnotationColor(64, 64, 64)),
            ("Gray", new AnnotationColor(128, 128, 128)),
            ("Blue", new AnnotationColor(20, 90, 200)),
            ("Red", new AnnotationColor(200, 40, 40)),
        };
        bool picked = false;
        foreach (var o in options)
        {
            bool isSel = !picked && o.Color == initial;
            if (isSel) picked = true;
            var color = o.Color;
            panel.Children.Add(Pill(o.Label, group, isSel, () => selected = color));
        }
        return (panel, () => selected);
    }

    private static bool TryParseRange(TextBox from, TextBox to, int pageCount, Border err, out int first, out int last)
    {
        first = 0; last = 0;
        if (!int.TryParse(from.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int f) ||
            !int.TryParse(to.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int t) ||
            f < 1 || t < 1 || f > pageCount || t > pageCount || f > t)
        {
            ShowError(err, $"Enter a valid page range between 1 and {pageCount}.");
            from.Focus();
            return false;
        }
        first = f - 1; last = t - 1;
        return true;
    }

    private static bool TryDouble(string text, out double value)
        => double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static (StackPanel Row, TextBox From, TextBox To) ProRangeRow(int pageCount, int currentPage)
    {
        var from = ProNumber("1");
        var to = ProNumber(pageCount.ToString(CultureInfo.InvariantCulture));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        row.Children.Add(InlineLabel("From page"));
        row.Children.Add(from);
        row.Children.Add(InlineLabel("to"));
        row.Children.Add(to);
        row.Children.Add(InlineLabel($"of {pageCount}"));
        return (row, from, to);
    }

    // ------------------------------------------------------------------ organize pages

    public static FrameworkElement BuildOrganizePagesDialog(IReadOnlyList<PageInfo> pages, int currentPage, Action<OrganizePagesRequest?> submit)
    {
        int pageCount = pages.Count;
        var root = new StackPanel { MinWidth = 520, MaxWidth = 620 };
        root.Children.Add(Title("Organize pages"));
        root.Children.Add(Body("Reorder, rotate, duplicate, insert blank pages or delete pages, then apply all changes at once. Page content is moved without re-rendering."));

        var plan = new List<PagePlanEntry>();
        for (int i = 0; i < pageCount; i++) plan.Add(new PagePlanEntry(i));
        int selected = Math.Clamp(currentPage, 0, Math.Max(0, pageCount - 1));
        var list = new ListBox { Height = 260, Margin = new Thickness(0, 12, 0, 0) }.Style<ListBox>("FlatListBox");
        root.Children.Add(list);
        var guard = false;

        string Label(PagePlanEntry e, int index)
        {
            int rot = PageOrganizer.NormalizeRotation(e.RotateDelta);
            string rotText = rot == 0 ? "" : $"  -  rotated {rot}\u00B0";
            if (e.Blank) return $"Page {index + 1}  -  Blank page ({e.Width:0} x {e.Height:0} pt)";
            double w = e.SourceIndex >= 0 && e.SourceIndex < pages.Count ? pages[e.SourceIndex].Width : 612;
            double h = e.SourceIndex >= 0 && e.SourceIndex < pages.Count ? pages[e.SourceIndex].Height : 792;
            return $"Page {index + 1}  -  Original page {e.SourceIndex + 1} ({w:0} x {h:0} pt){rotText}";
        }

        void Refresh(int select)
        {
            guard = true;
            try
            {
                list.ItemsSource = plan.Select(Label).ToList();
                selected = Math.Clamp(select, 0, Math.Max(0, plan.Count - 1));
                list.SelectedIndex = selected;
            }
            finally { guard = false; }
        }
        list.SelectionChanged += (_, _) => { if (!guard && list.SelectedIndex >= 0) selected = list.SelectedIndex; };
        Refresh(selected);
        var err = ErrorBanner("A document must keep at least one page.");
        root.Children.Add(err);

        var ops = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        ops.Children.Add(Btn("Move up", "SecondaryButton", () =>
        {
            if (selected <= 0) return;
            (plan[selected - 1], plan[selected]) = (plan[selected], plan[selected - 1]);
            Refresh(selected - 1);
        }));
        ops.Children.Add(Btn("Move down", "SecondaryButton", () =>
        {
            if (selected >= plan.Count - 1) return;
            (plan[selected + 1], plan[selected]) = (plan[selected], plan[selected + 1]);
            Refresh(selected + 1);
        }));
        ops.Children.Add(Btn("Rotate left", "SecondaryButton", () =>
        {
            plan[selected] = plan[selected] with { RotateDelta = PageOrganizer.NormalizeRotation(plan[selected].RotateDelta - 90) };
            Refresh(selected);
        }));
        ops.Children.Add(Btn("Rotate right", "SecondaryButton", () =>
        {
            plan[selected] = plan[selected] with { RotateDelta = PageOrganizer.NormalizeRotation(plan[selected].RotateDelta + 90) };
            Refresh(selected);
        }));
        ops.Children.Add(Btn("Duplicate", "SecondaryButton", () =>
        {
            plan.Insert(selected + 1, plan[selected]);
            Refresh(selected + 1);
        }));
        ops.Children.Add(Btn("Insert blank", "SecondaryButton", () =>
        {
            var cur = plan[selected];
            double w = cur.Blank ? cur.Width : cur.SourceIndex >= 0 && cur.SourceIndex < pages.Count ? pages[cur.SourceIndex].Width : 612;
            double h = cur.Blank ? cur.Height : cur.SourceIndex >= 0 && cur.SourceIndex < pages.Count ? pages[cur.SourceIndex].Height : 792;
            plan.Insert(selected + 1, new PagePlanEntry(-1, 0, true, w, h));
            Refresh(selected + 1);
        }));
        ops.Children.Add(Btn("Delete", "SecondaryButton", () =>
        {
            if (plan.Count <= 1) { ShowError(err, "A document must keep at least one page."); return; }
            plan.RemoveAt(selected);
            Refresh(Math.Min(selected, plan.Count - 1));
        }));
        root.Children.Add(ops);
        root.Children.Add(Hint("Duplicate copies the page and its content. Applying the changes rewrites the saved file; the usual backup is kept.", 6));
        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => submit(null)),
            Btn("Apply changes", "PrimaryButton", () => submit(new OrganizePagesRequest(plan.ToList())), isDefault: true)));
        return root;
    }

    // ------------------------------------------------------------------ bookmarks

    public static FrameworkElement BuildBookmarksDialog(IReadOnlyList<BookmarkEntry> initial, int currentPage, int pageCount, Action<BookmarksRequest?> submit)
    {
        pageCount = Math.Max(1, pageCount);
        currentPage = Math.Clamp(currentPage, 0, pageCount - 1);
        var root = new StackPanel { MinWidth = 560, MaxWidth = 680 };
        root.Children.Add(Title("Bookmarks"));
        root.Children.Add(Body("Bookmarks appear in the Outline sidebar and in the bookmarks panel of other PDF readers. Leave the list empty to remove all bookmarks."));

        var entries = initial.ToList();
        var list = new ListBox { Height = 190, Margin = new Thickness(0, 12, 0, 0) }.Style<ListBox>("FlatListBox");
        root.Children.Add(list);
        var guard = false;

        var titleBox = ProInput();
        var pageBox = ProNumber((currentPage + 1).ToString(CultureInfo.InvariantCulture), 72);
        var levelBox = ProNumber("0", 52);
        var boldCheck = ProCheck("Bold", false);
        var italicCheck = ProCheck("Italic", false);
        var openCheck = ProCheck("Open children", false);

        string Label(BookmarkEntry e, int index)
        {
            string indent = new(' ', Math.Clamp(e.Level, 0, 12) * 3);
            string style = (e.Bold || e.Italic) ? "  *" : "";
            return $"{indent}{index + 1}. {e.Title}  (page {e.PageIndex + 1}){style}";
        }

        void LoadSelected()
        {
            if (entries.Count == 0)
            {
                titleBox.Text = "";
                pageBox.Text = (currentPage + 1).ToString(CultureInfo.InvariantCulture);
                levelBox.Text = "0";
                boldCheck.IsChecked = false; italicCheck.IsChecked = false; openCheck.IsChecked = false;
                return;
            }
            int i = Math.Clamp(list.SelectedIndex, 0, entries.Count - 1);
            var e = entries[i];
            titleBox.Text = e.Title;
            pageBox.Text = (e.PageIndex + 1).ToString(CultureInfo.InvariantCulture);
            levelBox.Text = e.Level.ToString(CultureInfo.InvariantCulture);
            boldCheck.IsChecked = e.Bold; italicCheck.IsChecked = e.Italic; openCheck.IsChecked = e.Open;
        }

        void Refresh(int select)
        {
            guard = true;
            try
            {
                list.ItemsSource = entries.Select(Label).ToList();
                if (entries.Count > 0) list.SelectedIndex = Math.Clamp(select, 0, entries.Count - 1);
            }
            finally { guard = false; }
            LoadSelected();
        }
        list.SelectionChanged += (_, _) => { if (!guard) LoadSelected(); };
        Refresh(entries.Count > 0 ? 0 : -1);

        root.Children.Add(ProField("Title", titleBox, 8));
        var attrs = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        attrs.Children.Add(CompactField("Page", pageBox, 92));
        attrs.Children.Add(CompactField("Level (0 = top)", levelBox, 126));
        var checks = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 20, 0, 0) };
        boldCheck.Margin = new Thickness(0, 0, 10, 0);
        italicCheck.Margin = new Thickness(0, 0, 10, 0);
        openCheck.Margin = new Thickness(0, 0, 10, 0);
        checks.Children.Add(boldCheck); checks.Children.Add(italicCheck); checks.Children.Add(openCheck);
        attrs.Children.Add(checks);
        root.Children.Add(attrs);
        var err = ErrorBanner("Enter a title, a valid page number and a level.");
        root.Children.Add(err);

        bool ReadForm(out BookmarkEntry entry)
        {
            entry = new BookmarkEntry("", 0, 0);
            string title = titleBox.Text.Trim();
            if (title.Length == 0) { ShowError(err, "Enter a bookmark title."); titleBox.Focus(); return false; }
            if (!int.TryParse(pageBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int p) || p < 1 || p > pageCount)
            { ShowError(err, $"Enter a page number between 1 and {pageCount}."); pageBox.Focus(); return false; }
            if (!int.TryParse(levelBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int level) || level < 0 || level > 8)
            { ShowError(err, "Enter a level between 0 and 8."); levelBox.Focus(); return false; }
            entry = new BookmarkEntry(title, p - 1, level, boldCheck.IsChecked == true, italicCheck.IsChecked == true, openCheck.IsChecked == true);
            ShowError(err, null);
            return true;
        }

        var ops = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        ops.Children.Add(Btn("Add", "SecondaryButton", () =>
        {
            if (!ReadForm(out var e)) return;
            entries.Add(e);
            Refresh(entries.Count - 1);
        }));
        ops.Children.Add(Btn("Update selected", "SecondaryButton", () =>
        {
            if (entries.Count == 0) return;
            if (!ReadForm(out var e)) return;
            int i = Math.Max(0, list.SelectedIndex);
            entries[i] = e;
            Refresh(i);
        }));
        ops.Children.Add(Btn("Delete", "SecondaryButton", () =>
        {
            if (entries.Count == 0) return;
            int i = Math.Max(0, list.SelectedIndex);
            entries.RemoveAt(i);
            Refresh(Math.Min(i, entries.Count - 1));
        }));
        ops.Children.Add(Btn("Move up", "SecondaryButton", () =>
        {
            int i = list.SelectedIndex;
            if (i <= 0) return;
            (entries[i - 1], entries[i]) = (entries[i], entries[i - 1]);
            Refresh(i - 1);
        }));
        ops.Children.Add(Btn("Move down", "SecondaryButton", () =>
        {
            int i = list.SelectedIndex;
            if (i < 0 || i >= entries.Count - 1) return;
            (entries[i + 1], entries[i]) = (entries[i], entries[i + 1]);
            Refresh(i + 1);
        }));
        root.Children.Add(ops);
        root.Children.Add(Hint("Level 0 is a top-level bookmark; level 1 is a child of the previous top-level bookmark, level 2 a child of that level-1 bookmark, and so on. Select a bookmark to edit it, then choose Update selected.", 6));
        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => submit(null)),
            Btn("Save bookmarks", "PrimaryButton", () => submit(new BookmarksRequest(entries.ToList())), isDefault: true)));
        return root;
    }

    // ------------------------------------------------------------------ document properties (metadata)

    public static FrameworkElement BuildMetadataDialog(PdfDocumentProperties props, Action<MetadataRequest?> submit)
    {
        var root = new StackPanel { MinWidth = 520, MaxWidth = 640 };
        root.Children.Add(Title("Document properties"));
        root.Children.Add(Body("Information stored in the PDF Info dictionary and the document language tag. Leave a field empty to remove it."));

        var title = ProInput(props.Title);
        var author = ProInput(props.Author);
        var subject = ProInput(props.Subject);
        var keywords = ProInput(props.Keywords);
        var creator = ProInput(props.Creator);
        var producer = ProInput(props.Producer);
        var language = ProInput(props.Language);
        var created = ProInput(props.CreationDate);
        var modified = ProInput(props.ModificationDate);

        var form = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        form.Children.Add(ProField("Title", title));
        form.Children.Add(ProField("Author", author));
        form.Children.Add(ProField("Subject", subject));
        form.Children.Add(ProField("Keywords (comma separated)", keywords));
        var row = new WrapPanel();
        row.Children.Add(CompactField("Creator", creator.WithWidth(236), 248));
        row.Children.Add(CompactField("Producer", producer.WithWidth(236), 248));
        var row2 = new WrapPanel();
        row2.Children.Add(CompactField("Language (for example en-US)", language.WithWidth(236), 248));
        row2.Children.Add(CompactField("Creation date", created.WithWidth(236), 248));
        form.Children.Add(row);
        form.Children.Add(row2);
        form.Children.Add(ProField("Modification date", modified));
        root.Children.Add(ProScroll(form, 360));
        root.Children.Add(Hint("Dates are PDF date strings such as D:20261223153000+06'00' (or D:20261223153000Z). Unicode titles and authors are stored as UTF-16 text strings.", 6));
        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => submit(null)),
            Btn("Save properties", "PrimaryButton", () => submit(new MetadataRequest(new PdfDocumentProperties(
                title.Text.Trim(), author.Text.Trim(), subject.Text.Trim(), keywords.Text.Trim(),
                creator.Text.Trim(), producer.Text.Trim(), created.Text.Trim(), modified.Text.Trim(), language.Text.Trim()))), isDefault: true)));
        return root;
    }

    // ------------------------------------------------------------------ header & footer

    public static FrameworkElement BuildHeaderFooterDialog(int pageCount, int currentPage, string fileName, Action<HeaderFooterRequest?> submit)
    {
        pageCount = Math.Max(1, pageCount);
        currentPage = Math.Clamp(currentPage, 0, pageCount - 1);
        var root = new StackPanel { MinWidth = 620, MaxWidth = 700 };
        root.Children.Add(Title("Header & footer"));
        root.Children.Add(Body("Add text to the top and bottom margins of every page, or a page range. Tokens: {page}, {pages}, {date}, {time}, {title}, {filename}, {author}, {subject}."));

        TextBox Input(string initial = "") => ProInput(initial);

        FrameworkElement Trio(string heading, out TextBox left, out TextBox center, out TextBox right, string l = "", string c = "", string r = "")
        {
            root.Children.Add(SectionHeader(heading, 14));
            var g = new Grid();
            for (int i = 0; i < 3; i++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            left = Input(l); center = Input(c); right = Input(r);
            var cols = new[] { ("Left", left), ("Center", center), ("Right", right) };
            for (int i = 0; i < 3; i++)
            {
                var f = ProField(cols[i].Item1, cols[i].Item2, 6);
                f.Margin = new Thickness(i == 0 ? 0 : 6, 0, i == 2 ? 0 : 6, 0);
                Grid.SetColumn(f, i);
                g.Children.Add(f);
            }
            return g;
        }
        root.Children.Add(Trio("Header", out var lh, out var ch, out var rh, "", "{title}", ""));
        root.Children.Add(Trio("Footer", out var lf, out var cf, out var rf, "", "Page {page} of {pages}", ""));

        var fs = ProNumber("9", 68);
        var margin = ProNumber("28", 68);
        var opacity = ProNumber("100", 72);
        var firstBox = ProNumber("1", 72);
        var lastBox = ProNumber(pageCount.ToString(CultureInfo.InvariantCulture), 72);
        var bold = ProCheck("Bold", false);
        var opts = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        opts.Children.Add(CompactField("Font size", fs, 88));
        opts.Children.Add(CompactField("Margin (pt)", margin, 88));
        opts.Children.Add(CompactField("Opacity %", opacity, 92));
        opts.Children.Add(CompactField("From page", firstBox, 92));
        opts.Children.Add(CompactField("To page", lastBox, 92));
        opts.Children.Add(bold);
        root.Children.Add(opts);
        var (colors, selectedColor) = ProColorPills("FolioHfColor", new AnnotationColor(64, 64, 64));
        root.Children.Add(Label("Color"));
        root.Children.Add(colors);
        var err = ErrorBanner("Enter a valid page range.");
        root.Children.Add(err);

        void Ok()
        {
            if (!TryParseRange(firstBox, lastBox, pageCount, err, out int first, out int last)) return;
            if (!TryDouble(fs.Text, out double fontSize) || fontSize < 4 || fontSize > 144) { ShowError(err, "Enter a font size between 4 and 144."); fs.Focus(); return; }
            if (!TryDouble(margin.Text, out double marginValue) || marginValue < 0 || marginValue > 300) { ShowError(err, "Enter a margin between 0 and 300 points."); margin.Focus(); return; }
            if (!TryDouble(opacity.Text, out double op) || op < 1 || op > 100) { ShowError(err, "Enter an opacity between 1 and 100."); opacity.Focus(); return; }
            string[] texts = { lh.Text, ch.Text, rh.Text, lf.Text, cf.Text, rf.Text };
            if (texts.All(string.IsNullOrWhiteSpace)) { ShowError(err, "Enter text for at least one header or footer position."); lh.Focus(); return; }
            submit(new HeaderFooterRequest(new HeaderFooterOptions
            {
                LeftHeader = lh.Text, CenterHeader = ch.Text, RightHeader = rh.Text,
                LeftFooter = lf.Text, CenterFooter = cf.Text, RightFooter = rf.Text,
                FontSize = fontSize, Margin = marginValue, Opacity = op / 100.0, Bold = bold.IsChecked == true,
                Color = selectedColor(), FirstPage = first, LastPage = last,
                Timestamp = DateTimeOffset.Now, FileName = fileName,
            }));
        }
        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => submit(null)),
            Btn("Add header & footer", "PrimaryButton", Ok, isDefault: true)));
        return root;
    }

    // ------------------------------------------------------------------ watermark

    public static FrameworkElement BuildWatermarkDialog(int pageCount, int currentPage, Action<WatermarkRequest?> submit)
    {
        pageCount = Math.Max(1, pageCount);
        currentPage = Math.Clamp(currentPage, 0, pageCount - 1);
        var root = new StackPanel { MinWidth = 540, MaxWidth = 640 };
        root.Children.Add(Title("Watermark"));
        root.Children.Add(Body("Stamp text across the page, centered or tiled, on top of or behind the existing content."));
        var text = ProInput("");
        root.Children.Add(ProField("Watermark text", text, 6));
        root.Children.Add(Hint("Text uses the standard Helvetica font (WinAnsi characters). Characters outside that set are shown as ?.", 0));

        var fs = ProNumber("72", 68);
        var angle = ProNumber("45", 72);
        var opacity = ProNumber("15", 68);
        var spacing = ProNumber("", 72);
        var firstBox = ProNumber("1", 68);
        var lastBox = ProNumber(pageCount.ToString(CultureInfo.InvariantCulture), 68);
        var bold = ProCheck("Bold", false);
        var tile = ProCheck("Tile across the page", false);
        var behind = ProCheck("Place behind page content", false);
        spacing.IsEnabled = false;
        tile.Checked += (_, _) => spacing.IsEnabled = true;
        tile.Unchecked += (_, _) => spacing.IsEnabled = false;
        var opts = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        opts.Children.Add(CompactField("Font size", fs, 88));
        opts.Children.Add(CompactField("Angle (degrees)", angle, 92));
        opts.Children.Add(CompactField("Opacity %", opacity, 88));
        opts.Children.Add(CompactField("Tile spacing (pt)", spacing, 92));
        opts.Children.Add(CompactField("From page", firstBox, 88));
        opts.Children.Add(CompactField("To page", lastBox, 88));
        root.Children.Add(opts);
        var checks = new WrapPanel { Margin = new Thickness(0, 2, 0, 4) };
        checks.Children.Add(bold); checks.Children.Add(tile); checks.Children.Add(behind);
        root.Children.Add(checks);
        var (colors, selectedColor) = ProColorPills("FolioWmColor", new AnnotationColor(128, 128, 128));
        root.Children.Add(Label("Color"));
        root.Children.Add(colors);
        root.Children.Add(Hint("Angle is measured counter-clockwise on screen: 45 rises from bottom-left to top-right, -45 falls from top-left to bottom-right.", 0));
        var err = ErrorBanner("Enter watermark text and a valid page range.");
        root.Children.Add(err);

        void Ok()
        {
            string value = text.Text.Trim();
            if (value.Length == 0) { ShowError(err, "Enter the watermark text."); text.Focus(); return; }
            if (!TryParseRange(firstBox, lastBox, pageCount, err, out int first, out int last)) return;
            if (!TryDouble(fs.Text, out double fontSize) || fontSize < 4 || fontSize > 500) { ShowError(err, "Enter a font size between 4 and 500."); fs.Focus(); return; }
            if (!TryDouble(angle.Text, out double angleValue) || angleValue < -180 || angleValue > 180) { ShowError(err, "Enter an angle between -180 and 180 degrees."); angle.Focus(); return; }
            if (!TryDouble(opacity.Text, out double op) || op < 1 || op > 100) { ShowError(err, "Enter an opacity between 1 and 100."); opacity.Focus(); return; }
            double tileSpacing = 0;
            if (tile.IsChecked == true && spacing.Text.Trim().Length > 0)
            {
                if (!TryDouble(spacing.Text, out tileSpacing) || tileSpacing < 0 || tileSpacing > 2000) { ShowError(err, "Enter a tile spacing between 0 and 2000 points, or leave it blank for automatic spacing."); spacing.Focus(); return; }
            }
            submit(new WatermarkRequest(new WatermarkOptions
            {
                Text = value, FontSize = fontSize, Angle = angleValue, Opacity = op / 100.0,
                Tile = tile.IsChecked == true, TileSpacing = tileSpacing, BehindContent = behind.IsChecked == true,
                Bold = bold.IsChecked == true, Color = selectedColor(), FirstPage = first, LastPage = last,
            }));
        }
        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => submit(null)),
            Btn("Add watermark", "PrimaryButton", Ok, isDefault: true)));
        return root;
    }

    // ------------------------------------------------------------------ Bates numbering

    public static FrameworkElement BuildBatesDialog(int pageCount, int currentPage, Action<BatesRequest?> submit)
    {
        pageCount = Math.Max(1, pageCount);
        currentPage = Math.Clamp(currentPage, 0, pageCount - 1);
        var root = new StackPanel { MinWidth = 580, MaxWidth = 660 };
        root.Children.Add(Title("Bates numbering"));
        root.Children.Add(Body("Add a sequential identification number with an optional prefix and suffix to each page. The number increases by one for every page in the range."));

        var prefix = ProInput("");
        var suffix = ProInput("");
        var start = ProNumber("1", 76);
        var digits = ProNumber("6", 50);
        var fs = ProNumber("9", 68);
        var margin = ProNumber("28", 68);
        var opacity = ProNumber("100", 72);
        var firstBox = ProNumber("1", 70);
        var lastBox = ProNumber(pageCount.ToString(CultureInfo.InvariantCulture), 70);
        var bold = ProCheck("Bold", false);

        var top = new WrapPanel();
        top.Children.Add(CompactField("Prefix", prefix.WithWidth(200), 210));
        top.Children.Add(CompactField("Suffix", suffix.WithWidth(200), 210));
        root.Children.Add(top);
        var opts = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
        opts.Children.Add(CompactField("Start number", start, 96));
        opts.Children.Add(CompactField("Digits", digits, 66));
        opts.Children.Add(CompactField("Font size", fs, 88));
        opts.Children.Add(CompactField("Margin (pt)", margin, 88));
        opts.Children.Add(CompactField("Opacity %", opacity, 92));
        opts.Children.Add(CompactField("From page", firstBox, 90));
        opts.Children.Add(CompactField("To page", lastBox, 90));
        opts.Children.Add(bold);
        root.Children.Add(opts);

        string position = "BottomRight";
        root.Children.Add(SectionHeader("Position", 8));
        var posPanel = new WrapPanel();
        foreach (var (label, value) in new[] { ("Top left", "TopLeft"), ("Top center", "TopCenter"), ("Top right", "TopRight"), ("Bottom left", "BottomLeft"), ("Bottom center", "BottomCenter"), ("Bottom right", "BottomRight") })
        {
            string v = value;
            posPanel.Children.Add(Pill(label, "FolioBatesPos", value == position, () => position = v));
        }
        root.Children.Add(posPanel);
        var (colors, selectedColor) = ProColorPills("FolioBatesColor", new AnnotationColor(0, 0, 0));
        root.Children.Add(Label("Color"));
        root.Children.Add(colors);

        var preview = new TextBlock { FontSize = 13, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
        preview.SetResourceReference(TextBlock.ForegroundProperty, "App.TextSecondary");
        root.Children.Add(preview);
        void UpdatePreview()
        {
            string p = prefix.Text ?? "";
            string s = suffix.Text ?? "";
            long n = long.TryParse(start.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed) && parsed >= 0 ? parsed : 0;
            int d = int.TryParse(digits.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int dp) ? Math.Clamp(dp, 1, 12) : 6;
            preview.Text = "Preview: " + p + n.ToString("D" + d, CultureInfo.InvariantCulture) + s;
        }
        prefix.TextChanged += (_, _) => UpdatePreview();
        suffix.TextChanged += (_, _) => UpdatePreview();
        start.TextChanged += (_, _) => UpdatePreview();
        digits.TextChanged += (_, _) => UpdatePreview();
        UpdatePreview();

        var err = ErrorBanner("Enter a valid page range.");
        root.Children.Add(err);
        void Ok()
        {
            if (!TryParseRange(firstBox, lastBox, pageCount, err, out int first, out int last)) return;
            if (!long.TryParse(start.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long startValue) || startValue < 0 || startValue > 999999999999)
            { ShowError(err, "Enter a start number of zero or more."); start.Focus(); return; }
            if (!int.TryParse(digits.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int dg) || dg < 1 || dg > 12)
            { ShowError(err, "Enter between 1 and 12 digits."); digits.Focus(); return; }
            if (!TryDouble(fs.Text, out double fontSize) || fontSize < 4 || fontSize > 144) { ShowError(err, "Enter a font size between 4 and 144."); fs.Focus(); return; }
            if (!TryDouble(margin.Text, out double marginValue) || marginValue < 0 || marginValue > 300) { ShowError(err, "Enter a margin between 0 and 300 points."); margin.Focus(); return; }
            if (!TryDouble(opacity.Text, out double op) || op < 1 || op > 100) { ShowError(err, "Enter an opacity between 1 and 100."); opacity.Focus(); return; }
            submit(new BatesRequest(new BatesOptions
            {
                Prefix = prefix.Text, Suffix = suffix.Text, StartNumber = startValue, Digits = dg, Position = position,
                FontSize = fontSize, Margin = marginValue, Opacity = op / 100.0, Bold = bold.IsChecked == true,
                Color = selectedColor(), FirstPage = first, LastPage = last,
            }));
        }
        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => submit(null)),
            Btn("Add Bates numbering", "PrimaryButton", Ok, isDefault: true)));
        return root;
    }
}
