using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Treesi.Application;
using Treesi.Domain;

namespace Treesi.Desktop;

/// <summary>
/// The global search: Shift twice, or the search button, opens one field that finds files, changed files, branches and
/// tags, and commits in the active repository, previews the selected result, and opens it in the module it belongs to.
/// </summary>
public sealed partial class MainWindow
{
    private const int AllGroupSize = 5, CategoryLimit = 100;
    private static readonly SearchCategory[] SearchTabs = [SearchCategory.All, SearchCategory.Files, SearchCategory.Commits, SearchCategory.References, SearchCategory.Changes, SearchCategory.Text];
    private static readonly TimeSpan TextSearchPause = TimeSpan.FromMilliseconds(250);
    /// <summary>Files larger than this, in characters, preview only the matching line.</summary>
    private const int TextPreviewLimit = 2_000_000;
    private ITextSearchService? _textSearch;
    private static readonly TimeSpan CommitSearchPause = TimeSpan.FromMilliseconds(150), PreviewPause = TimeSpan.FromMilliseconds(120);
    private readonly ShiftShiftGesture _shiftShift = new();
    private ICommitSearchService? _commitSearch;
    private ISearchPreferenceStore? _searchPreferences;
    private CancellationTokenSource? _searching, _previewing;
    private (string Root, IReadOnlyList<string> Paths)? _searchFiles;
    private (string Root, IReadOnlyList<GraphReference> References)? _searchReferences;
    private bool _updatingSearchCategory;
    private DiffDecoration _searchDiffDecoration = null!;
    private FileSyntaxColors _searchCodeColors = null!;

    /// <summary>The latest search, so tests can wait for its results.</summary>
    internal Task PendingSearch { get; private set; } = Task.CompletedTask;
    /// <summary>The latest preview read, so tests can wait for it.</summary>
    internal Task PendingSearchPreview { get; private set; } = Task.CompletedTask;

    private Border SearchPanel => Required<Border>("SearchEverywherePanel");
    private TextBox SearchInput => Required<TextBox>("SearchEverywhereInput");
    private ListBox SearchResultList => Required<ListBox>("SearchResults");
    private TabStrip SearchCategoryTabs => Required<TabStrip>("SearchCategories");
    private SearchCategory CurrentSearchCategory => SearchTabs[Math.Clamp(SearchCategoryTabs.SelectedIndex, 0, SearchTabs.Length - 1)];

    private void InitializeSearchEverywhere(ICommitSearchService? commitSearch, ITextSearchService? textSearch, ISearchPreferenceStore? preferences)
    {
        _commitSearch = commitSearch; _textSearch = textSearch; _searchPreferences = preferences;
        foreach (var option in new[] { "SearchMatchCase", "SearchWholeWord", "SearchRegex" })
            Required<ToggleButton>(option).IsCheckedChanged += (_, _) => { if (SearchPanel.IsVisible) RefreshSearch(); };
        Required<TextBox>("SearchFileMask").PropertyChanged += (_, change) => { if (change.Property == TextBox.TextProperty && SearchPanel.IsVisible) RefreshSearch(); };
        Required<ComboBox>("SearchTextSource").SelectionChanged += (_, _) => { if (SearchPanel.IsVisible) RefreshSearch(); };
        _modals.Register(SearchPanel, () => Required<Button>("SearchEverywhereButton"), CancelSearch, centered: true, ownsTab: true);
        _searchDiffDecoration = new DiffDecoration(Required<TextEditor>("SearchPreviewDiff"));
        _searchCodeColors = new FileSyntaxColors(Required<TextEditor>("SearchPreviewCode"));
        foreach (var editor in new[] { Required<TextEditor>("SearchPreviewDiff"), Required<TextEditor>("SearchPreviewCode") })
        {
            editor.Options.EnableHyperlinks = false; editor.Options.EnableEmailHyperlinks = false;
        }
        // Watch Shift in the tunnel, before any control handles keys, so the gesture works wherever focus is.
        AddHandler(KeyDownEvent, (_, args) => _shiftShift.KeyDown(args.Key, DateTimeOffset.UtcNow), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyUpEvent, (_, args) =>
        {
            if (_shiftShift.KeyUp(args.Key, DateTimeOffset.UtcNow) && !Required<Control>("StartupSplash").IsVisible) OpenSearchEverywhere();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        Deactivated += (_, _) => _shiftShift.Reset();
        Required<Button>("SearchEverywhereButton").Click += (_, _) => OpenSearchEverywhere();
        SearchInput.PropertyChanged += (_, change) => { if (change.Property == TextBox.TextProperty) RefreshSearch(); };
        SearchInput.AddHandler(KeyDownEvent, HandleSearchKey, RoutingStrategies.Tunnel);
        SearchCategoryTabs.SelectionChanged += (_, _) => { if (!_updatingSearchCategory && SearchPanel.IsVisible) RefreshSearch(); };
        Required<CheckBox>("SearchAllBranches").IsCheckedChanged += (_, _) => { if (SearchPanel.IsVisible) RefreshSearch(); };
        var previewToggle = Required<ToggleButton>("SearchPreviewToggle");
        previewToggle.IsChecked = preferences?.LoadPreviewVisible() ?? true;
        previewToggle.IsCheckedChanged += (_, _) =>
        {
            ShowSearchPreviewArea();
            _searchPreferences?.SavePreviewVisible(previewToggle.IsChecked == true);
            if (SearchResultList.SelectedItem is SearchResultRow row) SchedulePreview(row);
        };
        ShowSearchPreviewArea();
        SearchResultList.SelectionChanged += (_, _) => ShowSelectedSearchResult();
        // Headings and hints are not choices; their rows take no pointer and no hover.
        SearchResultList.ContainerPrepared += (_, args) =>
            args.Container.Classes.Set("passive", SearchResultList.ItemsView[args.Index] is not (SearchResultRow or SearchMoreRow));
        SearchResultList.AddHandler(InputElement.TappedEvent, (_, args) =>
        {
            if ((args.Source as Control)?.FindAncestorOfType<ListBoxItem>(true)?.DataContext is SearchRow row) ActivateSearchRow(row, secondary: false);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        Required<Button>("SearchSecondaryButton").Click += (_, _) =>
        {
            if (SearchResultList.SelectedItem is SearchResultRow row) ActivateSearchRow(row, secondary: true);
        };
    }

    /// <summary>Opens the global search, or selects its text when it is already open.</summary>
    internal void OpenSearchEverywhere()
    {
        if (!SearchPanel.IsVisible)
        {
            SearchPanel.IsVisible = true;
            RefreshSearch();
        }
        SearchInput.Focus(NavigationMethod.Tab);
        SearchInput.SelectAll();
        Dispatcher.UIThread.Post(() => { if (SearchPanel.IsVisible) { SearchInput.Focus(NavigationMethod.Tab); SearchInput.SelectAll(); } }, DispatcherPriority.Loaded);
    }

    private void CancelSearch()
    {
        _searching?.Cancel(); StopPreview();
    }

    private void ShowSearchPreviewArea() =>
        Required<Control>("SearchPreview").IsVisible = Required<ToggleButton>("SearchPreviewToggle").IsChecked == true;

    private void HandleSearchKey(object? sender, KeyEventArgs args)
    {
        switch (args.Key)
        {
            case Key.Down: MoveSearchSelection(1); break;
            case Key.Up: MoveSearchSelection(-1); break;
            case Key.PageDown: MoveSearchSelection(8); break;
            case Key.PageUp: MoveSearchSelection(-8); break;
            case Key.Tab:
                var step = args.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1;
                SearchCategoryTabs.SelectedIndex = (SearchCategoryTabs.SelectedIndex + step + SearchTabs.Length) % SearchTabs.Length;
                break;
            case Key.Enter when SearchResultList.SelectedItem is SearchRow row:
                ActivateSearchRow(row, secondary: args.KeyModifiers.HasFlag(KeyModifiers.Alt));
                break;
            default: return;
        }
        args.Handled = true;
    }

    /// <summary>Moves the selection over results and "show more" rows, skipping headings and hints.</summary>
    private void MoveSearchSelection(int step)
    {
        var rows = SearchResultList.ItemsSource as IReadOnlyList<SearchRow> ?? [];
        var selectable = rows.Select((row, index) => (row, index)).Where(item => item.row is SearchResultRow or SearchMoreRow).Select(item => item.index).ToList();
        if (selectable.Count == 0) return;
        var current = selectable.IndexOf(SearchResultList.SelectedIndex);
        var next = current < 0 ? (step > 0 ? 0 : selectable.Count - 1) : Math.Clamp(current + step, 0, selectable.Count - 1);
        SearchResultList.SelectedIndex = selectable[next];
        SearchResultList.ScrollIntoView(SearchResultList.SelectedIndex);
    }

    private void RefreshSearch()
    {
        var parsed = SearchPrefix.Parse(SearchInput.Text ?? "");
        if (parsed.Category is { } category && CurrentSearchCategory != category)
        {
            _updatingSearchCategory = true;
            try { SearchCategoryTabs.SelectedIndex = Array.IndexOf(SearchTabs, category); }
            finally { _updatingSearchCategory = false; }
        }
        // The branch scope only changes commit results.
        Required<CheckBox>("SearchAllBranches").IsVisible = CurrentSearchCategory is SearchCategory.All or SearchCategory.Commits;
        // Text has its own options: match case, whole words, regular expression, file mask and where to search.
        Required<Control>("SearchTextOptions").IsVisible = Required<Control>("SearchTextToggles").IsVisible = CurrentSearchCategory == SearchCategory.Text;
        _searching?.Cancel(); _searching?.Dispose();
        var request = _searching = new CancellationTokenSource();
        if (parsed.ShowsHelp)
        {
            ApplySearchRows([new SearchHeaderRow("Shortcuts"), .. SearchPrefix.All.Select(item => (SearchRow)new SearchHintRow($"{item.Prefix}   {item.Label}"))], null);
            return;
        }
        PendingSearch = SearchAsync(CurrentSearchCategory, parsed.Text, request);
    }

    private async Task SearchAsync(SearchCategory category, string text, CancellationTokenSource request)
    {
        var token = request.Token;
        if (_snapshot is not { } snapshot) { ApplySearchRows([], "Open a repository to search it."); return; }
        var root = snapshot.Root;
        if (category == SearchCategory.Text) { await SearchTextAsync(text, root, request); return; }
        try
        {
            var wantsFiles = category is SearchCategory.All or SearchCategory.Files && text.Length > 0;
            var wantsCommits = category is SearchCategory.All or SearchCategory.Commits && text.Length > 0 && _commitSearch is not null;
            var references = category is SearchCategory.All or SearchCategory.References ? await SearchReferencesAsync(root, token) : [];
            if (!SearchCurrent(request, root)) return;
            var files = wantsFiles && _searchFiles is { } cached && cached.Root == root ? cached.Paths : null;
            var local = await RankLocalAsync(category, text, files, references, snapshot.Files, token);
            if (!SearchCurrent(request, root)) return;
            var pendingFiles = wantsFiles && files is null && _repositoryFilesReader is not null;
            ApplySearchRows(BuildSearchRows(category, local, null, pendingFiles, wantsCommits), EmptySearchNotice(category, text));
            if (pendingFiles)
            {
                files = await SearchFilesAsync(root, token);
                if (!SearchCurrent(request, root)) return;
                local = await RankLocalAsync(category, text, files, references, snapshot.Files, token);
                if (!SearchCurrent(request, root)) return;
                ApplySearchRows(BuildSearchRows(category, local, null, false, wantsCommits), EmptySearchNotice(category, text));
            }
            if (!wantsCommits) return;
            await Task.Delay(CommitSearchPause, token);
            var scope = Required<CheckBox>("SearchAllBranches").IsChecked == true ? CommitSearchScope.AllReferences : CommitSearchScope.CurrentBranch;
            IReadOnlyList<SearchResultRow> commits;
            string? failure = null;
            try { commits = SearchEverywhereRanking.Commits(await _commitSearch!.SearchAsync(root, new(text, scope), token), text); }
            catch (InspectionException error) { commits = []; failure = error.Message; }
            if (!SearchCurrent(request, root)) return;
            ApplySearchRows(BuildSearchRows(category, local, commits, false, false, failure), EmptySearchNotice(category, text));
        }
        catch (OperationCanceledException) { }
    }

    private bool SearchCurrent(CancellationTokenSource request, string root) =>
        !_closed && _searching == request && !request.IsCancellationRequested && _snapshot?.Root == root && SearchPanel.IsVisible;

    private sealed record LocalResults(
        (IReadOnlyList<SearchResultRow> Rows, int Total) Files,
        (IReadOnlyList<SearchResultRow> Rows, int Total) Changes,
        (IReadOnlyList<SearchResultRow> Rows, int Total) References);

    private static async Task<LocalResults> RankLocalAsync(SearchCategory category, string text, IReadOnlyList<string>? files,
        IReadOnlyList<GraphReference> references, IReadOnlyList<FileChange> changes, CancellationToken token)
    {
        var limit = category == SearchCategory.All ? AllGroupSize : CategoryLimit;
        (IReadOnlyList<SearchResultRow>, int) none = ([], 0);
        // Large file lists are ranked away from the interface thread so typing stays fluid.
        var rankedFiles = files is null || category is not (SearchCategory.All or SearchCategory.Files) ? none
            : files.Count > 2000 ? await Task.Run(() => SearchEverywhereRanking.Files(files, text, limit), token) : SearchEverywhereRanking.Files(files, text, limit);
        var rankedChanges = category is SearchCategory.All or SearchCategory.Changes ? SearchEverywhereRanking.Changes(changes, text, limit) : none;
        var rankedReferences = category is SearchCategory.All or SearchCategory.References ? SearchEverywhereRanking.References(references, text, limit) : none;
        return new(rankedFiles, rankedChanges, rankedReferences);
    }

    private static List<SearchRow> BuildSearchRows(SearchCategory category, LocalResults local, IReadOnlyList<SearchResultRow>? commits,
        bool pendingFiles, bool pendingCommits, string? commitFailure = null)
    {
        var rows = new List<SearchRow>();
        void Group(string title, SearchCategory kind, (IReadOnlyList<SearchResultRow> Rows, int Total) found, bool pending, string pendingText, string more)
        {
            if (found.Rows.Count == 0 && !pending) return;
            if (category == SearchCategory.All) rows.Add(new SearchHeaderRow(title));
            rows.AddRange(found.Rows);
            if (pending) rows.Add(new SearchHintRow(pendingText));
            else if (category == SearchCategory.All && found.Total > found.Rows.Count) rows.Add(new SearchMoreRow(kind, more));
            else if (category != SearchCategory.All && found.Total > found.Rows.Count)
                rows.Add(new SearchHintRow($"Showing the first {found.Rows.Count:N0} of {found.Total:N0}. Keep typing to narrow the list."));
        }
        Group("FILES", SearchCategory.Files, local.Files, pendingFiles, "Reading the file list…", $"Show all {local.Files.Total:N0} files");
        Group("CHANGES", SearchCategory.Changes, local.Changes, false, "", $"Show all {local.Changes.Total:N0} changed files");
        Group("BRANCHES & TAGS", SearchCategory.References, local.References, false, "", $"Show all {local.References.Total:N0} branches and tags");
        var commitRows = commits ?? [];
        Group("COMMITS", SearchCategory.Commits, (category == SearchCategory.All ? commitRows.Take(AllGroupSize).ToArray() : commitRows, commitRows.Count),
            pendingCommits, "Searching commits…", "Show more commits");
        if (commitFailure is not null) rows.Add(new SearchHintRow(commitFailure));
        return rows;
    }

    private static string? EmptySearchNotice(SearchCategory category, string text) => text.Length > 0 ? $"Nothing matches “{text}”." : category switch
    {
        SearchCategory.Files => "Type part of a file name. Add / or a space to include folders.",
        SearchCategory.Text => "Type at least two characters to search inside files. Cc, W and .* refine the search.",
        SearchCategory.Commits => "Type part of a commit message, an author or a commit ID.",
        SearchCategory.Changes => "There are no changed files.",
        _ => "Type to search files, commits, branches, tags and changes. Type / for shortcuts."
    };

    private void ApplySearchRows(IReadOnlyList<SearchRow> rows, string? emptyNotice)
    {
        var previous = (SearchResultList.SelectedItem as SearchResultRow)?.Key;
        SearchResultList.ItemsSource = rows;
        var notice = Required<TextBlock>("SearchNotice");
        notice.Text = emptyNotice ?? "";
        notice.IsVisible = rows.Count == 0 && emptyNotice is not null;
        var keep = rows.Select((row, index) => (row, index)).FirstOrDefault(item => item.row is SearchResultRow result && result.Key == previous);
        var first = rows.Select((row, index) => (row, index)).FirstOrDefault(item => item.row is SearchResultRow);
        SearchResultList.SelectedIndex = keep.row is not null ? keep.index : first.row is not null ? first.index : -1;
        if (SearchResultList.SelectedIndex >= 0) SearchResultList.ScrollIntoView(SearchResultList.SelectedIndex);
        if (SearchResultList.SelectedIndex < 0) ShowSelectedSearchResult();
    }

    private async Task<IReadOnlyList<string>> SearchFilesAsync(string root, CancellationToken token)
    {
        if (_searchFiles is { } cached && cached.Root == root) return cached.Paths;
        if (_repositoryFilesReader is null) return [];
        try
        {
            var tree = await _repositoryFilesReader.ResolveTreeAsync(root, "HEAD", token);
            var entries = await _repositoryFilesReader.ListFilesAsync(tree, token);
            var paths = entries.Where(entry => entry.Kind != RepositoryEntryKind.Directory).Select(entry => entry.Path).ToArray();
            _searchFiles = (root, paths);
            return paths;
        }
        catch (InspectionException) { return []; }
    }

    private async Task<IReadOnlyList<GraphReference>> SearchReferencesAsync(string root, CancellationToken token)
    {
        // The graph already knows local branches, remotes and tags; otherwise read branches and tags once per repository.
        if (_graphReferenceScope?.References is { Count: > 0 } known && _graphReferenceScope.Root == root) return known;
        if (_searchReferences is { } cached && cached.Root == root) return cached.References;
        if (_revisions is null) return [];
        try
        {
            var read = await _revisions.ReferencesAsync(root, token);
            var references = read.Items.Where(item => item.Kind != "head").Select(item => new GraphReference(item.Name, item.ObjectId, item.Kind)).ToArray();
            _searchReferences = (root, references);
            return references;
        }
        catch (InspectionException) { return []; }
    }

    private void ShowSelectedSearchResult()
    {
        var footer = Required<TextBlock>("SearchFooterLocation"); var secondary = Required<Button>("SearchSecondaryButton");
        if (SearchResultList.SelectedItem is not SearchResultRow row)
        {
            footer.Text = SearchResultList.SelectedItem is SearchMoreRow more ? "Press Enter to show them all" : "";
            secondary.IsVisible = false;
            ClearSearchPreview();
            return;
        }
        footer.Text = row.Target switch
        {
            CommitSummary commit => commit.CommitId,
            TextHit hit => $"{hit.Match.Path}:{hit.Match.Line}:{hit.Match.Column}" + (hit.Source == TextSearchSource.Committed ? " · committed" : " · working copy"),
            GraphReference reference => reference.Name,
            FileChange change => change.Path + " · " + new ChangedFileItem(change).State,
            _ => row.Key
        };
        var shortcut = OperatingSystem.IsMacOS() ? "⌥↩" : "Alt+Enter";
        secondary.Content = (row.Category switch
        {
            SearchCategory.Files or SearchCategory.Text => "Open in History",
            SearchCategory.Changes => "Open in Files",
            SearchCategory.References => "Compare with current",
            _ => "Review all changes"
        }) + "   " + shortcut;
        secondary.IsVisible = true;
        SchedulePreview(row);
    }

    private void SchedulePreview(SearchResultRow row)
    {
        StopPreview();
        if (Required<ToggleButton>("SearchPreviewToggle").IsChecked != true) return;
        var request = _previewing = new CancellationTokenSource();
        PendingSearchPreview = PreviewAsync(row, request);
    }

    /// <summary>
    /// Cancels the preview being read and forgets it. A retired source is never kept: cancelling it again after it was
    /// disposed would throw, which is what closed the application when the preview was shown again.
    /// </summary>
    private void StopPreview()
    {
        var running = _previewing;
        _previewing = null;
        running?.Cancel(); running?.Dispose();
    }

    private void ClearSearchPreview()
    {
        StopPreview();
        foreach (var name in new[] { "SearchPreviewCode", "SearchPreviewDiff", "SearchPreviewCommit" }) Required<Control>(name).IsVisible = false;
        Required<TextBlock>("SearchPreviewNotice").IsVisible = false;
    }

    /// <summary>
    /// Reads the preview after a short pause, so browsing with the keyboard does not start a read per row. The previous
    /// preview stays, dimmed, until the new one is ready, instead of flashing empty.
    /// </summary>
    private async Task PreviewAsync(SearchResultRow row, CancellationTokenSource request)
    {
        var token = request.Token; var area = Required<Control>("SearchPreview");
        if (_snapshot is not { } snapshot) return;
        var root = snapshot.Root;
        area.Opacity = .55;
        try
        {
            await Task.Delay(PreviewPause, token);
            switch (row.Target)
            {
                case string path when _repositoryFilesReader is not null:
                    var tree = await _repositoryFilesReader.ResolveTreeAsync(root, "HEAD", token);
                    var content = await _repositoryFilesReader.ReadFileAsync(tree, path, token);
                    if (!PreviewCurrent(request)) return;
                    if (content.Text is null) { ShowPreviewNotice("This file has no text preview."); break; }
                    var text = FirstLines(content.Text, 400);
                    var tokens = FileSyntaxColors.ReadLocalTokens(FragmentLexer.Detect(path), text, token);
                    ShowPreviewPart("SearchPreviewCode");
                    _searchCodeColors.SetText(text, tokens);
                    Required<TextEditor>("SearchPreviewCode").ScrollToHome();
                    break;
                case FileChange change:
                    var comparison = change.IsUntracked ? Comparison.WorkingTree : change.WorkingTreeStatus == "." ? Comparison.Staged : Comparison.Head;
                    var diff = await _inspector.DiffAsync(root, change.Path, comparison, token);
                    if (!PreviewCurrent(request)) return;
                    if (diff.IsBinary || diff.Patch.Length > TextPreview.CharacterLimit) { ShowPreviewNotice(diff.IsBinary ? "Binary change." : "This change is too large to preview."); break; }
                    ShowPreviewPart("SearchPreviewDiff");
                    _searchDiffDecoration.SetDiff(diff);
                    break;
                case TextHit hit:
                    await PreviewTextAsync(root, hit, request);
                    break;
                case CommitSummary commit:
                    await PreviewCommitAsync(root, commit.CommitId, null, request);
                    break;
                case GraphReference reference:
                    await PreviewCommitAsync(root, reference.CommitId, SearchEverywhereRanking.ShortName(reference.Name), request);
                    break;
                default:
                    ShowPreviewNotice("No preview is available.");
                    break;
            }
        }
        catch (OperationCanceledException) { }
        catch (InspectionException error) { if (PreviewCurrent(request)) ShowPreviewNotice(error.Message); }
        finally { if (_previewing == request) area.Opacity = 1; }
    }

    private async Task PreviewCommitAsync(string root, string commitId, string? reference, CancellationTokenSource request)
    {
        if (_history is null) { ShowPreviewNotice("Commit details are unavailable for this repository."); return; }
        var token = request.Token;
        var detail = await _history.CommitAsync(root, commitId, token);
        if (!PreviewCurrent(request)) return;
        var message = detail.Message.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        var lineBreak = message.IndexOf('\n');
        Required<SelectableTextBlock>("SearchPreviewTitle").Text = lineBreak < 0 ? message : message[..lineBreak];
        Required<SelectableTextBlock>("SearchPreviewBody").Text = lineBreak < 0 ? null : HistoryCommitItem.Preview(message[(lineBreak + 1)..].Trim(), 2000);
        var author = detail.Author.Contains('<', StringComparison.Ordinal) ? detail.Author[..detail.Author.IndexOf('<', StringComparison.Ordinal)].Trim() : detail.Author;
        Required<TextBlock>("SearchPreviewMeta").Text = string.Join(" · ", new[] { reference, author, detail.CommitId[..7] }.OfType<string>());
        var files = Required<ItemsControl>("SearchPreviewFiles"); files.ItemsSource = null;
        ShowPreviewPart("SearchPreviewCommit");
        Required<ScrollViewer>("SearchPreviewCommit").Offset = default;
        if (_revisions is null) return;
        var changed = await _revisions.CompareAsync(detail.Comparison(), token);
        if (!PreviewCurrent(request)) return;
        files.ItemsSource = changed.Files.Take(200).Select(file => new ChangedFileItem(new(file.Path, null, ".", file.Status), IsRevision: true)
        { Additions = file.Additions, Deletions = file.Deletions, IsBinary = file.IsBinary }).ToArray();
    }

    private bool PreviewCurrent(CancellationTokenSource request) => !_closed && _previewing == request && !request.IsCancellationRequested && SearchPanel.IsVisible;

    private void ShowPreviewPart(string name)
    {
        foreach (var part in new[] { "SearchPreviewCode", "SearchPreviewDiff", "SearchPreviewCommit" }) Required<Control>(part).IsVisible = part == name;
        Required<TextBlock>("SearchPreviewNotice").IsVisible = false;
        Required<Control>("SearchPreview").Opacity = 1;
    }

    private void ShowPreviewNotice(string text)
    {
        foreach (var part in new[] { "SearchPreviewCode", "SearchPreviewDiff", "SearchPreviewCommit" }) Required<Control>(part).IsVisible = false;
        var notice = Required<TextBlock>("SearchPreviewNotice"); notice.Text = text; notice.IsVisible = true;
        Required<Control>("SearchPreview").Opacity = 1;
    }

    private static string FirstLines(string text, int count)
    {
        var index = -1;
        for (var line = 0; line < count; line++)
        {
            index = text.IndexOf('\n', index + 1);
            if (index < 0) return text;
        }
        return text[..(index + 1)];
    }

    /// <summary>Opens a result in its module; a "show more" row opens that category's own tab instead.</summary>
    private void ActivateSearchRow(SearchRow row, bool secondary)
    {
        if (row is SearchMoreRow more) { SearchCategoryTabs.SelectedIndex = Array.IndexOf(SearchTabs, more.Category); return; }
        if (row is not SearchResultRow result) return;
        _modals.Dismiss();
        PendingInspection = result.Target switch
        {
            string path => secondary ? ShowRepositoryFilesAsync("HEAD", historyPath: path) : ShowRepositoryFilesAsync("HEAD", filePath: path),
            TextHit hit => secondary ? ShowRepositoryFilesAsync("HEAD", historyPath: hit.Match.Path) : OpenTextHitAsync(hit),
            FileChange change => secondary ? ShowRepositoryFilesAsync("HEAD", filePath: change.Path) : OpenChangedFileAsync(change.Path),
            GraphReference reference => secondary ? CompareWithCurrentAsync(reference.Name) : OpenGraphAtAsync(reference.Name),
            CommitSummary commit => secondary ? ReviewCommitAsync(commit.CommitId) : GoToGraphCommitAsync(commit.CommitId),
            _ => Task.CompletedTask
        };
    }

    private async Task OpenChangedFileAsync(string path, int? line = null)
    {
        await EnterRecentChangesAsync();
        await _recentReady;
        if (!_allFiles.Any(file => file.Path == path)) return;
        FilterFiles(path);
        await PendingInspection;
        if (line is { } number) await RevealDiffLineAsync(number);
    }

    /// <summary>
    /// Opens a text match where its text can be seen. The committed text is in Files; a working-copy match in a file without
    /// changes is too. A file with changes is opened in Changes instead, because Files only shows committed content.
    /// </summary>
    private Task OpenTextHitAsync(TextHit hit)
    {
        var at = new TextLocation(hit.Match.Line, hit.Match.Column, hit.Length);
        if (hit.Source == TextSearchSource.WorkingCopy && _snapshot?.Files.Any(file => file.Path == hit.Match.Path) == true)
            return OpenChangedFileAsync(hit.Match.Path, hit.Match.Line);
        return ShowRepositoryFilesAsync(hit.CommitId ?? "HEAD", filePath: hit.Match.Path, at: at);
    }

    /// <summary>Eases a new-file line of the current diff to the reading line, selects it and highlights it.</summary>
    private async Task RevealDiffLineAsync(int newLine)
    {
        var split = _diffMode.SelectedIndex == 1 && _splitDiff is not null;
        var (editor, rows, decoration) = split ? (_after, _splitDiff!.After.Lines, _afterDecoration) : (_diff, _unifiedLines, _decoration);
        var row = rows.Where(item => item.Value.NewLine == newLine).Select(item => item.Key).DefaultIfEmpty(0).First();
        if (row == 0 || row > editor.Document.LineCount) return;
        if (!await RevealLine(editor, row, animate: true)) return;
        var line = editor.Document.GetLineByNumber(row);
        editor.Select(line.Offset, line.Length);
        _ = decoration.FlashRun(row);
    }

    private TextSearchQuery TextQuery(string text)
    {
        var source = Required<ComboBox>("SearchTextSource").SelectedIndex == 1 ? TextSearchSource.Committed : TextSearchSource.WorkingCopy;
        var masks = TextSearchQuery.ParseMasks(Required<TextBox>("SearchFileMask").Text);
        return new(text, source, Required<ToggleButton>("SearchMatchCase").IsChecked == true, Required<ToggleButton>("SearchWholeWord").IsChecked == true,
            Required<ToggleButton>("SearchRegex").IsChecked == true, masks.Count == 0 ? null : masks);
    }

    /// <summary>
    /// Searches file contents after a short pause, since every keystroke cancels the previous search and stops its Git
    /// process. The previous results stay, dimmed, until the new ones arrive.
    /// </summary>
    private async Task SearchTextAsync(string text, string root, CancellationTokenSource request)
    {
        var list = SearchResultList;
        if (_textSearch is null) { ApplySearchRows([], "Text search is unavailable in this window."); return; }
        if (text.Length < TextSearchQuery.MinimumLength) { ApplySearchRows([], EmptySearchNotice(SearchCategory.Text, "")); return; }
        list.Opacity = .55;
        try
        {
            await Task.Delay(TextSearchPause, request.Token);
            var query = TextQuery(text);
            var result = await _textSearch.SearchAsync(root, query, request.Token);
            if (!SearchCurrent(request, root)) return;
            var rows = new List<SearchRow>(SearchEverywhereRanking.Text(result, query));
            if (result.HasMore) rows.Add(new SearchHintRow($"Showing the first {result.Matches.Count:N0} matches. Narrow the search with more text or a file mask."));
            ApplySearchRows(rows, $"No text matches “{text}”.");
        }
        catch (OperationCanceledException) { }
        catch (InspectionException error) { if (SearchCurrent(request, root)) ApplySearchRows([], error.Message); }
        finally { if (_searching == request) list.Opacity = 1; }
    }

    /// <summary>Shows the whole file around a text match, with the match selected at the reading line.</summary>
    private async Task PreviewTextAsync(string root, TextHit hit, CancellationTokenSource request)
    {
        var token = request.Token;
        RepositoryFileContent content;
        if (hit.Source == TextSearchSource.Committed && _repositoryFilesReader is not null && hit.CommitId is { } commit)
            content = await _repositoryFilesReader.ReadFileAsync(await _repositoryFilesReader.ResolveTreeAsync(root, commit, token), hit.Match.Path, token);
        else if (_textSearch is not null) content = await _textSearch.ReadWorkingFileAsync(root, hit.Match.Path, token);
        else { ShowPreviewNotice("No preview is available."); return; }
        if (!PreviewCurrent(request)) return;
        if (content.Text is not { } text) { ShowPreviewNotice("This file has no text preview."); return; }
        if (hit.Match.LineOffset > 0 || hit.Match.ClippedEnd || text.Length > TextPreviewLimit)
        {
            // A minified or generated file can hold megabytes on one line; preview the part around the match instead.
            var clipped = Required<TextEditor>("SearchPreviewCode");
            ShowPreviewPart("SearchPreviewCode");
            var snippet = (hit.Match.LineOffset > 0 ? "…" : "") + hit.Match.LineText + (hit.Match.ClippedEnd ? "…" : "");
            _searchCodeColors.SetText(snippet, FileSyntaxColors.NoTokens);
            var from = Math.Clamp(hit.Match.Column - 1 - hit.Match.LineOffset + (hit.Match.LineOffset > 0 ? 1 : 0), 0, snippet.Length);
            clipped.Select(from, Math.Clamp(hit.Length, 0, snippet.Length - from));
            return;
        }
        var tokens = text.Length <= 300_000 ? FileSyntaxColors.ReadLocalTokens(FragmentLexer.Detect(hit.Match.Path), text, token) : FileSyntaxColors.NoTokens;
        ShowPreviewPart("SearchPreviewCode");
        var editor = Required<TextEditor>("SearchPreviewCode");
        _searchCodeColors.SetText(text, tokens);
        if (hit.Match.Line > editor.Document.LineCount) return;
        var line = editor.Document.GetLineByNumber(hit.Match.Line);
        var start = line.Offset + Math.Clamp(hit.Match.Column - 1, 0, line.Length);
        editor.Select(start, Math.Clamp(hit.Length, 0, line.EndOffset - start));
        var column = hit.Match.Column;
        Dispatcher.UIThread.Post(() =>
        {
            if (!PreviewCurrent(request) || editor.FindDescendantOfType<ScrollViewer>() is not { } scroller) return;
            // The file was just loaded, so rows above the match still have default heights; with wrap on they grow once
            // shown, and the match's own visual row is kept at the reading line while they settle.
            DiffScrollLink.KeepReading(editor, scroller, hit.Match.Line, column);
        }, DispatcherPriority.Loaded);
    }

    private Task OpenGraphAtAsync(string reference)
    {
        if (_graphs is null) return Task.CompletedTask;
        ShowGraph();
        return LoadGraphAsync(reference: reference);
    }

    /// <summary>Selects a commit in the graph with its details open, loading the graph from that commit when it is not already shown.</summary>
    private async Task GoToGraphCommitAsync(string commitId)
    {
        if (_graphs is null) { await ReviewCommitAsync(commitId); return; }
        ShowGraph();
        if (_graphPage is null || !_graphRows.Any(row => row.Commit.CommitId == commitId)) await LoadGraphAsync(reference: commitId);
        if (_graphRows.FirstOrDefault(row => row.Commit.CommitId == commitId) is not { } target) return;
        var list = Required<ListBox>("GraphCommits");
        list.SelectedItem = target; list.ScrollIntoView(target);
        _graphInspector = true; UpdateGraphInspector();
    }

    private async Task ReviewCommitAsync(string commitId)
    {
        if (_snapshot is not { } snapshot || _history is null || _revisions is null) return;
        try
        {
            var detail = await _history.CommitAsync(snapshot.Root, commitId);
            var endpoints = detail.Comparison();
            await CompareRevisionsAsync(new(endpoints.BaseName, endpoints.TargetName), endpoints, detail);
        }
        catch (InspectionException error) { _status.Text = error.Message; }
    }

    private Task CompareWithCurrentAsync(string reference) =>
        _revisions is null ? Task.CompletedTask : CompareRevisionsAsync(new RevisionSelection("HEAD", reference));
}
