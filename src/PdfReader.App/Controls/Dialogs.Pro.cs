using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using PdfReader.App.Models;
using PdfReader.Core.Pdf;

namespace PdfReader.App.Controls;

// Requests returned by the Pro tool dialogs (added in 2.0).
public sealed record ProtectRequest(SecurityOptions Options, string OpenPassword);
public sealed record DigitalSignRequest(
    bool UseStore, SignatureIdentity? StoreIdentity, string PfxPath, string PfxPassword,
    string Reason, string Location, string Contact, string TimestampUrl,
    bool Visible, int PageIndex, SignatureProfile? AppearanceProfile, int CertificationLevel);
public sealed record EditTextRequest(PdfRect Rect, string Text, string Original);
public sealed record ImageDialogRequest(bool Replace, string ResourceName, string? FilePath);
public sealed record OcrDialogRequest(string? Language, int FirstPage, int LastPage);
public sealed record AccessibilityFixRequest(string Language, string Title);
public sealed record FormJsRequest(string Script, Dictionary<string, string> Fields, string EventName);
public sealed record XfaDialogRequest(Dictionary<string, string> Values);
public sealed record WebDavDialogRequest(string BaseUri, string User, string Password, string RemotePath);

public static partial class Dialogs
{
    // ------------------------------------------------------------------ shared helpers

    private static StackPanel ProField(string label, FrameworkElement input, double bottom = 10)
    {
        var p = new StackPanel { Margin = new Thickness(0, 0, 0, bottom) };
        p.Children.Add(Label(label));
        p.Children.Add(input);
        return p;
    }

    private static TextBox ProInput(string text = "", bool multiline = false, double? height = null)
    {
        var tb = new TextBox { Text = text ?? "" };
        if (multiline)
        {
            tb.AcceptsReturn = true;
            tb.TextWrapping = TextWrapping.Wrap;
            tb.VerticalContentAlignment = VerticalAlignment.Top;
            tb.Height = height ?? 96;
            tb.Style<TextBox>("MultilineInputBox");
        }
        else
        {
            if (height is not null) tb.Height = height.Value;
            tb.Style<TextBox>("InputBox");
        }
        return tb;
    }

    private static PasswordBox ProPassword(string text = "")
        => new PasswordBox { Password = text ?? "" }.Style<PasswordBox>("PasswordInputBox");

    private static CheckBox ProCheck(string label, bool isChecked)
        => new CheckBox { Content = label, IsChecked = isChecked, Margin = new Thickness(0, 0, 0, 6) }.Style<CheckBox>("FluentCheckBox");

    private static StackPanel ProHeaderValue(string header, string value)
    {
        var p = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        var h = new TextBlock { Text = header, FontSize = 11.5 };
        h.SetResourceReference(TextBlock.ForegroundProperty, "App.TextTertiary");
        var v = new TextBlock { Text = value, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        v.SetResourceReference(TextBlock.ForegroundProperty, "App.TextPrimary");
        p.Children.Add(h);
        p.Children.Add(v);
        return p;
    }

    private static ScrollViewer ProScroll(UIElement child, double maxHeight)
    {
        return new ScrollViewer
        {
            Content = child,
            MaxHeight = maxHeight,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
        };
    }

    // ------------------------------------------------------------------ protect / permissions

    public static FrameworkElement BuildProtectDialog(bool isEncrypted, Action<ProtectRequest?> submit)
    {
        var root = new StackPanel { MinWidth = 500, MaxWidth = 600 };
        root.Children.Add(Title("Password & permissions"));
        root.Children.Add(Body(isEncrypted
            ? "This document is already encrypted. Saving applies the new settings using the password you opened it with."
            : "Encrypt this PDF with a standard PDF password. The open password is required to read it; the permissions password (owner) unlocks restrictions."));

        root.Children.Add(ProField("Open password (may be blank for restrictions only)", ProPassword()));
        var userPwd = (PasswordBox)((StackPanel)root.Children[^1]).Children[1];
        root.Children.Add(ProField("Permissions / owner password (defaults to the open password)", ProPassword()));
        var ownerPwd = (PasswordBox)((StackPanel)root.Children[^1]).Children[1];

        root.Children.Add(SectionHeader("Encryption", 8));
        var algRow = new WrapPanel();
        var algorithm = PdfEncryptionAlgorithm.Aes256;
        algRow.Children.Add(Pill("AES-256 (recommended)", "FolioProtectAlg", true, () => algorithm = PdfEncryptionAlgorithm.Aes256));
        algRow.Children.Add(Pill("AES-128", "FolioProtectAlg", false, () => algorithm = PdfEncryptionAlgorithm.Aes128));
        algRow.Children.Add(Pill("RC4-128 (legacy)", "FolioProtectAlg", false, () => algorithm = PdfEncryptionAlgorithm.Rc4_128));
        root.Children.Add(algRow);

        root.Children.Add(SectionHeader("Allow with the open password", 6));
        var print = ProCheck("Printing", true);
        var copy = ProCheck("Copying text and graphics", true);
        var modify = ProCheck("Editing content", true);
        var annotate = ProCheck("Comments and annotations", true);
        var fill = ProCheck("Filling forms", true);
        var accessibility = ProCheck("Screen readers / accessibility", true);
        var assemble = ProCheck("Page assembly (insert, rotate, delete)", true);
        var hq = ProCheck("High-quality printing", true);
        var perms = new WrapPanel();
        foreach (var cb in new[] { print, copy, modify, annotate, fill, accessibility, assemble, hq })
        {
            cb.Width = 260;
            perms.Children.Add(cb);
        }
        root.Children.Add(perms);
        root.Children.Add(Hint("Leave both passwords blank? Enter at least one. An owner password alone lets anyone open the file while restricting the unchecked actions. AES-256 needs a modern PDF reader.", 2));

        var err = ErrorBanner("Enter an open password, an owner password, or both.");
        root.Children.Add(err);

        void Ok()
        {
            string up = userPwd.Password ?? "";
            string op = ownerPwd.Password ?? "";
            if (up.Length == 0 && op.Length == 0) { ShowError(err, "Enter an open password, an owner password, or both."); userPwd.Focus(); return; }
            if (op.Length == 0) op = up;
            var options = new SecurityOptions
            {
                Enabled = true,
                Algorithm = algorithm,
                UserPassword = up,
                OwnerPassword = op,
                PermitPrint = print.IsChecked == true,
                PermitCopy = copy.IsChecked == true,
                PermitModify = modify.IsChecked == true,
                PermitAnnotate = annotate.IsChecked == true,
                PermitFillForms = fill.IsChecked == true,
                PermitAccessibility = accessibility.IsChecked == true,
                PermitAssemble = assemble.IsChecked == true,
                PermitHighQualityPrint = hq.IsChecked == true,
            };
            submit(new ProtectRequest(options, up));
        }
        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => submit(null)),
            Btn(isEncrypted ? "Update security" : "Protect & save", "PrimaryButton", Ok, isDefault: true)));
        FocusOnLoad(userPwd);
        return root;
    }

    // ------------------------------------------------------------------ digital signature

    private static string FormatFileSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.0} KB";
        return $"{bytes / (1024.0 * 1024.0):0.0} MB";
    }

    public static FrameworkElement BuildDigitalSignDialog(int pageCount, int currentPage,
        IReadOnlyList<SignatureIdentity> storeIdentities, IReadOnlyList<SignatureProfile> profiles,
        Action<DigitalSignRequest?> submit)
    {
        pageCount = Math.Max(1, pageCount);
        currentPage = Math.Clamp(currentPage, 0, pageCount - 1);
        var root = new StackPanel { MinWidth = 560, MaxWidth = 680 };
        root.Children.Add(Title("Add a digital signature"));
        root.Children.Add(Body("Signs the PDF with a real CMS/PKCS#7 cryptographic signature (adbe.pkcs7.detached, SHA-256). This is different from the drawn ink used by Fill & Sign."));

        // Certificate source
        root.Children.Add(SectionHeader("Signing certificate", 16));
        var usePfx = true;
        var sourceRow = new WrapPanel();
        sourceRow.Children.Add(Pill("PFX / P12 file", "FolioSignSource", true, () => { usePfx = true; }));
        sourceRow.Children.Add(Pill($"Windows certificate store ({storeIdentities.Count})", "FolioSignSource", false, () => { usePfx = false; }));
        root.Children.Add(sourceRow);

        var pfxPath = ProInput();
        var browse = Btn("Browse...", "SecondaryButton", () =>
        {
            var dlg = new OpenFileDialog { Title = "Choose a PKCS#12 certificate", Filter = "PKCS#12 certificates (*.pfx;*.p12)|*.pfx;*.p12|All files (*.*)|*.*" };
            if (dlg.ShowDialog() == true) pfxPath.Text = dlg.FileName;
        });
        var pfxRow = new Grid();
        pfxRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pfxRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(pfxPath, 0);
        browse.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(browse, 1);
        pfxRow.Children.Add(pfxPath);
        pfxRow.Children.Add(browse);
        root.Children.Add(ProField("PFX file (with private key)", pfxRow));
        var pfxPwd = ProPassword();
        root.Children.Add(ProField("PFX password (if any)", pfxPwd));

        var storeList = new ListBox { Height = 78, ItemsSource = storeIdentities, DisplayMemberPath = "DisplayName" }.Style<ListBox>("FlatListBox");
        if (storeIdentities.Count > 0) storeList.SelectedIndex = 0;
        root.Children.Add(ProField("Personal certificate (Current User > My, with private key)", storeList));
        if (storeIdentities.Count == 0)
            root.Children.Add(Hint("No usable personal certificates with a private key were found in the Windows Current User store. Use a PFX file, or import a certificate (a hardware-backed key can be used through its CNG provider).", 0));

        // Details
        root.Children.Add(SectionHeader("Signature details", 14));
        var reason = ProInput("Approved");
        root.Children.Add(ProField("Reason", reason));
        var location = ProInput("", false);
        root.Children.Add(ProField("Location (optional)", location));
        var contact = ProInput("", false);
        root.Children.Add(ProField("Contact info (optional)", contact));
        var tsUrl = ProInput("", false);
        root.Children.Add(ProField("RFC 3161 timestamp authority URL (optional)", tsUrl));

        // Appearance
        root.Children.Add(SectionHeader("Appearance", 8));
        root.Children.Add(ProField($"Visible signature page (1 to {pageCount})", ProInput((currentPage + 1).ToString(CultureInfo.InvariantCulture), false, 32)));
        var pageBox = (TextBox)((StackPanel)root.Children[^1]).Children[1];
        var visible = ProCheck("Show a visible signature field (placed at the lower-right of the chosen page)", false);
        root.Children.Add(visible);
        var useInk = ProCheck("Draw a saved signature profile as ink", profiles.Count > 0);
        useInk.IsEnabled = false;
        root.Children.Add(useInk);
        var profileList = new ListBox { Height = 64, ItemsSource = profiles, DisplayMemberPath = "Name", IsEnabled = false }.Style<ListBox>("FlatListBox");
        if (profiles.Count > 0) profileList.SelectedIndex = 0;
        root.Children.Add(ProField("Saved signature profile", profileList, 8));
        if (profiles.Count == 0) root.Children.Add(Hint("No saved signature profiles yet: the visible field will show the signer name and signing time.", 0));

        visible.Checked += (_, _) => { useInk.IsEnabled = profiles.Count > 0; profileList.IsEnabled = profiles.Count > 0 && useInk.IsChecked == true; };
        visible.Unchecked += (_, _) => { useInk.IsEnabled = false; profileList.IsEnabled = false; };
        useInk.Checked += (_, _) => profileList.IsEnabled = visible.IsChecked == true && profiles.Count > 0;
        useInk.Unchecked += (_, _) => profileList.IsEnabled = false;

        // Certification
        root.Children.Add(SectionHeader("Certification (DocMDP)", 10));
        var certify = ProCheck("Certify this document (adds /Perms /DocMDP; only one certification is allowed)", false);
        root.Children.Add(certify);
        var certLevel = 2;
        var certRow = new WrapPanel();
        certRow.Children.Add(Pill("Level 1 - no changes", "FolioCertLevel", false, () => certLevel = 1));
        certRow.Children.Add(Pill("Level 2 - forms & signatures", "FolioCertLevel", true, () => certLevel = 2));
        certRow.Children.Add(Pill("Level 3 - annotations", "FolioCertLevel", false, () => certLevel = 3));
        root.Children.Add(certRow);

        var err = ErrorBanner("Enter a PFX file with a private key.");
        root.Children.Add(err);

        void Ok()
        {
            SignatureIdentity? store = null;
            string pfx = pfxPath.Text.Trim();
            if (!usePfx)
            {
                store = storeList.SelectedItem as SignatureIdentity;
                if (store is null) { ShowError(err, "Choose a certificate from the Windows certificate store."); storeList.Focus(); return; }
            }
            else if (pfx.Length == 0) { ShowError(err, "Enter a PFX file with a private key."); pfxPath.Focus(); return; }
            else if (!File.Exists(pfx)) { ShowError(err, "The PFX file could not be found."); pfxPath.Focus(); return; }
            bool isVisible = visible.IsChecked == true;
            int pageIndex = currentPage;
            if (isVisible)
            {
                if (!int.TryParse(pageBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int one) || one < 1 || one > pageCount)
                { ShowError(err, $"Enter a page number between 1 and {pageCount}."); pageBox.Focus(); return; }
                pageIndex = one - 1;
            }
            var profile = isVisible && useInk.IsChecked == true ? profileList.SelectedItem as SignatureProfile : null;
            int level = certify.IsChecked == true ? certLevel : 0;
            submit(new DigitalSignRequest(
                !usePfx, store, pfx, pfxPwd.Password ?? "",
                reason.Text.Trim(), location.Text.Trim(), contact.Text.Trim(), tsUrl.Text.Trim(),
                isVisible, pageIndex, profile, level));
        }
        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => submit(null)),
            Btn("Sign & save", "PrimaryButton", Ok, isDefault: true)));
        return root;
    }

    public static FrameworkElement BuildSignatureResults(IReadOnlyList<SignatureInfo> signatures, Action close)
    {
        var root = new StackPanel { MinWidth = 560, MaxWidth = 700 };
        root.Children.Add(Title("Digital signature validation"));
        root.Children.Add(Body(signatures.Count == 0
            ? "No digital signatures were found in the saved document."
            : $"{signatures.Count} signature(s) found. Validation checks the CMS digest, signer signature, certificate chain and any RFC 3161 timestamp."));

        var list = new ListBox { Height = 340, Margin = new Thickness(0, 14, 0, 0) }.Style<ListBox>("FlatListBox");
        // A list box of wrapped cards lets long validity details stay readable.
        list.ItemsSource = signatures.Select(s =>
        {
            string validity = s.Validity switch
            {
                SignatureValidity.Valid => "VALID (trusted chain)",
                SignatureValidity.ValidUntrusted => "VALID (certificate not trusted by Windows)",
                SignatureValidity.DocumentModified => "DOCUMENT MODIFIED after signing",
                SignatureValidity.Invalid => "INVALID",
                _ => "UNSUPPORTED / could not inspect",
            };
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
            text.SetResourceReference(TextBlock.ForegroundProperty, "App.TextPrimary");
            string body =
                $"Field: {s.FieldName}   |   SubFilter: {s.SubFilter}\r\n" +
                $"Signer: {s.SignerName}   ({s.Subject})\r\n" +
                $"Result: {validity}\r\n" +
                $"{s.Summary}\r\n" +
                $"Signing time: {(s.SigningTime is { } st ? st.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture) : "-")}\r\n" +
                $"Covers whole document: {(s.CoversWholeDocument ? "Yes" : "No")}   |   Page: {(s.PageIndex >= 0 ? (s.PageIndex + 1).ToString(CultureInfo.InvariantCulture) : "-")}   |   Certification level: {(s.CertificationLevel > 0 ? s.CertificationLevel.ToString(CultureInfo.InvariantCulture) : "-")}\r\n" +
                $"Reason: {(string.IsNullOrEmpty(s.Reason) ? "-" : s.Reason)}   |   Location: {(string.IsNullOrEmpty(s.Location) ? "-" : s.Location)}\r\n" +
                $"Timestamp: {(s.TimestampTime is { } tt ? tt.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture) + "  " + s.TimestampAuthority + "  " + (s.TimestampValid ? "token valid" : "token invalid") + (s.TimestampTrusted ? " / trusted" : " / untrusted") : "none")}" +
                (string.IsNullOrEmpty(s.Error) ? "" : "\r\nError: " + s.Error);
            text.Text = body;
            return text;
        }).ToList();
        root.Children.Add(list);
        root.Children.Add(Hint("Trust means the signer certificate chains to a trusted root on this PC. A revocation check needs network access and is not performed automatically.", 8));
        root.Children.Add(ButtonRow(Btn("Close", "PrimaryButton", close, isDefault: true)));
        return root;
    }

    // ------------------------------------------------------------------ edit text

    public static FrameworkElement BuildEditTextDialog(int pageNumber, IReadOnlyList<TextLine> lines, Action<EditTextRequest?> submit)
    {
        var root = new StackPanel { MinWidth = 520, MaxWidth = 660 };
        root.Children.Add(Title($"Edit text - page {pageNumber}"));
        root.Children.Add(Body("Choose a text line on the saved page and replace it. The line is rewritten with an embedded standard Helvetica font at the same position and keeps the original text colour (converted to RGB)."));

        if (lines.Count == 0)
        {
            root.Children.Add(Body("No text lines were found on this page. Scanned image pages have no text layer yet - try Recognize text (OCR) first.", 14));
            root.Children.Add(ButtonRow(Btn("Close", "PrimaryButton", () => submit(null), isDefault: true)));
            return root;
        }
        var list = new ListBox { Height = 190, ItemsSource = lines, DisplayMemberPath = "Text", Margin = new Thickness(0, 14, 0, 0) }.Style<ListBox>("FlatListBox");
        list.SelectedIndex = 0;
        root.Children.Add(list);
        var replacement = ProInput(lines[0].Text, true, 84);
        replacement.Margin = new Thickness(0, 12, 0, 0);
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is TextLine line) replacement.Text = line.Text;
        };
        root.Children.Add(ProField("Replacement text", replacement, 4));
        root.Children.Add(Hint("The entire selected line is replaced, so include any other words that should remain on that line.", 0));
        var err = ErrorBanner("Choose a line and enter its new text.");
        root.Children.Add(err);

        void Ok()
        {
            if (list.SelectedItem is not TextLine line) { ShowError(err, "Choose a line to replace."); return; }
            string text = replacement.Text ?? "";
            if (text.Length == 0 && line.Text.Length > 0) { ShowError(err, "Enter the replacement text (the line cannot be empty here)."); replacement.Focus(); return; }
            submit(new EditTextRequest(line.Rect, text, line.Text));
        }
        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => submit(null)),
            Btn("Replace text", "PrimaryButton", Ok, isDefault: true)));
        return root;
    }

    // ------------------------------------------------------------------ images

    private sealed class ImageRow
    {
        public PageImageInfo Info { get; init; } = null!;
        public string Label { get; init; } = "";
    }

    public static FrameworkElement BuildImagesDialog(string pageLabel, IReadOnlyList<PageImageInfo> images, Action<ImageDialogRequest?> submit)
    {
        var root = new StackPanel { MinWidth = 540, MaxWidth = 680 };
        root.Children.Add(Title($"Images on {pageLabel}"));
        root.Children.Add(Body(images.Count == 0
            ? "No image XObjects were found on this page."
            : "Images are listed from the saved page. Replacing swaps the image pixels in place; deleting removes the image from the content stream and resources."));

        if (images.Count == 0)
        {
            root.Children.Add(ButtonRow(Btn("Close", "PrimaryButton", () => submit(null), isDefault: true)));
            return root;
        }
        var rows = images.Select(i => new ImageRow
        {
            Info = i,
            Label = $"{i.ResourceName} - {i.PixelWidth} x {i.PixelHeight} px - {i.Filter} - {i.ColorSpace} - placed {i.PlacementCount}x ({FormatFileSize(i.PixelWidth * i.PixelHeight * 3L)} approx RGB)",
        }).ToList();
        var list = new ListBox { Height = 220, ItemsSource = rows, DisplayMemberPath = "Label", Margin = new Thickness(0, 14, 0, 0) }.Style<ListBox>("FlatListBox");
        list.SelectedIndex = 0;
        root.Children.Add(list);
        var err = ErrorBanner("Choose an image first.");
        root.Children.Add(err);

        void Replace()
        {
            if (list.SelectedItem is not ImageRow row) { ShowError(err, "Choose an image first."); return; }
            var dlg = new OpenFileDialog { Title = "Choose a replacement image", Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff)|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff|All files (*.*)|*.*" };
            if (dlg.ShowDialog() != true) return;
            submit(new ImageDialogRequest(true, row.Info.ResourceName, dlg.FileName));
        }
        void Delete()
        {
            if (list.SelectedItem is not ImageRow row) { ShowError(err, "Choose an image first."); return; }
            submit(new ImageDialogRequest(false, row.Info.ResourceName, null));
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        buttons.Children.Add(Btn("Delete image", "DangerButton", Delete));
        buttons.Children.Add(Btn("Replace with image...", "SecondaryButton", Replace));
        buttons.Children.Add(Btn("Cancel", "PrimaryButton", () => submit(null), isDefault: true));
        root.Children.Add(buttons);
        root.Children.Add(Hint("PNG, JPEG, BMP and TIFF images are decoded with Windows Imaging Component. Transparency is preserved with an SMask; the image keeps its placement and size on the page.", 8));
        return root;
    }

    // ------------------------------------------------------------------ OCR

    public static FrameworkElement BuildOcrDialog(int pageCount, int currentPage, IReadOnlyList<string> languages,
        string? sessionLanguage, Action<OcrDialogRequest?> submit)
    {
        pageCount = Math.Max(1, pageCount);
        currentPage = Math.Clamp(currentPage, 0, pageCount - 1);
        var root = new StackPanel { MinWidth = 500, MaxWidth = 620 };
        root.Children.Add(Title("Recognize text (OCR)"));
        root.Children.Add(Body("Runs the on-device Windows OCR engine on rendered pages and adds an invisible, selectable text layer behind the scans. Nothing is uploaded anywhere."));

        root.Children.Add(SectionHeader("Recognition language", 16));
        var langItems = new List<string> { "(System default language)" };
        langItems.AddRange(languages);
        var langList = new ListBox { Height = 100, ItemsSource = langItems, DisplayMemberPath = "", Margin = new Thickness(0, 0, 0, 0) }.Style<ListBox>("FlatListBox");
        langList.SelectedIndex = 0;
        if (!string.IsNullOrWhiteSpace(sessionLanguage))
        {
            for (int i = 1; i < langItems.Count; i++)
                if (string.Equals(langItems[i], sessionLanguage, StringComparison.OrdinalIgnoreCase)) { langList.SelectedIndex = i; break; }
        }
        root.Children.Add(langList);
        root.Children.Add(Hint(languages.Count == 0
            ? "No OCR language packs are installed. Folio will try the Windows user-profile language; if Windows OCR is missing, install a language pack in Windows Settings."
            : "Only languages installed in Windows are shown. OCR quality depends on scan resolution, contrast and page rotation.", 6));

        root.Children.Add(SectionHeader("Pages", 14));
        var mode = 0; // 0 current, 1 all, 2 range
        var pagesPanel = new StackPanel();
        var row = new WrapPanel();
        row.Children.Add(Pill($"Current page ({currentPage + 1})", "FolioOcrPages", true, () => mode = 0));
        row.Children.Add(Pill("All pages", "FolioOcrPages", false, () => mode = 1));
        row.Children.Add(Pill("Page range", "FolioOcrPages", false, () => mode = 2));
        pagesPanel.Children.Add(row);
        var from = ProInput("1", false, 32);
        from.Width = 60;
        var to = ProInput(pageCount.ToString(CultureInfo.InvariantCulture), false, 32);
        to.Width = 60;
        var rangeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        rangeRow.Children.Add(InlineLabel("From"));
        rangeRow.Children.Add(from);
        rangeRow.Children.Add(InlineLabel("to"));
        rangeRow.Children.Add(to);
        rangeRow.Children.Add(InlineLabel($"of {pageCount}"));
        pagesPanel.Children.Add(rangeRow);
        root.Children.Add(pagesPanel);
        root.Children.Add(Hint("Existing text on a page is kept. OCR words are added in text render mode 3 (invisible) so search and copy still work without changing the page appearance.", 6));
        var err = ErrorBanner("Enter a valid page range.");
        root.Children.Add(err);

        void Ok()
        {
            string? lang = langList.SelectedIndex > 0 ? langItems[langList.SelectedIndex] : null;
            int first = currentPage, last = currentPage;
            if (mode == 1) { first = 0; last = pageCount - 1; }
            else if (mode == 2)
            {
                if (!int.TryParse(from.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int f) ||
                    !int.TryParse(to.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int t) ||
                    f < 1 || t < 1 || f > pageCount || t > pageCount || f > t)
                { ShowError(err, $"Enter a valid page range between 1 and {pageCount}."); from.Focus(); return; }
                first = f - 1; last = t - 1;
            }
            submit(new OcrDialogRequest(lang, first, last));
        }
        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => submit(null)),
            Btn("Recognize & save", "PrimaryButton", Ok, isDefault: true)));
        return root;
    }

    // ------------------------------------------------------------------ preflight / accessibility / compare

    public static FrameworkElement BuildPreflightDialog(PreflightReport report, Action<bool> submit)
    {
        var root = new StackPanel { MinWidth = 600, MaxWidth = 760 };
        root.Children.Add(Title("Preflight / PDF-A"));
        root.Children.Add(Body(report.Conforms
            ? "No blocking PDF/A issues were found by the built-in best-effort check."
            : "The document has issues that would stop it from being archived as PDF/A."));
        var g = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(Card(StackPanelOf(
            ProHeaderValue("Summary", report.Summary),
            ProHeaderValue("PDF version / pages", $"{report.Version} - {report.PageCount} page(s)"),
            ProHeaderValue("Encryption", report.IsEncrypted ? "Yes (PDF/A forbids encryption)" : "No"))));
        var right = Card(StackPanelOf(
            ProHeaderValue("XMP metadata", report.HasXmp ? "Present" : "Missing"),
            ProHeaderValue("Output intent", report.HasOutputIntent ? "Present" : "Missing"),
            ProHeaderValue("Structure tree", report.HasStructureTree ? "Present" : "Missing")));
        right.Margin = new Thickness(0, 0, 0, 8);
        Grid.SetColumn(right, 1);
        g.Children.Add(right);
        foreach (UIElement c in g.Children) if (c is FrameworkElement fe) fe.Margin = new Thickness(0, 0, 0, 8);
        root.Children.Add(g);

        root.Children.Add(SectionHeader("Findings", 6));
        var items = report.Issues.Select(i =>
            $"[{i.Severity}] {i.Code}: {i.Message}" + (string.IsNullOrEmpty(i.Detail) ? "" : "\r\n    " + i.Detail)).ToList();
        if (items.Count == 0) items.Add("No issues found.");
        var list = new ListBox { ItemsSource = items, Height = 200 }.Style<ListBox>("FlatListBox");
        root.Children.Add(list);
        root.Children.Add(Hint("Repair & save as PDF/A removes encryption, JavaScript and actions, re-encodes LZW streams, embeds the Windows sRGB ICC output intent, writes XMP metadata and sets language/title. It cannot embed missing fonts - those remain as errors and are listed above. This is not a full veraPDF/ISO certification.", 8));
        root.Children.Add(ButtonRow(
            Btn("Close", "SecondaryButton", () => submit(false)),
            Btn("Repair & save as PDF/A", "PrimaryButton", () => submit(true), isDefault: !report.Conforms)));
        return root;
    }

    private static StackPanel StackPanelOf(params UIElement[] children)
    {
        var p = new StackPanel();
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    public static FrameworkElement BuildAccessibilityDialog(AccessibilityReport report, string defaultLanguage, string defaultTitle,
        Action<AccessibilityFixRequest?> submit)
    {
        var root = new StackPanel { MinWidth = 600, MaxWidth = 760 };
        root.Children.Add(Title("Accessibility check"));
        root.Children.Add(Body(report.Summary));
        root.Children.Add(Card(StackPanelOf(
            ProHeaderValue("Score", $"{report.Score} / 100 - {(report.Conforms ? "no blocking errors" : report.ErrorCount + " error(s)")}"),
            ProHeaderValue("Structure", $"{(report.Tagged ? "Tagged" : "Not tagged")} - {report.StructureElements} element(s), {report.PagesTagged}/{report.PageCount} page(s) tagged, {report.MarkedContentRefs} marked-content reference(s)"),
            ProHeaderValue("Metadata", $"Title: {(report.HasTitle ? report.Title : "missing")} - Language: {(report.HasLanguage ? report.Language : "missing")} - DisplayDocTitle: {(report.DisplayDocTitle ? "yes" : "no")}"),
            ProHeaderValue("Figures / headings", $"{report.FigureCount} figure(s), {report.FiguresWithoutAlt} without alt text - {report.HeadingCount} heading(s)"))));

        root.Children.Add(SectionHeader("Findings", 6));
        var items = report.Issues.Select(i => $"[{i.Severity}] {i.Code}: {i.Message}").ToList();
        if (items.Count == 0) items.Add("No accessibility issues found by the heuristic audit.");
        root.Children.Add(new ListBox { ItemsSource = items, Height = 150 }.Style<ListBox>("FlatListBox"));

        TextBox? lang = null, title = null;
        if (!report.Tagged)
        {
            var form = new Grid { Margin = new Thickness(0, 12, 0, 0) };
            form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            lang = ProInput(string.IsNullOrWhiteSpace(defaultLanguage) ? "en-US" : defaultLanguage);
            title = ProInput(defaultTitle);
            var left = ProField("Language (BCP-47)", lang, 0);
            var right = ProField("Document title", title, 0);
            right.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetColumn(left, 0); Grid.SetColumn(right, 1);
            form.Children.Add(left); form.Children.Add(right);
            root.Children.Add(form);
            root.Children.Add(Hint("Auto-tag wraps each painted text block in marked content, builds a Document > Part > P structure tree with ParentTree entries, and sets /Lang, /MarkInfo and ViewerPreferences /DisplayDocTitle. Reading order is the content-stream order; complex layouts still need manual review in a full editor.", 8));
        }
        var banner = ErrorBanner("Enter a language tag such as en-US and a non-empty title.");
        root.Children.Add(banner);

        void Fix()
        {
            string l = (lang?.Text ?? "").Trim(), t = (title?.Text ?? "").Trim();
            if (l.Length == 0 || t.Length == 0) { ShowError(banner, "Enter a language tag such as en-US and a non-empty title."); return; }
            submit(new AccessibilityFixRequest(l, t));
        }
        if (report.Tagged)
            root.Children.Add(ButtonRow(Btn("Close", "PrimaryButton", () => submit(null), isDefault: true)));
        else
            root.Children.Add(ButtonRow(
                Btn("Close", "SecondaryButton", () => submit(null)),
                Btn("Auto-tag & save", "PrimaryButton", Fix, isDefault: true)));
        return root;
    }

    public static FrameworkElement BuildCompareDialog(ComparisonReport report, string nameA, string nameB, Action close)
    {
        var root = new StackPanel { MinWidth = 640, MaxWidth = 800 };
        root.Children.Add(Title("Compare documents"));
        root.Children.Add(Body($"{nameA}  vs  {nameB}"));
        root.Children.Add(Body(report.Summary, 6));
        root.Children.Add(Card(StackPanelOf(
            ProHeaderValue("Overview", $"Pages: {report.PagesA} vs {report.PagesB} - pages differing: {report.DifferingPages} - overall similarity: {report.OverallSimilarity * 100:0.0}% - visual check: {(report.Visual ? "on" : "off")}"),
            ProHeaderValue("Result", report.Identical ? "Identical page by page (text and rendered pixels)." : "Differences were found. Text changes are listed below; rendering and layout changes are reflected in the similarity."))));

        var items = new List<string>();
        foreach (var p in report.Pages)
        {
            string state = p.OnlyInA ? "Only in first document" : p.OnlyInB ? "Only in second document" : p.VisuallyDifferent ? "Visually different" : "Visually similar";
            if (p.OnlyInA || p.OnlyInB || p.VisuallyDifferent || p.TextChanges > 0)
                items.Add($"Page {p.PageIndex + 1}: {state} - similarity {p.Similarity * 100:0.0}%, pixel difference {p.PixelDifference * 100:0.00}%, {p.TextChanges} text change(s)");
        }
        foreach (var c in report.TextChanges.Take(250))
            items.Add($"Page {c.PageIndex + 1} [{c.Kind}] {c.Text}");
        if (report.TextChanges.Count > 250) items.Add($"... and {report.TextChanges.Count - 250} more text changes.");
        if (items.Count == 0) items.Add("No differing pages or text changes.");
        root.Children.Add(SectionHeader("Differences", 12));
        root.Children.Add(new ListBox { ItemsSource = items, Height = 240 }.Style<ListBox>("FlatListBox"));
        root.Children.Add(Hint("Comparison uses PDFium text extraction and low-resolution rendered pixel sampling (BGRx). It is a review aid, not a pixel-exact prepress proof.", 8));
        root.Children.Add(ButtonRow(Btn("Close", "PrimaryButton", close, isDefault: true)));
        return root;
    }

    // ------------------------------------------------------------------ form authoring / JavaScript / XFA

    public static FrameworkElement BuildFormFieldDialog(int pageNumber, PdfRect rect, Action<FormFieldSpec?> submit)
    {
        var root = new StackPanel { MinWidth = 500, MaxWidth = 620 };
        root.Children.Add(Title($"Add form field - page {pageNumber}"));
        root.Children.Add(Body($"The field covers a {rect.Width:0} x {rect.Height:0} pt box on the page and is saved as a real AcroForm widget with an appearance stream."));

        var kind = FormFieldKind.Text;
        var kindRow = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        StackPanel? textPanel = null, checkPanel = null, choicePanel = null, radioPanel = null;
        void Update()
        {
            if (textPanel is not null) textPanel.Visibility = kind == FormFieldKind.Text ? Visibility.Visible : Visibility.Collapsed;
            if (checkPanel is not null) checkPanel.Visibility = kind == FormFieldKind.CheckBox ? Visibility.Visible : Visibility.Collapsed;
            if (choicePanel is not null) choicePanel.Visibility = kind is FormFieldKind.ComboBox or FormFieldKind.ListBox ? Visibility.Visible : Visibility.Collapsed;
            if (radioPanel is not null) radioPanel.Visibility = kind == FormFieldKind.Radio ? Visibility.Visible : Visibility.Collapsed;
        }
        void AddKind(string label, FormFieldKind k)
        {
            var rb = Pill(label, "FolioFieldKind", k == FormFieldKind.Text, () => { kind = k; Update(); });
            kindRow.Children.Add(rb);
        }
        AddKind("Text field", FormFieldKind.Text);
        AddKind("Check box", FormFieldKind.CheckBox);
        AddKind("Drop-down", FormFieldKind.ComboBox);
        AddKind("List box", FormFieldKind.ListBox);
        AddKind("Radio group", FormFieldKind.Radio);
        root.Children.Add(kindRow);

        root.Children.Add(SectionHeader("Field", 10));
        var name = ProInput("Field" + (pageNumber * 100 + rect.X.GetHashCode() % 90 + 10));
        root.Children.Add(ProField("Name (unique; duplicates get a suffix)", name));
        var tooltip = ProInput();
        root.Children.Add(ProField("Tooltip (optional)", tooltip));

        var valueBox = ProInput();
        textPanel = new StackPanel();
        textPanel.Children.Add(ProField("Initial text value", valueBox));
        var multiline = ProCheck("Multiline text (wraps in the drawn box)", false);
        textPanel.Children.Add(multiline);
        root.Children.Add(textPanel);

        checkPanel = new StackPanel { Visibility = Visibility.Collapsed };
        var checkedBox = ProCheck("Checked initially", false);
        checkPanel.Children.Add(checkedBox);
        root.Children.Add(checkPanel);

        var options = ProInput("Option 1\r\nOption 2\r\nOption 3", true, 76);
        choicePanel = new StackPanel { Visibility = Visibility.Collapsed };
        choicePanel.Children.Add(ProField("Options (one per line)", options));
        var choiceValue = ProInput();
        choicePanel.Children.Add(ProField("Initially selected value (optional; defaults to the first option)", choiceValue));
        root.Children.Add(choicePanel);

        radioPanel = new StackPanel { Visibility = Visibility.Collapsed };
        var radioOptions = ProInput("Choice 1\r\nChoice 2\r\nChoice 3", true, 70);
        radioPanel.Children.Add(ProField("Choices (one per line; widgets stack vertically inside the drawn box)", radioOptions));
        var radioValue = ProInput("Choice 1");
        radioPanel.Children.Add(ProField("Initially selected choice (optional)", radioValue));
        root.Children.Add(radioPanel);

        var err = ErrorBanner("Enter a name and at least one option.");
        root.Children.Add(err);

        void Ok()
        {
            string fieldName = name.Text.Trim();
            if (fieldName.Length == 0) { ShowError(err, "Enter a field name."); name.Focus(); return; }
            var spec = new FormFieldSpec
            {
                Kind = kind,
                Name = fieldName,
                Rect = rect,
                Tooltip = string.IsNullOrWhiteSpace(tooltip.Text) ? null : tooltip.Text.Trim(),
            };
            if (kind == FormFieldKind.Text)
            {
                spec.Value = valueBox.Text ?? "";
                spec.Multiline = multiline.IsChecked == true;
            }
            else if (kind == FormFieldKind.CheckBox)
            {
                spec.Checked = checkedBox.IsChecked == true;
                spec.Value = spec.Checked ? "Yes" : "Off";
            }
            else
            {
                var text = kind == FormFieldKind.Radio ? radioOptions.Text : options.Text;
                string[] opts = (text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
                if (opts.Length == 0) { ShowError(err, "Enter at least one option (one per line)."); return; }
                spec.Options = opts;
                spec.Value = (kind == FormFieldKind.Radio ? radioValue.Text : choiceValue.Text).Trim();
                if (spec.Value.Length == 0 || !opts.Contains(spec.Value)) spec.Value = opts[0];
            }
            submit(spec);
        }
        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => submit(null)),
            Btn("Add field", "PrimaryButton", Ok, isDefault: true)));
        FocusOnLoad(name);
        return root;
    }

    public static FrameworkElement BuildFormJsDialog(IReadOnlyList<string> fieldNames, Action<FormJsRequest?> submit)
    {
        var root = new StackPanel { MinWidth = 620, MaxWidth = 760 };
        root.Children.Add(Title("Form JavaScript (sandboxed)"));
        root.Children.Add(Body("Run Acrobat-style form scripts against a field dictionary. The script runs locally in a restricted JavaScript engine - no file, network or system access - and results are a preview only."));

        root.Children.Add(SectionHeader("Script", 14));
        var sample =
            "// Example: total = quantity x price\n" +
            "var q = Number(getField('quantity').value);\n" +
            "var p = Number(getField('price').value);\n" +
            "event.value = isNaN(q * p) ? '' : String(q * p);\n";
        var script = ProInput(sample, true, 140);
        root.Children.Add(ProField("JavaScript", script));
        root.Children.Add(Hint("Supported helpers: getField(name).value / .valueAsString, event.value, this.getField, AFSimple_Calculate('SUM'|'PRD'|'AVG'|'MIN'|'MAX', [fields]), AFPercent_Format, AFNumber_Format, app.alert, console.println. Loops and memory are limited.", 0));

        root.Children.Add(SectionHeader("Fields", 12));
        string initialFields = fieldNames.Count > 0
            ? string.Join("\r\n", fieldNames.Take(80).Select(n => n + "=")) + (fieldNames.Count > 80 ? $"\r\n# ... {fieldNames.Count - 80} more fields" : "")
            : "quantity=12\r\nprice=3.5\r\n";
        var fields = ProInput(initialFields, true, 110);
        root.Children.Add(ProField("name=value per line", fields));
        var eventName = ProInput("total");
        root.Children.Add(ProField("Event field name (optional; sets event.name)", eventName));
        var err = ErrorBanner("Enter a script to run and one field per line as name=value.");
        root.Children.Add(err);

        void Ok()
        {
            string code = script.Text ?? "";
            if (string.IsNullOrWhiteSpace(code)) { ShowError(err, "Enter a script to run."); script.Focus(); return; }
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var raw in (fields.Text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = raw.Trim();
                if (line.StartsWith('#')) continue;
                int eq = line.IndexOf('=');
                string key = (eq >= 0 ? line[..eq] : line).Trim();
                if (key.Length == 0) continue;
                dict[key] = eq >= 0 ? line[(eq + 1)..].Trim() : "";
            }
            submit(new FormJsRequest(code, dict, eventName.Text.Trim()));
        }
        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => submit(null)),
            Btn("Run script", "PrimaryButton", Ok, isDefault: true)));
        return root;
    }

    public static FrameworkElement BuildFormJsResult(FormJsResult result, Action close)
    {
        var root = new StackPanel { MinWidth = 580, MaxWidth = 740 };
        root.Children.Add(Title("Form JavaScript result"));
        root.Children.Add(Body(result.Ok ? "The script ran successfully." : "The script failed: " + (result.Error ?? "unknown error")));
        if (result.Ok)
        {
            var lines = new List<string>
            {
                $"event.value: {(result.EventValueChanged ? result.EventValue : "(not changed)")}",
            };
            lines.AddRange(result.Logs.Select(l => "log: " + l));
            if (result.Fields.Count > 0)
                lines.Add("fields: " + string.Join(", ", result.Fields.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => $"{k.Key}={k.Value}")));
            var list = new ListBox { ItemsSource = lines, Height = 180, Margin = new Thickness(0, 14, 0, 0) }.Style<ListBox>("FlatListBox");
            root.Children.Add(list);
        }
        root.Children.Add(Hint("The sandbox never sees the document itself. To write values back, edit the form fields in Folio or save the PDF after filling them.", 8));
        root.Children.Add(ButtonRow(Btn("Close", "PrimaryButton", close, isDefault: true)));
        return root;
    }

    public static FrameworkElement BuildXfaDialog(int packetCount, IReadOnlyList<XfaForm.XfaField> fields, Action<XfaDialogRequest?> submit)
    {
        var root = new StackPanel { MinWidth = 560, MaxWidth = 700 };
        root.Children.Add(Title("XFA form data"));
        root.Children.Add(Body($"This document contains an XFA form ({packetCount} packet(s), {fields.Count} data field(s)). Folio edits the XFA datasets XML; it does not render Adobe's dynamic XFA layout, so the page view stays as PDFium draws it."));

        var listPanel = new StackPanel();
        var boxes = new List<(string Name, TextBox Box)>();
        foreach (var f in fields)
        {
            var tb = ProInput(f.Value);
            boxes.Add((f.Name, tb));
            listPanel.Children.Add(ProField(f.Name, tb, 8));
        }
        if (fields.Count == 0) listPanel.Children.Add(Body("No dataset fields were found in the XFA datasets packet.", 8));
        root.Children.Add(new ScrollViewer { Content = listPanel, MaxHeight = 280, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 12, 0, 0) });

        root.Children.Add(SectionHeader("Add or update a node", 12));
        var newPath = ProInput();
        root.Children.Add(ProField("Data path (dot-separated, e.g. form1.invoice.total)", newPath));
        var newValue = ProInput();
        root.Children.Add(ProField("Value", newValue));
        var err = ErrorBanner("Enter a data path and value to add a new node.");
        root.Children.Add(err);

        void Ok()
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (n, b) in boxes) values[n] = b.Text ?? "";
            string path = newPath.Text.Trim();
            if (path.Length > 0) values[path] = (newValue.Text ?? "").Trim();
            if (values.Count == 0) { ShowError(err, "There are no XFA fields to save."); newPath.Focus(); return; }
            submit(new XfaDialogRequest(values));
        }
        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => submit(null)),
            Btn("Save XFA data", "PrimaryButton", Ok, isDefault: true)));
        return root;
    }

    // ------------------------------------------------------------------ WebDAV

    private sealed class WebDavRow
    {
        public string Label { get; init; } = "";
        public string Relative { get; init; } = "";
        public bool IsCollection { get; init; }
    }

    public static FrameworkElement BuildWebDavDialog(string mode, string defaultRemotePath, Action<WebDavDialogRequest?> submit)
    {
        bool download = string.Equals(mode, "download", StringComparison.OrdinalIgnoreCase);
        var root = new StackPanel { MinWidth = 580, MaxWidth = 720 };
        root.Children.Add(Title(download ? "Download from WebDAV" : "Upload to WebDAV"));
        root.Children.Add(Body(download
            ? "Connect to any WebDAV server (Nextcloud, ownCloud, Apache mod_dav, IIS, NAS...) and choose a PDF to download."
            : "Upload the saved current PDF to any WebDAV server. Intermediate folders are created with MKCOL when the server allows it."));

        var url = ProInput("https://");
        root.Children.Add(ProField("Server / base URL (for example https://server/remote.php/dav/files/me/)", url));
        var user = ProInput();
        root.Children.Add(ProField("User name (optional; Basic authentication)", user));
        var password = ProPassword();
        root.Children.Add(ProField("Password / app password (optional)", password));

        var folder = ProInput(download ? "" : "");
        var remote = ProInput(defaultRemotePath);
        var list = new ListBox { Height = 150, DisplayMemberPath = "Label" }.Style<ListBox>("FlatListBox");
        var rows = new List<WebDavRow>();
        WebDavClient? Client() => string.IsNullOrWhiteSpace(url.Text) ? null : new WebDavClient(url.Text.Trim(), user.Text.Trim(), password.Password ?? "");

        if (download)
        {
            root.Children.Add(ProField("Remote folder to browse (relative to the base URL; blank for the root)", folder));
            var connect = Btn("Connect & list folder", "SecondaryButton", () => { });
            connect.Click += async (_, _) =>
            {
                using var client = Client();
                if (client is null) { ShowError(FindBanner(root)!, "Enter the WebDAV server URL first."); return; }
                connect.IsEnabled = false;
                try
                {
                    var entries = await client.ListAsync(folder.Text.Trim());
                    string prefix = folder.Text.Trim().Trim('/');
                    rows.Clear();
                    foreach (var e in entries)
                    {
                        string rel = (prefix.Length > 0 ? prefix + "/" : "") + e.Name;
                        if (e.IsCollection) rel += "/";
                        rows.Add(new WebDavRow { Label = (e.IsCollection ? "[folder] " : "") + e.Name + (e.IsCollection ? "" : $"  ({FormatFileSize(e.Size)})"), Relative = e.IsCollection ? rel : rel.TrimEnd('/'), IsCollection = e.IsCollection });
                    }
                    list.ItemsSource = null;
                    list.ItemsSource = rows;
                    if (rows.Count == 0) ShowError(FindBanner(root)!, "The folder is empty.");
                }
                catch (Exception ex)
                {
                    ShowError(FindBanner(root)!, ex.Message);
                }
                finally { connect.IsEnabled = true; }
            };
            root.Children.Add(connect);
            root.Children.Add(ProField("Folder contents (select a file, or type a path below)", list));
            list.SelectionChanged += (_, _) =>
            {
                if (list.SelectedItem is WebDavRow { IsCollection: false } row) remote.Text = row.Relative;
            };
            root.Children.Add(ProField("Remote PDF path (relative to the base URL)", remote));
        }
        else
        {
            root.Children.Add(ProField("Remote destination path (relative to the base URL, e.g. folio/report.pdf)", remote));
        }
        root.Children.Add(Hint("Credentials are sent only to this server using Basic auth over HTTPS (use an app password). Nothing is stored permanently.", 0));
        var err = ErrorBanner("Enter the server URL and the remote PDF path.");
        root.Children.Add(err);

        void Ok()
        {
            string u = url.Text.Trim();
            if (u.Length == 0 || u == "https://") { ShowError(err, "Enter the WebDAV server URL."); url.Focus(); return; }
            if (!u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !u.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) u = "https://" + u;
            string r = remote.Text.Trim().TrimStart('/');
            if (r.Length == 0 || r.EndsWith('/')) { ShowError(err, "Enter the remote PDF file path (not just a folder)."); remote.Focus(); return; }
            submit(new WebDavDialogRequest(u, user.Text.Trim(), password.Password ?? "", r));
        }
        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => submit(null)),
            Btn(download ? "Download..." : "Upload", "PrimaryButton", Ok, isDefault: true)));
        return root;
    }

    // ------------------------------------------------------------------ form field picker

    public static FrameworkElement BuildFieldPicker(string title, string hint, string confirmLabel,
        IReadOnlyList<string> fieldNames, Action<string?> submit)
    {
        var root = new StackPanel { MinWidth = 460, MaxWidth = 620 };
        root.Children.Add(Title(title));
        root.Children.Add(Body(hint));
        var list = new ListBox
        {
            ItemsSource = fieldNames,
            Height = 220,
            Margin = new Thickness(0, 14, 0, 0),
        }.Style<ListBox>("FlatListBox");
        if (fieldNames.Count > 0) list.SelectedIndex = 0;
        root.Children.Add(list);
        root.Children.Add(Hint("Names are the fully qualified AcroForm field names in the saved file.", 8));
        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => submit(null)),
            Btn(confirmLabel, "PrimaryButton", () => submit(list.SelectedItem as string), isDefault: true)));
        return root;
    }
}
