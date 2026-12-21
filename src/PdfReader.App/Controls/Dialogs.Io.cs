using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using PdfReader.App.Models;
using PdfReader.App.Services;
using PdfReader.Core.Pdf;
using SymbolIcon = Wpf.Ui.Controls.SymbolIcon;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace PdfReader.App.Controls;

// Dialogs added in 1.1: insert pages, export, attachments and print options.
public static partial class Dialogs
{
    // ------------------------------------------------------------------ shared bits

    private static RadioButton Pill(string label, string group, bool selected, Action onSelect)
    {
        var rb = new RadioButton
        {
            Content = label,
            GroupName = group,
            IsChecked = selected,
            Margin = new Thickness(0, 0, 8, 8),
        }.Style<RadioButton>("RadioPill");
        rb.Checked += (_, _) => onSelect();
        return rb;
    }

    private static TextBlock InlineLabel(string text)
    {
        var tb = new TextBlock { Text = text, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        tb.SetResourceReference(FrameworkElement.StyleProperty, "DialogLabelText");
        return tb;
    }

    private static TextBlock Hint(string text, double top = 0)
    {
        var tb = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 0) };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "App.TextTertiary");
        return tb;
    }

    private static Button IconActionButton(SymbolRegular symbol, string tip, Action onClick, bool enabled = true)
    {
        var icon = new SymbolIcon { Symbol = symbol, FontSize = 14 };
        var b = new Button
        {
            Content = icon,
            Width = 30,
            Height = 30,
            Padding = new Thickness(0),
            ToolTip = tip,
            IsEnabled = enabled,
        }.Style<Button>("IconButtonSmall");
        b.Click += (_, _) => onClick();
        return b;
    }

    /// <summary>All pages / current page / custom range picker shared by Export and Print.</summary>
    private sealed class PageRangePicker
    {
        private readonly RadioButton _all;
        private readonly RadioButton _current;
        private readonly RadioButton _custom;
        private readonly TextBox _from;
        private readonly TextBox _to;
        private readonly int _pageCount;
        private readonly int _currentPage;

        public FrameworkElement Element { get; }

        public PageRangePicker(string group, int pageCount, int currentPage, int first, int last)
        {
            _pageCount = Math.Max(1, pageCount);
            _currentPage = Math.Clamp(currentPage, 0, _pageCount - 1);
            if (last < 0) { first = 0; last = _pageCount - 1; }
            first = Math.Clamp(first, 0, _pageCount - 1);
            last = Math.Clamp(last, first, _pageCount - 1);
            bool isAll = first <= 0 && last >= _pageCount - 1;
            bool isCurrent = first == _currentPage && last == _currentPage;

            _all = Pill("All pages", group, isAll, () => { });
            _current = Pill($"Current page ({_currentPage + 1})", group, !isAll && isCurrent, () => { });
            _custom = Pill("Pages", group, !isAll && !isCurrent, () => { });
            var pills = new WrapPanel();
            pills.Children.Add(_all);
            pills.Children.Add(_current);
            pills.Children.Add(_custom);

            _from = new TextBox { Text = (first + 1).ToString(CultureInfo.InvariantCulture), Width = 64, Margin = new Thickness(0, 0, 8, 0) }.Style<TextBox>("InputBox");
            _to = new TextBox { Text = (last + 1).ToString(CultureInfo.InvariantCulture), Width = 64, Margin = new Thickness(0, 0, 8, 0) }.Style<TextBox>("InputBox");
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
            row.Children.Add(InlineLabel("From"));
            row.Children.Add(_from);
            row.Children.Add(InlineLabel("to"));
            row.Children.Add(_to);
            row.Children.Add(InlineLabel($"of {_pageCount}"));

            void SyncRow() => row.IsEnabled = _custom.IsChecked == true;
            _all.Checked += (_, _) => SyncRow();
            _current.Checked += (_, _) => SyncRow();
            _custom.Checked += (_, _) => { SyncRow(); _from.Focus(); };
            SyncRow();

            var panel = new StackPanel();
            panel.Children.Add(pills);
            panel.Children.Add(row);
            Element = panel;
        }

        public bool TryRead(out int first, out int last)
        {
            if (_all.IsChecked == true)
            {
                first = 0;
                last = _pageCount - 1;
                return true;
            }
            if (_current.IsChecked == true)
            {
                first = last = _currentPage;
                return true;
            }
            first = last = -1;
            if (!int.TryParse(_from.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int f) ||
                !int.TryParse(_to.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int t)) return false;
            if (f < 1 || t < 1 || f > _pageCount || t > _pageCount || f > t) return false;
            first = f - 1;
            last = t - 1;
            return true;
        }
    }

    // ------------------------------------------------------------------ insert pages from file

    public static FrameworkElement BuildInsertPages(string sourceName, int sourcePages, int targetPages, int currentPage, Action<InsertPagesRequest?> submit)
    {
        targetPages = Math.Max(1, targetPages);
        sourcePages = Math.Max(1, sourcePages);
        currentPage = Math.Clamp(currentPage, 0, targetPages - 1);

        var root = new StackPanel { MinWidth = 460, MaxWidth = 560 };
        root.Children.Add(Title("Insert pages from file"));
        root.Children.Add(Body($"Choose where the pages of “{sourceName}” ({sourcePages} {(sourcePages == 1 ? "page" : "pages")}) go in this {targetPages}-page document."));

        root.Children.Add(SectionHeader("Insert", 20));
        var rbBefore = Pill("Before page", "FolioInsertPos", true, () => { });
        var rbAfter = Pill("After page", "FolioInsertPos", false, () => { });
        var rbEnd = Pill("At the end", "FolioInsertPos", false, () => { });
        var posPills = new WrapPanel();
        posPills.Children.Add(rbBefore);
        posPills.Children.Add(rbAfter);
        posPills.Children.Add(rbEnd);
        root.Children.Add(posPills);

        var posBox = new TextBox
        {
            Text = (currentPage + 1).ToString(CultureInfo.InvariantCulture),
            Width = 72,
        }.Style<TextBox>("InputBox");
        var posRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        posRow.Children.Add(InlineLabel("Page"));
        posRow.Children.Add(posBox);
        var posHint = Hint($"(1 – {targetPages}; used with Before / After)");
        posHint.VerticalAlignment = VerticalAlignment.Center;
        posHint.Margin = new Thickness(6, 0, 0, 0);
        posRow.Children.Add(posHint);
        root.Children.Add(posRow);

        root.Children.Add(SectionHeader("Pages from the file", 18));
        var pagesBox = new TextBox { Margin = new Thickness(0, 0, 0, 0) }.Style<TextBox>("InputBox");
        pagesBox.SetValue(FrameworkElement.ToolTipProperty, "Leave empty to insert every page");
        root.Children.Add(pagesBox);
        root.Children.Add(Hint("Leave empty to insert every page, or type page numbers and ranges like 1-3, 5. Pages are inserted in the order you type them.", 6));

        var err = ErrorBanner($"Enter a valid page number from 1 to {targetPages}.");
        root.Children.Add(err);

        void TryInsert()
        {
            int insertAt;
            if (rbEnd.IsChecked == true)
            {
                insertAt = targetPages;
            }
            else
            {
                if (!int.TryParse(posBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n < 1 || n > targetPages)
                {
                    ShowError(err, $"Enter a page number from 1 to {targetPages}, or choose “At the end”.");
                    posBox.Focus();
                    posBox.SelectAll();
                    return;
                }
                insertAt = rbBefore.IsChecked == true ? n - 1 : n;
            }

            int[]? pages = null;
            if (!string.IsNullOrWhiteSpace(pagesBox.Text))
            {
                if (!TryParsePageList(pagesBox.Text, sourcePages, out var parsed))
                {
                    ShowError(err, $"Enter pages from the file between 1 and {sourcePages}, like 1-3, 5.");
                    pagesBox.Focus();
                    pagesBox.SelectAll();
                    return;
                }
                pages = parsed;
            }
            submit(new InsertPagesRequest(insertAt, pages));
        }

        posBox.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { TryInsert(); e.Handled = true; } };
        pagesBox.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { TryInsert(); e.Handled = true; } };
        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => submit(null)),
            Btn("Insert pages", "PrimaryButton", TryInsert)));
        FocusOnLoad(posBox);
        posBox.Loaded += (_, _) => posBox.SelectAll();
        return root;
    }

    // ------------------------------------------------------------------ export

    public static FrameworkElement BuildExport(int pageCount, int currentPage, Action<ExportRequest?> submit)
    {
        pageCount = Math.Max(1, pageCount);
        var root = new StackPanel { MinWidth = 500, MaxWidth = 620 };
        root.Children.Add(Title("Export"));
        root.Children.Add(Body("Save the text of this PDF as a plain-text file, or save every chosen page as an image."));

        root.Children.Add(SectionHeader("Format", 20));
        var imageOptions = new StackPanel();
        var rbText = Pill("Plain text (.txt)", "FolioExportKind", true, () => imageOptions.IsEnabled = false);
        var rbImages = Pill("Page images (PNG / JPEG)", "FolioExportKind", false, () => imageOptions.IsEnabled = true);
        var kindRow = new WrapPanel();
        kindRow.Children.Add(rbText);
        kindRow.Children.Add(rbImages);
        root.Children.Add(kindRow);

        root.Children.Add(SectionHeader("Pages", 14));
        var range = new PageRangePicker("FolioExportRange", pageCount, currentPage, 0, pageCount - 1);
        root.Children.Add(range.Element);

        imageOptions.Children.Add(SectionHeader("Image options", 14));
        int dpi = 150;
        var dpiRow = new WrapPanel();
        foreach (int value in new[] { 72, 150, 300, 600 })
        {
            int v = value;
            dpiRow.Children.Add(Pill($"{v} DPI", "FolioExportDpi", v == dpi, () => dpi = v));
        }
        imageOptions.Children.Add(dpiRow);

        string format = "png";
        var formatRow = new WrapPanel();
        var rbPng = Pill("PNG (lossless)", "FolioExportImg", true, () => format = "png");
        var rbJpeg = Pill("JPEG (smaller)", "FolioExportImg", false, () => format = "jpeg");
        formatRow.Children.Add(rbPng);
        formatRow.Children.Add(rbJpeg);
        imageOptions.Children.Add(formatRow);

        var annotBox = new CheckBox
        {
            Content = "Include annotations and markup",
            IsChecked = true,
            Margin = new Thickness(0, 4, 0, 0),
        }.Style<CheckBox>("FluentCheckBox");
        imageOptions.Children.Add(annotBox);
        imageOptions.Children.Add(Hint("Resolution, file type and annotations apply when exporting page images.", 4));
        imageOptions.IsEnabled = false;
        root.Children.Add(imageOptions);

        var err = ErrorBanner("Enter a valid page range.");
        root.Children.Add(err);

        void TryExport()
        {
            if (!range.TryRead(out int first, out int last))
            {
                ShowError(err, $"Enter pages between 1 and {pageCount}, with From no larger than To.");
                return;
            }
            submit(new ExportRequest
            {
                Kind = rbImages.IsChecked == true ? ExportKind.Images : ExportKind.Text,
                FirstPage = first,
                LastPage = last,
                Dpi = dpi,
                ImageFormat = format,
                IncludeAnnotations = annotBox.IsChecked == true,
            });
        }

        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => submit(null)),
            Btn("Export…", "PrimaryButton", TryExport)));
        return root;
    }

    // ------------------------------------------------------------------ attachments

    public static FrameworkElement BuildAttachments(DocumentSession s, IReadOnlyList<AttachmentInfo> items, Action<AttachmentsAction?> submit)
    {
        bool canModify = s.CanAnnotate;
        var root = new StackPanel { MinWidth = 540, MaxWidth = 660 };
        root.Children.Add(Title("Attachments"));
        root.Children.Add(Body(items.Count == 0
            ? "Files embedded in this PDF appear here. Add a file to keep it inside the document."
            : $"{items.Count} {(items.Count == 1 ? "file is" : "files are")} embedded in this PDF. Extract a copy or remove a file, or embed another file from your computer."));

        var scroll = new ScrollViewer
        {
            MaxHeight = 340,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 16, 0, 0),
            Focusable = false,
        };
        var list = new StackPanel();
        if (items.Count == 0)
        {
            var empty = new Border
            {
                Padding = new Thickness(18, 26, 18, 26),
                CornerRadius = new CornerRadius(8),
                Child = new TextBlock
                {
                    Text = "No attachments in this document.",
                    FontSize = 13,
                    HorizontalAlignment = HorizontalAlignment.Center,
                }.Style<TextBlock>("DialogBodyText"),
            };
            empty.SetResourceReference(Border.BackgroundProperty, "App.CardBackground");
            empty.SetResourceReference(Border.BorderBrushProperty, "App.CardBorder");
            empty.BorderThickness = new Thickness(1);
            list.Children.Add(empty);
        }

        foreach (var item in items)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var icon = new SymbolIcon
            {
                Symbol = SymbolRegular.Attach20,
                FontSize = 18,
                Margin = new Thickness(0, 2, 12, 0),
                VerticalAlignment = VerticalAlignment.Top,
            };
            icon.SetResourceReference(Control.ForegroundProperty, "App.Accent");
            Grid.SetColumn(icon, 0);

            var sp = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            var name = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(item.Name) ? "(unnamed attachment)" : item.Name,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            name.SetResourceReference(TextBlock.ForegroundProperty, "App.TextPrimary");
            var metaParts = new List<string> { item.SizeLabel };
            if (!string.IsNullOrWhiteSpace(item.MimeType)) metaParts.Add(item.MimeType);
            if (!string.IsNullOrWhiteSpace(item.Description)) metaParts.Add(item.Description);
            var meta = new TextBlock
            {
                Text = string.Join("  ·  ", metaParts),
                FontSize = 12,
                Margin = new Thickness(0, 2, 0, 0),
                TextWrapping = TextWrapping.Wrap,
            };
            meta.SetResourceReference(TextBlock.ForegroundProperty, "App.TextSecondary");
            sp.Children.Add(name);
            sp.Children.Add(meta);
            Grid.SetColumn(sp, 1);

            int index = item.Index;
            string label = item.Name;
            var extract = IconActionButton(SymbolRegular.ArrowDownload20, "Extract a copy…",
                () => submit(new AttachmentsAction(AttachmentsActionKind.Extract, index, label)));
            Grid.SetColumn(extract, 2);

            var remove = IconActionButton(SymbolRegular.Delete20,
                canModify ? "Remove attachment" : "Removing attachments isn't allowed by this document's security settings",
                () => submit(new AttachmentsAction(AttachmentsActionKind.Remove, index, label)),
                canModify);
            remove.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(remove, 3);

            row.Children.Add(icon);
            row.Children.Add(sp);
            row.Children.Add(extract);
            row.Children.Add(remove);

            var card = new Border
            {
                Child = row,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10, 10, 10),
                Margin = new Thickness(0, 0, 0, 8),
            };
            card.SetResourceReference(Border.BackgroundProperty, "App.CardBackground");
            card.SetResourceReference(Border.BorderBrushProperty, "App.CardBorder");
            card.BorderThickness = new Thickness(1);
            list.Children.Add(card);
        }
        scroll.Content = list;
        root.Children.Add(scroll);
        if (!canModify && items.Count > 0)
            root.Children.Add(Hint("This document's security settings don't allow adding or removing attachments.", 8));

        var bottom = new Grid { Margin = new Thickness(0, 22, 0, 0) };
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var add = new Button
        {
            Content = "Add file…",
            HorizontalAlignment = HorizontalAlignment.Left,
            IsEnabled = canModify,
            ToolTip = canModify ? "Embed a file from your computer in this PDF" : "Adding attachments isn't allowed by this document's security settings",
        };
        add.SetResourceReference(FrameworkElement.StyleProperty, "SecondaryButton");
        add.Click += (_, _) => submit(new AttachmentsAction(AttachmentsActionKind.Add));
        Grid.SetColumn(add, 0);
        bottom.Children.Add(add);
        var close = Btn("Close", "PrimaryButton", () => submit(null), isDefault: true);
        Grid.SetColumn(close, 1);
        bottom.Children.Add(close);
        root.Children.Add(bottom);
        return root;
    }

    // ------------------------------------------------------------------ print options

    public static FrameworkElement BuildPrintOptions(int pageCount, int currentPage, PrintOptions initial, Action<PrintOptions?> submit)
    {
        pageCount = Math.Max(1, pageCount);
        currentPage = Math.Clamp(currentPage, 0, pageCount - 1);
        var root = new StackPanel { MinWidth = 520, MaxWidth = 640 };
        root.Children.Add(Title("Print"));
        root.Children.Add(Body($"{pageCount}-page document. Choose the pages to print and how they're laid out on paper."));

        root.Children.Add(SectionHeader("Pages", 20));
        var range = new PageRangePicker("FolioPrintRange", pageCount, currentPage, initial.FirstPage, initial.LastPage);
        root.Children.Add(range.Element);

        root.Children.Add(SectionHeader("Layout", 16));
        StackPanel nUpPanel = null!;
        StackPanel customRow = null!;
        CheckBox rotateBox = null!;
        RadioButton? rbNUp = null;
        RadioButton? rbBooklet = null;
        RadioButton? rbCustomScale = null;

        void Update()
        {
            bool nup = rbNUp?.IsChecked == true;
            bool booklet = rbBooklet?.IsChecked == true;
            nUpPanel.Visibility = nup ? Visibility.Visible : Visibility.Collapsed;
            rotateBox.Visibility = nup || booklet ? Visibility.Visible : Visibility.Collapsed;
            customRow.Visibility = rbCustomScale?.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        var rbOne = Pill("One page per sheet", "FolioPrintLayout", initial.Layout == PrintLayoutMode.OnePerPage, Update);
        rbNUp = Pill("Multiple pages per sheet", "FolioPrintLayout", initial.Layout == PrintLayoutMode.NUp, Update);
        rbBooklet = Pill("Booklet", "FolioPrintLayout", initial.Layout == PrintLayoutMode.Booklet, Update);
        var layoutRow = new WrapPanel();
        layoutRow.Children.Add(rbOne);
        layoutRow.Children.Add(rbNUp);
        layoutRow.Children.Add(rbBooklet);
        root.Children.Add(layoutRow);

        int chosenNUp = initial.NUp is 2 or 4 or 6 or 9 ? initial.NUp : 2;
        var nupRow = new WrapPanel();
        foreach (int n in new[] { 2, 4, 6, 9 })
        {
            int value = n;
            nupRow.Children.Add(Pill($"{value} per sheet", "FolioPrintNUp", chosenNUp == value, () => chosenNUp = value));
        }
        nUpPanel = new StackPanel { Margin = new Thickness(0, 2, 0, 0) };
        nUpPanel.Children.Add(Hint("Pages per sheet", 0));
        nUpPanel.Children.Add(nupRow);
        root.Children.Add(nUpPanel);

        rotateBox = new CheckBox
        {
            Content = "Rotate pages to fit when needed",
            IsChecked = initial.AutoRotate,
            Margin = new Thickness(0, 2, 0, 8),
        }.Style<CheckBox>("FluentCheckBox");
        root.Children.Add(rotateBox);

        root.Children.Add(SectionHeader("Scale", 14));
        var rbFit = Pill("Fit to printable area", "FolioPrintScale", initial.Scale == PrintScaleMode.Fit, Update);
        var rbActual = Pill("Actual size (100%)", "FolioPrintScale", initial.Scale == PrintScaleMode.Actual, Update);
        var rbShrink = Pill("Shrink oversized pages", "FolioPrintScale", initial.Scale == PrintScaleMode.ShrinkOversized, Update);
        rbCustomScale = Pill("Custom", "FolioPrintScale", initial.Scale == PrintScaleMode.Custom, Update);
        var scaleRow = new WrapPanel();
        scaleRow.Children.Add(rbFit);
        scaleRow.Children.Add(rbActual);
        scaleRow.Children.Add(rbShrink);
        scaleRow.Children.Add(rbCustomScale);
        root.Children.Add(scaleRow);

        var percentBox = new TextBox
        {
            Text = Math.Clamp(initial.CustomPercent, 10, 400).ToString(CultureInfo.InvariantCulture),
            Width = 72,
        }.Style<TextBox>("InputBox");
        customRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        customRow.Children.Add(InlineLabel("Custom scale"));
        customRow.Children.Add(percentBox);
        customRow.Children.Add(InlineLabel(" %"));
        root.Children.Add(customRow);

        var annotBox = new CheckBox
        {
            Content = "Print annotations and markup",
            IsChecked = initial.PrintAnnotations,
            Margin = new Thickness(0, 6, 0, 0),
        }.Style<CheckBox>("FluentCheckBox");
        root.Children.Add(annotBox);

        var err = ErrorBanner("Enter a valid page range.");
        root.Children.Add(err);

        void TryPrint()
        {
            if (!range.TryRead(out int first, out int last))
            {
                ShowError(err, $"Enter pages between 1 and {pageCount}, with From no larger than To.");
                return;
            }
            bool custom = rbCustomScale?.IsChecked == true;
            int percent = 100;
            if (custom && (!int.TryParse(percentBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out percent) || percent < 10 || percent > 400))
            {
                ShowError(err, "Enter a custom scale from 10% to 400%.");
                percentBox.Focus();
                percentBox.SelectAll();
                return;
            }
            submit(new PrintOptions
            {
                FirstPage = first,
                LastPage = last,
                PrintAnnotations = annotBox.IsChecked == true,
                Scale = rbFit.IsChecked == true ? PrintScaleMode.Fit
                    : rbActual.IsChecked == true ? PrintScaleMode.Actual
                    : rbShrink.IsChecked == true ? PrintScaleMode.ShrinkOversized
                    : PrintScaleMode.Custom,
                CustomPercent = Math.Clamp(percent, 10, 400),
                Layout = rbOne.IsChecked == true ? PrintLayoutMode.OnePerPage
                    : rbNUp?.IsChecked == true ? PrintLayoutMode.NUp
                    : PrintLayoutMode.Booklet,
                NUp = chosenNUp,
                AutoRotate = rotateBox.IsChecked == true,
            });
        }

        percentBox.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { TryPrint(); e.Handled = true; } };
        Update();
        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => submit(null)),
            Btn("Print…", "PrimaryButton", TryPrint)));
        return root;
    }
}

// ---------------------------------------------------------------------- request models

/// <summary>Dialog result for Insert pages from file. <see cref="Pages"/> is null to insert every page.</summary>
public sealed record InsertPagesRequest(int InsertAt, int[]? Pages);

public enum ExportKind
{
    Text,
    Images,
}

/// <summary>Dialog result for Export.</summary>
public sealed class ExportRequest
{
    public ExportKind Kind { get; init; }
    /// <summary>Zero-based, inclusive.</summary>
    public int FirstPage { get; init; }
    public int LastPage { get; init; }
    public int Dpi { get; init; } = 150;
    /// <summary>"png" or "jpeg".</summary>
    public string ImageFormat { get; init; } = "png";
    public bool IncludeAnnotations { get; init; } = true;
}

public enum AttachmentsActionKind
{
    Add,
    Extract,
    Remove,
}

/// <summary>An action chosen in the Attachments dialog. A null result means the dialog was closed.</summary>
public sealed record AttachmentsAction(AttachmentsActionKind Kind, int Index = -1, string? Name = null);
