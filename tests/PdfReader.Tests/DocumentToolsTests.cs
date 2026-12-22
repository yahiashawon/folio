using PdfReader.Core.Pdf;
using PdfReader.Core;

namespace PdfReader.Tests;

public class DocumentToolsTests
{
    [Fact]
    public async Task OrganizePlan_ReordersDuplicatesBlanksAndRotates()
    {
        // Start with a one-page document, add two differently sized blank pages, then apply a full page plan.
        string src = ProTestKit.CreateMinimalPdf("org-base.pdf", text: "Hello organizer");
        string planned = ProTestKit.Work("org-planned.pdf");
        var plans = new List<PagePlanEntry>();
        using (var file = PdfFile.Load(src))
        {
            PageOrganizer.InsertBlankPages(file, 0, 1, 300, 400);
            PageOrganizer.InsertBlankPages(file, 2, 1, 500, 600);
            file.CollectGarbage();
            PdfWriter.WriteFull(file, ProTestKit.Work("org-three.pdf"));
        }
        using (var file = PdfFile.Load(ProTestKit.Work("org-three.pdf")))
        {
            plans.Add(new PagePlanEntry(2));                          // 500 x 600
            plans.Add(new PagePlanEntry(0, RotateDelta: 90));         // original text page, rotated
            plans.Add(new PagePlanEntry(-1, Blank: true, Width: 200, Height: 100));
            plans.Add(new PagePlanEntry(0, RotateDelta: 180));        // duplicate of the text page, different rotation
            plans.Add(new PagePlanEntry(1));                          // 300 x 400
            PageOrganizer.ApplyPlan(file, plans);
            file.CollectGarbage();
            PdfWriter.WriteFull(file, planned);
        }

        using (var check = PdfFile.Load(planned))
        {
            var pages = check.GetPages();
            Assert.Equal(5, pages.Count);
            Assert.Equal((500.0, 600.0), check.GetPageSize(pages[0]));
            Assert.Equal((612.0, 792.0), check.GetPageSize(pages[1]));
            Assert.Equal((200.0, 100.0), check.GetPageSize(pages[2]));
            Assert.Equal((612.0, 792.0), check.GetPageSize(pages[3]));
            Assert.Equal((300.0, 400.0), check.GetPageSize(pages[4]));
            Assert.Equal(90, PageOrganizer.RotationOf(check, pages[1]));
            Assert.Equal(180, PageOrganizer.RotationOf(check, pages[3]));
            Assert.Equal(0, PageOrganizer.RotationOf(check, pages[0]));
        }

        var engine = PdfEngine.Instance;
        var info = await engine.OpenAsync(planned);
        try
        {
            Assert.Equal(5, info.PageCount);
            Assert.Contains("Hello organizer", (await engine.GetPageTextAsync(info.Id, 1)).Text);
            Assert.Contains("Hello organizer", (await engine.GetPageTextAsync(info.Id, 3)).Text);
            Assert.Equal("", (await engine.GetPageTextAsync(info.Id, 2)).Text.Trim());
        }
        finally { await engine.CloseAsync(info.Id); }
    }

    [Fact]
    public async Task ExtractInsertAndSplit_PreserveContentAndMetadata()
    {
        string a = ProTestKit.CreateMinimalPdf("ins-a.pdf", text: "Document A");
        string b = ProTestKit.CreateMinimalPdf("ins-b.pdf", text: "Document B");
        string merged = ProTestKit.Work("ins-merged.pdf");
        using (var target = PdfFile.Load(a))
        {
            DocumentPropertiesTool.Apply(target, new PdfDocumentProperties("Combined report", "Author", "Subject", "k1,k2", "Creator", "Producer", "D:20260101000000Z", "D:20260102000000Z", "en-US"));
            using var source = PdfFile.Load(b);
            int at = PageOrganizer.InsertPages(target, source, new[] { 0 }, 0);
            Assert.Equal(1, at);
            target.CollectGarbage();
            PdfWriter.WriteFull(target, merged);
        }
        using (var check = PdfFile.Load(merged))
        {
            Assert.Equal(2, check.GetPages().Count);
            var props = DocumentPropertiesTool.Read(check);
            Assert.Equal("Combined report", props.Title);
            Assert.Equal("en-US", props.Language);
            using var extracted = PageOrganizer.ExtractPages(check, new[] { 1, 0 });
            string extractedPath = ProTestKit.Work("ins-extracted.pdf");
            extracted.CollectGarbage();
            PdfWriter.WriteFull(extracted, extractedPath);
            using var again = PdfFile.Load(extractedPath);
            Assert.Equal(2, again.GetPages().Count);
            Assert.Equal("Combined report", DocumentPropertiesTool.Read(again).Title);
        }

        var engine = PdfEngine.Instance;
        var info = await engine.OpenAsync(merged);
        try
        {
            Assert.Contains("Document A", (await engine.GetPageTextAsync(info.Id, 0)).Text);
            Assert.Contains("Document B", (await engine.GetPageTextAsync(info.Id, 1)).Text);
        }
        finally { await engine.CloseAsync(info.Id); }
    }

    [Fact]
    public async Task HeaderFooterWatermarkAndBates_AreSearchableInOutput()
    {
        string src = ProTestKit.CreateMinimalPdf("overlay-src.pdf", text: "Body text");
        string output = ProTestKit.Work("overlay-out.pdf");
        using (var file = PdfFile.Load(src))
        {
            DocumentPropertiesTool.Apply(file, DocumentPropertiesTool.Read(file) with { Title = "Quarterly report" });
            int headers = PageOverlay.AddHeaderFooter(file, new HeaderFooterOptions
            {
                LeftHeader = "Confidential",
                CenterHeader = "{title}",
                RightHeader = "Page {page} of {pages}",
                CenterFooter = "Footer {date}",
                FontSize = 8,
                Timestamp = new DateTimeOffset(2026, 12, 23, 10, 30, 0, TimeSpan.Zero),
                Bold = true,
                Opacity = 0.8,
            });
            Assert.Equal(1, headers);
            int watermarks = PageOverlay.AddWatermark(file, new WatermarkOptions { Text = "DRAFT", FontSize = 60, Opacity = 0.2, Angle = 45 });
            Assert.Equal(1, watermarks);
            int bates = PageOverlay.AddBates(file, new BatesOptions { Prefix = "ABC-", StartNumber = 7, Digits = 5, Position = "BottomRight", Suffix = "-X" });
            Assert.Equal(1, bates);
            file.CollectGarbage();
            PdfWriter.WriteFull(file, output);
        }

        var engine = PdfEngine.Instance;
        var info = await engine.OpenAsync(output);
        try
        {
            string text = (await engine.GetPageTextAsync(info.Id, 0)).Text;
            Assert.Contains("Confidential", text);
            Assert.Contains("Quarterly report", text);
            Assert.Contains("Page 1 of 1", text);
            Assert.Contains("Footer 2026-12-23", text);
            Assert.Contains("DRAFT", text);
            Assert.Contains("ABC-00007-X", text);
            Assert.Contains("Body text", text);
        }
        finally { await engine.CloseAsync(info.Id); }
    }

    [Fact]
    public async Task Overlays_OnRotatedPage_UseDisplayCoordinates()
    {
        string basePath = ProTestKit.Work("rot-base.pdf");
        string output = ProTestKit.Work("rot-overlay.pdf");
        using (var file = PdfFile.Load(ProTestKit.CreateMinimalPdf("rot-src.pdf", text: "Rotated body")))
        {
            PageOrganizer.RotatePage(file, 0, 90);
            PdfWriter.WriteFull(file, basePath);
        }
        using (var file = PdfFile.Load(basePath))
        {
            Assert.Equal(1, PageOverlay.AddHeaderFooter(file, new HeaderFooterOptions
            {
                LeftHeader = "Confidential",
                RightHeader = "Page {page} of {pages}",
                FontSize = 9,
                Margin = 28,
            }));
            Assert.Equal(1, PageOverlay.AddBates(file, new BatesOptions
            {
                Prefix = "B-", StartNumber = 3, Digits = 4, Position = "BottomRight", FontSize = 9, Margin = 28,
            }));
            file.CollectGarbage();
            PdfWriter.WriteFull(file, output);
        }

        var engine = PdfEngine.Instance;
        var info = await engine.OpenAsync(output);
        try
        {
            var page = info.Pages[0];
            Assert.True(page.Width > page.Height, $"page should display landscape after 90 degree rotation: {page.Width} x {page.Height}");
            Assert.Equal(792, page.Width, 1);
            Assert.Equal(612, page.Height, 1);
            var text = await engine.GetPageTextAsync(info.Id, 0);
            Assert.Contains("Confidential", text.Text);
            Assert.Contains("Page 1 of 1", text.Text);
            Assert.Contains("B-0003", text.Text);
            Assert.Contains("Rotated body", text.Text);
            var chars = text.Chars.Where(c => c.Width > 0.5 && c.Height > 0.5 && c.Unicode != '\r' && c.Unicode != '\n').ToList();
            Assert.NotEmpty(chars);
            foreach (var c in chars)
            {
                Assert.InRange(c.Left, -1, page.Width + 1);
                Assert.InRange(c.Right, -1, page.Width + 1);
                Assert.InRange(c.Top, -1, page.Height + 1);
                Assert.InRange(c.Bottom, -1, page.Height + 1);
            }
            // Header left is placed at the display left margin; right-aligned items end 28 pt from the display right edge.
            Assert.InRange(chars.Min(c => c.Left), 24, 32);
            Assert.InRange(chars.Max(c => c.Right), page.Width - 32, page.Width - 24);
            Assert.InRange(chars.Min(c => c.Top), 16, 42);
            Assert.InRange(chars.Max(c => c.Bottom), page.Height - 42, page.Height - 16);
        }
        finally { await engine.CloseAsync(info.Id); }
    }

    [Fact]
    public async Task Bookmarks_RoundTripThroughRealOutline()
    {
        string src = ProTestKit.CreateMinimalPdf("bm-src.pdf", text: "Bookmark page");
        string pdfPath = ProTestKit.Work("bm-out.pdf");
        var entries = new List<BookmarkEntry>
        {
            new("Chapter 1", 0, 0, Bold: true, Open: true),
            new("Section 1.1", 0, 1, Italic: true),
            new("Section 1.2", 0, 1),
            new("Chapter 2", 0, 0, Open: false),
            new("Section 2.1", 0, 1),
        };
        using (var file = PdfFile.Load(src))
        {
            BookmarkTools.Apply(file, entries);
            file.CollectGarbage();
            PdfWriter.WriteFull(file, pdfPath);
        }
        using (var check = PdfFile.Load(pdfPath))
        {
            var read = BookmarkTools.List(check);
            Assert.Equal(entries.Count, read.Count);
            for (int i = 0; i < entries.Count; i++)
            {
                Assert.Equal(entries[i].Title, read[i].Title);
                Assert.Equal(entries[i].Level, read[i].Level);
                Assert.Equal(entries[i].Bold, read[i].Bold);
                Assert.Equal(entries[i].Italic, read[i].Italic);
                Assert.Equal(0, read[i].PageIndex);
            }
            Assert.True(read[0].Open);
            Assert.False(read[3].Open);
        }

        var engine = PdfEngine.Instance;
        var info = await engine.OpenAsync(pdfPath);
        try
        {
            var outline = await engine.GetOutlineAsync(info.Id);
            Assert.Equal(2, outline.Count);
            Assert.Equal("Chapter 1", outline[0].Title);
            Assert.Equal(2, outline[0].Children.Count);
            Assert.Equal("Section 1.1", outline[0].Children[0].Title);
            Assert.True(outline[0].IsBold);
            Assert.True(outline[0].Children[0].IsItalic);
        }
        finally { await engine.CloseAsync(info.Id); }

        // Replacing bookmarks with an empty list removes the outline.
        string cleared = ProTestKit.Work("bm-cleared.pdf");
        BookmarkTools.Save(pdfPath, cleared, Array.Empty<BookmarkEntry>());
        using (var check = PdfFile.Load(cleared))
            Assert.Empty(BookmarkTools.List(check));
    }

    [Fact]
    public async Task EngineSave_AllowsPageCountChangesOnlyWhenRequested()
    {
        string src = ProTestKit.CreateMinimalPdf("eng-src.pdf", text: "Engine organizer");
        string rejected = ProTestKit.Work("eng-reject.pdf");
        string accepted = ProTestKit.Work("eng-out.pdf");
        var engine = PdfEngine.Instance;
        var info = await engine.OpenAsync(src);
        try
        {
            await Assert.ThrowsAsync<PdfException>(() => engine.SaveAsync(info.Id, rejected, input =>
            {
                string output = rejected + ".tmp.pdf";
                using var file = PdfFile.Load(input);
                PageOrganizer.InsertBlankPages(file, 0, 1);
                file.CollectGarbage();
                PdfWriter.WriteFull(file, output);
                return output;
            }));
            Assert.False(File.Exists(rejected));

            await engine.SaveAsync(info.Id, accepted, input =>
            {
                using var file = PdfFile.Load(input);
                PageOrganizer.ApplyPlan(file, new[]
                {
                    new PagePlanEntry(-1, Blank: true),
                    new PagePlanEntry(0),
                    new PagePlanEntry(0, RotateDelta: 90),
                });
                file.CollectGarbage();
                PdfWriter.WriteFull(file, accepted);
                return accepted;
            }, allowPageCountChange: true);
        }
        finally { await engine.CloseAsync(info.Id); }

        var check = await engine.OpenAsync(accepted);
        try
        {
            Assert.Equal(3, check.PageCount);
            Assert.Equal("", (await engine.GetPageTextAsync(check.Id, 0)).Text.Trim());
            Assert.Contains("Engine organizer", (await engine.GetPageTextAsync(check.Id, 1)).Text);
            Assert.Contains("Engine organizer", (await engine.GetPageTextAsync(check.Id, 2)).Text);
        }
        finally { await engine.CloseAsync(check.Id); }
    }

    [Fact]
    public void Metadata_RoundTripsUnicodeAndClearsFields()
    {
        string src = ProTestKit.CreateMinimalPdf("meta-src.pdf");
        string output = ProTestKit.Work("meta-out.pdf");
        var props = new PdfDocumentProperties("Résumé — 2026 年度", "Md Yahia Shawon", "Subject line", "one, two", "Folio", "Folio PdfKit", "D:20261223090000+06'00'", "D:20261223100000+06'00'", "en-US");
        DocumentPropertiesTool.Save(src, output, props);
        using (var check = PdfFile.Load(output))
        {
            var read = DocumentPropertiesTool.Read(check);
            Assert.Equal(props.Title, read.Title);
            Assert.Equal(props.Author, read.Author);
            Assert.Equal("en-US", read.Language);
        }

        string cleared = ProTestKit.Work("meta-cleared.pdf");
        DocumentPropertiesTool.Save(output, cleared, PdfDocumentProperties.Empty);
        using (var check = PdfFile.Load(cleared))
        {
            var read = DocumentPropertiesTool.Read(check);
            Assert.Equal("", read.Title);
            Assert.Equal("", read.Language);
        }
        Assert.Equal("D:20261223153000+06'00'", DocumentPropertiesTool.FormatPdfDate(new DateTimeOffset(2026, 12, 23, 15, 30, 0, TimeSpan.FromHours(6))));
    }
}
