using Avalonia.VisualTree;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Threading;
using Treesi.Application;
using Treesi.Desktop.Appearance;
using Treesi.Domain;

namespace Treesi.Desktop;

public sealed partial class RepositoryFilesView : UserControl
{
    private readonly BlameMargin _blame = new();
    private readonly FileSyntaxColors _codeColors, _blameColors;
    private SearchablePicker? _commitPicker;
    private Control? _historyHeader;
    private bool _syncingBranch, _syncingCommit;
    private IReadOnlyList<RevisionOption> _branches = [];
    private IRepositoryFilesReader? _reader;
    private IHistoryService? _history;
    private IRevisionService? _revisions;
    private RepositoryTree? _tree;
    private RepositoryEntry? _file;
    private RepositoryFileContent? _content;
    private IReadOnlyDictionary<int, IReadOnlyList<CodeToken>>? _sourceTokens;
    private bool _sourceGrammarAttempted;
    private CancellationTokenSource? _browsing, _reading, _readingPatch, _indexing;
    private (RepositoryTree Tree, IReadOnlyList<RepositoryEntry> Files)? _allFiles;
    private const int MatchLimit = 300;
    private string? _repository;
    private int _page;
    private bool _configuring;

    public RepositoryFilesView()
    {
        InitializeComponent();
        InitializeHistoryDiff();
        _codeColors = new(RepositoryFileCode);
        _blameColors = new(RepositoryFileBlame);
        foreach (var editor in new[] { RepositoryFileCode, RepositoryFilePatch, RepositoryFileBlame })
        {
            editor.Options.EnableHyperlinks = false;
            editor.Options.EnableEmailHyperlinks = false;
            editor.Options.AllowScrollBelowDocument = false;
        }
        FilesRevision.ItemTemplate = ChoiceTemplate;
        FilesRevision.PropertyChanged += (_, args) =>
        {
            if (args.Property == SearchablePicker.TextProperty && !_syncingBranch && FilesRevision.Text is not null)
                Pending = BrowseAsync();
        };
        RepositoryFileBlame.TextArea.LeftMargins.Add(_blame);
        _blame.ConfigureTooltip(BlameTooltipPopup, BlameTooltipText);
        InitializeBlameViewport();
        InitializeBlameResize();
        RepositoryFileBlame.TextArea.Caret.PositionChanged += (_, _) => SelectBlameRow(RepositoryFileBlame.TextArea.Caret.Line);
        _blame.RowPressed += (row, review) =>
        {
            RepositoryFileBlame.TextArea.Caret.Line = row;
            SelectBlameRow(row);
            RepositoryFileBlame.TextArea.Focus();
            if (review) ReviewBlamedCommit();
        };
        RepositoryFileTree.SelectionChanged += (_, args) =>
        {
            if (args.AddedItems.Count == 1 && args.AddedItems[0] is RepositoryFileNode { Entry: var entry }
                && entry.Path.Length > 0 && entry.Kind != RepositoryEntryKind.Directory)
                Pending = SelectFileAsync(entry);
        };
        RepositoryFileModes.SelectionChanged += (_, _) =>
        {
            if (!_configuring && _file is not null) Pending = RenderAsync(0);
        };
        InitializeFileSearch();
        PreviousFilePage.Click += (_, _) => Pending = RenderAsync(Math.Max(0, _page - PageSize));
        NextFilePage.Click += (_, _) => Pending = RenderAsync(_page + PageSize);
        FindRepositoryFileText.Click += (_, _) => FindText();
        RepositoryFileSearch.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            args.Handled = true;
            FindText();
        };
        InspectBlamedCommit.Click += (_, _) => ReviewBlamedCommit();
        RepositoryFileBlame.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            args.Handled = true;
            ReviewBlamedCommit();
        };
        ShowEmpty("Choose a file from the tree.");
    }

    public Task Pending { get; private set; } = Task.CompletedTask;

    internal IEnumerable<Control> FocusTargets()
    {
        yield return RepositoryFileTree.SelectedItem is { } selected
            ? RepositoryFileTree.TreeContainerFromItem(selected) ?? FilesRevision : FilesRevision;
        yield return RepositoryFileModes.ContainerFromIndex(Math.Max(0, RepositoryFileModes.SelectedIndex)) ?? FilesRevision;
        if (RepositoryFileCode.IsVisible) yield return RepositoryFileCode.TextArea;
        if (HistoryDiffPane.IsVisible)
        {
            if (_commitPicker is not null) yield return _commitPicker;
            yield return HistoryDiffLayout.ContainerFromIndex(Math.Max(0, HistoryDiffLayout.SelectedIndex)) ?? HistoryDiffLayout;
            yield return HistoryFullContext;
            if (HistoryDiffSplit.IsVisible)
            {
                yield return HistoryBeforeEditor.TextArea;
                yield return HistoryAfterEditor.TextArea;
            }
            else yield return RepositoryFilePatch.TextArea;
        }
        if (BlamePane.IsVisible)
        {
            yield return BlameAttributionGrip;
            yield return RepositoryFileBlame.TextArea;
        }
    }

    internal void Configure(IRepositoryFilesReader reader, IHistoryService? history, IRevisionService? revisions,
        SearchablePicker commitPicker, Control historyHeader, ReadingPreferences? reading = null)
    {
        ConfigureReading(reading ?? new ReadingPreferences(null));
        _reader = reader;
        _history = history;
        _revisions = revisions;
        _commitPicker = commitPicker;
        _historyHeader = historyHeader;
        commitPicker.ItemTemplate = ChoiceTemplate;
        commitPicker.PropertyChanged += (_, args) =>
        {
            if (args.Property == SearchablePicker.TextProperty && !_syncingCommit && HistoryDiffPane.IsVisible &&
                commitPicker.Text is { } commit && RevisionEndpoints.IsCommitId(commit))
                Pending = ShowPatchAsync(commit);
        };
    }

    /// <summary>
    /// Applies the window's wrap preference to every Files viewer and binds the toolbar toggle to it. Of the history
    /// split sides only the focused one keeps its reading row; the other follows.
    /// </summary>
    private void ConfigureReading(ReadingPreferences reading)
    {
        reading.Attach(RepositoryFileCode);
        reading.Attach(RepositoryFilePatch);
        reading.Attach(RepositoryFileBlame);
        reading.Attach(HistoryBeforeEditor, () => ActiveHistoryEditor == HistoryBeforeEditor);
        reading.Attach(HistoryAfterEditor, () => ActiveHistoryEditor == HistoryAfterEditor);
        FilesWrapLinesToggle.IsChecked = reading.WordWrap;
        FilesWrapLinesToggle.IsCheckedChanged += (_, _) =>
        {
            if (!reading.SetWordWrap(FilesWrapLinesToggle.IsChecked == true)) RepositoryFileStatus.Text = MainWindow.WrapNotSaved;
        };
        reading.Changed += () => FilesWrapLinesToggle.IsChecked = reading.WordWrap;
    }

    private static readonly IDataTemplate ChoiceTemplate = new FuncDataTemplate<RevisionOption>((option, _) =>
        new TextBlock
        {
            Text = option is null ? "" : option.Detail.Length == 0 ? option.Label : option.Label + "   ·   " + option.Detail,
            TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            FontSize = 12
        });

    /// <summary>Opens Files at a revision on the history of one file, starting with that revision.</summary>
    internal async Task OpenHistoryAsync(string repository, string revision, string path)
    {
        await OpenAsync(repository, revision);
        if (_tree is null) return;
        _configuring = true;
        try { RepositoryFileModes.SelectedIndex = 1; }
        finally { _configuring = false; }
        await RevealAsync(path);
        // A file the commit deleted is not in its tree, but its history still reaches the commit.
        if (_file?.Path != path) Pending = SelectFileAsync(new(path, path[(path.LastIndexOf('/') + 1)..], RepositoryEntryKind.File));
        await Pending;
    }

    /// <summary>Opens Files at a revision on the content of one file; with a location, eases to it and selects it.</summary>
    internal async Task OpenFileAsync(string repository, string revision, string path, TextLocation? at = null)
    {
        await OpenAsync(repository, revision);
        if (_tree is null) return;
        _configuring = true;
        try { RepositoryFileModes.SelectedIndex = 0; }
        finally { _configuring = false; }
        await RevealAsync(path);
        if (_file?.Path != path) Pending = SelectFileAsync(new(path, path[(path.LastIndexOf('/') + 1)..], RepositoryEntryKind.File));
        await Pending;
        if (at is not null) await RevealTextAsync(at);
    }

    /// <summary>
    /// Eases a line of the shown file to the reading line, then selects the text. The selection waits for the scroll, since
    /// moving the caret first would make the editor jump at once.
    /// </summary>
    private async Task RevealTextAsync(TextLocation at)
    {
        // The content arrives after the tree selection settles; wait for it briefly.
        for (var attempt = 0; attempt < 20 && !(RepositoryFileCode.IsVisible && RepositoryFileCode.Document.LineCount >= at.Line); attempt++)
        {
            await Pending;
            await Task.Delay(10);
        }
        var editor = RepositoryFileCode;
        if (!editor.IsVisible || editor.Document.LineCount < at.Line) return;
        var document = editor.Document;
        var line = document.GetLineByNumber(at.Line);
        var start = line.Offset + Math.Clamp(at.Column - 1, 0, line.Length);
        var length = Math.Clamp(at.Length, 0, line.EndOffset - start);
        if (editor.FindDescendantOfType<ScrollViewer>() is { } scroller)
        {
            // With wrap on, the column picks the visual row of the match rather than the line's first row.
            if (!await DiffMotion.ScrollAsync(scroller, DiffScrollLink.ReadingOffset(editor, scroller, at.Line, at.Column))) return;
            // Another file shown while the scroll ran owns the editor now; this landing is stale.
            if (!ReferenceEquals(editor.Document, document)) return;
            // Wrapped rows measured on arrival can move the line; keep it at the reading line while they settle.
            if (editor.WordWrap) DiffScrollLink.KeepReading(editor, scroller, at.Line, at.Column);
        }
        editor.Select(start, length);
    }

    /// <summary>Expands the folders that lead to a path and selects it in the tree when the viewed revision has it.</summary>
    private async Task RevealAsync(string path)
    {
        var nodes = RepositoryFileTree.ItemsSource as IEnumerable<RepositoryFileNode>;
        var segments = path.Split('/');
        for (var depth = 0; depth < segments.Length && nodes is not null; depth++)
        {
            var prefix = string.Join('/', segments.Take(depth + 1));
            var node = nodes.FirstOrDefault(item => item.Entry.Path == prefix);
            if (node is null) return;
            if (depth == segments.Length - 1)
            {
                if (node.IsDirectory) return;
                RepositoryFileTree.SelectedItem = node;
                Dispatcher.UIThread.Post(() => RepositoryFileTree.TreeContainerFromItem(node)?.BringIntoView(), DispatcherPriority.Loaded);
                return;
            }
            if (!node.IsDirectory) return;
            node.IsExpanded = true;
            await Pending;
            nodes = node.Children;
        }
    }

    internal Task OpenAsync(string repository, string revision)
    {
        Close();
        _repository = repository;
        _syncingBranch = true;
        try
        {
            FilesRevision.ItemsSource = new[] { BranchOption(revision) };
            FilesRevision.Text = revision;
        }
        finally { _syncingBranch = false; }
        return Pending = BrowseAsync();
    }

    internal void Close()
    {
        Stop(ref _browsing);
        _repository = null;
        _branches = [];
        FilesRevision.IsDropDownOpen = false;
        ResetSelection();
    }

    private void ResetSelection()
    {
        Stop(ref _reading);
        Stop(ref _readingPatch);
        _tree = null;
        _file = null;
        _content = null;
        _sourceTokens = null;
        _sourceGrammarAttempted = false;
        RepositoryFileTree.ItemsSource = null;
        Stop(ref _indexing);
        _allFiles = null;
        RepositoryFileMatches.ItemsSource = null;
        ResetBlameViewport();
        _blameColors.SetText("");
        ResetCommitPicker();
        _codeColors.SetText("");
        ClearHistoryDiff();
    }

    internal async Task BrowseAsync()
    {
        if (_repository is not { } repository || _reader is null) return;
        var revision = FilesRevision.Text?.Trim();
        if (string.IsNullOrEmpty(revision)) revision = "HEAD";
        Stop(ref _browsing);
        ResetSelection();
        var request = _browsing = new CancellationTokenSource();
        var token = request.Token;
        RepositoryFilePath.Text = "Select a file";
        FilesCheckedOut.Text = null;
        FilesCheckedOut.IsVisible = false;
        ShowEmpty("Reading the repository tree…");
        RepositoryFileStatus.Text = "";
        try
        {
            var scope = await _reader.ResolveTreeAsync(repository, revision, token);
            var rows = await _reader.ListDirectoryAsync(scope, null, token);
            if (request != _browsing || token.IsCancellationRequested) return;
            _tree = scope;
            RepositoryFileTree.ItemsSource = rows.Select(CreateNode).ToArray();
            RepositoryFileStatus.Text = ScopeLabel(scope);
            await ShowCheckedOutAsync(repository, revision, request, token);
            ShowEmpty(rows.Count == 0 ? "This commit has no files." : "Choose a file from the tree.");
            if (!string.IsNullOrWhiteSpace(RepositoryFileFilter.Text)) Pending = SearchFilesAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (request == _browsing) ShowEmpty(ErrorMessage(error, "The repository tree could not be read."));
        }
        if (request == _browsing && _branches.Count == 0) await LoadBranchesAsync(repository, revision, request, token);
    }

    private async Task ShowCheckedOutAsync(string repository, string revision, CancellationTokenSource request, CancellationToken token)
    {
        // The checked-out label is supplementary; browsing continues when it cannot be read.
        CheckedOutRevision current;
        try { current = await _reader!.ReadCheckedOutAsync(repository, token); }
        catch (Exception error) when (error is not OperationCanceledException) { return; }
        if (request != _browsing || token.IsCancellationRequested) return;
        FilesCheckedOut.Text = CheckedOutLabel(current, revision);
        FilesCheckedOut.IsVisible = FilesCheckedOut.Text is not null;
    }

    /// <summary>Notes what the folder has checked out, only when Files is viewing something else.</summary>
    internal static string? CheckedOutLabel(CheckedOutRevision current, string viewed)
    {
        if (current.Branch is null && current.CommitId is null) return null;
        var name = current.Branch is { } branch ? Graph.GraphLayout.ShortReference(branch) : null;
        if (viewed == "HEAD" || viewed == current.Branch || viewed == name || viewed == current.CommitId) return null;
        return name is null
            ? $"Checked out: detached {current.CommitId![..8]}"
            : $"Checked out: {name} · Viewing does not change the folder";
    }

    private async Task LoadBranchesAsync(string repository, string revision, CancellationTokenSource request, CancellationToken token)
    {
        if (_revisions is null) return;
        try
        {
            var refs = await _revisions.ReferencesAsync(repository, token);
            if (request != _browsing || token.IsCancellationRequested) return;
            _branches = refs.Items.Where(item => item.Kind == "branch").Select(item => BranchOption(item.Name)).ToArray();
            FilesRevision.ItemsSource = _branches.Any(option => option.Value == revision) ? _branches
                : [BranchOption(revision), .. _branches];
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (request == _browsing) ToolTip.SetTip(FilesRevision, ErrorMessage(error, "Local branches could not be listed."));
        }
    }

    private static RevisionOption BranchOption(string revision) => RevisionEndpoints.IsCommitId(revision)
        ? new(revision, revision[..8], "commit") : new(revision, Graph.GraphLayout.ShortReference(revision), "");

    private void InitializeFileSearch()
    {
        RepositoryFileFilter.PropertyChanged += (_, args) =>
        {
            if (args.Property == TextBox.TextProperty) Pending = SearchFilesAsync();
        };
        RepositoryFileFilter.KeyDown += (_, args) =>
        {
            switch (args.Key)
            {
                case Key.Escape when !string.IsNullOrEmpty(RepositoryFileFilter.Text):
                    RepositoryFileFilter.Text = ""; args.Handled = true; break;
                case Key.Down or Key.Enter when RepositoryFileMatches.IsVisible && RepositoryFileMatches.ItemCount > 0:
                    if (RepositoryFileMatches.SelectedIndex < 0) RepositoryFileMatches.SelectedIndex = 0;
                    if (args.Key == Key.Down) RepositoryFileMatches.ContainerFromIndex(RepositoryFileMatches.SelectedIndex)?.Focus();
                    args.Handled = true; break;
            }
        };
        RepositoryFileMatches.SelectionChanged += (_, _) =>
        {
            if (RepositoryFileMatches.SelectedItem is RepositoryFileMatch { Entry: var entry } && _file?.Path != entry.Path) Pending = SelectFileAsync(entry);
        };
    }

    /// <summary>Filters every file of the viewed revision by name or path; the list replaces the tree while a search is active.</summary>
    internal async Task SearchFilesAsync()
    {
        var query = RepositoryFileFilter.Text?.Trim() ?? "";
        var searching = query.Length > 0;
        RepositoryFileTree.IsVisible = !searching;
        RepositoryFileMatches.IsVisible = searching;
        RepositoryFileMatchesNotice.IsVisible = false;
        if (!searching) { Stop(ref _indexing); RepositoryFileMatches.ItemsSource = null; return; }
        if (_tree is not { } tree || _reader is null) return;
        if (_allFiles is not { } index || index.Tree != tree)
        {
            if (_indexing is not null) return;
            var request = _indexing = new CancellationTokenSource(); var token = request.Token;
            ShowMatchesNotice("Indexing files…");
            try
            {
                var files = await _reader.ListFilesAsync(tree, token);
                if (request != _indexing || _tree != tree) return;
                _allFiles = (tree, files);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception error)
            {
                if (request == _indexing) ShowMatchesNotice(ErrorMessage(error, "The files could not be listed for search."));
                return;
            }
            finally { if (request == _indexing) _indexing = null; }
            query = RepositoryFileFilter.Text?.Trim() ?? "";
            if (query.Length == 0) return;
        }
        var (matches, total) = MatchFiles(_allFiles!.Value.Files, query, MatchLimit);
        RepositoryFileMatches.ItemsSource = matches;
        if (total == 0) ShowMatchesNotice("No files match “" + HistoryCommitItem.Preview(query, 80) + "”.");
        else if (total > matches.Count) ShowMatchesNotice($"Showing {matches.Count:N0} of {total:N0} matches. Type more to narrow them.", top: false);
        else RepositoryFileMatchesNotice.IsVisible = false;
    }

    private void ShowMatchesNotice(string text, bool top = true)
    {
        RepositoryFileMatchesNotice.Text = text;
        RepositoryFileMatchesNotice.VerticalAlignment = top ? Avalonia.Layout.VerticalAlignment.Top : Avalonia.Layout.VerticalAlignment.Bottom;
        RepositoryFileMatchesNotice.IsVisible = true;
    }

    /// <summary>Every space-separated term must appear in the path; names that start with the query rank first.</summary>
    internal static (IReadOnlyList<RepositoryFileMatch> Matches, int Total) MatchFiles(IReadOnlyList<RepositoryEntry> files, string query, int limit)
    {
        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var found = files.Where(file => terms.All(term => file.Path.Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray();
        int Rank(RepositoryEntry file) =>
            file.Name.Equals(query, StringComparison.OrdinalIgnoreCase) ? 0
            : file.Name.StartsWith(terms[0], StringComparison.OrdinalIgnoreCase) ? 1
            : file.Name.Contains(terms[0], StringComparison.OrdinalIgnoreCase) ? 2 : 3;
        var ranked = found.OrderBy(Rank).ThenBy(file => file.Path.Length).ThenBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
            .Take(limit).Select(file => new RepositoryFileMatch(file)).ToArray();
        return (ranked, found.Length);
    }


    private RepositoryFileNode CreateNode(RepositoryEntry entry) => new(entry, node => Pending = ExpandAsync(node));

    private async Task ExpandAsync(RepositoryFileNode node)
    {
        if (_browsing is not { } request || _tree is not { } tree || _reader is null || node.Loading || node.Loaded) return;
        var token = request.Token;
        node.Loading = true;
        try
        {
            var entries = await _reader.ListDirectoryAsync(tree, node.Entry.Path, token);
            if (request != _browsing || token.IsCancellationRequested) return;
            node.Children.Clear();
            foreach (var entry in entries) node.Children.Add(CreateNode(entry));
            node.Loaded = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (request != _browsing) return;
            node.Children.Clear();
            node.Children.Add(new(new("", "Could not read folder", RepositoryEntryKind.File)));
            RepositoryFileStatus.Text = ErrorMessage(error, "The folder could not be read.");
        }
        finally { node.Loading = false; }
    }

    private Task SelectFileAsync(RepositoryEntry file)
    {
        _file = file;
        _content = null;
        _sourceTokens = null;
        _sourceGrammarAttempted = false;
        RepositoryFilePath.Text = HistoryCommitItem.Preview(file.Path, 1024);
        ToolTip.SetTip(RepositoryFilePath, RepositoryFilePath.Text);
        return RenderAsync(0);
    }

    private static int PageSize => new HistoryQuery().Limit;

    private async Task RenderAsync(int page, BlameLine? blamed = null)
    {
        if (_tree is not { } tree || _file is not { } file || _reader is null) return;
        Stop(ref _reading);
        Stop(ref _readingPatch);
        var request = _reading = new CancellationTokenSource();
        var token = request.Token;
        _page = page;
        var mode = RepositoryFileModes.SelectedIndex;
        RepositoryFileStatus.Text = ScopeLabel(tree);
        ShowEmpty("Reading file data…");
        ClearHistoryDiff();
        try
        {
            if (file.Kind == RepositoryEntryKind.Submodule)
            {
                ShowEmpty("This is a submodule reference. Browse the submodule in its own repository.");
                return;
            }
            if (mode == 1)
            {
                if (_history is null) { ShowEmpty("File history is unavailable."); return; }
                var history = await _history.PageAsync(tree.Root, new(tree.CommitId, file.Path, page), token);
                if (request != _reading) return;
                var commits = history.Items.ToList();
                if (blamed is not null && commits.All(commit => commit.CommitId != blamed.CommitId))
                    commits.Insert(0, new(blamed.CommitId, blamed.Summary, blamed.Author, blamed.Date));
                if (commits.Count == 0) { ShowEmpty("No changes were found at this path."); return; }
                var selected = blamed?.CommitId ?? commits[0].CommitId;
                SetCommits(commits, selected);
                SetPageButtons(page > 0, history.NextOffset is not null);
                Show(HistoryDiffPane);
                await ShowPatchAsync(selected);
                return;
            }
            if (file.Kind == RepositoryEntryKind.SymbolicLink && mode == 2)
            {
                ShowEmpty("Blame is unavailable for symbolic links.");
                return;
            }
            var content = _content ?? await _reader.ReadFileAsync(tree, file.Path, token);
            if (request != _reading) return;
            _content = content;
            if (content.Text is null) { ShowEmpty("This file has no UTF-8 text preview."); return; }
            var language = FragmentLexer.Detect(file.Path);
            var scope = file.Kind == RepositoryEntryKind.File ? TextMateColorizer.ScopeFor(file.Path, language) : null;
            if (_sourceTokens is null)
            {
                var colors = language is not (FragmentLanguage.Plain or FragmentLanguage.Markdown) && content.Text.Length >= 16000
                    ? await Task.Run(() => FileSyntaxColors.ReadLocalTokens(language, content.Text, token), token)
                    : FileSyntaxColors.ReadLocalTokens(language, content.Text, token);
                if (request != _reading || token.IsCancellationRequested) return;
                _sourceTokens = colors;
            }
            if (mode == 0)
            {
                _codeColors.SetText(content.Text, _sourceTokens);
                RepositoryFileCode.ScrollToLine(1);
                RepositoryFileStatus.Text = $"{ScopeLabel(tree)} · {content.LineCount} lines";
                Show(RepositoryFileCode);
                await UpgradeSourceColorsAsync(request, scope, content.Text, _codeColors);
                return;
            }
            if (content.LineCount == 0) { ShowEmpty("This file has no lines to annotate."); return; }
            await Task.WhenAll(ShowBlameAsync(tree, content), UpgradeSourceColorsAsync(request, scope, content.Text, _blameColors));
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (request == _reading) ShowEmpty(ErrorMessage(error, "The selected file could not be read."));
        }
    }

    private async Task UpgradeSourceColorsAsync(CancellationTokenSource request, string? scope, string text, FileSyntaxColors editor)
    {
        if (scope is null || _sourceGrammarAttempted) return;
        var token = request.Token;
        var tokens = await Task.Run(() => TextMateColorizer.TryReadTokens(scope, text, token), token);
        if (request != _reading || token.IsCancellationRequested) return;
        _sourceGrammarAttempted = true;
        if (tokens is null) return;
        _sourceTokens = tokens;
        editor.SetTokens(tokens);
    }

    private void ResetCommitPicker()
    {
        if (_commitPicker is null) return;
        _syncingCommit = true;
        try
        {
            _commitPicker.IsDropDownOpen = false;
            _commitPicker.Text = null;
            _commitPicker.ItemsSource = null;
            if (_historyHeader is not null) _historyHeader.IsVisible = false;
        }
        finally { _syncingCommit = false; }
    }

    private void SetCommits(IEnumerable<CommitSummary> commits, string selected)
    {
        if (_commitPicker is null) return;
        _syncingCommit = true;
        try
        {
            _commitPicker.ItemsSource = commits.Select(commit => new RevisionOption(commit.CommitId,
                commit.CommitId[..8] + " · " + HistoryCommitItem.Preview(commit.Subject, 72),
                HistoryCommitItem.Preview(commit.Author, 36) + " · " + HistoryCommitItem.Preview(commit.AuthoredAt, 25))).ToArray();
            _commitPicker.Text = selected;
        }
        finally { _syncingCommit = false; }
    }

    private void SelectBlameRow(int row)
    {
        _blame.SelectRow(row);
        var line = _blame.Selected;
        InspectBlamedCommit.IsEnabled = line is not null && _history is not null && _revisions is not null;
        var detail = line is null ? null : $"{line.ShortCommit} · {line.Author} · {line.Date} · {line.Summary}";
        AutomationProperties.SetHelpText(RepositoryFileBlame.TextArea, detail);
    }

    private void ReviewBlamedCommit()
    {
        if (_blame.Selected is not { } line || _history is null || _revisions is null) return;
        _configuring = true;
        try { RepositoryFileModes.SelectedIndex = 1; }
        finally { _configuring = false; }
        Pending = RenderAsync(0, line);
    }

    internal void FocusSearch()
    {
        if (RepositoryFileSearch.IsEnabled) RepositoryFileSearch.Focus();
    }

    internal void FindText(bool previous = false)
    {
        var query = RepositoryFileSearch.Text;
        var editor = BlamePane.IsVisible ? RepositoryFileBlame : HistoryDiffPane.IsVisible ? ActiveHistoryEditor : RepositoryFileCode;
        if (!editor.IsVisible || string.IsNullOrEmpty(query)) return;
        var text = editor.Text;
        var selection = editor.SelectionStart;
        var offset = previous
            ? selection == 0 ? -1 : text.LastIndexOf(query, selection - 1, StringComparison.OrdinalIgnoreCase)
            : text.IndexOf(query, selection + editor.SelectionLength, StringComparison.OrdinalIgnoreCase);
        if (offset < 0) offset = previous ? text.LastIndexOf(query, StringComparison.OrdinalIgnoreCase) : text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (offset < 0) return;
        editor.Select(offset, query.Length);
        var location = editor.Document.GetLocation(offset);
        // A match deep in a wrapped line lands on its own visual row, at the reading line.
        if (editor.WordWrap && editor.FindDescendantOfType<ScrollViewer>() is { } scroller)
            DiffScrollLink.KeepReading(editor, scroller, location.Line, location.Column);
        else editor.ScrollToLine(location.Line);
    }

    private void Show(Control surface)
    {
        RepositoryFileCode.IsVisible = surface == RepositoryFileCode;
        HistoryDiffPane.IsVisible = surface == HistoryDiffPane;
        if (_historyHeader is not null) _historyHeader.IsVisible = HistoryDiffPane.IsVisible;
        if (!HistoryDiffPane.IsVisible && _commitPicker is not null) _commitPicker.IsDropDownOpen = false;
        BlamePane.IsVisible = surface == RepositoryFileBlame;
        if (!BlamePane.IsVisible) ResetBlameViewport();
        InspectBlamedCommit.IsVisible = surface == RepositoryFileBlame && _history is not null && _revisions is not null;
        RepositoryFileEmpty.IsVisible = surface == RepositoryFileEmpty;
        RepositoryFileSearch.IsEnabled = FindRepositoryFileText.IsEnabled = RepositoryFileCode.IsVisible || BlamePane.IsVisible || HistoryDiffPane.IsVisible;
    }

    private void ShowEmpty(string message)
    {
        RepositoryFileEmpty.Text = message;
        SetPageButtons(false, false);
        Show(RepositoryFileEmpty);
    }

    private void SetPageButtons(bool previous, bool next)
    {
        PreviousFilePage.IsVisible = previous;
        NextFilePage.IsVisible = next;
    }

    private static string ScopeLabel(RepositoryTree tree) => $"{HistoryCommitItem.Preview(tree.Revision, 120)} · {tree.CommitId[..8]}";
    private static string ErrorMessage(Exception error, string fallback) => error is InspectionException known ? known.Message : fallback;

    private static void Stop(ref CancellationTokenSource? source)
    {
        var current = source;
        source = null;
        current?.Cancel();
        current?.Dispose();
    }
}
