using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Domain;
using Treesi.Git;

namespace Treesi.Tests;

[TestFixture]
public sealed class RepositoryWriteTests
{
    [Test]
    public async Task StageUnstageAndCommitAffectOnlyTheSelectedIndexAndPreserveOtherEdits()
    {
        using var fixture = new GitFixture();
        var git = new GitInspector();
        var writes = new RepositoryWriteService(git);
        var target = await Target(git, fixture);
        fixture.Write("[draft].txt", "review only this file\n");
        fixture.Write("sample.txt", "keep this edit unstaged\n");
        await writes.ChangeIndexAsync(target, "[draft].txt", IndexChange.Stage);
        fixture.Git("diff", "--cached", "--name-only").Trim().Test().Be("[draft].txt");
        await writes.ChangeIndexAsync(target, "[draft].txt", IndexChange.Unstage);
        fixture.Git("diff", "--cached", "--name-only").Trim().Test().Be("");
        File.ReadAllText(Path.Combine(fixture.Root, "[draft].txt")).Test().Be("review only this file\n");

        await writes.ChangeIndexAsync(target, "[draft].txt", IndexChange.Stage);
        var draft = await writes.ReadCommitDraftAsync(target);
        draft.StagedFileCount.Test().Be(1);
        await writes.CommitAsync(target, draft, "test: add the draft\n\nKeep the message body.", new("Local Test", "local@example.invalid"));
        fixture.Git("log", "-1", "--format=%ae%n%B").ReplaceLineEndings("\n").Trim().Test().Be("local@example.invalid\ntest: add the draft\n\nKeep the message body.");
        fixture.Git("diff", "--name-only").Trim().Test().Be("sample.txt");
        fixture.Git("show", "--format=", "--name-only", "HEAD").Trim().Test().Be("[draft].txt");
    }

    [Test]
    public async Task UnstageWorksBeforeTheFirstCommit()
    {
        using var fixture = new GitFixture(initialCommit: false);
        var git = new GitInspector();
        var writes = new RepositoryWriteService(git);
        var target = await Target(git, fixture);
        await writes.ChangeIndexAsync(target, "sample.txt", IndexChange.Stage);
        await writes.ChangeIndexAsync(target, "sample.txt", IndexChange.Unstage);
        fixture.Git("ls-files").Trim().Test().Be("");
        File.Exists(Path.Combine(fixture.Root, "sample.txt")).Test().BeTrue();
        await writes.ChangeIndexAsync(target, "sample.txt", IndexChange.Stage);
        await writes.CommitAsync(target, await writes.ReadCommitDraftAsync(target), "test: create the first commit");
        fixture.Git("log", "-1", "--format=%s").Trim().Test().Be("test: create the first commit");
    }

    [Test]
    public async Task BranchCreateAndSwitchAreExplicitAndPreserveConflictingEdits()
    {
        using var fixture = new GitFixture();
        var git = new GitInspector();
        var writes = new RepositoryWriteService(git);
        var main = await Target(git, fixture);
        await writes.ChangeBranchAsync(main, "review/change", BranchChange.Create);
        fixture.Git("branch", "--show-current").Trim().Test().Be("main");
        await writes.ChangeBranchAsync(main, "review/change", BranchChange.Switch);
        fixture.Git("branch", "--show-current").Trim().Test().Be("review/change");
        await Reject(() => writes.ChangeBranchAsync(main, "stale", BranchChange.Create), "repository_changed");
        var review = await Target(git, fixture);
        fixture.Write("sample.txt", "branch text\n");
        await writes.ChangeIndexAsync(review, "sample.txt", IndexChange.Stage);
        await writes.CommitAsync(review, await writes.ReadCommitDraftAsync(review), "test: update branch");
        fixture.Write("sample.txt", "unsaved to Git\n");
        await Reject(() => writes.ChangeBranchAsync(review, "main", BranchChange.Switch), "repository_changed");
        review = await Target(git, fixture);
        await Reject(() => writes.ChangeBranchAsync(review, "main", BranchChange.Switch), "git_write_failed");
        File.ReadAllText(Path.Combine(fixture.Root, "sample.txt")).Test().Be("unsaved to Git\n");
    }

    [Test]
    public async Task StaleDraftAndConfiguredHooksRefuseMutation()
    {
        using var fixture = new GitFixture();
        var git = new GitInspector();
        var writes = new RepositoryWriteService(git);
        var target = await Target(git, fixture);
        fixture.Write("one.txt", "one");
        fixture.Write("two.txt", "two");
        await writes.ChangeIndexAsync(target, "one.txt", IndexChange.Stage);
        var draft = await writes.ReadCommitDraftAsync(target);
        await writes.ChangeIndexAsync(target, "two.txt", IndexChange.Stage);
        await Reject(() => writes.CommitAsync(target, draft, "test: stale draft"), "index_changed");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "custom-hooks"));
        fixture.Write("custom-hooks/pre-commit", "#!/bin/sh\nexit 1\n");
        fixture.Git("config", "core.hooksPath", "custom-hooks");
        await Reject(() => writes.ReadCommitDraftAsync(target), "hooks_configured");
        fixture.Git("rev-parse", "HEAD").Trim().Test().Be(target.Revision);
    }

    private static async Task<RepositoryWriteTarget> Target(GitInspector git, GitFixture fixture)
    {
        var worktree = (await git.CatalogAsync(fixture.Root)).Targets.Single(item => item.WorktreeRoot is not null);
        return new(worktree.WorktreeRoot!, worktree.Branch, worktree.CommitId);
    }

    private static async Task Reject(Func<Task> action, string code)
    {
        string? actual = null;
        try { await action(); }
        catch (InspectionException exception) { actual = exception.Code; }
        actual.Test().Be(code);
    }
}
