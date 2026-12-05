using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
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
public sealed class LocalGitWorkflowTests
{
    [AvaloniaTest]
    public async Task StageUnstageCommitAndBranchActionsWorkWithRealGit()
    {
        using var repo = new GitFixture();
        repo.Write("sample.txt", "keep this working edit\n");
        repo.Write("draft.txt", "include this file\n");
        var initial = repo.Git("rev-parse", "HEAD").Trim();
        var window = CreateWindow();
        try
        {
            await OpenRecent(window, repo);
            await SelectFile(window, "sample.txt");
            await Write(window, "StageFileButton");
            repo.Git("diff", "--cached", "--name-only").Trim().Test().Be("sample.txt");
            await Write(window, "UnstageFileButton");
            repo.Git("diff", "--cached", "--name-only").Trim().Test().Be("");
            File.ReadAllText(Path.Combine(repo.Root, "sample.txt")).Test().Be("keep this working edit\n");

            await SelectFile(window, "draft.txt");
            await Write(window, "StageFileButton");
            await Write(window, "OpenCommitButton");
            Get<TextBlock>(window, "CommitWriteSummary").Text!.Contains("1 staged file", StringComparison.Ordinal).Test().BeTrue();
            Get<TextBox>(window, "CommitWriteMessage").Text = "test: dismiss this draft";
            ModalTestActions.Dismiss(window);
            repo.Git("rev-parse", "HEAD").Trim().Test().Be(initial);

            await Write(window, "OpenCommitButton");
            Get<TextBox>(window, "CommitWriteMessage").Text = "test: commit the staged file";
            Get<TextBox>(window, "CommitWriteName").Text = "Treesi Workflow";
            Get<TextBox>(window, "CommitWriteEmail").Text = "workflow@example.invalid";
            await Write(window, "CreateCommitButton");
            repo.Git("log", "-1", "--format=%s").Trim().Test().Be("test: commit the staged file");
            repo.Git("log", "-1", "--format=%ae").Trim().Test().Be("workflow@example.invalid");
            repo.Git("show", "--format=", "--name-only", "HEAD").Trim().Test().Be("draft.txt");
            repo.Git("diff", "--name-only").Trim().Test().Be("sample.txt");

            Click(window, Get<Button>(window, "OpenBranchActionsButton"));
            Get<TextBox>(window, "CreateBranchName").Text = "review/workflow";
            await Write(window, "CreateLocalBranchButton");
            repo.Git("branch", "--show-current").Trim().Test().Be("main");
            repo.Git("rev-parse", "review/workflow").Trim().Test().Be(repo.Git("rev-parse", "HEAD").Trim());
            await SwitchBranch(window, "review/workflow");
            repo.Git("branch", "--show-current").Trim().Test().Be("review/workflow");
            Get<TextBlock>(window, "RecentLocationName").Text.Test().Be("review/workflow");
            File.ReadAllText(Path.Combine(repo.Root, "sample.txt")).Test().Be("keep this working edit\n");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task FirstCommitAndStaleIndexProtectionWorkFromTheCommitPanel()
    {
        using var repo = new GitFixture(initialCommit: false);
        repo.Write("extra.txt", "external staging\n");
        var window = CreateWindow();
        try
        {
            await OpenRecent(window, repo);
            await SelectFile(window, "sample.txt");
            await Write(window, "StageFileButton");
            await Write(window, "UnstageFileButton");
            repo.Git("ls-files").Trim().Test().Be("");
            await Write(window, "StageFileButton");
            await Write(window, "OpenCommitButton");
            Get<TextBox>(window, "CommitWriteMessage").Text = "test: first commit";
            repo.Git("add", "--", "extra.txt");
            await Write(window, "CreateCommitButton");
            Get<TextBlock>(window, "CommitWriteError").Text!.Contains("staging area changed", StringComparison.Ordinal).Test().BeTrue();
            repo.Git("for-each-ref", "--format=%(refname)", "refs/heads/").Trim().Test().Be("");
            ModalTestActions.Dismiss(window);
            await Write(window, "OpenCommitButton");
            Get<TextBlock>(window, "CommitWriteSummary").Text!.Contains("2 staged files", StringComparison.Ordinal).Test().BeTrue();
            Get<TextBox>(window, "CommitWriteMessage").Text = "test: initial reviewed commit";
            await Write(window, "CreateCommitButton");
            repo.Git("rev-list", "--count", "HEAD").Trim().Test().Be("1");
            repo.Git("log", "-1", "--format=%s").Trim().Test().Be("test: initial reviewed commit");
            repo.Git("status", "--porcelain").Trim().Test().Be("");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task BranchSwitchReportsOverlappingChangesAndRetainsTheWorkingFile()
    {
        using var repo = new GitFixture();
        repo.Git("switch", "-c", "review/conflict");
        repo.Write("sample.txt", "other branch\n");
        repo.Git("add", "--", "sample.txt");
        repo.Git("commit", "-m", "test: change the same file");
        repo.Git("switch", "main");
        repo.Write("sample.txt", "keep the local edit\n");
        var window = CreateWindow();
        try
        {
            await OpenRecent(window, repo);
            await SwitchBranch(window, "review/conflict");
            repo.Git("branch", "--show-current").Trim().Test().Be("main");
            Get<TextBlock>(window, "BranchWriteError").Text!.Contains("refused the branch switch", StringComparison.Ordinal).Test().BeTrue();
            File.ReadAllText(Path.Combine(repo.Root, "sample.txt")).Test().Be("keep the local edit\n");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task SyncPanelPullsAndPushesThroughTheConfiguredUpstream()
    {
        using var repo = new GitFixture();
        using var server = new GitFixture();
        using var contributor = new GitFixture();
        var remote = Path.Combine(server.Root, "origin.git").Replace('\\', '/');
        server.Git("init", "--bare", "--initial-branch=main", remote);
        repo.Git("remote", "add", "origin", remote);
        repo.Git("push", "--set-upstream", "origin", "main");
        contributor.Git("fetch", remote, "main");
        contributor.Git("reset", "--hard", "FETCH_HEAD");
        contributor.Write("incoming.txt", "from upstream\n");
        contributor.Git("add", "incoming.txt");
        contributor.Git("commit", "-m", "test: publish from upstream");
        contributor.Git("push", remote, "main");
        var initial = repo.Git("rev-parse", "HEAD").Trim();
        var incoming = contributor.Git("rev-parse", "HEAD").Trim();
        var window = CreateWindow(new GitInspector(allowLocalSyncForTests: true));
        try
        {
            await OpenRecent(window, repo);
            await Write(window, "OpenSyncButton");
            Get<TextBlock>(window, "SyncSummary").Text.Test().Be("main → origin/main");
            var token = Get<TextBox>(window, "SyncToken");
            token.IsUndoEnabled.Test().BeFalse();
            token.Text = "discard this token";
            ModalTestActions.Dismiss(window);
            (token.Text ?? "").Test().Be("");

            await Write(window, "OpenSyncButton");
            await Write(window, "FetchUpstreamButton");
            repo.Git("rev-parse", "refs/remotes/origin/main").Trim().Test().Be(incoming);
            repo.Git("rev-parse", "HEAD").Trim().Test().Be(initial);
            await Write(window, "OpenSyncButton");
            await ConfirmWrite(window, "PullUpstreamButton", "SyncConfirmation");
            repo.Git("rev-parse", "HEAD").Trim().Test().Be(incoming);
            File.ReadAllText(Path.Combine(repo.Root, "incoming.txt")).Trim().Test().Be("from upstream");

            repo.Write("outgoing.txt", "from Treesi\n");
            Click(window, Get<Button>(window, "RecentChangesButton"));
            await window.PendingInspection;
            await window.PendingRecentChanges;
            await SelectFile(window, "outgoing.txt");
            await Write(window, "StageFileButton");
            await Write(window, "OpenCommitButton");
            Get<TextBox>(window, "CommitWriteMessage").Text = "test: publish from Treesi";
            await Write(window, "CreateCommitButton");
            await Write(window, "OpenSyncButton");
            await Write(window, "PushUpstreamButton");
            server.Git("--git-dir=" + remote, "log", "-1", "--format=%s").Trim().Test().Be("test: publish from Treesi");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task StageAndUnstageASelectedBlockInTheDiffKeepOtherEdits()
    {
        using var repo = new GitFixture();
        repo.Git("config", "diff.noprefix", "true");
        var original = Enumerable.Range(1, 35).Select(line => $"Line {line}").ToArray();
        repo.Write("sample.txt", string.Join('\n', original) + "\n");
        repo.Git("add", "sample.txt");
        repo.Git("commit", "-m", "test: create two separated change regions");
        original[2] = "first change";
        original[29] = "second change";
        var edited = string.Join('\n', original) + "\n";
        repo.Write("sample.txt", edited);
        var window = CreateWindow(observe: false);
        try
        {
            await OpenRecent(window, repo);
            await SelectFile(window, "sample.txt");
            var block = Get<Button>(window, "ChangeBlockIndexButton");
            block.IsEnabled.Test().BeFalse();
            Click(window, Get<TabStripItem>(window, "SplitModeButton"));
            Click(window, Get<Button>(window, "NextBlockButton"));
            Click(window, Get<Button>(window, "NextBlockButton"));
            Get<TextBlock>(window, "BlockPosition").Text.Test().Be("Block 2 of 2");
            Get<Border>(window, "DiffSurface").Bounds.Height.Test().BeGreaterThan(300);
            await Write(window, "ChangeBlockIndexButton");
            var staged = repo.Git("diff", "--cached", "--", "sample.txt");
            staged.Contains("+second change", StringComparison.Ordinal).Test().BeTrue();
            staged.Contains("+first change", StringComparison.Ordinal).Test().BeFalse();
            repo.Git("diff", "--", "sample.txt").Contains("+first change", StringComparison.Ordinal).Test().BeTrue();

            var modes = Get<TabStrip>(window, "RecentDiffModes");
            Click(window, (TabStripItem)modes.Items[1]!);
            modes.SelectedIndex.Test().Be(1);
            await window.PendingInspection;
            Click(window, Get<TabStripItem>(window, "UnifiedModeButton"));
            Get<TabStrip>(window, "DiffModeSelector").SelectedIndex.Test().Be(0);
            block.Content!.ToString().Test().Be("Unstage block");
            await Write(window, "ChangeBlockIndexButton");
            repo.Git("diff", "--cached").Test().Be("");
            File.ReadAllText(Path.Combine(repo.Root, "sample.txt")).Test().Be(edited);

            Click(window, Get<Button>(window, "NextBlockButton"));
            original[2] = "changed after review";
            repo.Write("sample.txt", string.Join('\n', original) + "\n");
            await Write(window, "ChangeBlockIndexButton");
            Get<TextBlock>(window, "OperationStatus").Text!.Contains("The diff changed", StringComparison.Ordinal).Test().BeTrue();
            repo.Git("diff", "--cached").Test().Be("");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task BlockStagingStagesOnlyTheSelectedRun()
    {
        using var repo = new GitFixture();
        var original = Enumerable.Range(1, 40).Select(line => $"Line {line}").ToArray();
        repo.Write("sample.txt", string.Join('\n', original) + "\n");
        repo.Git("add", "sample.txt");
        repo.Git("commit", "-m", "test: create three change runs in two hunks");
        // Lines 3 and 7 are close enough for Git to keep them in one hunk; line 30 has its own.
        original[2] = "first change";
        original[6] = "second change";
        original[29] = "third change";
        repo.Write("sample.txt", string.Join('\n', original) + "\n");
        var window = CreateWindow(observe: false);
        try
        {
            await OpenRecent(window, repo);
            await SelectFile(window, "sample.txt");
            var position = Get<TextBlock>(window, "BlockPosition");
            position.Text.Test().Be("3 change blocks");
            var block = Get<Button>(window, "ChangeBlockIndexButton");
            block.IsVisible.Test().BeTrue();
            block.IsEnabled.Test().BeFalse();

            // The last run is a hunk of its own: staging it leaves the two runs of the first hunk.
            Click(window, Get<Button>(window, "PreviousBlockButton"));
            position.Text.Test().Be("Block 3 of 3");
            Get<TextEditor>(window, "DiffEditor").SelectedText.Test().Be("-Line 30");
            ToolTip.GetTip(block).Test().Be("Stage only this change block");
            block.Content.Test().Be("Stage block");
            AutomationProperties.GetName(block).Test().Be("Stage block");
            await Write(window, "ChangeBlockIndexButton");
            Get<TextBlock>(window, "OperationStatus").Text!.Contains("Change block staged.", StringComparison.Ordinal).Test().BeTrue();
            var staged = repo.Git("diff", "--cached", "--", "sample.txt");
            staged.Contains("+third change", StringComparison.Ordinal).Test().BeTrue();
            staged.Contains("+first change", StringComparison.Ordinal).Test().BeFalse();
            staged.Contains("+second change", StringComparison.Ordinal).Test().BeFalse();

            // The second run shares its hunk with the first, and only the selected run moves. Each edit is a removal followed
            // directly by an addition, which Treesi and the Git adapter both count as one run.
            position.Text.Test().Be("2 change blocks");
            // With two blocks in the only hunk and none selected, there is no single block to move yet.
            block.IsEnabled.Test().BeFalse();
            Click(window, Get<Button>(window, "NextBlockButton"));
            Click(window, Get<Button>(window, "NextBlockButton"));
            position.Text.Test().Be("Block 2 of 2");
            Get<TextEditor>(window, "DiffEditor").SelectedText.Test().Be("-Line 7");
            ToolTip.GetTip(block).Test().Be("Stage only this change block");
            block.Content.Test().Be("Stage block");
            AutomationProperties.GetName(block).Test().Be("Stage block");
            await Write(window, "ChangeBlockIndexButton");
            Get<TextBlock>(window, "OperationStatus").Text!.Contains("Change block staged.", StringComparison.Ordinal).Test().BeTrue();
            staged = repo.Git("diff", "--cached", "--", "sample.txt");
            staged.Contains("+first change", StringComparison.Ordinal).Test().BeFalse();
            staged.Contains("+second change", StringComparison.Ordinal).Test().BeTrue();
            var unstaged = repo.Git("diff", "--", "sample.txt");
            unstaged.Contains("+first change", StringComparison.Ordinal).Test().BeTrue();
            unstaged.Contains("+second change", StringComparison.Ordinal).Test().BeFalse();
            position.Text.Test().Be("1 change block");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task FullContextCountsChangeRuns()
    {
        using var repo = new GitFixture();
        var original = Enumerable.Range(1, 60).Select(line => $"Line {line}").ToArray();
        repo.Write("sample.txt", string.Join('\n', original) + "\n");
        repo.Git("add", "sample.txt");
        repo.Git("commit", "-m", "test: create four separated edits");
        foreach (var line in new[] { 5, 20, 35, 50 }) original[line - 1] = $"Edited {line}";
        repo.Write("sample.txt", string.Join('\n', original) + "\n");
        var window = CreateWindow(observe: false);
        try
        {
            await OpenRecent(window, repo);
            await SelectFile(window, "sample.txt");
            Click(window, Get<Button>(window, "DiffOptionsButton"));
            Get<CheckBox>(window, "FullContextToggle").IsChecked = true;
            Click(window, Get<Button>(window, "ApplyDiffOptionsButton"));
            await window.PendingInspection;
            var diff = Get<TextEditor>(window, "DiffEditor");
            diff.Text.Contains("Line 1\n", StringComparison.Ordinal).Test().BeTrue();
            var position = Get<TextBlock>(window, "BlockPosition");
            position.Text.Test().Be("4 change blocks");
            // The block staging needs Git's hunks, which full context merges into one, so it stays hidden here.
            Get<Button>(window, "ChangeBlockIndexButton").IsVisible.Test().BeFalse();

            // Reading the code: the keys go to the diff text, as when a person reviews it.
            diff.TextArea.Focus();
            PressAlt(window, Key.Down);
            position.Text.Test().Be("Block 1 of 4");
            diff.SelectedText.Test().Be("-Line 5");
            PressAlt(window, Key.Down); PressAlt(window, Key.Down); PressAlt(window, Key.Down);
            position.Text.Test().Be("Block 4 of 4");
            diff.SelectedText.Test().Be("-Line 50");
            PressAlt(window, Key.Down);
            position.Text.Test().Be("Block 1 of 4");
            PressAlt(window, Key.Up);
            position.Text.Test().Be("Block 4 of 4");
        }
        finally { window.Close(); }
    }

    private static void PressAlt(MainWindow window, Key key)
    {
        window.KeyPress(key, RawInputModifiers.Alt, PhysicalKey.None, null);
        window.KeyRelease(key, RawInputModifiers.Alt, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaTest]
    public async Task StashPanelSavesAndRestoresTheIndexWithoutRemovingTheEntry()
    {
        using var repo = new GitFixture();
        repo.Write("sample.txt", "staged version\n");
        repo.Git("add", "sample.txt");
        repo.Write("sample.txt", "working version\n");
        repo.Write("keep.txt", "leave untracked\n");
        var initial = repo.Git("rev-parse", "HEAD").Trim();
        var window = CreateWindow(observe: false, theme: "light");
        try
        {
            await OpenRecent(window, repo);
            await Write(window, "OpenStashButton");
            Get<Border>(window, "StashPanel").Classes.Contains("anchored-modal").Test().BeTrue();
            Get<TextBox>(window, "StashName").Text = "restore this work";
            ModalTestActions.Dismiss(window);
            repo.Git("stash", "list").Test().Be("");

            await Write(window, "OpenStashButton");
            Get<TextBox>(window, "StashName").Text = "restore this work";
            await ConfirmWrite(window, "SaveStashButton", "StashConfirmation");
            repo.Git("diff", "--cached").Test().Be("");
            repo.Git("diff").Test().Be("");
            var saved = repo.Git("rev-parse", "refs/stash").Trim();
            File.ReadAllText(Path.Combine(repo.Root, "keep.txt")).Test().Be("leave untracked\n");

            await Write(window, "OpenStashButton");
            ChoosePickerOption(window, "StashPicker", "restore this work");
            Get<Button>(window, "ApplyStashButton").IsEnabled.Test().BeFalse();
            Get<TextBlock>(window, "StashApplyHint").Text!.Contains("clean worktree", StringComparison.Ordinal).Test().BeTrue();
            ModalTestActions.Dismiss(window);
            File.Move(Path.Combine(repo.Root, "keep.txt"), Path.Combine(repo.Root, ".git", "keep.txt"));
            Click(window, Get<Button>(window, "RecentRefreshButton"));
            await window.PendingInspection;
            await window.PendingRecentChanges;

            await Write(window, "OpenStashButton");
            ChoosePickerOption(window, "StashPicker", "restore this work");
            await ConfirmWrite(window, "ApplyStashButton", "StashConfirmation");
            repo.Git("show", ":sample.txt").ReplaceLineEndings("\n").Test().Be("staged version\n");
            File.ReadAllText(Path.Combine(repo.Root, "sample.txt")).ReplaceLineEndings("\n").Test().Be("working version\n");
            repo.Git("rev-parse", "HEAD").Trim().Test().Be(initial);
            repo.Git("rev-parse", "refs/stash").Trim().Test().Be(saved);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task StashApplyProtectsIgnoredFilesAndKeepsTheSavedEntry()
    {
        using var repo = new GitFixture();
        repo.Write(".gitignore", "local.txt\n");
        repo.Git("add", ".gitignore");
        repo.Git("commit", "-m", "test: ignore the local file");
        repo.Write("local.txt", "saved version\n");
        repo.Git("add", "-f", "local.txt");
        var window = CreateWindow(observe: false);
        try
        {
            await OpenRecent(window, repo);
            await Write(window, "OpenStashButton");
            Get<TextBox>(window, "StashName").Text = "stash a staged addition";
            await ConfirmWrite(window, "SaveStashButton", "StashConfirmation");
            var saved = repo.Git("rev-parse", "refs/stash").Trim();
            File.Exists(Path.Combine(repo.Root, "local.txt")).Test().BeFalse();

            repo.Write("local.txt", "keep the ignored version\n");
            await Write(window, "OpenStashButton");
            ChoosePickerOption(window, "StashPicker", "stash a staged addition");
            await ConfirmWrite(window, "ApplyStashButton", "StashConfirmation");
            Get<TextBlock>(window, "StashError").Text!.Contains("would overlap", StringComparison.Ordinal).Test().BeTrue();
            File.ReadAllText(Path.Combine(repo.Root, "local.txt")).Test().Be("keep the ignored version\n");
            repo.Git("diff", "--cached").Test().Be("");
            repo.Git("rev-parse", "refs/stash").Trim().Test().Be(saved);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ConfigureTheFirstRemoteAndTrackAnExistingBranchFromTheSyncPanel()
    {
        using var repo = new GitFixture();
        using var server = new GitFixture();
        var remote = Path.Combine(server.Root, "first.git").Replace('\\', '/');
        server.Git("init", "--bare", remote);
        repo.Git("push", remote, "HEAD:refs/heads/release/candidate");
        var initial = repo.Git("rev-parse", "HEAD").Trim();
        var window = CreateWindow(new GitInspector(allowLocalSyncForTests: true), observe: false);
        try
        {
            await OpenRecent(window, repo);
            await Write(window, "OpenSyncButton");
            Get<TextBlock>(window, "SyncSummary").Text!.Contains("main has no upstream", StringComparison.Ordinal).Test().BeTrue();
            await ShowRemotes(window);
            Get<Border>(window, "RemoteSyncPanel").Classes.Contains("anchored-modal").Test().BeTrue();
            Get<TextBox>(window, "RemoteName").Text = "origin";
            Get<TextBox>(window, "RemoteAddress").Text = remote;
            await Write(window, "SaveRemoteButton");
            repo.Git("remote", "get-url", "origin").Trim().Test().Be(remote);
            repo.Git("for-each-ref", "--format=%(refname)", "refs/remotes/").Trim().Test().Be("");
            Get<SearchablePicker>(window, "SyncRemotePicker").Text.Test().Be("origin");

            ChoosePickerOption(window, "SyncBranchPicker", "missing", custom: true);
            await Write(window, "TrackRemoteBranchButton");
            Get<TextBlock>(window, "SyncError").Text!.Contains("Fetch failed", StringComparison.Ordinal).Test().BeTrue();
            repo.Git("for-each-ref", "--format=%(upstream)", "refs/heads/main").Trim().Test().Be("");

            ChoosePickerOption(window, "SyncBranchPicker", "release/candidate", custom: true);
            await Write(window, "TrackRemoteBranchButton");
            Get<TextBlock>(window, "SyncSummary").Text.Test().Be("main → origin/release/candidate");
            repo.Git("for-each-ref", "--format=%(upstream)", "refs/heads/main").Trim().Test().Be("refs/remotes/origin/release/candidate");
            repo.Git("rev-parse", "refs/remotes/origin/release/candidate").Trim().Test().Be(initial);
            repo.Git("rev-parse", "HEAD").Trim().Test().Be(initial);
            await ShowRemotes(window);
            ChoosePickerOption(window, "SyncBranchPicker", "candidate");
            Get<SearchablePicker>(window, "SyncBranchPicker").Text.Test().Be("release/candidate");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task RemoteEditorValidatesAddressesAndKeepsTheSeparatePushDestination()
    {
        using var repo = new GitFixture(initialCommit: false);
        repo.Git("remote", "add", "other", "https://example.invalid/other.git");
        var window = CreateWindow(observe: false, theme: "light");
        try
        {
            await OpenRecent(window, repo);
            await Write(window, "OpenSyncButton");
            Get<TextBlock>(window, "SyncSummary").Text!.Contains("branch with a commit", StringComparison.Ordinal).Test().BeTrue();
            await ShowRemotes(window);
            Click(window, Get<Button>(window, "NewRemoteButton"));
            Get<TextBox>(window, "RemoteName").Text = "origin";
            Get<TextBox>(window, "RemoteAddress").Text = "https://person:secret@example.invalid/project.git";
            await Write(window, "SaveRemoteButton");
            Get<TextBlock>(window, "SyncError").Text!.Contains("without embedded credentials", StringComparison.Ordinal).Test().BeTrue();
            repo.Git("remote").Trim().Test().Be("other");
            Get<TextBox>(window, "RemoteAddress").Text = "https://example.invalid/project.git";
            await Write(window, "SaveRemoteButton");
            ModalTestActions.Dismiss(window);
            repo.Git("remote", "set-url", "--push", "origin", "https://example.invalid/push.git");

            await Write(window, "OpenSyncButton");
            await ShowRemotes(window);
            ChoosePickerOption(window, "SyncRemotePicker", "other");
            Get<TextBox>(window, "RemoteAddress").Text.Test().Be("https://example.invalid/other.git");
            ChoosePickerOption(window, "SyncRemotePicker", "origin");
            Get<TextBox>(window, "RemoteAddress").Text.Test().Be("https://example.invalid/project.git");
            Get<TextBlock>(window, "RemoteNotice").Text!.Contains("https://example.invalid/push.git", StringComparison.Ordinal).Test().BeTrue();
            Get<TextBox>(window, "RemoteAddress").Text = "https://example.invalid/renamed.git";
            await Write(window, "SaveRemoteButton");
            repo.Git("remote", "get-url", "origin").Trim().Test().Be("https://example.invalid/renamed.git");
            repo.Git("remote", "get-url", "--push", "origin").Trim().Test().Be("https://example.invalid/push.git");
            repo.Git("remote", "get-url", "other").Trim().Test().Be("https://example.invalid/other.git");

            repo.Git("remote", "set-url", "origin", "https://example.invalid/external.git");
            Get<TextBox>(window, "RemoteAddress").Text = "https://example.invalid/stale-edit.git";
            await Write(window, "SaveRemoteButton");
            Get<TextBlock>(window, "SyncError").Text!.Contains("configuration changed", StringComparison.Ordinal).Test().BeTrue();
            repo.Git("remote", "get-url", "origin").Trim().Test().Be("https://example.invalid/external.git");
        }
        finally { window.Close(); }
    }

    private static async Task ShowRemotes(MainWindow window)
    {
        var tabs = Get<TabStrip>(window, "SyncTabs");
        Click(window, (TabStripItem)tabs.Items[1]!);
        tabs.SelectedIndex.Test().Be(1);
        await window.PendingWrite;
    }

    [AvaloniaTest]
    public async Task PublishCreatesOnlyTheChosenRemoteBranchAndSetsUpstream()
    {
        using var repo = new GitFixture();
        using var server = new GitFixture();
        var remote = CreatePublishRemote(repo, server, "origin");
        var backup = CreatePublishRemote(repo, server, "backup");
        repo.Git("switch", "-c", "review/new-branch");
        repo.Write("sample.txt", "included in the commit\n");
        repo.Git("add", "sample.txt");
        repo.Git("commit", "-m", "test: prepare a branch to publish");
        var head = repo.Git("rev-parse", "HEAD").Trim();
        repo.Write("sample.txt", "keep this working edit\n");
        var window = CreateWindow(new GitInspector(allowLocalSyncForTests: true), observe: false);
        try
        {
            await OpenRecent(window, repo);
            await Write(window, "OpenSyncButton");
            await ShowRemotes(window);
            ChoosePickerOption(window, "SyncRemotePicker", "origin");
            Get<TextBlock>(window, "RemotePublishDestination").Text.Test().Be("Create origin/review/new-branch");
            Get<TextBlock>(window, "RemotePublishAddress").Text.Test().Be(remote);
            ModalTestActions.Dismiss(window);
            server.Git("--git-dir=" + remote, "for-each-ref", "--format=%(refname)", "refs/heads/").Trim().Test().Be("");

            await Write(window, "OpenSyncButton");
            await ShowRemotes(window);
            ChoosePickerOption(window, "SyncRemotePicker", "origin");
            await Write(window, "PublishRemoteBranchButton");
            Get<TextBlock>(window, "SyncSummary").Text.Test().Be("review/new-branch → origin/review/new-branch");
            server.Git("--git-dir=" + remote, "rev-parse", "refs/heads/review/new-branch").Trim().Test().Be(head);
            server.Git("--git-dir=" + backup, "for-each-ref", "--format=%(refname)", "refs/heads/").Trim().Test().Be("");
            repo.Git("rev-parse", "refs/remotes/origin/review/new-branch").Trim().Test().Be(head);
            repo.Git("config", "--get", "branch.review/new-branch.remote").Trim().Test().Be("origin");
            File.ReadAllText(Path.Combine(repo.Root, "sample.txt")).Test().Be("keep this working edit\n");
            await ShowRemotes(window);
            Get<Button>(window, "PublishRemoteBranchButton").IsEffectivelyVisible.Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task PublishRefusesAnExistingRemoteBranchEvenWhenARegularPushWouldSucceed()
    {
        using var repo = new GitFixture();
        using var server = new GitFixture();
        var remote = CreatePublishRemote(repo, server, "origin");
        var original = repo.Git("rev-parse", "HEAD").Trim();
        repo.Git("push", remote, "HEAD:refs/heads/main");
        var window = CreateWindow(new GitInspector(allowLocalSyncForTests: true), observe: false, theme: "light");
        try
        {
            await OpenRecent(window, repo);
            await Write(window, "OpenSyncButton");
            await ShowRemotes(window);
            await Write(window, "PublishRemoteBranchButton");
            Get<TextBlock>(window, "SyncError").Text!.Contains("already exists", StringComparison.Ordinal).Test().BeTrue();
            repo.Git("for-each-ref", "--format=%(upstream)", "refs/heads/main").Trim().Test().Be("");
            ModalTestActions.Dismiss(window);

            repo.Git("commit", "--allow-empty", "-m", "test: advance the local branch");
            Click(window, Get<Button>(window, "RecentRefreshButton"));
            await window.PendingInspection;
            await window.PendingRecentChanges;
            await Write(window, "OpenSyncButton");
            await ShowRemotes(window);
            await Write(window, "PublishRemoteBranchButton");
            Get<TextBlock>(window, "SyncError").Text!.Contains("Could not publish a new branch", StringComparison.Ordinal).Test().BeTrue();
            server.Git("--git-dir=" + remote, "rev-parse", "refs/heads/main").Trim().Test().Be(original);
            repo.Git("for-each-ref", "--format=%(upstream)", "refs/heads/main").Trim().Test().Be("");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task PublishReportsWhenTheRemoteBranchExistsButTrackingCouldNotFinish()
    {
        using var repo = new GitFixture();
        using var server = new GitFixture();
        var remote = CreatePublishRemote(repo, server, "origin");
        server.Git("--git-dir=" + remote, "config", "uploadpack.hideRefs", "refs/heads/main");
        var initial = repo.Git("rev-parse", "HEAD").Trim();
        var window = CreateWindow(new GitInspector(allowLocalSyncForTests: true), observe: false);
        try
        {
            await OpenRecent(window, repo);
            await Write(window, "OpenSyncButton");
            await ShowRemotes(window);
            await Write(window, "PublishRemoteBranchButton");
            Get<TextBlock>(window, "SyncError").Text!.Contains("was published, but upstream setup did not finish", StringComparison.Ordinal).Test().BeTrue();
            server.Git("--git-dir=" + remote, "rev-parse", "refs/heads/main").Trim().Test().Be(initial);
            repo.Git("for-each-ref", "--format=%(upstream)", "refs/heads/main").Trim().Test().Be("");
            server.Git("--git-dir=" + remote, "config", "--unset", "uploadpack.hideRefs");
            ChoosePickerOption(window, "SyncBranchPicker", "main", custom: true);
            await Write(window, "TrackRemoteBranchButton");
            Get<TextBlock>(window, "SyncSummary").Text.Test().Be("main → origin/main");
        }
        finally { window.Close(); }
    }

    private static string CreatePublishRemote(GitFixture repo, GitFixture server, string name)
    {
        var path = Path.Combine(server.Root, name + ".git").Replace('\\', '/');
        server.Git("init", "--bare", "--initial-branch=main", path);
        repo.Git("remote", "add", name, path);
        return path;
    }

    [AvaloniaTest]
    public async Task PublishingOverHttpsValidatesTlsAndAuthenticatesThroughTheSyncPanel()
    {
        const string user = "test-user";
        const string token = "test-https-token";
        using var repo = new GitFixture();
        using var storage = new GitFixture();
        var remote = Path.Combine(storage.Root, "repo.git");
        storage.Git("init", "--bare", "--initial-branch=main", remote);
        await using var server = new AuthenticatedGitServer(storage.Root, user, token);
        await server.StartAsync();
        repo.Git("remote", "add", "origin", server.Address);

        var untrusted = CreateWindow(observe: false, theme: "light");
        try
        {
            await OpenRecent(untrusted, repo);
            await Write(untrusted, "OpenSyncButton");
            await ShowRemotes(untrusted);
            Get<TextBox>(untrusted, "SyncUser").Text = user;
            Get<TextBox>(untrusted, "SyncToken").Text = token;
            await Write(untrusted, "PublishRemoteBranchButton");
            Get<TextBlock>(untrusted, "SyncError").Text!.Contains("Could not publish", StringComparison.Ordinal).Test().BeTrue();
            server.AuthorizedRequests.Test().Be(0);
            server.RejectedRequests.Test().Be(0);
        }
        finally { untrusted.Close(); }

        var window = CreateWindow(new GitInspector(server.AuthorityPath, TimeSpan.FromSeconds(20)), observe: false, theme: "light");
        try
        {
            await OpenRecent(window, repo);
            await Write(window, "OpenSyncButton");
            await ShowRemotes(window);
            var denied = server.RejectedRequests;
            Get<TextBox>(window, "SyncUser").Text = user;
            Get<TextBox>(window, "SyncToken").Text = "denied-test-token";
            await Write(window, "PublishRemoteBranchButton");
            server.RejectedRequests.Test().BeGreaterThan(denied);
            (Get<TextBox>(window, "SyncToken").Text ?? "").Test().Be("");
            storage.Git("--git-dir=" + remote, "for-each-ref", "--format=%(refname)", "refs/heads/").Trim().Test().Be("");

            Get<TextBox>(window, "SyncUser").Text = user;
            Get<TextBox>(window, "SyncToken").Text = token;
            await Write(window, "PublishRemoteBranchButton");
            Get<TextBlock>(window, "SyncSummary").Text.Test().Be("main → origin/main");
            server.AuthorizedRequests.Test().BeGreaterThan(2);
            storage.Git("--git-dir=" + remote, "rev-parse", "refs/heads/main").Trim().Test().Be(repo.Git("rev-parse", "HEAD").Trim());
            repo.Git("config", "--local", "--list").Contains(token, StringComparison.Ordinal).Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ExternalLaunchDuringAWriteAsksToOpenTheFolderAgainLater()
    {
        using var repo = new GitFixture();
        repo.Write("sample.txt", "keep this working edit\n");
        var git = new GitInspector();
        var writer = new HeldWriter(git);
        var window = CreateWindow(git, observe: false, writer: writer);
        try
        {
            await OpenRecent(window, repo);
            await SelectFile(window, "sample.txt");
            Click(window, Get<Button>(window, "StageFileButton"));
            await writer.Entered.Task;
            var other = Path.Combine(Path.GetTempPath(), "other-repo");

            await window.OpenExternalAsync(new Treesi.Desktop.Launch.LaunchRequest(other));

            Get<TextBlock>(window, "OperationStatus").Text.Test().Be("Treesi is finishing a change. Open other-repo again in a moment.");
            writer.Release.SetResult();
            await window.PendingWrite;
            repo.Git("diff", "--cached", "--name-only").Trim().Test().Be("sample.txt");
        }
        finally { window.Close(); }
    }

    private static MainWindow CreateWindow(GitInspector? inspector = null, bool observe = true, string theme = "dark", IRepositoryWriter? writer = null)
    {
        var git = inspector ?? new GitInspector();
        return new MainWindow(new InspectionService(git), null, new ThemeController(Avalonia.Application.Current!, new Preferences(theme)),
            revisions: new RevisionService(git), history: new HistoryService(git), graphs: new GraphService(git), worktrees: new WorktreeService(git),
            comparisonHistory: new ComparisonHistoryService(git), recentChanges: git, activitySource: observe ? new FileSystemActivitySource() : null,
            repositoryFiles: git, writer: new RepositoryWriteService(writer ?? git, git), sync: new RepositorySyncService(git, git), merge: new RepositoryMergeService(git))
        { Width = 900, Height = 560 };
    }

    // Holds index changes until released, so a test can act while a write is running.
    private sealed class HeldWriter(IRepositoryWriter inner) : IRepositoryWriter
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IndexActions DescribeIndexActions(FileChange file) => inner.DescribeIndexActions(file);
        public async Task ChangeIndexAsync(RepositoryWriteTarget target, string path, IndexChange change, CancellationToken token)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(token);
            await inner.ChangeIndexAsync(target, path, change, token);
        }
        public Task<CommitDraft> ReadCommitDraftAsync(RepositoryWriteTarget target, CancellationToken token) => inner.ReadCommitDraftAsync(target, token);
        public Task CommitAsync(RepositoryWriteTarget target, CommitDraft draft, string message, CommitAuthor? author, CancellationToken token) =>
            inner.CommitAsync(target, draft, message, author, token);
        public Task ChangeBranchAsync(RepositoryWriteTarget target, string name, BranchChange change, CancellationToken token) =>
            inner.ChangeBranchAsync(target, name, change, token);
    }

    [AvaloniaTest]
    public async Task MergeConflictsUseTheMergeEditorAndBothResolutionActionsBeforeCommit()
    {
        using var repo = new GitFixture();
        repo.Write("second.txt", "base second\n");
        repo.Git("add", "second.txt");
        repo.Git("commit", "-m", "test: add the second conflict fixture");
        repo.Git("switch", "-c", "topic/merge");
        repo.Write("sample.txt", "incoming first\n");
        repo.Write("second.txt", "incoming second\n");
        repo.Git("commit", "-am", "test: change both files on the topic");
        var incoming = repo.Git("rev-parse", "HEAD").Trim();
        repo.Git("switch", "main");
        repo.Write("sample.txt", "current first\n");
        repo.Write("second.txt", "current second\n");
        repo.Git("commit", "-am", "test: change both files on main");
        var current = repo.Git("rev-parse", "HEAD").Trim();
        var window = CreateWindow(observe: false);
        try
        {
            await OpenRecent(window, repo);
            await PrepareMerge(window, "topic/merge");
            repo.Git("rev-parse", "HEAD").Trim().Test().Be(current);
            repo.Git("rev-parse", "MERGE_HEAD").Trim().Test().Be(incoming);
            await Write(window, "OpenMergeButton");
            Get<TextBlock>(window, "MergeSummary").Text!.Contains("2 unresolved", StringComparison.Ordinal).Test().BeTrue();
            Get<Button>(window, "CommitMergeButton").IsEnabled.Test().BeFalse();
            ModalTestActions.Dismiss(window);

            await SelectFile(window, "sample.txt");
            // The conflict opens in the three-pane merge editor: each side as its stage left it, the result in the middle.
            var merge = Get<MergeEditorView>(window, "MergeEditor");
            merge.IsEffectivelyVisible.Test().BeTrue();
            Get<AvaloniaEdit.TextEditor>(window, "DiffEditor").IsVisible.Test().BeFalse();
            Get<Control>(window, "SplitView").IsVisible.Test().BeFalse();
            (merge.CurrentSide.Text == "current first\n").Test().BeTrue();
            (merge.IncomingSide.Text == "incoming first\n").Test().BeTrue();
            merge.Session.UnresolvedConflicts.Test().Be(1);
            AutomationProperties.GetName(merge.FindControl<Control>("IncomingHeader")!).Test().Be("Incoming · topic/merge " + incoming[..7]);
            Get<TabStrip>(window, "RecentDiffModes").IsEffectivelyVisible.Test().BeFalse();
            Get<Border>(window, "DiffSurface").Bounds.Height.Test().BeGreaterThan(300);
            // Whole-file resolution is reached from the merge editor's toolbar, which takes Resolve's place in the header.
            Get<Button>(window, "ResolveConflictButton").IsVisible.Test().BeFalse();
            repo.Write("sample.txt", "edited during review\n");
            await ConfirmAccept(window, "AcceptIncomingButton");
            // The refusal shows as the editor's outside-change notice, whose Reload reads the file again.
            merge.FindControl<Control>("MergeOutsideNotice")!.IsVisible.Test().BeTrue();
            Get<Control>(window, "MergeWritePanel").IsVisible.Test().BeFalse();
            Get<TextBlock>(window, "OperationStatus").Text!.Contains("changed outside Treesi", StringComparison.Ordinal).Test().BeTrue();
            File.ReadAllText(Path.Combine(repo.Root, "sample.txt")).Test().Be("edited during review\n");
            Click(window, merge.FindControl<Button>("MergeReloadButton")!);
            await window.PendingInspection;
            merge.FindControl<Control>("MergeOutsideNotice")!.IsVisible.Test().BeFalse();
            await SelectFile(window, "sample.txt");
            await ConfirmAccept(window, "AcceptIncomingButton");
            repo.Git("show", ":sample.txt").ReplaceLineEndings("\n").Test().Be("incoming first\n");

            await SelectFile(window, "second.txt");
            await ConfirmAccept(window, "AcceptCurrentButton");
            repo.Git("show", ":second.txt").ReplaceLineEndings("\n").Test().Be("current second\n");
            repo.Git("ls-files", "-u").Test().Be("");
            await Write(window, "OpenMergeButton");
            repo.Write("sample.txt", "staged after review\n");
            repo.Git("add", "sample.txt");
            await Write(window, "CommitMergeButton");
            Get<TextBlock>(window, "MergeError").Text!.Contains("staging area changed", StringComparison.Ordinal).Test().BeTrue();
            repo.Git("rev-parse", "HEAD").Trim().Test().Be(current);
            ModalTestActions.Dismiss(window);
            repo.Write("sample.txt", "incoming first\n");
            repo.Git("add", "sample.txt");
            await Write(window, "OpenMergeButton");
            await Write(window, "CommitMergeButton");
            repo.Git("show", "-s", "--format=%P", "HEAD").Trim().Test().Be(current + " " + incoming);
            repo.Git("status", "--porcelain").Trim().Test().Be("");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task PreparedMergeCanBeReviewedAndAbortedWithAnExplicitConfirmation()
    {
        using var repo = new GitFixture();
        var current = repo.Git("rev-parse", "HEAD").Trim();
        repo.Git("switch", "-c", "topic/clean");
        repo.Write("added.txt", "incoming text\n");
        repo.Git("add", "added.txt");
        repo.Git("commit", "-m", "test: add a clean merge file");
        repo.Git("switch", "main");
        var window = CreateWindow(observe: false, theme: "light");
        try
        {
            await OpenRecent(window, repo);
            await Write(window, "OpenMergeButton");
            ChoosePickerOption(window, "MergeSourcePicker", "topic/clean");
            repo.Write("sample.txt", "unsaved merge precondition\n");
            await ConfirmWrite(window, "StartMergeButton", "MergeConfirmation");
            Get<TextBlock>(window, "MergeError").Text!.Contains("Commit or stash", StringComparison.Ordinal).Test().BeTrue();
            File.ReadAllText(Path.Combine(repo.Root, "sample.txt")).Test().Be("unsaved merge precondition\n");
            repo.Write("sample.txt", repo.Git("show", "HEAD:sample.txt").ReplaceLineEndings("\n"));
            await ConfirmWrite(window, "StartMergeButton", "MergeConfirmation");
            repo.Git("rev-parse", "HEAD").Trim().Test().Be(current);
            repo.Git("diff", "--cached", "--name-only").Trim().Test().Be("added.txt");
            await SelectFile(window, "added.txt");
            var editor = Get<AvaloniaEdit.TextEditor>(window, "DiffEditor");
            editor.Text.Contains("incoming text", StringComparison.Ordinal).Test().BeTrue();

            await Write(window, "OpenMergeButton");
            Get<TextBlock>(window, "MergeSummary").Text!.Contains("Ready to commit", StringComparison.Ordinal).Test().BeTrue();
            Click(window, Get<Button>(window, "RequestAbortMergeButton"));
            ModalTestActions.Dismiss(window);
            File.Exists(Path.Combine(repo.Root, "added.txt")).Test().BeTrue();

            await Write(window, "OpenMergeButton");
            repo.Write("sample.txt", "keep the new local edit\n");
            await ConfirmWrite(window, "RequestAbortMergeButton", "MergeConfirmation");
            Get<TextBlock>(window, "MergeError").Text!.Contains("Move unstaged edits", StringComparison.Ordinal).Test().BeTrue();
            File.ReadAllText(Path.Combine(repo.Root, "sample.txt")).Test().Be("keep the new local edit\n");
            repo.Write("sample.txt", repo.Git("show", "HEAD:sample.txt").ReplaceLineEndings("\n"));
            await ConfirmWrite(window, "RequestAbortMergeButton", "MergeConfirmation");
            File.Exists(Path.Combine(repo.Root, "added.txt")).Test().BeFalse();
            repo.Git("status", "--porcelain").Test().Be("");
            repo.Git("rev-parse", "HEAD").Trim().Test().Be(current);
        }
        finally { window.Close(); }
    }

    private static async Task PrepareMerge(MainWindow window, string source)
    {
        await Write(window, "OpenMergeButton");
        ChoosePickerOption(window, "MergeSourcePicker", source);
        await ConfirmWrite(window, "StartMergeButton", "MergeConfirmation");
    }

    private static async Task OpenRecent(MainWindow window, GitFixture repo)
    {
        window.Show();
        Get<CheckBox>(window, "ReduceMotionToggle").IsChecked = true;
        await window.OpenRepositoryAsync(repo.Root);
        Click(window, Get<Button>(window, "RecentChangesButton"));
        await window.PendingInspection;
        await window.PendingRecentChanges;
    }

    private static async Task SelectFile(MainWindow window, string path)
    {
        using (window.CaptureRenderedFrame()) { }
        var files = Get<FileTreeView>(window, "ChangedFiles");
        var file = files.FileItems.Single(item => item.Path == path);
        Click(window, files.TreeContainerFromItem(file)!);
        await window.PendingInspection;
        files.SelectedFile!.Path.Test().Be(path);
    }

    private static async Task SwitchBranch(MainWindow window, string name)
    {
        Click(window, Get<Button>(window, "OpenBranchActionsButton"));
        ChoosePickerOption(window, "SwitchBranchName", name);
        await ConfirmWrite(window, "SwitchLocalBranchButton", "BranchConfirmation");
    }

    private static void ChoosePickerOption(MainWindow window, string pickerName, string name, bool custom = false)
    {
        var picker = Get<SearchablePicker>(window, pickerName);
        using (window.CaptureRenderedFrame()) { }
        Click(window, picker.GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("picker-trigger")));
        using (window.CaptureRenderedFrame()) { }
        var popup = picker.GetVisualDescendants().OfType<Popup>().Single();
        var surface = popup.Child!;
        var root = TopLevel.GetTopLevel(surface)!;
        surface.GetVisualDescendants().OfType<TextBox>().Single().Text = name;
        Dispatcher.UIThread.RunJobs();
        using (root.CaptureRenderedFrame()) { }
        if (custom)
        {
            Click(root, surface.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Use entered branch")));
        }
        else
        {
            var choices = surface.GetVisualDescendants().OfType<ListBox>().Single();
            choices.Items.Count.Test().Be(1);
            Click(root, choices.ContainerFromIndex(0)!);
        }
    }

    private static async Task Write(MainWindow window, string name)
    {
        Click(window, Get<Button>(window, name));
        await window.PendingWrite;
    }

    // Accept current or Accept incoming in the merge editor's toolbar asks for the confirmation Resolve used to.
    private static async Task ConfirmAccept(MainWindow window, string button)
    {
        Click(window, Get<MergeEditorView>(window, "MergeEditor").FindControl<Button>(button)!);
        await window.PendingWrite;
        var pending = Get<WorkingTreeConfirmation>(window, "MergeWriteConfirmation");
        pending.IsPending.Test().BeTrue();
        Click(window, pending.FindControl<Button>("ConfirmButton")!);
        await window.PendingWrite;
    }

    private static async Task ConfirmWrite(MainWindow window, string button, string confirmation)
    {
        Click(window, Get<Button>(window, button));
        await window.PendingWrite;
        var pending = Get<WorkingTreeConfirmation>(window, confirmation);
        pending.IsPending.Test().BeTrue();
        Click(window, pending.FindControl<Button>("ConfirmButton")!);
        await window.PendingWrite;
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

    private sealed class Preferences(string theme) : IThemePreferenceStore
    {
        public string? Load() => theme;
        public bool Save(string themeId) => true;
    }
}
