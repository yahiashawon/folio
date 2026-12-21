using System.Text;

namespace PdfReader.Core.Pdf;

/// <summary>Plain-text export helpers shared by the app and tests.</summary>
public static class PdfTextExport
{
    /// <summary>
    /// Flattens one page's characters into readable plain text. Line breaks become LF and
    /// the result is trimmed of leading/trailing blank space.
    /// </summary>
    public static string PageToText(PageText text)
    {
        if (text.Chars.Length == 0) return "";
        var sb = new StringBuilder(text.Chars.Length + 32);
        foreach (var c in text.Chars)
        {
            if (c.IsLineBreak)
            {
                sb.Append('\n');
                continue;
            }
            string? piece = c.AsString();
            if (!string.IsNullOrEmpty(piece)) sb.Append(piece);
        }
        return sb.ToString().Trim();
    }

    /// <summary>Joins per-page text with a blank line and normalises line endings to CRLF.</summary>
    public static string JoinPages(IEnumerable<string> pageTexts)
    {
        var sb = new StringBuilder();
        bool first = true;
        foreach (string raw in pageTexts)
        {
            string page = (raw ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            if (page.Length == 0) continue;
            if (!first) sb.Append("\r\n\r\n");
            sb.Append(page.Replace("\n", "\r\n"));
            first = false;
        }
        if (sb.Length > 0) sb.Append("\r\n");
        return sb.ToString();
    }
}
