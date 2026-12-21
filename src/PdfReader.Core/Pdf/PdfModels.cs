using System.Globalization;

namespace PdfReader.Core.Pdf;

/// <summary>Error surfaced by the PDF engine.</summary>
public class PdfException : Exception
{
    public uint ErrorCode { get; }
    public PdfException(string message, uint errorCode = 0, Exception? inner = null) : base(message, inner) => ErrorCode = errorCode;
}

/// <summary>The document requires a password (or the supplied password was wrong).</summary>
public sealed class PdfPasswordException : PdfException
{
    /// <summary>True when a password was supplied and rejected; false when a password is required.</summary>
    public bool WasIncorrect { get; }
    public PdfPasswordException(bool wasIncorrect)
        : base(wasIncorrect ? "Incorrect password. Please try again." : "This document is password-protected.")
        => WasIncorrect = wasIncorrect;
}

/// <summary>Axis-aligned rectangle in normalized page space: origin top-left, Y grows downward, units are points (1/72 inch).</summary>
public readonly record struct PdfRect(double X, double Y, double Width, double Height)
{
    public double Left => X;
    public double Top => Y;
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public bool IsEmpty => Width <= 0.0001 || Height <= 0.0001;

    public static PdfRect FromEdges(double left, double top, double right, double bottom)
        => new(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));

    public static PdfRect FromPoints(double x1, double y1, double x2, double y2)
        => new(Math.Min(x1, x2), Math.Min(y1, y2), Math.Abs(x2 - x1), Math.Abs(y2 - y1));

    public PdfRect Inflate(double dx, double dy) => new(X - dx, Y - dy, Width + 2 * dx, Height + 2 * dy);
    public PdfRect Inflate(double d) => Inflate(d, d);
    public bool Contains(double x, double y) => x >= X && x <= X + Width && y >= Y && y <= Y + Height;
    public bool Intersects(PdfRect o) => o.X < X + Width && o.X + o.Width > X && o.Y < Y + Height && o.Y + o.Height > Y;
    public PdfRect Intersect(PdfRect o)
    {
        double l = Math.Max(X, o.X), t = Math.Max(Y, o.Y), r = Math.Min(X + Width, o.X + o.Width), b = Math.Min(Y + Height, o.Y + o.Height);
        return FromEdges(l, t, r, b);
    }
    public PdfRect Union(PdfRect o)
    {
        if (IsEmpty) return o;
        if (o.IsEmpty) return this;
        double l = Math.Min(X, o.X), t = Math.Min(Y, o.Y), r = Math.Max(X + Width, o.X + o.Width), b = Math.Max(Y + Height, o.Y + o.Height);
        return FromEdges(l, t, r, b);
    }
}

public readonly record struct PdfPoint(double X, double Y);

public sealed record PageInfo(int Index, double Width, double Height, string Label)
{
    public string SizeLabel
    {
        get
        {
            // Width/Height are in points; convert to mm for a friendly label.
            double wmm = Width * 25.4 / 72.0, hmm = Height * 25.4 / 72.0;
            double a = Math.Min(wmm, hmm), b = Math.Max(wmm, hmm);
            string name = "Custom";
            if (Math.Abs(a - 210) < 2 && Math.Abs(b - 297) < 2) name = "A4";
            else if (Math.Abs(a - 297) < 2 && Math.Abs(b - 420) < 2) name = "A3";
            else if (Math.Abs(a - 148) < 2 && Math.Abs(b - 210) < 2) name = "A5";
            else if (Math.Abs(a - 215.9) < 2 && Math.Abs(b - 279.4) < 2) name = "Letter";
            else if (Math.Abs(a - 215.9) < 2 && Math.Abs(b - 355.6) < 2) name = "Legal";
            return $"{name} · {wmm:0} × {hmm:0} mm";
        }
    }
}

public sealed record DocumentMetadata(
    string Title, string Author, string Subject, string Keywords,
    string Creator, string Producer, string CreationDate, string ModificationDate);

public sealed record DocumentInfo(
    long Id,
    string FilePath,
    string FileName,
    int PageCount,
    IReadOnlyList<PageInfo> Pages,
    DocumentMetadata Metadata,
    uint Permissions,
    uint UserPermissions,
    bool IsEncrypted,
    int SecurityRevision,
    int FileVersion,
    int FormType,
    bool IsTagged,
    string Language,
    long FileSize)
{
    public const uint PermPrint = 1u << 2;
    public const uint PermModify = 1u << 3;
    public const uint PermCopy = 1u << 4;
    public const uint PermAnnotate = 1u << 5;
    public const uint PermFillForms = 1u << 6;
    public const uint PermAccessibility = 1u << 7;
    public const uint PermAssemble = 1u << 8;
    public const uint PermHighQualityPrint = 1u << 9;

    private bool Has(uint bit) => (Permissions & bit) != 0;
    public bool CanPrint => Has(PermPrint);
    public bool CanModify => Has(PermModify);
    public bool CanCopy => Has(PermCopy);
    public bool CanAnnotate => Has(PermAnnotate);
    public bool CanFillForms => Has(PermFillForms);
    public bool CanAssemble => Has(PermAssemble);
    /// <summary>True when an encrypted document is open with owner privileges (all permission bits granted).</summary>
    public bool IsOwnerUnlocked => IsEncrypted && (Permissions & 0xFFFFFC00u) == 0xFFFFFC00u;

    public bool IsRestricted => (UserPermissions & 0xFFFFFC00u) != 0xFFFFFC00u;
}

/// <summary>Rendered pixels (BGRx, 32 bits per pixel, top-down) for a page region.</summary>
public sealed record TileBitmap(int X, int Y, int Width, int Height, byte[] Pixels);

public readonly record struct PageChar(int Unicode, double Left, double Top, double Right, double Bottom, double FontSize)
{
    public double Width => Right - Left;
    public double Height => Bottom - Top;
    public bool IsWhitespace => Unicode == ' ' || Unicode == '\t' || Unicode == '\r' || Unicode == '\n' || Unicode == '\u00A0';
    public bool IsLineBreak => Unicode == '\r' || Unicode == '\n';
    public string AsString() => Unicode <= 0 ? string.Empty : char.ConvertFromUtf32(Unicode);
}

public sealed class PageText
{
    public int PageIndex { get; init; }
    public double PageWidth { get; init; }
    public double PageHeight { get; init; }
    public required PageChar[] Chars { get; init; }
    public required string Text { get; init; }
    public bool IsEmpty => Chars.Length == 0;
}

public sealed record LinkInfo(PdfRect Rect, int DestPage, double? DestX, double? DestY, double? Zoom, string? Uri);

public sealed class OutlineNode
{
    public string Title { get; set; } = "";
    public int PageIndex { get; set; } = -1;
    public double? DestX { get; set; }
    public double? DestY { get; set; }
    public double? Zoom { get; set; }
    public string? Uri { get; set; }
    public bool IsBold { get; set; }
    public bool IsItalic { get; set; }
    public List<OutlineNode> Children { get; } = new();
}

public sealed record AnnotationInfo(
    int Index, int Subtype, PdfRect Rect, byte R, byte G, byte B, byte A,
    string Contents, string Author, string Subject, string Name, float BorderWidth, string Ref = "",
    string ParentRef = "", string State = "", string StateModel = "", DateTimeOffset? Modified = null, int Flags = 0)
{
    public bool IsMarkup => Subtype is 9 or 10 or 11 or 12;
    public bool IsStamp => Subtype is 3 or 15 && string.Equals(Subject, "Stamp", StringComparison.OrdinalIgnoreCase);
    /// <summary>A hidden comment reply created by Folio; it belongs to the annotation named by <see cref="ParentRef"/>.</summary>
    public bool IsReply => string.Equals(Subject, "Reply", StringComparison.OrdinalIgnoreCase);
    /// <summary>A signature image placed by Fill &amp; Sign (visual only, not a digital certificate).</summary>
    public bool IsSignature => Subtype == 15 && string.Equals(Subject, "Signature", StringComparison.OrdinalIgnoreCase);
    public bool HasState => !string.IsNullOrEmpty(State) && !string.Equals(State, "None", StringComparison.OrdinalIgnoreCase);
    public string ReviewState => HasState ? State : "None";
    /// <summary>The status model: Review for Accepted/Rejected/Completed/Cancelled, Marked when unset.</summary>
    public string ReviewModel => HasState ? "Review" : "Marked";
    /// <summary>Whether this annotation shows up as an entry in the Comments list.</summary>
    public bool IsCommentEntry => Subtype is 1 or 3 or 9 or 10 or 11 or 12 or 15 && !IsReply && !IsSignature && (!IsStamp || Subtype == 3);
}

public sealed record AnnotationColor(byte R, byte G, byte B)
{
    public static readonly AnnotationColor Yellow = new(255, 212, 0);
    public static readonly AnnotationColor Green = new(84, 200, 96);
    public static readonly AnnotationColor Red = new(255, 82, 82);
    public static readonly AnnotationColor Blue = new(54, 148, 255);
    public static readonly AnnotationColor Purple = new(170, 110, 255);
    public static readonly AnnotationColor Pink = new(255, 105, 180);
    public static readonly AnnotationColor InkBlack = new(24, 24, 28);
    public static readonly AnnotationColor InkBlue = new(24, 90, 220);
    public static readonly AnnotationColor InkRed = new(220, 48, 48);
}

/// <summary>Values of FPDFAnnot_GetFormFieldType.</summary>
public static class FormFieldType
{
    public const int Unknown = 0;
    public const int PushButton = 1;
    public const int CheckBox = 2;
    public const int RadioButton = 3;
    public const int ComboBox = 4;
    public const int ListBox = 5;
    public const int TextField = 6;
    public const int Signature = 7;
}

public sealed record FormFieldOption(int Index, string Label, bool Selected);

/// <summary>An embedded file (attachment) stored in the PDF's embedded-files name tree.</summary>
public sealed record AttachmentInfo(int Index, string Name, long Size, string Description, string MimeType)
{
    public string SizeLabel => Size < 1024 ? $"{Size} B" : Size < 1024 * 1024 ? $"{Size / 1024.0:0.0} KB" : $"{Size / (1024.0 * 1024.0):0.0} MB";
}

/// <summary>Description of an interactive AcroForm widget field on a page.</summary>
public sealed record FormFieldInfo(
    int AnnotationIndex, int FieldType, int Flags, string Name, string Value, bool IsChecked,
    IReadOnlyList<FormFieldOption> Options)
{
    public bool IsReadOnly => (Flags & (1 << 0)) != 0;
    public bool IsRequired => (Flags & (1 << 1)) != 0;
    public bool IsMultiline => (Flags & (1 << 12)) != 0;
    public bool IsPassword => (Flags & (1 << 13)) != 0;
    public bool IsEditableCombo => (Flags & (1 << 18)) != 0;
    public bool IsMultiSelect => (Flags & (1 << 21)) != 0;
    public bool IsButton => FieldType is FormFieldType.CheckBox or FormFieldType.RadioButton;
    public bool IsChoice => FieldType is FormFieldType.ComboBox or FormFieldType.ListBox;
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? "Form field" : Name;
}
