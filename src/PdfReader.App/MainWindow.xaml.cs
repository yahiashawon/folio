using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Microsoft.Win32;
using PdfReader.App.Controls;
using PdfReader.App.Models;
using PdfReader.App.Services;
using PdfReader.Core.Pdf;
using SymbolIcon = Wpf.Ui.Controls.SymbolIcon;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace PdfReader.App;

/// <summary>
/// The single main window: fluent title bar with tabs, command bar, sidebar, document canvas,
/// find bar, welcome screen, status bar, overlay dialogs and toasts. The class is split across
/// MainWindow.xaml.cs (shell), .Documents.cs (open/save/dialogs), .Tools.cs (tools/view/print)
/// and .Search.cs (find in document).
/// </summary>
public partial class MainWindow : FluentWindow
{
    private readonly List<DocumentSession> _sessions = new();
    private readonly Dictionary<DocumentSession, Button> _tabButtons = new();
    private readonly Dictionary<DocumentSession, List<OutlineItemVm>> _outlineItems = new();
    private readonly Dictionary<DocumentSession, List<PageThumbVm>> _thumbItems = new();
    private readonly Dictionary<DocumentSession, List<CommentItemVm>> _commentItems = new();
    private int _commentsVersion;
    private string _commentSort = "Page";
    private bool _commentsRefreshQueued;

    private DocumentSession? _active;
    private ToolKind _activeTool = ToolKind.Select;
    private int _sidebarTab = 1;
    private bool _sidebarVisible = true;
    private double _sidebarWidth = 264;
    private bool _loaded;
    private bool _syncingZoom;
    private bool _syncingThumb;
    private bool _syncingOutline;
    private bool _openInProgress;
    private string? _pendingPath;
    private bool _closeInProgress;
    private bool _forceClose;

    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(2.6) };
    private int _toastGeneration;

    private TaskCompletionSource<object?>? _overlayTcs;
    private IInputElement? _lastOverlayFocus;
    private bool _overlayDismissOnScrim = true;

    public MainWindow()
    {
        InitializeComponent();

        var settings = AppState.Current.Settings;
        Width = Math.Max(1040, settings.WindowWidth);
        Height = Math.Max(680, settings.WindowHeight);
        if (settings.WindowMaximized) WindowState = WindowState.Maximized;

        _toastTimer.Tick += (_, _) => HideToast();
        DpiChanged += (_, _) => DocView.OnDpiChanged();

        DocView.ZoomChanged += (_, _) => OnViewZoomChanged();
        DocView.CurrentPageChanged += (_, _) => OnViewCurrentPageChanged();
        DocView.LinkActivated += link => _ = HandleLinkAsync(link);
        DocView.NoteActivated += (page, index) => _ = EditNoteAsync(page, index);
        DocView.NoteCreateRequested += (page, pt) => _ = CreateNoteAsync(page, pt);
        DocView.FreeTextCreateRequested += (page, rect) => _ = CreateFreeTextAsync(page, rect);
        DocView.FreeTextActivated += (page, index) => _ = EditFreeTextAsync(page, index);
        DocView.StampCreateRequested += (page, rect) => _ = CreateStampAsync(page, rect);
        DocView.SignatureCreateRequested += (page, rect) => _ = CreateSignatureAsync(page, rect);
        DocView.FormFieldActivated += (page, index, field) => _ = HandleFormFieldAsync(page, index, field);
        DocView.RedactionRequested += (page, rect) => _ = RedactAreaAsync(page, rect);
        DocView.FormFieldRequested += (page, rect) => _ = AddFormFieldAsync(page, rect);
        DocView.AnnotationMenuFactory = BuildAnnotationMenu;
        DocView.ErrorOccurred += message => ShowToast(message, ToastKind.Warning);

        UpdateThemeUi();
        UpdateTitleBarLayout();
        Closed += (_, _) =>
        {
            try { _speech.Dispose(); } catch { }
            _autoScrollTimer.Stop();
        };
    }

    // ------------------------------------------------------------------ window lifecycle

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        var settings = AppState.Current.Settings;
        _sidebarTab = Math.Clamp(settings.SidebarTab, 0, 3);
        _sidebarWidth = Math.Clamp(settings.SidebarWidth, 200, 440);
        _loaded = true;
        InitializeToolTimers();
        InitializeSearchTimers();
        ThumbnailList.ContextMenuOpening += ThumbnailList_ContextMenuOpening;
        InitializeViewEnhancements();

        if (_sidebarTab == 0) OutlineTabButton.IsChecked = true;
        else if (_sidebarTab == 2) ResultsTabButton.IsChecked = true;
        else if (_sidebarTab == 3) CommentsTabButton.IsChecked = true;
        else ThumbnailTabButton.IsChecked = true;
        ApplySidebarTab();
        SetSidebarVisible(settings.SidebarVisible, persist: false);
        RenderRecent();
        UpdateAllUi();
        UpdateTitleBarLayout();
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateTitleBarLayout();

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        UpdateTitleBarLayout();
        if (_loaded && !_readMode && WindowState != WindowState.Minimized && !_forceClose)
        {
            AppState.Current.Settings.WindowMaximized = WindowState == WindowState.Maximized;
        }
    }

    private void UpdateTitleBarLayout()
    {
        if (TabsScroll is null) return;
        // Reserve room for the logo/brand/new-tab cluster and the caption buttons on the right.
        TabsScroll.MaxWidth = Math.Max(80, ActualWidth - 144 - 196);
    }

    public void ShowStartupHint()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            if (!_loaded) return;
            ShowToast("Drop a PDF anywhere to open it  ·  Press F1 for shortcuts");
            var settings = AppState.Current.Settings;
            if (settings.ShowHintOnStart)
            {
                settings.ShowHintOnStart = false;
                AppState.Current.Save();
            }
        }));
    }

    private async void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_forceClose) return;
        e.Cancel = true;
        if (_closeInProgress) return;
        _closeInProgress = true;
        try
        {
            StopReadAloud(silent: true);
            StopAutoScroll(silent: true);
            if (_readMode) ExitReadMode();
            for (int i = _sessions.Count - 1; i >= 0; i--)
            {
                if (i >= _sessions.Count) continue;
                var s = _sessions[i];
                if (s.IsDirty)
                {
                    ActivateSession(s);
                    var choice = await ConfirmCloseAsync(s);
                    if (choice == ConfirmChoice.Cancel) return;
                    if (choice == ConfirmChoice.Save && !await SaveSessionAsync(s)) return;
                }
            }
            SaveWindowState();
            foreach (var s in _sessions.ToList())
            {
                try { await PdfEngine.Instance.CloseAsync(s.DocumentId); } catch { }
            }
            _forceClose = true;
            Close();
        }
        finally
        {
            _closeInProgress = false;
        }
    }

    private void SaveWindowState()
    {
        if (_readMode) return;
        var settings = AppState.Current.Settings;
        settings.WindowMaximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal)
        {
            settings.WindowWidth = Math.Max(1040, ActualWidth);
            settings.WindowHeight = Math.Max(680, ActualHeight);
        }
        settings.SidebarVisible = _sidebarVisible;
        settings.SidebarWidth = Math.Clamp(_sidebarWidth, 200, 440);
        settings.SidebarTab = _sidebarTab;
        AppState.Current.Save();
    }

    // ------------------------------------------------------------------ tabs

    private void RebuildTabs()
    {
        TabsPanel.Children.Clear();
        _tabButtons.Clear();
        foreach (var s in _sessions)
        {
            var tab = new Button
            {
                Tag = s,
                ToolTip = s.FilePath,
                Style = (Style)FindResource("TabButton"),
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var icon = new SymbolIcon
            {
                Symbol = SymbolRegular.DocumentPdf20,
                FontSize = 15,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
            };
            icon.SetResourceReference(ForegroundProperty, "App.Accent");
            var title = new TextBlock
            {
                Text = s.DisplayTitle,
                MaxWidth = 150,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var close = new Button
            {
                Tag = s,
                Style = (Style)FindResource("IconButtonSmall"),
                Width = 20,
                Height = 20,
                Padding = new Thickness(0),
                Margin = new Thickness(5, 0, -3, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Close tab (Ctrl+W)",
                Content = new SymbolIcon { Symbol = SymbolRegular.Dismiss20, FontSize = 11 },
            };
            close.Click += CloseTabButton_Click;
            row.Children.Add(icon);
            row.Children.Add(title);
            row.Children.Add(close);
            tab.Content = row;
            tab.Click += Tab_Click;
            TabsPanel.Children.Add(tab);
            _tabButtons[s] = tab;
        }
        RefreshTabStyles();
    }

    private void RefreshTabStyles()
    {
        foreach (var (session, button) in _tabButtons)
        {
            button.SetResourceReference(StyleProperty, session == _active ? "TabButtonActive" : "TabButton");
        }
        if (_active is not null && _tabButtons.TryGetValue(_active, out var activeButton))
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => activeButton.BringIntoView()));
        }
    }

    private void Tab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DocumentSession s }) ActivateSession(s);
    }

    private async void CloseTabButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DocumentSession s }) await CloseSessionWithPromptAsync(s);
    }

    private void CycleTab(int delta)
    {
        if (_sessions.Count < 2 || _active is null) return;
        int i = _sessions.IndexOf(_active);
        if (i < 0) return;
        int n = ((i + delta) % _sessions.Count + _sessions.Count) % _sessions.Count;
        ActivateSession(_sessions[n]);
    }

    private void ActivateSession(DocumentSession? session)
    {
        if (session is not null && !_sessions.Contains(session)) return;
        if (session is null && _active is null && DocView.Session is null) { UpdateAllUi(); return; }

        _active = session;
        StopReadAloud(silent: true);
        StopAutoScroll(silent: true);
        OnSessionActivatedForSearch();
        DocView.ActiveTool = _activeTool;
        DocView.SetSession(session);

        if (session is not null)
        {
            _syncingOutline = true;
            _syncingThumb = true;
            try
            {
                OutlineList.ItemsSource = _outlineItems.GetValueOrDefault(session) ?? new List<OutlineItemVm>();
                ThumbnailList.ItemsSource = _thumbItems.GetValueOrDefault(session) ?? new List<PageThumbVm>();
                OutlineList.SelectedIndex = -1;
                ThumbnailList.SelectedIndex = Math.Clamp(session.CurrentPage, 0, Math.Max(0, session.PageCount - 1));
            }
            finally
            {
                _syncingOutline = false;
                _syncingThumb = false;
            }
            AppState.Current.AddRecent(session.Info);
        }
        else
        {
            _syncingOutline = true;
            _syncingThumb = true;
            try
            {
                OutlineList.ItemsSource = null;
                ThumbnailList.ItemsSource = null;
            }
            finally
            {
                _syncingOutline = false;
                _syncingThumb = false;
            }
        }

        OnCommentsSessionActivated(session);
        RefreshTabStyles();
        ApplySidebarTab();
        UpdateAllUi();
        if (_sessions.Count == 0) RenderRecent();
    }

    // ------------------------------------------------------------------ sidebar

    private void SidebarToggle_Click(object sender, RoutedEventArgs e)
    {
        SetSidebarVisible(SidebarToggle.IsChecked == true, persist: true);
    }

    private void SetSidebarVisible(bool visible, bool persist)
    {
        _sidebarVisible = visible;
        SidebarToggle.IsChecked = visible;
        SidebarPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        SidebarSplitter.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible)
        {
            SidebarColumn.MinWidth = 200;
            SidebarColumn.MaxWidth = 440;
            SidebarColumn.Width = new GridLength(Math.Clamp(_sidebarWidth, 200, 440));
            SplitterColumn.Width = new GridLength(5);
        }
        else
        {
            SidebarColumn.MinWidth = 0;
            SidebarColumn.MaxWidth = 0;
            SidebarColumn.Width = new GridLength(0);
            SplitterColumn.Width = new GridLength(0);
        }
        if (persist && _loaded)
        {
            AppState.Current.Settings.SidebarVisible = visible;
            AppState.Current.Save();
        }
    }

    private void SidebarTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!_loaded) return;
        _sidebarTab = OutlineTabButton.IsChecked == true ? 0
            : ResultsTabButton.IsChecked == true ? 2
            : CommentsTabButton.IsChecked == true ? 3
            : 1;
        ApplySidebarTab();
        AppState.Current.Settings.SidebarTab = _sidebarTab;
        AppState.Current.Save();
    }

    private void ApplySidebarTab()
    {
        if (OutlineList is null) return;
        bool outline = _sidebarTab == 0;
        bool thumbs = _sidebarTab == 1;
        bool results = _sidebarTab == 2;
        bool comments = _sidebarTab == 3;
        OutlineList.Visibility = outline ? Visibility.Visible : Visibility.Collapsed;
        ThumbnailList.Visibility = thumbs ? Visibility.Visible : Visibility.Collapsed;
        ResultsList.Visibility = results ? Visibility.Visible : Visibility.Collapsed;
        CommentsPanel.Visibility = comments ? Visibility.Visible : Visibility.Collapsed;
        bool hasOutline = outline && _active is not null && _outlineItems.TryGetValue(_active, out var items) && items.Count > 0;
        bool showOutlineEmpty = outline && _active is not null && !hasOutline;
        OutlineEmptyText.Visibility = showOutlineEmpty ? Visibility.Visible : Visibility.Collapsed;
        ResultsEmptyText.Visibility = results && ResultsList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateCommentsEmptyState();
        if (comments) _ = RefreshCommentsAsync();
        if (thumbs && _active is not null)
        {
            _syncingThumb = true;
            try { ThumbnailList.SelectedIndex = Math.Clamp(_active.CurrentPage, 0, Math.Max(0, _active.PageCount - 1)); }
            finally { _syncingThumb = false; }
        }
    }

    private void SidebarSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (!_sidebarVisible) return;
        _sidebarWidth = Math.Clamp(SidebarColumn.ActualWidth, 200, 440);
        AppState.Current.Settings.SidebarWidth = _sidebarWidth;
        AppState.Current.Save();
    }

    private void OutlineList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loaded || _syncingOutline) return;
        if (OutlineList.SelectedItem is not OutlineItemVm item || _active is null) return;
        if (item.Node.PageIndex >= 0)
        {
            DocView.NavigateToDestination(item.Node.PageIndex, item.Node.DestX, item.Node.DestY);
        }
        else if (!string.IsNullOrWhiteSpace(item.Node.Uri))
        {
            OpenExternal(item.Node.Uri);
        }
    }

    private void ThumbnailList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loaded || _syncingThumb) return;
        if (ThumbnailList.SelectedItem is PageThumbVm item && _active is not null)
            DocView.NavigateToPage(item.Index);
    }

    private void ThumbCard_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PageThumbVm vm }) _ = vm.EnsureLoadedAsync();
    }

    private void ThumbCard_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PageThumbVm vm } fe && fe.IsLoaded) _ = vm.EnsureLoadedAsync();
    }

    // ------------------------------------------------------------------ DocView events

    private void OnViewZoomChanged()
    {
        UpdateZoomUi();
        UpdateStatusBar();
    }

    private void OnViewCurrentPageChanged()
    {
        UpdateStatusBar();
        SyncSidebarToCurrentPage();
    }

    private void SyncSidebarToCurrentPage()
    {
        if (_active is null || !_loaded) return;
        int page = _active.CurrentPage;
        _syncingThumb = true;
        try
        {
            if (ThumbnailList.Items.Count > 0)
            {
                if (ThumbnailList.SelectedIndex != page)
                {
                    ThumbnailList.SelectedIndex = page;
                    if (ThumbnailList.SelectedItem is not null) ThumbnailList.ScrollIntoView(ThumbnailList.SelectedItem);
                }
            }
        }
        finally { _syncingThumb = false; }

        _syncingOutline = true;
        try
        {
            if (OutlineList.ItemsSource is IEnumerable<OutlineItemVm> outline)
            {
                OutlineItemVm? best = null;
                foreach (var item in outline)
                {
                    if (item.Node.PageIndex < 0) continue;
                    if (item.Node.PageIndex <= page) best = item;
                    else break;
                }
                if (best is not null && !ReferenceEquals(OutlineList.SelectedItem, best))
                {
                    OutlineList.SelectedItem = best;
                    OutlineList.ScrollIntoView(best);
                }
            }
        }
        finally { _syncingOutline = false; }
    }

    // ------------------------------------------------------------------ overlay dialogs

    private async Task<T> ShowOverlayAsync<T>(FrameworkElement content, bool dismissOnScrim = true)
    {
        if (_overlayTcs is not null) CloseOverlay(null);

        var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _overlayTcs = tcs;
        _overlayDismissOnScrim = dismissOnScrim;
        _lastOverlayFocus = Keyboard.FocusedElement;

        OverlayContent.Content = content;
        OverlayRoot.Opacity = 0;
        OverlayCard.RenderTransformOrigin = new Point(0.5, 0.5);
        OverlayCard.RenderTransform = new ScaleTransform(0.965, 0.965);
        OverlayRoot.Visibility = Visibility.Visible;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        OverlayRoot.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170)) { EasingFunction = ease });
        var scale = (ScaleTransform)OverlayCard.RenderTransform;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.965, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.965, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });

        var result = await tcs.Task;
        return result is T typed ? typed : default!;
    }

    private void CloseOverlay(object? result)
    {
        var tcs = _overlayTcs;
        if (tcs is null) return;
        _overlayTcs = null;

        OverlayRoot.BeginAnimation(OpacityProperty, null);
        OverlayRoot.Opacity = 0;
        OverlayRoot.Visibility = Visibility.Collapsed;
        OverlayContent.Content = null;

        var previous = _lastOverlayFocus;
        _lastOverlayFocus = null;
        tcs.TrySetResult(result);
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (_overlayTcs is not null) return;
            if (previous is UIElement { IsVisible: true } ue) ue.Focus();
            else if (previous is KeyboardDevice) { }
            else DocView.Focus();
        }));
    }

    private void OverlayRoot_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == OverlayRoot && _overlayDismissOnScrim) CloseOverlay(null);
    }

    private void OverlayCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Keep clicks inside the dialog from reaching the scrim.
        e.Handled = true;
    }

    // ------------------------------------------------------------------ toast

    private enum ToastKind { Info, Success, Warning }

    private void ShowToast(string message, ToastKind kind = ToastKind.Success)
    {
        _toastGeneration++;
        int gen = _toastGeneration;
        _toastTimer.Stop();

        ToastText.Text = message;
        ToastIcon.Symbol = kind == ToastKind.Warning ? SymbolRegular.Warning20 : SymbolRegular.CheckmarkCircle20;
        ToastIcon.SetResourceReference(ForegroundProperty, kind == ToastKind.Warning ? "App.Warning" : "App.Success");
        ToastHost.Visibility = Visibility.Visible;

        ToastHost.BeginAnimation(OpacityProperty, null);
        ToastOffset.BeginAnimation(TranslateTransform.YProperty, null);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ToastHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        ToastOffset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        _toastTimer.Start();
    }

    private void HideToast()
    {
        _toastTimer.Stop();
        int gen = ++_toastGeneration;
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            if (gen == _toastGeneration) ToastHost.Visibility = Visibility.Collapsed;
        };
        ToastHost.BeginAnimation(OpacityProperty, fade);
        ToastOffset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, 5, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
    }

    // ------------------------------------------------------------------ title, status, theme, welcome

    private void UpdateAllUi()
    {
        var s = _active;
        UpdateTitleUi();
        UpdateToolUi();
        UpdateZoomUi();
        UpdateStatusBar();
        UpdateHistoryUi();
        bool hasDocs = _sessions.Count > 0;
        ContentGrid.Visibility = hasDocs ? Visibility.Visible : Visibility.Collapsed;
        WelcomePanel.Visibility = hasDocs ? Visibility.Collapsed : Visibility.Visible;
        SidebarToggle.IsEnabled = hasDocs;
        SearchButton.IsEnabled = hasDocs;
        if (!hasDocs) RenderRecent();
    }

    private void UpdateTitleUi()
    {
        var s = _active;
        Title = s is null ? "Folio" : $"{s.DisplayTitle}{(s.IsDirty ? " •" : "")} — Folio";
        SaveButton.IsEnabled = s is not null;
        PrintButton.IsEnabled = s is not null && s.Info.CanPrint;
        PrintButton.ToolTip = s is not null && !s.Info.CanPrint ? "Printing is not allowed for this document" : "Print (Ctrl+P)";
        UndoButton.IsEnabled = s?.CanUndo == true;
        RedoButton.IsEnabled = s?.CanRedo == true;
    }

    private void UpdateStatusBar()
    {
        var s = _active;
        if (s is null)
        {
            PageStatusText.Text = "";
            SizeStatusText.Text = "";
            DirtyIndicator.Visibility = Visibility.Collapsed;
            PageStatusButton.IsEnabled = false;
            return;
        }
        int page = Math.Clamp(s.CurrentPage, 0, Math.Max(0, s.PageCount - 1));
        PageStatusText.Text = $"{page + 1} / {s.PageCount}";
        PageStatusButton.IsEnabled = true;
        var pg = s.Info.Pages[page];
        double wmm = pg.Width * 25.4 / 72.0, hmm = pg.Height * 25.4 / 72.0;
        SizeStatusText.Text = $"{wmm:0} × {hmm:0} mm";
        DirtyIndicator.Visibility = s.IsDirty ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateZoomUi()
    {
        var s = _active;
        bool enabled = s is not null;
        double zoom = enabled ? DocView.Zoom : 1.0;
        _syncingZoom = true;
        try
        {
            ZoomSlider.IsEnabled = enabled;
            ZoomSlider.Value = Math.Clamp(zoom * 100.0, ZoomSlider.Minimum, ZoomSlider.Maximum);
            ZoomPercentText.Text = $"{Math.Round(zoom * 100)}%";
            FitWidthButton.IsChecked = enabled && DocView.ZoomMode == ZoomMode.FitWidth;
            FitPageButton.IsChecked = enabled && DocView.ZoomMode == ZoomMode.FitPage;
        }
        finally { _syncingZoom = false; }
        ZoomInButton.IsEnabled = enabled && zoom < 4.999;
        ZoomOutButton.IsEnabled = enabled && zoom > 0.251;
        RotateCwButton.IsEnabled = enabled;
        RotateCcwButton.IsEnabled = enabled;
        ZoomPercentButton.IsEnabled = enabled;
        PageStatusButton.IsEnabled = enabled;
        if (s is not null) DirtyIndicator.Visibility = s.IsDirty ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateThemeUi()
    {
        if (ThemeIcon is null) return;
        bool dark = App.IsDarkEffective;
        ThemeIcon.Symbol = dark ? SymbolRegular.WeatherSunny20 : SymbolRegular.WeatherMoon20;
        ThemeButton.ToolTip = App.CurrentPreference switch
        {
            ThemePreference.System => $"Theme: System ({(dark ? "dark" : "light")}) — click to switch",
            ThemePreference.Light => "Theme: Light — click to switch",
            _ => "Theme: Dark — click to switch",
        };
    }

    private void ThemeButton_Click(object sender, RoutedEventArgs e)
    {
        var next = App.CurrentPreference switch
        {
            ThemePreference.System => ThemePreference.Light,
            ThemePreference.Light => ThemePreference.Dark,
            _ => ThemePreference.System,
        };
        App.ApplyThemePreference(next);
        UpdateThemeUi();
        var label = next switch
        {
            ThemePreference.System => "Theme follows Windows",
            ThemePreference.Light => "Light theme",
            _ => "Dark theme",
        };
        ShowToast(label, ToastKind.Info);
    }

    private void RenderRecent()
    {
        if (RecentPanel is null) return;
        RecentPanel.Children.Clear();
        var recents = AppState.Current.Settings.RecentFiles
            .Where(r => !string.IsNullOrWhiteSpace(r.Path) && File.Exists(r.Path))
            .Take(6)
            .ToList();
        RecentSection.Visibility = recents.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var recent in recents)
        {
            var open = new Button
            {
                Tag = recent.Path,
                Style = (Style)FindResource("RecentOpenButton"),
                Margin = new Thickness(0, 0, 0, 4),
                ToolTip = recent.Path,
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var tileIcon = new SymbolIcon
            {
                Symbol = SymbolRegular.DocumentPdf20,
                FontSize = 19,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            tileIcon.SetResourceReference(SymbolIcon.ForegroundProperty, "App.Accent");
            var tile = new Border
            {
                Style = (Style)FindResource("IconTile"),
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = tileIcon,
            };
            Grid.SetColumn(tile, 0);
            grid.Children.Add(tile);

            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(recent.Title) ? recent.FileName : recent.Title,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "App.TextPrimary");
            var meta = new TextBlock
            {
                Text = $"{recent.FileName}  ·  {recent.PageCount} {(recent.PageCount == 1 ? "page" : "pages")}  ·  {ShortenPath(recent.Folder)}",
                FontSize = 11.5,
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            meta.SetResourceReference(TextBlock.ForegroundProperty, "App.TextTertiary");
            texts.Children.Add(title);
            texts.Children.Add(meta);
            Grid.SetColumn(texts, 1);
            grid.Children.Add(texts);

            var remove = new Button
            {
                Style = (Style)FindResource("IconButtonSmall"),
                Width = 28,
                Height = 28,
                Padding = new Thickness(0),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Tag = recent.Path,
                ToolTip = "Remove from recent",
                Content = new SymbolIcon { Symbol = SymbolRegular.Dismiss20, FontSize = 13 },
            };
            remove.Click += RemoveRecent_Click;
            Grid.SetColumn(remove, 2);
            grid.Children.Add(remove);

            open.Content = grid;
            open.Click += RecentFile_Click;
            RecentPanel.Children.Add(open);
        }
    }

    private static string ShortenPath(string folder)
    {
        if (string.IsNullOrEmpty(folder)) return "";
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return !string.IsNullOrEmpty(home) && folder.StartsWith(home, StringComparison.OrdinalIgnoreCase)
            ? "~" + folder[home.Length..]
            : folder;
    }

    private async void RecentFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path }) await OpenPathAsync(path);
    }

    private void RemoveRecent_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path })
        {
            AppState.Current.RemoveRecent(path);
            RenderRecent();
        }
    }

    // ------------------------------------------------------------------ drag & drop

    private void Window_PreviewDragOver(object sender, DragEventArgs e)
    {
        e.Effects = TryGetDroppedPdfs(e.Data, out _) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (!TryGetDroppedPdfs(e.Data, out var files)) return;
        e.Handled = true;
        foreach (var f in files) await OpenPathAsync(f);
    }

    private static bool TryGetDroppedPdfs(IDataObject data, out List<string> files)
    {
        files = new List<string>();
        if (!data.GetDataPresent(DataFormats.FileDrop)) return false;
        if (data.GetData(DataFormats.FileDrop) is not string[] paths) return false;
        foreach (var p in paths)
        {
            if (Directory.Exists(p)) continue;
            if (File.Exists(p) && string.Equals(Path.GetExtension(p), ".pdf", StringComparison.OrdinalIgnoreCase))
                files.Add(p);
        }
        return files.Count > 0;
    }

    // ------------------------------------------------------------------ keyboard

    private static bool IsTextInputFocused()
    {
        var f = Keyboard.FocusedElement;
        return f is TextBoxBase || f is PasswordBox || f is ComboBox;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (OverlayRoot.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape && _overlayTcs is not null)
            {
                CloseOverlay(null);
                e.Handled = true;
            }
            return;
        }

        var mods = Keyboard.Modifiers;
        bool ctrl = (mods & ModifierKeys.Control) != 0;
        bool shift = (mods & ModifierKeys.Shift) != 0;
        bool alt = (mods & ModifierKeys.Alt) != 0;

        if (ctrl)
        {
            switch (e.Key)
            {
                case Key.O: e.Handled = true; _ = OpenFileDialogAsync(); return;
                case Key.S:
                    e.Handled = true;
                    if (shift) _ = SaveAsAsync();
                    else _ = SaveActiveAsync();
                    return;
                case Key.P: e.Handled = true; _ = PrintAsync(); return;
                case Key.W: e.Handled = true; if (_active is not null) _ = CloseSessionWithPromptAsync(_active); return;
                case Key.Tab: e.Handled = true; CycleTab(shift ? -1 : 1); return;
                case Key.F: e.Handled = true; OpenFind(); return;
                case Key.L: e.Handled = true; ToggleReadMode(); return;
                case Key.H when shift: e.Handled = true; ToggleAutoScroll(); return;
                case Key.V when shift: e.Handled = true; ToggleReadAloud(); return;
                case Key.G: e.Handled = true; _ = GoToPageAsync(); return;
                case Key.D: e.Handled = true; _ = ShowPropertiesAsync(); return;
                case Key.Z:
                    if (!IsTextInputFocused()) { e.Handled = true; if (shift) _ = RedoAsync(); else _ = UndoAsync(); }
                    return;
                case Key.Y:
                    if (!IsTextInputFocused()) { e.Handled = true; _ = RedoAsync(); }
                    return;
                case Key.C:
                    if (!IsTextInputFocused()) { e.Handled = true; CopySelectionToClipboard(); }
                    return;
                case Key.OemPlus:
                case Key.Add:
                    e.Handled = true; if (_active is not null) DocView.ZoomIn(); return;
                case Key.OemMinus:
                case Key.Subtract:
                    e.Handled = true; if (_active is not null) DocView.ZoomOut(); return;
                case Key.D0:
                case Key.NumPad0:
                    e.Handled = true; if (_active is not null) { DocView.SetZoomMode(ZoomMode.FitPage); DocView.NavigateToPage(_active.CurrentPage); } return;
                case Key.D1:
                case Key.NumPad1:
                    e.Handled = true; if (_active is not null) DocView.SetZoom(1.0, ZoomMode.Custom); return;
                case Key.D2:
                case Key.NumPad2:
                    e.Handled = true; if (_active is not null) DocView.SetZoomMode(ZoomMode.FitWidth); return;
                case Key.R:
                    e.Handled = true; if (_active is not null) DocView.RotateView(shift ? -1 : 1); return;
            }
            return;
        }
        if (alt)
        {
            // With Alt held WPF reports the real key in SystemKey (e.Key is Key.System).
            var sysKey = e.Key == Key.System ? e.SystemKey : e.Key;
            if (!ctrl && sysKey == Key.Left) { e.Handled = true; DocView.GoBack(); }
            else if (!ctrl && sysKey == Key.Right) { e.Handled = true; DocView.GoForward(); }
            return;
        }

        if (e.Key == Key.F1)
        {
            e.Handled = true;
            _ = ShowShortcutsAsync();
            return;
        }
        if (e.Key == Key.F3)
        {
            if (_findOpen || (_active is not null && !IsTextInputFocused()))
            {
                e.Handled = true;
                if (shift) FindPrevious(); else FindNext();
            }
            return;
        }
        if (IsTextInputFocused()) return;

        if (e.Key == Key.Space && _active is not null)
        {
            // Let keyboard-focused buttons keep their normal Space-to-press behaviour.
            if (Keyboard.FocusedElement is not ButtonBase)
            {
                DocView.SpaceHeld = true;
                e.Handled = true;
            }
            return;
        }

        switch (e.Key)
        {
            case Key.Escape:
                if (StopReadAloudIfActive()) { e.Handled = true; }
                else if (_autoScrollActive) { StopAutoScroll(); e.Handled = true; }
                else if (_findOpen) { CloseFind(clearHighlights: true); e.Handled = true; }
                else if (_readMode) { ExitReadMode(); e.Handled = true; }
                else if (DocView.HasSelection) { DocView.ClearSelection(); e.Handled = true; }
                else if (_activeTool != ToolKind.Select) { SetActiveTool(ToolKind.Select); e.Handled = true; }
                break;
            case Key.V: SetActiveTool(ToolKind.Select); e.Handled = true; break;
            case Key.Z: SetActiveTool(_activeTool == ToolKind.MarqueeZoom ? ToolKind.Select : ToolKind.MarqueeZoom); e.Handled = true; break;
            case Key.H: SetActiveTool(ToolKind.Hand); e.Handled = true; break;
            case Key.M: SetActiveTool(ToolKind.Highlight); e.Handled = true; break;
            case Key.U: SetActiveTool(ToolKind.Underline); e.Handled = true; break;
            case Key.S: SetActiveTool(ToolKind.Strikeout); e.Handled = true; break;
            case Key.P: SetActiveTool(ToolKind.Ink); e.Handled = true; break;
            case Key.N: SetActiveTool(ToolKind.Note); e.Handled = true; break;
            case Key.E: SetActiveTool(ToolKind.Erase); e.Handled = true; break;
            case Key.T: SetActiveTool(ToolKind.Typewriter); e.Handled = true; break;
            case Key.K: SetActiveTool(ToolKind.Stamp); e.Handled = true; break;
            case Key.F: SetActiveTool(ToolKind.Form); e.Handled = true; break;
            case Key.R:
                if (_active is not null) { DocView.RotateView(shift ? -1 : 1); e.Handled = true; }
                break;
        }
    }

    private void Window_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && DocView.SpaceHeld)
        {
            DocView.SpaceHeld = false;
            e.Handled = true;
        }
    }
}
