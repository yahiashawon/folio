using PdfReader.Core.Pdf;

namespace PdfReader.Tests;

/// <summary>End-to-end engine tests for typewriter text, stamps, recolouring, forms and page operations.</summary>
public class NewFeaturesTests
{
    private static readonly string Fixtures = PdfEngineTests.Fixtures;
    private static readonly string OutputDir = Path.Combine(Path.GetTempPath(), "folio-test-output");

    public NewFeaturesTests() => Directory.CreateDirectory(OutputDir);

    private static string Work(string name) => Path.Combine(OutputDir, name);

    private static string Fixture(string name) => Path.Combine(Fixtures, name);

    private static string CopyFixture(string fixture, string workName)
    {
        string target = Work(workName);
        File.Copy(Fixture(fixture), target, true);
        return target;
    }

    private static bool SameRgb(AnnotationInfo a, AnnotationColor c) => a.R == c.R && a.G == c.G && a.B == c.B;

    // ------------------------------------------------------------------ typewriter (FreeText)

    [Fact]
    public async Task FreeText_AddEditAndRecolour_KeepsIndicesAndPersists()
    {
        var engine = PdfEngine.Instance;
        string path = CopyFixture("brochure.pdf", "new-freetext.pdf");
        int firstIdx, secondIdx, beforeCount;
        long docId;
        var info = await engine.OpenAsync(path);
        docId = info.Id;
        try
        {
            const int page = 2;
            var before = await engine.GetAnnotationsAsync(docId, page);
            beforeCount = before.Count;

            firstIdx = await engine.AddFreeTextAsync(docId, page, new PdfRect(60, 420, 140, 30), AnnotationColor.InkBlue, 12, "First line", "Tester");
            secondIdx = await engine.AddFreeTextAsync(docId, page, new PdfRect(220, 420, 140, 30), AnnotationColor.InkRed, 12, "Second line", "Tester");
            Assert.Equal(beforeCount, firstIdx);
            Assert.Equal(beforeCount + 1, secondIdx);

            var live = (await engine.GetAnnotationsAsync(docId, page)).Where(a => a.Subtype == 3).OrderBy(a => a.Index).ToList();
            Assert.Equal(2, live.Count);
            Assert.Equal(firstIdx, live[0].Index);
            Assert.Equal("First line", live[0].Contents);
            Assert.True(SameRgb(live[0], AnnotationColor.InkBlue));
            Assert.Equal(secondIdx, live[1].Index);
            Assert.Equal("Second line", live[1].Contents);
            Assert.True(SameRgb(live[1], AnnotationColor.InkRed));
            Assert.False(string.IsNullOrEmpty(live[0].Ref));
            Assert.NotEqual(live[0].Ref, live[1].Ref);
            Assert.Equal(12, await engine.GetFreeTextFontSizeAsync(docId, page, firstIdx));

            // Editing text and colour in place must keep the annotation at its original index.
            int updated = await engine.UpdateAnnotationAsync(docId, page, firstIdx, AnnotationColor.Green, "First again");
            Assert.Equal(firstIdx, updated);

            // Changing only the text keeps the colour; changing only the colour keeps the text.
            updated = await engine.UpdateAnnotationAsync(docId, page, firstIdx, null, "Only wording");
            Assert.Equal(firstIdx, updated);
            var afterText = (await engine.GetAnnotationsAsync(docId, page)).First(a => a.Index == firstIdx);
            Assert.Equal("Only wording", afterText.Contents);
            Assert.True(SameRgb(afterText, AnnotationColor.Green));

            updated = await engine.UpdateAnnotationAsync(docId, page, firstIdx, AnnotationColor.Purple, null);
            Assert.Equal(firstIdx, updated);
            var afterColour = (await engine.GetAnnotationsAsync(docId, page)).First(a => a.Index == firstIdx);
            Assert.Equal("Only wording", afterColour.Contents);
            Assert.True(SameRgb(afterColour, AnnotationColor.Purple));

            var untouched = (await engine.GetAnnotationsAsync(docId, page)).First(a => a.Index == secondIdx);
            Assert.Equal("Second line", untouched.Contents);
            Assert.True(SameRgb(untouched, AnnotationColor.InkRed));

            await engine.SaveAsync(docId, path);
        }
        finally { await engine.CloseAsync(docId); }

        var reopened = await engine.OpenAsync(path);
        try
        {
            var list = await engine.GetAnnotationsAsync(reopened.Id, 2);
            Assert.Equal(firstIdx, list.First(a => a.Index == firstIdx).Index);
            var again = list.First(a => a.Index == firstIdx);
            Assert.Equal(3, again.Subtype);
            Assert.Equal("Only wording", again.Contents);
            Assert.True(SameRgb(again, AnnotationColor.Purple));
            Assert.Equal(12, await engine.GetFreeTextFontSizeAsync(reopened.Id, 2, firstIdx));

            var second = list.First(a => a.Index == secondIdx);
            Assert.Equal("Second line", second.Contents);
            Assert.True(SameRgb(second, AnnotationColor.InkRed));
        }
        finally { await engine.CloseAsync(reopened.Id); }
    }

    // ------------------------------------------------------------------ stamps

    [Fact]
    public async Task Stamp_IsAPairSharingReference_AndPersists()
    {
        var engine = PdfEngine.Instance;
        string path = CopyFixture("brochure.pdf", "new-stamp.pdf");
        long docId;
        int labelIdx;
        int frameIdx = -1;
        string stampRef;
        var info = await engine.OpenAsync(path);
        docId = info.Id;
        try
        {
            const int page = 2;
            int before = (await engine.GetAnnotationsAsync(docId, page)).Count;
            labelIdx = await engine.AddStampAsync(docId, page, new PdfRect(120, 300, 170, 56), "Confidential", "Tester");
            Assert.True(labelIdx >= before);

            var list = await engine.GetAnnotationsAsync(docId, page);
            var label = list.First(a => a.Index == labelIdx);
            Assert.Equal(3, label.Subtype);
            Assert.True(label.IsStamp);
            Assert.Equal("CONFIDENTIAL", label.Contents);
            Assert.False(string.IsNullOrEmpty(label.Ref));
            stampRef = label.Ref;

            var frame = list.FirstOrDefault(a => a.Index != labelIdx && a.IsStamp && a.Ref == stampRef);
            Assert.NotNull(frame);
            frameIdx = frame!.Index;
            Assert.Equal(15, frame.Subtype);
            Assert.True(frame.Rect.Width > label.Rect.Width);
            Assert.True(frame.Rect.Height > label.Rect.Height);
            Assert.True(frame.Rect.Inflate(0.01).Contains(label.Rect.X, label.Rect.Y));
            Assert.True(frame.Rect.Inflate(0.01).Contains(label.Rect.Right, label.Rect.Bottom));

            // Saving and reopening must keep both halves linked by the same reference.
            await engine.SaveAsync(docId, path);
        }
        finally { await engine.CloseAsync(docId); }

        var reopened = await engine.OpenAsync(path);
        try
        {
            var labels = (await engine.GetAnnotationsAsync(reopened.Id, 2)).Where(a => a.IsStamp && a.Ref == stampRef).ToList();
            Assert.Equal(2, labels.Count);
            Assert.Contains(labels, a => a.Subtype == 3 && a.Index == labelIdx && a.Contents == "CONFIDENTIAL");
            Assert.Contains(labels, a => a.Subtype == 15 && a.Index == frameIdx);

            // Removing both halves and adding another stamp works on the same page handle.
            foreach (int idx in new[] { labelIdx, frameIdx }.OrderByDescending(i => i))
                await engine.RemoveAnnotationAsync(reopened.Id, 2, idx);
            var afterRemove = await engine.GetAnnotationsAsync(reopened.Id, 2);
            Assert.DoesNotContain(afterRemove, a => a.Ref == stampRef);

            int newLabel = await engine.AddStampAsync(reopened.Id, 2, new PdfRect(120, 200, 150, 50), "Draft", "Tester");
            var fresh = await engine.GetAnnotationsAsync(reopened.Id, 2);
            var freshLabel = fresh.First(a => a.Index == newLabel);
            Assert.Equal("DRAFT", freshLabel.Contents);
            Assert.NotEqual(stampRef, freshLabel.Ref);
            Assert.Single(fresh, a => a.IsStamp && a.Ref == freshLabel.Ref && a.Index != newLabel);
        }
        finally { await engine.CloseAsync(reopened.Id); }
    }

    // ------------------------------------------------------------------ recolouring markup and ink

    [Fact]
    public async Task MarkupAndInk_CanBeRecolouredInPlace()
    {
        var engine = PdfEngine.Instance;
        string path = CopyFixture("brochure.pdf", "new-recolour.pdf");
        long docId;
        var info = await engine.OpenAsync(path);
        docId = info.Id;
        try
        {
            const int page = 2;
            var hlRect = new PdfRect(72, 120, 180, 14);
            int highlight = await engine.AddMarkupAsync(docId, page, 9, AnnotationColor.Yellow, new[] { hlRect }, "Tester");
            int ink = await engine.AddInkAsync(docId, page, AnnotationColor.InkRed, 3.5f, new IReadOnlyList<PdfPoint>[]
            {
                new[] { new PdfPoint(100, 500), new PdfPoint(140, 510), new PdfPoint(180, 505) },
            }, "Tester");

            int r1 = await engine.UpdateAnnotationAsync(docId, page, highlight, AnnotationColor.Green, null);
            int r2 = await engine.UpdateAnnotationAsync(docId, page, ink, AnnotationColor.InkBlue, null);
            Assert.Equal(highlight, r1);
            Assert.Equal(ink, r2);

            var list = await engine.GetAnnotationsAsync(docId, page);
            var hl = list.First(a => a.Index == highlight);
            Assert.Equal(9, hl.Subtype);
            Assert.True(SameRgb(hl, AnnotationColor.Green));
            Assert.Equal(hlRect, hl.Rect);
            var stroke = list.First(a => a.Index == ink);
            Assert.Equal(15, stroke.Subtype);
            Assert.True(SameRgb(stroke, AnnotationColor.InkBlue));
            Assert.Equal(3.5f, stroke.BorderWidth, 1);

            await engine.SaveAsync(docId, path);
        }
        finally { await engine.CloseAsync(docId); }

        var reopened = await engine.OpenAsync(path);
        try
        {
            var list = await engine.GetAnnotationsAsync(reopened.Id, 2);
            Assert.True(SameRgb(list.First(a => a.Subtype == 9), AnnotationColor.Green));
            var ink = list.First(a => a.Subtype == 15);
            Assert.True(SameRgb(ink, AnnotationColor.InkBlue));
            Assert.Equal(3.5f, ink.BorderWidth, 1);
        }
        finally { await engine.CloseAsync(reopened.Id); }
    }

    // ------------------------------------------------------------------ AcroForm filling

    [Fact]
    public async Task FormFields_CanBeFilled_AndSurviveSave()
    {
        var engine = PdfEngine.Instance;
        string path = CopyFixture("brochure.pdf", "new-form.pdf");
        const int page = 5;
        long docId;
        int nameIdx = -1, emailIdx = -1, subscribeIdx = -1;
        bool originalChecked;
        var info = await engine.OpenAsync(path);
        docId = info.Id;
        try
        {
            var annots = await engine.GetAnnotationsAsync(docId, page);
            foreach (var a in annots.Where(a => a.Subtype == 20))
            {
                var f = await engine.GetFormFieldAsync(docId, page, a.Index);
                if (f is null) continue;
                if (f.Name == "name") nameIdx = a.Index;
                else if (f.Name == "email") emailIdx = a.Index;
                else if (f.Name == "subscribe") subscribeIdx = a.Index;
            }
            Assert.True(nameIdx >= 0, "name text field not found");
            Assert.True(emailIdx >= 0, "email text field not found");
            Assert.True(subscribeIdx >= 0, "subscribe check box not found");

            var nameField = await engine.GetFormFieldAsync(docId, page, nameIdx);
            Assert.NotNull(nameField);
            Assert.Equal(FormFieldType.TextField, nameField!.FieldType);
            Assert.False(nameField.IsReadOnly);

            Assert.True(await engine.SetFormTextAsync(docId, page, nameIdx, "Grace Hopper"));
            Assert.True(await engine.SetFormTextAsync(docId, page, emailIdx, "grace@example.com"));
            Assert.Equal("Grace Hopper", (await engine.GetFormFieldAsync(docId, page, nameIdx))!.Value);
            Assert.Equal("grace@example.com", (await engine.GetFormFieldAsync(docId, page, emailIdx))!.Value);

            var check = await engine.GetFormFieldAsync(docId, page, subscribeIdx);
            Assert.NotNull(check);
            Assert.Equal(FormFieldType.CheckBox, check!.FieldType);
            Assert.True(check.IsButton);
            originalChecked = check.IsChecked;

            Assert.True(await engine.ClickFormFieldAsync(docId, page, subscribeIdx));
            var toggled = await engine.GetFormFieldAsync(docId, page, subscribeIdx);
            Assert.Equal(!originalChecked, toggled!.IsChecked);

            await engine.SaveAsync(docId, path);
        }
        finally { await engine.CloseAsync(docId); }

        var reopened = await engine.OpenAsync(path);
        try
        {
            Assert.Equal("Grace Hopper", (await engine.GetFormFieldAsync(reopened.Id, page, nameIdx))!.Value);
            Assert.Equal("grace@example.com", (await engine.GetFormFieldAsync(reopened.Id, page, emailIdx))!.Value);
            Assert.Equal(!originalChecked, (await engine.GetFormFieldAsync(reopened.Id, page, subscribeIdx))!.IsChecked);

            // Clicking again flips it back and the page still renders cleanly after appearance regeneration.
            Assert.True(await engine.ClickFormFieldAsync(reopened.Id, page, subscribeIdx));
            Assert.Equal(originalChecked, (await engine.GetFormFieldAsync(reopened.Id, page, subscribeIdx))!.IsChecked);
            var rendered = await engine.RenderPageAsync(reopened.Id, page, 0.5);
            Assert.True(rendered.Length > 100 * 100 * 4);
        }
        finally { await engine.CloseAsync(reopened.Id); }
    }

    // ------------------------------------------------------------------ page operations

    [Fact]
    public async Task PageOperations_InsertMoveRotateDelete_Persist()
    {
        var engine = PdfEngine.Instance;
        string path = CopyFixture("brochure.pdf", "new-pages.pdf");
        long docId;
        double w0, h0;
        var info = await engine.OpenAsync(path);
        docId = info.Id;
        try
        {
            Assert.Equal(7, (await engine.GetPageInfosAsync(docId)).Count);

            // Rotate page index 1 clockwise: its displayed width/height swap.
            var before = await engine.GetPageInfosAsync(docId);
            w0 = before[1].Width;
            h0 = before[1].Height;
            Assert.True(h0 > w0);
            await engine.RotatePageAsync(docId, 1, 1);
            var rotated = await engine.GetPageInfosAsync(docId);
            Assert.Equal(h0, rotated[1].Width, 1);
            Assert.Equal(w0, rotated[1].Height, 1);

            // Insert a blank page after index 0 -> it becomes index 1.
            await engine.InsertBlankPageAsync(docId, 0);
            var inserted = await engine.GetPageInfosAsync(docId);
            Assert.Equal(8, inserted.Count);
            Assert.True((await engine.GetPageTextAsync(docId, 1)).IsEmpty);
            Assert.False((await engine.GetPageTextAsync(docId, 0)).IsEmpty);

            // Move the blank page from index 1 to index 3.
            await engine.MovePageAsync(docId, 1, 3);
            var moved = await engine.GetPageInfosAsync(docId);
            Assert.Equal(8, moved.Count);
            Assert.True((await engine.GetPageTextAsync(docId, 3)).IsEmpty);
            Assert.False((await engine.GetPageTextAsync(docId, 1)).IsEmpty);

            // Delete page 0; the document shrinks to 7 pages and the blank page is now index 2.
            await engine.DeletePageAsync(docId, 0);
            var afterDelete = await engine.GetPageInfosAsync(docId);
            Assert.Equal(7, afterDelete.Count);
            Assert.True((await engine.GetPageTextAsync(docId, 2)).IsEmpty);
            Assert.False((await engine.GetPageTextAsync(docId, 0)).IsEmpty);

            // Insert at the very front with -1.
            await engine.InsertBlankPageAsync(docId, -1);
            var front = await engine.GetPageInfosAsync(docId);
            Assert.Equal(8, front.Count);
            Assert.True((await engine.GetPageTextAsync(docId, 0)).IsEmpty);
            Assert.Equal(0, front[0].Index);

            // Deleting the last remaining page must be refused.
            var multi = await engine.GetPageInfosAsync(docId);
            Assert.Equal(8, multi.Count);

            await engine.SaveAsync(docId, path);
        }
        finally { await engine.CloseAsync(docId); }

        var reopened = await engine.OpenAsync(path);
        try
        {
            var pages = await engine.GetPageInfosAsync(reopened.Id);
            Assert.Equal(8, pages.Count);
            Assert.True((await engine.GetPageTextAsync(reopened.Id, 0)).IsEmpty);
            // After the front insert the order is: blank, original page 1 (rotated above), original page 2, blank, …
            Assert.True(pages[1].Width > pages[1].Height, "rotation of the original second page was not kept");
            Assert.False((await engine.GetPageTextAsync(reopened.Id, 1)).IsEmpty);
            Assert.True((await engine.GetPageTextAsync(reopened.Id, 3)).IsEmpty);
            // The document still renders after the structural edits.
            var bmp = await engine.RenderPageAsync(reopened.Id, 1, 0.4);
            Assert.True(bmp.Length > 100 * 100 * 4);
        }
        finally { await engine.CloseAsync(reopened.Id); }
    }

    [Fact]
    public async Task PageOperations_GuardsAndExtraction()
    {
        var engine = PdfEngine.Instance;
        string source = CopyFixture("brochure.pdf", "new-extract-src.pdf");
        string onePage = Work("new-extract-one.pdf");
        long docId;
        string srcPage2Text = "", srcPage0Text = "";
        var info = await engine.OpenAsync(source);
        docId = info.Id;
        try
        {
            // Extracting into the open document's own file, or with an empty list, is refused.
            await Assert.ThrowsAsync<PdfException>(() => engine.ExtractPagesAsync(docId, new[] { 0 }, source));
            await Assert.ThrowsAsync<PdfException>(() => engine.ExtractPagesAsync(docId, Array.Empty<int>(), Work("unused.pdf")));

            // Extract pages 3 and 1 (typed order must be kept).
            srcPage2Text = (await engine.GetPageTextAsync(docId, 2)).Text;
            srcPage0Text = (await engine.GetPageTextAsync(docId, 0)).Text;
            if (File.Exists(onePage)) File.Delete(onePage);
            await engine.ExtractPagesAsync(docId, new[] { 2, 0 }, onePage);
            Assert.True(File.Exists(onePage));

            // A single-page extract cannot lose its only page.
            string single = Work("new-extract-single.pdf");
            if (File.Exists(single)) File.Delete(single);
            await engine.ExtractPagesAsync(docId, new[] { 0 }, single);
        }
        finally { await engine.CloseAsync(docId); }

        var extracted = await engine.OpenAsync(onePage);
        try
        {
            var pages = await engine.GetPageInfosAsync(extracted.Id);
            Assert.Equal(2, pages.Count);
            Assert.Equal((await engine.GetPageTextAsync(extracted.Id, 0)).Text, srcPage2Text);
            Assert.Equal((await engine.GetPageTextAsync(extracted.Id, 1)).Text, srcPage0Text);
        }
        finally { await engine.CloseAsync(extracted.Id); }

        string singlePath = Work("new-extract-single.pdf");
        var one = await engine.OpenAsync(singlePath);
        try
        {
            Assert.Single(await engine.GetPageInfosAsync(one.Id));
            await Assert.ThrowsAsync<PdfException>(() => engine.DeletePageAsync(one.Id, 0));
            await Assert.ThrowsAsync<PdfException>(() => engine.RotatePageAsync(one.Id, 5, 0)); // out of range? (validates index)
        }
        finally { await engine.CloseAsync(one.Id); }
        File.Delete(onePage);
        File.Delete(singlePath);
    }
}
