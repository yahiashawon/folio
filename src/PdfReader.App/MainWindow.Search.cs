using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using PdfReader.App.Controls;
using PdfReader.App.Models;
using PdfReader.App.Services;
using PdfReader.Core.Pdf;

namespace PdfReader.App;

public partial class MainWindow
{
    private const int MaxSearchResults = 3000;
    private const int MaxBookmarkResultsPerDocument = 300;

    private readonly DispatcherTimer _searchDebounce = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private bool _searchTimersWired;
    private bool _findOpen;
    private CancellationTokenSource? _searchCts;
    private int _searchGeneration;
    private readonly SearchOptions _searchOptions = new();

    /// <summary>Text hits for each searched document, in find order (current page first, wrapping).</summary>
    private readonly Dictionary<DocumentSession, List<SearchHit>> _hitsBySession = new();
    /// <summary>Rows shown in the sidebar Results tab: text hits plus matching bookmarks.</summary>
    private readonly List<ResultEntry> _resultEntries = new();
    private int _searchIndex = -1;
    private bool _syncingResults;

    private static readonly List<SearchHit> EmptyHits = new();

    private sealed class ResultEntry
    {
        public required DocumentSession Session { get; init; }
        public required int Page { get; init; }
        public PdfRect[] Rects { get; init; } = Array.Empty<PdfRect>();
        public required string Snippet { get; init; }
        /// <summary>Index into the session's text hits, or -1 for a bookmark entry.</summary>
        public required int HitIndex { get; init; }
        public bool IsBookmark { get; init; }
        public double? DestX { get; init; }
        public double? DestY { get; init; }

        public string Header
        {
            get
            {
                string where = Page >= 0
                    ? (IsBookmark ? $"Bookmark  ·  Page {Page + 1}" : $"Page {Page + 1}")
                    : "Bookmark";
                return $"{Session.FileName}  ·  {where}";
            }
        }
    }

    private List<SearchHit> CurrentHits
        => _active is not null && _hitsBySession.TryGetValue(_active, out var hits) ? hits : EmptyHits;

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
            // Re-run when the options or the active document changed since the last search.
            if (_hitsBySession.Count == 0 || !_hitsBySession.ContainsKey(_active) || _searchOptions.AllDocuments)
            {
                _searchDebounce.Stop();
                _ = RunSearchAsync(FindBox.Text);
            }
            else
            {
                _searchIndex = CurrentHits.Count > 0 ? 0 : -1;
                ApplySearchHighlights();
                UpdateFindCount();
                if (_searchIndex >= 0) NavigateToCurrentHit();
            }
        }
    }

    /// <summary>Called when the active tab changes: keeps multi-document results usable across tabs.</summary>
    private void OnSessionActivatedForSearch()
    {
        _searchDebounce.Stop();
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
        _searchGeneration++;
        _searchIndex = -1;
        if (_findOpen && !string.IsNullOrWhiteSpace(FindBox.Text))
        {
            if (_active is not null && _hitsBySession.ContainsKey(_active))
            {
                var hits = _hitsBySession[_active];
                _searchIndex = hits.Count > 0 ? 0 : -1;
                ApplySearchHighlights();
                UpdateFindCount();
            }
            else
            {
                // The new tab hasn't been searched yet; run the query for it.
                DocView.SetSearchHighlights(null);
                FindCountText.Text = "…";
                _searchDebounce.Start();
            }
        }
        else
        {
            if (_findOpen) ApplySearchHighlights();
            else DocView.SetSearchHighlights(null);
            UpdateFindCount();
        }
    }

    /// <summary>Drops stale results after pages were inserted, deleted, moved or rotated.</summary>
    private void ResetSearchAfterPageChange()
    {
        _searchDebounce.Stop();
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
        _searchGeneration++;
        _hitsBySession.Clear();
        _resultEntries.Clear();
        _searchIndex = -1;
        RefreshResultsPanel();
        DocView.SetSearchHighlights(null);
        UpdateFindCount();
        if (_findOpen && !string.IsNullOrWhiteSpace(FindBox.Text))
        {
            FindCountText.Text = "…";
            _searchDebounce.Start();
        }
    }

    /// <summary>Drops results that belong to a tab that was just closed.</summary>
    private void RemoveSearchForClosedSession(DocumentSession s)
    {
        bool hadHits = _hitsBySession.Remove(s);
        int removed = _resultEntries.RemoveAll(e => ReferenceEquals(e.Session, s));
        if (!hadHits && removed == 0) return;
        if (ReferenceEquals(_active, s)) _searchIndex = -1;
        RefreshResultsPanel();
        UpdateFindCount();
    }

    private void CloseFind(bool clearHighlights, bool restoreFocus = true)
    {
        bool wasOpen = _findOpen || (FindBar is not null && FindBar.Visibility == Visibility.Visible);
        _findOpen = false;
        _searchDebounce.Stop();
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
        _searchGeneration++;
        _searchIndex = -1;
        if (FindBar is not null)
        {
            FindBar.Visibility = Visibility.Collapsed;
            FindCountText.Text = "";
            if (clearHighlights) DocView.SetSearchHighlights(null);
        }
        if (restoreFocus && wasOpen && _active is not null) DocView.Focus();
    }

    private void FindBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_findOpen) return;
        InitializeSearchTimers();
        _searchDebounce.Stop();
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
        _searchGeneration++;
        _hitsBySession.Clear();
        _resultEntries.Clear();
        _searchIndex = -1;
        RefreshResultsPanel();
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
        if (_findOpen && CurrentHits.Count > 0)
        {
            if (_searchIndex < 0) _searchIndex = 0;
            NavigateToCurrentHit();
        }
    }

    // ------------------------------------------------------------------ search options popup

    private void FindOptions_Click(object sender, RoutedEventArgs e)
    {
        var panel = new StackPanel { Width = 236 };
        var heading = new TextBlock { Text = "Search options", Margin = new Thickness(2, 0, 0, 8) };
        heading.SetResourceReference(FrameworkElement.StyleProperty, "DialogSectionHeader");
        panel.Children.Add(heading);

        void Add(string label, bool value, Action<bool> set)
        {
            var cb = new CheckBox { Content = label, IsChecked = value, Margin = new Thickness(2, 0, 0, 8) };
            cb.SetResourceReference(FrameworkElement.StyleProperty, "FluentCheckBox");
            cb.Checked += (_, _) => { set(true); OnSearchOptionsChanged(); };
            cb.Unchecked += (_, _) => { set(false); OnSearchOptionsChanged(); };
            panel.Children.Add(cb);
        }

        Add("Match case", _searchOptions.MatchCase, v => _searchOptions.MatchCase = v);
        Add("Whole words only", _searchOptions.WholeWord, v => _searchOptions.WholeWord = v);
        Add("All open documents", _searchOptions.AllDocuments, v => _searchOptions.AllDocuments = v);
        Add("Include bookmarks", _searchOptions.IncludeBookmarks, v => _searchOptions.IncludeBookmarks = v);
        var hint = new TextBlock
        {
            Text = "Results appear in the Results tab of the sidebar.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11.5,
            Margin = new Thickness(2, 2, 2, 0),
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "App.TextTertiary");
        panel.Children.Add(hint);
        OpenPalettePopup(FindOptionsButton, panel);
    }

    private void OnSearchOptionsChanged()
    {
        if (_findOpen && !string.IsNullOrWhiteSpace(FindBox.Text))
        {
            FindCountText.Text = "…";
            _ = RunSearchAsync(FindBox.Text);
        }
    }

    // ------------------------------------------------------------------ searching

    private async Task RunSearchAsync(string rawQuery)
    {
        string query = rawQuery ?? "";
        int generation = ++_searchGeneration;
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;

        if (string.IsNullOrWhiteSpace(query) || _sessions.Count == 0)
        {
            if (generation == _searchGeneration)
            {
                _hitsBySession.Clear();
                _resultEntries.Clear();
                _searchIndex = -1;
                RefreshResultsPanel();
                DocView.SetSearchHighlights(null);
                UpdateFindCount();
            }
            return;
        }

        var options = new SearchOptions
        {
            MatchCase = _searchOptions.MatchCase,
            WholeWord = _searchOptions.WholeWord,
            AllDocuments = _searchOptions.AllDocuments,
            IncludeBookmarks = _searchOptions.IncludeBookmarks,
        };
        var active = _active;
        var sessions = new List<DocumentSession>();
        if (active is not null) sessions.Add(active);
        if (options.AllDocuments)
        {
            foreach (var s in _sessions)
            {
                if (!ReferenceEquals(s, active)) sessions.Add(s);
            }
        }

        var cts = new CancellationTokenSource();
        _searchCts = cts;
        var hitsBySession = new Dictionary<DocumentSession, List<SearchHit>>();
        var results = new List<ResultEntry>();
        try
        {
            foreach (var s in sessions)
            {
                cts.Token.ThrowIfCancellationRequested();
                if (!_sessions.Contains(s)) continue;

                var hits = new List<SearchHit>();
                int startPage = ReferenceEquals(s, active) ? Math.Clamp(s.CurrentPage, 0, Math.Max(0, s.PageCount - 1)) : 0;
                for (int offset = 0; offset < s.PageCount; offset++)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    int page = (startPage + offset) % s.PageCount;
                    PageText text;
                    try { text = await s.GetTextAsync(page); }
                    catch { continue; }
                    if (generation != _searchGeneration) return;
                    cts.Token.ThrowIfCancellationRequested();
                    if (!_sessions.Contains(s)) break;
                    FindMatchesOnPage(page, text, query, hits, options);
                }
                if (!_sessions.Contains(s)) continue;
                hitsBySession[s] = hits;

                for (int i = 0; i < hits.Count && results.Count < MaxSearchResults; i++)
                {
                    var h = hits[i];
                    results.Add(new ResultEntry
                    {
                        Session = s,
                        Page = h.Page,
                        Rects = h.Rects,
                        Snippet = h.Snippet,
                        HitIndex = i,
                    });
                }

                if (options.IncludeBookmarks && results.Count < MaxSearchResults && _outlineItems.TryGetValue(s, out var outlineItems))
                {
                    int added = 0;
                    foreach (var item in outlineItems)
                    {
                        if (results.Count >= MaxSearchResults || added >= MaxBookmarkResultsPerDocument) break;
                        var node = item.Node;
                        if (node.PageIndex < 0 || node.PageIndex >= s.PageCount) continue;
                        string title = node.Title ?? "";
                        if (!TextMatches(title, query, options)) continue;
                        results.Add(new ResultEntry
                        {
                            Session = s,
                            Page = node.PageIndex,
                            Snippet = string.IsNullOrWhiteSpace(title) ? "(untitled bookmark)" : title.Trim(),
                            HitIndex = -1,
                            IsBookmark = true,
                            DestX = node.DestX,
                            DestY = node.DestY,
                        });
                        added++;
                    }
                }
            }

            if (generation != _searchGeneration) return;

            _hitsBySession.Clear();
            foreach (var kv in hitsBySession) _hitsBySession[kv.Key] = kv.Value;
            _resultEntries.Clear();
            _resultEntries.AddRange(results);
            var activeHits = active is not null && _hitsBySession.TryGetValue(active, out var ah) ? ah : EmptyHits;
            _searchIndex = activeHits.Count > 0 ? 0 : -1;
            RefreshResultsPanel();
            ApplySearchHighlights();
            UpdateFindCount();

            if (options.AllDocuments && results.Count > 0 && _sidebarVisible && _sidebarTab != 2)
            {
                ResultsTabButton.IsChecked = true;
            }
            if (_searchIndex >= 0 && _findOpen && ReferenceEquals(_active, active)) NavigateToCurrentHit();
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

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static void FindMatchesOnPage(int page, PageText text, string query, List<SearchHit> hits, SearchOptions options)
    {
        if (text.Chars.Length == 0 || query.Length == 0) return;

        // Flatten the page to a searchable string while recording, for every UTF-16 code unit in
        // the flat string, which page character produced it (line breaks become spaces).
        var sb = new System.Text.StringBuilder(text.Chars.Length + 8);
        var posToChar = new List<int>(text.Chars.Length + 8);
        for (int i = 0; i < text.Chars.Length; i++)
        {
            var c = text.Chars[i];
            string piece = c.IsLineBreak ? " " : c.AsString();
            if (piece.Length == 0) continue;
            sb.Append(piece);
            for (int k = 0; k < piece.Length; k++) posToChar.Add(i);
        }
        string flat = sb.ToString();
        if (flat.Length < query.Length || posToChar.Count == 0) return;

        var comparison = options.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        int searchFrom = 0;
        while (searchFrom <= flat.Length - query.Length)
        {
            int found = flat.IndexOf(query, searchFrom, comparison);
            if (found < 0) break;
            int afterIdx = found + query.Length;

            if (options.WholeWord)
            {
                bool leftWord = found > 0 && IsWordChar(flat[found - 1]);
                bool rightWord = afterIdx < flat.Length && IsWordChar(flat[afterIdx]);
                if (leftWord || rightWord)
                {
                    searchFrom = found + 1;
                    continue;
                }
            }

            int startChar = posToChar[Math.Clamp(found, 0, posToChar.Count - 1)];
            int endChar = posToChar[Math.Clamp(afterIdx - 1, 0, posToChar.Count - 1)];
            searchFrom = found + Math.Max(1, query.Length);

            var rects = DocumentView.BuildRangeRects(text, startChar, endChar, 0.9, 0.55);
            if (rects.Count == 0) continue;

            int snipStart = Math.Max(0, found - 32);
            int snipEnd = Math.Min(flat.Length, afterIdx + 40);
            string snippet = CollapseWhitespace(flat.Substring(snipStart, snipEnd - snipStart));
            if (snipStart > 0) snippet = "…" + snippet;
            if (snipEnd < flat.Length) snippet += "…";
            hits.Add(new SearchHit(page, rects.ToArray(), snippet));
        }
    }

    private static bool TextMatches(string haystack, string query, SearchOptions options)
    {
        if (string.IsNullOrEmpty(haystack) || string.IsNullOrEmpty(query)) return false;
        var comparison = options.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        int from = 0;
        while (from <= haystack.Length - query.Length)
        {
            int idx = haystack.IndexOf(query, from, comparison);
            if (idx < 0) return false;
            if (!options.WholeWord) return true;
            int after = idx + query.Length;
            bool leftWord = idx > 0 && IsWordChar(haystack[idx - 1]);
            bool rightWord = after < haystack.Length && IsWordChar(haystack[after]);
            if (!leftWord && !rightWord) return true;
            from = idx + 1;
        }
        return false;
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
        var hits = CurrentHits;
        if (hits.Count == 0)
        {
            DocView.SetSearchHighlights(null);
            return;
        }
        var list = new List<SearchDisplay>(hits.Count);
        for (int i = 0; i < hits.Count; i++)
        {
            var h = hits[i];
            list.Add(new SearchDisplay(h.Page, h.Rects, i == _searchIndex));
        }
        DocView.SetSearchHighlights(list);
    }

    private void RefreshResultsPanel()
    {
        if (ResultsList is null) return;
        _syncingResults = true;
        try
        {
            ResultsList.ItemsSource = null;
            ResultsList.ItemsSource = _resultEntries;
            ResultsList.SelectedIndex = -1;
        }
        finally { _syncingResults = false; }
        if (ResultsEmptyText is not null)
        {
            bool searching = _searchDebounce.IsEnabled || FindCountText.Text == "…";
            ResultsEmptyText.Text = string.IsNullOrWhiteSpace(FindBox.Text)
                ? "Search results will appear here. Press Ctrl+F to search this document or every open document."
                : searching ? "Searching…" : "No matches found. Try different options or another document.";
        }
        ApplySidebarTab();
    }

    private void UpdateFindCount()
    {
        if (FindCountText is null) return;
        var hits = CurrentHits;
        if (string.IsNullOrEmpty(FindBox.Text)) FindCountText.Text = "";
        else if (hits.Count == 0) FindCountText.Text = _searchDebounce.IsEnabled ? "…" : (_resultEntries.Count > 0 ? "In Results" : "No results");
        else FindCountText.Text = _searchIndex >= 0 ? $"{_searchIndex + 1} of {hits.Count}" : $"0 of {hits.Count}";
        bool has = hits.Count > 0;
        FindPrevButton.IsEnabled = has;
        FindNextButton.IsEnabled = has;
        if (ResultsEmptyText is not null && _searchDebounce.IsEnabled && _sidebarTab == 2)
            ResultsEmptyText.Text = "Searching…";
    }

    private void NavigateToCurrentHit(bool scroll = true, bool selectInResults = true)
    {
        var hits = CurrentHits;
        if (_searchIndex < 0 || _searchIndex >= hits.Count) return;
        var hit = hits[_searchIndex];
        ApplySearchHighlights();
        UpdateFindCount();
        if (scroll)
        {
            var r = hit.Rects.Length > 0 ? hit.Rects[0] : new PdfRect(0, 0, 1, 1);
            DocView.ScrollToPoint(hit.Page, r.X + r.Width * 0.15, r.Y + r.Height * 0.5);
        }
        if (selectInResults && _active is not null)
        {
            var entry = _resultEntries.FirstOrDefault(e => !e.IsBookmark && ReferenceEquals(e.Session, _active) && e.HitIndex == _searchIndex);
            if (entry is not null && !ReferenceEquals(ResultsList.SelectedItem, entry))
            {
                _syncingResults = true;
                try
                {
                    ResultsList.SelectedItem = entry;
                    ResultsList.ScrollIntoView(entry);
                }
                finally { _syncingResults = false; }
            }
        }
    }

    private void ResultsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loaded || _syncingResults) return;
        if (ResultsList.SelectedItem is not ResultEntry entry || !_sessions.Contains(entry.Session)) return;

        if (!ReferenceEquals(_active, entry.Session)) ActivateSession(entry.Session);

        if (entry.IsBookmark)
        {
            if (entry.Session.PageCount == 0) return;
            int page = Math.Clamp(entry.Page, 0, entry.Session.PageCount - 1);
            DocView.NavigateToDestination(page, entry.DestX, entry.DestY);
            return;
        }

        if (!_hitsBySession.TryGetValue(entry.Session, out var hits) || entry.HitIndex < 0 || entry.HitIndex >= hits.Count)
        {
            // Results are stale relative to the document; run the query again.
            if (!string.IsNullOrWhiteSpace(FindBox.Text)) _ = RunSearchAsync(FindBox.Text);
            return;
        }
        _searchIndex = entry.HitIndex;
        ApplySearchHighlights();
        UpdateFindCount();
        NavigateToCurrentHit(scroll: true, selectInResults: false);
    }

    private void FindNext()
    {
        if (_active is null) return;
        if (!_findOpen) { OpenFind(); return; }
        var hits = CurrentHits;
        if (hits.Count == 0) return;
        _searchIndex = _searchIndex < 0 ? 0 : (_searchIndex + 1) % hits.Count;
        NavigateToCurrentHit();
    }

    private void FindPrevious()
    {
        if (!_findOpen) return;
        var hits = CurrentHits;
        if (hits.Count == 0) return;
        _searchIndex = _searchIndex <= 0 ? hits.Count - 1 : _searchIndex - 1;
        NavigateToCurrentHit();
    }

    private void FindNext_Click(object sender, RoutedEventArgs e) => FindNext();
    private void FindPrev_Click(object sender, RoutedEventArgs e) => FindPrevious();
    private void FindClose_Click(object sender, RoutedEventArgs e) => CloseFind(clearHighlights: true);
}
