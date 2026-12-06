using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia;
using Avalonia.Threading;
using Avalonia.Headless.NUnit;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Desktop.Appearance;
using Treesi.Desktop.Workspaces;
using Treesi.Domain;
using Treesi.Git;
using Treesi.Tests;
using static Treesi.Desktop.Tests.MergeEditorViewTests;

namespace Treesi.Desktop.Tests;

[TestFixture]
public sealed class WorktreeManagementTests
{
    // A tab opened on the folder may still be finishing a Git read in it, so removal is retried briefly.
    private static void Delete(string folder)
    {
        for (var attempt = 0; ; attempt++)
        {
            if (!Directory.Exists(folder)) return;
            try
            {
                foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(folder, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 20) { Thread.Sleep(100); }
            catch (UnauthorizedAccessException) when (attempt < 20) { Thread.Sleep(100); }
        }
    }

    private static async Task Settle(MainWindow window)
    {
        for (var pass = 0; pass < 3; pass++)
        {
            Dispatcher.UIThread.RunJobs();
            await window.PendingInspection;
            await window.PendingGraphReferences;
            await window.PendingGraphWorktrees;
            await window.PendingGraphColumn;
        }
    }

    private static WorktreeChoice[] Choices(MainWindow window) => Get<ListBox>(window, "RelatedWorktrees").Items.Cast<WorktreeChoice>().ToArray();

    private static async Task OpenFromHeader(MainWindow window)
    {
        Click(window, Get<Button>(window, "WorktreesButton"));
        await window.PendingInspection;
        Frame(window);
    }

    [AvaloniaTest]
    [TestCase("dark")]
    [TestCase("light")]
    public async Task TheHeaderOpensWorktreesWhereOneIsAddedLockedAndRemoved(string theme)
    {
        using var repo = new GitFixture();
        var suggested = repo.GitRoot + "-feature-login";
        var window = CreateWindow(theme, 1200, 760);
        try
        {
            window.Show();
            await window.OpenRepositoryAsync(repo.Root);
            Get<Button>(window, "WorktreesButton").IsEnabled.Test().BeTrue();
            await OpenFromHeader(window);
            var panel = Get<Control>(window, "WorktreesPanel");
            panel.IsVisible.Test().BeTrue();
            var origin = panel.TranslatePoint(default, window)!.Value;
            (origin.X >= 0 && origin.X + panel.Bounds.Width <= window.ClientSize.Width + 1).Test().BeTrue();
            Choices(window).Length.Test().Be(1);
            Get<TextBlock>(window, "WorktreeNotice").Text.Test().Be("Only this folder so far · New worktree adds another.");
            // The main worktree holds the repository: it is neither removed nor locked from here.
            Get<Button>(window, "RemoveWorktreeButton").IsEnabled.Test().BeFalse();
            Get<Button>(window, "LockWorktreeButton").IsEnabled.Test().BeFalse();

            // A new branch from this checkout, in a folder suggested beside the repository, without opening a tab.
            Click(window, Get<Button>(window, "NewWorktreeButton"));
            await window.PendingWorktrees;
            Get<Control>(window, "NewWorktreeForm").IsVisible.Test().BeTrue();
            Get<ListBox>(window, "RelatedWorktrees").IsVisible.Test().BeFalse();
            Get<TextBox>(window, "NewWorktreeBranchName").Text = "feature/login";
            Frame(window);
            Get<TextBox>(window, "NewWorktreeFolder").Text.Test().Be(suggested);
            Get<CheckBox>(window, "NewWorktreeOpenTab").IsChecked = false;
            Frame(window);
            SaveFrame(window, $"worktree-new-{theme}.png");
            Click(window, Get<Button>(window, "CreateWorktreeButton"));
            await window.PendingWorktrees;
            Frame(window);
            Directory.Exists(suggested).Test().BeTrue();
            repo.Git("-C", suggested, "symbolic-ref", "HEAD").Trim().Test().Be("refs/heads/feature/login");
            Get<Control>(window, "NewWorktreeForm").IsVisible.Test().BeFalse();
            Choices(window).Length.Test().Be(2);
            Get<TextBlock>(window, "WorktreeNotice").Text.Test().Be("Created " + Path.GetFileName(suggested) + " with branch feature/login.");
            var list = Get<ListBox>(window, "RelatedWorktrees");
            ((WorktreeChoice)list.SelectedItem!).Branch.Test().Be("feature/login");
            SaveFrame(window, $"worktree-list-{theme}.png");

            // Locked, it cannot be removed until it is unlocked.
            Click(window, Get<Button>(window, "LockWorktreeButton"));
            await window.PendingWorktrees;
            ((WorktreeChoice)list.SelectedItem!).Worktree.IsLocked.Test().BeTrue();
            Get<Button>(window, "RemoveWorktreeButton").IsEnabled.Test().BeFalse();
            Get<Button>(window, "LockWorktreeButton").Content.Test().Be("Unlock");
            Click(window, Get<Button>(window, "LockWorktreeButton"));
            await window.PendingWorktrees;
            ((WorktreeChoice)list.SelectedItem!).Worktree.IsLocked.Test().BeFalse();

            // Removing asks first, then deletes the folder and keeps the branch.
            Click(window, Get<Button>(window, "RemoveWorktreeButton"));
            Frame(window);
            var confirmation = Get<Control>(window, "RemoveWorktreeConfirmation");
            confirmation.IsVisible.Test().BeTrue();
            Directory.Exists(suggested).Test().BeTrue();
            SaveFrame(window, $"worktree-remove-{theme}.png");
            Click(window, Get<Button>(window, "ConfirmRemoveWorktreeButton"));
            await window.PendingWorktrees;
            Frame(window);
            Directory.Exists(suggested).Test().BeFalse();
            repo.Git("rev-parse", "--verify", "refs/heads/feature/login").Trim().Length.Test().BePositive();
            Choices(window).Length.Test().Be(1);
            confirmation.IsVisible.Test().BeFalse();
        }
        finally { window.Close(); Delete(suggested); }
    }

    [AvaloniaTest]
    [TestCase("dark")]
    [TestCase("light")]
    public async Task TheGraphMarksBranchesCheckedOutInAnotherWorktree(string theme)
    {
        using var repo = new GitFixture();
        var folder = repo.Root + "-review";
        repo.Write("notes.txt", "review\n");
        repo.Git("add", "notes.txt");
        repo.Git("-c", "commit.gpgSign=false", "-c", "core.hooksPath=", "commit", "-m", "docs: add review notes");
        repo.Git("branch", "spare");
        repo.Git("-c", "core.hooksPath=", "worktree", "add", "-b", "review", folder, "HEAD~1");
        var window = CreateWindow(theme, 1200, 760);
        try
        {
            window.Show();
            await window.OpenRepositoryAsync(repo.Root);
            // The graph is read after opening, then its references and the worktree list; let each finish.
            await Settle(window);
            Frame(window);
            var rows = Get<ListBox>(window, "GraphCommits").Items.Cast<Treesi.Desktop.Graph.GraphRow>().ToArray();
            var review = rows.SelectMany(row => row.Badges).Single(badge => badge.Name == "refs/heads/review");
            review.HasWorktree.Test().BeTrue();
            review.Description.Test().Contain("checked out in worktree");
            // The branch of this tab is the current one, not a worktree elsewhere; a branch nobody checked out has no mark.
            rows.SelectMany(row => row.Badges).Single(badge => badge.Name == "refs/heads/main").HasWorktree.Test().BeFalse();
            rows.SelectMany(row => row.Badges).Single(badge => badge.Name == "refs/heads/spare").HasWorktree.Test().BeFalse();

            var choices = Get<ListBox>(window, "GraphReferences").Items.OfType<Treesi.Desktop.Graph.GraphReferenceChoice>().ToArray();
            var choice = choices.Single(item => item.Reference.Name == "refs/heads/review");
            choice.HasWorktree.Test().BeTrue();
            choices.Single(item => item.Reference.Name == "refs/heads/main").HasWorktree.Test().BeFalse();
            SaveFrame(window, $"worktree-graph-{theme}.png");

            // Its pill opens that worktree in its own tab.
            choice.OpenWorktree!.Execute(null);
            await Settle(window);
            Frame(window);
            Get<TabStrip>(window, "RepositoryTabs").Items.Count.Test().Be(2);
            Get<TextBlock>(window, "RepositoryName").Text.Test().Be(Path.GetFileName(folder));
        }
        finally { window.Close(); Delete(folder); }
    }

    [AvaloniaTest]
    public async Task WorktreeMarksSurviveAWorktreeListThatLandsWhileRowsAreBuilt()
    {
        using var repo = new GitFixture();
        var folder = repo.Root + "-review";
        repo.Write("notes.txt", "review\n");
        repo.Git("add", "notes.txt");
        repo.Git("-c", "commit.gpgSign=false", "-c", "core.hooksPath=", "commit", "-m", "docs: add review notes");
        repo.Git("-c", "core.hooksPath=", "worktree", "add", "-b", "review", folder, "HEAD~1");
        var git = new GitInspector();
        var listing = new HeldWorktreeList(new WorktreeService(git));
        var built = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var publish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = new MainWindow(new InspectionService(git), null, new ThemeController(Avalonia.Application.Current!, new Preferences("dark")),
            revisions: new RevisionService(git), history: new HistoryService(git), graphs: new GraphService(git), worktrees: listing)
        { Width = 1200, Height = 760 };
        window.AfterGraphReferencesBuilt = () => { built.TrySetResult(); return publish.Task; };
        try
        {
            window.Show();
            await window.OpenRepositoryAsync(repo.Root);
            // The references are built from the map as it was, then the worktree list lands, then the rows are shown.
            await built.Task;
            listing.Release();
            await window.PendingGraphWorktrees;
            publish.SetResult();
            await Settle(window);
            Frame(window);
            var rows = Get<ListBox>(window, "GraphCommits").Items.Cast<Treesi.Desktop.Graph.GraphRow>().ToArray();
            rows.SelectMany(row => row.Badges).Single(badge => badge.Name == "refs/heads/review").HasWorktree.Test().BeTrue();
            Get<ListBox>(window, "GraphReferences").Items.OfType<Treesi.Desktop.Graph.GraphReferenceChoice>()
                .Single(item => item.Reference.Name == "refs/heads/review").HasWorktree.Test().BeTrue();
        }
        finally { publish.TrySetResult(); listing.Release(); window.Close(); Delete(folder); }
    }

    private sealed class Preferences(string theme) : IThemePreferenceStore { public string? Load() => theme; public bool Save(string themeId) => true; }

    // Answers the worktree list only once released, so a test chooses when it lands.
    private sealed class HeldWorktreeList(IWorktreeService inner) : IWorktreeService
    {
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Release() => _released.TrySetResult();
        public async Task<RepositoryWorktrees> ListAsync(string repository, CancellationToken cancellationToken = default)
        {
            await _released.Task.WaitAsync(cancellationToken);
            return await inner.ListAsync(repository, cancellationToken);
        }
    }

    [AvaloniaTest]
    public async Task AWorktreeForAnExistingBranchOpensInItsOwnTab()
    {
        using var repo = new GitFixture();
        repo.Git("branch", "topic");
        var folder = repo.GitRoot + "-topic";
        var window = CreateWindow("dark", 1200, 760);
        try
        {
            window.Show();
            await window.OpenRepositoryAsync(repo.Root);
            await OpenFromHeader(window);
            Click(window, Get<Button>(window, "NewWorktreeButton"));
            await window.PendingWorktrees;
            Get<TabStrip>(window, "NewWorktreeMode").SelectedIndex = 1;
            var picker = Get<SearchablePicker>(window, "NewWorktreeExistingBranch");
            // main is checked out here already, so only topic is offered.
            picker.ItemsSource!.Cast<RevisionOption>().Select(option => option.Value).Test().BeSequenceEqualTo(["topic"]);
            picker.Text = "topic";
            Frame(window);
            Get<TextBox>(window, "NewWorktreeFolder").Text.Test().Be(folder);
            Click(window, Get<Button>(window, "CreateWorktreeButton"));
            await window.PendingWorktrees;
            await Settle(window);
            Frame(window);
            Get<Control>(window, "WorktreesPanel").IsVisible.Test().BeFalse();
            Get<TabStrip>(window, "RepositoryTabs").Items.Count.Test().Be(2);
            Get<TextBlock>(window, "RepositoryName").Text.Test().Be(Path.GetFileName(folder));
        }
        finally { window.Close(); Delete(folder); }
    }
}
