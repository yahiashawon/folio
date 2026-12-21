using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using PdfReader.App.Controls;
using PdfReader.App.Models;
using PdfReader.App.Printing;
using PdfReader.App.Services;
using PdfReader.Core.Pdf;

namespace PdfReader.App;

public partial class MainWindow
{
    private readonly DispatcherTimer _zoomSliderTimer = new() { Interval = TimeSpan.FromMilliseconds(70) };
    private bool _zoomSliderTimerWired;
    private Popup? _palettePopup;

    private void InitializeToolTimers()
    {
        if (_zoomSliderTimerWired) return;
        _zoomSliderTimerWired = true;
        _zoomSliderTimer.Tick += (_, _) =>
        {
            _zoomSliderTimer.Stop();
            if (_active is not null) DocView.SetZoom(ZoomSlider.Value / 100.0, ZoomMode.Custom);
        };
    }

    // ------------------------------------------------------------------ toolbar commands

    private void OpenButton_Click(object sender, RoutedEventArgs e) => _ = OpenFileDialogAsync();
    private void NewTabButton_Click(object sender, RoutedEventArgs e) => _ = OpenFileDialogAsync();
    private void Save_Click(object sender, RoutedEventArgs e) => _ = SaveActiveAsync();
    private void SaveAs_Click(object sender, RoutedEventArgs e) => _ = SaveAsAsync();
    private void Print_Click(object sender, RoutedEventArgs e) => _ = PrintAsync();
    private void Undo_Click(object sender, RoutedEventArgs e) => _ = UndoAsync();
    private void Redo_Click(object sender, RoutedEventArgs e) => _ = RedoAsync();
    private void SearchButton_Click(object sender, RoutedEventArgs e) => OpenFind();
    private void Properties_Click(object sender, RoutedEventArgs e) => _ = ShowPropertiesAsync();
    private void Settings_Click(object sender, RoutedEventArgs e) => _ = ShowSettingsAsync();
    private void Shortcuts_Click(object sender, RoutedEventArgs e) => _ = ShowShortcutsAsync();
    private void About_Click(object sender, RoutedEventArgs e) => _ = ShowAboutAsync();
    private void PageStatus_Click(object sender, RoutedEventArgs e) => _ = GoToPageAsync();

    private void MoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (MoreButton.ContextMenu is not { } menu) return;
        menu.PlacementTarget = MoreButton;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void ZoomPercent_Click(object sender, RoutedEventArgs e)
    {
        if (ZoomPercentButton.ContextMenu is not { } menu) return;
        menu.PlacementTarget = ZoomPercentButton;
        menu.Placement = PlacementMode.Top;
        menu.IsOpen = true;
    }

    private void ZoomPreset_Click(object sender, RoutedEventArgs e)
    {
        if (_active is null || sender is not MenuItem { Tag: string tag }) return;
        if (tag == "fitwidth") { DocView.SetZoomMode(ZoomMode.FitWidth); DocView.NavigateToPage(_active.CurrentPage); }
        else if (tag == "fitpage") { DocView.SetZoomMode(ZoomMode.FitPage); DocView.NavigateToPage(_active.CurrentPage); }
        else if (double.TryParse(tag, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double pct))
            DocView.SetZoom(pct / 100.0, ZoomMode.Custom);
    }

    // ------------------------------------------------------------------ tools

    private void Tool_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { Tag: string tag } && Enum.TryParse<ToolKind>(tag, true, out var kind))
            SetActiveTool(kind);
    }

    private void SetActiveTool(ToolKind tool)
    {
        _activeTool = tool;
        DocView.ActiveTool = tool;
        UpdateToolUi();
    }

    private void UpdateToolUi()
    {
        if (SelectToggle is null) return;
        SelectToggle.IsChecked = _activeTool == ToolKind.Select;
        HandToggle.IsChecked = _activeTool == ToolKind.Hand;
        HighlightToggle.IsChecked = _activeTool == ToolKind.Highlight;
        UnderlineToggle.IsChecked = _activeTool == ToolKind.Underline;
        StrikeoutToggle.IsChecked = _activeTool == ToolKind.Strikeout;
        InkToggle.IsChecked = _activeTool == ToolKind.Ink;
        NoteToggle.IsChecked = _activeTool == ToolKind.Note;
        EraseToggle.IsChecked = _activeTool == ToolKind.Erase;
        TypewriterToggle.IsChecked = _activeTool == ToolKind.Typewriter;
        StampToggle.IsChecked = _activeTool == ToolKind.Stamp;
        FormToggle.IsChecked = _activeTool == ToolKind.Form;
        MarqueeToggle.IsChecked = _activeTool == ToolKind.MarqueeZoom;
    }

    private void MarkupButton_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ShowPalette(HighlightToggle, ToolPaletteKind.Markup, activateTool: true);
    }

    private void InkButton_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ShowPalette(InkToggle, ToolPaletteKind.Ink, activateTool: true);
    }

    private void HighlightChevron_Click(object sender, RoutedEventArgs e)
        => ShowPalette(HighlightChevron, ToolPaletteKind.Markup, activateTool: false);

    private void InkChevron_Click(object sender, RoutedEventArgs e)
        => ShowPalette(InkChevron, ToolPaletteKind.Ink, activateTool: false);

    private void TypewriterButton_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ShowPalette(TypewriterToggle, ToolPaletteKind.Typewriter, activateTool: true);
    }

    private void StampButton_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ShowPalette(StampToggle, ToolPaletteKind.Stamp, activateTool: true);
    }

    private void TypewriterChevron_Click(object sender, RoutedEventArgs e)
        => ShowPalette(TypewriterChevron, ToolPaletteKind.Typewriter, activateTool: false);

    private void StampChevron_Click(object sender, RoutedEventArgs e)
        => ShowPalette(StampChevron, ToolPaletteKind.Stamp, activateTool: false);

    private void ClosePalette()
    {
        if (_palettePopup is null) return;
        _palettePopup.IsOpen = false;
        _palettePopup = null;
    }

    private void ShowStampPalette(FrameworkElement target, bool activateTool)
    {
        ClosePalette();
        if (activateTool) SetActiveTool(ToolKind.Stamp);

        var panel = new StackPanel { Width = 246 };
        var heading = new TextBlock { Text = "Rubber stamp", Margin = new Thickness(2, 0, 0, 8) };
        heading.SetResourceReference(FrameworkElement.StyleProperty, "DialogSectionHeader");
        panel.Children.Add(heading);

        var grid = new UniformGrid { Columns = 2 };
        foreach (var name in PdfEngine.StampNames)
        {
            bool selected = string.Equals(DocView.StampName, name, StringComparison.OrdinalIgnoreCase);
            var b = new Button
            {
                Content = name,
                Height = 30,
                Margin = new Thickness(0, 0, 4, 4),
                Padding = new Thickness(8, 0, 8, 0),
                ToolTip = $"Place the “{name}” stamp",
                Style = (Style)FindResource(selected ? "PrimaryButton" : "SecondaryButton"),
            };
            b.Click += (_, _) =>
            {
                DocView.StampName = name;
                ClosePalette();
                ShowToast($"Stamp: {name}", ToastKind.Info);
            };
            grid.Children.Add(b);
        }
        panel.Children.Add(grid);
        var hint = new TextBlock
        {
            Text = "Drag on the page to size the stamp, or click to place it at its default size.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 4, 4, 0),
        };
        hint.SetResourceReference(FrameworkElement.StyleProperty, "DialogBodyText");
        panel.Children.Add(hint);
        OpenPalettePopup(target, panel);
    }

    private void OpenPalettePopup(FrameworkElement target, UIElement content)
    {
        var border = new Border
        {
            Child = content,
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 10, 8, 8),
            Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 5, Direction = 270, Opacity = 0.25, Color = Colors.Black },
        };
        border.SetResourceReference(Border.BackgroundProperty, "App.PopupBackground");
        border.SetResourceReference(Border.BorderBrushProperty, "App.PopupBorder");

        var host = new Grid { Margin = new Thickness(12) };
        host.Children.Add(border);

        var popup = new Popup
        {
            Child = host,
            PlacementTarget = target,
            Placement = PlacementMode.Bottom,
            HorizontalOffset = -8,
            VerticalOffset = 4,
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
            Focusable = false,
        };
        popup.Closed += (_, _) => { if (ReferenceEquals(_palettePopup, popup)) _palettePopup = null; };
        _palettePopup = popup;
        popup.IsOpen = true;
    }

    private void ShowPalette(FrameworkElement target, ToolPaletteKind kind, bool activateTool)
    {
        if (kind == ToolPaletteKind.Stamp)
        {
            ShowStampPalette(target, activateTool);
            return;
        }
        ClosePalette();
        if (activateTool)
            SetActiveTool(kind switch
            {
                ToolPaletteKind.Markup => ToolKind.Highlight,
                ToolPaletteKind.Ink => ToolKind.Ink,
                _ => ToolKind.Typewriter,
            });

        bool ink = kind == ToolPaletteKind.Ink;
        bool type = kind == ToolPaletteKind.Typewriter;
        var swatches = type ? Swatch.TextSwatches : ink ? Swatch.InkSwatches : Swatch.MarkupSwatches;
        var currentColor = type ? DocView.FreeTextColor : ink ? DocView.InkColor : DocView.MarkupColor;

        var panel = new StackPanel { Width = ink ? 170 : 196 };
        var heading = new TextBlock { Text = type ? "Text colour" : ink ? "Ink colour" : "Highlight colour", Margin = new Thickness(2, 0, 0, 8) };
        heading.SetResourceReference(FrameworkElement.StyleProperty, "DialogSectionHeader");
        panel.Children.Add(heading);

        var wrap = new WrapPanel();
        foreach (var sw in swatches)
        {
            bool selected = sw.Color.Equals(currentColor);
            var btn = new Button
            {
                Width = 30,
                Height = 30,
                Margin = new Thickness(0, 0, 2, 2),
                Padding = new Thickness(0),
                ToolTip = sw.Name,
                Tag = sw,
                Style = (Style)FindResource("IconButtonSmall"),
            };
            var grid = new Grid();
            if (selected)
            {
                var ring = new System.Windows.Shapes.Ellipse { Width = 24, Height = 24, StrokeThickness = 2 };
                ring.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "App.Accent");
                grid.Children.Add(ring);
            }
            var dot = new System.Windows.Shapes.Ellipse
            {
                Width = 16,
                Height = 16,
                Fill = sw.Brush,
                Stroke = new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)),
                StrokeThickness = 1,
            };
            grid.Children.Add(dot);
            btn.Content = grid;
            btn.Click += (_, _) =>
            {
                if (type) DocView.FreeTextColor = sw.Color;
                else if (ink) DocView.InkColor = sw.Color;
                else DocView.MarkupColor = sw.Color;
                ClosePalette();
                ShowToast(type ? $"Text colour: {sw.Name}" : ink ? $"Ink: {sw.Name}" : $"Highlight: {sw.Name}", ToastKind.Info);
            };
            wrap.Children.Add(btn);
        }
        panel.Children.Add(wrap);

        if (ink || type)
        {
            var divider = new Border { Height = 1, Margin = new Thickness(0, 8, 0, 10) };
            divider.SetResourceReference(Border.BackgroundProperty, "App.Divider");
            panel.Children.Add(divider);

            var widthHeading = new TextBlock { Text = type ? "Font size" : "Stroke width", Margin = new Thickness(2, 0, 0, 8) };
            widthHeading.SetResourceReference(FrameworkElement.StyleProperty, "DialogSectionHeader");
            panel.Children.Add(widthHeading);

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            if (type)
            {
                var sizes = new (string Label, double Size)[]
                {
                    ("Small", 10), ("Regular", 14), ("Large", 18), ("Title", 24),
                };
                foreach (var (label, size) in sizes)
                {
                    bool selected = Math.Abs(DocView.FreeTextSize - size) < 0.2;
                    var b = new Button
                    {
                        Content = size.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture),
                        ToolTip = $"{label} ({size:0.#} pt)",
                        Height = 26,
                        MinWidth = 34,
                        Padding = new Thickness(8, 0, 8, 0),
                        Margin = new Thickness(0, 0, 4, 0),
                        Style = (Style)FindResource(selected ? "PrimaryButton" : "SecondaryButton"),
                    };
                    b.Click += (_, _) =>
                    {
                        DocView.FreeTextSize = size;
                        ClosePalette();
                        ShowToast($"Text size: {label.ToLowerInvariant()} ({size:0.#} pt)", ToastKind.Info);
                    };
                    row.Children.Add(b);
                }
            }
            else
            {
                var widths = new (string Label, float Width)[]
                {
                    ("Fine", 1.5f), ("Regular", 2.5f), ("Marker", 4.5f), ("Bold", 7f),
                };
                foreach (var (label, width) in widths)
                {
                    bool selected = Math.Abs(DocView.InkWidth - width) < 0.2f;
                    var b = new Button
                    {
                        Content = width.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture),
                        ToolTip = $"{label} ({width:0.#} pt)",
                        Height = 26,
                        MinWidth = 34,
                        Padding = new Thickness(8, 0, 8, 0),
                        Margin = new Thickness(0, 0, 4, 0),
                        Style = (Style)FindResource(selected ? "PrimaryButton" : "SecondaryButton"),
                    };
                    b.Click += (_, _) =>
                    {
                        DocView.InkWidth = width;
                        ClosePalette();
                        ShowToast($"Ink width: {label.ToLowerInvariant()} ({width:0.#} pt)", ToastKind.Info);
                    };
                    row.Children.Add(b);
                }
            }
            panel.Children.Add(row);
        }

        OpenPalettePopup(target, panel);
    }

    // ------------------------------------------------------------------ undo / redo / copy

    private async Task UndoAsync()
    {
        var s = _active;
        if (s is null || !s.CanUndo) return;
        try
        {
            await s.UndoAsync();
            UpdateTitleUi();
            UpdateStatusBar();
            ShowToast("Undid last annotation change", ToastKind.Info);
        }
        catch (Exception ex) { await ShowAlertAsync("Couldn't undo", FriendlyError(ex)); }
    }

    private async Task RedoAsync()
    {
        var s = _active;
        if (s is null || !s.CanRedo) return;
        try
        {
            await s.RedoAsync();
            UpdateTitleUi();
            UpdateStatusBar();
            ShowToast("Redid annotation change", ToastKind.Info);
        }
        catch (Exception ex) { await ShowAlertAsync("Couldn't redo", FriendlyError(ex)); }
    }

    private void CopySelectionToClipboard()
    {
        var s = _active;
        if (s is null || !DocView.HasSelection) return;
        if (!s.Info.CanCopy)
        {
            ShowToast("Copying text is not allowed for this document", ToastKind.Warning);
            return;
        }
        try
        {
            Clipboard.SetText(DocView.SelectedText);
            ShowToast("Copied selection to clipboard");
        }
        catch (Exception ex)
        {
            ShowToast("Clipboard is busy — try again. " + ex.Message, ToastKind.Warning);
        }
    }

    // ------------------------------------------------------------------ notes & links

    private async Task CreateNoteAsync(int page, PdfPoint pt)
    {
        var s = _active;
        if (s is null) return;
        if (!s.CanAnnotate)
        {
            ShowToast("This document's security settings do not allow adding notes", ToastKind.Warning);
            return;
        }
        string? text = await ShowNoteDialogAsync("Add note", "", isNew: true,
            $"Your note will appear as a sticky note on page {page + 1}. Click it any time to read or edit it.");
        if (text is null) return;
        try
        {
            await s.AddNoteAsync(page, pt.X, pt.Y, AnnotationColor.Yellow, text);
            UpdateTitleUi();
            UpdateStatusBar();
            ShowToast("Note added");
        }
        catch (Exception ex) { await ShowAlertAsync("Couldn't add note", FriendlyError(ex)); }
    }

    private async Task EditNoteAsync(int page, int index)
    {
        var s = _active;
        if (s is null) return;
        AnnotationInfo? note;
        try
        {
            var list = await s.GetAnnotationsAsync(page);
            note = list.FirstOrDefault(a => a.Index == index && a.Subtype == 1);
        }
        catch (Exception ex)
        {
            ShowToast(FriendlyError(ex), ToastKind.Warning);
            return;
        }
        if (note is null) return;
        if (!s.CanAnnotate)
        {
            ShowToast("This document's security settings do not allow editing notes", ToastKind.Warning);
            return;
        }
        string hint = string.IsNullOrWhiteSpace(note.Contents)
            ? "This note is empty."
            : $"Added by {(string.IsNullOrWhiteSpace(note.Author) ? "the document's author" : note.Author)}";
        string? text = await ShowNoteDialogAsync("Edit note", note.Contents ?? "", isNew: false, hint);
        if (text is null) return;
        try
        {
            await s.EditNoteAsync(page, index, text);
            UpdateTitleUi();
            UpdateStatusBar();
            ShowToast("Note updated");
        }
        catch (Exception ex) { await ShowAlertAsync("Couldn't update note", FriendlyError(ex)); }
    }

    private async Task HandleLinkAsync(LinkInfo link)
    {
        var s = _active;
        if (s is null) return;
        if (!string.IsNullOrWhiteSpace(link.Uri))
        {
            OpenExternal(link.Uri);
            return;
        }
        if (link.DestPage >= 0 && link.DestPage < s.PageCount)
        {
            DocView.NavigateToDestination(link.DestPage, link.DestX, link.DestY);
        }
    }

    private void OpenExternal(string uri)
    {
        try
        {
            if (!Uri.TryCreate(uri.Trim(), UriKind.Absolute, out var u)) return;
            if (u.Scheme is not ("http" or "https" or "mailto")) return;
            Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowToast("Couldn't open link: " + ex.Message, ToastKind.Warning);
        }
    }

    // ------------------------------------------------------------------ zoom, rotate, fit

    private void ZoomIn_Click(object sender, RoutedEventArgs e) { if (_active is not null) DocView.ZoomIn(); }
    private void ZoomOut_Click(object sender, RoutedEventArgs e) { if (_active is not null) DocView.ZoomOut(); }
    private void RotateCw_Click(object sender, RoutedEventArgs e) { if (_active is not null) { DocView.RotateView(1); UpdateStatusBar(); } }
    private void RotateCcw_Click(object sender, RoutedEventArgs e) { if (_active is not null) { DocView.RotateView(-1); UpdateStatusBar(); } }

    private void FitWidth_Click(object sender, RoutedEventArgs e)
    {
        if (_active is null) return;
        DocView.SetZoomMode(ZoomMode.FitWidth);
        DocView.NavigateToPage(_active.CurrentPage);
    }

    private void FitPage_Click(object sender, RoutedEventArgs e)
    {
        if (_active is null) return;
        DocView.SetZoomMode(ZoomMode.FitPage);
        DocView.NavigateToPage(_active.CurrentPage);
    }

    private void ZoomSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_loaded || _syncingZoom || _active is null) return;
        InitializeToolTimers();
        ZoomPercentText.Text = $"{Math.Round(ZoomSlider.Value)}%";
        _zoomSliderTimer.Stop();
        _zoomSliderTimer.Start();
    }

    // ------------------------------------------------------------------ printing

    private PrintOptions? _lastPrintOptions;

    private async Task PrintAsync()
    {
        var s = _active;
        if (s is null) return;
        if (!s.Info.CanPrint)
        {
            await ShowAlertAsync("Printing not allowed", "This document's security settings do not allow printing.");
            return;
        }
        var start = (_lastPrintOptions?.Clone() ?? new PrintOptions());
        if (start.LastPage < 0) start.FirstPage = 0;
        start.FirstPage = Math.Clamp(start.FirstPage, 0, Math.Max(0, s.PageCount - 1));
        start.LastPage = start.LastPage < 0 ? s.PageCount - 1 : Math.Clamp(start.LastPage, start.FirstPage, Math.Max(0, s.PageCount - 1));

        var chosen = await ShowOverlayAsync<PrintOptions?>(Dialogs.BuildPrintOptions(s.PageCount, s.CurrentPage, start, r => CloseOverlay(r)));
        if (chosen is null) return;
        _lastPrintOptions = chosen.Clone();

        var dialog = new PrintDialog
        {
            UserPageRangeEnabled = false,
            MinPage = 1,
            MaxPage = (uint)s.PageCount,
            PageRangeSelection = PageRangeSelection.AllPages,
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var size = new Size(dialog.PrintableAreaWidth, dialog.PrintableAreaHeight);
            var paginator = new FolioPrintPaginator(s, size, chosen);
            dialog.PrintDocument(paginator, $"{s.DisplayTitle} — Folio");
            int sheets = paginator.PageCount;
            ShowToast(sheets == 1 ? "Sent 1 sheet to the printer" : $"Sent {sheets} sheets to the printer");
        }
        catch (Exception ex)
        {
            await ShowAlertAsync("Couldn't print", FriendlyError(ex));
        }
    }
}
