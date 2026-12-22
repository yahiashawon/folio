using PdfReader.Core.Pdf;

namespace PdfReader.Tests;

/// <summary>Exercises the save-transform pipeline of the engine end to end.</summary>
public class ProPipelineTests
{
    // ------------------------------------------------------------------ save transform pipeline

    [Fact]
    public async Task SaveTransform_EncryptThenDecrypt_KeepsSessionUsable()
    {
        var engine = PdfEngine.Instance;
        string src = ProTestKit.CopyFixture("brochure.pdf", "pro-pipe-src.pdf");
        var info = await engine.OpenAsync(src);
        try
        {
            string enc = ProTestKit.Work("pro-pipe-enc.pdf");
            var options = SecurityOptions.ReadOnlyCopy;
            options.UserPassword = "pipe-user";
            options.OwnerPassword = "pipe-owner";
            await engine.SaveAsync(info.Id, enc, temp =>
            {
                string output = temp + ".enc.pdf";
                PdfSecurity.Apply(temp, output, null, options);
                return output;
            }, "pipe-user", clearPassword: false);

            Assert.True(PdfSecurity.IsEncrypted(enc));
            var encryptedText = await engine.GetPageTextAsync(info.Id, 0);
            Assert.Contains("Folio", encryptedText.Text);

            string dec = ProTestKit.Work("pro-pipe-dec.pdf");
            await engine.SaveAsync(info.Id, dec, temp =>
            {
                string output = temp + ".dec.pdf";
                PdfSecurity.Apply(temp, output, "pipe-user", null);
                return output;
            }, null, clearPassword: true);

            Assert.False(PdfSecurity.IsEncrypted(dec));
            var plainText = await engine.GetPageTextAsync(info.Id, 0);
            Assert.Contains("Folio", plainText.Text);
        }
        finally { await engine.CloseAsync(info.Id); }
    }

    [Fact]
    public async Task SaveTransform_RedactionOutputReplacesInMemoryDocument()
    {
        var engine = PdfEngine.Instance;
        string src = ProTestKit.CopyFixture("brochure.pdf", "pro-pipe-redact-src.pdf");
        var info = await engine.OpenAsync(src);
        try
        {
            var line = ContentEditor.ListTextLines(PdfFile.Load(src), 0).First(l => l.Text.Contains("Documents"));
            string target = ProTestKit.Work("pro-pipe-redact.pdf");
            await engine.SaveAsync(info.Id, target, temp =>
            {
                string output = temp + ".red.pdf";
                ContentEditor.ApplyRedactions(temp, output, new Dictionary<int, List<PdfRect>> { [0] = new() { line.Rect.Inflate(1) } });
                return output;
            }, null, false);

            var text = await engine.GetPageTextAsync(info.Id, 0);
            Assert.DoesNotContain("Documents, beautifully read", text.Text);
            Assert.Contains("Folio", text.Text);
            var rendered = await engine.RenderPageAsync(info.Id, 0, 0.4, false);
            Assert.True(rendered.Length > 1000);
        }
        finally { await engine.CloseAsync(info.Id); }
    }
}
