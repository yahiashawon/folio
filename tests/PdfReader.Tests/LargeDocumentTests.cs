using System.Security.Cryptography;
using System.Text;
using PdfReader.Core.Pdf;

namespace PdfReader.Tests;

/// <summary>
/// Large-document robustness: big embedded streams are streamed from disk to disk instead of being copied into
/// memory, and documents with thousands of pages load, rewrite and open in PDFium without trouble.
/// </summary>
public class LargeDocumentTests
{
    private static string HashFile(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    [Fact]
    public async Task LargeStream_RewritesLazily_AndSignsEncryptsAndValidates()
    {
        string src = ProTestKit.CreateMinimalPdf("large-stream-src.pdf", compress: false);
        const int bigSize = 48 * 1024 * 1024;
        var payload = new byte[bigSize];
        new Random(20261222).NextBytes(payload);

        string withBig = ProTestKit.Work("large-stream-in.pdf");
        using (var f = PdfFile.Load(src))
        {
            var dict = new PdfDict().Set("Length", bigSize).SetName("Type", "EmbeddedFile");
            f.AddObject(new PdfStream(dict, payload));
            PdfWriter.WriteFull(f, withBig);
        }
        Assert.True(new FileInfo(withBig).Length >= bigSize);

        // A straight rewrite reads each stream lazily and copies it straight to the new file.
        string rewritten = ProTestKit.Work("large-stream-rewritten.pdf");
        using (var loaded = PdfFile.Load(withBig))
        {
            PdfWriter.WriteFull(loaded, rewritten);
        }
        Assert.Equal(new FileInfo(withBig).Length, new FileInfo(rewritten).Length);
        Assert.Equal(HashFile(withBig), HashFile(rewritten));

        // Signing appends an incremental revision and hashes the signed ranges without loading the file.
        var (pfx, pw) = ProTestKit.CreateSelfSignedPfx("large-signer.pfx");
        var identity = SignatureIdentity.LoadPfx(pfx, pw);
        string signed = ProTestKit.Work("large-stream-signed.pdf");
        DigitalSignatures.Sign(withBig, signed, identity, new SignOptions { FieldName = "BigSig", Reason = "Large file" });
        var validation = DigitalSignatures.Validate(signed);
        var sig = Assert.Single(validation);
        Assert.True(sig.Validity is SignatureValidity.Valid or SignatureValidity.ValidUntrusted, $"{sig.Validity}: {sig.Summary}");
        Assert.True(sig.CoversWholeDocument);

        // The large stream survives signing byte-for-byte.
        using (var signedFile = PdfFile.Load(signed))
        {
            signedFile.LoadAllObjects();
            var big = signedFile.Objects.Values.OfType<PdfStream>().FirstOrDefault(s => s.RawLength == bigSize);
            Assert.NotNull(big);
            var raw = big!.Raw;
            Assert.Equal(payload.Length, raw.Length);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(payload)), Convert.ToHexString(SHA256.HashData(raw)));
        }

        // Encrypting a large loaded document rewrites stream by stream without caching them all in memory.
        string encrypted = ProTestKit.Work("large-stream-encrypted.pdf");
        var opts = new SecurityOptions { UserPassword = "big-open", Algorithm = PdfEncryptionAlgorithm.Aes128 };
        PdfSecurity.Apply(withBig, encrypted, null, opts);
        Assert.True(PdfSecurity.IsEncrypted(encrypted));
        Assert.True(new FileInfo(encrypted).Length > bigSize);
        using (var encFile = PdfFile.Load(encrypted, "big-open"))
            Assert.True(encFile.GetPages().Count == 1);

        // PDFium still opens both the signed and encrypted large files.
        var engine = PdfEngine.Instance;
        var info = await engine.OpenAsync(signed);
        try
        {
            Assert.Equal(1, info.PageCount);
            var text = await engine.GetPageTextAsync(info.Id, 0);
            Assert.Contains("Hello", text.Text);
        }
        finally { await engine.CloseAsync(info.Id); }

        var encInfo = await engine.OpenAsync(encrypted, "big-open");
        try { Assert.Equal(1, encInfo.PageCount); }
        finally { await engine.CloseAsync(encInfo.Id); }
    }

    [Fact]
    public async Task ManyPages_LoadsRewritesAndOpensInPdfium()
    {
        const int pageCount = 4000;
        string src = ProTestKit.Work("many-pages-src.pdf");
        var f = PdfFile.CreateEmpty();
        try
        {
            var catalog = f.Catalog!;
            var pages = new PdfDict().SetName("Type", "Pages").Set("Count", pageCount).Set("Kids", new PdfArray())!;
            int pagesNum = f.AddObject(pages);
            catalog["Pages"] = new PdfRef(pagesNum);
            var empty = Encoding.ASCII.GetBytes("q Q\n");
            int contentNum = f.AddObject(new PdfStream(new PdfDict().Set("Length", empty.Length), empty));
            var kids = (PdfArray)pages["Kids"]!;
            for (int i = 0; i < pageCount; i++)
            {
                var page = new PdfDict().SetName("Type", "Page").Set("Parent", new PdfRef(pagesNum))
                    .Set("MediaBox", new PdfArray(new PdfObj[] { new PdfNum(0), new PdfNum(0), new PdfNum(612), new PdfNum(792) }))
                    .Set("Resources", new PdfDict())
                    .Set("Contents", new PdfRef(contentNum));
                kids.Add(new PdfRef(f.AddObject(page)));
            }
            PdfWriter.WriteFull(f, src);
        }
        finally { f.Dispose(); }

        string copy = ProTestKit.Work("many-pages-copy.pdf");
        using (var loaded = PdfFile.Load(src))
        {
            Assert.Equal(pageCount, loaded.GetPages().Count);
            PdfWriter.WriteFull(loaded, copy);
        }
        using (var again = PdfFile.Load(copy))
            Assert.Equal(pageCount, again.GetPages().Count);

        var engine = PdfEngine.Instance;
        var info = await engine.OpenAsync(copy);
        try
        {
            Assert.Equal(pageCount, info.PageCount);
            var text = await engine.GetPageTextAsync(info.Id, pageCount - 1);
            Assert.Equal(pageCount - 1, text.PageIndex);
        }
        finally { await engine.CloseAsync(info.Id); }
    }
}
