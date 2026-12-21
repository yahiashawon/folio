using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Ink;
using System.Windows.Media;
using PdfReader.App.Models;
using PdfReader.Core.Pdf;
using SymbolIcon = Wpf.Ui.Controls.SymbolIcon;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace PdfReader.App.Controls;

/// <summary>A choice made in the signature picker: an existing signature or a request to create a new one.</summary>
public sealed record SignaturePick(SignatureProfile? Profile, bool CreateNew);

// Dialogs added in 1.2: comment replies and Fill & Sign (signature pad, picker, manager).
public static partial class Dialogs
{
    // ------------------------------------------------------------------ comment reply

    public static FrameworkElement BuildReply(string title, string hint, Action<string?> submit)
    {
        var root = new StackPanel { MinWidth = 420 };
        root.Children.Add(Title(title));
        if (!string.IsNullOrWhiteSpace(hint)) root.Children.Add(Body(hint));
        var tb = new TextBox
        {
            Margin = new Thickness(0, 14, 0, 0),
            Height = 120,
            VerticalContentAlignment = VerticalAlignment.Top,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
        }.Style<TextBox>("MultilineInputBox");
        root.Children.Add(tb);
        var err = ErrorBanner("Write a reply first.");
        root.Children.Add(err);
        root.Children.Add(Body("Replies are saved as hidden comments: they appear under the comment in the Comments panel, not on the page. Press Ctrl+Enter to post.", 8));

        void TrySave()
        {
            if (string.IsNullOrWhiteSpace(tb.Text)) { ShowError(err, "Write a reply first."); tb.Focus(); return; }
            submit(tb.Text.Trim());
        }
        tb.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0) { TrySave(); e.Handled = true; }
        };
        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => submit(null)),
            Btn("Post reply", "PrimaryButton", TrySave)));
        FocusOnLoad(tb);
        return root;
    }

    // ------------------------------------------------------------------ signature pad

    private static readonly string[] ScriptFonts = { "Segoe Script", "Lucida Handwriting", "Ink Free", "Brush Script MT" };

    private static Color ToMediaColor(AnnotationColor c) => Color.FromRgb(c.R, c.G, c.B);

    /// <summary>
    /// Builds the draw-or-type signature dialog. On save it reports a new (not yet persisted)
    /// <see cref="SignatureProfile"/> through <paramref name="submit"/>; null means cancelled.
    /// </summary>
    public static FrameworkElement BuildSignaturePad(string title, string kind, string suggestedName,
        AnnotationColor initialColor, Action<SignatureProfile?> submit)
    {
        bool initials = string.Equals(kind, "Initials", StringComparison.OrdinalIgnoreCase);
        var root = new StackPanel { MinWidth = 530 };
        root.Children.Add(Title(title));
        root.Children.Add(Body(initials
            ? "Draw your initials or type them. They are saved on this computer only and placed as ink."
            : "Draw your signature with the mouse or pen, or type your name in a script style. Saved signatures stay on this computer and are placed as drawn ink — not a cryptographic digital signature."));

        var chosenColor = initialColor;
        bool typedMode = false;
        string chosenFont = ScriptFonts[0];

        TextBox typedBox = null!;
        Border err = null!;

        // Mode tabs
        var drawPanel = new StackPanel();
        var typedPanel = new StackPanel { Visibility = Visibility.Collapsed };
        var modeRow = new WrapPanel { Margin = new Thickness(0, 12, 0, 10) };
        modeRow.Children.Add(Pill("Draw", "sig-mode", true, () => SetMode(false)));
        modeRow.Children.Add(Pill("Type", "sig-mode", false, () => SetMode(true)));
        root.Children.Add(modeRow);

        // ---- Draw tab
        var ink = new InkCanvas
        {
            Width = 500,
            Height = 176,
            Background = Brushes.White,
            ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        var attrs = new DrawingAttributes
        {
            Color = ToMediaColor(chosenColor),
            Width = 3.0,
            Height = 3.0,
            FitToCurve = true,
            StylusTip = StylusTip.Ellipse,
        };
        ink.DefaultDrawingAttributes = attrs;
        var padBorder = new Border
        {
            Child = ink,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Left,
            ClipToBounds = true,
        };
        padBorder.SetResourceReference(Border.BorderBrushProperty, "App.Divider");
        padBorder.SetResourceReference(Border.BackgroundProperty, "App.ControlSubtle");
        drawPanel.Children.Add(padBorder);

        var drawTools = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var clearBtn = Btn("Clear", "SecondaryButton", () =>
        {
            ink.Strokes.Clear();
            ShowError(FindBanner(root)!, null);
        });
        clearBtn.Margin = new Thickness(0, 0, 8, 0);
        var undoBtn = Btn("Undo stroke", "SecondaryButton", () =>
        {
            if (ink.Strokes.Count > 0) ink.Strokes.RemoveAt(ink.Strokes.Count - 1);
        });
        undoBtn.Margin = new Thickness(0, 0, 0, 0);
        drawTools.Children.Add(clearBtn);
        drawTools.Children.Add(undoBtn);
        drawPanel.Children.Add(InlineLabelSpacer(drawTools, "Draw inside the white box using the mouse, pen or touch."));
        root.Children.Add(drawPanel);

        // ---- Type tab
        typedBox = new TextBox
        {
            Margin = new Thickness(0, 12, 0, 8),
            Height = 40,
            FontSize = 17,
            Padding = new Thickness(10, 0, 10, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
        }.Style<TextBox>("InputBox");
        typedBox.SetValue(TextBox.TextProperty, "");
        typedPanel.Children.Add(typedBox);

        var previewBorder = new Border
        {
            Height = 112,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
        };
        previewBorder.SetResourceReference(Border.BorderBrushProperty, "App.Divider");
        previewBorder.SetResourceReference(Border.BackgroundProperty, "App.ControlSubtle");
        var previewText = new TextBlock
        {
            FontSize = 52,
            FontFamily = new FontFamily(chosenFont),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Text = "",
        };
        previewText.SetResourceReference(TextBlock.ForegroundProperty, "App.TextTertiary");
        previewBorder.Child = previewText;
        typedPanel.Children.Add(previewBorder);

        var fontRow = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var font in ScriptFonts)
        {
            string f = font;
            var pill = Pill(font, "sig-font", font == chosenFont, () =>
            {
                chosenFont = f;
                previewText.FontFamily = new FontFamily(f);
                UpdateTypedPreview();
            });
            pill.FontSize = 11.5;
            fontRow.Children.Add(pill);
        }
        typedPanel.Children.Add(fontRow);
        root.Children.Add(typedPanel);

        void UpdateTypedPreview()
        {
            string t = typedBox.Text;
            previewText.Text = string.IsNullOrWhiteSpace(t) ? "Type your name above" : t;
            previewText.FontStyle = string.IsNullOrWhiteSpace(t) ? FontStyles.Italic : FontStyles.Normal;
            previewText.FontSize = string.IsNullOrWhiteSpace(t) ? 16 : 52;
        }
        typedBox.TextChanged += (_, _) => UpdateTypedPreview();
        UpdateTypedPreview();

        // ---- Colour row
        var colourRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        colourRow.Children.Add(InlineLabel("Ink colour"));
        void SyncInkColor()
        {
            ink.DefaultDrawingAttributes = new DrawingAttributes
            {
                Color = ToMediaColor(chosenColor),
                Width = 3.0,
                Height = 3.0,
                FitToCurve = true,
                StylusTip = StylusTip.Ellipse,
            };
            previewText.Foreground = new SolidColorBrush(ToMediaColor(chosenColor));
        }
        foreach (var (key, name, c) in SignatureColors.All)
        {
            var col = c;
            colourRow.Children.Add(Pill(name, "sig-color", col.R == chosenColor.R && col.G == chosenColor.G && col.B == chosenColor.B, () =>
            {
                chosenColor = col;
                SyncInkColor();
            }));
        }
        root.Children.Add(colourRow);
        SyncInkColor();

        err = ErrorBanner("Draw or type a signature first.");
        root.Children.Add(err);

        void SetMode(bool typed)
        {
            typedMode = typed;
            drawPanel.Visibility = typed ? Visibility.Collapsed : Visibility.Visible;
            typedPanel.Visibility = typed ? Visibility.Visible : Visibility.Collapsed;
            ShowError(err, null);
            if (typed) typedBox.Focus();
        }

        void TrySave()
        {
            List<List<PdfPoint>> raw = new();
            double rawWidth;
            string kindName;
            string name;
            if (typedMode)
            {
                string text = (typedBox.Text ?? "").Trim();
                if (string.IsNullOrWhiteSpace(text)) { ShowError(err, "Type a signature first."); typedBox.Focus(); return; }
                try { raw = TextToStrokes(text, chosenFont, 64.0); }
                catch { raw = new List<List<PdfPoint>>(); }
                if (raw.Count == 0) { ShowError(err, "That text could not be converted to a signature. Try another style or draw it instead."); return; }
                rawWidth = 3.6;
                kindName = initials ? "Initials" : "Typed";
                name = text.Length > 28 ? text[..28] : text;
            }
            else
            {
                foreach (var stroke in ink.Strokes)
                {
                    var pts = new List<PdfPoint>(stroke.StylusPoints.Count);
                    foreach (var sp in stroke.StylusPoints) pts.Add(new PdfPoint(sp.X, sp.Y));
                    if (pts.Count >= 2) raw.Add(pts);
                }
                if (raw.Count == 0) { ShowError(err, initials ? "Draw your initials in the box first." : "Draw your signature in the box first."); return; }
                rawWidth = 3.0;
                kindName = initials ? "Initials" : "Drawn";
                name = string.IsNullOrWhiteSpace(suggestedName) ? (initials ? "Initials" : "Signature") : suggestedName.Trim();
            }
            try
            {
                var profile = SignatureStore.Create(name, kindName, raw, rawWidth, chosenColor);
                submit(profile);
            }
            catch (PdfException pe)
            {
                ShowError(err, pe.Message);
            }
            catch (Exception ex)
            {
                ShowError(err, "The signature could not be created: " + ex.Message);
            }
        }

        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => submit(null)),
            Btn(initials ? "Save initials" : "Save signature", "PrimaryButton", TrySave, isDefault: true)));
        return root;
    }

    private static StackPanel InlineLabelSpacer(FrameworkElement element, string hint)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        row.Children.Add(element);
        var h = Hint(hint);
        h.Margin = new Thickness(12, 0, 0, 0);
        h.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(h);
        return row;
    }

    /// <summary>Converts text rendered in a script font into flattened polylines usable as ink strokes.</summary>
    public static List<List<PdfPoint>> TextToStrokes(string text, string fontFamily, double fontSize)
    {
        var strokes = new List<List<PdfPoint>>();
        if (string.IsNullOrWhiteSpace(text)) return strokes;
        var typeface = new Typeface(new FontFamily(fontFamily), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, fontSize, Brushes.Black, 1.0);
        var geo = ft.BuildGeometry(new Point(0, 0));
        if (geo is null) return strokes;
        var path = geo.GetFlattenedPathGeometry(0.4, ToleranceType.Absolute);
        foreach (var fig in path.Figures)
        {
            var pts = new List<PdfPoint>();
            double curX = fig.StartPoint.X, curY = fig.StartPoint.Y;
            void Add(double x, double y)
            {
                if (pts.Count == 0 || Math.Abs(pts[^1].X - x) > 0.02 || Math.Abs(pts[^1].Y - y) > 0.02)
                    pts.Add(new PdfPoint(x, y));
            }
            Add(curX, curY);
            void SampleBezier(double x1, double y1, double x2, double y2, double x3, double y3)
            {
                const int steps = 8;
                double sx = curX, sy = curY;
                for (int i = 1; i <= steps; i++)
                {
                    double t = i / (double)steps, u = 1 - t;
                    double x = u * u * u * sx + 3 * u * u * t * x1 + 3 * u * t * t * x2 + t * t * t * x3;
                    double y = u * u * u * sy + 3 * u * u * t * y1 + 3 * u * t * t * y2 + t * t * t * y3;
                    Add(x, y);
                }
                curX = x3; curY = y3;
            }
            void SampleQuad(double x1, double y1, double x2, double y2)
            {
                const int steps = 6;
                double sx = curX, sy = curY;
                for (int i = 1; i <= steps; i++)
                {
                    double t = i / (double)steps, u = 1 - t;
                    double x = u * u * sx + 2 * u * t * x1 + t * t * x2;
                    double y = u * u * sy + 2 * u * t * y1 + t * t * y2;
                    Add(x, y);
                }
                curX = x2; curY = y2;
            }
            foreach (var seg in fig.Segments)
            {
                switch (seg)
                {
                    case LineSegment ls:
                        Add(ls.Point.X, ls.Point.Y); curX = ls.Point.X; curY = ls.Point.Y; break;
                    case PolyLineSegment pls:
                        foreach (var p in pls.Points) { Add(p.X, p.Y); curX = p.X; curY = p.Y; }
                        break;
                    case BezierSegment bs:
                        SampleBezier(bs.Point1.X, bs.Point1.Y, bs.Point2.X, bs.Point2.Y, bs.Point3.X, bs.Point3.Y); break;
                    case PolyBezierSegment pbs:
                        for (int i = 0; i + 2 < pbs.Points.Count; i += 3)
                            SampleBezier(pbs.Points[i].X, pbs.Points[i].Y, pbs.Points[i + 1].X, pbs.Points[i + 1].Y, pbs.Points[i + 2].X, pbs.Points[i + 2].Y);
                        break;
                    case QuadraticBezierSegment qs:
                        SampleQuad(qs.Point1.X, qs.Point1.Y, qs.Point2.X, qs.Point2.Y); break;
                    case PolyQuadraticBezierSegment pqs:
                        for (int i = 0; i + 1 < pqs.Points.Count; i += 2)
                            SampleQuad(pqs.Points[i].X, pqs.Points[i].Y, pqs.Points[i + 1].X, pqs.Points[i + 1].Y);
                        break;
                    case ArcSegment arc:
                        Add(arc.Point.X, arc.Point.Y); curX = arc.Point.X; curY = arc.Point.Y; break;
                }
            }
            if (fig.IsClosed && pts.Count >= 2)
            {
                // Close the contour back to the start point.
                Add(fig.StartPoint.X, fig.StartPoint.Y);
            }
            if (pts.Count >= 2) strokes.Add(pts);
        }
        return strokes;
    }

    // ------------------------------------------------------------------ signature picker / manager

    /// <summary>Lets the user pick a saved signature (or ask to create a new one). Returns null when cancelled.</summary>
    public static FrameworkElement BuildSignaturePicker(IReadOnlyList<SignatureProfile> profiles, bool allowNew, string? hint, Action<SignaturePick?> submit,
        string title = "Choose a signature", string newLabel = "Create a signature")
    {
        var root = new StackPanel { MinWidth = 430 };
        root.Children.Add(Title(title));
        root.Children.Add(Body(hint ?? (profiles.Count == 0
            ? "No signatures are saved on this computer yet. Create one to place it on the page or in a signature field."
            : "Pick the signature or mark to place. Saved signatures stay on this computer.")));

        if (profiles.Count > 0)
        {
            var list = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
            var scroll = new ScrollViewer
            {
                MaxHeight = 330,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = list,
                Focusable = false,
            };
            foreach (var p in profiles)
            {
                var profile = p;
                var row = new Grid { Margin = new Thickness(0, 0, 0, 7) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var preview = new SignaturePreview(profile) { Width = 160, Height = 46, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(new TextBlock { Text = profile.Name, FontSize = 13.5, FontWeight = FontWeights.SemiBold });
                var meta = Hint(SignatureStore.Describe(profile));
                meta.Margin = new Thickness(0, 2, 0, 0);
                info.Children.Add(meta);
                var left = new StackPanel { Orientation = Orientation.Horizontal };
                left.Children.Add(preview);
                left.Children.Add(info);
                var pick = Btn("Use", "SecondaryButton", () => submit(new SignaturePick(profile, false)), minWidth: 68);
                pick.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(left, 0);
                Grid.SetColumn(pick, 1);
                row.Children.Add(left);
                row.Children.Add(pick);
                list.Children.Add(row);
            }
            root.Children.Add(scroll);
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        if (allowNew)
        {
            var newBtn = Btn(newLabel, profiles.Count == 0 ? "PrimaryButton" : "SecondaryButton",
                () => submit(new SignaturePick(null, true)), isDefault: profiles.Count == 0);
            newBtn.Margin = new Thickness(0, 0, 8, 0);
            buttons.Children.Add(newBtn);
        }
        var cancel = Btn("Cancel", "SecondaryButton", () => submit(null), isDefault: profiles.Count == 0 && !allowNew);
        buttons.Children.Add(cancel);
        root.Children.Add(buttons);
        return root;
    }

    /// <summary>Lists saved signatures with a delete action per row. Reports the id to delete, or null to close.</summary>
    public static FrameworkElement BuildSignatureManager(IReadOnlyList<SignatureProfile> profiles, Action<string?> submit)
    {
        var root = new StackPanel { MinWidth = 430 };
        root.Children.Add(Title("Manage signatures"));
        root.Children.Add(Body(profiles.Count == 0
            ? "No signatures are saved on this computer."
            : "Signatures are stored only on this computer in %LocalAppData%\\Folio\\signatures.json. Deleting one does not change signatures already placed in documents."));

        var list = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        foreach (var p in profiles)
        {
            var profile = p;
            var row = new Grid { Margin = new Thickness(0, 0, 0, 7) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel { Orientation = Orientation.Horizontal };
            left.Children.Add(new SignaturePreview(profile) { Width = 150, Height = 44, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center });
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock { Text = profile.Name, FontSize = 13.5, FontWeight = FontWeights.SemiBold });
            var meta = Hint(SignatureStore.Describe(profile));
            meta.Margin = new Thickness(0, 2, 0, 0);
            info.Children.Add(meta);
            left.Children.Add(info);
            var del = Btn("Delete", "SecondaryButton", () => submit(profile.Id));
            del.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(left, 0);
            Grid.SetColumn(del, 1);
            row.Children.Add(left);
            row.Children.Add(del);
            list.Children.Add(row);
        }
        if (profiles.Count > 0)
        {
            root.Children.Add(new ScrollViewer
            {
                MaxHeight = 330,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = list,
                Focusable = false,
            });
        }
        root.Children.Add(ButtonRow(Btn("Close", "PrimaryButton", () => submit(null), isDefault: true)));
        return root;
    }

    /// <summary>Draws a saved signature's ink strokes scaled to fit the element, for pickers and previews.</summary>
    private sealed class SignaturePreview : FrameworkElement
    {
        private readonly SignatureProfile _profile;

        public SignaturePreview(SignatureProfile profile)
        {
            _profile = profile;
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 4 || h < 4 || _profile.Strokes.Count == 0) return;
            double aspect = Math.Max(0.1, _profile.Aspect);
            double pad = 4;
            double drawH = h - 2 * pad, drawW = w - 2 * pad;
            double scale = Math.Min(drawH, drawW / aspect);
            double boxW = scale * aspect, ox = (w - boxW) / 2, oy = (h - scale) / 2;
            var c = _profile.Color;
            double penW = Math.Clamp(_profile.Weight * scale, 1.0, 7.0);
            var pen = new Pen(new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B)), penW)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round,
            };
            pen.Freeze();
            foreach (var stroke in _profile.Strokes)
            {
                if (stroke.Count < 2) continue;
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    ctx.BeginFigure(new Point(ox + stroke[0].X / aspect * boxW, oy + stroke[0].Y * scale), false, false);
                    for (int i = 1; i < stroke.Count; i++)
                        ctx.LineTo(new Point(ox + stroke[i].X / aspect * boxW, oy + stroke[i].Y * scale), true, true);
                }
                geo.Freeze();
                dc.DrawGeometry(null, pen, geo);
            }
        }
    }
}
