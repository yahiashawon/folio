using System.Runtime.InteropServices.WindowsRuntime;
using PdfReader.Core.Pdf;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace PdfReader.App.Services;

/// <summary>OCR result for one rendered page (word boxes are in page points, top-left origin).</summary>
public sealed record OcrPageResult(int PageIndex, string Language, string Text, IReadOnlyList<PdfReader.Core.Pdf.OcrWord> Words)
{
    public int WordCount => Words.Count;
}

/// <summary>
/// On-device OCR using the Windows OCR engine (Windows.Media.Ocr). Renders a page with PDFium, recognises
/// its words and maps them back to page coordinates so they can be written as an invisible text layer.
/// No network access and no third-party OCR binaries are involved.
/// </summary>
public static class OcrService
{
    /// <summary>BCP-47 tags of the OCR languages installed on this PC.</summary>
    public static IReadOnlyList<string> AvailableLanguages()
    {
        try
        {
            return OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag).OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>Recognises the text on a page. <paramref name="pageSize"/> is the displayed page size in points.</summary>
    public static async Task<OcrPageResult> RecognizePageAsync(long documentId, int pageIndex, double pageWidth, double pageHeight,
        string? languageTag = null, CancellationToken ct = default)
    {
        if (pageWidth <= 0 || pageHeight <= 0) throw new PdfException("The page has no drawable area.");
        OcrEngine? engine = null;
        string usedLanguage = languageTag ?? "";
        if (!string.IsNullOrWhiteSpace(languageTag))
        {
            try { engine = OcrEngine.TryCreateFromLanguage(new Language(languageTag)); }
            catch { engine = null; }
        }
        if (engine is null)
        {
            engine = OcrEngine.TryCreateFromUserProfileLanguages();
            usedLanguage = engine?.RecognizerLanguage?.LanguageTag ?? "system";
        }
        else usedLanguage = languageTag!;
        if (engine is null)
            throw new PdfException("Windows OCR is not available. Install a language pack with OCR support in Windows Settings > Time & language.");

        int maxDim = Math.Max(600, (int)OcrEngine.MaxImageDimension);
        double scale = Math.Min(2.6, maxDim / Math.Max(pageWidth, pageHeight));
        if (scale < 0.5) scale = Math.Min(0.5, maxDim / Math.Max(pageWidth, pageHeight));
        int w = Math.Max(1, (int)Math.Ceiling(pageWidth * scale));
        int h = Math.Max(1, (int)Math.Ceiling(pageHeight * scale));
        // A tall or large scan can exceed the recogniser's pixel limit after rounding.
        if (w > maxDim || h > maxDim)
        {
            double fit = maxDim / (double)Math.Max(w, h);
            scale *= fit * 0.998;
            w = Math.Max(1, (int)Math.Ceiling(pageWidth * scale));
            h = Math.Max(1, (int)Math.Ceiling(pageHeight * scale));
        }

        byte[] pixels = await PdfEngine.Instance.RenderPageAsync(documentId, pageIndex, scale, annotations: false, ct: ct).ConfigureAwait(false);
        if (pixels.Length < w * h * 4) throw new PdfException("The page could not be rendered for OCR.");

        using SoftwareBitmap bitmap = ToSoftwareBitmap(pixels, w, h);
        Windows.Media.Ocr.OcrResult result = await engine.RecognizeAsync(bitmap).AsTask(ct).ConfigureAwait(false);

        var words = new List<PdfReader.Core.Pdf.OcrWord>();
        foreach (var line in result.Lines)
        {
            foreach (var word in line.Words)
            {
                string text = (word.Text ?? "").Trim();
                if (text.Length == 0) continue;
                var r = word.BoundingRect;
                if (r.Width <= 0 || r.Height <= 0) continue;
                words.Add(new PdfReader.Core.Pdf.OcrWord
                {
                    Text = text,
                    Rect = new PdfRect(r.X / scale, r.Y / scale, r.Width / scale, r.Height / scale),
                });
            }
        }
        return new OcrPageResult(pageIndex, usedLanguage, result.Text ?? "", words);
    }

    private static SoftwareBitmap ToSoftwareBitmap(byte[] bgra, int width, int height)
    {
        // SoftwareBitmap.CreateCopyFromBuffer copies the pixels, so the DataWriter can be disposed immediately.
        using var writer = new DataWriter();
        writer.WriteBytes(bgra);
        IBuffer buffer = writer.DetachBuffer();
        return SoftwareBitmap.CreateCopyFromBuffer(buffer, BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Ignore);
    }
}
