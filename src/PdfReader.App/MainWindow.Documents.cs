using System.IO;
using System.Windows;
using Microsoft.Win32;
using PdfReader.App.Controls;
using PdfReader.App.Models;
using PdfReader.App.Services;
using PdfReader.Core.Pdf;

namespace PdfReader.App;

public partial class MainWindow
{
    // ------------------------------------------------------------------ opening documents

    /// <summary>Queues a path to open once the window is ready (CLI argument or file association).</summary>
    public void QueueOpenPath(string path)
    {
        Dispatcher.BeginInvoke(new Action(() => _ = OpenPathAsync(path)));
    }

    /// <summary>Brings the window to the foreground and opens any files forwarded by a second launch.</summary>
    public void ActivateFromExternalInstance(IReadOnlyList<string> paths)
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Topmost = true;
        Topmost = false;
        Activate();
        Focus();
        if (paths.Count == 0) return;
        if (!_loaded)
        {
            RoutedEventHandler? onLoaded = null;
            onLoaded = (_, _) =>
            {
                Loaded -= onLoaded;
                foreach (var path in paths) QueueOpenPath(path);
            };
            Loaded += onLoaded;
            return;
        }
        foreach (var path in paths) QueueOpenPath(path);
    }

    private async Task OpenFileDialogAsync()
    {
        if (_overlayTcs is not null) return;
        var dialog = new OpenFileDialog
        {
            Title = "Open PDF",
            Filter = "PDF documents (*.pdf)|*.pdf|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        foreach (var file in dialog.FileNames) await OpenPathAsync(file);
    }

    /// <summary>Opens one or more paths sequentially; extra requests made while busy are queued.</summary>
    private async Task OpenPathAsync(string path)
    {
        _pendingPath = path;
        if (_openInProgress) return;
        _openInProgress = true;
        try
        {
            while (_pendingPath is not null)
            {
                var next = _pendingPath;
                _pendingPath = null;
                await OpenOneAsync(next);
            }
        }
        finally { _openInProgress = false; }
    }

    private async Task OpenOneAsync(string path)
    {
        string full;
        try { full = Path.GetFullPath(path); }
        catch
        {
            await ShowAlertAsync("Couldn't open document", "That path is not valid.");
            return;
        }

        if (!File.Exists(full))
        {
            AppState.Current.RemoveRecent(full);
            RenderRecent();
            await ShowAlertAsync("File not found", $"“{full}” can no longer be found. It may have been moved, renamed or deleted.");
            return;
        }

        var existing = _sessions.FirstOrDefault(x => string.Equals(SafeFullPath(x.FilePath), full, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            ActivateSession(existing);
            return;
        }

        DocumentInfo info;
        string? password = null;
        while (true)
        {
            try
            {
                info = await PdfEngine.Instance.OpenAsync(full, password);
                break;
            }
            catch (PdfPasswordException ex)
            {
                string? entered = await ShowPasswordAsync(Path.GetFileName(full),
                    ex.WasIncorrect ? "Incorrect password. Please try again." : null);
                if (entered is null) return;
                password = entered;
            }
            catch (Exception ex)
            {
                await ShowAlertAsync("Couldn't open document", FriendlyError(ex));
                return;
            }
        }

        try
        {
            var outline = await PdfEngine.Instance.GetOutlineAsync(info.Id);
            var session = new DocumentSession(info, password);
            session.PropertyChanged += (_, args) =>
            {
                if (!ReferenceEquals(_active, session)) return;
                if (args.PropertyName is nameof(DocumentSession.IsDirty) or nameof(DocumentSession.CanUndo) or nameof(DocumentSession.CanRedo) or null or "")
                {
                    UpdateTitleUi();
                    UpdateStatusBar();
                }
            };
            _outlineItems[session] = FlattenOutline(outline, 0);
            _thumbItems[session] = Enumerable.Range(0, info.PageCount).Select(i => new PageThumbVm(session, i)).ToList();
            session.PagesChanged += () => OnSessionPagesChanged(session);
            session.PageMutated += _ => OnSessionPageMutated(session);
            _sessions.Add(session);
            RebuildTabs();
            ActivateSession(session);
            if (session.IsRestricted)
                ShowToast("Opened with restricted permissions", ToastKind.Warning);
            else
                ShowToast($"Opened {info.FileName}");
        }
        catch (Exception ex)
        {
            try { await PdfEngine.Instance.CloseAsync(info.Id); } catch { }
            await ShowAlertAsync("Couldn't open document", FriendlyError(ex));
        }
    }

    private static string SafeFullPath(string path)
    {
        try { return Path.GetFullPath(path); } catch { return path; }
    }

    private static List<OutlineItemVm> FlattenOutline(IReadOnlyList<OutlineNode> nodes, int depth)
    {
        var list = new List<OutlineItemVm>();
        void Walk(IReadOnlyList<OutlineNode> level, int d)
        {
            foreach (var n in level)
            {
                string? label = n.PageIndex >= 0 && n.PageIndex < 1_000_000 ? $"Page {n.PageIndex + 1}" : null;
                list.Add(new OutlineItemVm(n.Title, Math.Min(d, 10), n, label));
                if (n.Children.Count > 0) Walk(n.Children, d + 1);
            }
        }
        Walk(nodes, depth);
        return list;
    }

    // ------------------------------------------------------------------ closing documents

    private async Task<bool> CloseSessionWithPromptAsync(DocumentSession s)
    {
        if (!_sessions.Contains(s)) return false;
        if (s.IsDirty)
        {
            if (_active != s) ActivateSession(s);
            var choice = await ConfirmCloseAsync(s);
            if (choice == ConfirmChoice.Cancel) return false;
            if (choice == ConfirmChoice.Save && !await SaveSessionAsync(s)) return false;
        }
        await CloseSessionAsync(s);
        return true;
    }

    private async Task CloseSessionAsync(DocumentSession s)
    {
        if (!_sessions.Contains(s)) return;
        try { await PdfEngine.Instance.CloseAsync(s.DocumentId); } catch { }

        int index = _sessions.IndexOf(s);
        _sessions.Remove(s);
        _outlineItems.Remove(s);
        _thumbItems.Remove(s);
        _commentItems.Remove(s);
        RemoveSearchForClosedSession(s);
        bool wasActive = _active == s;

        if (wasActive)
        {
            _active = _sessions.Count > 0 ? _sessions[Math.Clamp(index, 0, _sessions.Count - 1)] : null;
            RebuildTabs();
            ActivateSession(_active);
        }
        else
        {
            RebuildTabs();
            UpdateAllUi();
        }
    }

    // ------------------------------------------------------------------ saving

    private async Task<bool> SaveActiveAsync()
        => _active is null ? false : await SaveSessionAsync(_active);

    private async Task<bool> SaveSessionAsync(DocumentSession s)
    {
        try
        {
            await s.SaveAsync(s.FilePath);
            AppState.Current.AddRecent(s.Info);
            RebuildTabs();
            if (_active == s) UpdateAllUi();
            ShowToast("Saved changes");
            return true;
        }
        catch (Exception ex)
        {
            await ShowAlertAsync("Couldn't save changes", FriendlyError(ex));
            return false;
        }
    }

    private async Task<bool> SaveAsAsync()
    {
        var s = _active;
        if (s is null) return false;
        var dialog = new SaveFileDialog
        {
            Title = "Save a copy",
            FileName = s.FileName,
            Filter = "PDF documents (*.pdf)|*.pdf",
            DefaultExt = ".pdf",
            AddExtension = true,
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog(this) != true) return false;
        string target = dialog.FileName;
        if (string.Equals(SafeFullPath(target), SafeFullPath(s.FilePath), StringComparison.OrdinalIgnoreCase))
            return await SaveSessionAsync(s);
        try
        {
            await s.SaveAsync(target);
            AppState.Current.AddRecent(s.Info);
            RebuildTabs();
            UpdateAllUi();
            ShowToast($"Saved a copy to {Path.GetFileName(target)}");
            return true;
        }
        catch (Exception ex)
        {
            await ShowAlertAsync("Couldn't save a copy", FriendlyError(ex));
            return false;
        }
    }

    private static string FriendlyError(Exception ex) => ex switch
    {
        PdfException pe when !string.IsNullOrWhiteSpace(pe.Message) => pe.Message,
        OutOfMemoryException => "Folio ran out of memory while processing this document. Close other documents or applications and try again - the file itself is unchanged.",
        UnauthorizedAccessException => "Access was denied. Check the file's permissions or choose another location.",
        IOException io when !string.IsNullOrWhiteSpace(io.Message) => io.Message,
        _ => string.IsNullOrWhiteSpace(ex.Message) ? "An unexpected problem occurred." : ex.Message,
    };

    // ------------------------------------------------------------------ dialog helpers

    private Task ShowAlertAsync(string title, string message)
        => ShowOverlayAsync<object>(Dialogs.BuildAlert(title, message, () => CloseOverlay(null)));

    private Task<string?> ShowPasswordAsync(string fileName, string? message)
        => ShowOverlayAsync<string?>(Dialogs.BuildPassword(fileName, message, pwd => CloseOverlay(pwd)));

    private Task<string?> ShowNoteDialogAsync(string title, string initial, bool isNew, string hint)
        => ShowOverlayAsync<string?>(Dialogs.BuildNote(title, initial, isNew, hint, text => CloseOverlay(text)));

    private async Task<ConfirmChoice> ConfirmCloseAsync(DocumentSession s)
        => await ShowOverlayAsync<ConfirmChoice>(Dialogs.BuildConfirmSave(s.FileName, c => CloseOverlay(c)));

    private async Task ShowPropertiesAsync()
    {
        var s = _active;
        if (s is null) return;
        await ShowOverlayAsync<object>(Dialogs.BuildProperties(s, () => CloseOverlay(null)));
    }

    private async Task ShowSettingsAsync()
    {
        var settings = AppState.Current.Settings;
        var defaultZoom = Enum.TryParse<ZoomMode>(settings.DefaultZoomMode, true, out var zm) ? zm : ZoomMode.FitWidth;
        var layout = Enum.TryParse<PageLayout>(settings.DefaultPageLayout, true, out var pl) ? pl : PageLayout.Continuous;
        IReadOnlyList<VoiceOption> voices;
        try { voices = _speech.GetVoices(); } catch { voices = Array.Empty<VoiceOption>(); }
        await ShowOverlayAsync<object>(Dialogs.BuildSettings(
            App.CurrentPreference,
            defaultZoom,
            pref =>
            {
                App.ApplyThemePreference(pref);
                UpdateThemeUi();
            },
            mode =>
            {
                settings.DefaultZoomMode = mode.ToString();
                AppState.Current.Save();
                ShowToast($"New tabs will open with {mode switch { ZoomMode.FitWidth => "fit width", ZoomMode.FitPage => "fit page", _ => "actual size" }}", ToastKind.Info);
            },
            () => CloseOverlay(null),
            layout,
            lay =>
            {
                settings.DefaultPageLayout = lay.ToString();
                AppState.Current.Save();
                if (_active is not null) ApplyPageLayout(lay, persist: false);
                ShowToast($"Page layout: {PageLayoutName(lay)}", ToastKind.Info);
            },
            settings.AutoScrollSpeed,
            speed =>
            {
                settings.AutoScrollSpeed = Math.Clamp(Math.Round(speed), 10, 200);
                AppState.Current.Save();
            },
            voices,
            settings.SpeechVoice,
            settings.SpeechRate,
            settings.SpeechVolume,
            voice =>
            {
                settings.SpeechVoice = voice ?? "";
                AppState.Current.Save();
                StopReadAloud(silent: true);
            },
            rate =>
            {
                settings.SpeechRate = Math.Clamp(rate, -10, 10);
                AppState.Current.Save();
            },
            volume =>
            {
                settings.SpeechVolume = Math.Clamp(volume, 0, 100);
                AppState.Current.Save();
            }));
    }

    private async Task ShowShortcutsAsync()
    {
        await ShowOverlayAsync<object>(Dialogs.BuildShortcuts(() => CloseOverlay(null)));
    }

    private async Task ShowAboutAsync()
    {
        await ShowOverlayAsync<object>(Dialogs.BuildAbout(() => CloseOverlay(null)));
    }

    private async Task GoToPageAsync()
    {
        var s = _active;
        if (s is null) return;
        var page = await ShowOverlayAsync<int?>(Dialogs.BuildGoTo(s.PageCount, s.CurrentPage, p => CloseOverlay(p)));
        if (page is int target)
        {
            DocView.NavigateToPage(target);
            DocView.Focus();
        }
    }
}
