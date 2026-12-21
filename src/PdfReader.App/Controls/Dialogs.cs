using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using PdfReader.App.Models;
using PdfReader.App.Services;
using PdfReader.Core.Pdf;
using SymbolIcon = Wpf.Ui.Controls.SymbolIcon;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace PdfReader.App.Controls;

/// <summary>Builders for the in-window modal dialogs. Every dialog reports its result through a callback.</summary>
public static partial class Dialogs
{
    // ------------------------------------------------------------------ small element helpers

    public static T Style<T>(this T element, string key) where T : FrameworkElement
    {
        element.SetResourceReference(FrameworkElement.StyleProperty, key);
        return element;
    }

    private static TextBlock Title(string text)
    {
        var tb = new TextBlock { Text = text };
        tb.SetResourceReference(FrameworkElement.StyleProperty, "DialogTitleText");
        return tb;
    }

    private static TextBlock Body(string text, double top = 8)
    {
        var tb = new TextBlock { Text = text, Margin = new Thickness(0, top, 0, 0) };
        tb.SetResourceReference(FrameworkElement.StyleProperty, "DialogBodyText");
        return tb;
    }

    private static TextBlock SectionHeader(string text, double top = 0)
    {
        var tb = new TextBlock { Text = text, Margin = new Thickness(0, top, 0, 10) };
        tb.SetResourceReference(FrameworkElement.StyleProperty, "DialogSectionHeader");
        return tb;
    }

    private static TextBlock Label(string text, double top = 0)
    {
        var tb = new TextBlock { Text = text, Margin = new Thickness(0, top, 0, 6) };
        tb.SetResourceReference(FrameworkElement.StyleProperty, "DialogLabelText");
        return tb;
    }

    private static Button Btn(string text, string styleKey, Action onClick, bool isDefault = false, double? minWidth = null)
    {
        var b = new Button { Content = text, IsDefault = isDefault, Margin = new Thickness(8, 0, 0, 0) };
        b.SetResourceReference(FrameworkElement.StyleProperty, styleKey);
        if (minWidth is not null) b.MinWidth = minWidth.Value;
        b.Click += (_, _) => onClick();
        return b;
    }

    private static StackPanel ButtonRow(params UIElement[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 24, 0, 0) };
        foreach (var c in children) row.Children.Add(c);
        return row;
    }

    private static Border ErrorBanner(string message)
    {
        var tb = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "App.Danger");
        var icon = new SymbolIcon { Symbol = SymbolRegular.Warning20, FontSize = 16, Margin = new Thickness(0, 1, 8, 0), VerticalAlignment = VerticalAlignment.Top };
        icon.SetResourceReference(SymbolIcon.ForegroundProperty, "App.Danger");
        var row = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(tb);
        var b = new Border
        {
            Child = row,
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 12, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        b.SetResourceReference(Border.BackgroundProperty, "App.DangerBannerBackground");
        b.SetResourceReference(Border.BorderBrushProperty, "App.DangerBannerBorder");
        b.BorderThickness = new Thickness(1);
        b.Tag = tb;
        return b;
    }

    private static void ShowError(Border banner, string? message)
    {
        if (banner.Tag is TextBlock tb) tb.Text = message ?? "";
        banner.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private static Border? FindBanner(DependencyObject root)
    {
        // The error banner is tagged with its inner TextBlock; helpers create at most one per dialog.
        return FindTagged<Border>(root);
    }

    private static T? FindTagged<T>(DependencyObject root) where T : FrameworkElement
    {
        if (root is T t && t.Tag is TextBlock) return t;
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var found = FindTagged<T>(VisualTreeHelper.GetChild(root, i));
            if (found is not null) return found;
        }
        // Content elements not yet realized are reachable through logical children.
        if (root is ContentControl cc && cc.Content is DependencyObject co) { var f = FindTagged<T>(co); if (f is not null) return f; }
        if (root is Panel p) { foreach (var c in p.Children) if (c is DependencyObject d) { var f = FindTagged<T>(d); if (f is not null) return f; } }
        if (root is Border b && b.Child is DependencyObject bc) { var f = FindTagged<T>(bc); if (f is not null) return f; }
        if (root is Decorator dec && dec.Child is DependencyObject dc) { var f = FindTagged<T>(dc); if (f is not null) return f; }
        return null;
    }

    private static void FocusOnLoad(Control control)
    {
        control.Loaded += (_, _) =>
        {
            control.Focus();
            if (control is TextBox tb) { tb.CaretIndex = tb.Text.Length; }
        };
    }

    private static Border Card(UIElement child)
    {
        var b = new Border { Child = child, CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 0, 0, 8) };
        b.SetResourceReference(Border.BackgroundProperty, "App.CardBackground");
        b.SetResourceReference(Border.BorderBrushProperty, "App.CardBorder");
        b.BorderThickness = new Thickness(1);
        return b;
    }

    // ------------------------------------------------------------------ password

    public static FrameworkElement BuildPassword(string fileName, string? message, Action<string?> submit)
    {
        var root = new StackPanel { MinWidth = 380 };
        root.Children.Add(Title("Enter password"));
        root.Children.Add(Body(string.IsNullOrEmpty(message)
            ? $"“{fileName}” is protected. Enter its password to open it."
            : message));
        var pwd = new PasswordBox { Margin = new Thickness(0, 16, 0, 0) }.Style<PasswordBox>("PasswordInputBox");
        root.Children.Add(pwd);
        var err = ErrorBanner("Enter the password to continue.");
        root.Children.Add(err);

        void TrySubmit()
        {
            if (string.IsNullOrEmpty(pwd.Password)) { err.Visibility = Visibility.Visible; return; }
            submit(pwd.Password);
        }
        pwd.KeyDown += (_, e) => { if (e.Key == Key.Enter) { TrySubmit(); e.Handled = true; } };
        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => submit(null)),
            Btn("Unlock", "PrimaryButton", TrySubmit)));
        FocusOnLoad(pwd);
        return root;
    }

    // ------------------------------------------------------------------ note editor

    public static FrameworkElement BuildNote(string title, string initial, bool isNew, string hint, Action<string?> submit)
    {
        var root = new StackPanel { MinWidth = 420 };
        root.Children.Add(Title(title));
        if (!string.IsNullOrWhiteSpace(hint)) root.Children.Add(Body(hint));
        var tb = new TextBox
        {
            Text = initial,
            Margin = new Thickness(0, 14, 0, 0),
            Height = 170,
            VerticalContentAlignment = VerticalAlignment.Top,
        }.Style<TextBox>("MultilineInputBox");
        root.Children.Add(tb);
        var err = ErrorBanner("Write something before saving the note.");
        root.Children.Add(err);
        root.Children.Add(Body("Tip: press Ctrl+Enter to save.", 8));

        void TrySave()
        {
            if (isNew && string.IsNullOrWhiteSpace(tb.Text)) { err.Visibility = Visibility.Visible; tb.Focus(); return; }
            submit(tb.Text.Trim());
        }
        tb.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0) { TrySave(); e.Handled = true; }
        };
        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => submit(null)),
            Btn(isNew ? "Add note" : "Save note", "PrimaryButton", TrySave)));
        FocusOnLoad(tb);
        return root;
    }

    // ------------------------------------------------------------------ properties

    public static FrameworkElement BuildProperties(DocumentSession s, Action close)
    {
        var info = s.Info;
        var meta = info.Metadata;
        string Fmt(string v) => string.IsNullOrWhiteSpace(v) ? "—" : v.Trim();

        var panel = new StackPanel();
        panel.Children.Add(Title("Document properties"));
        panel.Children.Add(Body(System.IO.Path.GetFileName(info.FilePath), 6));

        var scroll = new ScrollViewer
        {
            MaxHeight = 520,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(-4, 14, -10, 0),
            Padding = new Thickness(4, 0, 10, 0),
            Focusable = false,
        };
        var inner = new StackPanel();

        inner.Children.Add(SectionHeader("Description"));
        inner.Children.Add(Card(FieldGrid(
            ("Title", Fmt(meta.Title)),
            ("Author", Fmt(meta.Author)),
            ("Subject", Fmt(meta.Subject)),
            ("Keywords", Fmt(meta.Keywords)))));

        inner.Children.Add(SectionHeader("Origin", 10));
        inner.Children.Add(Card(FieldGrid(
            ("Created", Fmt(meta.CreationDate)),
            ("Modified", Fmt(meta.ModificationDate)),
            ("Creator", Fmt(meta.Creator)),
            ("Producer", Fmt(meta.Producer)))));

        inner.Children.Add(SectionHeader("File", 10));
        inner.Children.Add(Card(FieldGrid(
            ("Location", info.FilePath),
            ("Size", FormatSize(info.FileSize)),
            ("PDF version", $"{info.FileVersion / 10}.{info.FileVersion % 10}"),
            ("Pages", info.PageCount.ToString()),
            ("Tagged", info.IsTagged ? "Yes" : "No"),
            ("Language", string.IsNullOrWhiteSpace(info.Language) ? "—" : info.Language))));

        inner.Children.Add(SectionHeader("Security", 10));
        var perms = new List<string>();
        if (info.IsRestricted)
        {
            if (!info.CanPrint) perms.Add("printing");
            if (!info.CanCopy) perms.Add("copying text");
            if (!info.CanAnnotate) perms.Add("annotating");
            if (!info.CanFillForms) perms.Add("filling forms");
            if (!info.CanModify) perms.Add("editing");
        }
        string security = !info.IsEncrypted
            ? "Not encrypted"
            : info.IsOwnerUnlocked ? "Encrypted · owner permissions unlocked"
            : info.IsRestricted ? "Encrypted · restricted (" + string.Join(", ", perms) + " not allowed)"
            : "Encrypted";
        inner.Children.Add(Card(FieldGrid(("Protection", security), ("Annotations", s.CanAnnotate ? "Allowed" : "Not allowed"))));

        scroll.Content = inner;
        panel.Children.Add(scroll);
        panel.Children.Add(ButtonRow(Btn("Close", "PrimaryButton", close, isDefault: true)));
        return panel;
    }

    private static Grid FieldGrid(params (string Label, string Value)[] rows)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < rows.Length; i++)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = rows[i].Label, FontSize = 12.5, Margin = new Thickness(0, 4, 10, 4) };
            l.SetResourceReference(TextBlock.ForegroundProperty, "App.TextTertiary");
            Grid.SetRow(l, i); Grid.SetColumn(l, 0);
            var v = new TextBlock { Text = rows[i].Value, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
            v.SetResourceReference(TextBlock.ForegroundProperty, "App.TextPrimary");
            Grid.SetRow(v, i); Grid.SetColumn(v, 1);
            g.Children.Add(l); g.Children.Add(v);
        }
        return g;
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.0} KB";
        return $"{bytes / (1024.0 * 1024.0):0.0} MB";
    }

    // ------------------------------------------------------------------ settings

    public static FrameworkElement BuildSettings(ThemePreference theme, ZoomMode defaultZoom,
        Action<ThemePreference> onTheme, Action<ZoomMode> onZoom, Action close,
        PageLayout defaultLayout = PageLayout.Continuous, Action<PageLayout>? onLayout = null,
        double autoScrollSpeed = 42, Action<double>? onAutoScrollSpeed = null,
        IReadOnlyList<VoiceOption>? voices = null, string speechVoice = "", int speechRate = 0, int speechVolume = 100,
        Action<string>? onVoice = null, Action<int>? onRate = null, Action<int>? onVolume = null)
    {
        if (!Enum.IsDefined(typeof(PageLayout), defaultLayout)) defaultLayout = PageLayout.Continuous;
        var root = new StackPanel { MinWidth = 520 };
        root.Children.Add(Title("Settings"));
        root.Children.Add(Body("Preferences are saved automatically and apply to every window.", 6));

        var inner = new StackPanel();

        inner.Children.Add(SectionHeader("Appearance", 14));
        var themeRow = new UniformGrid { Columns = 3 };
        themeRow.Children.Add(ThemeCard("System", SymbolRegular.Desktop20, "System", theme == ThemePreference.System, () => onTheme(ThemePreference.System)));
        themeRow.Children.Add(ThemeCard("Light", SymbolRegular.WeatherSunny20, "Light", theme == ThemePreference.Light, () => onTheme(ThemePreference.Light)));
        themeRow.Children.Add(ThemeCard("Dark", SymbolRegular.WeatherMoon20, "Dark", theme == ThemePreference.Dark, () => onTheme(ThemePreference.Dark)));
        foreach (FrameworkElement c in themeRow.Children) c.Margin = new Thickness(0, 0, 8, 0);
        inner.Children.Add(themeRow);
        inner.Children.Add(Body("System follows your Windows light or dark mode.", 4));

        inner.Children.Add(SectionHeader("Default zoom for new tabs", 18));
        var zoomRow = new StackPanel { Orientation = Orientation.Horizontal };
        zoomRow.Children.Add(ZoomPill("Fit width", ZoomMode.FitWidth, defaultZoom, onZoom));
        zoomRow.Children.Add(ZoomPill("Fit page", ZoomMode.FitPage, defaultZoom, onZoom));
        zoomRow.Children.Add(ZoomPill("Actual size (100%)", ZoomMode.Custom, defaultZoom, onZoom));
        inner.Children.Add(zoomRow);

        inner.Children.Add(SectionHeader("Page layout", 18));
        var layoutRow = new WrapPanel();
        foreach (var (label, layout) in new[]
                 {
                     ("Continuous", PageLayout.Continuous),
                     ("Single page", PageLayout.SinglePage),
                     ("Two pages", PageLayout.TwoPage),
                     ("Two pages with cover", PageLayout.TwoPageCover),
                 })
        {
            var lay = layout;
            var rb = new RadioButton
            {
                Content = label,
                GroupName = "FolioSettingsLayout",
                IsChecked = defaultLayout == lay,
                Margin = new Thickness(0, 0, 8, 8),
            }.Style<RadioButton>("RadioPill");
            rb.Checked += (_, _) => onLayout?.Invoke(lay);
            layoutRow.Children.Add(rb);
        }
        inner.Children.Add(layoutRow);
        inner.Children.Add(Body("Applies to the open tab and to new tabs.", 0));

        inner.Children.Add(SectionHeader("Auto-scroll & Read Aloud", 18));
        var reading = new StackPanel();

        var speedValue = new TextBlock
        {
            Text = $"{Math.Clamp(autoScrollSpeed, 10, 200):0} px/s",
            FontSize = 12,
            Width = 74,
            TextAlignment = TextAlignment.Right,
        };
        speedValue.SetResourceReference(TextBlock.ForegroundProperty, "App.TextSecondary");
        var speedSlider = new Slider
        {
            Minimum = 10,
            Maximum = 200,
            Value = Math.Clamp(autoScrollSpeed, 10, 200),
            Width = 240,
            SmallChange = 5,
            LargeChange = 20,
        }.Style<Slider>("ZoomSlider");
        speedSlider.ValueChanged += (_, e) =>
        {
            double v = Math.Round(e.NewValue);
            speedValue.Text = $"{v:0} px/s";
            onAutoScrollSpeed?.Invoke(v);
        };
        reading.Children.Add(SettingRow("Speed", speedSlider, speedValue));

        var voiceWrap = new WrapPanel();
        var rbDefaultVoice = new RadioButton
        {
            Content = "System default",
            GroupName = "FolioSpeechVoice",
            IsChecked = string.IsNullOrWhiteSpace(speechVoice),
            Margin = new Thickness(0, 0, 8, 6),
        }.Style<RadioButton>("RadioPill");
        rbDefaultVoice.Checked += (_, _) => onVoice?.Invoke("");
        voiceWrap.Children.Add(rbDefaultVoice);
        if (voices is not null)
        {
            foreach (var v in voices)
            {
                string name = v.Name;
                var rb = new RadioButton
                {
                    Content = v.Label,
                    GroupName = "FolioSpeechVoice",
                    IsChecked = string.Equals(speechVoice, name, StringComparison.OrdinalIgnoreCase),
                    Margin = new Thickness(0, 0, 8, 6),
                }.Style<RadioButton>("RadioPill");
                rb.Checked += (_, _) => onVoice?.Invoke(name);
                voiceWrap.Children.Add(rb);
            }
        }
        reading.Children.Add(SettingRow("Voice", voiceWrap, null, alignTop: true));

        int rate = Math.Clamp(speechRate, -10, 10);
        var rateValue = new TextBlock { Text = RateLabel(rate), FontSize = 12, Width = 86, TextAlignment = TextAlignment.Right };
        rateValue.SetResourceReference(TextBlock.ForegroundProperty, "App.TextSecondary");
        var rateSlider = new Slider
        {
            Minimum = -10,
            Maximum = 10,
            Value = rate,
            Width = 240,
            TickFrequency = 1,
            IsSnapToTickEnabled = true,
            SmallChange = 1,
            LargeChange = 2,
        }.Style<Slider>("ZoomSlider");
        rateSlider.ValueChanged += (_, e) =>
        {
            int v = (int)Math.Round(e.NewValue);
            rateValue.Text = RateLabel(v);
            onRate?.Invoke(v);
        };
        reading.Children.Add(SettingRow("Rate", rateSlider, rateValue));

        int volume = Math.Clamp(speechVolume, 0, 100);
        var volumeValue = new TextBlock { Text = $"{volume}%", FontSize = 12, Width = 74, TextAlignment = TextAlignment.Right };
        volumeValue.SetResourceReference(TextBlock.ForegroundProperty, "App.TextSecondary");
        var volumeSlider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            Value = volume,
            Width = 240,
            TickFrequency = 5,
            IsSnapToTickEnabled = true,
            SmallChange = 5,
            LargeChange = 10,
        }.Style<Slider>("ZoomSlider");
        volumeSlider.ValueChanged += (_, e) =>
        {
            int v = (int)Math.Round(e.NewValue);
            volumeValue.Text = $"{v}%";
            onVolume?.Invoke(v);
        };
        reading.Children.Add(SettingRow("Volume", volumeSlider, volumeValue));

        var speechHint = "Read Aloud speaks with the Windows voices installed on this PC. Add more voices in Windows Settings → Time & language → Speech.";
        if (voices is null || voices.Count == 0)
            speechHint = "No Windows speech voices were found. Install one in Windows Settings → Time & language → Speech to use Read Aloud.";
        reading.Children.Add(Hint(speechHint, 4));
        inner.Children.Add(Card(reading));

        inner.Children.Add(SectionHeader("About this app", 14));
        var info = Card(FieldGrid(
            ("Application", $"Folio {AppVersion()}"),
            ("PDF engine", "PDFium (BSD-3-Clause)"),
            ("Interface", "WPF · .NET 10 · WPF-UI")));
        inner.Children.Add(info);

        var scroll = new ScrollViewer
        {
            MaxHeight = 580,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(-4, 10, -10, 0),
            Padding = new Thickness(4, 0, 10, 0),
            Focusable = false,
        };
        scroll.Content = inner;
        root.Children.Add(scroll);

        root.Children.Add(ButtonRow(Btn("Done", "PrimaryButton", close, isDefault: true)));
        return root;
    }

    private static string RateLabel(int rate) => rate == 0 ? "Normal" : rate > 0 ? $"Faster (+{rate})" : $"Slower ({rate})";

    private static Grid SettingRow(string label, FrameworkElement control, FrameworkElement? valueText, bool alignTop = false)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var l = new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            VerticalAlignment = alignTop ? VerticalAlignment.Top : VerticalAlignment.Center,
            Margin = alignTop ? new Thickness(0, 4, 0, 0) : new Thickness(0),
        };
        l.SetResourceReference(TextBlock.ForegroundProperty, "App.TextSecondary");
        Grid.SetColumn(l, 0);
        control.VerticalAlignment = alignTop ? VerticalAlignment.Top : VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        g.Children.Add(l);
        g.Children.Add(control);
        if (valueText is not null)
        {
            valueText.VerticalAlignment = VerticalAlignment.Center;
            valueText.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(valueText, 2);
            g.Children.Add(valueText);
        }
        return g;
    }

    private static FrameworkElement ThemeCard(string group, SymbolRegular icon, string label, bool selected, Action onSelect)
    {
        var rb = new RadioButton { GroupName = "FolioTheme", IsChecked = selected, Margin = new Thickness(0, 0, 10, 0) }.Style<RadioButton>("RadioCard");
        var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var ic = new SymbolIcon { Symbol = icon, FontSize = 22, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) };
        var tb = new TextBlock { Text = label, FontSize = 13, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
        sp.Children.Add(ic); sp.Children.Add(tb);
        rb.Content = sp;
        rb.Tag = icon;
        rb.Checked += (_, _) => onSelect();
        return rb;
    }

    private static FrameworkElement ZoomPill(string label, ZoomMode mode, ZoomMode current, Action<ZoomMode> onSelect)
    {
        var rb = new RadioButton
        {
            Content = label,
            GroupName = "FolioDefaultZoom",
            IsChecked = current == mode,
            Margin = new Thickness(0, 0, 8, 0),
        }.Style<RadioButton>("RadioPill");
        rb.Checked += (_, _) => onSelect(mode);
        return rb;
    }

    public static string AppVersion()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        return v is null ? "1.0.0" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
    }

    // ------------------------------------------------------------------ keyboard shortcuts

    public static FrameworkElement BuildShortcuts(Action close)
    {
        var root = new StackPanel { MinWidth = 560, MaxWidth = 640 };
        root.Children.Add(Title("Keyboard shortcuts"));
        root.Children.Add(Body("Work at the speed of thought. Single-key tool shortcuts work whenever you are not typing.", 6));

        var scroll = new ScrollViewer
        {
            MaxHeight = 560,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 16, 0, 0),
            Padding = new Thickness(0, 0, 12, 0),
            Focusable = false,
        };
        var inner = new StackPanel();

        void Group(string name, params (string Keys, string Desc)[] items)
        {
            inner.Children.Add(SectionHeader(name, inner.Children.Count == 0 ? 0 : 14));
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < items.Length; i++)
            {
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var keys = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8), VerticalAlignment = VerticalAlignment.Center };
                foreach (var k in SplitKeys(items[i].Keys)) keys.Children.Add(KeyCap(k));
                Grid.SetRow(keys, i); Grid.SetColumn(keys, 0);
                var desc = new TextBlock { Text = items[i].Desc, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 8) };
                desc.SetResourceReference(TextBlock.ForegroundProperty, "App.TextPrimary");
                Grid.SetRow(desc, i); Grid.SetColumn(desc, 1);
                g.Children.Add(keys); g.Children.Add(desc);
            }
            inner.Children.Add(g);
        }

        Group("File",
            ("Ctrl + O", "Open a PDF"),
            ("Ctrl + S", "Save changes to the current file"),
            ("Ctrl + Shift + S", "Save a copy"),
            ("Ctrl + P", "Print"),
            ("Ctrl + W", "Close the current tab"),
            ("Ctrl + Tab", "Switch to the next tab"),
            ("Ctrl + Shift + Tab", "Switch to the previous tab"));
        Group("View",
            ("Ctrl + +", "Zoom in"),
            ("Ctrl + -", "Zoom out"),
            ("Ctrl + 0", "Fit page"),
            ("Ctrl + 1", "Actual size (100%)"),
            ("Ctrl + 2", "Fit width"),
            ("Ctrl + Scroll", "Zoom around the pointer"),
            ("Ctrl + R", "Rotate the view clockwise"),
            ("Ctrl + Shift + R", "Rotate the view counter-clockwise"),
            ("Ctrl + L", "Read mode — full screen without panels or toolbars"),
            ("Ctrl + Shift + H", "Auto-scroll the document"),
            ("Alt + Left / Right", "Go back / forward through view history"),
            ("Space + Drag", "Pan the page with any tool"),
            ("Page Up / Page Down", "Scroll one screen"),
            ("Home / End", "Jump to the top or bottom of the document"));
        Group("Tools",
            ("V", "Select and copy text, open links, edit notes"),
            ("H", "Hand tool — drag to pan"),
            ("Z", "Marquee zoom — drag a rectangle to zoom into it"),
            ("M", "Highlight text"),
            ("U", "Underline text"),
            ("S", "Strike out text"),
            ("P", "Ink — draw freehand"),
            ("N", "Add a sticky note"),
            ("E", "Erase an annotation"),
            ("T", "Typewriter — place a text box anywhere"),
            ("K", "Rubber stamp — drag or click to place"),
            ("F", "Fill forms — click fields to fill them"),
            ("R", "Rotate clockwise"),
            ("Shift + R", "Rotate counter-clockwise"),
            ("Right-click", "Change an annotation's colour, edit text or delete it"),
            ("Right-click thumbnail", "Rotate, move, insert, delete or extract pages"));
        Group("Search & navigation",
            ("Ctrl + F", "Find in document — options for match case, whole words, all open documents and bookmarks"),
            ("Enter", "Find next match"),
            ("Shift + Enter", "Find previous match"),
            ("F3 / Shift + F3", "Next / previous match"),
            ("Ctrl + G", "Go to page"),
            ("Ctrl + Shift + V", "Read aloud from the selection or current page — press again to pause or resume"),
            ("Esc", "Stop reading aloud, auto-scroll or read mode; close search, clear selection, or dismiss a dialog"),
            ("Double-click", "Select a word"),
            ("Triple-click", "Select a line"),
            ("Ctrl + C", "Copy selected text"),
            ("Ctrl + Z", "Undo annotation change"),
            ("Ctrl + Y", "Redo annotation change"),
            ("F1", "Show this shortcut reference"));

        scroll.Content = inner;
        root.Children.Add(scroll);
        root.Children.Add(ButtonRow(Btn("Close", "PrimaryButton", close, isDefault: true)));
        return root;
    }

    private static IEnumerable<string> SplitKeys(string keys) => keys.Split(" + ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static FrameworkElement KeyCap(string key)
    {
        var tb = new TextBlock { Text = key, FontSize = 11.5, FontWeight = FontWeights.SemiBold };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "App.TextPrimary");
        var b = new Border { Child = tb, Margin = new Thickness(0, 0, 4, 0) }.Style<Border>("KeyCap");
        return b;
    }

    // ------------------------------------------------------------------ about

    public static FrameworkElement BuildAbout(Action close)
    {
        var root = new StackPanel { MinWidth = 420, MaxWidth = 480, HorizontalAlignment = HorizontalAlignment.Stretch };
        var logo = new Image
        {
            Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/assets/folio.png")),
            Width = 76, Height = 76,
            HorizontalAlignment = HorizontalAlignment.Left,
            Effect = new DropShadowEffect { BlurRadius = 20, ShadowDepth = 5, Opacity = 0.25, Color = Color.FromRgb(37, 99, 235) },
        };
        RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
        root.Children.Add(logo);

        var nameRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
        nameRow.Children.Add(Title("Folio"));
        var verText = new TextBlock { Text = "Version " + AppVersion(), FontSize = 11.5, FontWeight = FontWeights.SemiBold };
        verText.SetResourceReference(TextBlock.ForegroundProperty, "App.TextSecondary");
        var ver = new Border
        {
            Child = verText,
            CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(10, 5, 0, 0), VerticalAlignment = VerticalAlignment.Top,
        }.Style<Border>("KeyCap");
        nameRow.Children.Add(ver);
        root.Children.Add(nameRow);

        root.Children.Add(Body("A calm, focused PDF reader and annotator for Windows.", 4));
        root.Children.Add(Body("Read, search, highlight, underline, strike out, draw and add notes — all in a fast native window that respects your theme and your privacy. Documents never leave your computer.", 12));

        var details = Card(new StackPanel
        {
            Children =
            {
                AboutLine(SymbolRegular.Person20, "Developed by", "Md Yahia Shawon",
                    "yhshawon10@gmail.com · yahiashawon@ihep.com\ngithub.com/yahiashawon"),
                AboutLine(SymbolRegular.DocumentPdf20, "PDF rendering", "PDFium, the open-source PDF engine (BSD-3-Clause)"),
                AboutLine(SymbolRegular.Desktop20, "Interface", "WPF on .NET 10 with WPF-UI Fluent controls (MIT)"),
                AboutLine(SymbolRegular.DocumentEdit20, "License", "Open source under the MIT License"),
                AboutLine(SymbolRegular.Shield20, "Privacy", "Runs fully offline. No telemetry, no accounts, no cloud."),
            }
        });
        details.Margin = new Thickness(0, 18, 0, 0);
        root.Children.Add(details);

        root.Children.Add(Body("© 2026 Md Yahia Shawon. Open source under the MIT License.", 10));
        root.Children.Add(ButtonRow(Btn("Close", "PrimaryButton", close, isDefault: true)));
        return root;
    }

    private static FrameworkElement AboutLine(SymbolRegular icon, string heading, string text, string? detail = null)
    {
        var ic = new SymbolIcon { Symbol = icon, FontSize = 18, Margin = new Thickness(0, 2, 12, 0), VerticalAlignment = VerticalAlignment.Top };
        ic.SetResourceReference(Control.ForegroundProperty, "App.Accent");
        var sp = new StackPanel();
        var h = new TextBlock { Text = heading, FontSize = 13, FontWeight = FontWeights.SemiBold };
        h.SetResourceReference(TextBlock.ForegroundProperty, "App.TextPrimary");
        var t = new TextBlock { Text = text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "App.TextSecondary");
        sp.Children.Add(h); sp.Children.Add(t);
        if (!string.IsNullOrEmpty(detail))
        {
            var d = new TextBlock { Text = detail, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            d.SetResourceReference(TextBlock.ForegroundProperty, "App.TextTertiary");
            sp.Children.Add(d);
        }
        var d2 = new DockPanel { Margin = new Thickness(0, 0, 0, 12), LastChildFill = true };
        DockPanel.SetDock(ic, Dock.Left);
        d2.Children.Add(ic); d2.Children.Add(sp);
        var b = new Border { Child = d2 };
        b.Margin = new Thickness(0, 0, 0, 2);
        return b;
    }

    // ------------------------------------------------------------------ confirm save

    public static FrameworkElement BuildConfirmSave(string fileName, Action<ConfirmChoice> result)
    {
        var root = new StackPanel { MinWidth = 400, MaxWidth = 480 };
        root.Children.Add(Title("Save changes?"));
        root.Children.Add(Body($"“{fileName}” has unsaved annotations. If you close it now, your changes will be lost."));
        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => result(ConfirmChoice.Cancel)),
            Btn("Don't save", "SecondaryButton", () => result(ConfirmChoice.Discard)),
            Btn("Save", "PrimaryButton", () => result(ConfirmChoice.Save), isDefault: true)));
        return root;
    }

    // ------------------------------------------------------------------ go to page

    public static FrameworkElement BuildGoTo(int pageCount, int currentPage, Action<int?> submit)
    {
        var root = new StackPanel { MinWidth = 340 };
        root.Children.Add(Title("Go to page"));
        root.Children.Add(Body($"Enter a page number between 1 and {pageCount}."));
        var tb = new TextBox { Text = (currentPage + 1).ToString(), Margin = new Thickness(0, 14, 0, 0) }.Style<TextBox>("InputBox");
        root.Children.Add(tb);
        var err = ErrorBanner($"Enter a whole number from 1 to {pageCount}.");
        root.Children.Add(err);

        void TryGo()
        {
            if (int.TryParse(tb.Text.Trim(), out int n) && n >= 1 && n <= pageCount) submit(n - 1);
            else { err.Visibility = Visibility.Visible; tb.Focus(); tb.SelectAll(); }
        }
        tb.PreviewTextInput += (_, e) => { e.Handled = e.Text.Any(ch => !char.IsDigit(ch)); };
        tb.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { TryGo(); e.Handled = true; } };
        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => submit(null)),
            Btn("Go", "PrimaryButton", TryGo)));
        FocusOnLoad(tb);
        tb.Loaded += (_, _) => tb.SelectAll();
        return root;
    }

    // ------------------------------------------------------------------ colour swatches

    private static FrameworkElement SwatchRow(Swatch[] swatches, AnnotationColor current, Action<AnnotationColor> onPick)
    {
        var wrap = new WrapPanel();
        var rings = new Dictionary<AnnotationColor, System.Windows.Shapes.Ellipse>();
        void Select(AnnotationColor c)
        {
            foreach (var (col, ring) in rings) ring.Visibility = col.Equals(c) ? Visibility.Visible : Visibility.Collapsed;
            onPick(c);
        }
        foreach (var sw in swatches)
        {
            var grid = new Grid { Width = 26, Height = 26 };
            var ring = new System.Windows.Shapes.Ellipse
            {
                Width = 24, Height = 24, StrokeThickness = 2,
                Visibility = sw.Color.Equals(current) ? Visibility.Visible : Visibility.Collapsed,
            };
            ring.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "App.Accent");
            var dot = new System.Windows.Shapes.Ellipse
            {
                Width = 17, Height = 17, Fill = sw.Brush,
                Stroke = new SolidColorBrush(Color.FromArgb(38, 0, 0, 0)), StrokeThickness = 1,
            };
            grid.Children.Add(ring);
            grid.Children.Add(dot);
            rings[sw.Color] = ring;
            var btn = new Button
            {
                Width = 32, Height = 32, Margin = new Thickness(0, 0, 2, 2), Padding = new Thickness(0),
                ToolTip = sw.Name, Content = grid,
            }.Style<Button>("IconButtonSmall");
            btn.Click += (_, _) => Select(sw.Color);
            wrap.Children.Add(btn);
        }
        return wrap;
    }

    // ------------------------------------------------------------------ typewriter text

    public sealed record FreeTextResult(string Text, AnnotationColor Color);

    public static FrameworkElement BuildFreeText(string title, string initial, bool isNew, AnnotationColor color, double fontSize, string hint, Action<FreeTextResult?> submit)
    {
        var root = new StackPanel { MinWidth = 430 };
        root.Children.Add(Title(title));
        if (!string.IsNullOrWhiteSpace(hint)) root.Children.Add(Body(hint));
        var tb = new TextBox
        {
            Text = initial,
            Margin = new Thickness(0, 14, 0, 0),
            Height = 140,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalContentAlignment = VerticalAlignment.Top,
        }.Style<TextBox>("MultilineInputBox");
        root.Children.Add(tb);

        var chosen = color;
        root.Children.Add(SectionHeader($"Text colour · {fontSize:0.#} pt", 14));
        root.Children.Add(SwatchRow(Swatch.TextSwatches, chosen, c => chosen = c));
        var err = ErrorBanner("Write something before adding the text.");
        root.Children.Add(err);

        void TrySave()
        {
            string text = tb.Text.Replace("\r\n", "\n").Trim();
            if (isNew && string.IsNullOrWhiteSpace(text)) { err.Visibility = Visibility.Visible; tb.Focus(); return; }
            submit(new FreeTextResult(text, chosen));
        }
        tb.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0) { TrySave(); e.Handled = true; }
        };
        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => submit(null)),
            Btn(isNew ? "Add text" : "Save text", "PrimaryButton", TrySave)));
        FocusOnLoad(tb);
        return root;
    }

    // ------------------------------------------------------------------ form filling

    public static FrameworkElement BuildFormText(string fieldName, string initial, bool multiline, bool password, Action<string?> submit)
    {
        var root = new StackPanel { MinWidth = 400 };
        root.Children.Add(Title(string.IsNullOrWhiteSpace(fieldName) ? "Fill text field" : $"Fill “{fieldName}”"));
        root.Children.Add(Body(multiline ? "Type the text for this field. Line breaks are kept." : "Type the text for this field."));

        if (password)
        {
            var pb = new PasswordBox { Password = initial, Margin = new Thickness(0, 14, 0, 0) }.Style<PasswordBox>("PasswordInputBox");
            root.Children.Add(pb);
            pb.KeyDown += (_, e) => { if (e.Key == Key.Enter) { submit(pb.Password); e.Handled = true; } };
            root.Children.Add(ButtonRow(
                Btn("Cancel", "SecondaryButton", () => submit(null)),
                Btn("Save", "PrimaryButton", () => submit(pb.Password), isDefault: true)));
            FocusOnLoad(pb);
            return root;
        }

        var tb = new TextBox
        {
            Text = initial ?? "",
            Margin = new Thickness(0, 14, 0, 0),
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            Height = multiline ? 130 : double.NaN,
            VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center,
        }.Style<TextBox>(multiline ? "MultilineInputBox" : "InputBox");
        root.Children.Add(tb);
        void Save() => submit(multiline ? tb.Text.Replace("\r\n", "\n") : tb.Text.Replace("\r", "").Replace("\n", " "));
        tb.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && (!multiline || (Keyboard.Modifiers & ModifierKeys.Control) != 0)) { Save(); e.Handled = true; }
        };
        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => submit(null)),
            Btn("Save", "PrimaryButton", Save)));
        FocusOnLoad(tb);
        return root;
    }

    public static FrameworkElement BuildFormChoice(string fieldName, IReadOnlyList<string> options, IReadOnlyCollection<int> selected, bool multiSelect, Action<int[]?> submit)
    {
        var root = new StackPanel { MinWidth = 400, MaxWidth = 520 };
        root.Children.Add(Title(string.IsNullOrWhiteSpace(fieldName) ? "Choose an option" : $"Choose “{fieldName}”"));
        root.Children.Add(Body(multiSelect ? "Tick every option you want to select." : "Pick one option from the list."));
        var scroll = new ScrollViewer
        {
            MaxHeight = 280, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 14, 0, 0), Focusable = false,
        };
        var list = new StackPanel();
        var controls = new List<ToggleButton>();
        if (options.Count == 0)
            list.Children.Add(Body("This field has no options to choose from."));
        for (int i = 0; i < options.Count; i++)
        {
            int idx = i;
            string label = string.IsNullOrWhiteSpace(options[i]) ? $"(option {i + 1})" : options[i];
            if (multiSelect)
            {
                var cb = new CheckBox
                {
                    Content = label, Tag = idx, Margin = new Thickness(0, 0, 0, 8),
                    IsChecked = selected.Contains(idx),
                }.Style<CheckBox>("FluentCheckBox");
                controls.Add(cb);
                list.Children.Add(cb);
            }
            else
            {
                var rb = new RadioButton
                {
                    Content = label, Tag = idx, GroupName = "FolioFormChoice", Margin = new Thickness(0, 0, 0, 8),
                    IsChecked = selected.Contains(idx),
                };
                controls.Add(rb);
                list.Children.Add(rb);
            }
        }
        scroll.Content = list;
        root.Children.Add(scroll);
        void Choose()
        {
            var picked = controls.Where(c => c.IsChecked == true).Select(c => (int)c.Tag!).ToArray();
            if (picked.Length == 0) { submit(null); return; }
            submit(picked);
        }
        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => submit(null)),
            Btn("Select", "PrimaryButton", Choose, isDefault: true)));
        if (controls.Count > 0) FocusOnLoad((Control)controls[0]);
        return root;
    }

    // ------------------------------------------------------------------ extract pages

    public static FrameworkElement BuildExtractPages(int pageCount, int currentPage, Action<int[]?> submit)
    {
        var root = new StackPanel { MinWidth = 420 };
        root.Children.Add(Title("Extract pages"));
        root.Children.Add(Body($"Save chosen pages from this {pageCount}-page document as a new PDF. Type page numbers or ranges, like 1-3, 5, 8-10. Pages are saved in the order you type them."));
        var tb = new TextBox { Text = (currentPage + 1).ToString(), Margin = new Thickness(0, 14, 0, 0) }.Style<TextBox>("InputBox");
        root.Children.Add(tb);
        var err = ErrorBanner($"Enter pages between 1 and {pageCount}, like 1-3, 5.");
        root.Children.Add(err);
        void TryExtract()
        {
            if (TryParsePageList(tb.Text, pageCount, out var pages)) submit(pages);
            else { err.Visibility = Visibility.Visible; tb.Focus(); tb.SelectAll(); }
        }
        tb.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { TryExtract(); e.Handled = true; } };
        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => submit(null)),
            Btn("Extract…", "PrimaryButton", TryExtract)));
        FocusOnLoad(tb);
        return root;
    }

    /// <summary>Parses "1-3, 5" style page lists into zero-based indices, keeping the typed order and dropping repeats.</summary>
    public static bool TryParsePageList(string text, int pageCount, out int[] pages)
    {
        pages = Array.Empty<int>();
        if (string.IsNullOrWhiteSpace(text)) return false;
        var result = new List<int>();
        foreach (var raw in text.Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var token = raw.Replace('\u2013', '-').Replace('\u2014', '-');
            int dash = token.IndexOf('-');
            if (dash < 0)
            {
                if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n < 1 || n > pageCount) return false;
                result.Add(n - 1);
            }
            else
            {
                string a = token[..dash].Trim(), b = token[(dash + 1)..].Trim();
                if (!int.TryParse(a, NumberStyles.Integer, CultureInfo.InvariantCulture, out int from) ||
                    !int.TryParse(b, NumberStyles.Integer, CultureInfo.InvariantCulture, out int to)) return false;
                if (from < 1 || to < 1 || from > pageCount || to > pageCount || from > to) return false;
                for (int i = from; i <= to; i++) result.Add(i - 1);
            }
        }
        if (result.Count == 0) return false;
        pages = result.Distinct().ToArray();
        return true;
    }

    // ------------------------------------------------------------------ confirm

    public static FrameworkElement BuildConfirm(string title, string message, string confirmLabel, bool danger, Action<bool> result)
    {
        var root = new StackPanel { MinWidth = 380, MaxWidth = 480 };
        root.Children.Add(Title(title));
        root.Children.Add(Body(message));
        root.Children.Add(ButtonRow(
            Btn("Cancel", "SecondaryButton", () => result(false)),
            Btn(confirmLabel, danger ? "DangerButton" : "PrimaryButton", () => result(true), isDefault: !danger)));
        return root;
    }

    // ------------------------------------------------------------------ alert

    public static FrameworkElement BuildAlert(string title, string message, Action close)
    {
        var root = new StackPanel { MinWidth = 360, MaxWidth = 480 };
        root.Children.Add(Title(title));
        root.Children.Add(Body(message));
        root.Children.Add(ButtonRow(Btn("OK", "PrimaryButton", close, isDefault: true)));
        return root;
    }
}
