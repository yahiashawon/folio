namespace PdfReader.App.Models;

/// <summary>How each source page is sized inside its cell on the printed sheet.</summary>
public enum PrintScaleMode
{
    /// <summary>Scale each page to fit its cell while keeping aspect ratio.</summary>
    Fit,
    /// <summary>Print at 100% (may crop if the page is larger than its cell).</summary>
    Actual,
    /// <summary>Print at 100% unless the page would overflow its cell, then shrink to fit.</summary>
    ShrinkOversized,
    /// <summary>Print at the user's custom percentage.</summary>
    Custom,
}

/// <summary>How source pages are imposed onto printed sheets.</summary>
public enum PrintLayoutMode
{
    OnePerPage,
    NUp,
    Booklet,
}

/// <summary>Everything the user chose in the Print options dialog.</summary>
public sealed class PrintOptions
{
    /// <summary>Zero-based, inclusive.</summary>
    public int FirstPage { get; set; }
    public int LastPage { get; set; } = -1;
    public bool PrintAnnotations { get; set; } = true;
    public PrintScaleMode Scale { get; set; } = PrintScaleMode.Fit;
    public int CustomPercent { get; set; } = 100;
    public PrintLayoutMode Layout { get; set; } = PrintLayoutMode.OnePerPage;
    /// <summary>Pages per sheet for N-up: 2, 4, 6 or 9.</summary>
    public int NUp { get; set; } = 2;
    /// <summary>Rotate pages whose orientation doesn't match their cell (N-up and Booklet).</summary>
    public bool AutoRotate { get; set; } = true;

    public PrintOptions Clone() => (PrintOptions)MemberwiseClone();
}
