using System.Windows;
using System.Windows.Threading;
using PdfReader.App.Models;
using PdfReader.App.Services;

namespace PdfReader.App;

/// <summary>
/// View enhancements: navigation history buttons, page layouts, full-screen read mode and
/// auto-scroll. Keyboard shortcuts and menu items route here.
/// </summary>
public partial class MainWindow
{
    // ------------------------------------------------------------------ navigation history

    private void BackButton_Click(object sender, RoutedEventArgs e) => DocView.GoBack();
    private void ForwardButton_Click(object sender, RoutedEventArgs e) => DocView.GoForward();

    private void UpdateHistoryUi()
    {
        if (BackButton is null) return;
        BackButton.IsEnabled = DocView.CanGoBack;
        ForwardButton.IsEnabled = DocView.CanGoForward;
    }

    // ------------------------------------------------------------------ page layout

    private void PageLayout_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.MenuItem { Tag: string tag }) return;
        if (!Enum.TryParse<PageLayout>(tag, true, out var layout)) return;
        ApplyPageLayout(layout, persist: true);
    }

    private void ApplyPageLayout(PageLayout layout, bool persist)
    {
        DocView.SetPageLayout(layout);
        UpdateLayoutUi();
        if (persist)
        {
            AppState.Current.Settings.DefaultPageLayout = layout.ToString();
            AppState.Current.Save();
            string label = layout switch
            {
                PageLayout.SinglePage => "Single page layout",
                PageLayout.TwoPage => "Two-page layout",
                PageLayout.TwoPageCover => "Two-page layout with cover",
                _ => "Continuous scrolling",
            };
            ShowToast(label, ToastKind.Info);
        }
    }

    private static string PageLayoutName(PageLayout layout) => layout switch
    {
        PageLayout.SinglePage => "Single page",
        PageLayout.TwoPage => "Two pages",
        PageLayout.TwoPageCover => "Two pages with cover",
        _ => "Continuous",
    };

    private void UpdateLayoutUi()
    {
        if (LayoutContinuousItem is null) return;
        var l = DocView.PageLayout;
        LayoutContinuousItem.IsChecked = l == PageLayout.Continuous;
        LayoutSingleItem.IsChecked = l == PageLayout.SinglePage;
        LayoutTwoPageItem.IsChecked = l == PageLayout.TwoPage;
        LayoutTwoPageCoverItem.IsChecked = l == PageLayout.TwoPageCover;
    }

    // ------------------------------------------------------------------ read mode (full screen)

    private bool _readMode;
    private WindowState _preReadWindowState;
    private WindowStyle _preReadWindowStyle;
    private ResizeMode _preReadResizeMode;
    private bool _preReadTopmost;
    private bool _preReadSidebarVisible;

    private void ReadMode_Click(object sender, RoutedEventArgs e) => ToggleReadMode();
    private void ExitReadMode_Click(object sender, RoutedEventArgs e) => ExitReadMode();

    private void ToggleReadMode()
    {
        if (_readMode) ExitReadMode();
        else EnterReadMode();
    }

    private void EnterReadMode()
    {
        if (_readMode) return;
        _readMode = true;
        _preReadWindowState = WindowState;
        _preReadWindowStyle = WindowStyle;
        _preReadResizeMode = ResizeMode;
        _preReadTopmost = Topmost;
        _preReadSidebarVisible = _sidebarVisible;

        ClosePalette();
        CloseFind(clearHighlights: false, restoreFocus: false);
        SetSidebarVisible(false, persist: false);

        AppTitleBar.Visibility = Visibility.Collapsed;
        CommandBar.Visibility = Visibility.Collapsed;
        StatusBarHost.Visibility = Visibility.Collapsed;
        FindBar.Visibility = Visibility.Collapsed;
        ReadModeExitButton.Visibility = Visibility.Visible;
        try
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            WindowState = WindowState.Maximized;
        }
        catch
        {
            // If the window manager refuses a borderless window, keep the chrome hidden and maximised.
            WindowState = WindowState.Maximized;
        }
        UpdateReadModeUi();
        DocView.Focus();
        ShowToast("Read mode — press Esc to exit", ToastKind.Info);
    }

    private void ExitReadMode()
    {
        if (!_readMode) return;
        _readMode = false;
        ReadModeExitButton.Visibility = Visibility.Collapsed;
        try
        {
            WindowState = WindowState.Normal;
            WindowStyle = _preReadWindowStyle == WindowStyle.None ? WindowStyle.SingleBorderWindow : _preReadWindowStyle;
            ResizeMode = _preReadResizeMode == ResizeMode.NoResize ? ResizeMode.CanResize : _preReadResizeMode;
            Topmost = _preReadTopmost;
        }
        catch { }
        AppTitleBar.Visibility = Visibility.Visible;
        CommandBar.Visibility = Visibility.Visible;
        StatusBarHost.Visibility = Visibility.Visible;
        SetSidebarVisible(_preReadSidebarVisible, persist: false);
        try { WindowState = _preReadWindowState; } catch { }
        UpdateReadModeUi();
        UpdateAllUi();
        DocView.Focus();
    }

    private void UpdateReadModeUi()
    {
        if (ReadModeItem is not null) ReadModeItem.Header = _readMode ? "Exit read mode" : "Read mode (full screen)";
    }

    // ------------------------------------------------------------------ auto-scroll

    private readonly DispatcherTimer _autoScrollTimer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private bool _autoScrollActive;
    private long _autoScrollLastTick;
    private bool _autoScrollWired;

    private void EnsureAutoScrollTimer()
    {
        if (_autoScrollWired) return;
        _autoScrollWired = true;
        _autoScrollTimer.Tick += (_, _) => AutoScrollTick();
    }

    private void AutoScroll_Click(object sender, RoutedEventArgs e) => ToggleAutoScroll();

    private void ToggleAutoScroll()
    {
        if (_autoScrollActive) StopAutoScroll();
        else StartAutoScroll();
    }

    private void StartAutoScroll()
    {
        var s = _active;
        if (s is null || DocView.Session is null) return;
        EnsureAutoScrollTimer();
        _autoScrollActive = true;
        _autoScrollLastTick = Environment.TickCount64;
        _autoScrollTimer.Start();
        UpdateAutoScrollUi();
        ShowToast("Auto-scrolling — Ctrl+Shift+H to pause, Esc to stop", ToastKind.Info);
    }

    private void StopAutoScroll(bool silent = false)
    {
        if (!_autoScrollActive) return;
        _autoScrollActive = false;
        _autoScrollTimer.Stop();
        UpdateAutoScrollUi();
        if (!silent) ShowToast("Auto-scroll stopped", ToastKind.Info);
    }

    private void AutoScrollTick()
    {
        if (!_autoScrollActive || DocView.Session is null || _active is null || _overlayTcs is not null)
        {
            _autoScrollLastTick = Environment.TickCount64;
            return;
        }
        long now = Environment.TickCount64;
        double dt = Math.Clamp((now - _autoScrollLastTick) / 1000.0, 0.0, 0.25);
        _autoScrollLastTick = now;
        double speed = Math.Clamp(AppState.Current.Settings.AutoScrollSpeed, 10, 200);
        if (!DocView.AutoScrollBy(speed * dt))
        {
            StopAutoScroll(silent: true);
            ShowToast("Reached the end of the document", ToastKind.Info);
        }
    }

    private void UpdateAutoScrollUi()
    {
        if (AutoScrollItem is not null) AutoScrollItem.IsChecked = _autoScrollActive;
    }

    // ------------------------------------------------------------------ initialisation

    /// <summary>Wires view-level state that depends on controls created by the XAML loader.</summary>
    private void InitializeViewEnhancements()
    {
        var settings = AppState.Current.Settings;
        DocView.HistoryChanged += (_, _) => UpdateHistoryUi();
        EnsureAutoScrollTimer();
        if (Enum.TryParse<PageLayout>(settings.DefaultPageLayout, true, out var layout))
            DocView.SetPageLayout(layout);
        UpdateLayoutUi();
        UpdateHistoryUi();
        UpdateAutoScrollUi();
        UpdateSpeechUi();
    }
}
