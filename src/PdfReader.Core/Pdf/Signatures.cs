using System.Globalization;
using System.IO;
using System.Text.Json;

namespace PdfReader.Core.Pdf;

/// <summary>The ink colours offered for signatures, initials and sign marks.</summary>
public static class SignatureColors
{
    public static readonly AnnotationColor Black = AnnotationColor.InkBlack;
    public static readonly AnnotationColor Blue = new(22, 66, 170);
    public static readonly AnnotationColor Red = new(190, 36, 44);

    public static readonly IReadOnlyList<(string Key, string Name, AnnotationColor Color)> All = new[]
    {
        ("Black", "Black", Black),
        ("Blue", "Blue", Blue),
        ("Red", "Red", Red),
    };

    public static string KeyOf(AnnotationColor color)
    {
        if (color.R == Blue.R && color.G == Blue.G && color.B == Blue.B) return "Blue";
        if (color.R == Red.R && color.G == Red.G && color.B == Red.B) return "Red";
        return "Black";
    }

    public static AnnotationColor FromKey(string? key) => key switch
    {
        "Blue" => Blue,
        "Red" => Red,
        _ => Black,
    };
}

/// <summary>
/// A saved signature, initials or sign mark. Strokes are normalized vectors in a box whose height is 1
/// and whose width is <see cref="Aspect"/>; X and Y both grow down/right. The stored signature is only
/// used to draw ink annotations — it is not a cryptographic digital signature.
/// </summary>
public sealed class SignatureProfile
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Drawn, Typed, Initials or Symbol.</summary>
    public string Kind { get; set; } = "Drawn";
    /// <summary>Width divided by height of the signature box.</summary>
    public double Aspect { get; set; } = 2.6;
    /// <summary>Stroke width divided by the box height.</summary>
    public double Weight { get; set; } = 0.04;
    /// <summary>Black, Blue or Red.</summary>
    public string ColorKey { get; set; } = "Black";
    public List<List<PdfPoint>> Strokes { get; set; } = new();

    public AnnotationColor Color => SignatureColors.FromKey(ColorKey);
}

/// <summary>Built-in sign marks (tick, cross and dot) drawn as ink.</summary>
public static class SignatureShapes
{
    private static SignatureProfile Make(string name, string colorKey, double aspect, double weight, params PdfPoint[][] strokes)
        => new()
        {
            Id = "mark-" + name.ToLowerInvariant(),
            Name = name,
            Kind = "Symbol",
            Aspect = aspect,
            Weight = weight,
            ColorKey = colorKey,
            Strokes = strokes.Select(s => s.ToList()).ToList(),
        };

    public static SignatureProfile Check(AnnotationColor color)
    {
        string key = SignatureColors.KeyOf(color);
        return Make("Check mark", key, 1.0, 0.14,
            new[] { new PdfPoint(0.08, 0.52), new PdfPoint(0.36, 0.84), new PdfPoint(0.92, 0.12) });
    }

    public static SignatureProfile Cross(AnnotationColor color)
    {
        string key = SignatureColors.KeyOf(color);
        return Make("Cross", key, 1.0, 0.14,
            new[] { new PdfPoint(0.12, 0.12), new PdfPoint(0.88, 0.88) },
            new[] { new PdfPoint(0.88, 0.12), new PdfPoint(0.12, 0.88) });
    }

    public static SignatureProfile Dot(AnnotationColor color)
    {
        string key = SignatureColors.KeyOf(color);
        return Make("Dot", key, 0.42, 0.34,
            new[] { new PdfPoint(0.16, 0.5), new PdfPoint(0.26, 0.5) });
    }
}

/// <summary>Turns raw DIP strokes into normalized signature strokes (or back into a page rectangle).</summary>
public static class SignatureGeometry
{
    /// <summary>
    /// Normalizes raw strokes (any consistent unit; y down) to the profile box. The ink bounding box is
    /// scaled so its height is 1 and its width is returned as <paramref name="aspect"/>, with a small margin.
    /// </summary>
    public static bool TryNormalize(IReadOnlyList<IReadOnlyList<PdfPoint>> raw, double rawStrokeWidth,
        out List<List<PdfPoint>> strokes, out double aspect, out double weight, double margin = 0.05)
    {
        strokes = new List<List<PdfPoint>>();
        aspect = 1.0;
        weight = 0.04;
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        int count = 0;
        foreach (var s in raw)
        {
            if (s.Count == 0) continue;
            foreach (var p in s)
            {
                if (double.IsNaN(p.X) || double.IsNaN(p.Y) || double.IsInfinity(p.X) || double.IsInfinity(p.Y)) continue;
                minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X);
                minY = Math.Min(minY, p.Y); maxY = Math.Max(maxY, p.Y);
                count++;
            }
        }
        if (count < 2) return false;
        double w = maxX - minX, h = maxY - minY;
        if (Math.Max(w, h * 0.6) < 2.0) return false;
        // Very flat marks (a single dash) still need a usable height.
        h = Math.Max(h, Math.Max(4.0, rawStrokeWidth));
        double pad = Math.Clamp(margin, 0.0, 0.25);
        double usableW = Math.Max(0.01, 1 - 2 * pad);
        double usableH = Math.Max(0.01, 1 - 2 * pad);
        double scaledW = (w / h) * usableH;
        double boxW = Math.Max(0.08, scaledW + 2 * pad);
        foreach (var s in raw)
        {
            var list = new List<PdfPoint>(s.Count);
            foreach (var p in s)
            {
                if (double.IsNaN(p.X) || double.IsNaN(p.Y) || double.IsInfinity(p.X) || double.IsInfinity(p.Y)) continue;
                double nx = pad + (p.X - minX) / h * usableH;
                double ny = pad + (p.Y - minY) / h * usableH;
                if (list.Count > 0)
                {
                    var prev = list[^1];
                    if (Math.Abs(prev.X - nx) < 0.004 && Math.Abs(prev.Y - ny) < 0.004) continue;
                }
                list.Add(new PdfPoint(Math.Round(nx, 4), Math.Round(ny, 4)));
            }
            if (list.Count >= 2) strokes.Add(list);
        }
        if (strokes.Count == 0) return false;
        aspect = Math.Clamp(boxW, 0.25, 12.0);
        weight = Math.Clamp(rawStrokeWidth / h, 0.02, 0.2);
        return true;
    }

    /// <summary>Maps profile strokes into a page-space rectangle.</summary>
    public static List<List<PdfPoint>> Place(SignatureProfile profile, PdfRect rect)
    {
        double aspect = Math.Max(0.05, profile.Aspect);
        var result = new List<List<PdfPoint>>(profile.Strokes.Count);
        foreach (var s in profile.Strokes)
        {
            var list = new List<PdfPoint>(s.Count);
            foreach (var p in s)
                list.Add(new PdfPoint(rect.X + p.X / aspect * rect.Width, rect.Y + p.Y * rect.Height));
            if (list.Count >= 2) result.Add(list);
        }
        return result;
    }

    /// <summary>Fits a profile of the given aspect inside a widget rectangle (centred, keeping its proportions).</summary>
    public static PdfRect FitInside(double aspect, PdfRect bounds, double paddingFraction = 0.06)
    {
        aspect = Math.Clamp(aspect, 0.1, 16.0);
        double pad = Math.Min(bounds.Width, bounds.Height) * Math.Clamp(paddingFraction, 0, 0.3);
        double availW = Math.Max(4, bounds.Width - 2 * pad), availH = Math.Max(4, bounds.Height - 2 * pad);
        double h = availH, w = h * aspect;
        if (w > availW) { w = availW; h = w / aspect; }
        return new PdfRect(bounds.X + (bounds.Width - w) / 2, bounds.Y + (bounds.Height - h) / 2, w, h);
    }
}

/// <summary>Persists saved signatures locally in %LocalAppData%\Folio\signatures.json (never uploaded).</summary>
public static class SignatureStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Folio", "signatures.json");

    public static List<SignatureProfile> Load(string? path = null)
    {
        string file = path ?? DefaultPath;
        try
        {
            if (!File.Exists(file)) return new List<SignatureProfile>();
            var list = JsonSerializer.Deserialize<List<SignatureProfile>>(File.ReadAllText(file), JsonOptions) ?? new();
            var clean = new List<SignatureProfile>();
            foreach (var p in list)
            {
                if (p is null || string.IsNullOrWhiteSpace(p.Id)) continue;
                p.Name = string.IsNullOrWhiteSpace(p.Name) ? "Signature" : p.Name.Trim();
                p.Kind = string.IsNullOrWhiteSpace(p.Kind) ? "Drawn" : p.Kind;
                p.ColorKey = SignatureColors.KeyOf(SignatureColors.FromKey(p.ColorKey));
                p.Aspect = double.IsFinite(p.Aspect) ? Math.Clamp(p.Aspect, 0.2, 12) : 2.6;
                p.Weight = double.IsFinite(p.Weight) ? Math.Clamp(p.Weight, 0.02, 0.2) : 0.04;
                p.Strokes = (p.Strokes ?? new()).Where(s => s is { Count: >= 2 }).Select(s => s.Select(pt => new PdfPoint(pt.X, pt.Y)).ToList()).ToList();
                if (p.Strokes.Count == 0) continue;
                clean.Add(p);
            }
            return clean;
        }
        catch
        {
            return new List<SignatureProfile>();
        }
    }

    public static void Save(IEnumerable<SignatureProfile> profiles, string? path = null)
    {
        string file = path ?? DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var json = JsonSerializer.Serialize(profiles.ToList(), JsonOptions);
        string temp = file + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, file, overwrite: true);
    }

    public static SignatureProfile Create(string name, string kind, IReadOnlyList<IReadOnlyList<PdfPoint>> rawStrokes,
        double rawStrokeWidth, AnnotationColor color)
    {
        if (!SignatureGeometry.TryNormalize(rawStrokes, rawStrokeWidth, out var strokes, out double aspect, out double weight))
            throw new PdfException("Draw or type a signature first.");
        return new SignatureProfile
        {
            Id = "sig-" + Guid.NewGuid().ToString("N")[..12],
            Name = string.IsNullOrWhiteSpace(name) ? "Signature" : name.Trim(),
            Kind = string.IsNullOrWhiteSpace(kind) ? "Drawn" : kind,
            Aspect = aspect,
            Weight = weight,
            ColorKey = SignatureColors.KeyOf(color),
            Strokes = strokes,
        };
    }

    public static string Describe(SignatureProfile p)
    {
        string kind = p.Kind switch { "Typed" => "Typed", "Initials" => "Initials", "Symbol" => "Mark", _ => "Drawn" };
        string color = SignatureColors.FromKey(p.ColorKey) switch
        {
            var c when c.R == SignatureColors.Blue.R && c.G == SignatureColors.Blue.G => "Blue",
            var c when c.R == SignatureColors.Red.R && c.G == SignatureColors.Red.G => "Red",
            _ => "Black",
        };
        return string.Create(CultureInfo.InvariantCulture, $"{kind} · {color}");
    }
}
