using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using PdfReader.Core.Pdf;

namespace PdfReader.Tests;

internal static class ProTestKit
{
    public static readonly string Fixtures = PdfEngineTests.Fixtures;
    public static readonly string OutputDir = Path.Combine(Path.GetTempPath(), "folio-pro-output");

    static ProTestKit() => Directory.CreateDirectory(OutputDir);

    public static string Work(string name) => Path.Combine(OutputDir, name);

    public static string CopyFixture(string fixture, string workName)
    {
        string target = Work(workName);
        File.Copy(Path.Combine(Fixtures, fixture), target, true);
        return target;
    }

    public static string Brochure => Path.Combine(Fixtures, "brochure.pdf");

    /// <summary>Minimal one-page PDF built with the Folio toolkit. Optionally embeds a font, adds JavaScript or leaves the content uncompressed.</summary>
    public static string CreateMinimalPdf(string workName, bool embedFont = true, bool withJs = false, bool compress = true, string text = "Hello PDF/A world")
    {
        string path = Work(workName);
        var f = PdfFile.CreateEmpty();
        var catalog = f.Catalog!;
        var pages = new PdfDict().SetName("Type", "Pages").Set("Count", 1).Set("Kids", new PdfArray());
        int pagesNum = f.AddObject(pages);
        catalog["Pages"] = new PdfRef(pagesNum);

        var font = new PdfDict().SetName("Type", "Font").SetName("Subtype", "Type1").SetName("BaseFont", "Helvetica").SetName("Encoding", "WinAnsiEncoding");
        if (embedFont)
        {
            var fontFile = new PdfStream(new PdfDict().Set("Length", 4), new byte[] { 1, 2, 3, 4 });
            var fd = new PdfDict().SetName("Type", "FontDescriptor").SetName("FontName", "Helvetica")
                .Set("Flags", 32).Set("FontBBox", new PdfArray(new PdfObj[] { new PdfNum(-166), new PdfNum(-225), new PdfNum(1000), new PdfNum(931) }))
                .Set("ItalicAngle", 0).Set("Ascent", 718).Set("Descent", -207).Set("CapHeight", 718).Set("StemV", 88);
            fd["FontFile"] = new PdfRef(f.AddObject(fontFile));
            font["FontDescriptor"] = fd;
        }
        int fontNum = f.AddObject(font);

        byte[] content = Encoding.Latin1.GetBytes($"BT /F1 24 Tf 72 700 Td ({text}) Tj ET");
        if (compress) content = PdfFilters.Deflate(content);
        var csDict = new PdfDict().Set("Length", content.Length);
        if (compress) csDict.SetName("Filter", "FlateDecode");
        int csNum = f.AddObject(new PdfStream(csDict, content));

        var page = new PdfDict().SetName("Type", "Page").Set("Parent", new PdfRef(pagesNum))
            .Set("MediaBox", new PdfArray(new PdfObj[] { new PdfNum(0), new PdfNum(0), new PdfNum(612), new PdfNum(792) }))
            .Set("Resources", new PdfDict().Set("Font", new PdfDict().Set("F1", new PdfRef(fontNum))))
            .Set("Contents", new PdfRef(csNum));
        int pageNum = f.AddObject(page);
        pages["Kids"] = new PdfArray(new PdfObj[] { new PdfRef(pageNum) });
        if (withJs)
            catalog["OpenAction"] = new PdfDict().SetName("S", "JavaScript").Set("JS", "app.alert('hello');");
        f.CollectGarbage();
        PdfWriter.WriteFull(f, path);
        return path;
    }

    public static (string PfxPath, string Password) CreateSelfSignedPfx(string workName, string commonName = "Folio Test Signer")
    {
        string path = Work(workName);
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=" + commonName, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, false));
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(365));
        const string password = "folio-test";
        File.WriteAllBytes(path, cert.Export(X509ContentType.Pfx, password));
        return (path, password);
    }
}

// ====================================================================== content tools

public class ProContentTests
{
    [Fact]
    public void TextLines_Listed_EditReplacesTextInPdfium()
    {
        string src = ProTestKit.Brochure;
        var file = PdfFile.Load(src);
        var lines = ContentEditor.ListTextLines(file, 0);
        Assert.True(lines.Count >= 5);
        var first = lines[0];
        Assert.Equal("Folio", first.Text);
        Assert.True(first.Rect.Width > 20 && first.Rect.Height > 10);

        string output = ProTestKit.Work("pro-edit.pdf");
        var result = ContentEditor.EditText(src, output, 0, first.Rect, "Edited by Folio toolkit", null, new AnnotationColor(200, 30, 30));
        Assert.True(result.Changed);
        Assert.Equal(1, result.LinesRemoved);
        Assert.Equal(1, result.LinesAdded);

        var after = ContentEditor.ListTextLines(PdfFile.Load(output), 0);
        Assert.Contains(after, l => l.Text.Contains("Edited by Folio toolkit"));
        Assert.DoesNotContain(after, l => l.Text == "Folio");
    }

    [Fact]
    public void EditText_DefaultColourKeepsOriginalTextColour()
    {
        string src = ProTestKit.Brochure;
        var lines = ContentEditor.ListTextLines(PdfFile.Load(src), 0);
        var title = Assert.Single(lines, l => l.Text == "Folio");
        // The brochure title is light text on a dark cover; replacement the same text must not turn dark.
        Assert.True(title.Color.R > 180 && title.Color.G > 180 && title.Color.B > 180,
            $"Expected a light title colour, got ({title.Color.R},{title.Color.G},{title.Color.B}).");

        var file = PdfFile.Load(src);
        var res = ContentEditor.EditText(file, 0, title.Rect, "Folio 2");
        Assert.True(res.Changed);
        var edited = Assert.Single(ContentEditor.ListTextLines(file, 0), l => l.Text == "Folio 2");
        Assert.Equal(title.Color, edited.Color);
        Assert.NotEqual(new AnnotationColor(20, 20, 20), edited.Color);
        // The cover title is bold; the replacement keeps bold and uses the matching standard font.
        Assert.True(edited.FirstRun!.Bold, "Expected the replacement run to stay bold.");
        var pageRes = file.GetPageResources(file.GetPages()[0])!;
        var fonts = Assert.IsType<PdfDict>(file.Resolve(pageRes["Font"]));
        Assert.Contains(fonts.Items.Values, v => file.Resolve(v) is PdfDict fd && fd["BaseFont"] is PdfName bn && bn.Value == "Helvetica-Bold");
    }

    [Fact]
    public async Task Redaction_RemovesTextAndAnnotationsPermanently()
    {
        var engine = PdfEngine.Instance;
        string src = ProTestKit.CopyFixture("brochure.pdf", "pro-redact-src.pdf");
        // Add a sticky note inside the line we are going to redact.
        var info = await engine.OpenAsync(src);
        var line = ContentEditor.ListTextLines(PdfFile.Load(src), 0).First(l => l.Text.Contains("Documents"));
        int noteIndex;
        try
        {
            noteIndex = await engine.AddTextNoteAsync(info.Id, 0, line.Rect.Left + 2, line.Rect.Top + 2, AnnotationColor.Yellow, "Secret note body", "Tester");
            await engine.SaveAsync(info.Id, src);
        }
        finally { await engine.CloseAsync(info.Id); }

        var withNote = PdfFile.Load(src);
        Assert.Contains(ContentEditor.ListTextLines(withNote, 0), l => l.Text.Contains("Documents"));

        string output = ProTestKit.Work("pro-redact.pdf");
        var res = ContentEditor.ApplyRedactions(src, output, new Dictionary<int, List<PdfRect>> { [0] = new() { line.Rect.Inflate(1) } });
        Assert.True(res[0].TextRunsRemoved >= 1);
        Assert.True(res[0].AnnotsRemoved >= 1);

        var redacted = PdfFile.Load(output);
        var lines = ContentEditor.ListTextLines(redacted, 0);
        Assert.DoesNotContain(lines, l => l.Text.Contains("Documents, beautifully read"));
        Assert.DoesNotContain(lines, l => l.Text == line.Text);
        Assert.DoesNotContain(redacted.Objects.Values.OfType<PdfDict>(), d => d["Contents"] is PdfStr c && c.Text == "Secret note body");

        var open = await engine.OpenAsync(output);
        try
        {
            var text = await engine.GetPageTextAsync(open.Id, 0);
            Assert.DoesNotContain("Documents, beautifully read", text.Text);
            Assert.Contains("Folio", text.Text);
            var annots = await engine.GetAnnotationsAsync(open.Id, 0);
            Assert.DoesNotContain(annots, a => a.Contents == "Secret note body");
        }
        finally { await engine.CloseAsync(open.Id); }
    }

    [Fact]
    public async Task OcrTextLayer_IsInvisibleYetSearchable()
    {
        string src = ProTestKit.Brochure;
        string output = ProTestKit.Work("pro-ocr.pdf");
        int added = ContentEditor.AddTextLayer(src, output, 0, new[]
        {
            new OcrWord { Text = "INVOICE", Rect = new PdfRect(60, 60, 90, 20) },
            new OcrWord { Text = "Total 42.00", Rect = new PdfRect(60, 92, 100, 14) },
            new OcrWord { Text = "   ", Rect = new PdfRect(60, 120, 10, 10) },
        });
        Assert.Equal(2, added);
        var file = PdfFile.Load(output);
        // The OCR layer is invisible (text render mode 3), so it is not part of the visible text lines.
        Assert.Contains("3 Tr", ProContentTests.GetDecodedPageContent(file, 0));
        Assert.DoesNotContain(ContentEditor.ListTextLines(file, 0), l => l.Text == "INVOICE");
        // ...but it is still real, selectable text for PDFium.
        var engine = PdfEngine.Instance;
        var info = await engine.OpenAsync(output);
        try
        {
            var text = await engine.GetPageTextAsync(info.Id, 0);
            Assert.Contains("INVOICE", text.Text);
            Assert.Contains("Total 42.00", text.Text);
            // Rendered pixels must be unchanged because the layer uses text render mode 3 (invisible).
            var withLayer = await engine.RenderPageAsync(info.Id, 0, 0.6, false);
            var plainInfo = await engine.OpenAsync(src);
            try
            {
                var plain = await engine.RenderPageAsync(plainInfo.Id, 0, 0.6, false);
                Assert.Equal(plain.Length, withLayer.Length);
                int diff = 0;
                for (int i = 0; i < plain.Length; i++) if (Math.Abs(plain[i] - withLayer[i]) > 8) diff++;
                Assert.True(diff < plain.Length / 2000, $"OCR layer changed {diff} channel samples of the rendering.");
            }
            finally { await engine.CloseAsync(plainInfo.Id); }
        }
        finally { await engine.CloseAsync(info.Id); }
    }

    [Fact]
    public async Task Images_CanBeListedReplacedAndDeleted()
    {
        // Build a PDF with one image XObject drawn on page 1.
        var engine = PdfEngine.Instance;
        string src = ProTestKit.Work("pro-image-src.pdf");
        BuildImagePdf(src);
        var file = PdfFile.Load(src);
        var images = ContentEditor.ListImages(file, 0);
        Assert.Single(images);
        Assert.Equal("Im1", images[0].ResourceName);
        Assert.Equal(4, images[0].PixelWidth);
        Assert.Equal(3, images[0].PixelHeight);
        Assert.Equal("FlateDecode", images[0].Filter);
        Assert.Equal(1, images[0].PlacementCount);

        // Replace with a solid red image, with alpha mask.
        string replaced = ProTestKit.Work("pro-image-replaced.pdf");
        var f2 = PdfFile.Load(src);
        int w = 6, h = 5;
        var rgb = new byte[w * h * 3];
        var alpha = new byte[w * h];
        for (int i = 0; i < w * h; i++) { rgb[i * 3] = 255; alpha[i] = 255; }
        ContentEditor.ReplaceImage(f2, 0, "Im1", new ImageData { Width = w, Height = h, Rgb = rgb, Alpha = alpha });
        f2.CollectGarbage();
        PdfWriter.WriteFull(f2, replaced);
        var f3 = PdfFile.Load(replaced);
        var imgs3 = ContentEditor.ListImages(f3, 0);
        Assert.Equal(6, imgs3[0].PixelWidth);
        Assert.Equal(5, imgs3[0].PixelHeight);

        var info = await engine.OpenAsync(replaced);
        try
        {
            var pixels = await engine.RenderPageAsync(info.Id, 0, 0.5, false);
            // The image placement covers user-space x 320..600, y 400..780, which is display-space y 12..392.
            int redPixels = 0;
            int width = (int)Math.Ceiling(612 * 0.5);
            for (int y = 8; y < 190; y++)
                for (int x = (int)(320 * 0.5); x < (int)(600 * 0.5); x++)
                {
                    int i = (y * width + x) * 4;
                    if (pixels[i + 2] > 180 && pixels[i + 1] < 90 && pixels[i] < 90) redPixels++;
                }
            Assert.True(redPixels > 2000, $"Expected red replacement pixels, found {redPixels}.");
        }
        finally { await engine.CloseAsync(info.Id); }

        // Delete removes the image placement and the resource from that page.
        string deleted = ProTestKit.Work("pro-image-deleted.pdf");
        var f4 = PdfFile.Load(src);
        int removed = ContentEditor.DeleteImage(f4, 0, "Im1");
        Assert.Equal(1, removed);
        f4.CollectGarbage();
        PdfWriter.WriteFull(f4, deleted);
        var f5 = PdfFile.Load(deleted);
        Assert.Empty(ContentEditor.ListImages(f5, 0));
        Assert.DoesNotContain(f5.Objects.Values.OfType<PdfStream>(), s => s.Dict["Subtype"] is PdfName sn && sn.Value == "Image");
    }

    private static void BuildImagePdf(string path)
    {
        var f = PdfFile.CreateEmpty();
        var catalog = f.Catalog!;
        var pages = new PdfDict().SetName("Type", "Pages").Set("Count", 1).Set("Kids", new PdfArray());
        int pagesNum = f.AddObject(pages);
        catalog["Pages"] = new PdfRef(pagesNum);

        int w = 4, h = 3;
        var px = new byte[w * h * 3];
        for (int i = 0; i < w * h; i++) { px[i * 3] = 0; px[i * 3 + 1] = 0; px[i * 3 + 2] = 255; }
        var raw = PdfFilters.Deflate(px);
        var imgDict = new PdfDict().SetName("Type", "XObject").SetName("Subtype", "Image").Set("Width", w).Set("Height", h)
            .SetName("ColorSpace", "DeviceRGB").Set("BitsPerComponent", 8).SetName("Filter", "FlateDecode").Set("Length", raw.Length);
        int imgNum = f.AddObject(new PdfStream(imgDict, raw));

        byte[] cs = PdfFilters.Deflate(Encoding.Latin1.GetBytes("q 280 0 0 380 320 400 cm /Im1 Do Q"));
        int csNum = f.AddObject(new PdfStream(new PdfDict().SetName("Filter", "FlateDecode").Set("Length", cs.Length), cs));
        var page = new PdfDict().SetName("Type", "Page").Set("Parent", new PdfRef(pagesNum))
            .Set("MediaBox", new PdfArray(new PdfObj[] { new PdfNum(0), new PdfNum(0), new PdfNum(612), new PdfNum(792) }))
            .Set("Resources", new PdfDict().Set("XObject", new PdfDict().Set("Im1", new PdfRef(imgNum))))
            .Set("Contents", new PdfRef(csNum));
        int pageNum = f.AddObject(page);
        pages["Kids"] = new PdfArray(new PdfObj[] { new PdfRef(pageNum) });
        f.CollectGarbage();
        PdfWriter.WriteFull(f, path);
    }

    [Fact]
    public async Task ColorConversion_AndSeparations_ProduceValidPdfs()
    {
        var engine = PdfEngine.Instance;
        string src = ProTestKit.Brochure;
        string cmyk = ProTestKit.Work("pro-cmyk.pdf");
        var report = ContentEditor.ConvertToCmyk(src, cmyk);
        Assert.Equal(7, report.PagesProcessed);
        Assert.True(report.ColorOperatorsRewritten > 10);
        var file = PdfFile.Load(cmyk);
        var content = GetDecodedPageContent(file, 0);
        Assert.Contains(" k", content);
        Assert.DoesNotContain(" rg", content);
        Assert.DoesNotContain(" RG", content);
        var info = await engine.OpenAsync(cmyk);
        try
        {
            Assert.Equal(7, info.PageCount);
            var original = await engine.OpenAsync(src);
            try
            {
                var before = (await engine.GetPageTextAsync(original.Id, 0)).Text;
                var after = (await engine.GetPageTextAsync(info.Id, 0)).Text;
                Assert.Equal(before, after);
            }
            finally { await engine.CloseAsync(original.Id); }
        }
        finally { await engine.CloseAsync(info.Id); }

        string sepDir = ProTestKit.Work("pro-sep");
        if (Directory.Exists(sepDir)) Directory.Delete(sepDir, true);
        var sep = ContentEditor.ExportSeparations(src, sepDir);
        Assert.Equal(4, sep.Files.Count);
        Assert.Contains(sep.Files, p => p.EndsWith("Cyan.pdf"));
        Assert.Contains(sep.Files, p => p.EndsWith("Black.pdf"));
        foreach (var path in sep.Files)
        {
            Assert.True(new FileInfo(path).Length > 100);
            var si = await engine.OpenAsync(path);
            try { Assert.Equal(7, si.PageCount); }
            finally { await engine.CloseAsync(si.Id); }
        }
    }

    internal static string GetDecodedPageContent(PdfFile file, int pageIndex)
    {
        var page = file.GetPages()[pageIndex];
        var c = page["Contents"];
        var list = new List<PdfStream>();
        if (file.Resolve(c) is PdfStream s) list.Add(s);
        else if (file.Resolve(c) is PdfArray arr) foreach (var it in arr.Items) if (file.Resolve(it) is PdfStream ss) list.Add(ss);
        var sb = new StringBuilder();
        foreach (var st in list) sb.Append(Encoding.Latin1.GetString(st.Decode()));
        return sb.ToString();
    }

    [Fact]
    public void AutoTag_CreatesStructureTreeAndAuditPasses()
    {
        var before = AccessibilityAudit.Audit(ProTestKit.Brochure);
        Assert.False(before.Tagged);
        Assert.True(before.ErrorCount >= 2);
        Assert.True(before.Score < 60);

        string tagged = ProTestKit.Work("pro-tagged.pdf");
        int elements = ContentEditor.AutoTag(ProTestKit.Brochure, tagged, "en-US", "Folio Brochure");
        Assert.True(elements > 20);

        var after = AccessibilityAudit.Audit(tagged);
        Assert.True(after.Tagged);
        Assert.True(after.HasLanguage);
        Assert.Equal("en-US", after.Language);
        Assert.True(after.HasTitle);
        Assert.Equal("Folio Brochure", after.Title);
        Assert.True(after.DisplayDocTitle);
        Assert.True(after.ParentTreeValid);
        Assert.Equal(7, after.PagesTagged);
        Assert.True(after.MarkedContentRefs >= 7);
        Assert.Equal(0, after.ErrorCount);
        Assert.True(after.Score >= 80, $"score={after.Score}");

        // Auto-tagging must not change what the text extraction returns.
        var f = PdfFile.Load(tagged);
        Assert.Contains(ContentEditor.ListTextLines(f, 0), l => l.Text == "Folio");
    }
}

// ====================================================================== security / signatures / preflight

public class ProSecurityTests
{
    [Theory]
    [InlineData(PdfEncryptionAlgorithm.Aes256)]
    [InlineData(PdfEncryptionAlgorithm.Aes128)]
    [InlineData(PdfEncryptionAlgorithm.Rc4_128)]
    public async Task Encryption_RoundTrip_WithOpenAndOwnerPasswords(PdfEncryptionAlgorithm algorithm)
    {
        string tag = algorithm.ToString();
        string encrypted = ProTestKit.Work($"pro-enc-{tag}.pdf");
        var options = new SecurityOptions
        {
            Enabled = true, Algorithm = algorithm, UserPassword = "open-sesame", OwnerPassword = "owner-pass",
            PermitPrint = true, PermitHighQualityPrint = false, PermitModify = false, PermitCopy = false,
            PermitAnnotate = false, PermitFillForms = true, PermitAccessibility = true, PermitAssemble = false,
        };
        PdfSecurity.Apply(ProTestKit.Brochure, encrypted, null, options);
        Assert.True(PdfSecurity.IsEncrypted(encrypted));
        Assert.True(PdfFile.Load(encrypted, "open-sesame").IsEncrypted);

        Assert.Throws<PdfPasswordException>(() => PdfFile.Load(encrypted));
        Assert.Throws<PdfPasswordException>(() => PdfFile.Load(encrypted, "wrong-password"));

        var user = PdfFile.Load(encrypted, "open-sesame");
        Assert.False(user.WasOwnerUnlocked);
        Assert.Equal("Folio Product Brochure", (user.Info?["Title"] as PdfStr)?.Text ?? "");
        Assert.Equal(7, user.GetPages().Count);
        Assert.Equal("Folio", ContentEditor.ListTextLines(user, 0)[0].Text);

        var owner = PdfFile.Load(encrypted, "owner-pass");
        Assert.True(owner.WasOwnerUnlocked);

        // PDFium must open an encrypted file with the user password and reject a missing one.
        var engine = PdfEngine.Instance;
        var info = await engine.OpenAsync(encrypted, "open-sesame");
        try
        {
            Assert.Equal(7, info.PageCount);
            var text = await engine.GetPageTextAsync(info.Id, 0);
            Assert.Contains("Folio", text.Text);
        }
        finally { await engine.CloseAsync(info.Id); }
        await Assert.ThrowsAsync<PdfPasswordException>(() => engine.OpenAsync(encrypted));

        // Stripping security with the owner password produces a plain document.
        string decrypted = ProTestKit.Work($"pro-dec-{tag}.pdf");
        PdfSecurity.Apply(encrypted, decrypted, "owner-pass", null);
        Assert.False(PdfSecurity.IsEncrypted(decrypted));
        var plain = PdfFile.Load(decrypted);
        Assert.Equal(7, plain.GetPages().Count);
        Assert.Equal("Folio", ContentEditor.ListTextLines(plain, 0)[0].Text);
    }

    [Fact]
    public void Encryption_ReencryptsWithNewPassword()
    {
        string first = ProTestKit.Work("pro-enc-first.pdf");
        string second = ProTestKit.Work("pro-enc-second.pdf");
        PdfSecurity.Apply(ProTestKit.Brochure, first, null, new SecurityOptions { UserPassword = "one", OwnerPassword = "owner1" });
        PdfSecurity.Apply(first, second, "one", new SecurityOptions { Algorithm = PdfEncryptionAlgorithm.Aes128, UserPassword = "two", OwnerPassword = "owner2" });
        Assert.Throws<PdfPasswordException>(() => PdfFile.Load(second, "one"));
        var f = PdfFile.Load(second, "two");
        Assert.Equal(7, f.GetPages().Count);
        Assert.Equal("Folio", ContentEditor.ListTextLines(f, 0)[0].Text);
    }

    [Fact]
    public void Signatures_VisibleInvisibleCertifiedAndTwoSigners()
    {
        string src = ProTestKit.CreateMinimalPdf("pro-sign-src.pdf", compress: false);
        var (pfx, pw) = ProTestKit.CreateSelfSignedPfx("pro-signer1.pfx", "Alice Signer");
        var identity = SignatureIdentity.LoadPfx(pfx, pw);
        Assert.True(identity.HasPrivateKey);
        Assert.Contains("Alice Signer", identity.DisplayName);

        // Invisible approval signature.
        string invisible = ProTestKit.Work("pro-sign-invisible.pdf");
        var info1 = DigitalSignatures.Sign(src, invisible, identity, new SignOptions { Reason = "Approved", Location = "Dhaka", FieldName = "Approval1" });
        Assert.Equal("Approval1", info1.FieldName);
        var v1 = DigitalSignatures.Validate(invisible);
        Assert.Single(v1);
        Assert.True(v1[0].Validity is SignatureValidity.Valid or SignatureValidity.ValidUntrusted, $"{v1[0].Validity}: {v1[0].Summary}");
        Assert.True(v1[0].CoversWholeDocument);
        Assert.Contains("Alice Signer", v1[0].SignerName);
        Assert.Equal("Approved", v1[0].Reason);
        Assert.Equal(0, v1[0].PageIndex);
        Assert.Equal("adbe.pkcs7.detached", v1[0].SubFilter);

        // Visible signature with ink appearance.
        var rawStrokes = new List<IReadOnlyList<PdfPoint>>
        {
            new[] { new PdfPoint(0, 0), new PdfPoint(18, 28), new PdfPoint(52, 8), new PdfPoint(96, 22) },
            new[] { new PdfPoint(20, 16), new PdfPoint(72, 24) },
        };
        var profile = SignatureStore.Create("Alice Ink", "Drawn", rawStrokes, 3.0, SignatureColors.Blue);
        string visible = ProTestKit.Work("pro-sign-visible.pdf");
        var info2 = DigitalSignatures.Sign(src, visible, identity, new SignOptions
        {
            PageIndex = 0, Rect = new PdfRect(300, 60, 160, 50), AppearanceProfile = profile, Reason = "I approve this document",
            Location = "Dhaka", ContactInfo = "alice@example.com", FieldName = "Signature1",
        });
        Assert.Equal(0, info2.PageIndex);
        var v2 = DigitalSignatures.Validate(visible);
        Assert.Single(v2);
        Assert.True(v2[0].Validity is SignatureValidity.Valid or SignatureValidity.ValidUntrusted, $"{v2[0].Validity}: {v2[0].Summary}");
        Assert.Equal(0, v2[0].PageIndex);
        Assert.True(v2[0].CoversWholeDocument);

        // Certification signature with level 2.
        string certified = ProTestKit.Work("pro-sign-certified.pdf");
        DigitalSignatures.Sign(src, certified, identity, new SignOptions { CertificationLevel = 2, Reason = "Certified copy", FieldName = "Cert1" });
        var v3 = DigitalSignatures.Validate(certified);
        Assert.Single(v3);
        Assert.Equal(2, v3[0].CertificationLevel);
        Assert.True(v3[0].Validity is SignatureValidity.Valid or SignatureValidity.ValidUntrusted);

        // Two sequential incremental signatures: the first no longer covers the whole file.
        var (pfx2, pw2) = ProTestKit.CreateSelfSignedPfx("pro-signer2.pfx", "Bob Witness");
        var identity2 = SignatureIdentity.LoadPfx(pfx2, pw2);
        string two = ProTestKit.Work("pro-sign-two.pdf");
        DigitalSignatures.Sign(visible, two, identity2, new SignOptions { Reason = "Witnessed", FieldName = "Signature2" });
        var v4 = DigitalSignatures.Validate(two);
        Assert.Equal(2, v4.Count);
        var firstSig = v4.Single(s => s.FieldName == "Signature1");
        var secondSig = v4.Single(s => s.FieldName == "Signature2");
        Assert.Equal(SignatureValidity.DocumentModified, firstSig.Validity);
        Assert.False(firstSig.CoversWholeDocument);
        Assert.True(secondSig.Validity is SignatureValidity.Valid or SignatureValidity.ValidUntrusted);
        Assert.True(secondSig.CoversWholeDocument);
    }

    [Fact]
    public async Task Signatures_TamperingIsDetected_AndPdfiumOpensSignedFiles()
    {
        string src = ProTestKit.CreateMinimalPdf("pro-tamper-src.pdf", compress: false, text: "UNIQUE-SIGNED-CONTENT");
        var (pfx, pw) = ProTestKit.CreateSelfSignedPfx("pro-tamper.pfx");
        var identity = SignatureIdentity.LoadPfx(pfx, pw);
        string signed = ProTestKit.Work("pro-tamper-signed.pdf");
        DigitalSignatures.Sign(src, signed, identity, new SignOptions { FieldName = "Sig1" });
        Assert.Single(DigitalSignatures.Validate(signed));

        // 1. Appending bytes after signing breaks whole-document coverage.
        string appended = ProTestKit.Work("pro-tamper-appended.pdf");
        File.WriteAllBytes(appended, File.ReadAllBytes(signed).Concat(Encoding.ASCII.GetBytes("\n% appended after signing\n")).ToArray());
        var va = DigitalSignatures.Validate(appended);
        Assert.Single(va);
        Assert.Equal(SignatureValidity.DocumentModified, va[0].Validity);
        Assert.False(va[0].CoversWholeDocument);

        // 2. Changing a byte of the signed content invalidates the digest.
        byte[] data = File.ReadAllBytes(signed);
        byte[] needle = Encoding.ASCII.GetBytes("UNIQUE-SIGNED-CONTENT");
        int pos = FindBytes(data, needle);
        Assert.True(pos > 0);
        data[pos] ^= 0x01;
        string tampered = ProTestKit.Work("pro-tamper-modified.pdf");
        File.WriteAllBytes(tampered, data);
        var vt = DigitalSignatures.Validate(tampered);
        Assert.Single(vt);
        Assert.Equal(SignatureValidity.Invalid, vt[0].Validity);

        // 3. Signed files still open and render through PDFium.
        var engine = PdfEngine.Instance;
        var open = await engine.OpenAsync(signed);
        try
        {
            Assert.Equal(1, open.PageCount);
            var text = await engine.GetPageTextAsync(open.Id, 0);
            Assert.Contains("UNIQUE-SIGNED-CONTENT", text.Text);
        }
        finally { await engine.CloseAsync(open.Id); }
    }

    private static int FindBytes(byte[] haystack, byte[] needle)
    {
        for (int i = 0; i <= haystack.Length - needle.Length; i++)
        {
            bool ok = true;
            for (int j = 0; j < needle.Length; j++) if (haystack[i + j] != needle[j]) { ok = false; break; }
            if (ok) return i;
        }
        return -1;
    }

    [Fact]
    public void Preflight_DetectsProblems_AndRepairProducesConformingPdfA()
    {
        string withJs = ProTestKit.CreateMinimalPdf("pro-pre-js.pdf", embedFont: true, withJs: true);
        var before = Preflight.Validate(withJs);
        Assert.False(before.Conforms);
        Assert.Contains(before.Issues, i => i.Code == "JAVASCRIPT" && i.Severity == "Error");
        Assert.Contains(before.Issues, i => i.Code == "OUTPUT_INTENT" && i.Severity == "Error");
        Assert.Contains(before.Issues, i => i.Code == "METADATA" && i.Severity == "Error");

        string repaired = ProTestKit.Work("pro-pre-repaired.pdf");
        var after = Preflight.Repair(withJs, repaired);
        Assert.True(after.Conforms, string.Join("; ", after.Issues.Select(i => i.Code + ":" + i.Severity + ":" + i.Message)));
        Assert.Equal(0, after.ErrorCount);
        Assert.True(after.HasOutputIntent);
        Assert.True(after.HasXmp);
        Assert.DoesNotContain(after.Issues, i => i.Code == "JAVASCRIPT");
        Assert.Contains(after.Issues, i => i.Code == "XMP_PDFA" && i.Message.Contains("part 2"));

        var file = PdfFile.Load(repaired);
        Assert.Equal("Untitled document", (file.Resolve(file.Info!["Title"]) as PdfStr)?.Text);
        Assert.DoesNotContain(file.Objects.Values.OfType<PdfDict>(), d => d["S"] is PdfName sn && sn.Value == "JavaScript");
        Assert.Equal("en-US", (file.Resolve(file.Catalog!["Lang"]) as PdfStr)?.Text);
    }

    [Fact]
    public void Preflight_FlagsNonEmbeddedFonts_AndRepairStripsEncryption()
    {
        string plain = ProTestKit.CreateMinimalPdf("pro-pre-fonts.pdf", embedFont: false);
        var plainReport = Preflight.Validate(plain);
        Assert.Contains(plainReport.Issues, i => i.Code == "FONTS" && i.Severity == "Error");

        string encrypted = ProTestKit.Work("pro-pre-enc.pdf");
        PdfSecurity.Apply(ProTestKit.Brochure, encrypted, null, new SecurityOptions { UserPassword = "secret", OwnerPassword = "owner" });
        Assert.Throws<PdfPasswordException>(() => Preflight.Validate(encrypted));

        string repaired = ProTestKit.Work("pro-pre-enc-repaired.pdf");
        var r = Preflight.Repair(encrypted, repaired, password: "secret");
        Assert.False(r.IsEncrypted);
        Assert.DoesNotContain(r.Issues, i => i.Code == "ENCRYPTION");
        Assert.DoesNotContain(r.Issues, i => i.Code == "LZW");
        Assert.False(PdfSecurity.IsEncrypted(repaired));
        var f = PdfFile.Load(repaired);
        Assert.Equal(7, f.GetPages().Count);
        Assert.Equal("Folio", ContentEditor.ListTextLines(f, 0)[0].Text);
    }
}

// ====================================================================== compare / forms / XFA / media

public class ProToolsMiscTests
{
    [Fact]
    public async Task Compare_DetectsTextAndVisualDifferences()
    {
        string a = ProTestKit.CreateMinimalPdf("pro-cmp-a.pdf");
        string b = ProTestKit.Work("pro-cmp-b.pdf");
        File.Copy(a, b, true);
        var same = await DocumentCompare.CompareAsync(a, b);
        Assert.True(same.Identical);
        Assert.Equal(0, same.DifferingPages);
        Assert.Equal(1.0, same.OverallSimilarity, 3);

        // Text-only change.
        string edited = ProTestKit.CreateMinimalPdf("pro-cmp-edited.pdf", text: "Hello PDF/X world");
        var textCmp = await DocumentCompare.CompareAsync(a, edited);
        Assert.False(textCmp.Identical);
        Assert.Equal(1, textCmp.DifferingPages);
        Assert.Contains(textCmp.TextChanges, c => c.Kind == "Removed" && c.Text.Contains("Hello PDF/A world"));
        Assert.Contains(textCmp.TextChanges, c => c.Kind == "Added" && c.Text.Contains("Hello PDF/X world"));
        Assert.True(textCmp.Pages[0].VisuallyDifferent);
        Assert.True(textCmp.OverallSimilarity < 1.0);

        // Text extraction only, no pixels.
        var textOnly = await DocumentCompare.CompareAsync(a, edited, visual: false);
        Assert.True(textOnly.Pages[0].TextChanges >= 2);
        Assert.Equal(0, textOnly.Pages[0].PixelDifference);

        // Extra page in one document.
        string twoPages = ProTestKit.Work("pro-cmp-two.pdf");
        var f = PdfFile.Load(a);
        var pages = f.GetPages();
        var page0 = pages[0];
        var pagesNode = f.Resolve(page0["Parent"]) as PdfDict;
        var pagesRef = page0["Parent"] as PdfRef;
        // Duplicate the page by constructing a second page dictionary sharing resources/contents.
        var page2 = new PdfDict();
        foreach (var kv in page0.Items) page2.Items[kv.Key] = kv.Value;
        page2["Parent"] = pagesRef!;
        int page2Num = f.AddObject(page2);
        if (pagesNode is not null && f.Resolve(pagesNode["Kids"]) is PdfArray kids) { kids.Add(new PdfRef(page2Num)); pagesNode["Count"] = new PdfNum(2); }
        PdfWriter.WriteFull(f, twoPages);
        var two = await DocumentCompare.CompareAsync(a, twoPages);
        Assert.Equal(1, two.PagesA);
        Assert.Equal(2, two.PagesB);
        Assert.Equal(1, two.DifferingPages);
        Assert.True(two.Pages[1].OnlyInB);
        Assert.Contains(two.TextChanges, c => c.Kind == "Added" && c.PageIndex == 1);
    }

    [Fact]
    public async Task FormAuthoring_AddsEditableFields_AndRemovesThem()
    {
        var engine = PdfEngine.Instance;
        string src = ProTestKit.Brochure;
        string output = ProTestKit.Work("pro-form.pdf");
        var specs = new List<(int, FormFieldSpec)>
        {
            (0, new FormFieldSpec { Kind = FormFieldKind.Text, Name = "FullName", Rect = new PdfRect(300, 60, 200, 24), Value = "Ada Lovelace", Tooltip = "Your full name" }),
            (0, new FormFieldSpec { Kind = FormFieldKind.CheckBox, Name = "Agree", Rect = new PdfRect(300, 100, 16, 16), Checked = true }),
            (0, new FormFieldSpec
            {
                Kind = FormFieldKind.Radio, Name = "Color",
                RadioOptions = new() { new RadioOptionSpec { Value = "Red", Rect = new PdfRect(300, 140, 16, 16) }, new RadioOptionSpec { Value = "Blue", Rect = new PdfRect(320, 140, 16, 16), Selected = true } },
            }),
            (0, new FormFieldSpec { Kind = FormFieldKind.ComboBox, Name = "Country", Rect = new PdfRect(300, 180, 160, 22), Options = new[] { "Bangladesh", "Germany", "Canada" }, Value = "Bangladesh" }),
            (0, new FormFieldSpec { Kind = FormFieldKind.ListBox, Name = "Lang", Rect = new PdfRect(300, 220, 120, 56), Options = new[] { "English", "Bangla", "German" }, Value = "English" }),
            (1, new FormFieldSpec { Kind = FormFieldKind.Text, Name = "Notes", Rect = new PdfRect(72, 100, 300, 80), Multiline = true, Value = "A longer note that wraps inside the multiline widget." }),
        };
        int added = FormAuthoring.AddFields(src, output, specs);
        Assert.Equal(6, added);
        var names = FormAuthoring.ListFieldNames(output);
        foreach (var n in new[] { "FullName", "Agree", "Color", "Country", "Lang", "Notes" }) Assert.Contains(n, names);

        var info = await engine.OpenAsync(output);
        try
        {
            var annots = await engine.GetAnnotationsAsync(info.Id, 0);
            var fields = new List<FormFieldInfo>();
            foreach (var a in annots)
            {
                var ff = await engine.GetFormFieldAsync(info.Id, 0, a.Index);
                if (ff is not null && ff.FieldType >= 0) fields.Add(ff);
            }
            var fullName = fields.Single(f => f.Name == "FullName");
            Assert.Equal("Ada Lovelace", fullName.Value);
            var agree = fields.Single(f => f.Name == "Agree");
            Assert.True(agree.IsChecked);
            var colors = fields.Where(f => f.Name == "Color").ToList();
            Assert.Equal(2, colors.Count);
            Assert.All(colors, c => Assert.Equal("Blue", c.Value));
            var country = fields.Single(f => f.Name == "Country");
            Assert.Equal("Bangladesh", country.Value);
            Assert.Equal(new[] { "Bangladesh", "Germany", "Canada" }, country.Options.Select(o => o.Label).ToArray());
            var lang = fields.Single(f => f.Name == "Lang");
            Assert.Equal("English", lang.Value);

            // The authored text field is really editable through PDFium.
            var nameAnnot = annots.First(a => fields.Any(f => f.AnnotationIndex == a.Index && f.Name == "FullName"));
            Assert.True(await engine.SetFormTextAsync(info.Id, 0, nameAnnot.Index, "Grace Hopper"));
            var updated = await engine.GetFormFieldAsync(info.Id, 0, nameAnnot.Index);
            Assert.Equal("Grace Hopper", updated!.Value);
        }
        finally { await engine.CloseAsync(info.Id); }

        string afterRemove = ProTestKit.Work("pro-form-removed.pdf");
        Assert.True(FormAuthoring.RemoveField(output, afterRemove, "Country"));
        Assert.True(FormAuthoring.RemoveField(afterRemove, afterRemove, "Color"));
        var remaining = FormAuthoring.ListFieldNames(afterRemove);
        Assert.DoesNotContain("Country", remaining);
        Assert.DoesNotContain("Color", remaining);
        Assert.Contains("FullName", remaining);
        Assert.Contains("Agree", remaining);
        var info2 = await engine.OpenAsync(afterRemove);
        try
        {
            var annots = await engine.GetAnnotationsAsync(info2.Id, 0);
            var names2 = new List<string>();
            foreach (var a in annots)
            {
                var ff = await engine.GetFormFieldAsync(info2.Id, 0, a.Index);
                if (ff is not null && ff.Name.Length > 0) names2.Add(ff.Name);
            }
            Assert.DoesNotContain("Country", names2);
            Assert.DoesNotContain("Color", names2);
            Assert.Contains("FullName", names2);
        }
        finally { await engine.CloseAsync(info2.Id); }
    }

    [Fact]
    public void FormJavaScript_RunsInSandbox()
    {
        var fields = new Dictionary<string, string> { ["a"] = "12", ["b"] = "30", ["rate"] = "0.15", ["total"] = "" };
        var r1 = FormJavaScript.Run("event.value = Number(getField('a').value) + Number(getField('b').value);", fields, new FormJsEvent { Name = "total" });
        Assert.True(r1.Ok, r1.Error);
        Assert.Equal("42", r1.EventValue);
        Assert.Equal("42", r1.Fields["total"]);
        Assert.True(r1.EventValueChanged);

        var r2 = FormJavaScript.Run("AFSimple_Calculate('SUM', ['a', 'b']);", fields, new FormJsEvent { Name = "total" });
        Assert.True(r2.Ok);
        Assert.Equal("42", r2.Fields["total"]);

        var r3 = FormJavaScript.Run("AFSimple_Calculate('PRD', ['a', 'rate']);", fields, new FormJsEvent { Name = "total" });
        Assert.Equal("1.7999999999999998", r3.Fields["total"]);

        var r4 = FormJavaScript.Run("app.alert('Hello ' + this.getField('a').value); getField('total').value = 99;", fields);
        Assert.True(r4.Ok, r4.Error);
        Assert.Equal("99", r4.Fields["total"]);
        Assert.Contains("ALERT: Hello 12", r4.Logs);

        // The script never sees the caller's dictionary.
        Assert.Equal("", fields["total"]);

        var r5 = FormJavaScript.Run("while (true) {}", fields);
        Assert.False(r5.Ok);
        Assert.NotNull(r5.Error);

        var r6 = FormJavaScript.Run("this is not valid javascript (", fields);
        Assert.False(r6.Ok);
    }

    [Fact]
    public async Task Xfa_DatasetCanBeReadEditedAndWrittenBack()
    {
        string path = ProTestKit.Work("pro-xfa.pdf");
        var xf = PdfFile.Load(ProTestKit.Brochure);
        xf.LoadAllObjects();
        string templateXml = "<xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\"><template xmlns=\"http://www.xfa.org/schema/xfa-template/3.3/\"><subform name=\"form1\"/></template></xdp:xdp>";
        string dataXml = "<xfa:datasets xmlns:xfa=\"http://www.xfa.org/schema/xfa-data/1.0/\"><xfa:data><form1><invoice><amount>100</amount><customer>Acme</customer></invoice></form1></xfa:data></xfa:datasets>";
        byte[] tRaw = PdfFilters.Deflate(Encoding.UTF8.GetBytes(templateXml));
        byte[] dRaw = PdfFilters.Deflate(Encoding.UTF8.GetBytes(dataXml));
        int tNum = xf.AddObject(new PdfStream(new PdfDict().SetName("Filter", "FlateDecode").Set("Length", tRaw.Length), tRaw));
        int dNum = xf.AddObject(new PdfStream(new PdfDict().SetName("Filter", "FlateDecode").Set("Length", dRaw.Length), dRaw));
        var acro = xf.EnsureAcroForm();
        acro["XFA"] = new PdfArray(new PdfObj[] { new PdfRef(tNum), new PdfRef(dNum) });
        xf.CollectGarbage();
        PdfWriter.WriteFull(xf, path);

        Assert.False(XfaForm.IsXfa(ProTestKit.Brochure));
        Assert.True(XfaForm.IsXfa(path));
        var form = XfaForm.Load(path);
        Assert.True(form.HasXfa);
        Assert.True(form.HasTemplate);
        Assert.Equal(2, form.PacketCount);
        Assert.Equal("100", form.GetValue("form1.invoice.amount"));
        Assert.Equal("Acme", form.GetValue("form1.invoice.customer"));
        Assert.Contains(form.Fields, f => f.Name == "form1.invoice.amount" && f.Value == "100");

        Assert.True(form.SetValue("form1.invoice.amount", "250.50"));
        Assert.True(form.SetValue("form1.invoice.customer", "Globex & Co"));
        Assert.True(form.SetValue("form1.invoice.note", "Added node"));
        Assert.Equal("250.50", form.GetValue("form1.invoice.amount"));
        Assert.Contains("<invoice>", form.DatasetsXml);

        string saved = ProTestKit.Work("pro-xfa-saved.pdf");
        form.Save(path, saved);
        var reloaded = XfaForm.Load(saved);
        Assert.True(reloaded.HasXfa);
        Assert.True(reloaded.HasTemplate);
        Assert.Equal("250.50", reloaded.GetValue("form1.invoice.amount"));
        Assert.Equal("Globex & Co", reloaded.GetValue("form1.invoice.customer"));
        Assert.Equal("Added node", reloaded.GetValue("form1.invoice.note"));

        // Page content still opens and extracts in PDFium.
        var engine = PdfEngine.Instance;
        var info = await engine.OpenAsync(saved);
        try
        {
            Assert.Equal(7, info.PageCount);
            Assert.Contains("Folio", (await engine.GetPageTextAsync(info.Id, 0)).Text);
        }
        finally { await engine.CloseAsync(info.Id); }
    }

    [Fact]
    public void EmbeddedFiles_CanBeListedAndExtracted()
    {
        string path = ProTestKit.Work("pro-att.pdf");
        var af = PdfFile.Load(ProTestKit.Brochure);
        af.LoadAllObjects();
        byte[] payload = Encoding.UTF8.GetBytes("Hello from an embedded attachment! 0123456789");
        int AddFile(string name, string desc, string mime, byte[] data)
        {
            byte[] raw = PdfFilters.Deflate(data);
            var efDict = new PdfDict().SetName("Type", "EmbeddedFile").SetName("Subtype", mime.Replace("/", "#2F"))
                .SetName("Filter", "FlateDecode").Set("Length", raw.Length).Set("Params", new PdfDict().Set("Size", data.Length));
            int efNum = af.AddObject(new PdfStream(efDict, raw));
            var spec = new PdfDict().SetName("Type", "Filespec").Set("F", name).Set("UF", name).Set("Desc", desc).SetName("Subtype", mime)
                .Set("EF", new PdfDict().Set("F", new PdfRef(efNum)).Set("UF", new PdfRef(efNum)));
            return af.AddObject(spec);
        }
        int spec1 = AddFile("readme.txt", "A readme file", "text/plain", payload);
        int spec2 = AddFile("data.bin", "Binary data", "application/octet-stream", new byte[] { 0, 1, 2, 3, 255 });
        var names = af.Resolve(af.Catalog!["Names"]) as PdfDict;
        if (names is null) { names = new PdfDict(); af.Catalog!["Names"] = names; }
        names["EmbeddedFiles"] = new PdfDict().Set("Names", new PdfArray(new PdfObj[]
        {
            new PdfStr("readme.txt"), new PdfRef(spec1), new PdfStr("data.bin"), new PdfRef(spec2),
        }));
        af.CollectGarbage();
        PdfWriter.WriteFull(af, path);

        var atts = PdfMedia.ListAttachments(path);
        Assert.Equal(2, atts.Count);
        var readme = atts.Single(a => a.Name == "readme.txt");
        Assert.Equal(payload.Length, readme.Size);
        Assert.Equal(payload, readme.Data);
        Assert.Equal("text/plain", readme.MimeType);
        Assert.Equal("A readme file", readme.Description);
        Assert.Equal(new byte[] { 0, 1, 2, 3, 255 }, atts.Single(a => a.Name == "data.bin").Data);

        string dir = ProTestKit.Work("pro-att-out");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        var written = PdfMedia.ExtractAttachments(path, dir);
        Assert.Equal(2, written.Count);
        Assert.Equal(payload, File.ReadAllBytes(Path.Combine(dir, "readme.txt")));
        Assert.Equal(new byte[] { 0, 1, 2, 3, 255 }, File.ReadAllBytes(Path.Combine(dir, "data.bin")));
    }
}
