using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Desktop.Appearance;
using Treesi.Desktop.Merging;
using Treesi.Domain;
using Treesi.Git;
using Treesi.Tests;

namespace Treesi.Desktop.Tests;

[TestFixture]
public sealed class ConflictAccessTests
{
    private static readonly string[] Quiet = ["-c", "commit.gpgSign=false", "-c", "core.hooksPath=", "-c", "core.editor=true"];

    [TestCase(RepositoryOperationKind.Merge, 3, null, "Merge in progress · 3 conflicted files")]
    [TestCase(RepositoryOperationKind.Rebase, 1, "git rebase --continue", "Rebase in progress · 1 conflicted file")]
    [TestCase(RepositoryOperationKind.None, 2, null, "2 conflicted files")]
    [TestCase(RepositoryOperationKind.Merge, 0, null, "Merge in progress · no conflicts left")]
    [TestCase(RepositoryOperationKind.Rebase, 0, "git rebase --continue", "All conflicts resolved · run git rebase --continue")]
    [TestCase(RepositoryOperationKind.CherryPick, 0, "git cherry-pick --continue", "All conflicts resolved · run git cherry-pick --continue")]
    [TestCase(RepositoryOperationKind.Revert, 0, "git revert --continue", "All conflicts resolved · run git revert --continue")]
    // The command comes from the provider; without one the banner only names the operation.
    [TestCase(RepositoryOperationKind.Rebase, 0, null, "Rebase in progress · no conflicts left")]
    public void ConflictBannerCopy(RepositoryOperationKind kind, int conflicts, string? command, string expected) =>
        MainWindow.ConflictBannerCopy(new RepositoryOperationState(kind, conflicts) { ContinueCommand = command }).Test().Be(expected);

    [Test]
    public void ConflictBannerCopyForAStopThatHadNoConflicts()
    {
        // A rebase stopped at an edit or break never had conflicts, so nothing reads as resolved.
        var state = new RepositoryOperationState(RepositoryOperationKind.Rebase, 0) { ContinueCommand = "git rebase --continue" };
        MainWindow.ConflictBannerCopy(state, hadConflicts: false).Test().Be("No conflicts left · run git rebase --continue");
        MainWindow.ConflictBannerCopy(state with { ConflictCount = 2 }, hadConflicts: false).Test().Be("Rebase in progress · 2 conflicted files");
    }


    [AvaloniaTest]
    public async Task TerminalMergeIsVisibleOnOpen()
    {
        using var repo = new GitFixture();
        StartConflict(repo, "merge", cleanFileFirst: true);
        var window = CreateWindow();
        try
        {
            await Open(window, repo);
            Get<Border>(window, "ConflictBanner").IsVisible.Test().BeTrue();
            Get<TextBlock>(window, "ConflictBannerText").Text.Test().Be("Merge in progress · 1 conflicted file");
            Get<Button>(window, "ReviewConflictsButton").Content.Test().Be("Review conflicts");

            await Review(window);
            Get<Control>(window, "RecentHeader").IsVisible.Test().BeTrue();
            // "added.txt" comes first in the list; the review skips it and lands on the conflict.
            Get<FileTreeView>(window, "ChangedFiles").SelectedFile!.Path.Test().Be("sample.txt");
            AcceptsWholeFiles(window, true);
            // A supported text conflict opens in the three-pane merge editor instead of the two-pane comparison.
            ShowsMergeEditor(window, "sample.txt");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task TerminalMergeIsVisibleOnOpenInTheChangesView()
    {
        using var repo = new GitFixture();
        StartConflict(repo, "merge", cleanFileFirst: true);
        var inspection = new CountingInspection(new GitInspector());
        var window = CreateWindow(inspection: inspection, graph: false);
        try
        {
            await Open(window, repo);
            // Without a graph service the open reads working status, so the count comes from status, not from the index check.
            Get<Control>(window, "WorkspaceFrame").IsVisible.Test().BeTrue();
            Get<Control>(window, "GraphFrame").IsVisible.Test().BeFalse();
            inspection.OperationReads.Test().Be(0);
            Get<FileTreeView>(window, "ChangedFiles").FileItems.Any(item => item.Path == "sample.txt").Test().BeTrue();
            Get<Border>(window, "ConflictBanner").IsVisible.Test().BeTrue();
            Get<TextBlock>(window, "ConflictBannerText").Text.Test().Be("Merge in progress · 1 conflicted file");

            await Review(window);
            Get<Control>(window, "RecentHeader").IsVisible.Test().BeTrue();
            Get<FileTreeView>(window, "ChangedFiles").SelectedFile!.Path.Test().Be("sample.txt");
            AcceptsWholeFiles(window, true);
            ShowsMergeEditor(window, "sample.txt");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ChangesViewRefreshesOnlyWhenTheOperationChanges()
    {
        using var repo = new GitFixture();
        var inspection = new CountingInspection(new GitInspector());
        var window = CreateWindow(inspection: inspection, graph: false);
        try
        {
            await Open(window, repo);
            Get<Border>(window, "ConflictBanner").IsVisible.Test().BeFalse();
            Get<FileTreeView>(window, "ChangedFiles").FileItems.Count.Test().Be(0);
            var inspections = inspection.Inspections;

            StartConflict(repo, "merge");
            await Activate(window);
            Get<Border>(window, "ConflictBanner").IsVisible.Test().BeTrue();
            Get<TextBlock>(window, "ConflictBannerText").Text.Test().Be("Merge in progress · 1 conflicted file");
            Get<FileTreeView>(window, "ChangedFiles").FileItems.Any(item => item.Path == "sample.txt").Test().BeTrue();
            inspection.Inspections.Test().Be(inspections + 1);

            // The refreshed snapshot counts conflicts from status; the check counts them from the index. Same state: no refresh.
            var reads = inspection.OperationReads;
            await Activate(window);
            inspection.OperationReads.Test().Be(reads + 1);
            inspection.Inspections.Test().Be(inspections + 1);
            Get<Border>(window, "ConflictBanner").IsVisible.Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task BannerAppearsAfterReactivationWhenAMergeStartsOutside()
    {
        using var repo = new GitFixture();
        var window = CreateWindow();
        try
        {
            await Open(window, repo);
            Get<Border>(window, "ConflictBanner").IsVisible.Test().BeFalse();

            StartConflict(repo, "merge");
            // Returning to the window raises Activated, which starts the index-only operation check.
            window.Activate();
            Dispatcher.UIThread.RunJobs();
            await window.PendingOperationCheck;
            Get<Border>(window, "ConflictBanner").IsVisible.Test().BeTrue();
            Get<TextBlock>(window, "ConflictBannerText").Text.Test().Be("Merge in progress · 1 conflicted file");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task FailedOpenWaitsForTheOperationRead()
    {
        using var repo = new GitFixture();
        var inspection = new FailingOpen();
        var window = CreateWindow(inspection: inspection);
        try
        {
            window.Show();
            var open = window.OpenRepositoryAsync(repo.Root);
            for (var i = 0; i < 100 && !inspection.Reading.Task.IsCompleted; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
            inspection.Reading.Task.IsCompleted.Test().BeTrue();
            // The open itself has failed, but the parallel operation read is still running, so the open is not done yet.
            for (var i = 0; i < 10; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
            open.IsCompleted.Test().BeFalse();
            inspection.Release.SetResult(RepositoryOperationState.None);
            await open;
            Get<Border>(window, "ConflictBanner").IsVisible.Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task StashConflictShowsCountWithoutOperation()
    {
        using var repo = new GitFixture();
        repo.Write("sample.txt", "first\nstashed\nlast\n");
        repo.Git("stash", "push");
        Commit(repo, "first\ncommitted\nlast\n", "test: diverge from the stash");
        repo.GitAllowingFailure("stash", "apply");
        var window = CreateWindow();
        try
        {
            await Open(window, repo);
            Get<TextBlock>(window, "ConflictBannerText").Text.Test().Be("1 conflicted file");
            await Review(window);
            Get<FileTreeView>(window, "ChangedFiles").SelectedFile!.Path.Test().Be("sample.txt");
            Get<Button>(window, "ResolveConflictButton").IsVisible.Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task RebaseConflictOpensTheMergeEditor()
    {
        using var repo = new GitFixture();
        StartConflict(repo, "rebase");
        var window = CreateWindow();
        try
        {
            await Open(window, repo);
            Get<TextBlock>(window, "ConflictBannerText").Text!.StartsWith("Rebase in progress", StringComparison.Ordinal).Test().BeTrue();
            await Review(window);
            Get<FileTreeView>(window, "ChangedFiles").SelectedFile!.Path.Test().Be("sample.txt");
            // The merge editor's whole-file resolution works during a rebase too.
            AcceptsWholeFiles(window, true);
            // A rebase stops on a conflict too, and its conflict opens in the merge editor like a merge's.
            ShowsMergeEditor(window, "sample.txt");
            window.ShownConflictModel!.Operation.Test().Be(RepositoryOperationKind.Rebase);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task BannerFollowsTheActiveTab()
    {
        using var conflicted = new GitFixture();
        using var clean = new GitFixture();
        StartConflict(conflicted, "merge");
        var window = CreateWindow();
        try
        {
            await Open(window, conflicted);
            await GraphSettled(window);
            var banner = Get<Border>(window, "ConflictBanner");
            banner.IsVisible.Test().BeTrue();
            await window.OpenRepositoryAsync(clean.Root);
            await window.PendingOperationCheck;
            await GraphSettled(window);
            banner.IsVisible.Test().BeFalse();

            var tabs = Get<TabStrip>(window, "RepositoryTabs");
            tabs.Items.Count.Test().Be(2);
            tabs.SelectedIndex = 0;
            await window.PendingOperationCheck;
            await GraphSettled(window);
            banner.IsVisible.Test().BeTrue();
            Get<TextBlock>(window, "ConflictBannerText").Text.Test().Be("Merge in progress · 1 conflicted file");
            tabs.SelectedIndex = 1;
            await window.PendingOperationCheck;
            await GraphSettled(window);
            banner.IsVisible.Test().BeFalse();
            tabs.SelectedIndex = 0;
            await window.PendingOperationCheck;
            await GraphSettled(window);
            banner.IsVisible.Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task BannerStaysOneLine()
    {
        foreach (var theme in new[] { "light", "dark" })
        {
            using var repo = new GitFixture();
            // Two conflicts, so the banner also carries the previous and next conflict buttons.
            StartTwoConflicts(repo);
            var window = CreateWindow(theme);
            try
            {
                await Open(window, repo);
                await Review(window);
                var banner = Get<Border>(window, "ConflictBanner");
                var surface = Get<Border>(window, "DiffSurface");
                Frame(window);
                banner.IsVisible.Test().BeTrue();
                banner.Bounds.Height.Test().BeGreaterThan(0);
                banner.Bounds.Height.Test().BeLessThanOrEqualTo(30);
                Get<Button>(window, "NextConflictButton").IsEffectivelyVisible.Test().BeTrue();
                var withBanner = surface.Bounds.Height;
                if (Environment.GetEnvironmentVariable("TREESI_RENDER_OUTPUT") is { Length: > 0 } directory)
                {
                    Directory.CreateDirectory(directory);
                    using var frame = window.CaptureRenderedFrame();
                    frame!.Save(Path.Combine(directory, $"conflict-banner-{theme}.png"), new PngBitmapEncoderOptions());
                }

                banner.IsVisible = false;
                Frame(window);
                (surface.Bounds.Height - withBanner).Test().BeLessThanOrEqualTo(30);
                banner.IsVisible = true;

                // The warning copy must stay readable on the banner's tint in both themes.
                Contrast(window, "Status.Warning", "Status.WarningSoft").Test().BeGreaterThanOrEqualTo(4.5);
                // The conflict filter chip uses the same warning copy on its unchecked badge.
                Contrast(window, "Status.Warning", "Surface.Hover").Test().BeGreaterThanOrEqualTo(4.5);
            }
            finally { window.Close(); }
        }
    }

    [AvaloniaTest]
    public async Task ConflictFilterShowsOnlyConflictedFiles()
    {
        using var repo = new GitFixture();
        StartTwoConflicts(repo);
        var window = CreateWindow();
        try
        {
            await Open(window, repo);
            await Review(window);
            var chip = Get<ToggleButton>(window, "ConflictFilterChip");
            chip.IsVisible.Test().BeTrue();
            chip.IsChecked.Test().Be(true);
            chip.Content.Test().Be("Conflicts (2)");
            AutomationProperties.GetName(chip).Test().Be("Show only conflicted files, 2 conflicts of 3 changed files");
            Paths(window).Test().Be("sample.txt|second.txt");
            Get<FileTreeView>(window, "ChangedFiles").SelectedFile!.Path.Test().Be("sample.txt");
            // The chip sits next to the count and leaves the header actions where they are, even at the narrowest sidebar.
            Frame(window);
            var refresh = Get<Button>(window, "RecentRefreshButton");
            chip.IsEffectivelyVisible.Test().BeTrue();
            (chip.TranslatePoint(new Point(chip.Bounds.Width, 0), refresh)!.Value.X).Test().BeLessThanOrEqualTo(0);

            // Both filters apply: the text filter narrows the conflicted files further.
            var filter = Get<TextBox>(window, "FileFilter");
            filter.Text = "second";
            Paths(window).Test().Be("second.txt");
            filter.Text = "";
            Paths(window).Test().Be("sample.txt|second.txt");

            Click(window, chip);
            await window.PendingInspection;
            chip.IsChecked.Test().Be(false);
            Paths(window).Test().Be("sample.txt|second.txt|added.txt");
            Get<FileTreeView>(window, "ChangedFiles").SelectedFile!.Path.Test().Be("sample.txt");

            // Turning the filter on from a clean file moves to the conflict that follows it.
            await SelectFile(window, "added.txt");
            Click(window, chip);
            await window.PendingInspection;
            chip.IsChecked.Test().Be(true);
            Paths(window).Test().Be("sample.txt|second.txt");
            Get<FileTreeView>(window, "ChangedFiles").SelectedFile!.Path.Test().Be("sample.txt");
            ShowsMergeEditor(window, "sample.txt");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ConflictBadgeShowsTheEditorCount()
    {
        using var repo = MergeEditorViewTests.Playground();
        var merge = new HeldMerge(new GitInspector());
        var window = MergeEditorViewTests.CreateWindow("dark", 1400, 800, merge: merge);
        try
        {
            window.Show();
            Get<CheckBox>(window, "ReduceMotionToggle").IsChecked = true;
            await window.OpenRepositoryAsync(repo.Root);
            Click(window, Get<Button>(window, "RecentChangesButton"));
            // The list is up and the file is being read for the editor, while its count is still on the way.
            await merge.ModelRequested.Task.WaitAsync(TimeSpan.FromSeconds(30));
            var orders = Get<FileTreeView>(window, "ChangedFiles").FileItems.Single(item => item.Path == MergeEditorViewTests.OrdersPath);
            orders.FirstBadge!.Mark.Test().Be("!");
            orders.FirstBadge.Hint.Test().Be("Unmerged conflict");
            var changed = new List<string?>();
            orders.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

            merge.Tally.SetResult();
            await (window.PendingConflictTally ?? Task.CompletedTask);
            orders.FirstBadge!.Mark.Test().Be("3");
            orders.FirstBadge.Hint.Test().Be("3 unresolved conflicts");
            orders.FirstBadge.IsWarning.Test().BeTrue();
            orders.Hint.Contains("\n3 unresolved conflicts\n", StringComparison.Ordinal).Test().BeTrue();
            orders.AccessibleName.Test().Be("src/Orders.cs, 3 unresolved conflicts");
            // The row's badge, tooltip and accessible name follow the count.
            new[] { nameof(ChangedFileItem.FirstBadge), nameof(ChangedFileItem.Hint), nameof(ChangedFileItem.AccessibleName) }
                .All(changed.Contains).Test().BeTrue();

            // The editor shows the same number.
            merge.Model.SetResult();
            await window.PendingRecentChanges;
            await window.PendingInspection;
            MergeEditorViewTests.Frame(window);
            var counter = MergeEditorViewTests.Part<TextBlock>(Get<MergeEditorView>(window, "MergeEditor"), "MergeCounter").Text!;
            counter.EndsWith("3 conflicts", StringComparison.Ordinal).Test().BeTrue();
            orders.FirstBadge!.Mark.Test().Be("3");
        }
        finally
        {
            merge.Tally.TrySetResult(); merge.Model.TrySetResult();
            await GraphSettled(window);
            await window.PendingRecentChanges;
            await (window.PendingConflictTally ?? Task.CompletedTask);
            window.Close();
        }
    }

    [AvaloniaTest]
    public async Task ConflictListGroupsConflictsFirst()
    {
        foreach (var theme in new[] { "dark", "light" })
        {
            using var repo = ConflictPlayground.Create();
            var window = CreateWindow(theme);
            try
            {
                await Open(window, repo);
                await Review(window);
                var files = Get<FileTreeView>(window, "ChangedFiles");
                // With the filter on, only the conflicts are listed and nothing is grouped.
                Paths(window).Test().Be("src/Orders.cs|README.md|config/settings.json");
                Captions(files).Test().Be("");

                Click(window, Get<ToggleButton>(window, "ConflictFilterChip"));
                await window.PendingInspection;
                Paths(window).Test().Be("src/Orders.cs|README.md|config/settings.json|docs/pricing.md|src/Util.cs");
                Captions(files).Test().Be("Conflicts (3)|src/Orders.cs|README.md|config/settings.json|Resolved or merged (2)|docs/pricing.md|src/Util.cs");
                // The badges count conflicts as the merge editor does, once the background count is in.
                await (window.PendingConflictTally ?? Task.CompletedTask);
                var orders = files.FileItems.Single(item => item.Path == "src/Orders.cs");
                orders.FirstBadge!.Mark.Test().Be("3");
                orders.FirstBadge.Hint.Test().Be("3 unresolved conflicts");
                orders.FirstBadge.IsWarning.Test().BeTrue();
                files.FileItems.Single(item => item.Path == "README.md").FirstBadge!.Hint.Test().Be("1 unresolved conflict");
                files.FileItems.Single(item => item.Path == "src/Util.cs").FirstBadge!.Mark.Test().Be("M");
                Frame(window);
                MergeEditorViewTests.SaveFrame(window, $"conflict-groups-{theme}.png");

                // A caption is a heading: a click leaves the selection, and the arrows step over it.
                var captions = ((IEnumerable<ChangedFileItem>)files.ItemsSource!).Where(item => item.IsGroupCaption).ToArray();
                var caption = files.TreeContainerFromItem(captions[1])!;
                caption.Focusable.Test().BeFalse();
                AutomationProperties.GetName(caption).Test().Be("Resolved or merged (2)");
                await SelectFile(window, "config/settings.json");
                files.TreeContainerFromItem(files.SelectedFile!)!.Focus();
                await PressKey(window, Key.Down);
                files.SelectedFile!.Path.Test().Be("docs/pricing.md");
                await PressKey(window, Key.Up);
                files.SelectedFile!.Path.Test().Be("config/settings.json");
                await SelectFile(window, "src/Orders.cs");
                files.TreeContainerFromItem(files.SelectedFile!)!.Focus();
                await PressKey(window, Key.Up);
                files.SelectedFile!.Path.Test().Be("src/Orders.cs");
                files.SelectedItem.Test().Be(files.SelectedFile);

                // F7 follows the grouped order: from the last conflict it wraps to the first.
                await SelectFile(window, "config/settings.json");
                await PressKey(window, Key.F7);
                files.SelectedFile!.Path.Test().Be("src/Orders.cs");

                // The tree keeps its folders and path order, without captions.
                Get<TabStrip>(window, "RecentNavigationTabs").SelectedIndex = 1;
                await window.PendingInspection;
                Paths(window).Test().Be("README.md|config/settings.json|docs/pricing.md|src/Orders.cs|src/Util.cs");
                ((IEnumerable<ChangedFileItem>)files.ItemsSource!).Any(item => item.IsGroupCaption).Test().BeFalse();
            }
            finally { window.Close(); }
        }
    }

    // The top-level rows of the file list: captions by their text, files by their path.
    private static string Captions(FileTreeView files)
    {
        var rows = ((IEnumerable<ChangedFileItem>)files.ItemsSource!).ToArray();
        return rows.Any(row => row.IsGroupCaption) ? string.Join("|", rows.Select(row => row.IsGroupCaption ? row.GroupCaption : row.Path)) : "";
    }

    [AvaloniaTest]
    public async Task NextConflictWrapsAndF7Matches()
    {
        using var repo = new GitFixture();
        StartTwoConflicts(repo);
        var window = CreateWindow();
        try
        {
            await Open(window, repo);
            await Review(window);
            var files = Get<FileTreeView>(window, "ChangedFiles");
            var next = Get<Button>(window, "NextConflictButton");
            Get<Button>(window, "PreviousConflictButton").IsVisible.Test().BeTrue();
            next.IsVisible.Test().BeTrue();
            files.SelectedFile!.Path.Test().Be("sample.txt");

            Click(window, next);
            await window.PendingInspection;
            files.SelectedFile!.Path.Test().Be("second.txt");
            ShowsMergeEditor(window, "second.txt");
            Get<MergeEditorView>(window, "MergeEditor").IncomingSide.Text.Contains("second", StringComparison.Ordinal).Test().BeTrue();
            Click(window, next);
            await window.PendingInspection;
            files.SelectedFile!.Path.Test().Be("sample.txt");
            Click(window, Get<Button>(window, "PreviousConflictButton"));
            await window.PendingInspection;
            files.SelectedFile!.Path.Test().Be("second.txt");

            await PressKey(window, Key.F7);
            files.SelectedFile!.Path.Test().Be("sample.txt");
            await PressKey(window, Key.F7);
            files.SelectedFile!.Path.Test().Be("second.txt");
            await PressKey(window, Key.F7, KeyModifiers.Shift);
            files.SelectedFile!.Path.Test().Be("sample.txt");
            await PressKey(window, Key.F7, KeyModifiers.Shift);
            files.SelectedFile!.Path.Test().Be("second.txt");

            // Navigation follows the displayed list, also without the conflict filter: conflicts are grouped first and the clean file is skipped.
            Click(window, Get<ToggleButton>(window, "ConflictFilterChip"));
            await window.PendingInspection;
            Paths(window).Test().Be("sample.txt|second.txt|added.txt");
            await PressKey(window, Key.F7);
            files.SelectedFile!.Path.Test().Be("sample.txt");

            // F7 is left to a focused text box.
            Get<TextBox>(window, "FileFilter").Focus();
            await PressKey(window, Key.F7);
            files.SelectedFile!.Path.Test().Be("sample.txt");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ConflictNavigationStaysOutsideRecentChanges()
    {
        using var repo = new GitFixture();
        StartTwoConflicts(repo);
        var window = CreateWindow(graph: false);
        try
        {
            await Open(window, repo);
            Get<Border>(window, "ConflictBanner").IsVisible.Test().BeTrue();
            Get<Button>(window, "NextConflictButton").IsVisible.Test().BeFalse();
            Get<ToggleButton>(window, "ConflictFilterChip").IsVisible.Test().BeFalse();
            var files = Get<FileTreeView>(window, "ChangedFiles");
            files.SelectedFile.Test().NotBeNull();
            var selected = files.SelectedFile!.Path;
            await PressKey(window, Key.F7);
            files.SelectedFile.Test().NotBeNull();
            files.SelectedFile!.Path.Test().Be(selected);
            files.FileItems.Count.Test().Be(3);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ConflictArrowsHideDuringARevisionComparison()
    {
        using var repo = new GitFixture();
        StartTwoConflicts(repo);
        var window = CreateWindow();
        try
        {
            await Open(window, repo);
            await Review(window);
            Get<Button>(window, "NextConflictButton").IsVisible.Test().BeTrue();

            // Choosing a branch shows its latest commit as a revision comparison, where the arrows have nothing to step through.
            Click(window, Get<Button>(window, "RecentLocationButton"));
            Frame(window);
            var locations = Get<ListBox>(window, "RecentBranches");
            locations.SelectedItem = locations.Items.Cast<RecentChangeItem>().Single(row => row.Name == "topic");
            locations.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            await window.PendingInspection;
            Get<TextBlock>(window, "RecentLocationName").Text.Test().Be("topic");
            Get<Border>(window, "ConflictBanner").IsVisible.Test().BeTrue();
            Get<Button>(window, "NextConflictButton").IsVisible.Test().BeFalse();
            Get<Button>(window, "PreviousConflictButton").IsVisible.Test().BeFalse();
            Get<ToggleButton>(window, "ConflictFilterChip").IsVisible.Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ResolvingAConflictAdvancesToTheNext()
    {
        using var repo = new GitFixture();
        StartTwoConflicts(repo);
        var window = CreateWindow();
        try
        {
            await Open(window, repo);
            await Review(window);
            await Resolve(window, "sample.txt");
            repo.Git("show", ":sample.txt").ReplaceLineEndings("\n").Test().Be("first\ntopic\nlast\n");
            Get<FileTreeView>(window, "ChangedFiles").SelectedFile!.Path.Test().Be("second.txt");
            Paths(window).Test().Be("second.txt");
            Get<TextBlock>(window, "ConflictBannerText").Text.Test().Be("Merge in progress · 1 conflicted file");
            Get<ToggleButton>(window, "ConflictFilterChip").Content.Test().Be("Conflicts (1)");
            Get<Button>(window, "NextConflictButton").IsVisible.Test().BeFalse();
            AcceptsWholeFiles(window, true);
            ShowsMergeEditor(window, "second.txt");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task KeepingCurrentAdvancesToTheNext()
    {
        using var repo = new GitFixture();
        StartTwoConflicts(repo);
        var window = CreateWindow();
        try
        {
            await Open(window, repo);
            await Review(window);
            var files = Get<FileTreeView>(window, "ChangedFiles");
            await Resolve(window, "sample.txt", keepCurrent: true);
            repo.Git("show", ":sample.txt").ReplaceLineEndings("\n").Test().Be("first\nmain\nlast\n");
            // The kept file now matches HEAD and leaves the list; the selection still moves on to the next conflict.
            files.SelectedFile.Test().NotBeNull();
            files.SelectedFile!.Path.Test().Be("second.txt");
            Paths(window).Test().Be("second.txt");
            Get<TextBlock>(window, "ConflictBannerText").Text.Test().Be("Merge in progress · 1 conflicted file");
            AcceptsWholeFiles(window, true);
            Get<TextBlock>(window, "EmptyTitle").Text.Test().NotBe("This file has no pending changes.");
            ShowsMergeEditor(window, "second.txt");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task KeepingCurrentOnTheLastConflictSelectsARemainingFile()
    {
        using var repo = new GitFixture();
        StartTwoConflicts(repo);
        var window = CreateWindow();
        try
        {
            await Open(window, repo);
            await Review(window);
            var files = Get<FileTreeView>(window, "ChangedFiles");
            await Resolve(window, "sample.txt", keepCurrent: true);
            await Resolve(window, "second.txt", keepCurrent: true);
            repo.Git("ls-files", "-u").Test().Be("");
            // Both kept files match HEAD. The filter turns off and the merged file that is left takes the selection,
            // instead of a "no pending changes" state with nothing selected.
            Paths(window).Test().Be("added.txt");
            files.SelectedFile.Test().NotBeNull();
            files.SelectedFile!.Path.Test().Be("added.txt");
            Get<Grid>(window, "EmptyState").IsVisible.Test().BeFalse();
            Get<AvaloniaEdit.TextEditor>(window, "DiffEditor").Text.Contains("incoming only", StringComparison.Ordinal).Test().BeTrue();
            Get<ToggleButton>(window, "ConflictFilterChip").IsVisible.Test().BeFalse();
            Get<TextBlock>(window, "ConflictBannerText").Text.Test().Be("Merge in progress · no conflicts left");
            Get<Button>(window, "ReviewConflictsButton").Content.Test().Be("Review merge");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ReviewMergeOpensTheMergePanel()
    {
        using var repo = new GitFixture();
        StartConflict(repo, "merge");
        // Resolved outside Treesi: the merge is still in progress with no conflicts left.
        repo.Write("sample.txt", "first\nresolved\nlast\n");
        repo.Git("add", "--", "sample.txt");
        var window = CreateWindow();
        try
        {
            await Open(window, repo);
            Get<TextBlock>(window, "ConflictBannerText").Text.Test().Be("Merge in progress · no conflicts left");
            var review = Get<Button>(window, "ReviewConflictsButton");
            review.Content.Test().Be("Review merge");

            await Review(window);
            await window.PendingWrite;
            Get<Control>(window, "RecentHeader").IsVisible.Test().BeTrue();
            Get<Control>(window, "MergePanel").IsVisible.Test().BeTrue();
            Get<Control>(window, "MergeReviewActions").IsVisible.Test().BeTrue();
            Get<TextBlock>(window, "MergeSummary").Text!.StartsWith("Ready to commit", StringComparison.Ordinal).Test().BeTrue();
            Get<Button>(window, "CommitMergeButton").IsEnabled.Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ResolvingTheLastConflictClearsTheFilter()
    {
        using var repo = new GitFixture();
        StartTwoConflicts(repo);
        var window = CreateWindow();
        try
        {
            await Open(window, repo);
            await Review(window);
            await Resolve(window, "sample.txt");
            await Resolve(window, "second.txt");
            repo.Git("ls-files", "-u").Test().Be("");
            var chip = Get<ToggleButton>(window, "ConflictFilterChip");
            chip.IsVisible.Test().BeFalse();
            chip.IsChecked.Test().Be(false);
            Paths(window).Test().Be("added.txt|sample.txt|second.txt");
            Get<FileTreeView>(window, "ChangedFiles").SelectedFile!.Path.Test().Be("second.txt");
            Get<TextBlock>(window, "ConflictBannerText").Text.Test().Be("Merge in progress · no conflicts left");
            Get<Button>(window, "ReviewConflictsButton").Content.Test().Be("Review merge");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ResolvingWithTheFilterOffAdvancesToo()
    {
        using var repo = new GitFixture();
        StartTwoConflicts(repo);
        var window = CreateWindow();
        try
        {
            await Open(window, repo);
            await Review(window);
            var chip = Get<ToggleButton>(window, "ConflictFilterChip");
            Click(window, chip);
            await window.PendingInspection;
            chip.IsChecked.Test().Be(false);
            Paths(window).Test().Be("sample.txt|second.txt|added.txt");

            await Resolve(window, "sample.txt");
            // The resolved file stays listed, now under the resolved group, and the selection moves on to the remaining conflict.
            Paths(window).Test().Be("second.txt|added.txt|sample.txt");
            Get<FileTreeView>(window, "ChangedFiles").SelectedFile!.Path.Test().Be("second.txt");
            AcceptsWholeFiles(window, true);
            chip.IsVisible.Test().BeTrue();
            chip.IsChecked.Test().Be(false);
            chip.Content.Test().Be("Conflicts (1)");

            // Without another conflict, the resolved file keeps the selection.
            await Resolve(window, "second.txt");
            Get<FileTreeView>(window, "ChangedFiles").SelectedFile!.Path.Test().Be("second.txt");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ReviewKeepsATextFilterThatShowsAConflict()
    {
        using var repo = new GitFixture();
        StartTwoConflicts(repo);
        var window = CreateWindow(graph: false);
        try
        {
            await Open(window, repo);
            var filter = Get<TextBox>(window, "FileFilter");
            filter.Text = "second";
            await Review(window);
            filter.Text.Test().Be("second");
            Paths(window).Test().Be("second.txt");
            Get<FileTreeView>(window, "ChangedFiles").SelectedFile!.Path.Test().Be("second.txt");

            // A text filter that hides every conflict gives way, so the review never lands on an empty list.
            filter.Text = "added";
            Paths(window).Test().Be("");
            await Review(window);
            filter.Text.Test().Be("");
            Paths(window).Test().Be("sample.txt|second.txt");
            Get<FileTreeView>(window, "ChangedFiles").SelectedFile!.Path.Test().Be("sample.txt");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ConflictChipFitsTheNarrowSidebar()
    {
        foreach (var theme in new[] { "light", "dark" })
        {
            using var repo = new GitFixture();
            StartManyConflicts(repo, conflicts: 12, clean: 3);
            var window = CreateWindow(theme);
            try
            {
                await Open(window, repo);
                await Review(window);
                var chip = Get<ToggleButton>(window, "ConflictFilterChip");
                chip.Content.Test().Be("Conflicts (12)");
                // The chip takes the place of the heading and total count, which moves to its tooltip.
                Get<Border>(window, "RecentFileCountBadge").IsVisible.Test().BeFalse();
                ToolTip.GetTip(chip).Test().Be("Show only conflicted files · 15 changed files");
                // The hidden heading and count stay available to assistive technology through the chip's name.
                AutomationProperties.GetName(chip).Test().Be("Show only conflicted files, 12 conflicts of 15 changed files");
                Frame(window);
                Get<Control>(window, "FilesPanel").Bounds.Width.Test().Be(180);
                Get<Button>(window, "OpenStashButton").IsEffectivelyVisible.Test().BeTrue();
                var refresh = Get<Button>(window, "RecentRefreshButton");
                chip.IsEffectivelyVisible.Test().BeTrue();
                // No overlap with the header actions: the chip ends before the refresh button starts.
                chip.TranslatePoint(new Point(chip.Bounds.Width, 0), refresh)!.Value.X.Test().BeLessThanOrEqualTo(0);
                if (Environment.GetEnvironmentVariable("TREESI_RENDER_OUTPUT") is { Length: > 0 } directory)
                {
                    Directory.CreateDirectory(directory);
                    using var frame = window.CaptureRenderedFrame();
                    frame!.Save(Path.Combine(directory, $"conflict-chip-{theme}.png"), new PngBitmapEncoderOptions());
                }
            }
            finally { window.Close(); }
        }
    }

    // Resolves the selected conflict through the confirmation, as a user would: incoming side unless keepCurrent.
    private static async Task Resolve(MainWindow window, string path, bool keepCurrent = false)
    {
        Get<FileTreeView>(window, "ChangedFiles").SelectedFile!.Path.Test().Be(path);
        Click(window, Get<MergeEditorView>(window, "MergeEditor").FindControl<Button>(keepCurrent ? "AcceptCurrentButton" : "AcceptIncomingButton")!);
        await window.PendingWrite;
        var pending = Get<WorkingTreeConfirmation>(window, "MergeWriteConfirmation");
        pending.IsPending.Test().BeTrue();
        Click(window, pending.FindControl<Button>("ConfirmButton")!);
        await window.PendingWrite;
    }

    // In the merge editor, Accept current and Accept incoming in its toolbar take the place of the comparison's Resolve.
    private static void AcceptsWholeFiles(MainWindow window, bool available)
    {
        Get<Button>(window, "ResolveConflictButton").IsVisible.Test().BeFalse();
        var editor = Get<MergeEditorView>(window, "MergeEditor");
        foreach (var name in new[] { "AcceptCurrentButton", "AcceptIncomingButton" })
        {
            var button = editor.FindControl<Button>(name)!;
            button.IsEffectivelyVisible.Test().BeTrue();
            button.IsEnabled.Test().Be(available);
        }
    }

    // The selected conflict is shown in the three-pane merge editor, with the two-pane comparison hidden.
    private static void ShowsMergeEditor(MainWindow window, string path)
    {
        var editor = Get<MergeEditorView>(window, "MergeEditor");
        editor.IsVisible.Test().BeTrue();
        editor.Model!.Path.Test().Be(path);
        window.ShownConflictModel!.Path.Test().Be(path);
        Get<Control>(window, "SplitView").IsVisible.Test().BeFalse();
        Get<AvaloniaEdit.TextEditor>(window, "DiffEditor").IsVisible.Test().BeFalse();
    }

    // Graph loads started by an open or a tab switch run Git in the fixture folder; let them finish before cleanup.
    private static async Task GraphSettled(MainWindow window)
    {
        Dispatcher.UIThread.RunJobs();
        await window.PendingInspection;
        await window.PendingGraphReferences;
        await window.PendingGraphColumn;
    }

    private static async Task SelectFile(MainWindow window, string path)
    {
        var files = Get<FileTreeView>(window, "ChangedFiles");
        files.SelectedIndex = files.FileItems.Select((item, index) => (item, index)).Single(pair => pair.item.Path == path).index;
        await window.PendingInspection;
        files.SelectedFile!.Path.Test().Be(path);
    }

    private static async Task PressKey(MainWindow window, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        Dispatcher.UIThread.RunJobs();
        var raw = (modifiers & KeyModifiers.Shift) != 0 ? RawInputModifiers.Shift : RawInputModifiers.None;
        window.KeyPress(key, raw, PhysicalKey.None, null);
        window.KeyRelease(key, raw, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
        await window.PendingInspection;
    }

    private static string Paths(MainWindow window) => string.Join("|", Get<FileTreeView>(window, "ChangedFiles").FileItems.Select(item => item.Path));

    // A merge started outside Treesi with many conflicted files (conflict-NN.txt) and clean incoming files (clean-NN.txt).
    private static void StartManyConflicts(GitFixture repo, int conflicts, int clean)
    {
        var names = Enumerable.Range(1, conflicts).Select(index => $"conflict-{index:00}.txt").ToArray();
        foreach (var name in names) repo.Write(name, "first\nbase\nlast\n");
        repo.Git(["add", "--", .. names]);
        repo.Git([.. Quiet, "commit", "-m", "test: add the conflict files"]);
        repo.Git("switch", "-c", "topic");
        foreach (var name in names) repo.Write(name, "first\ntopic\nlast\n");
        var added = Enumerable.Range(1, clean).Select(index => $"clean-{index:00}.txt").ToArray();
        foreach (var name in added) repo.Write(name, "incoming only\n");
        repo.Git(["add", "--", .. names, .. added]);
        repo.Git([.. Quiet, "commit", "-m", "test: topic edits"]);
        repo.Git("switch", "main");
        foreach (var name in names) repo.Write(name, "first\nmain\nlast\n");
        repo.Git(["add", "--", .. names]);
        repo.Git([.. Quiet, "commit", "-m", "test: main edits"]);
        repo.GitAllowingFailure([.. Quiet, "merge", "topic"]);
    }

    // A merge started outside Treesi: sample.txt and second.txt conflict, added.txt merges cleanly and sorts first.
    private static void StartTwoConflicts(GitFixture repo)
    {
        repo.Write("second.txt", "second\nbase\nlast\n");
        repo.Git("add", "--", "second.txt");
        repo.Git([.. Quiet, "commit", "-m", "test: add the second file"]);
        repo.Git("switch", "-c", "topic");
        repo.Write("added.txt", "incoming only\n");
        repo.Write("second.txt", "second\ntopic\nlast\n");
        repo.Git("add", "--", "added.txt", "second.txt");
        Commit(repo, "first\ntopic\nlast\n", "test: topic edit");
        repo.Git("switch", "main");
        repo.Write("second.txt", "second\nmain\nlast\n");
        repo.Git("add", "--", "second.txt");
        Commit(repo, "first\nmain\nlast\n", "test: main edit");
        repo.GitAllowingFailure([.. Quiet, "merge", "topic"]);
    }

    // Leaves the fixture mid-operation with one conflicted file in sample.txt, started outside Treesi.
    private static void StartConflict(GitFixture repo, string command, bool cleanFileFirst = false)
    {
        repo.Git("switch", "-c", "topic");
        if (cleanFileFirst)
        {
            // Sorts before sample.txt and merges cleanly, so the first listed file is not the conflict.
            repo.Write("added.txt", "incoming only\n");
            repo.Git("add", "--", "added.txt");
        }
        Commit(repo, "first\ntopic\nlast\n", "test: topic edit");
        repo.Git("switch", "main");
        Commit(repo, "first\nmain\nlast\n", "test: main edit");
        switch (command)
        {
            case "merge": repo.GitAllowingFailure([.. Quiet, "merge", "topic"]); break;
            case "rebase": repo.Git("switch", "topic"); repo.GitAllowingFailure([.. Quiet, "rebase", "main"]); break;
            default: throw new ArgumentOutOfRangeException(nameof(command));
        }
    }

    private static void Commit(GitFixture repo, string text, string message)
    {
        repo.Write("sample.txt", text);
        repo.Git("add", "--", "sample.txt");
        repo.Git([.. Quiet, "commit", "-m", message]);
    }

    private static async Task Open(MainWindow window, GitFixture repo)
    {
        window.Show();
        // Let the window's activation run now, before any snapshot exists, so it cannot land mid-test and add an operation read.
        Dispatcher.UIThread.RunJobs();
        Get<CheckBox>(window, "ReduceMotionToggle").IsChecked = true;
        await window.OpenRepositoryAsync(repo.Root);
        await window.PendingOperationCheck;
    }

    private static async Task Review(MainWindow window)
    {
        Click(window, Get<Button>(window, "ReviewConflictsButton"));
        await window.PendingInspection;
        await window.PendingRecentChanges;
    }

    private static async Task Activate(MainWindow window)
    {
        window.Activate();
        Dispatcher.UIThread.RunJobs();
        await window.PendingOperationCheck;
        await window.PendingInspection;
    }

    // A window without a graph service opens in the Changes view through InspectAsync (status-derived operation state).
    private static MainWindow CreateWindow(string theme = "dark", IInspectionService? inspection = null, bool graph = true)
    {
        var git = new GitInspector();
        return new MainWindow(inspection ?? new InspectionService(git), null, new ThemeController(Avalonia.Application.Current!, new Preferences(theme)),
            revisions: new RevisionService(git), history: new HistoryService(git), graphs: graph ? new GraphService(git) : null, worktrees: new WorktreeService(git),
            comparisonHistory: new ComparisonHistoryService(git), recentChanges: git, activitySource: null,
            repositoryFiles: git, writer: new RepositoryWriteService(git, git), sync: new RepositorySyncService(git, git), merge: new RepositoryMergeService(git))
        { Width = 900, Height = 560 };
    }

    private static double Contrast(Window window, string foreground, string background)
    {
        static double Luminance(Color color)
        {
            static double Channel(byte value) { var c = value / 255d; return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
            return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
        }
        var first = Luminance(((ISolidColorBrush)window.FindResource(window.ActualThemeVariant, foreground)!).Color);
        var second = Luminance(((ISolidColorBrush)window.FindResource(window.ActualThemeVariant, background)!).Color);
        return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
    }

    private static void Frame(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        using (window.CaptureRenderedFrame()) { }
    }

    private static void Click(TopLevel root, Control control)
    {
        Dispatcher.UIThread.RunJobs();
        using (root.CaptureRenderedFrame()) { }
        control.IsEffectivelyVisible.Test().BeTrue();
        control.IsEffectivelyEnabled.Test().BeTrue();
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
        root.MouseMove(point);
        root.MouseDown(point, MouseButton.Left);
        root.MouseUp(point, MouseButton.Left);
    }

    private static T Get<T>(Window window, string name) where T : Control => window.FindControl<T>(name)!;

    private sealed class CountingInspection(GitInspector git) : IInspectionService
    {
        private readonly InspectionService _inner = new(git);
        public int Inspections { get; private set; }
        public int OperationReads { get; private set; }
        public Task<RepositorySnapshot> OpenForHistoryAsync(string path, CancellationToken cancellationToken = default) => _inner.OpenForHistoryAsync(path, cancellationToken);
        public Task<RepositorySnapshot> InspectAsync(string path, CancellationToken cancellationToken = default) { Inspections++; return _inner.InspectAsync(path, cancellationToken); }
        public Task<FileDiff> DiffAsync(string repository, string path, Comparison comparison, CancellationToken cancellationToken = default, DiffOptions? options = null) =>
            _inner.DiffAsync(repository, path, comparison, cancellationToken, options);
        public Task<RepositoryOperationState> ReadOperationAsync(string root, CancellationToken cancellationToken = default) { OperationReads++; return _inner.ReadOperationAsync(root, cancellationToken); }
    }

    // Reads through Git, but holds the conflict count and the conflict models until the test releases each.
    private sealed class HeldMerge(GitInspector git) : IRepositoryMerge
    {
        public TaskCompletionSource Tally { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Model { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ModelRequested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<IReadOnlyList<ConflictTally>> CountConflictsAsync(RepositoryWriteTarget target, IReadOnlyList<string> paths, CancellationToken token)
        {
            await Tally.Task.WaitAsync(token);
            return await git.CountConflictsAsync(target, paths, token);
        }

        public async Task<ConflictModel?> ReadConflictModelAsync(RepositoryWriteTarget target, string path, CancellationToken token)
        {
            ModelRequested.TrySetResult();
            await Model.Task.WaitAsync(token);
            return await git.ReadConflictModelAsync(target, path, token);
        }

        public Task<ConflictFingerprint?> ReadConflictFingerprintAsync(RepositoryWriteTarget target, string path, CancellationToken token) =>
            git.ReadConflictFingerprintAsync(target, path, token);
        public Task<MergeDraft?> ReadMergeAsync(RepositoryWriteTarget target, CancellationToken token) => git.ReadMergeAsync(target, token);
        public Task StartMergeAsync(RepositoryWriteTarget target, MergeSource source, CancellationToken token) => git.StartMergeAsync(target, source, token);
        public Task<ConflictReview> ReadConflictAsync(RepositoryWriteTarget target, string path, DiffOptions options, CancellationToken token) =>
            git.ReadConflictAsync(target, path, options, token);
        public Task ResolveConflictAsync(RepositoryWriteTarget target, string path, ConflictFingerprint fingerprint, ConflictSide side, CancellationToken token) =>
            git.ResolveConflictAsync(target, path, fingerprint, side, token);
        public Task ApplyResolutionAsync(RepositoryWriteTarget target, ConflictModel model, string result, CancellationToken token) =>
            git.ApplyResolutionAsync(target, model, result, token);
        public Task CommitMergeAsync(RepositoryWriteTarget target, MergeDraft draft, CancellationToken token) => git.CommitMergeAsync(target, draft, token);
        public Task AbortMergeAsync(RepositoryWriteTarget target, MergeDraft draft, CancellationToken token) => git.AbortMergeAsync(target, draft, token);
    }

    // Fails every open at once while the operation read waits until the test releases it.
    private sealed class FailingOpen : IInspectionService
    {
        public TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<RepositoryOperationState> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<RepositorySnapshot> OpenForHistoryAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromException<RepositorySnapshot>(new InspectionException("not_repository", "Not a repository."));
        public Task<RepositorySnapshot> InspectAsync(string path, CancellationToken cancellationToken = default) => OpenForHistoryAsync(path, cancellationToken);
        public Task<FileDiff> DiffAsync(string repository, string path, Comparison comparison, CancellationToken cancellationToken = default, DiffOptions? options = null) =>
            Task.FromException<FileDiff>(new InspectionException("not_repository", "Not a repository."));
        public Task<RepositoryOperationState> ReadOperationAsync(string root, CancellationToken cancellationToken = default)
        {
            Reading.TrySetResult();
            return Release.Task;
        }
    }

    private sealed class Preferences(string theme) : IThemePreferenceStore
    {
        public string? Load() => theme;
        public bool Save(string themeId) => true;
    }
}
