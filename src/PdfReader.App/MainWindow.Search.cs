using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using PdfReader.App.Controls;
using PdfReader.App.Models;
using PdfReader.App.Services;
using PdfReader.Core.Pdf;

namespace PdfReader.App;

public partial class MainWindow
{
    private readonly DispatcherTimer _searchDebounce = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private bool _searchTimersWired;
    private bool _findOpen;
    private CancellationTokenSource? _searchCts;
    private int _searchGeneration;
    private List<SearchHit> _searchHits = new();
    private int _searchIndex = -1;

    private void InitializeSearchTimers()
    {
        if (_searchTimersWired) return;
        _searchTimersWired = true;
        _searchDebounce.Tick += (_, _) =>
        {
            _searchDebounce.Stop();
            _ = RunSearchAsync(FindBox.Text);
        };
    }

    private void OpenFind()
    {
        if (_active is null) return;
        _findOpen = true;
        FindBar.Visibility = Visibility.Visible;
        FindBox.Focus();
        FindBox.SelectAll();
        if (!string.IsNullOrEmpty(FindBox.Text))
        {
            _ = RunSearchAsync(FindBox.Text);
        }
    }

    private void CloseFind(bool clearHighlights, bool restoreFocus = true)
    {
        bool wasOpen = _findOpen || FindBar.Visibility == Visibility.Visible;
        _findOpen = false;
        _searchDebounce.Stop();
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
        _searchGeneration++;
        _searchHits.Clear();
        _searchIndex = -1;
        if (FindBar is not null)
        {
            FindBar.Visibility = Visibility.Collapsed;
            FindCountText.Text = "";
            DocView.SetSearchHighlights(null);
        }
        if (restoreFocus && wasOpen && _active is not null) DocView.Focus();
    }

    private void FindBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_findOpen) return;
        InitializeSearchTimers();
        _searchDebounce.Stop();
        _searchCts?.Cancel();
        _searchGeneration++;
        _searchHits.Clear();
        _searchIndex = -1;
        DocView.SetSearchHighlights(null);
        UpdateFindCount();
        if (!string.IsNullOrEmpty(FindBox.Text))
        {
            FindCountText.Text = "…";
            _searchDebounce.Start();
        }
    }

    private void FindBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter || e.Key == Key.F3)
        {
            e.Handled = true;
            bool previous = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            if (_searchDebounce.IsEnabled)
            {
                _searchDebounce.Stop();
                _ = SearchThenStepAsync(previous);
            }
            else
            {
                if (previous) FindPrevious(); else FindNext();
            }
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseFind(clearHighlights: true);
        }
    }

    private async Task SearchThenStepAsync(bool previous)
    {
        await RunSearchAsync(FindBox.Text);
        if (_findOpen && _searchHits.Count > 0)
        {
            if (_searchIndex < 0) _searchIndex = 0;
            NavigateToCurrentHit();
        }
    }

    private async Task RunSearchAsync(string rawQuery)
    {
        var s = _active;
        string query = rawQuery;
        int generation = ++_searchGeneration;
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;

        if (string.IsNullOrWhiteSpace(query) || s is null)
        {
            if (generation == _searchGeneration && _findOpen)
            {
                _searchHits.Clear();
                _searchIndex = -1;
                DocView.SetSearchHighlights(null);
                UpdateFindCount();
            }
            return;
        }

        var cts = new CancellationTokenSource();
        _searchCts = cts;
        var hits = new List<SearchHit>();
        int startPage = Math.Clamp(s.CurrentPage, 0, Math.Max(0, s.PageCount - 1));
        try
        {
            for (int offset = 0; offset < s.PageCount; offset++)
            {
                cts.Token.ThrowIfCancellationRequested();
                int page = (startPage + offset) % s.PageCount;
                PageText text;
                try { text = await s.GetTextAsync(page); }
                catch { continue; }

                if (generation != _searchGeneration || !ReferenceEquals(_active, s)) return;
                cts.Token.ThrowIfCancellationRequested();
                FindMatchesOnPage(page, text, query, hits);
            }

            if (generation != _searchGeneration || !ReferenceEquals(_active, s)) return;
            _searchHits = hits;
            _searchIndex = hits.Count > 0 ? 0 : -1;
            UpdateFindCount();
            ApplySearchHighlights();
            if (_searchIndex >= 0 && _findOpen) NavigateToCurrentHit();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (generation == _searchGeneration)
            {
                FindCountText.Text = "—";
                ShowToast("Search failed: " + FriendlyError(ex), ToastKind.Warning);
            }
        }
    }

    private static void FindMatchesOnPage(int page, PageText text, string query, List<SearchHit> hits)
    {
        if (text.Chars.Length == 0) return;
        var sb = new System.Text.StringBuilder(text.Chars.Length + 8);
        var map = new int[text.Chars.Length];
        for (int i = 0; i < text.Chars.Length; i++)
        {
            var c = text.Chars[i];
            map[i] = i;
            if (c.IsLineBreak) sb.Append(' ');
            else sb.Append(c.AsString());
        }
        string flat = sb.ToString();
        if (flat.Length == 0) return;

        int searchFrom = 0;
        while (searchFrom <= flat.Length - query.Length)
        {
            int found = flat.IndexOf(query, searchFrom, StringComparison.OrdinalIgnoreCase);
            if (found < 0) break;

            int startChar = map[Math.Clamp(found, 0, map.Length - 1)];
            int endChar = map[Math.Clamp(found + query.Length - 1, 0, map.Length - 1)];
            searchFrom = found + Math.Max(1, query.Length);

            var rects = DocumentView.BuildRangeRects(text, startChar, endChar, 0.9, 0.55);
            if (rects.Count == 0) continue;

            int snipStart = Math.Max(0, found - 32);
            int snipEnd = Math.Min(flat.Length, found + query.Length + 40);
            string snippet = CollapseWhitespace(flat.Substring(snipStart, snipEnd - snipStart));
            if (snipStart > 0) snippet = "…" + snippet;
            if (snipEnd < flat.Length) snippet += "…";
            hits.Add(new SearchHit(page, rects.ToArray(), snippet));
        }
    }

    private static string CollapseWhitespace(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        bool space = false;
        foreach (char ch in s)
        {
            if (char.IsWhiteSpace(ch)) { space = sb.Length > 0; continue; }
            if (space) { sb.Append(' '); space = false; }
            sb.Append(ch);
        }
        return sb.ToString();
    }

    private void ApplySearchHighlights()
    {
        if (_searchHits.Count == 0)
        {
            DocView.SetSearchHighlights(null);
            return;
        }
        var list = new List<SearchDisplay>(_searchHits.Count);
        for (int i = 0; i < _searchHits.Count; i++)
        {
            var h = _searchHits[i];
            list.Add(new SearchDisplay(h.Page, h.Rects, i == _searchIndex));
        }
        DocView.SetSearchHighlights(list);
    }

    private void UpdateFindCount()
    {
        if (FindCountText is null) return;
        if (string.IsNullOrEmpty(FindBox.Text)) FindCountText.Text = "";
        else if (_searchHits.Count == 0) FindCountText.Text = _searchDebounce.IsEnabled ? "…" : "No results";
        else FindCountText.Text = $"{_searchIndex + 1} of {_searchHits.Count}";
        bool has = _searchHits.Count > 0;
        FindPrevButton.IsEnabled = has;
        FindNextButton.IsEnabled = has;
    }

    private void NavigateToCurrentHit()
    {
        if (_searchIndex < 0 || _searchIndex >= _searchHits.Count) return;
        var hit = _searchHits[_searchIndex];
        ApplySearchHighlights();
        UpdateFindCount();
        var r = hit.Rects.Length > 0 ? hit.Rects[0] : new PdfRect(0, 0, 1, 1);
        DocView.ScrollToPoint(hit.Page, r.X + r.Width * 0.15, r.Y + r.Height * 0.5);
    }

    private void FindNext()
    {
        if (_active is null) return;
        if (!_findOpen) { OpenFind(); return; }
        if (_searchHits.Count == 0) return;
        _searchIndex = (_searchIndex + 1) % _searchHits.Count;
        NavigateToCurrentHit();
    }

    private void FindPrevious()
    {
        if (!_findOpen || _searchHits.Count == 0) return;
        _searchIndex = (_searchIndex - 1 + _searchHits.Count) % _searchHits.Count;
        NavigateToCurrentHit();
    }

    private void FindNext_Click(object sender, RoutedEventArgs e) => FindNext();
    private void FindPrev_Click(object sender, RoutedEventArgs e) => FindPrevious();
    private void FindClose_Click(object sender, RoutedEventArgs e) => CloseFind(clearHighlights: true);
}
