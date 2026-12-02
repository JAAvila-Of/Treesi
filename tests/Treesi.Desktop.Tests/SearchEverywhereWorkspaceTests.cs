using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Desktop.Appearance;
using Treesi.Desktop.Graph;
using Treesi.Domain;

namespace Treesi.Desktop.Tests;

[TestFixture]
public sealed class SearchEverywhereWorkspaceTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "search-everywhere", "repo");
    private static string Id(int value) => value.ToString("x40");

    [AvaloniaTest]
    public async Task ShiftTwiceOpensTheSearchAndEscapeClosesIt()
    {
        var window = Create(out _);
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            Settle(window);
            Tap(window, Key.LeftShift); Tap(window, Key.LeftShift);
            Settle(window);
            Get<Border>(window, "SearchEverywherePanel").IsVisible.Test().BeTrue();
            Get<TextBox>(window, "SearchEverywhereInput").IsFocused.Test().BeTrue();
            // The panel sits near the top centre of the window, like a command palette.
            var panel = Get<Border>(window, "SearchEverywherePanel");
            var left = panel.TranslatePoint(default, window)!.Value;
            (Math.Abs(left.X + panel.Bounds.Width / 2 - window.ClientSize.Width / 2) <= 2).Test().BeTrue();
            (left.Y < window.ClientSize.Height / 4).Test().BeTrue();
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            panel.IsVisible.Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest, TestCase("dark"), TestCase("light")]
    public async Task TypingFindsFilesWithAPreviewAndEnterOpensTheFile(string theme)
    {
        var window = Create(out var services, theme);
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            Click(window, "SearchEverywhereButton");
            await TypeAsync(window, "mwg");
            var rows = Results(window);
            var first = (SearchResultRow)rows.First(row => row is SearchResultRow);
            first.Title.Test().Be("MainWindow.Graph.cs");
            first.Detail.Test().Be("src/Treesi.Desktop");
            rows.OfType<SearchHeaderRow>().First().Title.Test().Be("FILES");
            await window.PendingSearchPreview;
            Settle(window);
            Get<TextEditor>(window, "SearchPreviewCode").IsVisible.Test().BeTrue();
            Get<TextEditor>(window, "SearchPreviewCode").Text.Contains("partial class MainWindow", StringComparison.Ordinal).Test().BeTrue();
            Get<TextBlock>(window, "SearchFooterLocation").Text.Test().Be("src/Treesi.Desktop/MainWindow.Graph.cs");
            SaveFrame(window, $"search-{theme}-files.png");
            Press(window, Key.Enter);
            Get<Border>(window, "SearchEverywherePanel").IsVisible.Test().BeFalse();
            await window.PendingInspection;
            Get<ContentControl>(window, "RepositoryFilesHost").IsVisible.Test().BeTrue();
            services.Files.Read.Last().Test().Be("src/Treesi.Desktop/MainWindow.Graph.cs");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task PrefixesChooseACategoryAndCommitsOpenInTheGraphWithTheirDetails()
    {
        var window = Create(out var services);
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            Click(window, "SearchEverywhereButton");
            await TypeAsync(window, "/c accion");
            Get<TabStrip>(window, "SearchCategories").SelectedIndex.Test().Be(2);
            services.CommitSearch.Queries.Last().Text.Test().Be("accion");
            services.CommitSearch.Queries.Last().Scope.Test().Be(CommitSearchScope.AllReferences);
            var commit = (SearchResultRow)Results(window).First(row => row is SearchResultRow);
            commit.Title.Test().Be("fix: accionistas totals");
            await window.PendingSearchPreview;
            Settle(window);
            Get<SelectableTextBlock>(window, "SearchPreviewTitle").Text.Test().Be("fix: accionistas totals");
            Get<ItemsControl>(window, "SearchPreviewFiles").ItemCount.Test().Be(1);
            Press(window, Key.Enter);
            await window.PendingInspection;
            Get<ListBox>(window, "GraphCommits").SelectedItem.Test().BeOfType<GraphRow>();
            ((GraphRow)Get<ListBox>(window, "GraphCommits").SelectedItem!).Commit.CommitId.Test().Be(Id(1003));
            Get<Control>(window, "GraphInspector").IsVisible.Test().BeTrue();

            // Alt+Enter runs the secondary action: review every change of the commit.
            Click(window, "SearchEverywhereButton");
            await TypeAsync(window, "/c accion");
            Press(window, Key.Enter, RawInputModifiers.Alt);
            await window.PendingInspection;
            services.Revisions.Compared.Last().TargetCommitId.Test().Be(Id(1003));
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task TabCyclesCategoriesAndBranchesOpenTheGraphThere()
    {
        var window = Create(out var services);
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            Click(window, "SearchEverywhereButton");
            await TypeAsync(window, "report");
            var categories = Get<TabStrip>(window, "SearchCategories");
            Press(window, Key.Tab); categories.SelectedIndex.Test().Be(1);
            Press(window, Key.Tab, RawInputModifiers.Shift); categories.SelectedIndex.Test().Be(0);
            // Every kind of result appears in All, grouped, with the changed file and the branch.
            var titles = Results(window).OfType<SearchHeaderRow>().Select(row => row.Title).ToArray();
            titles.Test().Contain("CHANGES"); titles.Test().Contain("BRANCHES & TAGS");
            await TypeAsync(window, "/b report");
            var branch = (SearchResultRow)Results(window).First(row => row is SearchResultRow);
            branch.Title.Test().Be("feature/report");
            Press(window, Key.Enter);
            await window.PendingInspection;
            services.Graphs.Queries.Last().Reference.Test().Be("refs/heads/feature/report");
            Get<Control>(window, "GraphFrame").IsVisible.Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ChangedFilesPreviewTheirDiffAndOpenInRecentChanges()
    {
        var window = Create(out var services);
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            Click(window, "SearchEverywhereButton");
            await TypeAsync(window, "/x report");
            var change = (SearchResultRow)Results(window).First(row => row is SearchResultRow);
            change.Title.Test().Be("report.cs");
            await window.PendingSearchPreview;
            Settle(window);
            Get<TextEditor>(window, "SearchPreviewDiff").IsVisible.Test().BeTrue();
            Get<TextEditor>(window, "SearchPreviewDiff").Text.Contains("+new total", StringComparison.Ordinal).Test().BeTrue();
            Press(window, Key.Enter);
            await window.PendingInspection;
            Settle(window);
            services.Recent.DiffPaths.Last().Test().Be("src/report.cs");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest, TestCase("dark"), TestCase("light")]
    public async Task TextMatchesPreviewTheirLineAndOpenThereInFiles(string theme)
    {
        var window = Create(out var services, theme);
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            Click(window, "SearchEverywhereButton");
            await TypeAsync(window, "/t total");
            Get<TabStrip>(window, "SearchCategories").SelectedIndex.Test().Be(5);
            Get<Control>(window, "SearchTextToggles").IsVisible.Test().BeTrue();
            Get<Control>(window, "SearchTextOptions").IsVisible.Test().BeTrue();
            Get<Control>(window, "SearchAllBranches").IsVisible.Test().BeFalse();
            services.Text.Queries.Last().Text.Test().Be("total");
            services.Text.Queries.Last().Source.Test().Be(TextSearchSource.WorkingCopy);
            var rows = Results(window).OfType<SearchResultRow>().ToArray();
            rows.Select(row => row.Meta).SequenceEqual(["report.cs:2", "readme.md:3"]).Test().BeTrue();
            // Move to the unchanged file's match: its preview shows the file with the match selected.
            Press(window, Key.Down);
            await window.PendingSearchPreview; Settle(window);
            var preview = Get<TextEditor>(window, "SearchPreviewCode");
            preview.IsVisible.Test().BeTrue();
            preview.SelectedText.Test().Be("total");
            preview.TextArea.Caret.Line.Test().Be(3);
            Get<TextBlock>(window, "SearchFooterLocation").Text.Test().Be("docs/readme.md:3:5 · working copy");
            SaveFrame(window, $"search-{theme}-text.png");
            Press(window, Key.Enter);
            await window.PendingInspection;
            Settle(window);
            Get<ContentControl>(window, "RepositoryFilesHost").IsVisible.Test().BeTrue();
            var surface = (RepositoryFilesView)Get<ContentControl>(window, "RepositoryFilesHost").Content!;
            var code = surface.FindControl<TextEditor>("RepositoryFileCode")!;
            code.SelectedText.Test().Be("total");
            code.TextArea.Caret.Line.Test().Be(3);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task TextOptionsReachTheSearchAndAChangedFileOpensItsDiffAtTheLine()
    {
        var window = Create(out var services);
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            Click(window, "SearchEverywhereButton");
            await TypeAsync(window, "/t total");
            Get<ToggleButton>(window, "SearchMatchCase").IsChecked = true;
            Get<ToggleButton>(window, "SearchWholeWord").IsChecked = true;
            Get<TextBox>(window, "SearchFileMask").Text = "*.cs, *.md";
            Get<ComboBox>(window, "SearchTextSource").SelectedIndex = 1;
            await window.PendingSearch; Settle(window);
            var query = services.Text.Queries.Last();
            query.MatchCase.Test().BeTrue(); query.WholeWord.Test().BeTrue(); query.Regex.Test().BeFalse();
            query.FileMasks!.SequenceEqual(["*.cs", "*.md"]).Test().BeTrue();
            query.Source.Test().Be(TextSearchSource.Committed);
            // Committed matches preview the commit's file.
            await window.PendingSearchPreview; Settle(window);
            services.Files.Read.Last().Test().Be("src/report.cs");

            // In the working copy, src/report.cs has uncommitted changes, so its match opens in Changes at that line.
            Get<ComboBox>(window, "SearchTextSource").SelectedIndex = 0;
            await window.PendingSearch; Settle(window);
            Press(window, Key.Enter);
            await window.PendingInspection;
            Settle(window);
            services.Recent.DiffPaths.Last().Test().Be("src/report.cs");
            Get<TextEditor>(window, "DiffEditor").SelectedText.Test().Be("+new total");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task AMatchOnAHugeLinePreviewsOnlyThePartAroundIt()
    {
        var window = Create(out _);
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            Click(window, "SearchEverywhereButton");
            await TypeAsync(window, "/t render");
            var row = Results(window).OfType<SearchResultRow>().Single();
            row.Title.StartsWith('…').Test().BeTrue();
            await window.PendingSearchPreview; Settle(window);
            var preview = Get<TextEditor>(window, "SearchPreviewCode");
            preview.Text.StartsWith('…').Test().BeTrue(); preview.Text.EndsWith('…').Test().BeTrue();
            preview.SelectedText.Test().Be("render");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task AMatchDeepInAWrappedLinePreviewsItsRowAtTheReadingLine()
    {
        var window = Create(out _, reading: new ReadingStore(true));
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            Click(window, "SearchEverywhereButton");
            await TypeAsync(window, "/t needle");
            await window.PendingSearchPreview;
            for (var frame = 0; frame < 4; frame++) Settle(window);
            var preview = Get<ReadOnlyDiffEditor>(window, "SearchPreviewCode");
            preview.IsVisible.Test().BeTrue();
            preview.WordWrap.Test().BeTrue();
            preview.SelectedText.Test().Be("needle");
            var view = preview.TextArea.TextView;
            var scroller = preview.FindDescendantOfType<ScrollViewer>()!;
            var location = preview.Document.GetLocation(preview.SelectionStart);
            location.Line.Test().Be(LongTarget);
            // The rows above wrap far taller than the default height a freshly loaded file assumes for them.
            var y = view.GetVisualPosition(new TextViewPosition(location.Line, location.Column), VisualYPosition.LineTop).Y;
            (y - view.GetVisualTopByDocumentLine(LongTarget)).Test().BeGreaterThan(1.5 * view.DefaultLineHeight);
            Math.Abs(y - view.VerticalOffset - scroller.Viewport.Height * DiffScrollLink.ReadingLine).Test().BeLessThanOrEqualTo(view.DefaultLineHeight);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task AnInvalidRegularExpressionExplainsItselfInsteadOfFailing()
    {
        var window = Create(out _);
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            Click(window, "SearchEverywhereButton");
            Get<TabStrip>(window, "SearchCategories").SelectedIndex = 5;
            Get<ToggleButton>(window, "SearchRegex").IsChecked = true;
            await TypeAsync(window, "total(");
            Results(window).Count.Test().Be(0);
            Get<TextBlock>(window, "SearchNotice").IsVisible.Test().BeTrue();
            Get<TextBlock>(window, "SearchNotice").Text!.Contains("regular expression", StringComparison.Ordinal).Test().BeTrue();
            await TypeAsync(window, "t");
            Get<TextBlock>(window, "SearchNotice").Text!.Contains("at least two characters", StringComparison.Ordinal).Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ThePreviewComesBackAfterBeingHiddenInEveryTab()
    {
        var window = Create(out _);
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            Click(window, "SearchEverywhereButton");
            await TypeAsync(window, "");
            await window.PendingSearchPreview; Settle(window);
            var toggle = Get<ToggleButton>(window, "SearchPreviewToggle");
            foreach (var text in new[] { "", "report", "mwg", "/c accion" })
            {
                await TypeAsync(window, text);
                await window.PendingSearchPreview; Settle(window);
                for (var round = 0; round < 2; round++)
                {
                    toggle.IsChecked = false; Settle(window);
                    Get<Control>(window, "SearchPreview").IsVisible.Test().BeFalse();
                    toggle.IsChecked = true; Settle(window);
                    await window.PendingSearchPreview; Settle(window);
                    Get<Control>(window, "SearchPreview").IsVisible.Test().BeTrue();
                }
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ThePreviewCanBeHiddenAndThatChoiceIsRemembered()
    {
        var preferences = new SearchPreferences();
        var window = Create(out _, preferences: preferences);
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            Click(window, "SearchEverywhereButton");
            Get<Control>(window, "SearchPreview").IsVisible.Test().BeTrue();
            Get<ToggleButton>(window, "SearchPreviewToggle").IsChecked = false;
            Get<Control>(window, "SearchPreview").IsVisible.Test().BeFalse();
            preferences.Saved.Test().Be(false);
        }
        finally { window.Close(); }
        preferences.Visible = false;
        var reopened = Create(out _, preferences: preferences);
        try
        {
            reopened.Show(); await reopened.OpenRepositoryAsync(Root);
            Click(reopened, "SearchEverywhereButton");
            Get<Control>(reopened, "SearchPreview").IsVisible.Test().BeFalse();
        }
        finally { reopened.Close(); }
    }

    private static IReadOnlyList<SearchRow> Results(Window window) => (IReadOnlyList<SearchRow>)Get<ListBox>(window, "SearchResults").ItemsSource!;

    private static async Task TypeAsync(MainWindow window, string text)
    {
        Get<TextBox>(window, "SearchEverywhereInput").Text = text;
        await window.PendingSearch;
        Settle(window);
    }

    private static void Tap(Window window, Key key)
    {
        window.KeyPress(key, RawInputModifiers.Shift, PhysicalKey.ShiftLeft, null);
        window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.ShiftLeft, null);
    }

    private static void Press(Window window, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        Get<TextBox>(window, "SearchEverywhereInput").Focus();
        window.KeyPress(key, modifiers, PhysicalKey.None, null);
        window.KeyRelease(key, modifiers, PhysicalKey.None, null);
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        using (window.CaptureRenderedFrame()) { }
        Dispatcher.UIThread.RunJobs();
    }

    private static T Get<T>(Window window, string name) where T : Control => window.FindControl<T>(name)!;
    private static void Click(Window window, string name) => Get<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void SaveFrame(Window window, string name)
    {
        using var frame = window.CaptureRenderedFrame();
        if (Environment.GetEnvironmentVariable("TREESI_RENDER_OUTPUT") is not { Length: > 0 } directory) return;
        Directory.CreateDirectory(directory);
        frame!.Save(Path.Combine(directory, name), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    private sealed record Services(Graphs Graphs, History History, Revisions Revisions, Files Files, CommitSearch CommitSearch, Recent Recent, TextSearch Text);

    private static MainWindow Create(out Services services, string theme = "dark", ISearchPreferenceStore? preferences = null, IReadingPreferenceStore? reading = null)
    {
        services = new(new Graphs(), new History(), new Revisions(), new Files(), new CommitSearch(), new Recent(), new TextSearch());
        var window = new MainWindow(new Working(), null, new ThemeController(Avalonia.Application.Current!, new Preferences(theme)),
            revisions: services.Revisions, history: services.History, graphs: services.Graphs, repositoryFiles: services.Files,
            recentChanges: services.Recent, commitSearch: services.CommitSearch, searchPreferences: preferences ?? new SearchPreferences(), textSearch: services.Text,
            readingPreferences: reading);
        window.FindControl<CheckBox>("ReduceMotionToggle")!.IsChecked = true;
        return window;
    }

    private sealed class Preferences(string theme) : IThemePreferenceStore { public string? Load() => theme; public bool Save(string themeId) => true; }

    private sealed class SearchPreferences : ISearchPreferenceStore
    {
        public bool Visible { get; set; } = true;
        public bool? Saved { get; private set; }
        public bool LoadPreviewVisible() => Visible;
        public bool SavePreviewVisible(bool visible) { Saved = visible; return true; }
    }

    private static readonly FileChange[] Changed = [new("src/report.cs", null, ".", "M")];

    private static FileDiff Patch(string path, Comparison comparison)
    {
        DiffLine[] lines = [new(DiffLineKind.Context, 1, 1, "total = 0"), new(DiffLineKind.Removed, 2, null, "old total"), new(DiffLineKind.Added, null, 2, "new total")];
        var hunk = new DiffHunk("@@ -1,2 +1,2 @@", lines);
        return new(path, comparison, "@@ -1,2 +1,2 @@\n total = 0\n-old total\n+new total\n", false, [hunk]);
    }

    private sealed class Working : IInspectionService
    {
        public Task<RepositorySnapshot> InspectAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(new RepositorySnapshot(Root, null, Changed));
        public Task<FileDiff> DiffAsync(string repository, string path, Comparison comparison, CancellationToken cancellationToken = default, DiffOptions? options = null) =>
            Task.FromResult(Patch(path, comparison));
    }

    private sealed class Recent : IRecentChangesReader
    {
        public List<string> DiffPaths { get; } = [];
        public Task<RecentChangesCatalog> CatalogAsync(string repository, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RecentChangesCatalog(Root, [new(Root, "refs/heads/main", Root, Id(1000), DateTimeOffset.UtcNow, Path.Combine(Root, ".git"), Path.Combine(Root, ".git"))]));
        public Task<RepositorySnapshot> ChangesAsync(RecentChangeTarget target, RepositorySnapshot? previous, RepositoryActivity? activity, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RepositorySnapshot(Root, null, Changed));
        public Task<FileDiff> DiffAsync(RepositorySnapshot snapshot, string path, Comparison comparison, DiffOptions options, CancellationToken cancellationToken = default)
        {
            DiffPaths.Add(path);
            return Task.FromResult(Patch(path, comparison));
        }
    }

    private sealed class Graphs : IGraphService
    {
        public List<GraphQuery> Queries { get; } = [];
        private static readonly GraphReference[] References =
        [
            new("HEAD", Id(1000), "head"), new("refs/heads/main", Id(1000), "branch", true), new("refs/heads/feature/report", Id(1001), "branch"),
            new("refs/remotes/origin/main", Id(1000), "remote"), new("refs/tags/v1.0", Id(1002), "tag"),
        ];
        public Task<CommitGraphPage> ReadAsync(string repository, GraphQuery query, CancellationToken cancellationToken = default)
        {
            Queries.Add(query);
            // A graph started at a commit begins with that commit.
            var first = query.Reference is { } reference && RevisionEndpoints.IsCommitId(reference) ? int.Parse(reference[^4..], System.Globalization.NumberStyles.HexNumber) : 1000;
            var commits = Enumerable.Range(0, 20).Select(index => new GraphCommit(Id(first + index), [Id(first + index + 1)], $"feat: change {index}", "Treesi Example", "2026-01-10T12:00:00Z")).ToArray();
            return Task.FromResult(new CommitGraphPage(new(repository, [Id(first)], References, query.Reference), commits, 20, false, false));
        }
        public Task<GraphScope?> ReadReferencesAsync(GraphScope seed, CancellationToken cancellationToken = default) => Task.FromResult<GraphScope?>(null);
    }

    private sealed class History : IHistoryService
    {
        public Task<HistoryPage> PageAsync(string repository, HistoryQuery query, CancellationToken cancellationToken = default) =>
            Task.FromResult(new HistoryPage(repository, Id(1000), query.Path, query.Offset, query.Limit, [], null));
        public Task<CommitDetail> CommitAsync(string repository, string revision, CancellationToken cancellationToken = default)
        {
            var id = RevisionEndpoints.IsCommitId(revision) ? revision : Id(1000);
            return Task.FromResult(new CommitDetail(repository, id, [Id(999)], "Ana Torres <ana@example.invalid> 1768046400 +0000", "Ana Torres",
                id == Id(1003) ? "fix: accionistas totals\n\nKeeps the report in step with the ledger.\n" : "feat: change\n"));
        }
    }

    private sealed class Revisions : IRevisionService
    {
        public List<RevisionEndpoints> Compared { get; } = [];
        public Task<RevisionReferences> ReferencesAsync(string repository, CancellationToken cancellationToken = default) => Task.FromResult(new RevisionReferences([], false));
        public Task<RevisionEndpoints> ResolveAsync(string repository, RevisionSelection selection, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RevisionEndpoints(repository, selection.Base, Id(1000), selection.Target, Id(1001), Id(1000), selection.Mode));
        public Task<RevisionComparison> CompareAsync(RevisionEndpoints endpoints, CancellationToken cancellationToken = default)
        {
            Compared.Add(endpoints);
            return Task.FromResult(new RevisionComparison(endpoints, [new("src/report.cs", "M", 3, 1)]));
        }
        public Task<FileDiff> DiffAsync(RevisionEndpoints endpoints, string path, DiffOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new FileDiff(path, Comparison.Revisions, "", false, [], Revisions: endpoints));
    }

    private sealed class Files : IRepositoryFilesReader
    {
        public List<string> Read { get; } = [];
        private static readonly string[] Paths = ["src/Treesi.Desktop/MainWindow.Graph.cs", "src/report.cs", "docs/readme.md"];
        public Task<RepositoryTree> ResolveTreeAsync(string repository, string revision, CancellationToken token = default) =>
            Task.FromResult(new RepositoryTree(repository, revision, Id(1000)));
        public Task<IReadOnlyList<RepositoryEntry>> ListDirectoryAsync(RepositoryTree tree, string? path, CancellationToken token = default)
        {
            var prefix = path is null ? "" : path + "/";
            var entries = Paths.Where(item => item.StartsWith(prefix, StringComparison.Ordinal)).Select(item => item[prefix.Length..]).Select(rest => rest.Split('/')[0]).Distinct()
                .Select(name => Paths.Contains(prefix + name) ? new RepositoryEntry(prefix + name, name, RepositoryEntryKind.File) : new RepositoryEntry(prefix + name, name, RepositoryEntryKind.Directory)).ToArray();
            return Task.FromResult<IReadOnlyList<RepositoryEntry>>(entries);
        }
        public Task<RepositoryFileContent> ReadFileAsync(RepositoryTree tree, string path, CancellationToken token = default)
        {
            Read.Add(path);
            return Task.FromResult(path == "docs/readme.md" ? new RepositoryFileContent(Readme, 4)
                : new RepositoryFileContent("namespace Treesi.Desktop;\n\npublic sealed partial class MainWindow\n{\n}\n", 5));
        }
        public Task<IReadOnlyList<BlameLine>> BlameAsync(RepositoryTree tree, string path, int first, int count, CancellationToken token = default) => Task.FromResult<IReadOnlyList<BlameLine>>([]);
    }

    private const string Readme = "# Readme\n\nthe total is here\nend\n";

    /// <summary>A file whose rows 150 to 199 wrap to many visual rows, with a match at the end of row 200, itself wrapped.</summary>
    private const int LongTarget = 200;
    private static readonly string LongWords = string.Join(" ", Enumerable.Repeat("words that keep going", 30));
    private static readonly string LongTargetText = "const target = \"" + LongWords + " needle\";";
    private static readonly string LongFile = string.Join('\n', Enumerable.Range(1, 260).Select(row =>
        row == LongTarget ? LongTargetText : row is >= 150 and < LongTarget ? $"const value{row} = \"{LongWords}\";" : $"const value{row} = {row};"));

    private sealed class TextSearch : ITextSearchService
    {
        public List<TextSearchQuery> Queries { get; } = [];
        public Task<TextSearchResult> SearchAsync(string repository, TextSearchQuery query, CancellationToken cancellationToken = default)
        {
            Queries.Add(query);
            if (query.Regex && query.Text.Contains('(', StringComparison.Ordinal))
                throw new InspectionException("invalid_pattern", "Git could not use this regular expression. Check its brackets and escapes.");
            var commit = query.Source == TextSearchSource.Committed ? Id(1000) : null;
            if (query.Text == "needle")
                return Task.FromResult(new TextSearchResult(repository, query.Text, query.Source, commit,
                    [new("docs/long.md", LongTarget, LongTargetText.IndexOf("needle", StringComparison.Ordinal) + 1, LongTargetText)], false));
            if (query.Text == "render")
                return Task.FromResult(new TextSearchResult(repository, query.Text, query.Source, commit,
                    [new("dist/app.js", 1, 1_000_042, new string('a', 41) + "render(view)" + new string('b', 40), LineOffset: 1_000_000, ClippedEnd: true)], false));
            return Task.FromResult(new TextSearchResult(repository, query.Text, query.Source, commit,
                [new("src/report.cs", 2, 5, "new total"), new("docs/readme.md", 3, 5, "the total is here")], false));
        }
        public Task<RepositoryFileContent> ReadWorkingFileAsync(string repository, string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(path == "docs/readme.md" ? new RepositoryFileContent(Readme, 4)
                : path == "docs/long.md" ? new RepositoryFileContent(LongFile, 260) : new RepositoryFileContent("total = 0\nnew total\n", 2));
    }

    private sealed class CommitSearch : ICommitSearchService
    {
        public List<CommitSearchQuery> Queries { get; } = [];
        public Task<CommitSearchResult> SearchAsync(string repository, CommitSearchQuery query, CancellationToken cancellationToken = default)
        {
            Queries.Add(query);
            CommitSummary[] items = query.Text.Contains("accion", StringComparison.OrdinalIgnoreCase)
                ? [new(Id(1003), "fix: accionistas totals", "Ana Torres", "2026-11-20T10:00:00+00:00")] : [];
            return Task.FromResult(new CommitSearchResult(repository, query.Text, query.Scope, items, false));
        }
    }
}
