using PdfReader.Core.Pdf;

namespace PdfReader.Tests;

/// <summary>End-to-end engine tests for v1.2: comment replies, review status, signature store and drawn signatures.</summary>
public class ReviewAndSignTests
{
    private static readonly string Fixtures = PdfEngineTests.Fixtures;
    private static readonly string OutputDir = Path.Combine(Path.GetTempPath(), "folio-test-output");

    public ReviewAndSignTests() => Directory.CreateDirectory(OutputDir);

    private static string Work(string name) => Path.Combine(OutputDir, name);

    private static string CopyFixture(string fixture, string workName)
    {
        string target = Work(workName);
        File.Copy(Path.Combine(Fixtures, fixture), target, true);
        return target;
    }

    private static bool SameRgb(AnnotationInfo a, AnnotationColor c) => a.R == c.R && a.G == c.G && a.B == c.B;

    // ------------------------------------------------------------------ replies

    [Fact]
    public async Task Replies_AreHiddenThreadedAndPersist()
    {
        var engine = PdfEngine.Instance;
        string path = CopyFixture("brochure.pdf", "v12-replies.pdf");
        var info = await engine.OpenAsync(path);
        long id = info.Id;
        int noteIdx, reply1, reply2, textIdx, reply3;
        string noteRef, reply1Ref, textRef;
        try
        {
            const int page = 2;
            noteIdx = await engine.AddTextNoteAsync(id, page, 80, 80, AnnotationColor.Yellow, "Root comment", "Author A");
            var note = (await engine.GetAnnotationsAsync(id, page)).First(a => a.Index == noteIdx);
            noteRef = note.Ref;
            Assert.StartsWith("note-", noteRef);
            Assert.False(note.IsReply);
            Assert.True((note.Flags & 4) != 0, "notes remain visible annotations (Print flag)");
            // Notes and other normal annotations are visible; replies alone are hidden.
            Assert.True((note.Flags & 2) == 0);

            reply1 = await engine.AddReplyAsync(id, page, note.Rect.X, note.Rect.Y, new AnnotationColor(note.R, note.G, note.B),
                "First reply", "Reviewer B", noteRef);
            var r1 = (await engine.GetAnnotationsAsync(id, page)).First(a => a.Index == reply1);
            Assert.Equal(1, r1.Subtype);
            Assert.True(r1.IsReply);
            Assert.Equal("Reply", r1.Subject);
            Assert.Equal("First reply", r1.Contents);
            Assert.Equal("Reviewer B", r1.Author);
            Assert.Equal(noteRef, r1.ParentRef);
            Assert.StartsWith("reply-", r1.Ref);
            Assert.True((r1.Flags & 2) != 0, "replies carry the Hidden flag so they never render on the page");
            Assert.False(r1.IsCommentEntry);
            Assert.NotNull(r1.Modified);
            reply1Ref = r1.Ref;

            reply2 = await engine.AddReplyAsync(id, page, note.Rect.X, note.Rect.Y, new AnnotationColor(note.R, note.G, note.B),
                "Nested reply", "Author A", reply1Ref);
            var r2 = (await engine.GetAnnotationsAsync(id, page)).First(a => a.Index == reply2);
            Assert.True(r2.IsReply);
            Assert.Equal(reply1Ref, r2.ParentRef);
            Assert.NotEqual(reply1Ref, r2.Ref);
            Assert.StartsWith("reply-", r2.Ref);
            Assert.Equal("Nested reply", r2.Contents);

            // Typewriter text can be replied to as well; it has its own /NM reference.
            textIdx = await engine.AddFreeTextAsync(id, page, new PdfRect(60, 420, 160, 30), AnnotationColor.InkBlue, 12, "Typed text", "Author A");
            textRef = (await engine.GetAnnotationsAsync(id, page)).First(a => a.Index == textIdx).Ref;
            Assert.False(string.IsNullOrEmpty(textRef));
            reply3 = await engine.AddReplyAsync(id, page, 100, 430, AnnotationColor.InkBlue, "Reply to typewriter", "Reviewer B", textRef);
            var r3 = (await engine.GetAnnotationsAsync(id, page)).First(a => a.Index == reply3);
            Assert.Equal(textRef, r3.ParentRef);
            Assert.True(r3.IsReply);
            Assert.True((r3.Flags & 2) != 0);

            // Existing annotations keep the reference replies point at.
            Assert.Equal(noteRef, await engine.EnsureAnnotNameAsync(id, page, noteIdx));
            Assert.Equal(textRef, await engine.EnsureAnnotNameAsync(id, page, textIdx));

            await engine.SaveAsync(id, path);
        }
        finally { await engine.CloseAsync(id); }

        var reopened = await engine.OpenAsync(path);
        try
        {
            var list = await engine.GetAnnotationsAsync(reopened.Id, 2);
            var r1 = list.First(a => a.Index == reply1);
            Assert.True(r1.IsReply);
            Assert.Equal("First reply", r1.Contents);
            Assert.Equal("Reviewer B", r1.Author);
            Assert.Equal(noteRef, r1.ParentRef);
            Assert.Equal(reply1Ref, r1.Ref);
            Assert.True((r1.Flags & 2) != 0);
            Assert.NotNull(r1.Modified);

            var r2 = list.First(a => a.Index == reply2);
            Assert.Equal(reply1Ref, r2.ParentRef);
            Assert.Equal("Nested reply", r2.Contents);

            var r3 = list.First(a => a.Index == reply3);
            Assert.Equal(textRef, r3.ParentRef);
            Assert.Equal("Reply to typewriter", r3.Contents);
            Assert.True((r3.Flags & 2) != 0);
        }
        finally { await engine.CloseAsync(reopened.Id); }
    }

    // ------------------------------------------------------------------ review status

    [Fact]
    public async Task ReviewStatus_SetNormalizeClearAndPersist()
    {
        var engine = PdfEngine.Instance;
        string path = CopyFixture("brochure.pdf", "v12-status.pdf");
        var info = await engine.OpenAsync(path);
        long id = info.Id;
        int noteIdx;
        int before;
        try
        {
            const int page = 2;
            before = (await engine.GetAnnotationsAsync(id, page)).Count;
            noteIdx = await engine.AddTextNoteAsync(id, page, 100, 120, AnnotationColor.Blue, "Please review", "Author A");
            before++;
            var fresh = (await engine.GetAnnotationsAsync(id, page)).First(a => a.Index == noteIdx);
            Assert.Equal("None", fresh.ReviewState);
            Assert.False(fresh.HasState);

            Assert.Equal("Accepted", await engine.SetAnnotationStatusAsync(id, page, noteIdx, "accepted"));
            var acc = (await engine.GetAnnotationsAsync(id, page)).First(a => a.Index == noteIdx);
            Assert.Equal("Accepted", acc.State);
            Assert.Equal("Review", acc.StateModel);
            Assert.Equal("Accepted", acc.ReviewState);
            Assert.Equal("Review", acc.ReviewModel);
            Assert.True(acc.HasState);
            Assert.NotNull(acc.Modified);
            Assert.Equal("Please review", acc.Contents);
            Assert.Equal("Author A", acc.Author);
            Assert.Equal(before, (await engine.GetAnnotationsAsync(id, page)).Count);
            Assert.True((acc.Flags & 2) == 0, "setting a status never hides the comment");

            Assert.Equal("Completed", await engine.SetAnnotationStatusAsync(id, page, noteIdx, "Completed"));
            Assert.Equal("Completed", (await engine.GetAnnotationsAsync(id, page)).First(a => a.Index == noteIdx).ReviewState);
            await engine.SaveAsync(id, path);
        }
        finally { await engine.CloseAsync(id); }

        var reopened = await engine.OpenAsync(path);
        try
        {
            var state = (await engine.GetAnnotationsAsync(reopened.Id, 2)).First(a => a.Index == noteIdx);
            Assert.Equal("Completed", state.ReviewState);
            Assert.Equal("Review", state.ReviewModel);

            Assert.Equal("Rejected", await engine.SetAnnotationStatusAsync(reopened.Id, 2, noteIdx, "Rejected"));
            Assert.Equal("Rejected", (await engine.GetAnnotationsAsync(reopened.Id, 2)).First(a => a.Index == noteIdx).ReviewState);

            // Unknown values clear the status; clearing writes Marked and keeps the annotation intact.
            Assert.Equal("None", await engine.SetAnnotationStatusAsync(reopened.Id, 2, noteIdx, "not-a-state"));
            var cleared = (await engine.GetAnnotationsAsync(reopened.Id, 2)).First(a => a.Index == noteIdx);
            Assert.Equal("None", cleared.State);
            Assert.Equal("Marked", cleared.StateModel);
            Assert.Equal("None", cleared.ReviewState);
            Assert.Equal("Marked", cleared.ReviewModel);
            Assert.False(cleared.HasState);
            Assert.Equal("Please review", cleared.Contents);
            await engine.SaveAsync(reopened.Id, path);
        }
        finally { await engine.CloseAsync(reopened.Id); }

        var third = await engine.OpenAsync(path);
        try
        {
            var cleared = (await engine.GetAnnotationsAsync(third.Id, 2)).First(a => a.Index == noteIdx);
            Assert.Equal("None", cleared.State);
            Assert.Equal("Marked", cleared.StateModel);
            Assert.False(cleared.HasState);
            Assert.Equal("Please review", cleared.Contents);
        }
        finally { await engine.CloseAsync(third.Id); }
    }

    // ------------------------------------------------------------------ signature store and geometry

    [Fact]
    public void SignatureStore_NormalizesSavesReloadsAndBuildsMarks()
    {
        var raw = new List<IReadOnlyList<PdfPoint>>
        {
            new[] { new PdfPoint(10, 40), new PdfPoint(30, 10), new PdfPoint(70, 60), new PdfPoint(120, 15) },
            new[] { new PdfPoint(40, 55), new PdfPoint(95, 50) },
        };
        var profile = SignatureStore.Create("Dr Tester", "Drawn", raw, 3.0, SignatureColors.Blue);
        Assert.StartsWith("sig-", profile.Id);
        Assert.Equal("Dr Tester", profile.Name);
        Assert.Equal("Drawn", profile.Kind);
        Assert.Equal("Blue", profile.ColorKey);
        Assert.Equal(SignatureColors.Blue, profile.Color);
        Assert.Equal(2, profile.Strokes.Count);
        Assert.True(profile.Aspect > 0.5 && profile.Aspect < 8, $"unexpected aspect {profile.Aspect}");
        Assert.True(profile.Weight > 0.02 && profile.Weight <= 0.2, $"unexpected weight {profile.Weight}");
        Assert.All(profile.Strokes, s => Assert.All(s, p =>
        {
            Assert.InRange(p.X, 0.0, profile.Aspect + 1e-6);
            Assert.InRange(p.Y, 0.0, 1.0 + 1e-6);
        }));
        Assert.Equal("Drawn · Blue", SignatureStore.Describe(profile));

        string storePath = Work("v12-signatures-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            SignatureStore.Save(new[] { profile }, storePath);
            var loaded = SignatureStore.Load(storePath);
            var one = Assert.Single(loaded);
            Assert.Equal(profile.Id, one.Id);
            Assert.Equal(profile.Name, one.Name);
            Assert.Equal(profile.Kind, one.Kind);
            Assert.Equal(profile.ColorKey, one.ColorKey);
            Assert.Equal(profile.Aspect, one.Aspect, 6);
            Assert.Equal(profile.Weight, one.Weight, 6);
            Assert.Equal(profile.Strokes.Count, one.Strokes.Count);
            Assert.Equal(profile.Strokes[0].Count, one.Strokes[0].Count);
            Assert.Equal(profile.Strokes[1][1].X, one.Strokes[1][1].X, 6);
            Assert.Equal(profile.Strokes[1][1].Y, one.Strokes[1][1].Y, 6);
            Assert.Equal(SignatureColors.Blue, one.Color);

            var typed = SignatureStore.Create("Typed Name", "Initials", raw, 3.0, SignatureColors.Red);
            Assert.Equal("Initials · Red", SignatureStore.Describe(typed));
        }
        finally
        {
            try { if (File.Exists(storePath)) File.Delete(storePath); } catch { }
        }

        // Invalid input is rejected instead of producing unusable profiles.
        Assert.Throws<PdfException>(() => SignatureStore.Create("Empty", "Drawn", Array.Empty<IReadOnlyList<PdfPoint>>(), 3.0, SignatureColors.Black));
        Assert.Throws<PdfException>(() => SignatureStore.Create("Dot only", "Drawn",
            new[] { (IReadOnlyList<PdfPoint>)new[] { new PdfPoint(5, 5) } }, 3.0, SignatureColors.Black));
        Assert.False(SignatureGeometry.TryNormalize(Array.Empty<IReadOnlyList<PdfPoint>>(), 3.0, out _, out _, out _));

        foreach (var mark in new[] { SignatureShapes.Check(SignatureColors.Black), SignatureShapes.Cross(SignatureColors.Blue), SignatureShapes.Dot(SignatureColors.Red) })
        {
            Assert.StartsWith("mark-", mark.Id);
            Assert.Equal("Symbol", mark.Kind);
            Assert.NotEmpty(mark.Strokes);
            Assert.All(mark.Strokes, s => Assert.True(s.Count >= 2));
        }
        Assert.Equal(2, SignatureShapes.Cross(SignatureColors.Blue).Strokes.Count);
        Assert.Equal("Blue", SignatureShapes.Cross(SignatureColors.Blue).ColorKey);
        Assert.True(SignatureShapes.Dot(SignatureColors.Red).Aspect < 1.0);

        // FitInside keeps the aspect ratio, centres the result and stays inside the bounds.
        var bounds = new PdfRect(100, 200, 120, 40);
        var fit = SignatureGeometry.FitInside(2.5, bounds, 0.05);
        Assert.Equal(2.5, fit.Width / fit.Height, 4);
        Assert.True(fit.X >= bounds.X && fit.Y >= bounds.Y);
        Assert.True(fit.X + fit.Width <= bounds.X + bounds.Width + 1e-6);
        Assert.True(fit.Y + fit.Height <= bounds.Y + bounds.Height + 1e-6);
        Assert.Equal(bounds.X + bounds.Width / 2, fit.X + fit.Width / 2, 4);
        Assert.Equal(bounds.Y + bounds.Height / 2, fit.Y + fit.Height / 2, 4);

        // Placing a profile maps every point inside the placement rectangle.
        var placed = SignatureGeometry.Place(profile, fit);
        Assert.Equal(profile.Strokes.Count, placed.Count);
        Assert.All(placed, s => Assert.All(s, p =>
        {
            Assert.InRange(p.X, fit.X - 1e-6, fit.X + fit.Width + 1e-6);
            Assert.InRange(p.Y, fit.Y - 1e-6, fit.Y + fit.Height + 1e-6);
        }));
    }

    // ------------------------------------------------------------------ Fill & Sign drawn signatures

    [Fact]
    public async Task Signature_IsLabelledInk_PersistsAndIsNotACryptographicSignature()
    {
        var raw = new List<IReadOnlyList<PdfPoint>>
        {
            new[] { new PdfPoint(0, 0), new PdfPoint(18, 28), new PdfPoint(52, 8), new PdfPoint(96, 22), new PdfPoint(150, -4) },
            new[] { new PdfPoint(20, 16), new PdfPoint(72, 24), new PdfPoint(124, 12) },
        };
        var profile = SignatureStore.Create("Tester Signature", "Drawn", raw, 3.0, SignatureColors.Blue);
        var rect = new PdfRect(100, 200, 180, 60);
        var strokes = SignatureGeometry.Place(profile, rect);
        float width = (float)Math.Clamp(profile.Weight * rect.Height, 0.8, 12.0);

        var engine = PdfEngine.Instance;
        string path = CopyFixture("brochure.pdf", "v12-signature.pdf");
        var info = await engine.OpenAsync(path);
        long id = info.Id;
        int sigIdx, inkIdx;
        try
        {
            const int page = 2;
            sigIdx = await engine.AddSignatureAsync(id, page, profile.Color, width, strokes, "Signer", profile.Name);
            var sig = (await engine.GetAnnotationsAsync(id, page)).First(a => a.Index == sigIdx);
            Assert.Equal(15, sig.Subtype); // Ink
            Assert.True(sig.IsSignature);
            Assert.False(sig.IsStamp);
            Assert.False(sig.IsMarkup);
            Assert.False(sig.IsReply);
            Assert.False(sig.IsCommentEntry, "signatures can't be replied to or given a review status");
            Assert.Equal("Signature", sig.Subject);
            Assert.Equal("Tester Signature", sig.Contents);
            Assert.Equal("Signer", sig.Author);
            Assert.StartsWith("sig-", sig.Ref);
            Assert.True(SameRgb(sig, SignatureColors.Blue));
            Assert.NotNull(sig.Modified);
            Assert.False(string.IsNullOrEmpty(sig.Ref));

            // The ink lands where it was placed (bounding box plus the pen's padding), not elsewhere on the page.
            Assert.True(sig.Rect.X >= rect.X - 6 && sig.Rect.X <= rect.X + rect.Width * 0.25, $"signature X {sig.Rect.X} vs rect {rect.X}");
            Assert.True(sig.Rect.Y >= rect.Y - 6 && sig.Rect.Y <= rect.Y + rect.Height * 0.25, $"signature Y {sig.Rect.Y} vs rect {rect.Y}");
            var stored = await engine.GetInkStrokesAsync(id, page, sigIdx);
            Assert.Equal(strokes.Count, stored.Count);
            var all = stored.SelectMany(s => s).ToList();
            Assert.True(all.Count >= 4);
            Assert.All(all, p =>
            {
                Assert.InRange(p.X, rect.X - 3, rect.X + rect.Width + 3);
                Assert.InRange(p.Y, rect.Y - 3, rect.Y + rect.Height + 3);
            });

            // Plain ink with the same look is not mistaken for a signature.
            inkIdx = await engine.AddInkAsync(id, page, AnnotationColor.InkBlack, 2.0f,
                new IReadOnlyList<PdfPoint>[] { new[] { new PdfPoint(60, 60), new PdfPoint(110, 70), new PdfPoint(150, 55) } }, "Drawer");
            var ink = (await engine.GetAnnotationsAsync(id, page)).First(a => a.Index == inkIdx);
            Assert.Equal(15, ink.Subtype);
            Assert.False(ink.IsSignature);
            Assert.Equal("Ink", ink.Subject);
            Assert.StartsWith("sig-", sig.Ref);
            Assert.NotEqual(sig.Ref, ink.Ref);
            Assert.NotNull(ink.Modified);

            await engine.SaveAsync(id, path);
        }
        finally { await engine.CloseAsync(id); }

        var reopened = await engine.OpenAsync(path);
        try
        {
            var list = await engine.GetAnnotationsAsync(reopened.Id, 2);
            var sig = list.First(a => a.Index == sigIdx);
            Assert.True(sig.IsSignature);
            Assert.Equal("Signature", sig.Subject);
            Assert.Equal("Tester Signature", sig.Contents);
            Assert.Equal("Signer", sig.Author);
            Assert.True(SameRgb(sig, SignatureColors.Blue));
            Assert.False(string.IsNullOrEmpty(sig.Ref));
            var strokesAfter = await engine.GetInkStrokesAsync(reopened.Id, 2, sigIdx);
            Assert.Equal(strokes.Count, strokesAfter.Count);

            var ink = list.First(a => a.Index == inkIdx);
            Assert.False(ink.IsSignature);
            Assert.Equal("Ink", ink.Subject);
        }
        finally { await engine.CloseAsync(reopened.Id); }
    }
}
