using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PdfReader.App.Controls;
using PdfReader.App.Models;
using PdfReader.App.Services;
using PdfReader.Core.Pdf;

namespace PdfReader.App;

// Pro tools (added in 2.0): password security and permissions, cryptographic signatures, redaction,
// text and image editing, Windows OCR, preflight/PDF-A, accessibility tagging, document compare,
// form authoring and JavaScript, XFA data, colour conversion/separations and WebDAV transfer.
public partial class MainWindow
{
    private string? _lastOcrLanguage;

    // ------------------------------------------------------------------ plumbing

    private static string? Pw(DocumentSession s) => string.IsNullOrEmpty(s.Password) ? null : s.Password;

    private static string? NullIfEmpty(string? value)
    {
        string? v = value?.Trim();
        return string.IsNullOrEmpty(v) ? null : v;
    }

    private static string ProOut(string input) => input + ".folio-out.pdf";

    private static string ProTempPdf()
    {
        string dir = Path.Combine(Path.GetTempPath(), "folio-pro");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, Guid.NewGuid().ToString("N") + ".pdf");
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private void ProCommand_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag }) return;
        var s = _active;
        if (s is null) return;
        _ = RunProCommandAsync(tag, s);
    }

    private async Task RunProCommandAsync(string tag, DocumentSession s)
    {
        try
        {
            switch (tag)
            {
                case "protect": await ProtectAsync(s); break;
                case "remove-security": await RemoveSecurityAsync(s); break;
                case "sign": await SignAsync(s); break;
                case "validate-signatures": await ValidateSignaturesAsync(s); break;
                case "redact-tool": SetActiveTool(ToolKind.Redact); ShowToast("Drag over content on the page to redact it", ToastKind.Info); break;
                case "edit-text": await EditTextAsync(s); break;
                case "images": await ImagesAsync(s); break;
                case "ocr": await OcrAsync(s); break;
                case "preflight": await PreflightAsync(s); break;
                case "accessibility": await AccessibilityAsync(s); break;
                case "compare": await CompareAsync(s); break;
                case "form-field-tool": SetActiveTool(ToolKind.FormField); ShowToast("Drag a rectangle on the page to add a form field", ToastKind.Info); break;
                case "form-remove": await RemoveFormFieldAsync(s); break;
                case "form-js": await FormJavaScriptAsync(s); break;
                case "xfa": await XfaAsync(s); break;
                case "convert-cmyk": await ConvertCmykAsync(s); break;
                case "separations": await SeparationsAsync(s); break;
                case "webdav-upload": await WebDavUploadAsync(s); break;
                case "webdav-download": await WebDavDownloadAsync(); break;
            }
        }
        catch (Exception ex)
        {
            await ShowAlertAsync("Couldn't complete the operation", FriendlyError(ex));
        }
    }

    /// <summary>Content-changing tools must not bypass the permission bits of a document opened with restricted rights.</summary>
    private async Task<bool> EnsureModifyAllowedAsync(DocumentSession s)
    {
        if (s.Info.IsRestricted && !s.Info.CanModify)
        {
            await ShowAlertAsync("Not allowed",
                "This document's security settings do not allow changing its content. Remove the password security first, or open a copy that is not restricted.");
            return false;
        }
        return true;
    }

    /// <summary>Runs a save through a PDF toolkit transform and refreshes the shell afterwards. Returns true on success.</summary>
    private async Task<bool> SaveTransformAsync(DocumentSession s, string failTitle, Func<string, string, string?> transform,
        string successToast, string? newPassword = null, bool clearPassword = false)
    {
        try
        {
            string? custom = null;
            await s.SaveWithTransformAsync(input =>
            {
                string output = ProOut(input);
                custom = transform(input, output);
                return output;
            }, newPassword, null, clearPassword);
            string shown = string.IsNullOrWhiteSpace(custom) ? successToast : custom!;
            if (clearPassword) shown += " Password security was removed.";
            AppState.Current.AddRecent(s.Info);
            RebuildTabs();
            if (ReferenceEquals(_active, s)) { UpdateAllUi(); DocView.InvalidateVisual(); }
            ShowToast(shown);
            return true;
        }
        catch (Exception ex)
        {
            await ShowAlertAsync(failTitle, FriendlyError(ex));
            return false;
        }
    }

    /// <summary>
    /// Save transform for tools that rewrite the file with the built-in PDF toolkit. When the document was
    /// encrypted, the rewritten file is unencrypted, so the session is reopened without a password and the
    /// toast says so.
    /// </summary>
    private Task<bool> SaveContentTransformAsync(DocumentSession s, string failTitle, Func<string, string, string?> transform, string successToast)
        => s.Info.IsEncrypted
            ? SaveTransformAsync(s, failTitle, transform, successToast, null, clearPassword: true)
            : SaveTransformAsync(s, failTitle, transform, successToast);

    /// <summary>Serializes the current in-memory document (including unsaved changes) to a private temp copy for read-only inspection.</summary>
    private async Task<string> SerializeTempAsync(DocumentSession s)
    {
        string tmp = ProTempPdf();
        try { await PdfEngine.Instance.SaveAsync(s.DocumentId, tmp); return tmp; }
        catch { TryDeleteFile(tmp); throw; }
    }

    // ------------------------------------------------------------------ security and permissions

    private async Task ProtectAsync(DocumentSession s)
    {
        if (s.Info.IsRestricted)
        {
            await ShowAlertAsync("Not allowed", "This document is restricted. Open it with its owner (permissions) password before changing its security settings.");
            return;
        }
        string? current = Pw(s);
        var req = await ShowOverlayAsync<ProtectRequest?>(Dialogs.BuildProtectDialog(s.Info.IsEncrypted, r => CloseOverlay(r)));
        if (req is null) return;
        if (!_sessions.Contains(s)) return;
        var options = req.Options;
        if (string.IsNullOrEmpty(options.OwnerPassword)) options.OwnerPassword = options.UserPassword;
        string alg = options.Algorithm switch
        {
            PdfEncryptionAlgorithm.Aes128 => "AES-128",
            PdfEncryptionAlgorithm.Rc4_128 => "RC4-128",
            _ => "AES-256",
        };
        await SaveTransformAsync(s, "Couldn't protect the document",
            (input, output) => { PdfSecurity.Apply(input, output, current, options); return null; },
            string.IsNullOrWhiteSpace(req.OpenPassword)
                ? $"Permissions applied ({alg}); the file opens without a password"
                : $"Document protected with {alg}",
            newPassword: req.OpenPassword, clearPassword: false);
    }

    private async Task RemoveSecurityAsync(DocumentSession s)
    {
        if (!s.Info.IsEncrypted)
        {
            ShowToast("This document is not password protected", ToastKind.Info);
            return;
        }
        if (s.Info.IsRestricted)
        {
            await ShowAlertAsync("Not allowed", "This document is restricted. Open it with its owner (permissions) password before removing its password security.");
            return;
        }
        bool ok = await ShowOverlayAsync<bool>(Dialogs.BuildConfirm("Remove password security?",
            "Folio will save the document without encryption so it opens without a password and its permission restrictions no longer apply.",
            "Remove security", danger: false, r => CloseOverlay(r)));
        if (!ok || !_sessions.Contains(s)) return;
        string? current = Pw(s);
        await SaveTransformAsync(s, "Couldn't remove security",
            (input, output) => { PdfSecurity.Apply(input, output, current, null); return "Password security removed"; },
            "Password security removed", newPassword: null, clearPassword: true);
    }

    // ------------------------------------------------------------------ digital signatures

    private async Task SignAsync(DocumentSession s)
    {
        if (s.Info.IsEncrypted)
        {
            await ShowAlertAsync("Add digital signature",
                "This document is password protected. Remove password security first - Folio signs unencrypted PDFs with a CMS/PKCS#7 signature.");
            return;
        }
        var store = new List<SignatureIdentity>();
        try { store = SignatureIdentity.ListWindowsStore().ToList(); } catch { }
        var profiles = SignatureStore.Load();
        var req = await ShowOverlayAsync<DigitalSignRequest?>(
            Dialogs.BuildDigitalSignDialog(s.PageCount, s.CurrentPage, store, profiles, r => CloseOverlay(r)));
        if (req is null || !_sessions.Contains(s)) return;

        SignatureIdentity identity;
        try
        {
            identity = req.UseStore && req.StoreIdentity is not null
                ? req.StoreIdentity
                : SignatureIdentity.LoadPfx(req.PfxPath, req.PfxPassword);
        }
        catch (Exception ex)
        {
            await ShowAlertAsync("Couldn't load the signing certificate", FriendlyError(ex));
            return;
        }

        int page = Math.Clamp(req.PageIndex, 0, Math.Max(0, s.PageCount - 1));
        PdfRect? rect = null;
        if (req.Visible)
        {
            var pg = s.Info.Pages[page];
            double aspect = req.AppearanceProfile is { Aspect: > 0.2 } p ? p.Aspect : 3.2;
            double w = Math.Max(70, Math.Min(220, pg.Width * 0.4));
            double h = Math.Max(30, w / aspect);
            double margin = 24;
            rect = new PdfRect(Math.Max(margin, pg.Width - margin - w), Math.Max(margin, pg.Height - margin - h), w, h);
        }
        var options = new SignOptions
        {
            PageIndex = page,
            Rect = rect,
            AppearanceProfile = req.Visible ? req.AppearanceProfile : null,
            Reason = NullIfEmpty(req.Reason),
            Location = NullIfEmpty(req.Location),
            ContactInfo = NullIfEmpty(req.Contact),
            TimestampUrl = NullIfEmpty(req.TimestampUrl),
            CertificationLevel = req.CertificationLevel,
            SigningTime = DateTimeOffset.Now,
        };
        bool ok = await SaveTransformAsync(s, "Couldn't sign the document",
            (input, output) =>
            {
                var sig = DigitalSignatures.Sign(input, output, identity, options);
                string extra = sig.CertificationLevel > 0 ? $" with certification level {sig.CertificationLevel}" : "";
                string ts = sig.TimestampTime is not null ? " (timestamped)" : "";
                return $"Signed as {identity.DisplayName}{extra}{ts}";
            },
            "Document signed");
        if (!ok || !_sessions.Contains(s)) return;
        var infos = DigitalSignatures.Validate(s.FilePath, Pw(s));
        await ShowOverlayAsync<object>(Dialogs.BuildSignatureResults(infos, () => CloseOverlay(null)));
    }

    private async Task ValidateSignaturesAsync(DocumentSession s)
    {
        if (s.IsDirty && !await SaveSessionAsync(s)) return;
        if (!_sessions.Contains(s)) return;
        var infos = DigitalSignatures.Validate(s.FilePath, Pw(s));
        await ShowOverlayAsync<object>(Dialogs.BuildSignatureResults(infos, () => CloseOverlay(null)));
    }

    // ------------------------------------------------------------------ redaction and text editing

    private async Task RedactAreaAsync(int page, PdfRect rect)
    {
        var s = _active;
        if (s is null || rect.IsEmpty) return;
        if (!await EnsureModifyAllowedAsync(s)) { SetActiveTool(ToolKind.Select); return; }
        bool ok = await ShowOverlayAsync<bool>(Dialogs.BuildConfirm("Redact this area?",
            $"Permanently remove the text, images and annotations inside the marked area on page {page + 1}? The content is deleted from the file, not just covered, and cannot be undone after saving.",
            "Redact", danger: true, r => CloseOverlay(r)));
        if (!ok || !_sessions.Contains(s) || !ReferenceEquals(_active, s)) return;

        string? pw = Pw(s);
        var areas = new Dictionary<int, List<PdfRect>> { [page] = new() { rect } };
        RedactionResult? result = null;
        bool saved = await SaveContentTransformAsync(s, "Couldn't redact the area", (input, output) =>
        {
            var res = ContentEditor.ApplyRedactions(input, output, areas, pw);
            res.TryGetValue(page, out result);
            var r = result;
            return r is null ? "Area redacted" : $"Redacted page {page + 1}: {r.TextRunsRemoved} text run(s), {r.ImagesRemoved} image(s), {r.AnnotsRemoved} annotation(s) removed";
        }, "Area redacted");
        if (saved && ReferenceEquals(_active, s)) SetActiveTool(ToolKind.Select);
    }

    private async Task EditTextAsync(DocumentSession s)
    {
        if (!await EnsureModifyAllowedAsync(s)) return;
        int page = Math.Clamp(s.CurrentPage, 0, Math.Max(0, s.PageCount - 1));
        string? pw = Pw(s);
        string tmp = await SerializeTempAsync(s);
        List<TextLine> lines;
        try { lines = ContentEditor.ListTextLines(tmp, page, pw); }
        finally { TryDeleteFile(tmp); }

        var req = await ShowOverlayAsync<EditTextRequest?>(Dialogs.BuildEditTextDialog(page + 1, lines, r => CloseOverlay(r)));
        if (req is null || !_sessions.Contains(s)) return;

        bool replaced = false;
        string? info = null;
        await SaveContentTransformAsync(s, "Couldn't edit the text", (input, output) =>
        {
            var file = PdfFile.Load(input, pw);
            var res = ContentEditor.EditText(file, page, req.Rect, req.Text);
            replaced = res.Changed;
            info = res.Message;
            file.CollectGarbage();
            PdfWriter.WriteFull(file, output);
            return res.Changed ? "Text line replaced" : null;
        }, "Text line replaced");
        if (!replaced && !string.IsNullOrWhiteSpace(info)) ShowToast(info!, ToastKind.Info);
    }

    // ------------------------------------------------------------------ images

    private static ImageData LoadImageData(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        using var ms = new MemoryStream(bytes);
        var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        if (decoder.Frames.Count == 0) throw new PdfException("The image file does not contain any frames.");
        var converted = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Bgra32, null, 0);
        int w = converted.PixelWidth, h = converted.PixelHeight;
        if (w <= 0 || h <= 0) throw new PdfException("The image has no pixels.");
        if ((long)w * h > 40_000_000L) throw new PdfException("The image is too large to embed (limit is 40 megapixels).");
        byte[] bgra = new byte[w * h * 4];
        converted.CopyPixels(bgra, w * 4, 0);
        byte[] rgb = new byte[w * h * 3];
        byte[] alpha = new byte[w * h];
        bool hasAlpha = false;
        for (int i = 0, n = w * h; i < n; i++)
        {
            byte b = bgra[i * 4], g = bgra[i * 4 + 1], r = bgra[i * 4 + 2], a = bgra[i * 4 + 3];
            rgb[i * 3] = r; rgb[i * 3 + 1] = g; rgb[i * 3 + 2] = b;
            alpha[i] = a;
            if (a < 255) hasAlpha = true;
        }
        return new ImageData { Width = w, Height = h, Rgb = rgb, Alpha = hasAlpha ? alpha : null };
    }

    private async Task ImagesAsync(DocumentSession s)
    {
        if (!await EnsureModifyAllowedAsync(s)) return;
        int page = Math.Clamp(s.CurrentPage, 0, Math.Max(0, s.PageCount - 1));
        string? pw = Pw(s);
        string tmp = await SerializeTempAsync(s);
        List<PageImageInfo> images;
        try { images = ContentEditor.ListImages(tmp, page, pw); }
        finally { TryDeleteFile(tmp); }

        var req = await ShowOverlayAsync<ImageDialogRequest?>(Dialogs.BuildImagesDialog($"page {page + 1}", images, r => CloseOverlay(r)));
        if (req is null || !_sessions.Contains(s)) return;

        ImageData? data = null;
        if (req.Replace)
        {
            if (string.IsNullOrWhiteSpace(req.FilePath)) return;
            try { data = LoadImageData(req.FilePath!); }
            catch (Exception ex)
            {
                await ShowAlertAsync("Couldn't read the replacement image",
                    "Folio could not decode that file. Choose a PNG, JPEG, BMP or TIFF image.\r\n\r\n" + FriendlyError(ex));
                return;
            }
        }
        await SaveContentTransformAsync(s, "Couldn't change the image", (input, output) =>
        {
            var file = PdfFile.Load(input, pw);
            string? message;
            if (req.Replace && data is not null)
            {
                ContentEditor.ReplaceImage(file, page, req.ResourceName, data);
                message = $"Image {req.ResourceName} replaced ({data.Width} x {data.Height} px)";
            }
            else
            {
                int removed = ContentEditor.DeleteImage(file, page, req.ResourceName);
                message = removed > 0 ? $"Image {req.ResourceName} deleted" : "Image was no longer present";
            }
            file.CollectGarbage();
            PdfWriter.WriteFull(file, output);
            return message;
        }, "Image updated");
    }

    // ------------------------------------------------------------------ OCR

    private async Task OcrAsync(DocumentSession s)
    {
        if (!await EnsureModifyAllowedAsync(s)) return;
        var languages = OcrService.AvailableLanguages();
        var req = await ShowOverlayAsync<OcrDialogRequest?>(
            Dialogs.BuildOcrDialog(s.PageCount, s.CurrentPage, languages, _lastOcrLanguage, r => CloseOverlay(r)));
        if (req is null || !_sessions.Contains(s)) return;
        _lastOcrLanguage = req.Language;

        int first = Math.Clamp(req.FirstPage, 0, Math.Max(0, s.PageCount - 1));
        int last = Math.Clamp(req.LastPage, first, Math.Max(0, s.PageCount - 1));
        int count = last - first + 1;
        ShowToast($"Recognizing text on {count} page(s)...", ToastKind.Info);
        var perPage = new Dictionary<int, List<OcrWord>>();
        int totalWords = 0;
        for (int p = first; p <= last; p++)
        {
            if (!_sessions.Contains(s)) return;
            var pg = s.Info.Pages[p];
            var recognized = await OcrService.RecognizePageAsync(s.DocumentId, p, pg.Width, pg.Height, req.Language);
            var words = recognized.Words.Where(w => !string.IsNullOrWhiteSpace(w.Text) && w.Rect.Width > 0 && w.Rect.Height > 0).ToList();
            if (words.Count == 0) continue;
            perPage[p] = words;
            totalWords += words.Count;
        }
        if (totalWords == 0)
        {
            ShowToast("No text was recognized on the selected page(s)", ToastKind.Warning);
            return;
        }
        if (!_sessions.Contains(s)) return;
        string? pw = Pw(s);
        int pagesWithText = perPage.Count;
        await SaveContentTransformAsync(s, "Couldn't save the OCR text layer", (input, output) =>
        {
            var file = PdfFile.Load(input, pw);
            foreach (var kv in perPage) ContentEditor.AddTextLayer(file, kv.Key, kv.Value);
            file.CollectGarbage();
            PdfWriter.WriteFull(file, output);
            return $"Added {totalWords} OCR word(s) on {pagesWithText} page(s)";
        }, "OCR text layer added");
    }

    // ------------------------------------------------------------------ preflight and accessibility

    private async Task PreflightAsync(DocumentSession s)
    {
        string? pw = Pw(s);
        string tmp = await SerializeTempAsync(s);
        PreflightReport report;
        try { report = Preflight.Validate(tmp, pw); }
        finally { TryDeleteFile(tmp); }

        bool repair = await ShowOverlayAsync<bool>(Dialogs.BuildPreflightDialog(report, r => CloseOverlay(r)));
        if (!repair || !_sessions.Contains(s)) return;

        var meta = s.Info.Metadata;
        var options = new PreflightOptions
        {
            Title = string.IsNullOrWhiteSpace(meta.Title) ? Path.GetFileNameWithoutExtension(s.FileName) : meta.Title,
            Author = string.IsNullOrWhiteSpace(meta.Author) ? null : meta.Author,
            Subject = string.IsNullOrWhiteSpace(meta.Subject) ? null : meta.Subject,
            Keywords = string.IsNullOrWhiteSpace(meta.Keywords) ? null : meta.Keywords,
            Language = string.IsNullOrWhiteSpace(s.Info.Language) ? "en-US" : s.Info.Language,
        };
        PreflightReport? after = null;
        bool ok = await SaveContentTransformAsync(s, "Couldn't repair the document", (input, output) =>
        {
            after = Preflight.Repair(input, output, options, pw);
            return null;
        }, "Saved with PDF/A repair");
        if (!ok || after is null) return;
        if (after.Conforms) ShowToast("PDF/A repair finished: " + after.Summary);
        else
        {
            var lines = after.Issues.Where(i => !string.Equals(i.Severity, "Info", StringComparison.OrdinalIgnoreCase)).Take(8)
                .Select(i => $"[{i.Severity}] {i.Code}: {i.Message}").ToList();
            await ShowAlertAsync("PDF/A repair finished with remaining issues",
                after.Summary + (lines.Count > 0 ? "\r\n\r\n" + string.Join("\r\n", lines) : "") +
                "\r\n\r\nRemaining font issues normally need the original fonts to be embedded; the built-in check is best effort and not a full veraPDF/ISO certification.");
        }
    }

    private async Task AccessibilityAsync(DocumentSession s)
    {
        string? pw = Pw(s);
        string tmp = await SerializeTempAsync(s);
        AccessibilityReport report;
        try { report = AccessibilityAudit.Audit(tmp, pw); }
        finally { TryDeleteFile(tmp); }

        string lang = string.IsNullOrWhiteSpace(s.Info.Language) ? "en-US" : s.Info.Language;
        string title = string.IsNullOrWhiteSpace(s.Info.Metadata.Title) ? Path.GetFileNameWithoutExtension(s.FileName) : s.Info.Metadata.Title;
        var req = await ShowOverlayAsync<AccessibilityFixRequest?>(Dialogs.BuildAccessibilityDialog(report, lang, title, r => CloseOverlay(r)));
        if (req is null || !_sessions.Contains(s)) return;

        await SaveContentTransformAsync(s, "Couldn't tag the document", (input, output) =>
        {
            var file = PdfFile.Load(input, pw);
            int blocks = ContentEditor.AutoTag(file, req.Language, req.Title);
            file.CollectGarbage();
            PdfWriter.WriteFull(file, output);
            return $"Tagged {blocks} text block(s); language {req.Language}";
        }, "Document tagged for accessibility");
    }

    // ------------------------------------------------------------------ compare

    private async Task<(bool Ok, string? Password)> ProbeOpenAsync(string path)
    {
        string? pw = null;
        while (true)
        {
            try
            {
                var info = await PdfEngine.Instance.OpenAsync(path, pw);
                try { await PdfEngine.Instance.CloseAsync(info.Id); } catch { }
                return (true, pw);
            }
            catch (PdfPasswordException ex)
            {
                string? entered = await ShowPasswordAsync(Path.GetFileName(path), ex.WasIncorrect ? "Incorrect password. Please try again." : null);
                if (entered is null) return (false, null);
                pw = entered;
            }
        }
    }

    private async Task CompareAsync(DocumentSession s)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Compare with another PDF",
            Filter = "PDF documents (*.pdf)|*.pdf|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) != true) return;
        string other = dialog.FileName;
        try
        {
            if (string.Equals(Path.GetFullPath(other), Path.GetFullPath(s.FilePath), StringComparison.OrdinalIgnoreCase))
            {
                ShowToast("Choose a different PDF to compare with", ToastKind.Info);
                return;
            }
        }
        catch { }

        var probe = await ProbeOpenAsync(other);
        if (!probe.Ok || !_sessions.Contains(s)) return;

        ShowToast("Comparing documents...", ToastKind.Info);
        string tmp = await SerializeTempAsync(s);
        ComparisonReport report;
        try { report = await DocumentCompare.CompareAsync(tmp, other, Pw(s), probe.Password); }
        finally { TryDeleteFile(tmp); }
        if (!_sessions.Contains(s)) return;
        // Refresh the active view before stacking the result overlay on top.
        AppState.Current.AddRecent(s.Info);
        UpdateAllUi();
        await ShowOverlayAsync<object>(Dialogs.BuildCompareDialog(report, s.FileName, Path.GetFileName(other), () => CloseOverlay(null)));
    }

    // ------------------------------------------------------------------ forms and XFA

    private async Task AddFormFieldAsync(int page, PdfRect rect)
    {
        var s = _active;
        if (s is null || rect.IsEmpty) return;
        if (!await EnsureModifyAllowedAsync(s)) { SetActiveTool(ToolKind.Select); return; }
        var spec = await ShowOverlayAsync<FormFieldSpec?>(Dialogs.BuildFormFieldDialog(page + 1, rect, r => CloseOverlay(r)));
        if (spec is null || !_sessions.Contains(s)) return;

        string? pw = Pw(s);
        string added = spec.Name;
        await SaveContentTransformAsync(s, "Couldn't add the form field", (input, output) =>
        {
            var file = PdfFile.Load(input, pw);
            added = FormAuthoring.AddField(file, page, spec);
            file.CollectGarbage();
            PdfWriter.WriteFull(file, output);
            return $"Added form field \"{added}\"";
        }, "Form field added");
    }

    private async Task RemoveFormFieldAsync(DocumentSession s)
    {
        if (!await EnsureModifyAllowedAsync(s)) return;
        string? pw = Pw(s);
        string tmp = await SerializeTempAsync(s);
        List<string> names;
        try { names = FormAuthoring.ListFieldNames(tmp, pw); }
        finally { TryDeleteFile(tmp); }
        if (names.Count == 0)
        {
            await ShowAlertAsync("Remove form field", "This document has no AcroForm fields in the saved file. Fields added in this session are included after a save.");
            return;
        }
        string? field = await ShowOverlayAsync<string?>(
            Dialogs.BuildFieldPicker("Remove form field", "Choose a field to remove from the form. Its widgets are detached from the pages on save.", "Remove field", names, r => CloseOverlay(r)));
        if (string.IsNullOrEmpty(field) || !_sessions.Contains(s)) return;

        await SaveContentTransformAsync(s, "Couldn't remove the form field", (input, output) =>
        {
            var file = PdfFile.Load(input, pw);
            if (!FormAuthoring.RemoveField(file, field!)) throw new PdfException($"The field \"{field}\" was not found in the document.");
            file.CollectGarbage();
            PdfWriter.WriteFull(file, output);
            return $"Removed form field \"{field}\"";
        }, "Form field removed");
    }

    private async Task FormJavaScriptAsync(DocumentSession s)
    {
        string? pw = Pw(s);
        string tmp = await SerializeTempAsync(s);
        List<string> names;
        try { names = FormAuthoring.ListFieldNames(tmp, pw); }
        finally { TryDeleteFile(tmp); }

        var req = await ShowOverlayAsync<FormJsRequest?>(Dialogs.BuildFormJsDialog(names, r => CloseOverlay(r)));
        if (req is null || !_sessions.Contains(s)) return;
        var result = FormJavaScript.Run(req.Script, req.Fields, new FormJsEvent { Name = req.EventName, Type = "Calculate" });
        await ShowOverlayAsync<object>(Dialogs.BuildFormJsResult(result, () => CloseOverlay(null)));
    }

    private async Task XfaAsync(DocumentSession s)
    {
        if (!await EnsureModifyAllowedAsync(s)) return;
        string? pw = Pw(s);
        string tmp = await SerializeTempAsync(s);
        XfaForm form;
        try { form = XfaForm.Load(tmp, pw); }
        finally { TryDeleteFile(tmp); }
        if (!form.HasXfa)
        {
            await ShowAlertAsync("XFA form data", "This document does not contain an XFA form (no /AcroForm /XFA entry was found).");
            return;
        }
        var req = await ShowOverlayAsync<XfaDialogRequest?>(Dialogs.BuildXfaDialog(form.PacketCount, form.Fields, r => CloseOverlay(r)));
        if (req is null || !_sessions.Contains(s)) return;

        await SaveContentTransformAsync(s, "Couldn't save the XFA data", (input, output) =>
        {
            var f = XfaForm.Load(input, pw);
            if (!f.HasXfa) throw new PdfException("The document no longer contains XFA data.");
            foreach (var kv in req.Values) f.SetValue(kv.Key, kv.Value);
            f.Save(input, output, pw);
            return "XFA form data saved";
        }, "XFA form data saved");
    }

    // ------------------------------------------------------------------ prepress

    private async Task ConvertCmykAsync(DocumentSession s)
    {
        if (!await EnsureModifyAllowedAsync(s)) return;
        string? pw = Pw(s);
        ColorConversionReport? report = null;
        await SaveContentTransformAsync(s, "Couldn't convert the colours", (input, output) =>
        {
            report = ContentEditor.ConvertToCmyk(input, output, pw);
            var r = report;
            string skipped = r.ImagesSkipped > 0 || r.FormsSkipped > 0
                ? $" - {r.ImagesSkipped} image/object use(s) and {r.FormsSkipped} form use(s) left unchanged"
                : "";
            return $"Converted {r.ColorOperatorsRewritten} colour operator(s) on {r.PagesProcessed} page(s) to DeviceCMYK{skipped}";
        }, "Colours converted to CMYK");
    }

    private static string SafeFolderName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "document";
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name.Trim();
    }

    private async Task SeparationsAsync(DocumentSession s)
    {
        string? pw = Pw(s);
        var folder = new OpenFolderDialog { Title = "Choose where to write the separation plates", Multiselect = false };
        try { folder.InitialDirectory = Path.GetDirectoryName(s.FilePath) ?? ""; } catch { }
        if (folder.ShowDialog(this) != true) return;
        string targetDir = Path.Combine(folder.FolderName, SafeFolderName(Path.GetFileNameWithoutExtension(s.FileName)) + "-separations");
        string tmp = await SerializeTempAsync(s);
        SeparationReport report;
        try { report = ContentEditor.ExportSeparations(tmp, targetDir, pw); }
        finally { TryDeleteFile(tmp); }
        string files = report.Files.Count > 0 ? string.Join("\r\n", report.Files.Select(Path.GetFileName)) : "(no plates were produced)";
        await ShowAlertAsync("Separation plates exported",
            $"{report.Files.Count} plate file(s) written to:\r\n{targetDir}\r\n\r\n{files}\r\n\r\n" +
            $"Pages processed: {report.PagesProcessed}. Images omitted: {report.ImagesSkipped}; form XObjects omitted: {report.FormsSkipped}.\r\n\r\n" +
            "These are single-ink preview plates derived from vector/text colour operators. They are not a colour-managed/ICC separation export.");
    }

    // ------------------------------------------------------------------ WebDAV

    private async Task WebDavUploadAsync(DocumentSession s)
    {
        string suggested = string.IsNullOrWhiteSpace(s.FileName) ? "document.pdf" : s.FileName;
        var req = await ShowOverlayAsync<WebDavDialogRequest?>(Dialogs.BuildWebDavDialog("upload", suggested, r => CloseOverlay(r)));
        if (req is null || !_sessions.Contains(s)) return;
        string tmp = ProTempPdf();
        try
        {
            ShowToast("Uploading to WebDAV...", ToastKind.Info);
            await PdfEngine.Instance.SaveAsync(s.DocumentId, tmp);
            using var client = new WebDavClient(req.BaseUri, req.User, req.Password);
            await client.UploadAsync(req.RemotePath, tmp);
            ShowToast($"Uploaded to {req.RemotePath}");
        }
        catch (Exception ex)
        {
            await ShowAlertAsync("WebDAV upload failed", FriendlyError(ex));
        }
        finally { TryDeleteFile(tmp); }
    }

    private async Task WebDavDownloadAsync()
    {
        var req = await ShowOverlayAsync<WebDavDialogRequest?>(Dialogs.BuildWebDavDialog("download", "", r => CloseOverlay(r)));
        if (req is null) return;
        string suggested = Path.GetFileName(req.RemotePath.Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(suggested)) suggested = "download.pdf";
        var save = new SaveFileDialog
        {
            Title = "Save downloaded PDF",
            FileName = suggested,
            Filter = "PDF documents (*.pdf)|*.pdf|All files (*.*)|*.*",
            DefaultExt = ".pdf",
            AddExtension = true,
            OverwritePrompt = true,
        };
        try
        {
            var active = _active;
            if (active is not null) save.InitialDirectory = Path.GetDirectoryName(active.FilePath) ?? "";
        }
        catch { }
        if (save.ShowDialog(this) != true) return;
        string target = save.FileName;
        try
        {
            ShowToast("Downloading from WebDAV...", ToastKind.Info);
            using var client = new WebDavClient(req.BaseUri, req.User, req.Password);
            await client.DownloadAsync(req.RemotePath, target);
            ShowToast($"Downloaded {Path.GetFileName(target)}");
        }
        catch (Exception ex)
        {
            await ShowAlertAsync("WebDAV download failed", FriendlyError(ex));
            return;
        }
        await OpenPathAsync(target);
    }
}
