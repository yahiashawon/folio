using PdfReader.App.Controls;
using PdfReader.App.Models;
using PdfReader.App.Services;
using PdfReader.Core.Pdf;

namespace PdfReader.App;

// Document tools added in 2.2: page organizer, bookmarks, document properties,
// headers & footers, watermarks and Bates numbering. All overlays are drawn with the built-in
// PDF toolkit (Helvetica, WinAnsi), so the saved file stays fully standard PDF.
public partial class MainWindow
{
    private async Task OrganizePagesAsync(DocumentSession s)
    {
        if (!await EnsureModifyAllowedAsync(s)) return;
        var req = await ShowOverlayAsync<OrganizePagesRequest?>(
            Dialogs.BuildOrganizePagesDialog(s.Info.Pages, s.CurrentPage, r => CloseOverlay(r)));
        if (req is null || !_sessions.Contains(s)) return;
        string? pw = Pw(s);
        var plan = req.Plan;
        await SaveContentTransformAsync(s, "Couldn't apply the page changes", (input, output) =>
        {
            using var file = PdfFile.Load(input, pw);
            PageOrganizer.ApplyPlan(file, plan);
            file.CollectGarbage();
            PdfWriter.WriteFull(file, output);
            return $"{plan.Count} page(s) saved in the new order";
        }, "Pages updated", allowPageCountChange: true);
    }

    private async Task BookmarksAsync(DocumentSession s)
    {
        if (!await EnsureModifyAllowedAsync(s)) return;
        string? pw = Pw(s);
        string tmp = await SerializeTempAsync(s);
        List<BookmarkEntry> initial;
        try { initial = BookmarkTools.List(tmp, pw); }
        finally { TryDeleteFile(tmp); }

        var req = await ShowOverlayAsync<BookmarksRequest?>(
            Dialogs.BuildBookmarksDialog(initial, s.CurrentPage, s.PageCount, r => CloseOverlay(r)));
        if (req is null || !_sessions.Contains(s)) return;
        var entries = req.Entries;
        await SaveContentTransformAsync(s, "Couldn't save the bookmarks", (input, output) =>
        {
            using var file = PdfFile.Load(input, pw);
            BookmarkTools.Apply(file, entries);
            file.CollectGarbage();
            PdfWriter.WriteFull(file, output);
            return entries.Count == 0 ? "All bookmarks removed" : $"{entries.Count} bookmark(s) saved";
        }, "Bookmarks saved");
    }

    private async Task MetadataAsync(DocumentSession s)
    {
        if (!await EnsureModifyAllowedAsync(s)) return;
        string? pw = Pw(s);
        string tmp = await SerializeTempAsync(s);
        PdfDocumentProperties props;
        try { props = DocumentPropertiesTool.Read(tmp, pw); }
        finally { TryDeleteFile(tmp); }

        var req = await ShowOverlayAsync<MetadataRequest?>(
            Dialogs.BuildMetadataDialog(props, r => CloseOverlay(r)));
        if (req is null || !_sessions.Contains(s)) return;
        var edited = req.Properties;
        await SaveContentTransformAsync(s, "Couldn't save the document properties", (input, output) =>
        {
            using var file = PdfFile.Load(input, pw);
            DocumentPropertiesTool.Apply(file, edited);
            file.CollectGarbage();
            PdfWriter.WriteFull(file, output);
            return "Document properties saved";
        }, "Document properties saved");
    }

    private async Task HeaderFooterAsync(DocumentSession s)
    {
        if (!await EnsureModifyAllowedAsync(s)) return;
        var req = await ShowOverlayAsync<HeaderFooterRequest?>(
            Dialogs.BuildHeaderFooterDialog(s.PageCount, s.CurrentPage, s.FileName, r => CloseOverlay(r)));
        if (req is null || !_sessions.Contains(s)) return;
        string? pw = Pw(s);
        var options = req.Options;
        int touched = 0;
        await SaveContentTransformAsync(s, "Couldn't add the header & footer", (input, output) =>
        {
            using var file = PdfFile.Load(input, pw);
            touched = PageOverlay.AddHeaderFooter(file, options);
            if (touched == 0) return null;
            file.CollectGarbage();
            PdfWriter.WriteFull(file, output);
            return $"Header & footer added to {touched} page(s)";
        }, "Header & footer added");
    }

    private async Task WatermarkAsync(DocumentSession s)
    {
        if (!await EnsureModifyAllowedAsync(s)) return;
        var req = await ShowOverlayAsync<WatermarkRequest?>(
            Dialogs.BuildWatermarkDialog(s.PageCount, s.CurrentPage, r => CloseOverlay(r)));
        if (req is null || !_sessions.Contains(s)) return;
        string? pw = Pw(s);
        var options = req.Options;
        await SaveContentTransformAsync(s, "Couldn't add the watermark", (input, output) =>
        {
            using var file = PdfFile.Load(input, pw);
            int touched = PageOverlay.AddWatermark(file, options);
            if (touched == 0) return null;
            file.CollectGarbage();
            PdfWriter.WriteFull(file, output);
            return $"Watermark added to {touched} page(s)";
        }, "Watermark added");
    }

    private async Task BatesAsync(DocumentSession s)
    {
        if (!await EnsureModifyAllowedAsync(s)) return;
        var req = await ShowOverlayAsync<BatesRequest?>(
            Dialogs.BuildBatesDialog(s.PageCount, s.CurrentPage, r => CloseOverlay(r)));
        if (req is null || !_sessions.Contains(s)) return;
        string? pw = Pw(s);
        var options = req.Options;
        await SaveContentTransformAsync(s, "Couldn't add the Bates numbering", (input, output) =>
        {
            using var file = PdfFile.Load(input, pw);
            int touched = PageOverlay.AddBates(file, options);
            if (touched == 0) return null;
            file.CollectGarbage();
            PdfWriter.WriteFull(file, output);
            return $"Bates numbering added to {touched} page(s)";
        }, "Bates numbering added");
    }
}
