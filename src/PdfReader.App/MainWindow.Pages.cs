using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using PdfReader.App.Controls;
using PdfReader.App.Models;
using PdfReader.App.Services;
using PdfReader.Core.Pdf;
using SymbolIcon = Wpf.Ui.Controls.SymbolIcon;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace PdfReader.App;

public partial class MainWindow
{
    // ------------------------------------------------------------------ page list refresh

    private void OnSessionPagesChanged(DocumentSession s)
    {
        if (!_sessions.Contains(s)) return;
        _thumbItems[s] = Enumerable.Range(0, s.PageCount).Select(i => new PageThumbVm(s, i)).ToList();
        if (!ReferenceEquals(_active, s)) return;
        ResetSearchAfterPageChange();
        _commentItems.Remove(s);
        if (ReferenceEquals(_active, s))
        {
            _commentSnapshot = null;
            _commentSnapshotSession = null;
            ScheduleCommentsRefresh();
        }
        _syncingThumb = true;
        try { ThumbnailList.ItemsSource = _thumbItems[s]; }
        finally { _syncingThumb = false; }
        UpdateAllUi();
        _ = RefreshOutlineAfterPageOpsAsync(s);
    }

    private async Task RefreshOutlineAfterPageOpsAsync(DocumentSession s)
    {
        try
        {
            var nodes = await PdfEngine.Instance.GetOutlineAsync(s.DocumentId);
            if (!_sessions.Contains(s)) return;
            _outlineItems[s] = FlattenOutline(nodes, 0);
            if (!ReferenceEquals(_active, s)) return;
            _syncingOutline = true;
            try { OutlineList.ItemsSource = _outlineItems[s]; }
            finally { _syncingOutline = false; }
            ApplySidebarTab();
        }
        catch
        {
            // An outline that cannot be re-read after page changes is not fatal; the document stays usable.
        }
    }

    // ------------------------------------------------------------------ current-page menu commands

    private void RotatePageCw_Click(object sender, RoutedEventArgs e) { if (_active is not null) _ = RotatePageByAsync(_active.CurrentPage, 1); }
    private void RotatePageCcw_Click(object sender, RoutedEventArgs e) { if (_active is not null) _ = RotatePageByAsync(_active.CurrentPage, -1); }
    private void MovePageUp_Click(object sender, RoutedEventArgs e) { if (_active is not null) _ = MovePageByAsync(_active.CurrentPage, -1); }
    private void MovePageDown_Click(object sender, RoutedEventArgs e) { if (_active is not null) _ = MovePageByAsync(_active.CurrentPage, 1); }
    private void InsertBlankBefore_Click(object sender, RoutedEventArgs e) { if (_active is not null) _ = InsertBlankRelativeAsync(_active.CurrentPage, before: true); }
    private void InsertBlankAfter_Click(object sender, RoutedEventArgs e) { if (_active is not null) _ = InsertBlankRelativeAsync(_active.CurrentPage, before: false); }
    private void DeletePage_Click(object sender, RoutedEventArgs e) { if (_active is not null) _ = DeletePageAsync(_active.CurrentPage); }
    private void ExtractPages_Click(object sender, RoutedEventArgs e) { if (_active is not null) _ = ExtractPagesAsync(_active.CurrentPage); }

    // ------------------------------------------------------------------ page operations

    private async Task RotatePageByAsync(int page, int delta)
    {
        var s = _active;
        if (s is null) return;
        try
        {
            await s.RotatePageAsync(page, delta);
            ShowToast(delta > 0 ? "Page rotated clockwise" : "Page rotated counter-clockwise");
        }
        catch (Exception ex) { ShowToast(FriendlyError(ex), ToastKind.Warning); }
    }

    private async Task MovePageByAsync(int page, int delta)
    {
        var s = _active;
        if (s is null) return;
        int target = page + delta;
        if (target < 0 || target >= s.PageCount)
        {
            ShowToast(delta < 0 ? "This is already the first page" : "This is already the last page", ToastKind.Info);
            return;
        }
        try
        {
            await s.MovePageAsync(page, target);
            ShowToast($"Page moved to position {target + 1}");
        }
        catch (Exception ex) { ShowToast(FriendlyError(ex), ToastKind.Warning); }
    }

    private async Task InsertBlankRelativeAsync(int page, bool before)
    {
        var s = _active;
        if (s is null) return;
        int after = before ? page - 1 : page;
        try
        {
            int inserted = await s.InsertBlankPageAsync(after);
            ShowToast($"Blank page inserted at position {inserted + 1}");
        }
        catch (Exception ex) { ShowToast(FriendlyError(ex), ToastKind.Warning); }
    }

    private async Task DeletePageAsync(int page)
    {
        var s = _active;
        if (s is null) return;
        if (s.PageCount <= 1)
        {
            ShowToast("A document must keep at least one page", ToastKind.Warning);
            return;
        }
        if (page < 0 || page >= s.PageCount) return;
        bool ok = await ShowOverlayAsync<bool>(Dialogs.BuildConfirm(
            "Delete page?",
            $"Delete page {page + 1} of {s.PageCount}? The page and everything on it will be removed from this document.",
            "Delete page", danger: true, r => CloseOverlay(r)));
        if (!ok) return;
        try
        {
            await s.DeletePageAsync(page);
            ShowToast($"Page {page + 1} deleted");
        }
        catch (Exception ex) { await ShowAlertAsync("Couldn't delete page", FriendlyError(ex)); }
    }

    private async Task ExtractPagesAsync(int currentPage)
    {
        var s = _active;
        if (s is null) return;
        var pages = await ShowOverlayAsync<int[]?>(Dialogs.BuildExtractPages(s.PageCount, currentPage, r => CloseOverlay(r)));
        if (pages is null || pages.Length == 0) return;

        string stem = Path.GetFileNameWithoutExtension(s.FileName);
        var dialog = new SaveFileDialog
        {
            Title = "Save extracted pages",
            FileName = $"{stem} (pages).pdf",
            Filter = "PDF documents (*.pdf)|*.pdf",
            DefaultExt = ".pdf",
            AddExtension = true,
            OverwritePrompt = true,
        };
        try { dialog.InitialDirectory = Path.GetDirectoryName(s.FilePath); } catch { }
        if (dialog.ShowDialog(this) != true) return;
        string target = dialog.FileName;
        if (string.Equals(SafeFullPath(target), SafeFullPath(s.FilePath), StringComparison.OrdinalIgnoreCase))
        {
            await ShowAlertAsync("Choose another file", "Choose a different file name so the original document isn't overwritten.");
            return;
        }
        try
        {
            await s.ExtractPagesAsync(pages, target);
            ShowToast($"Extracted {pages.Length} {(pages.Length == 1 ? "page" : "pages")} to {Path.GetFileName(target)}");
        }
        catch (Exception ex) { await ShowAlertAsync("Couldn't extract pages", FriendlyError(ex)); }
    }

    // ------------------------------------------------------------------ thumbnail context menu

    private void ThumbnailList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var s = _active;
        if (s is null || !_loaded) return;
        int page = -1;
        if (ThumbnailList.InputHitTest(Mouse.GetPosition(ThumbnailList)) is DependencyObject d &&
            FindAncestor<ListBoxItem>(d) is { DataContext: PageThumbVm vm })
            page = vm.Index;
        if (page < 0 || page >= s.PageCount) { e.Handled = true; return; }
        var menu = BuildThumbnailMenu(s, page);
        ThumbnailList.ContextMenu = menu;
        menu.PlacementTarget = ThumbnailList;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d is not null)
        {
            if (d is T t) return t;
            d = d switch
            {
                Visual or System.Windows.Media.Media3D.Visual3D => VisualTreeHelper.GetParent(d),
                _ => LogicalTreeHelper.GetParent(d),
            };
        }
        return null;
    }

    private ContextMenu BuildThumbnailMenu(DocumentSession s, int page)
    {
        var menu = new ContextMenu { Style = (Style)FindResource("FlyoutMenu") };
        menu.Resources.Add(typeof(MenuItem), new Style(typeof(MenuItem), (Style)FindResource("FlyoutMenuItem")));

        void Sep() => menu.Items.Add(new Separator());
        void Item(string header, SymbolRegular icon, Action action, bool enabled = true)
        {
            var mi = new MenuItem
            {
                Header = header,
                Icon = new SymbolIcon { Symbol = icon, FontSize = 16 },
                IsEnabled = enabled,
            };
            mi.Click += (_, _) => action();
            menu.Items.Add(mi);
        }

        bool canModify = s.Info.CanModify || s.Info.CanAssemble;
        Item($"Rotate page {page + 1} clockwise", SymbolRegular.ArrowRotateClockwise20, () => _ = RotatePageByAsync(page, 1), canModify);
        Item($"Rotate page {page + 1} counter-clockwise", SymbolRegular.ArrowRotateCounterclockwise20, () => _ = RotatePageByAsync(page, -1), canModify);
        Sep();
        Item("Move page up", SymbolRegular.ArrowSortUp20, () => _ = MovePageByAsync(page, -1), canModify && page > 0);
        Item("Move page down", SymbolRegular.ArrowSortDown20, () => _ = MovePageByAsync(page, 1), canModify && page < s.PageCount - 1);
        Sep();
        Item("Insert blank page before", SymbolRegular.DocumentAdd20, () => _ = InsertBlankRelativeAsync(page, before: true), canModify);
        Item("Insert blank page after", SymbolRegular.DocumentAdd20, () => _ = InsertBlankRelativeAsync(page, before: false), canModify);
        Sep();
        Item("Extract pages…", SymbolRegular.DocumentCopy20, () => _ = ExtractPagesAsync(page));
        Item("Delete page…", SymbolRegular.Delete20, () => _ = DeletePageAsync(page), canModify && s.PageCount > 1);
        return menu;
    }
}
