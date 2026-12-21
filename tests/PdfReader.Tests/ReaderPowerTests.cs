using System.Text;
using PdfReader.Core.Pdf;

namespace PdfReader.Tests;

/// <summary>Tests for the 1.1 reader power pack: print imposition, insert/merge, attachments and export.</summary>
public class ReaderPowerTests
{
    private static readonly string Fixtures = PdfEngineTests.Fixtures;
    private static readonly string OutputDir = Path.Combine(Path.GetTempPath(), "folio-test-output");

    public ReaderPowerTests() => Directory.CreateDirectory(OutputDir);

    private static string Work(string name) => Path.Combine(OutputDir, name);

    private static string Fixture(string name) => Path.Combine(Fixtures, name);

    private static string CopyFixture(string fixture, string workName)
    {
        string target = Work(workName);
        File.Copy(Fixture(fixture), target, true);
        return target;
    }

    // ------------------------------------------------------------------ print imposition maths

    [Fact]
    public void PrintImposition_NUpGrid_HasExpectedShapes()
    {
        Assert.Equal((2, 1), PrintImposition.NUpGrid(2));
        Assert.Equal((2, 2), PrintImposition.NUpGrid(4));
        Assert.Equal((3, 2), PrintImposition.NUpGrid(6));
        Assert.Equal((3, 3), PrintImposition.NUpGrid(9));
        Assert.Equal((4, 4), PrintImposition.NUpGrid(16));
    }

    [Fact]
    public void PrintImposition_BookletSides_FoldsEightPagesInOrder()
    {
        var sides = PrintImposition.BookletSides(new[] { 0, 1, 2, 3, 4, 5, 6, 7 });
        Assert.Equal(4, sides.Length);
        Assert.Equal(new[] { 7, 0 }, sides[0]); // sheet 1 front
        Assert.Equal(new[] { 1, 6 }, sides[1]); // sheet 1 back
        Assert.Equal(new[] { 5, 2 }, sides[2]); // sheet 2 front
        Assert.Equal(new[] { 3, 4 }, sides[3]); // sheet 2 back
    }

    [Fact]
    public void PrintImposition_BookletSides_PadsWithBlanksToMultipleOfFour()
    {
        // Five pages pad to eight with three blanks on the back of the folded sheets.
        var sides = PrintImposition.BookletSides(new[] { 10, 11, 12, 13, 14 });
        Assert.Equal(4, sides.Length);
        Assert.Equal(new[] { -1, 10 }, sides[0]);
        Assert.Equal(new[] { 11, -1 }, sides[1]);
        Assert.Equal(new[] { -1, 12 }, sides[2]);
        Assert.Equal(new[] { 13, 14 }, sides[3]);

        // Every page appears exactly once across the booklet.
        var seen = sides.SelectMany(s => s).Where(p => p >= 0).OrderBy(p => p).ToArray();
        Assert.Equal(new[] { 10, 11, 12, 13, 14 }, seen);
        Assert.Empty(PrintImposition.BookletSides(Array.Empty<int>()));
    }

    // ------------------------------------------------------------------ plain-text export

    [Fact]
    public void TextExport_FlattensCharactersAndJoinsPagesWithWindowsLineEndings()
    {
        static PageChar C(int ch) => new(ch, 0, 0, 10, 12, 10);
        var page = new PageText
        {
            PageIndex = 0,
            Chars = new[]
            {
                C('H'), C('i'), C('\n'), C('y'), C('o'), C('u'), C('\r'), C('\n'),
                C(0x2014), C(' '), new PageChar(0x1F600, 0, 0, 10, 12, 10),
            },
            Text = "",
        };

        string text = PdfTextExport.PageToText(page);
        Assert.Equal("Hi\nyou\n\n\u2014 \U0001F600", text);
        Assert.Equal("", PdfTextExport.PageToText(new PageText { Chars = Array.Empty<PageChar>(), Text = "" }));

        string joined = PdfTextExport.JoinPages(new[] { text, "", "Second page" });
        Assert.Equal("Hi\r\nyou\r\n\r\n\u2014 \U0001F600\r\n\r\nSecond page\r\n", joined);
    }

    // ------------------------------------------------------------------ insert / merge

    [Fact]
    public async Task InsertPagesFromFile_CopiesChosenPagesInOrder_AndAppendAddsAllPages()
    {
        var engine = PdfEngine.Instance;
        string target = CopyFixture("report.pdf", "v11-insert-target.pdf");
        string source = Fixture("report.pdf");
        string[] beforeTexts;
        int originalCount;
        long id;
        {
            var info = await engine.OpenAsync(target);
            id = info.Id;
            originalCount = info.PageCount;
            beforeTexts = new string[originalCount];
            for (int i = 0; i < originalCount; i++)
                beforeTexts[i] = PdfTextExport.PageToText(await engine.GetPageTextAsync(id, i));
            Assert.Contains(beforeTexts, t => t.Length > 0);

            // Safety rails: cannot insert a document into itself, and source indices are validated.
            await Assert.ThrowsAsync<PdfException>(() => engine.InsertPagesFromFileAsync(id, 0, target));
            await Assert.ThrowsAsync<PdfException>(() => engine.InsertPagesFromFileAsync(id, 0, source, null, new[] { 999 }));

            // Insert source pages 4 and 2 (1-based) before page 2 of the target (index 1).
            await engine.InsertPagesFromFileAsync(id, 1, source, null, new[] { 3, 1 });
            var pages = await engine.GetPageInfosAsync(id);
            Assert.Equal(originalCount + 2, pages.Count);
            Assert.Equal(beforeTexts[0], PdfTextExport.PageToText(await engine.GetPageTextAsync(id, 0)));
            Assert.Equal(beforeTexts[3], PdfTextExport.PageToText(await engine.GetPageTextAsync(id, 1)));
            Assert.Equal(beforeTexts[1], PdfTextExport.PageToText(await engine.GetPageTextAsync(id, 2)));
            Assert.Equal(beforeTexts[1], PdfTextExport.PageToText(await engine.GetPageTextAsync(id, 3)));
            Assert.Equal(beforeTexts[^1], PdfTextExport.PageToText(await engine.GetPageTextAsync(id, pages.Count - 1)));

            // Appending copies every page to the end.
            int countBeforeAppend = pages.Count;
            await engine.AppendDocumentAsync(id, source);
            pages = await engine.GetPageInfosAsync(id);
            Assert.Equal(countBeforeAppend + originalCount, pages.Count);
            Assert.Equal(beforeTexts[0], PdfTextExport.PageToText(await engine.GetPageTextAsync(id, countBeforeAppend)));
            Assert.Equal(beforeTexts[^1], PdfTextExport.PageToText(await engine.GetPageTextAsync(id, pages.Count - 1)));

            await engine.SaveAsync(id, target);
        }

        var reopened = await engine.OpenAsync(target);
        try
        {
            Assert.Equal(originalCount * 2 + 2, reopened.PageCount);
            Assert.Equal(beforeTexts[3], PdfTextExport.PageToText(await engine.GetPageTextAsync(reopened.Id, 1)));
            Assert.Equal(beforeTexts[1], PdfTextExport.PageToText(await engine.GetPageTextAsync(reopened.Id, 2)));
            Assert.Equal(beforeTexts[0], PdfTextExport.PageToText(await engine.GetPageTextAsync(reopened.Id, originalCount + 2)));
        }
        finally { await engine.CloseAsync(reopened.Id); }
    }

    // ------------------------------------------------------------------ attachments

    [Fact]
    public async Task Attachments_AddListExtractReplaceRemove_AndPersist()
    {
        var engine = PdfEngine.Instance;
        string path = CopyFixture("report.pdf", "v11-attachments.pdf");
        string dataDir = Path.Combine(OutputDir, "v11-attach-data");
        Directory.CreateDirectory(dataDir);
        string notesPath = Path.Combine(dataDir, "notes.txt");
        byte[] notes = Encoding.UTF8.GetBytes("Folio attachment round-trip.\nSecond line.");
        await File.WriteAllBytesAsync(notesPath, notes);
        string extraPath = Path.Combine(dataDir, "extra.bin");
        byte[] extra = Enumerable.Range(0, 300).Select(i => (byte)(i * 7 % 251)).ToArray();
        await File.WriteAllBytesAsync(extraPath, extra);
        string replacementPath = Path.Combine(dataDir, "notes-v2.txt");
        byte[] replacement = Encoding.UTF8.GetBytes("Replacement contents for the same attachment name.");
        await File.WriteAllBytesAsync(replacementPath, replacement);

        long docId;
        {
            var info = await engine.OpenAsync(path);
            docId = info.Id;
            try
            {
                Assert.Empty(await engine.GetAttachmentsAsync(docId));

                await engine.AddAttachmentAsync(docId, "notes.txt", notesPath, "Meeting notes");
                var list = await engine.GetAttachmentsAsync(docId);
                var item = Assert.Single(list);
                Assert.Equal("notes.txt", item.Name);
                Assert.Equal(notes.Length, item.Size);
                Assert.True(string.IsNullOrEmpty(item.Description) || item.Description == "Meeting notes");

                string out1 = Path.Combine(dataDir, "extracted-notes.txt");
                await engine.ExtractAttachmentAsync(docId, 0, out1);
                Assert.Equal(notes, await File.ReadAllBytesAsync(out1));

                // A second file grows the list; adding a file with an existing name replaces it in place.
                await engine.AddAttachmentAsync(docId, "extra.bin", extraPath);
                list = await engine.GetAttachmentsAsync(docId);
                Assert.Equal(2, list.Count);
                Assert.Equal(new[] { "extra.bin", "notes.txt" }, list.Select(a => a.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
                Assert.Equal(extra.Length, list.First(a => a.Name == "extra.bin").Size);
                Assert.Equal(notes.Length, list.First(a => a.Name == "notes.txt").Size);

                await engine.AddAttachmentAsync(docId, "notes.txt", replacementPath, "Updated notes");
                list = await engine.GetAttachmentsAsync(docId);
                Assert.Equal(2, list.Count);
                var notesItem = list.First(a => a.Name == "notes.txt");
                Assert.Equal(replacement.Length, notesItem.Size);
                string out2 = Path.Combine(dataDir, "extracted-notes-v2.txt");
                await engine.ExtractAttachmentAsync(docId, notesItem.Index, out2);
                Assert.Equal(replacement, await File.ReadAllBytesAsync(out2));

                // Removing extra.bin keeps notes.txt intact.
                await engine.RemoveAttachmentAsync(docId, list.First(a => a.Name == "extra.bin").Index);
                list = await engine.GetAttachmentsAsync(docId);
                var only = Assert.Single(list);
                Assert.Equal("notes.txt", only.Name);
                Assert.Equal(replacement.Length, only.Size);
                string out3 = Path.Combine(dataDir, "extracted-notes-after-remove.txt");
                await engine.ExtractAttachmentAsync(docId, only.Index, out3);
                Assert.Equal(replacement, await File.ReadAllBytesAsync(out3));

                await Assert.ThrowsAsync<PdfException>(() => engine.ExtractAttachmentAsync(docId, 5, Path.Combine(dataDir, "nope.bin")));
                await Assert.ThrowsAsync<PdfException>(() => engine.RemoveAttachmentAsync(docId, 5));

                await engine.SaveAsync(docId, path);
            }
            finally { await engine.CloseAsync(docId); }
        }

        var reopened = await engine.OpenAsync(path);
        try
        {
            var list = await engine.GetAttachmentsAsync(reopened.Id);
            var only = Assert.Single(list);
            Assert.Equal("notes.txt", only.Name);
            Assert.Equal(replacement.Length, only.Size);
            string out4 = Path.Combine(dataDir, "extracted-notes-reopened.txt");
            await engine.ExtractAttachmentAsync(reopened.Id, only.Index, out4);
            Assert.Equal(replacement, await File.ReadAllBytesAsync(out4));
        }
        finally { await engine.CloseAsync(reopened.Id); }
    }

    // ------------------------------------------------------------------ export image rendering

    [Fact]
    public async Task RenderPage_AtExportScales_MatchesExpectedPixelSize()
    {
        var engine = PdfEngine.Instance;
        var info = await engine.OpenAsync(Fixture("brochure.pdf"));
        try
        {
            var page = info.Pages[0];
            int previousLength = 0;
            foreach (int dpi in new[] { 72, 150, 300 })
            {
                double scale = dpi / 72.0;
                int pw = Math.Max(1, (int)Math.Ceiling(page.Width * scale));
                int ph = Math.Max(1, (int)Math.Ceiling(page.Height * scale));
                byte[] pixels = await engine.RenderPageAsync(info.Id, 0, scale, annotations: true, forPrint: false);
                Assert.Equal((long)pw * ph * 4, pixels.LongLength);
                Assert.True(pixels.Length > previousLength);
                previousLength = pixels.Length;
            }
        }
        finally { await engine.CloseAsync(info.Id); }
    }
}
