namespace PdfReader.Core.Pdf;

/// <summary>
/// Pure page-imposition maths used by the print pipeline. Kept in the core library so the
/// arithmetic (grid shapes and booklet page ordering) can be unit tested without WPF.
/// </summary>
public static class PrintImposition
{
    /// <summary>Grid shape (columns × rows) for an N-up pages-per-sheet count.</summary>
    public static (int Columns, int Rows) NUpGrid(int pagesPerSheet) => pagesPerSheet switch
    {
        <= 2 => (2, 1),
        4 => (2, 2),
        5 or 6 => (3, 2),
        7 or 8 or 9 => (3, 3),
        10 or 11 or 12 => (4, 3),
        13 or 14 or 15 or 16 => (4, 4),
        _ => (Math.Max(1, (int)Math.Ceiling(Math.Sqrt(pagesPerSheet))), Math.Max(1, (int)Math.Ceiling(pagesPerSheet / Math.Ceiling(Math.Sqrt(pagesPerSheet))))) ,
    };

    /// <summary>
    /// Orders pages onto the sides of folded booklet sheets. Each returned side holds the page
    /// indices printed on the left and right half (or -1 for a blank padding page). The input is
    /// padded with blanks to a multiple of four pages, and sheets are emitted in print order:
    /// sheet 1 front, sheet 1 back, sheet 2 front, sheet 2 back, …
    /// </summary>
    public static int[][] BookletSides(IReadOnlyList<int> pages)
    {
        int count = pages.Count;
        if (count == 0) return Array.Empty<int[]>();
        int padded = ((count + 3) / 4) * 4;
        if (padded < 4) padded = 4;
        int[] seq = new int[padded];
        for (int i = 0; i < padded; i++) seq[i] = i < count ? pages[i] : -1;

        int sideCount = padded / 2;
        var sides = new int[sideCount][];
        for (int s = 0; s < sideCount; s++)
        {
            int sheet = s / 2;
            int left, right;
            if (s % 2 == 0)
            {
                left = seq[padded - 1 - 2 * sheet];
                right = seq[2 * sheet];
            }
            else
            {
                left = seq[2 * sheet + 1];
                right = seq[padded - 2 - 2 * sheet];
            }
            sides[s] = new[] { left, right };
        }
        return sides;
    }
}
