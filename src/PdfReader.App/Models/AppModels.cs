using System.Windows.Media;
using PdfReader.Core.Pdf;

namespace PdfReader.App.Models;

public enum ToolKind
{
    Select,
    Hand,
    Highlight,
    Underline,
    Strikeout,
    Ink,
    Note,
    Erase,
    Typewriter,
    Stamp,
    Form,
    /// <summary>Drag a rectangle to remove the text, images and annotations inside it.</summary>
    Redact,
    /// <summary>Drag a rectangle to author a new form field.</summary>
    FormField,
    MarqueeZoom,
    /// <summary>Places the chosen saved signature, initials or mark as drawn ink.</summary>
    Signature,
}

public enum ZoomMode
{
    Custom,
    FitWidth,
    FitPage,
}

/// <summary>How pages are arranged on the document canvas.</summary>
public enum PageLayout
{
    /// <summary>One column of pages that scrolls continuously.</summary>
    Continuous,
    /// <summary>One page at a time.</summary>
    SinglePage,
    /// <summary>Two pages side by side in each row, scrolling continuously.</summary>
    TwoPage,
    /// <summary>Two pages side by side, with the first page alone on its row (book cover style).</summary>
    TwoPageCover,
}

/// <summary>Options for Find / advanced search.</summary>
public sealed class SearchOptions
{
    public bool MatchCase { get; set; }
    public bool WholeWord { get; set; }
    public bool AllDocuments { get; set; }
    public bool IncludeBookmarks { get; set; }
}

public enum ThemePreference
{
    System,
    Light,
    Dark,
}

public sealed class RecentFile
{
    public string Path { get; set; } = "";
    public string Title { get; set; } = "";
    public int PageCount { get; set; }
    public DateTime LastOpenedUtc { get; set; }

    public string FileName => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
}

public sealed class AppSettings
{
    public string Theme { get; set; } = nameof(ThemePreference.System);
    public string DefaultZoomMode { get; set; } = nameof(ZoomMode.FitWidth);
    public string DefaultPageLayout { get; set; } = nameof(PageLayout.Continuous);
    public bool SidebarVisible { get; set; } = true;
    public double SidebarWidth { get; set; } = 264;
    public int SidebarTab { get; set; }
    public double AutoScrollSpeed { get; set; } = 42;
    public string SpeechVoice { get; set; } = "";
    public int SpeechRate { get; set; }
    public int SpeechVolume { get; set; } = 100;
    public double WindowWidth { get; set; } = 1360;
    public double WindowHeight { get; set; } = 880;
    public bool WindowMaximized { get; set; }
    public bool ShowHintOnStart { get; set; } = true;
    public List<RecentFile> RecentFiles { get; set; } = new();
}

public sealed record SearchDisplay(int Page, PdfRect[] Rects, bool IsCurrent);

public sealed record SearchHit(int Page, PdfRect[] Rects, string Snippet);

public enum ConfirmChoice
{
    Cancel,
    Save,
    Discard,
}

public enum ToolPaletteKind
{
    Markup,
    Ink,
    Typewriter,
    Stamp,
}

/// <summary>A named colour swatch shown in the annotation colour popups.</summary>
public sealed record Swatch(string Name, AnnotationColor Color, SolidColorBrush Brush)
{
    public static SolidColorBrush MakeBrush(AnnotationColor c)
    {
        var b = new SolidColorBrush(System.Windows.Media.Color.FromRgb(c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    public static readonly Swatch[] MarkupSwatches =
    {
        new("Yellow", AnnotationColor.Yellow, MakeBrush(AnnotationColor.Yellow)),
        new("Green", AnnotationColor.Green, MakeBrush(AnnotationColor.Green)),
        new("Red", AnnotationColor.Red, MakeBrush(AnnotationColor.Red)),
        new("Blue", AnnotationColor.Blue, MakeBrush(AnnotationColor.Blue)),
        new("Purple", AnnotationColor.Purple, MakeBrush(AnnotationColor.Purple)),
        new("Pink", AnnotationColor.Pink, MakeBrush(AnnotationColor.Pink)),
    };

    public static readonly Swatch[] InkSwatches =
    {
        new("Ink black", AnnotationColor.InkBlack, MakeBrush(AnnotationColor.InkBlack)),
        new("Blue ink", AnnotationColor.InkBlue, MakeBrush(AnnotationColor.InkBlue)),
        new("Red ink", AnnotationColor.InkRed, MakeBrush(AnnotationColor.InkRed)),
        new("Green ink", AnnotationColor.Green, MakeBrush(AnnotationColor.Green)),
    };

    /// <summary>Colours offered when recolouring or typing text (labels and FreeText annotations).</summary>
    public static readonly Swatch[] TextSwatches =
    {
        new("Black", AnnotationColor.InkBlack, MakeBrush(AnnotationColor.InkBlack)),
        new("Blue", AnnotationColor.InkBlue, MakeBrush(AnnotationColor.InkBlue)),
        new("Red", AnnotationColor.InkRed, MakeBrush(AnnotationColor.InkRed)),
        new("Green", AnnotationColor.Green, MakeBrush(AnnotationColor.Green)),
        new("Purple", AnnotationColor.Purple, MakeBrush(AnnotationColor.Purple)),
        new("Orange", new AnnotationColor(224, 112, 24), MakeBrush(new AnnotationColor(224, 112, 24))),
        new("Yellow", AnnotationColor.Yellow, MakeBrush(AnnotationColor.Yellow)),
        new("Pink", AnnotationColor.Pink, MakeBrush(AnnotationColor.Pink)),
    };

    /// <summary>Colours offered when recolouring existing highlights and ink.</summary>
    public static readonly Swatch[] RecolorSwatches =
    {
        new("Yellow", AnnotationColor.Yellow, MakeBrush(AnnotationColor.Yellow)),
        new("Green", AnnotationColor.Green, MakeBrush(AnnotationColor.Green)),
        new("Red", AnnotationColor.Red, MakeBrush(AnnotationColor.Red)),
        new("Blue", AnnotationColor.Blue, MakeBrush(AnnotationColor.Blue)),
        new("Purple", AnnotationColor.Purple, MakeBrush(AnnotationColor.Purple)),
        new("Pink", AnnotationColor.Pink, MakeBrush(AnnotationColor.Pink)),
        new("Ink black", AnnotationColor.InkBlack, MakeBrush(AnnotationColor.InkBlack)),
        new("Blue ink", AnnotationColor.InkBlue, MakeBrush(AnnotationColor.InkBlue)),
        new("Red ink", AnnotationColor.InkRed, MakeBrush(AnnotationColor.InkRed)),
    };
}
