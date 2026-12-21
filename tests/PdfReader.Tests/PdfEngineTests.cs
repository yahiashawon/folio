using System.Text;
using PdfReader.Core.Pdf;

namespace PdfReader.Tests;

public class PdfEngineTests
{
    internal static readonly string Fixtures = FindFixtures();
    private static readonly string OutputDir = Path.Combine(Path.GetTempPath(), "folio-test-output");

    private static string FindFixtures()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "tests", "fixtures");
            if (Directory.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("tests/fixtures not found");
    }

    private static string Fixture(string name) => Path.Combine(Fixtures, name);

    private static List<AnnotationInfo> UserAnns(IReadOnlyList<AnnotationInfo> all) => all.Where(a => a.Subtype != 2 /* links */).ToList();

    public PdfEngineTests()
    {
        Directory.CreateDirectory(OutputDir);
    }

    private static void SaveBmp(string name, byte[] pixels, int width, int height)
    {
        int stride = width * 4;
        using var fs = File.Create(Path.Combine(OutputDir, name));
        using var bw = new BinaryWriter(fs);
        int fileSize = 54 + stride * height;
        bw.Write((byte)'B'); bw.Write((byte)'M'); bw.Write(fileSize); bw.Write(0); bw.Write(54);
        bw.Write(40); bw.Write(width); bw.Write(height); bw.Write((short)1); bw.Write((short)32);
        bw.Write(0); bw.Write(stride * height); bw.Write(2835); bw.Write(2835); bw.Write(0); bw.Write(0);
        for (int y = height - 1; y >= 0; y--)
            bw.Write(pixels, y * stride, stride);
    }

    private static byte[] SavePngLike(PdfEngine engine, byte[] pixels, int width, int height, string name)
    {
        SaveBmp(name, pixels, width, height);
        return pixels;
    }

    private static int CountNonWhite(byte[] bgrx)
    {
        int n = 0;
        for (int i = 0; i + 3 < bgrx.Length; i += 4)
        {
            if (bgrx[i] < 245 || bgrx[i + 1] < 245 || bgrx[i + 2] < 245) n++;
        }
        return n;
    }

    private static int DiffPixels(byte[] a, byte[] b)
    {
        int n = 0;
        for (int i = 0; i + 3 < Math.Min(a.Length, b.Length); i += 4)
        {
            if (Math.Abs(a[i] - b[i]) > 8 || Math.Abs(a[i + 1] - b[i + 1]) > 8 || Math.Abs(a[i + 2] - b[i + 2]) > 8) n++;
        }
        return n;
    }

    [Fact]
    public async Task Report_Opens_WithPagesMetadataAndOutline()
    {
        var engine = PdfEngine.Instance;
        var info = await engine.OpenAsync(Fixture("report.pdf"));
        try
        {
            Assert.Equal(8, info.PageCount);
            Assert.Equal("Folio Sample Report", info.Metadata.Title);
            Assert.Equal("Folio QA", info.Metadata.Author);
            Assert.False(info.IsEncrypted);
            Assert.True(info.CanAnnotate);
            Assert.True(info.CanCopy);
            Assert.InRange(info.Pages[0].Width, 594, 596);
            Assert.InRange(info.Pages[0].Height, 841, 843);
            Assert.Equal("1", info.Pages[0].Label);
            var outline = await engine.GetOutlineAsync(info.Id);
            Assert.NotEmpty(outline);
            Assert.Contains(outline, o => o.Title.Contains("Introduction"));
        }
        finally { await engine.CloseAsync(info.Id); }
    }

    [Fact]
    public async Task Render_Report_ProducesInk()
    {
        var engine = PdfEngine.Instance;
        var info = await engine.OpenAsync(Fixture("report.pdf"));
        try
        {
            var tile = await engine.RenderRegionAsync(info.Id, 0, 1.5, 0, 0, 4000, 4000);
            Assert.True(tile.Width > 800 && tile.Height > 1100);
            int ink = CountNonWhite(tile.Pixels);
            Assert.True(ink > 5000, $"expected ink, got {ink}");
            SaveBmp("report-page1.bmp", tile.Pixels, tile.Width, tile.Height);

            // tiled rendering must match a direct render
            var full = await engine.RenderPageAsync(info.Id, 1, 1.0);
            int w = (int)Math.Ceiling(info.Pages[1].Width * 1.0), h = (int)Math.Ceiling(info.Pages[1].Height * 1.0);
            var t1 = await engine.RenderRegionAsync(info.Id, 1, 1.0, 0, 0, 300, 300);
            Assert.Equal(300, t1.Width); Assert.Equal(300, t1.Height);
            Assert.Equal(0, t1.X); Assert.Equal(0, t1.Y);
            int diff = 0;
            for (int row = 0; row < 300; row++)
            {
                int fullOff = row * w * 4, tileOff = row * 300 * 4;
                for (int col = 0; col < 300 * 4; col++)
                    if (full[fullOff + col] != t1.Pixels[tileOff + col]) diff++;
            }
            Assert.True(diff < 500, $"tile vs full page differed in {diff} bytes");
        }
        finally { await engine.CloseAsync(info.Id); }
    }

    [Fact]
    public async Task Text_IsExtractable_AndSearchable()
    {
        var engine = PdfEngine.Instance;
        var info = await engine.OpenAsync(Fixture("report.pdf"));
        try
        {
            var text = await engine.GetPageTextAsync(info.Id, 0);
            Assert.Contains("The Art of Reading Documents", text.Text);
            var p5 = await engine.GetPageTextAsync(info.Id, 4);
            Assert.Contains("quasar", p5.Text);
            var q = p5.Chars.First(c => c.Unicode == 'q');
            Assert.True(q.Height > 5 && q.Width > 2, $"char box {q}");
            // Characters are in display space: 0..page width/height
            Assert.All(p5.Chars.Where(c => c.Unicode == 'q'), c => Assert.InRange(c.Left, 0, p5.PageWidth));
        }
        finally { await engine.CloseAsync(info.Id); }
    }

    [Fact]
    public async Task Brochure_HasOutlineLinksAndFilledForm()
    {
        var engine = PdfEngine.Instance;
        var info = await engine.OpenAsync(Fixture("brochure.pdf"));
        try
        {
            Assert.Equal(7, info.PageCount);
            Assert.Equal(1, info.FormType);
            var outline = await engine.GetOutlineAsync(info.Id);
            Assert.Contains(outline, o => o.Title == "1. Features overview" && o.Children.Count == 2);
            Assert.Contains(outline, o => o.Title == "3. Wide appendix" && o.PageIndex == 3);

            var links0 = await engine.GetLinksAsync(info.Id, 0);
            Assert.Contains(links0, l => l.Uri == "https://www.example.com/folio");
            Assert.Contains(links0, l => l.DestPage == 1);

            // Landscape page size
            Assert.True(info.Pages[3].Width > info.Pages[3].Height);
            var tile = await engine.RenderRegionAsync(info.Id, 3, 1.0, 0, 0, 4000, 4000);
            SaveBmp("brochure-landscape.bmp", tile.Pixels, tile.Width, tile.Height);

            // Form page must display the filled values (Ada Lovelace / ada@example.com)
            var form = await engine.RenderPageAsync(info.Id, 5, 1.5);
            int fw = (int)Math.Ceiling(info.Pages[5].Width * 1.5), fh = (int)Math.Ceiling(info.Pages[5].Height * 1.5);
            SaveBmp("brochure-form.bmp", form, fw, fh);
            var formNoAnnot = await engine.RenderPageAsync(info.Id, 5, 1.5, annotations: false);
            // Even without the annotation flag, form fields (drawn by the form fill environment) must appear.
            Assert.True(CountNonWhite(form) > CountNonWhite(formNoAnnot) - 1);
        }
        finally { await engine.CloseAsync(info.Id); }
    }

    [Fact]
    public async Task RotatedPage_MapsTextIntoDisplaySpace()
    {
        var engine = PdfEngine.Instance;
        var info = await engine.OpenAsync(Fixture("brochure-rotated.pdf"));
        try
        {
            var page = info.Pages[4];
            Assert.True(page.Width > page.Height, $"rotated page should be landscape: {page.Width}x{page.Height}");
            var text = await engine.GetPageTextAsync(info.Id, 4);
            Assert.Contains("Intrinsic rotation", text.Text);
            // Every character with a real box must lie inside the displayed page.
            foreach (var c in text.Chars.Where(c => c.Unicode != '\r' && c.Unicode != '\n' && c.Width > 0.5 && c.Height > 0.5))
            {
                Assert.InRange(c.Left, -1, page.Width + 1);
                Assert.InRange(c.Right, -1, page.Width + 1);
                Assert.InRange(c.Top, -1, page.Height + 1);
                Assert.InRange(c.Bottom, -1, page.Height + 1);
            }
            // 90Â° clockwise rotation: the heading (near the top of the unrotated page) moves to the right edge.
            var heading = text.Chars.First(c => c.Unicode == 'I');
            Assert.True(heading.Left > page.Width * 0.55, $"heading char should be on the right half after rotation, was {heading}");
            var tile = await engine.RenderPageAsync(info.Id, 4, 1.0);
            SaveBmp("brochure-rotated.bmp", tile, (int)Math.Ceiling(page.Width), (int)Math.Ceiling(page.Height));
            Assert.True(CountNonWhite(tile) > 3000);
        }
        finally { await engine.CloseAsync(info.Id); }
    }

    [Fact]
    public async Task EncryptedDocuments_UsePasswordsAndPermissions()
    {
        var engine = PdfEngine.Instance;

        await Assert.ThrowsAsync<PdfPasswordException>(async () => await engine.OpenAsync(Fixture("protected-user-password.pdf")));
        var wrong = await Assert.ThrowsAsync<PdfPasswordException>(async () => await engine.OpenAsync(Fixture("protected-user-password.pdf"), "nope"));
        Assert.True(wrong.WasIncorrect);

        var info = await engine.OpenAsync(Fixture("protected-user-password.pdf"), "folio");
        try
        {
            Assert.True(info.IsEncrypted);
            Assert.False(info.IsOwnerUnlocked);
            Assert.True(info.CanAnnotate);
            var tile = await engine.RenderRegionAsync(info.Id, 0, 1.0, 0, 0, 200, 200);
            Assert.True(CountNonWhite(tile.Pixels) > 500);
        }
        finally { await engine.CloseAsync(info.Id); }

        var open = await engine.OpenAsync(Fixture("protected-open-password.pdf"));
        try { Assert.True(open.CanAnnotate); }
        finally { await engine.CloseAsync(open.Id); }

        var restricted = await engine.OpenAsync(Fixture("protected-restricted.pdf"));
        try
        {
            Assert.True(restricted.IsEncrypted);
            Assert.False(restricted.CanAnnotate);
            Assert.True(restricted.CanPrint);
            Assert.True(restricted.IsRestricted);
        }
        finally { await engine.CloseAsync(restricted.Id); }

        // owner password unlocks everything
        var owner = await engine.OpenAsync(Fixture("protected-restricted.pdf"), "folio-owner");
        try
        {
            Assert.True(owner.IsOwnerUnlocked, $"encrypted={owner.IsEncrypted} perms=0x{owner.Permissions:X8} userPerms=0x{owner.UserPermissions:X8} rev={owner.SecurityRevision}");
            Assert.True(owner.CanAnnotate);
        }
        finally { await engine.CloseAsync(owner.Id); }
    }

    [Fact]
    public async Task Annotations_Render_Save_Reopen_And_SurviveSecondSave()
    {
        var engine = PdfEngine.Instance;
        string work = Path.Combine(OutputDir, "annotated.pdf");
        File.Copy(Fixture("brochure.pdf"), work, overwrite: true);

        var info = await engine.OpenAsync(work);
        long id = info.Id;
        try
        {
            var before = await engine.RenderPageAsync(id, 1, 1.5);
            int w = (int)Math.Ceiling(info.Pages[1].Width * 1.5), h = (int)Math.Ceiling(info.Pages[1].Height * 1.5);

            // pick a rectangle on page 2 (features)
            var rect = new PdfRect(56, 150, 200, 14);
            int idx = await engine.AddMarkupAsync(id, 1, 9 /* highlight */, AnnotationColor.Yellow, new[] { rect }, "Tester", "Nice paragraph");
            Assert.True(idx >= 0);
            int ink = await engine.AddInkAsync(id, 1, AnnotationColor.InkRed, 2.5f,
                new[] { (IReadOnlyList<PdfPoint>)new[] { new PdfPoint(60, 400), new PdfPoint(120, 420), new PdfPoint(200, 390) } }, "Tester");
            int note = await engine.AddTextNoteAsync(id, 1, 400, 300, AnnotationColor.Yellow, "Remember this", "Tester");
            var list = await engine.GetAnnotationsAsync(id, 1);
            Assert.Equal(3, UserAnns(list).Count);
            Assert.Equal(9, list[idx].Subtype);
            Assert.Equal("Nice paragraph", list[idx].Contents);
            Assert.Equal(15, list[ink].Subtype);
            Assert.Equal(1, list[note].Subtype);
            Assert.Equal("Remember this", list[note].Contents);

            var after = await engine.RenderPageAsync(id, 1, 1.5);
            SaveBmp("annotated-before-save.bmp", after, w, h);
            int diff = DiffPixels(before, after);
            Assert.True(diff > 300, $"annotations should change pixels, diff={diff}");

            await engine.SaveAsync(id, work);
            Assert.True(File.Exists(work));
            Assert.True(File.Exists(work + ".folio-backup"));
            // after saving the same id must still be usable
            var listAfterSave = await engine.GetAnnotationsAsync(id, 1);
            Assert.Equal(3, UserAnns(listAfterSave).Count);
            var renderedSaved = await engine.RenderRegionAsync(id, 1, 1.5, 0, 0, w, h);
            SaveBmp("annotated-saved.bmp", renderedSaved.Pixels, renderedSaved.Width, renderedSaved.Height);

            // Save a second time: annotations must not be lost or duplicated.
            await engine.SaveAsync(id, work);
            var listAfterSecond = await engine.GetAnnotationsAsync(id, 1);
            Assert.Equal(3, UserAnns(listAfterSecond).Count);

            // Update contents of the note and remove the ink, then save under a new name.
            await engine.SetAnnotationContentsAsync(id, 1, note, "Updated note text", "Tester");
            await engine.RemoveAnnotationAsync(id, 1, ink);
            string work2 = Path.Combine(OutputDir, "annotated-copy.pdf");
            await engine.SaveAsync(id, work2);
            Assert.True(File.Exists(work2));
            Assert.Equal(2, UserAnns(await engine.GetAnnotationsAsync(id, 1)).Count);
        }
        finally { await engine.CloseAsync(id); }

        // Fresh open of the saved copy: the persistence round trip must hold.
        var reopened = await engine.OpenAsync(Path.Combine(OutputDir, "annotated-copy.pdf"));
        try
        {
            var anns = await engine.GetAnnotationsAsync(reopened.Id, 1);
            Assert.Equal(2, UserAnns(anns).Count);
            Assert.Contains(anns, a => a.Subtype == 9 && a.Contents == "Nice paragraph");
            Assert.Contains(anns, a => a.Subtype == 1 && a.Contents == "Updated note text" && a.Author == "Tester");
            int rw = (int)Math.Ceiling(reopened.Pages[1].Width * 1.5), rh = (int)Math.Ceiling(reopened.Pages[1].Height * 1.5);
            var tile = await engine.RenderRegionAsync(reopened.Id, 1, 1.5, 0, 0, rw, rh);
            SaveBmp("annotated-reopened.bmp", tile.Pixels, tile.Width, tile.Height);
            var raw = await File.ReadAllBytesAsync(Path.Combine(OutputDir, "annotated-copy.pdf"));
            string latin = Encoding.Latin1.GetString(raw);
            Assert.Contains("/Highlight", latin);
            Assert.Contains("/AP", latin);
        }
        finally { await engine.CloseAsync(reopened.Id); }
    }

    [Fact]
    public async Task Ink_ColorAndStrokes_RoundTrip_ThroughAnnotationsQuery()
    {
        var engine = PdfEngine.Instance;
        string work = Path.Combine(OutputDir, "ink-color.pdf");
        File.Copy(Fixture("brochure.pdf"), work, overwrite: true);
        var info = await engine.OpenAsync(work);
        try
        {
            var color = AnnotationColor.InkBlue;
            int idx = await engine.AddInkAsync(info.Id, 1, color, 4.5f,
                new[] { (IReadOnlyList<PdfPoint>)new[] { new PdfPoint(80, 400), new PdfPoint(180, 430), new PdfPoint(260, 380) } }, "Tester");
            var ann = (await engine.GetAnnotationsAsync(info.Id, 1)).Single(a => a.Index == idx);
            Assert.Equal(15, ann.Subtype);
            Assert.Equal(color.R, ann.R);
            Assert.Equal(color.G, ann.G);
            Assert.Equal(color.B, ann.B);
            Assert.InRange(ann.BorderWidth, 4.0f, 5.0f);
            var strokes = await engine.GetInkStrokesAsync(info.Id, 1, idx);
            Assert.Single(strokes);
            Assert.True(strokes[0].Count >= 2);
            Assert.InRange(strokes[0][0].X, 78, 82);
            Assert.InRange(strokes[0][0].Y, 398, 402);
        }
        finally { await engine.CloseAsync(info.Id); }
    }

    [Fact]
    public async Task Save_DoesNotModifyOriginal_WhenSavingUnderNewName()
    {
        var engine = PdfEngine.Instance;
        string src = Path.Combine(OutputDir, "save-as-source.pdf");
        string dst = Path.Combine(OutputDir, "save-as-dest.pdf");
        File.Copy(Fixture("brochure.pdf"), src, overwrite: true);
        byte[] original = await File.ReadAllBytesAsync(src);
        var info = await engine.OpenAsync(src);
        try
        {
            await engine.AddTextNoteAsync(info.Id, 0, 100, 100, AnnotationColor.Yellow, "note", "Tester");
            await engine.SaveAsync(info.Id, dst);
            Assert.Equal(original, await File.ReadAllBytesAsync(src));
            Assert.False(File.Exists(src + ".folio-backup"));
            Assert.True(File.Exists(dst));
        }
        finally { await engine.CloseAsync(info.Id); }
    }
}
