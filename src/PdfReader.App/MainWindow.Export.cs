using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PdfReader.App.Controls;
using PdfReader.App.Models;
using PdfReader.App.Services;
using PdfReader.Core.Pdf;

namespace PdfReader.App;

/// <summary>
/// Document assembly and export commands: insert pages from another file, merge, export text
/// or page images, and manage embedded attachments.
/// </summary>
public partial class MainWindow
{
    private bool CanChangePages(DocumentSession s) => s.Info.CanModify || s.Info.CanAssemble || s.Info.CanAnnotate;

    // ------------------------------------------------------------------ insert pages from file

    private void InsertPagesFromFile_Click(object sender, RoutedEventArgs e) => _ = InsertPagesFromFileAsync();

    private async Task InsertPagesFromFileAsync()
    {
        var s = _active;
        if (s is null) return;
        if (!CanChangePages(s))
        {
            ShowToast("This document's security settings don't allow inserting pages", ToastKind.Warning);
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Insert pages from file",
            Filter = "PDF documents (*.pdf)|*.pdf|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };
        try { dialog.InitialDirectory = Path.GetDirectoryName(s.FilePath); } catch { }
        if (dialog.ShowDialog(this) != true) return;
        string sourcePath = dialog.FileName;

        if (string.Equals(SafeFullPath(sourcePath), SafeFullPath(s.FilePath), StringComparison.OrdinalIgnoreCase))
        {
            await ShowAlertAsync("Choose another file", "That is the document you're inserting into. Pick a different PDF.");
            return;
        }

        var probe = await ProbeExternalPdfAsync(sourcePath, "Inserting pages");
        if (probe is null || !_sessions.Contains(s)) return;
        if (probe.Value.PageCount <= 0)
        {
            await ShowAlertAsync("Nothing to insert", "That PDF has no pages.");
            return;
        }

        var req = await ShowOverlayAsync<InsertPagesRequest?>(Dialogs.BuildInsertPages(
            Path.GetFileName(sourcePath), probe.Value.PageCount, s.PageCount, s.CurrentPage, r => CloseOverlay(r)));
        if (req is null || !_sessions.Contains(s)) return;

        try
        {
            int at = await s.InsertPagesFromFileAsync(req.InsertAt, sourcePath, probe.Value.Password, req.Pages);
            int count = req.Pages?.Length ?? probe.Value.PageCount;
            ShowToast($"Inserted {count} {(count == 1 ? "page" : "pages")} at position {at + 1}");
        }
        catch (Exception ex)
        {
            await ShowAlertAsync("Couldn't insert pages", FriendlyError(ex));
        }
    }

    // ------------------------------------------------------------------ merge (append)

    private void MergePdf_Click(object sender, RoutedEventArgs e) => _ = MergePdfAsync();

    private async Task MergePdfAsync()
    {
        var s = _active;
        if (s is null) return;
        if (!CanChangePages(s))
        {
            ShowToast("This document's security settings don't allow merging pages", ToastKind.Warning);
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Merge PDFs",
            Filter = "PDF documents (*.pdf)|*.pdf|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = true,
        };
        try { dialog.InitialDirectory = Path.GetDirectoryName(s.FilePath); } catch { }
        if (dialog.ShowDialog(this) != true) return;

        int added = 0, files = 0;
        foreach (string sourcePath in dialog.FileNames)
        {
            if (string.Equals(SafeFullPath(sourcePath), SafeFullPath(s.FilePath), StringComparison.OrdinalIgnoreCase)) continue;
            var probe = await ProbeExternalPdfAsync(sourcePath, "Merging");
            if (probe is null) continue;
            if (!_sessions.Contains(s)) return;
            if (probe.Value.PageCount <= 0) continue;
            try
            {
                await s.MergeFromFileAsync(sourcePath, probe.Value.Password);
                added += probe.Value.PageCount;
                files++;
            }
            catch (Exception ex)
            {
                await ShowAlertAsync($"Couldn't merge {Path.GetFileName(sourcePath)}", FriendlyError(ex));
            }
        }
        if (files > 0)
            ShowToast($"Merged {added} {(added == 1 ? "page" : "pages")} from {files} {(files == 1 ? "file" : "files")}");
    }

    /// <summary>
    /// Opens a PDF just long enough to learn its page count, prompting for a password when
    /// needed. Returns null when the user cancels or the file cannot be opened.
    /// </summary>
    private async Task<(int PageCount, string? Password)?> ProbeExternalPdfAsync(string path, string actionTitle)
    {
        string? password = null;
        while (true)
        {
            try
            {
                var info = await PdfEngine.Instance.OpenAsync(path, password);
                int count = info.PageCount;
                try { await PdfEngine.Instance.CloseAsync(info.Id); } catch { }
                return (count, password);
            }
            catch (PdfPasswordException ex)
            {
                string? entered = await ShowPasswordAsync(Path.GetFileName(path),
                    ex.WasIncorrect ? "Incorrect password. Please try again." : $"{actionTitle} needs the password for this PDF.");
                if (entered is null) return null;
                password = entered;
            }
            catch (Exception ex)
            {
                await ShowAlertAsync("Couldn't open that PDF", FriendlyError(ex));
                return null;
            }
        }
    }

    // ------------------------------------------------------------------ export text / images

    private void Export_Click(object sender, RoutedEventArgs e) => _ = ExportAsync();

    private async Task ExportAsync()
    {
        var s = _active;
        if (s is null) return;
        var req = await ShowOverlayAsync<ExportRequest?>(Dialogs.BuildExport(s.PageCount, s.CurrentPage, r => CloseOverlay(r)));
        if (req is null || !_sessions.Contains(s)) return;

        if (req.Kind == ExportKind.Text && !s.Info.CanCopy)
        {
            await ShowAlertAsync("Copying not allowed", "This document's security settings do not allow copying its text.");
            return;
        }
        if (req.Kind == ExportKind.Images && !s.Info.CanPrint)
        {
            await ShowAlertAsync("Export not allowed", "This document's security settings do not allow exporting its pages.");
            return;
        }

        try
        {
            if (req.Kind == ExportKind.Text) await ExportTextAsync(s, req);
            else await ExportImagesAsync(s, req);
        }
        catch (Exception ex)
        {
            await ShowAlertAsync("Couldn't export", FriendlyError(ex));
        }
    }

    private async Task ExportTextAsync(DocumentSession s, ExportRequest req)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export text",
            FileName = Path.GetFileNameWithoutExtension(s.FileName) + ".txt",
            Filter = "Text files (*.txt)|*.txt",
            DefaultExt = ".txt",
            AddExtension = true,
            OverwritePrompt = true,
        };
        try { dialog.InitialDirectory = Path.GetDirectoryName(s.FilePath); } catch { }
        if (dialog.ShowDialog(this) != true) return;
        string target = dialog.FileName;

        int first = Math.Clamp(req.FirstPage, 0, Math.Max(0, s.PageCount - 1));
        int last = Math.Clamp(req.LastPage < 0 ? s.PageCount - 1 : req.LastPage, first, Math.Max(0, s.PageCount - 1));
        var texts = new List<PageText>(last - first + 1);
        for (int p = first; p <= last; p++)
        {
            if (!_sessions.Contains(s)) return;
            texts.Add(await s.GetTextAsync(p));
        }

        bool any = texts.Any(t => t.Chars.Length > 0);
        string content = PdfTextExport.JoinPages(texts.Select(PdfTextExport.PageToText));
        await File.WriteAllTextAsync(target, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        int count = last - first + 1;
        if (!any)
            ShowToast("Exported an empty text file — image-only pages have no text layer yet", ToastKind.Warning);
        else
            ShowToast($"Exported text of {count} {(count == 1 ? "page" : "pages")} to {Path.GetFileName(target)}");
    }

    private async Task ExportImagesAsync(DocumentSession s, ExportRequest req)
    {
        var folderDialog = new OpenFolderDialog
        {
            Title = "Choose a folder for the exported page images",
            Multiselect = false,
        };
        try { folderDialog.InitialDirectory = Path.GetDirectoryName(s.FilePath) ?? ""; } catch { }
        if (folderDialog.ShowDialog(this) != true) return;
        string folder = folderDialog.FolderName;
        if (string.IsNullOrWhiteSpace(folder)) return;
        Directory.CreateDirectory(folder);

        int first = Math.Clamp(req.FirstPage, 0, Math.Max(0, s.PageCount - 1));
        int last = Math.Clamp(req.LastPage < 0 ? s.PageCount - 1 : req.LastPage, first, Math.Max(0, s.PageCount - 1));
        int total = last - first + 1;
        int dpi = Math.Clamp(req.Dpi, 36, 1200);
        bool jpeg = string.Equals(req.ImageFormat, "jpeg", StringComparison.OrdinalIgnoreCase) || string.Equals(req.ImageFormat, "jpg", StringComparison.OrdinalIgnoreCase);
        string ext = jpeg ? "jpg" : "png";
        string stem = Path.GetFileNameWithoutExtension(s.FileName);
        if (string.IsNullOrWhiteSpace(stem)) stem = "page";
        int digits = Math.Max(2, (last + 1).ToString().Length);
        double scale = dpi / 72.0;

        ShowToast($"Exporting {total} {(total == 1 ? "page" : "pages")} at {dpi} DPI…", ToastKind.Info);
        int written = 0;
        for (int p = first; p <= last; p++)
        {
            if (!_sessions.Contains(s)) return;
            var pg = s.Info.Pages[p];
            byte[] pixels = await PdfEngine.Instance.RenderPageAsync(s.DocumentId, p, scale,
                annotations: req.IncludeAnnotations, forPrint: false);
            int pw = Math.Max(1, (int)Math.Ceiling(pg.Width * scale));
            int ph = Math.Max(1, (int)Math.Ceiling(pg.Height * scale));
            if (pixels.Length < (long)pw * ph * 4)
                throw new PdfException($"Page {p + 1} did not render at the requested size.");
            var bmp = BitmapSource.Create(pw, ph, dpi, dpi, PixelFormats.Bgr32, null, pixels, pw * 4);
            bmp.Freeze();

            BitmapEncoder encoder = jpeg ? new JpegBitmapEncoder { QualityLevel = 92 } : new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            string file = Path.Combine(folder, $"{stem} - {(p + 1).ToString($"D{digits}")}.{ext}");
            using (var fs = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None))
                encoder.Save(fs);
            written++;
        }
        ShowToast($"Exported {written} {(written == 1 ? "page image" : "page images")} to {folder}");
    }

    // ------------------------------------------------------------------ attachments

    private void Attachments_Click(object sender, RoutedEventArgs e) => _ = ShowAttachmentsAsync();

    private async Task ShowAttachmentsAsync()
    {
        var s = _active;
        if (s is null) return;

        while (true)
        {
            if (!_sessions.Contains(s) || !ReferenceEquals(_active, s)) return;
            IReadOnlyList<AttachmentInfo> items;
            try { items = await s.GetAttachmentsAsync(); }
            catch (Exception ex)
            {
                await ShowAlertAsync("Couldn't read attachments", FriendlyError(ex));
                return;
            }
            if (!_sessions.Contains(s) || !ReferenceEquals(_active, s)) return;

            var action = await ShowOverlayAsync<AttachmentsAction?>(Dialogs.BuildAttachments(s, items, r => CloseOverlay(r)));
            if (action is null) return;

            switch (action.Kind)
            {
                case AttachmentsActionKind.Add:
                {
                    var dialog = new OpenFileDialog
                    {
                        Title = "Attach a file",
                        Filter = "All files (*.*)|*.*",
                        CheckFileExists = true,
                        Multiselect = false,
                    };
                    if (dialog.ShowDialog(this) != true) break;
                    string path = dialog.FileName;
                    string name = Path.GetFileName(path);
                    try
                    {
                        await s.AddAttachmentAsync(name, path);
                        ShowToast($"Attached {name}");
                    }
                    catch (Exception ex) { await ShowAlertAsync("Couldn't add attachment", FriendlyError(ex)); }
                    break;
                }
                case AttachmentsActionKind.Extract:
                {
                    var item = items.FirstOrDefault(a => a.Index == action.Index);
                    if (item is null) break;
                    string suggested = Path.GetFileName(item.Name);
                    if (string.IsNullOrWhiteSpace(suggested)) suggested = $"attachment-{item.Index + 1}";
                    var dialog = new SaveFileDialog
                    {
                        Title = "Extract attachment",
                        FileName = suggested,
                        Filter = "All files (*.*)|*.*",
                        OverwritePrompt = true,
                    };
                    if (dialog.ShowDialog(this) != true) break;
                    try
                    {
                        await s.ExtractAttachmentAsync(item.Index, dialog.FileName);
                        ShowToast($"Extracted {item.Name} to {Path.GetFileName(dialog.FileName)}");
                    }
                    catch (Exception ex) { await ShowAlertAsync("Couldn't extract attachment", FriendlyError(ex)); }
                    break;
                }
                case AttachmentsActionKind.Remove:
                {
                    var item = items.FirstOrDefault(a => a.Index == action.Index);
                    if (item is null) break;
                    bool ok = await ShowOverlayAsync<bool>(Dialogs.BuildConfirm(
                        "Remove attachment?",
                        $"Remove “{item.Name}” from this document? The embedded copy is deleted the next time you save.",
                        "Remove", danger: true, r => CloseOverlay(r)));
                    if (!ok) break;
                    try
                    {
                        await s.RemoveAttachmentAsync(item.Index);
                        ShowToast($"Removed {item.Name}");
                    }
                    catch (Exception ex) { await ShowAlertAsync("Couldn't remove attachment", FriendlyError(ex)); }
                    break;
                }
            }
        }
    }
}
