using System.Windows;
using System.Windows.Threading;
using PdfReader.App.Controls;
using PdfReader.App.Models;
using PdfReader.App.Services;
using PdfReader.Core.Pdf;

namespace PdfReader.App;

/// <summary>
/// Read Aloud: speaks the selected text, or the current page onward, using the installed
/// Windows SAPI voice. The word being spoken is highlighted on the canvas and kept in view.
/// </summary>
public partial class MainWindow
{
    private readonly SpeechService _speech = new();
    private bool _speechHooked;
    private bool _readAloudActive;
    private bool _speechSelectionOnly;
    private DocumentSession? _speechSession;
    private int _speechPage = -1;
    private int[]? _speechMap;

    private void EnsureSpeechHooked()
    {
        if (_speechHooked) return;
        _speechHooked = true;
        _speech.WordSpoken += (pos, count) => RunOnUi(() => OnSpeechWord(pos, count));
        _speech.Finished += () => RunOnUi(OnSpeechFinished);
        _speech.StateChanged += () => RunOnUi(UpdateSpeechUi);
    }

    private void RunOnUi(Action action)
    {
        if (Dispatcher.CheckAccess()) action();
        else _ = Dispatcher.BeginInvoke(DispatcherPriority.Normal, action);
    }

    private void ReadAloud_Click(object sender, RoutedEventArgs e) => _ = ToggleReadAloudFromMenuAsync();
    private void StopReadAloud_Click(object sender, RoutedEventArgs e) => StopReadAloud();

    private void ToggleReadAloud() => _ = ToggleReadAloudFromMenuAsync();

    private async Task ToggleReadAloudFromMenuAsync()
    {
        EnsureSpeechHooked();
        var s = _active;
        if (s is null) return;
        if (_readAloudActive && _speech.IsSpeaking)
        {
            if (_speech.IsPaused)
            {
                _speech.Resume();
                ShowToast("Reading aloud…", ToastKind.Info);
            }
            else
            {
                _speech.Pause();
                ShowToast("Read aloud paused — Ctrl+Shift+V to resume, Esc to stop", ToastKind.Info);
            }
            UpdateSpeechUi();
            return;
        }
        await StartReadAloudAsync(s);
    }

    private async Task StartReadAloudAsync(DocumentSession s)
    {
        EnsureSpeechHooked();
        if (_readAloudActive) StopReadAloud(silent: true);

        bool fromSelection = DocView.SelectionBounds is not null;
        int page, start, end;
        if (DocView.SelectionBounds is { } sel)
        {
            page = Math.Clamp(sel.Page, 0, Math.Max(0, s.PageCount - 1));
            start = sel.Start;
            end = sel.End;
        }
        else
        {
            page = Math.Clamp(s.CurrentPage, 0, Math.Max(0, s.PageCount - 1));
            start = 0;
            end = int.MaxValue;
        }

        PageText text;
        try { text = await s.GetTextAsync(page); }
        catch (Exception ex)
        {
            ShowToast("Read aloud couldn't read this page: " + FriendlyError(ex), ToastKind.Warning);
            return;
        }
        if (!ReferenceEquals(_active, s) || !_sessions.Contains(s)) return;

        if (text.Chars.Length == 0)
        {
            if (fromSelection)
            {
                ShowToast("There is no text to read in the selection", ToastKind.Warning);
                return;
            }
            int found = -1;
            for (int p = page + 1; p < s.PageCount; p++)
            {
                try
                {
                    var candidate = await s.GetTextAsync(p);
                    if (!ReferenceEquals(_active, s) || !_sessions.Contains(s)) return;
                    if (candidate.Chars.Length > 0) { found = p; text = candidate; break; }
                }
                catch { /* skip unreadable pages */ }
            }
            if (found < 0)
            {
                ShowToast("There's no extractable text to read aloud from here. Scanned pages need OCR.", ToastKind.Warning);
                return;
            }
            page = found;
            start = 0;
            end = text.Chars.Length - 1;
        }

        start = Math.Clamp(start, 0, text.Chars.Length - 1);
        end = Math.Clamp(end, start, text.Chars.Length - 1);
        _speechSelectionOnly = fromSelection;
        if (!SpeakRange(s, page, text, start, end))
        {
            ShowToast("Read aloud isn't available. Check that a Windows speech voice and audio output are installed.", ToastKind.Warning);
            return;
        }
        ShowToast("Reading aloud — Ctrl+Shift+V to pause, Esc to stop", ToastKind.Info);
    }

    /// <summary>Builds the speakable string for a character range and starts speaking it.</summary>
    private bool SpeakRange(DocumentSession s, int page, PageText text, int start, int end)
    {
        var sb = new System.Text.StringBuilder(Math.Max(16, end - start + 1));
        var map = new List<int>(end - start + 1);
        for (int i = start; i <= end; i++)
        {
            var c = text.Chars[i];
            string piece = c.IsLineBreak ? " " : c.AsString();
            if (piece.Length == 0) continue;
            for (int k = 0; k < piece.Length; k++) map.Add(i);
            sb.Append(piece);
        }
        if (map.Count == 0) return false;
        string spoken = sb.ToString();
        if (string.IsNullOrWhiteSpace(spoken)) return false;

        var settings = AppState.Current.Settings;
        _speechSession = s;
        _speechPage = page;
        _speechMap = map.ToArray();
        DocView.SetSpeechHighlight(-1, -1, -1);
        if (!_speech.Speak(spoken, settings.SpeechVoice, settings.SpeechRate, settings.SpeechVolume))
            return false;
        _readAloudActive = true;
        UpdateSpeechUi();
        return true;
    }

    private void OnSpeechWord(int position, int count)
    {
        if (!_readAloudActive || _speechSession is null || _speechPage < 0) return;
        if (_speechMap is not { Length: > 0 } map) return;
        if (!ReferenceEquals(_active, _speechSession)) return;
        if (position < 0) position = 0;
        if (position >= map.Length) return;
        int last = Math.Clamp(position + Math.Max(1, count) - 1, position, map.Length - 1);
        int startChar = map[position], endChar = map[last];
        DocView.SetSpeechHighlight(_speechPage, startChar, endChar);
        if (_speechSession.TryGetText(_speechPage, out var pageText))
        {
            var rects = DocumentView.BuildRangeRects(pageText, startChar, endChar, 0.9, 0.6);
            if (rects.Count > 0)
            {
                double l = rects.Min(r => r.X), t = rects.Min(r => r.Y);
                double r = rects.Max(r => r.Right), b = rects.Max(r => r.Bottom);
                DocView.EnsureVisible(_speechPage, PdfRect.FromEdges(l, t, r, b));
            }
        }
    }

    private void OnSpeechFinished()
    {
        if (!_readAloudActive) return;
        var s = _speechSession;
        int finishedPage = _speechPage;
        DocView.SetSpeechHighlight(-1, -1, -1);
        if (s is null || !_sessions.Contains(s) || _speechSelectionOnly)
        {
            StopReadAloud(silent: true);
            ShowToast("Finished reading aloud", ToastKind.Info);
            return;
        }
        _ = ContinueReadingAsync(s, finishedPage);
    }

    private async Task ContinueReadingAsync(DocumentSession s, int afterPage)
    {
        for (int p = afterPage + 1; p < s.PageCount; p++)
        {
            if (!_readAloudActive || !ReferenceEquals(_speechSession, s)) return;
            PageText text;
            try { text = await s.GetTextAsync(p); }
            catch { continue; }
            if (!_readAloudActive || !ReferenceEquals(_speechSession, s)) return;
            if (text.Chars.Length == 0) continue;
            if (SpeakRange(s, p, text, 0, text.Chars.Length - 1)) return;
        }
        bool wasActive = _readAloudActive;
        StopReadAloud(silent: true);
        if (wasActive) ShowToast("Finished reading aloud", ToastKind.Info);
    }

    private void StopReadAloud(bool silent = false)
    {
        bool wasActive = _readAloudActive || _speech.IsSpeaking || _speech.IsPaused;
        _readAloudActive = false;
        _speechSelectionOnly = false;
        _speechSession = null;
        _speechPage = -1;
        _speechMap = null;
        _speech.Stop();
        DocView.SetSpeechHighlight(-1, -1, -1);
        UpdateSpeechUi();
        if (wasActive && !silent) ShowToast("Stopped reading aloud", ToastKind.Info);
    }

    /// <summary>Stops speech if anything is active; returns true when it handled the request (for Esc).</summary>
    private bool StopReadAloudIfActive()
    {
        if (!_readAloudActive && !_speech.IsSpeaking && !_speech.IsPaused) return false;
        StopReadAloud();
        return true;
    }

    private void UpdateSpeechUi()
    {
        if (ReadAloudItem is null) return;
        if (_readAloudActive && _speech.IsPaused) ReadAloudItem.Header = "Resume reading aloud";
        else if (_readAloudActive) ReadAloudItem.Header = "Pause reading aloud";
        else ReadAloudItem.Header = "Read aloud from here";
        if (StopReadAloudItem is not null)
            StopReadAloudItem.IsEnabled = _readAloudActive || _speech.IsSpeaking || _speech.IsPaused;
    }
}
