using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Desktop.Appearance;
using Treesi.Domain;

namespace Treesi.Desktop.Tests;

[TestFixture]
public sealed class RecentChangesWorkspaceTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "recent-workspace");

    [TestCase("A", "D", "+ S / − U")]
    [TestCase(".", "T", "T U")]
    [TestCase("A", "A", "! Conflict")]
    [TestCase("?", "?", "+ New")]
    public void FileRowsExposeBothGitStates(string staged, string working, string expected)
    {
        var row = new ChangedFileItem(new("src/project.ts", null, staged, working), IsRecent: true);
        row.Status.Test().Be(expected);
        row.FileIcon.Length.Test().Be(1);
        (row.FileIcon != new ChangedFileItem(new("src/project.rs", null, staged, working)).FileIcon).Test().BeTrue();
        if (staged == "A" && working == "D")
        {
            row.FirstBadge!.IsAdded.Test().BeTrue();
            row.FirstBadge.Scope.Test().Be("S");
            row.SecondBadge!.IsRemoved.Test().BeTrue();
            row.SecondBadge.Scope.Test().Be("U");
        }
    }
    private static T Get<T>(Window window, string name) where T : Control => window.FindControl<T>(name)!;
    private static void Click(Window window, string name) => Get<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Frame(Window window, string? name = null)
    {
        Dispatcher.UIThread.RunJobs(); using var frame = window.CaptureRenderedFrame();
        if (name is not null && Environment.GetEnvironmentVariable("TREESI_RENDER_OUTPUT") is { Length: > 0 } output)
        { Directory.CreateDirectory(output); frame!.Save(Path.Combine(output, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions()); }
    }
    private static async Task OpenFiles(MainWindow window)
    {
        Click(window, "RecentChangesButton"); await window.PendingInspection; Frame(window);
    }
    private static async Task WaitFor(MainWindow window, Func<bool> condition)
    {
        for (var i = 0; i < 150 && !condition(); i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
        condition().Test().BeTrue(); await window.PendingRecentChanges; Frame(window);
    }
    private static MainWindow Create(Reader reader, Signals source, Working inspector, string theme = "dark") => new(inspector, null,
        new ThemeController(Avalonia.Application.Current!, new Themes(theme)), recentChanges: reader, activitySource: source)
    { Width = 1180, Height = 740 };

    [AvaloniaTest]
    public async Task RecentChangesWritesOnlyAfterAnExplicitActionForTheSelectedWorkingTree()
    {
        var reader = new Reader();
        var writer = new WriteRecorder(reader);
        var window = new MainWindow(new Working(), null, new ThemeController(Avalonia.Application.Current!, new Themes("dark")),
            recentChanges: reader, writer: new RepositoryWriteService(writer))
        { Width = 900, Height = 560 };
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            Get<Control>(window, "RecentWriteActions").IsVisible.Test().BeFalse();
            await OpenFiles(window);
            var stage = Get<Button>(window, "StageFileButton");
            var unstage = Get<Button>(window, "UnstageFileButton");
            stage.IsEffectivelyVisible.Test().BeTrue();
            stage.IsEnabled.Test().BeTrue();
            unstage.IsEnabled.Test().BeFalse();
            var catalogs = reader.CatalogReads;
            Click(window, "StageFileButton"); await window.PendingWrite;
            unstage.IsEnabled.Test().BeTrue();
            Click(window, "UnstageFileButton"); await window.PendingWrite;
            stage.IsEnabled.Test().BeTrue();
            Click(window, "StageFileButton"); await window.PendingWrite;
            reader.CatalogReads.Test().Be(catalogs);
            Click(window, "OpenCommitButton"); await window.PendingWrite; Frame(window);
            Get<Control>(window, "CommitWritePanel").IsEffectivelyVisible.Test().BeTrue();
            writer.CreatedCommit.Test().BeNull();
            Get<TextBox>(window, "CommitWriteMessage").Text = "test: confirm the staged change";
            Get<Button>(window, "CreateCommitButton").IsEnabled.Test().BeTrue();
            Click(window, "CreateCommitButton"); await window.PendingWrite;
            writer.CreatedCommit.Test().Be("test: confirm the staged change");
            Get<Control>(window, "CommitWritePanel").IsVisible.Test().BeFalse();
            Click(window, "OpenBranchActionsButton"); Frame(window);
            Get<TextBox>(window, "CreateBranchName").Text = "review";
            Click(window, "CreateLocalBranchButton"); await window.PendingWrite;
            Click(window, "OpenBranchActionsButton"); Frame(window);
            Get<SearchablePicker>(window, "SwitchBranchName").Text = "inactive";
            Click(window, "SwitchLocalBranchButton"); await window.PendingWrite;
            writer.Calls.Contains("Switch inactive").Test().BeFalse();
            Confirmation(window, "BranchConfirmation").IsPending.Test().BeTrue();
            Confirm(window, "BranchConfirmation"); await window.PendingWrite;
            writer.Calls.SequenceEqual(["Stage src/sample.txt", "Unstage src/sample.txt", "Stage src/sample.txt", "commit", "Create review", "Switch inactive"]).Test().BeTrue();
        }
        finally { window.Close(); }
    }

    private static WorkingTreeConfirmation Confirmation(Window window, string name) => Get<WorkingTreeConfirmation>(window, name);
    private static void Confirm(Window window, string name) =>
        Confirmation(window, name).FindControl<Button>("ConfirmButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void CancelConfirmation(Window window, string name) =>
        Confirmation(window, name).FindControl<Button>("CancelButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static string? ActivityText(Window window, string name) => Confirmation(window, name).FindControl<TextBlock>("ActivityText")!.Text;

    private static readonly DateTimeOffset SafetyStart = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static async Task<(MainWindow window, Reader reader, WriteRecorder writer, Signals source, Func<DateTimeOffset, DateTimeOffset> advance)> OpenSafetyWindow(string theme = "dark")
    {
        var reader = new Reader(); var writer = new WriteRecorder(reader); var source = new Signals();
        var now = SafetyStart;
        var window = new MainWindow(new Working(), null, new ThemeController(Avalonia.Application.Current!, new Themes(theme)),
            recentChanges: reader, activitySource: source, writer: new RepositoryWriteService(writer))
        { Width = 900, Height = 560 };
        window.Clock = () => now;
        window.Show(); await window.OpenRepositoryAsync(Root);
        await OpenFiles(window);
        return (window, reader, writer, source, next => now = next);
    }

    private static void RequestSwitch(MainWindow window, string branch = "inactive")
    {
        Click(window, "OpenBranchActionsButton"); Frame(window);
        Get<SearchablePicker>(window, "SwitchBranchName").Text = branch;
        Click(window, "SwitchLocalBranchButton"); Frame(window);
    }

    [AvaloniaTest]
    public async Task FolderChangingActionsCanBeCancelled()
    {
        var (window, _, writer, _, _) = await OpenSafetyWindow();
        try
        {
            RequestSwitch(window);
            Confirmation(window, "BranchConfirmation").IsPending.Test().BeTrue();
            Confirmation(window, "BranchConfirmation").FindControl<TextBlock>("EffectText")!.Text.Test().Be("Files in this folder will change to inactive.");
            CancelConfirmation(window, "BranchConfirmation"); Frame(window);
            Confirmation(window, "BranchConfirmation").IsPending.Test().BeFalse();
            writer.Calls.Any(call => call.StartsWith("Switch", StringComparison.Ordinal)).Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest, TestCase("light"), TestCase("dark")]
    public async Task ConfirmationShowsOutsideActivityButNotTreesiWrites(string theme)
    {
        var (window, reader, writer, source, advance) = await OpenSafetyWindow(theme);
        try
        {
            var reads = reader.Reads; source.Send(new(Root, ["src/agent.cs"]));
            await WaitFor(window, () => reader.Reads > reads);
            RequestSwitch(window);
            var activity = ActivityText(window, "BranchConfirmation")!;
            activity.StartsWith("1 file changed outside Treesi", StringComparison.Ordinal).Test().BeTrue();
            activity.Contains("src/agent.cs", StringComparison.Ordinal).Test().BeTrue();
            Frame(window, "switch-confirmation-" + theme);
            CancelConfirmation(window, "BranchConfirmation");

            writer.DuringIndexWrite = () => source.Send(new(Root, ["src/sample.txt"]));
            Click(window, "StageFileButton"); await window.PendingWrite;
            await Task.Delay(400); Dispatcher.UIThread.RunJobs(); await window.PendingRecentChanges;
            advance(SafetyStart.AddSeconds(1));
            RequestSwitch(window);
            ActivityText(window, "BranchConfirmation")!.Contains("src/sample.txt", StringComparison.Ordinal).Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ConfirmationActivityUpdatesLive()
    {
        var (window, reader, _, source, advance) = await OpenSafetyWindow();
        try
        {
            advance(SafetyStart.AddSeconds(30));
            RequestSwitch(window);
            ActivityText(window, "BranchConfirmation")!.Test().Be("No changes outside Treesi in the last 30 s. Another tool may still be working here.");
            var reads = reader.Reads; source.Send(new(Root, ["src/agent.cs"]));
            await WaitFor(window, () => reader.Reads > reads);
            ActivityText(window, "BranchConfirmation")!.StartsWith("1 file changed outside Treesi", StringComparison.Ordinal).Test().BeTrue();
            Confirmation(window, "BranchConfirmation").IsPending.Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ConfirmationClosesWhenTheTargetChanges()
    {
        var (window, _, writer, _, _) = await OpenSafetyWindow();
        try
        {
            RequestSwitch(window);
            Confirmation(window, "BranchConfirmation").IsPending.Test().BeTrue();
            Click(window, "RecentLocationButton"); Frame(window);
            var filter = Get<TextBox>(window, "RecentLocationFilter");
            filter.Text = "inactive"; Frame(window);
            filter.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            await window.PendingInspection; Frame(window);
            Confirmation(window, "BranchConfirmation").IsPending.Test().BeFalse();
            Confirm(window, "BranchConfirmation"); await window.PendingWrite;
            writer.Calls.Any(call => call.StartsWith("Switch", StringComparison.Ordinal)).Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ConfirmationClosesWhenTheChosenBranchChanges()
    {
        var (window, _, writer, _, _) = await OpenSafetyWindow();
        try
        {
            RequestSwitch(window);
            Get<SearchablePicker>(window, "SwitchBranchName").Text = "review"; Frame(window);
            Confirmation(window, "BranchConfirmation").IsPending.Test().BeFalse();
            Confirm(window, "BranchConfirmation"); await window.PendingWrite;
            writer.Calls.Any(call => call.StartsWith("Switch", StringComparison.Ordinal)).Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task OutsideActivitySurvivesARefresh()
    {
        var (window, reader, _, source, advance) = await OpenSafetyWindow();
        try
        {
            var reads = reader.Reads; source.Send(new(Root, ["src/agent.cs"]));
            await WaitFor(window, () => reader.Reads > reads);
            advance(SafetyStart.AddSeconds(5));
            Click(window, "RecentRefreshButton"); await window.PendingInspection; Frame(window);
            advance(SafetyStart.AddSeconds(6));
            RequestSwitch(window);
            ActivityText(window, "BranchConfirmation")!.Contains("src/agent.cs", StringComparison.Ordinal).Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ConfirmRunsTheWriteOnce()
    {
        var (window, _, writer, _, _) = await OpenSafetyWindow();
        try
        {
            RequestSwitch(window);
            Confirm(window, "BranchConfirmation");
            Confirm(window, "BranchConfirmation");
            await window.PendingWrite;
            writer.Calls.Count(call => call == "Switch inactive").Test().Be(1);
        }
        finally { window.Close(); }
    }

    private sealed class WriteRecorder(Reader reader) : IRepositoryWriter
    {
        public List<string> Calls { get; } = [];
        public Action? DuringIndexWrite { get; set; }
        public string? CreatedCommit { get; private set; }
        public IndexActions DescribeIndexActions(FileChange file) => new(file.WorkingTreeStatus == "M", file.IndexStatus == "M");
        private static void Check(RepositoryWriteTarget target)
        {
            target.Root.Test().Be(Root);
            target.Branch.Test().Be("refs/heads/main");
        }
        public Task ChangeIndexAsync(RepositoryWriteTarget target, string path, IndexChange change, CancellationToken token)
        {
            Check(target);
            Calls.Add($"{change} {path}");
            DuringIndexWrite?.Invoke();
            reader.Files = change == IndexChange.Stage ? [new(path, null, "M", ".")] : [new(path, null, ".", "M")];
            return Task.CompletedTask;
        }
        public Task<CommitDraft> ReadCommitDraftAsync(RepositoryWriteTarget target, CancellationToken token)
        {
            Check(target);
            return Task.FromResult(new CommitDraft(1, "index snapshot"));
        }
        public Task CommitAsync(RepositoryWriteTarget target, CommitDraft draft, string message, CommitAuthor? author, CancellationToken token)
        {
            Check(target);
            draft.IndexFingerprint.Test().Be("index snapshot");
            Calls.Add("commit");
            CreatedCommit = message;
            reader.Files = [];
            return Task.CompletedTask;
        }
        public Task ChangeBranchAsync(RepositoryWriteTarget target, string name, BranchChange change, CancellationToken token)
        {
            Check(target);
            Calls.Add($"{change} {name}");
            return Task.CompletedTask;
        }
    }

    [AvaloniaTest, TestCase("light"), TestCase("dark")]
    public async Task BranchesFilesAndRepeatedModificationsKeepTreeIdentityWithoutReopening(string theme)
    {
        var reader = new Reader(); var source = new Signals(); var inspector = new Working(); var window = Create(reader, source, inspector, theme);
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root); Get<CheckBox>(window, "ReduceMotionToggle").IsChecked = true;
            await OpenFiles(window);
            var popup = Get<Popup>(window, "RecentLocationPopup");
            popup.IsOpen.Test().BeFalse();
            Click(window, "RecentLocationButton");
            Frame(window, "recent-locations-" + theme);
            popup.IsOpen.Test().BeTrue();
            Get<ListBox>(window, "RecentBranches").Items.Count.Test().Be(2);
            Get<Control>(window, "ComparisonEndpoints").IsVisible.Test().BeFalse();
            Get<TextBlock>(window, "RecentLocationName").Text.Test().Be("main");
            var filter = Get<TextBox>(window, "RecentLocationFilter");
            filter.Text = "main"; Frame(window);
            Get<ListBox>(window, "RecentBranches").Items.Count.Test().Be(1);
            filter.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            await window.PendingInspection; Frame(window, "recent-files-" + theme);
            popup.IsOpen.Test().BeFalse();
            Get<TabStrip>(window, "RecentNavigationTabs").SelectedIndex.Test().Be(0);
            var tree = Get<FileTreeView>(window, "ChangedFiles");
            ((ChangedFileItem)tree.Items.Single()!).IsDirectory.Test().BeFalse();
            var layout = Get<TabStrip>(window, "RecentNavigationTabs");
            layout.SelectedIndex = 1; Frame(window);
            var leaf = tree.FileItems.Single(); var folder = tree.Items.Single();
            var editor = Get<TextEditor>(window, "DiffEditor"); editor.Text.Contains("new-0", StringComparison.Ordinal).Test().BeTrue();
            reader.Version = 1; var reads = reader.Reads; source.Send(new(Root, ["src/sample.txt"]));
            await WaitFor(window, () => reader.Reads > reads);
            editor.Text.Contains("new-1", StringComparison.Ordinal).Test().BeTrue();
            ReferenceEquals(leaf, tree.FileItems.Single()).Test().BeTrue(); ReferenceEquals(folder, tree.Items.Single()).Test().BeTrue();
            tree.SelectedItem = folder; reader.Version = 2; reads = reader.Reads; source.Send(new(Root, ["src/sample.txt"]));
            await WaitFor(window, () => reader.Reads > reads);
            ReferenceEquals(folder, tree.SelectedItem).Test().BeTrue(); ReferenceEquals(leaf, tree.SelectedFile).Test().BeTrue();
            layout.SelectedIndex = 0; Frame(window, "recent-alphabetical-" + theme);
            ((ChangedFileItem)tree.Items.Single()!).IsDirectory.Test().BeFalse();
            tree.SelectedFile!.ShowDirectory.Test().BeTrue();
            editor.Text.Contains("new-2", StringComparison.Ordinal).Test().BeTrue();
            layout.SelectedIndex = 1;
            ReferenceEquals(folder, tree.Items.Single()).Test().BeTrue();
            inspector.Opens.Test().Be(1); inspector.Diffs.Test().Be(1);
            Get<Control>(window, "ComparisonEndpoints").IsVisible.Test().BeFalse();
            window.Width = 900; window.Height = 560; Frame(window, "recent-compact-" + theme);
            var status = tree.GetVisualDescendants().OfType<Border>().First(border => border.Classes.Contains("review-status") && border.IsEffectivelyVisible);
            var statusRight = status.TranslatePoint(new Point(status.Bounds.Width, 0), tree)!.Value.X;
            (statusRight <= tree.Bounds.Width).Test().BeTrue();
            Get<Control>(window, "DiffSurface").Bounds.Height.Test().BeGreaterThanOrEqualTo(370d);
            (Get<Control>(window, "DiffSurface").Bounds.Height / Get<Control>(window, "WorkspaceColumns").Bounds.Height >= .8).Test().BeTrue();
        }
        finally { window.Close(); }
        source.Active.Test().Be(0);
    }

    [AvaloniaTest]
    public async Task TextSelectionRetainsDiffAndMonitoringContinuesAfterApplyingUpdates()
    {
        var reader = new Reader(); var source = new Signals(); var window = Create(reader, source, new Working());
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root); await OpenFiles(window);
            var editor = Get<TextEditor>(window, "DiffEditor"); editor.Select(editor.Text.IndexOf("new-0", StringComparison.Ordinal), 5);
            reader.Version = 2; var reads = reader.Reads; source.Send(new(Root, ["src/sample.txt"])); await WaitFor(window, () => reader.Reads > reads);
            editor.SelectedText.Test().Be("new-0"); editor.Text.Contains("new-2", StringComparison.Ordinal).Test().BeFalse();
            Get<Control>(window, "ApplyRecentUpdatesButton").IsVisible.Test().BeTrue(); editor.Select(0, 0);
            Click(window, "ApplyRecentUpdatesButton"); await window.PendingRecentChanges;
            editor.Text.Contains("new-2", StringComparison.Ordinal).Test().BeTrue();
            reader.Version = 3; reads = reader.Reads;
            source.Send(new(Root, ["src/sample.txt"])); await WaitFor(window, () => reader.Reads > reads);
            editor.Text.Contains("new-3", StringComparison.Ordinal).Test().BeTrue();
            Get<Control>(window, "ApplyRecentUpdatesButton").IsVisible.Test().BeFalse();
            reader.Removed = true; reads = reader.Reads; source.Send(new(Root, ["src/sample.txt"])); await WaitFor(window, () => reader.Reads > reads);
            Get<FileTreeView>(window, "ChangedFiles").SelectedFile.Test().BeNull();
            Get<TextBlock>(window, "EmptyTitle").Text.Test().Be("This file has no pending changes.");
        }
        finally { window.Close(); }
    }

    private sealed class Themes(string value) : IThemePreferenceStore { public string? Load() => value; public bool Save(string id) => true; }
    [AvaloniaTest]
    public async Task OldPartialStatusCannotUndoANewerExplicitRefresh()
    {
        var reader = new Reader(); var source = new Signals(); var window = Create(reader, source, new Working());
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root); await OpenFiles(window);
            var delayed = new TaskCompletionSource<RepositorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously); reader.Delay = delayed;
            var reads = reader.Reads; source.Send(new(Root, ["src/sample.txt"]));
            for (var i = 0; i < 100 && reader.Reads == reads; i++) await Task.Delay(20);
            (reader.Reads > reads).Test().BeTrue(); reader.Removed = true;
            Click(window, "RefreshButton"); await window.PendingInspection;
            Get<FileTreeView>(window, "ChangedFiles").FileItems.Count.Test().Be(0);
            delayed.TrySetResult(new(Root, null, [new("src/sample.txt", null, ".", "M")])); await window.PendingRecentChanges;
            Get<FileTreeView>(window, "ChangedFiles").FileItems.Count.Test().Be(0);
        }
        finally { window.Close(); }
    }
    [AvaloniaTest]
    public async Task LateBackgroundReadCannotReplaceTheSelectedWorktree()
    {
        var reader = new Reader { IncludeLinked = true }; var source = new Signals(); var inspector = new Working(); var window = Create(reader, source, inspector);
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root); await OpenFiles(window);
            var delayed = new TaskCompletionSource<RepositorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously); reader.Delay = delayed;
            var reads = reader.Reads; source.Send(new(Root, ["src/sample.txt"]));
            for (var i = 0; i < 100 && reader.Reads == reads; i++) await Task.Delay(20);
            (reader.Reads > reads).Test().BeTrue();
            Click(window, "RecentLocationButton"); Frame(window);
            Get<ListBox>(window, "RecentBranches").SelectedItem = Get<ListBox>(window, "RecentBranches").Items.Cast<RecentChangeItem>().Single(row => row.Name == "linked");
            Get<ListBox>(window, "RecentBranches").RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            await window.PendingInspection;
            Get<TextEditor>(window, "DiffEditor").Text.Contains("new-10", StringComparison.Ordinal).Test().BeTrue();
            delayed.TrySetResult(new(Root, null, [new("src/sample.txt", null, ".", "M")])); await window.PendingRecentChanges;
            Get<TextEditor>(window, "DiffEditor").Text.Contains("new-10", StringComparison.Ordinal).Test().BeTrue();
            Get<TextBlock>(window, "RecentLocationName").Text.Test().Be("linked");
            Get<TabStrip>(window, "RepositoryTabs").Items.Count.Test().Be(1); inspector.Opens.Test().Be(1);
        }
        finally { window.Close(); }
        source.Active.Test().Be(0);
    }
    [AvaloniaTest]
    public async Task ReopeningRecentChangesWhileItIsStillLoadingEndsTheEarlierLoadQuietly()
    {
        var reader = new Reader();
        var window = Create(reader, new Signals(), new Working());
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            var slow = reader.Delay = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Click(window, "RecentChangesButton");
            var earlier = window.PendingInspection;
            // Opening it again replaces the earlier load, whose cancellation is released while that load still waits.
            Click(window, "RecentChangesButton");
            await window.PendingInspection;
            slow.SetResult(new(Root, null, Reader.TwoFiles));
            await earlier;
            Frame(window);
            Get<ListBox>(window, "RecentBranches").IsEnabled.Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest, TestCase(0), TestCase(1)]
    public async Task RecentChangesOpensAlphabeticallyAndEachClickLoadsThatFilesDiff(int orderIndex)
    {
        var reader = new Reader { IncludeSecondFile = true };
        var window = Create(reader, new Signals(), new Working());
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            var initial = reader.Delay = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Click(window, "RecentChangesButton");
            Get<TextBlock>(window, "RecentLocationName").Text.Test().Be("main");
            var files = Get<FileTreeView>(window, "ChangedFiles");
            files.Items.Count.Test().Be(0);
            initial.SetResult(new(Root, null, Reader.TwoFiles));
            await window.PendingInspection;
            Frame(window);
            var order = Get<TabStrip>(window, "RecentNavigationTabs");
            order.SelectedIndex.Test().Be(0);
            files.Items.Cast<ChangedFileItem>().All(row => !row.IsDirectory).Test().BeTrue();

            order.SelectedIndex = orderIndex;
            if (orderIndex == 1)
                foreach (var folder in files.Items.Cast<ChangedFileItem>()) folder.IsExpanded = true;
            Frame(window);
            foreach (var file in files.FileItems.Where(file => file != files.SelectedFile).Concat([files.SelectedFile!]).ToArray())
            {
                var diffReads = reader.DiffPaths.Count;
                ClickFile(window, files, file);
                await window.PendingInspection;
                reader.DiffPaths.Count.Test().Be(diffReads + 1);
                reader.DiffPaths.Last().Test().Be(file.Path);
                Get<TextBlock>(window, "FileTitle").Text.Test().Be(file.Name);
                Get<TextEditor>(window, "DiffEditor").Text.Contains("+new-0", StringComparison.Ordinal).Test().BeTrue();
                Get<TabStrip>(window, "RecentDiffModes").SelectedIndex.Test().Be(file.Change.IndexStatus == "M" ? 1 : 0);
            }

            order.SelectedIndex = 1;
            Click(window, "RecentChangesButton");
            await window.PendingInspection;
            order.SelectedIndex.Test().Be(0);
            files.Items.Cast<ChangedFileItem>().All(row => !row.IsDirectory).Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task TreeExtentChangesOnExpansionAndStaysStableWhileScrolling()
    {
        var changes = Enumerable.Range(0, 48)
            .SelectMany(folder => Enumerable.Range(0, folder == 23 ? 100 : 2)
                .Select(file => new FileChange($"folder-{folder:D2}/file-{file:D3}.txt", null, ".", "M")))
            .ToArray();
        var reader = new Reader { Files = changes };
        var source = new Signals();
        var window = Create(reader, source, new Working());
        try
        {
            window.Height = 560;
            window.Show(); await window.OpenRepositoryAsync(Root); await OpenFiles(window);
            Get<TabStrip>(window, "RecentNavigationTabs").SelectedIndex = 1;
            Frame(window);
            var tree = Get<FileTreeView>(window, "ChangedFiles");
            var scroll = tree.FindDescendantOfType<ScrollViewer>()!;
            var folder = tree.Items.Cast<ChangedFileItem>().Single(row => row.Name == "folder-23");
            var collapsedExtent = scroll.Extent.Height;
            folder.IsExpanded = true;
            Frame(window);
            var expandedExtent = scroll.Extent.Height;
            (expandedExtent > collapsedExtent).Test().BeTrue();
            var bar = scroll.GetVisualDescendants().OfType<ScrollBar>().Single(bar => bar.Orientation == Avalonia.Layout.Orientation.Vertical);
            var maximum = bar.Maximum;
            var viewport = bar.ViewportSize;
            foreach (var fraction in new[] { .1, .25, .5, .75, 1, .4, 0 })
            {
                scroll.Offset = scroll.Offset.WithY(maximum * fraction);
                Frame(window);
                TestContext.WriteLine($"At {fraction}: extent {scroll.Extent.Height}, bar maximum {bar.Maximum}");
                Math.Abs(scroll.Extent.Height - expandedExtent).Test().BeLessThanOrEqualTo(1d);
                Math.Abs(bar.Maximum - maximum).Test().BeLessThanOrEqualTo(1d);
                Math.Abs(bar.ViewportSize - viewport).Test().BeLessThanOrEqualTo(1d);
            }
            folder.IsExpanded = false;
            Frame(window);
            Math.Abs(scroll.Extent.Height - collapsedExtent).Test().BeLessThanOrEqualTo(1d);

            var selected = tree.SelectedFile!;
            var parent = tree.Items.Cast<ChangedFileItem>().Single(row => selected.Path.StartsWith(row.Path + "/", StringComparison.Ordinal));
            parent.IsExpanded = false;
            Frame(window);
            var liveExtent = scroll.Extent.Height;
            var reads = reader.Reads;
            source.Send(new(Root, [selected.Path]));
            await WaitFor(window, () => reader.Reads > reads);
            parent.IsExpanded.Test().BeFalse();
            Math.Abs(scroll.Extent.Height - liveExtent).Test().BeLessThanOrEqualTo(1d);
        }
        finally { window.Close(); }
    }

    private static void ClickFile(Window window, FileTreeView files, ChangedFileItem file)
    {
        var row = files.TreeContainerFromItem(file)!;
        var header = row.GetVisualDescendants().OfType<Grid>().First(grid => grid.Name == "PART_Header");
        var point = header.TranslatePoint(new Point(header.Bounds.Width / 2, header.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
    }

    [AvaloniaTest]
    public async Task AnOlderDiffCompletionCannotReplaceTheLatestPointerSelection()
    {
        var reader = new Reader { IncludeSecondFile = true };
        var window = Create(reader, new Signals(), new Working());
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root); await OpenFiles(window);
            var files = Get<FileTreeView>(window, "ChangedFiles");
            var first = files.FileItems.Single(file => file != files.SelectedFile);
            var latest = files.SelectedFile!;
            var delayed = reader.DelayDiff = new(TaskCreationOptions.RunContinuationsAsynchronously);
            ClickFile(window, files, first);
            var olderRead = window.PendingInspection;
            Get<Control>(window, "EmptyTitle").IsEffectivelyVisible.Test().BeTrue();
            Get<TextBlock>(window, "FileTitle").Text.Test().Be(first.Name);

            ClickFile(window, files, latest);
            await window.PendingInspection;
            delayed.SetResult(Patch(first.Path, Comparison.Staged, 99));
            await olderRead;
            Get<TextBlock>(window, "FileTitle").Text.Test().Be(latest.Name);
            var text = Get<TextEditor>(window, "DiffEditor").Text;
            text.Contains("+new-0", StringComparison.Ordinal).Test().BeTrue();
            text.Contains("diff --git", StringComparison.Ordinal).Test().BeFalse();
            text.Contains("new-99", StringComparison.Ordinal).Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest, TestCase("light"), TestCase("dark")]
    public async Task FileOrderGlyphInkIsCenteredWithItsLabel(string theme)
    {
        var window = Create(new Reader(), new Signals(), new Working(), theme);
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root); await OpenFiles(window);
            foreach (var name in new[] { "AlphabeticalOrderGlyph", "TreeOrderGlyph" })
            {
                var icon = Get<Image>(window, name);
                var label = ((Grid)icon.Parent!).Children.OfType<TextBlock>().Single();
                var divider = icon.FindAncestorOfType<TabStripItem>()!;
                var pen = (Pen)((GeometryDrawing)((DrawingImage)icon.Source!).Drawing!).Pen!;
                pen.Brush = Brushes.Magenta;
                var iconInk = VisualAlignmentTests.InkBounds(window, icon);
                pen.Brush = Brushes.Transparent;
                label.Foreground = Brushes.Magenta;
                var labelInk = VisualAlignmentTests.InkBounds(window, label);
                var center = divider.TranslatePoint(new Point(divider.Bounds.Width / 2, divider.Bounds.Height / 2), window)!.Value.Y;
                TestContext.WriteLine($"{name}: ink offset {iconInk.Center.Y - center:0.00}, label offset {labelInk.Center.Y - center:0.00}");
                Math.Abs(iconInk.Center.Y - center).Test().BeLessThanOrEqualTo(0.75d);
                // Outside Windows the system fonts differ (no bundled UI font), so the label ink sits up to 1.5 px off the icon.
                Math.Abs(iconInk.Center.Y - labelInk.Center.Y).Test().BeLessThanOrEqualTo(OperatingSystem.IsWindows() ? 1d : 2d);
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task SlowLinkedWorktreeDoesNotDelayOpeningOrLiveUpdates()
    {
        var linked = new TaskCompletionSource<RepositorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new Reader { IncludeLinked = true, LinkedBaseline = linked };
        var source = new Signals();
        var window = Create(reader, source, new Working());
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            await OpenFiles(window).WaitAsync(TimeSpan.FromSeconds(3));
            linked.Task.IsCompleted.Test().BeFalse();
            Get<TextEditor>(window, "DiffEditor").Text.Contains("new-0", StringComparison.Ordinal).Test().BeTrue();
            reader.Version++;
            var editor = Get<TextEditor>(window, "DiffEditor");
            source.Send(new(Root, ["src/sample.txt"]));
            await WaitFor(window, () => editor.Text.Contains("new-1", StringComparison.Ordinal));
        }
        finally
        {
            window.Close();
            linked.TrySetResult(new(Root + "-linked", null, []));
        }
    }

    [AvaloniaTest]
    public async Task LiveChangesInAnotherFileUpdateTheListWithoutReadingTheSelectedDiff()
    {
        var selected = new FileChange("src/sample.txt", null, ".", "M");
        var reader = new Reader { Files = [selected] };
        var source = new Signals();
        var window = Create(reader, source, new Working());
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root); await OpenFiles(window);
            var reads = reader.Reads;
            var diffs = reader.DiffPaths.Count;
            reader.Files = [selected, new("docs/another.txt", null, "?", "?")];
            source.Send(new(Root, ["docs/another.txt"]));
            await WaitFor(window, () => reader.Reads > reads);
            var files = Get<FileTreeView>(window, "ChangedFiles");
            files.FileItems.Count.Test().Be(2);
            files.SelectedFile!.Path.Test().Be(selected.Path);
            reader.DiffPaths.Count.Test().Be(diffs);

            reads = reader.Reads;
            reader.Version++;
            source.Send(new(Root, ["src"]));
            await WaitFor(window, () => reader.Reads > reads);
            reader.DiffPaths.Count.Test().Be(diffs + 1);
            Get<TextEditor>(window, "DiffEditor").Text.Contains("+new-1", StringComparison.Ordinal).Test().BeTrue();
        }
        finally { window.Close(); }
    }

    private sealed class Working : IInspectionService
    {
        public int Opens, Diffs;
        public Task<RepositorySnapshot> InspectAsync(string path, CancellationToken cancellationToken = default) { Opens++; return Task.FromResult(new RepositorySnapshot(path, null, [new("src/sample.txt", null, ".", "M")])); }
        public Task<FileDiff> DiffAsync(string repository, string path, Comparison comparison, CancellationToken cancellationToken = default, DiffOptions? options = null) { Diffs++; return Task.FromResult(Patch(path, comparison, 0)); }
    }
    private static FileDiff Patch(string path, Comparison comparison, int version) => new(path, comparison, $"diff --git a/{path} b/{path}\n--- a/{path}\n+++ b/{path}\n@@ -1 +1 @@\n-old\n+new-{version}\n", false,
        [new("@@ -1 +1 @@", [new(DiffLineKind.Removed, 1, null, "old"), new(DiffLineKind.Added, null, 1, "new-" + version)])]);
    private sealed class Reader : IRecentChangesReader
    {
        public int Version, Reads; public bool Removed, IncludeLinked, IncludeSecondFile; public TaskCompletionSource<RepositorySnapshot>? Delay;
        public int CatalogReads { get; private set; }
        public TaskCompletionSource<FileDiff>? DelayDiff;
        public FileChange[]? Files;
        public List<string> DiffPaths { get; } = [];
        public TaskCompletionSource<RepositorySnapshot>? LinkedBaseline;
        public static readonly FileChange[] TwoFiles = [new("src/sample.txt", null, ".", "M"), new("docs/staged.txt", null, "M", ".")];
        public Task<RecentChangesCatalog> CatalogAsync(string repository, CancellationToken cancellationToken = default)
        {
            CatalogReads++;
            var targets = new List<RecentChangeTarget> { new(Root, "refs/heads/main", Root, new string('a', 40), DateTimeOffset.UtcNow.AddHours(-1), Path.Combine(Root, ".git"), Path.Combine(Root, ".git")), new("inactive", "refs/heads/inactive", null, new string('b', 40), DateTimeOffset.UtcNow.AddHours(-2)) };
            if (IncludeLinked) targets.Add(new(Root + "-linked", "refs/heads/linked", Root + "-linked", new string('b', 40), null, Path.Combine(Root, ".git", "worktrees", "linked"), Path.Combine(Root, ".git")));
            return Task.FromResult(new RecentChangesCatalog(Root, targets));
        }
        public Task<RepositorySnapshot> ChangesAsync(RecentChangeTarget target, RepositorySnapshot? previous, RepositoryActivity? activity, CancellationToken cancellationToken = default)
        {
            Reads++;
            if (target.Id != Root && LinkedBaseline is { } linked) return linked.Task;
            if (target.Id == Root && Delay is { } delayed) { Delay = null; return delayed.Task; }
            return Task.FromResult(new RepositorySnapshot(target.WorktreeRoot!, null, Removed ? [] : Files ?? (IncludeSecondFile ? TwoFiles : [new("src/sample.txt", null, ".", "M")])));
        }
        public Task<FileDiff> DiffAsync(RepositorySnapshot snapshot, string path, Comparison comparison, DiffOptions options, CancellationToken cancellationToken = default)
        {
            DiffPaths.Add(path);
            if (DelayDiff is { } delayed) { DelayDiff = null; return delayed.Task; }
            return Task.FromResult(Patch(path, comparison, snapshot.Root == Root ? Version : 10));
        }
    }
    private sealed class Signals : IRepositoryActivitySource
    {
        private readonly List<Action<RepositoryActivity>> _receivers = []; public int Active => _receivers.Count;
        public IDisposable Subscribe(RecentChangeTarget target, Action<RepositoryActivity> changed) { _receivers.Add(changed); return new Subscription(() => _receivers.Remove(changed)); }
        public void Send(RepositoryActivity activity) { foreach (var receive in _receivers.ToArray()) receive(activity); }
        private sealed class Subscription(Action stop) : IDisposable { public void Dispose() => stop(); }
    }
}
