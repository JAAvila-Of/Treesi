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

    [Test]
    public async Task StagesOneBlockOfASharedHunk()
    {
        using var fixture = new GitFixture();
        // Git would print the blank line between the two changes without its context marker, which reads as neither
        // context nor change; Treesi asks for the marker so that blocks and the runs Git applies stay the same.
        fixture.Git("config", "diff.suppressBlankEmpty", "true");
        var git = new GitInspector();
        var lines = Numbered(10);
        lines[3] = "";
        Commit(fixture, Text(lines));
        // Lines 3 and 6 are close enough for Git to keep them in one hunk with three context lines.
        fixture.Write("sample.txt", Text(Edit(lines, (2, "first change"), (5, "second change"))));
        var diff = await Diff(git, fixture, Comparison.WorkingTree);
        diff.Hunks.Count.Test().Be(1);
        diff.Hunks[0].Lines.Any(line => line.Kind == DiffLineKind.Metadata).Test().BeFalse();

        await new RepositoryWriteService(git, git).ChangeBlockAsync(await Target(git, fixture), diff, 0, 1);

        var staged = fixture.Git("diff", "--cached", "--", "sample.txt");
        staged.Contains("+second change", StringComparison.Ordinal).Test().BeTrue();
        staged.Contains("+first change", StringComparison.Ordinal).Test().BeFalse();
        var unstaged = fixture.Git("diff", "--", "sample.txt");
        unstaged.Contains("+first change", StringComparison.Ordinal).Test().BeTrue();
        unstaged.Contains("+second change", StringComparison.Ordinal).Test().BeFalse();
        Exactly(fixture.Git("show", ":0:sample.txt"), Text(Edit(lines, (5, "second change"))));
    }

    [Test]
    public async Task UnstagesOneBlockOfASharedHunk()
    {
        using var fixture = new GitFixture();
        var git = new GitInspector();
        var lines = Numbered(10);
        Commit(fixture, Text(lines));
        fixture.Write("sample.txt", Text(Edit(lines, (2, "first change"), (5, "second change"))));
        fixture.Git("add", "--", "sample.txt");
        var diff = await Diff(git, fixture, Comparison.Staged);
        diff.Hunks.Count.Test().Be(1);

        await new RepositoryWriteService(git, git).ChangeBlockAsync(await Target(git, fixture), diff, 0, 0);

        Exactly(fixture.Git("show", ":0:sample.txt"), Text(Edit(lines, (5, "second change"))));
        var unstaged = fixture.Git("diff", "--", "sample.txt");
        unstaged.Contains("+first change", StringComparison.Ordinal).Test().BeTrue();
        unstaged.Contains("+second change", StringComparison.Ordinal).Test().BeFalse();
    }

    [Test]
    public async Task StagesOneBlockInACrlfFile()
    {
        using var fixture = new GitFixture();
        fixture.Git("config", "core.autocrlf", "true");
        var git = new GitInspector();
        var lines = Numbered(10);
        Commit(fixture, Text(lines, "\r\n"));
        Exactly(fixture.Git("show", ":0:sample.txt"), Text(lines));
        fixture.Write("sample.txt", Text(Edit(lines, (2, "first change"), (5, "second change")), "\r\n"));
        var diff = await Diff(git, fixture, Comparison.WorkingTree);
        diff.Hunks.Count.Test().Be(1);

        await new RepositoryWriteService(git, git).ChangeBlockAsync(await Target(git, fixture), diff, 0, 1);

        // Git stores the file with LF endings under core.autocrlf, and only the chosen change moves.
        Exactly(fixture.Git("show", ":0:sample.txt"), Text(Edit(lines, (5, "second change"))));
        Exactly(File.ReadAllText(Path.Combine(fixture.Root, "sample.txt")), Text(Edit(lines, (2, "first change"), (5, "second change")), "\r\n"));
    }

    [Test]
    public async Task PartialPatchKeepsNoNewlineMarkers()
    {
        using var fixture = new GitFixture();
        var git = new GitInspector();
        var writes = new RepositoryWriteService(git, git);
        var lines = Numbered(10);
        var original = string.Join('\n', lines);
        Commit(fixture, original);
        // The last line changes without a final newline, and another change sits two lines above it.
        fixture.Write("sample.txt", string.Join('\n', Edit(lines, (7, "upper change"), (9, "last change"))));
        var diff = await Diff(git, fixture, Comparison.WorkingTree);
        diff.Hunks.Count.Test().Be(1);
        diff.Patch.Contains("\\ No newline at end of file", StringComparison.Ordinal).Test().BeTrue();
        var target = await Target(git, fixture);

        await writes.ChangeBlockAsync(target, diff, 0, 0);
        Exactly(fixture.Git("show", ":0:sample.txt"), string.Join('\n', Edit(lines, (7, "upper change"))));

        fixture.Git("reset", "-q", "--", "sample.txt");
        await writes.ChangeBlockAsync(target, await Diff(git, fixture, Comparison.WorkingTree), 0, 1);
        Exactly(fixture.Git("show", ":0:sample.txt"), string.Join('\n', Edit(lines, (9, "last change"))));
    }

    [Test]
    public async Task UnstagesOneBlockWithANoNewlineMarker()
    {
        using var fixture = new GitFixture();
        var git = new GitInspector();
        var writes = new RepositoryWriteService(git, git);
        var lines = Numbered(10);
        Commit(fixture, string.Join('\n', lines));
        // The last line changes without a final newline, and another change sits two lines above it.
        fixture.Write("sample.txt", string.Join('\n', Edit(lines, (7, "upper change"), (9, "last change"))));
        fixture.Git("add", "--", "sample.txt");
        var diff = await Diff(git, fixture, Comparison.Staged);
        diff.Hunks.Count.Test().Be(1);
        diff.Patch.Contains("\\ No newline at end of file", StringComparison.Ordinal).Test().BeTrue();
        var target = await Target(git, fixture);

        await writes.ChangeBlockAsync(target, diff, 0, 0);
        Exactly(fixture.Git("show", ":0:sample.txt"), string.Join('\n', Edit(lines, (9, "last change"))));

        fixture.Git("add", "--", "sample.txt");
        await writes.ChangeBlockAsync(target, await Diff(git, fixture, Comparison.Staged), 0, 1);
        Exactly(fixture.Git("show", ":0:sample.txt"), string.Join('\n', Edit(lines, (7, "upper change"))));
    }

    [Test]
    public async Task StagesOneBlockOfACrlfFileStoredWithCrlf()
    {
        using var fixture = new GitFixture();
        // Without autocrlf and with the file marked as not text, Git keeps the carriage returns in the index.
        fixture.Git("config", "core.autocrlf", "false");
        fixture.Write(".gitattributes", "* -text\n");
        var git = new GitInspector();
        var lines = Numbered(10);
        Commit(fixture, Text(lines, "\r\n"));
        Exactly(fixture.Git("show", ":0:sample.txt"), Text(lines, "\r\n"));
        fixture.Write("sample.txt", Text(Edit(lines, (2, "first change"), (5, "second change")), "\r\n"));
        var diff = await Diff(git, fixture, Comparison.WorkingTree);
        diff.Hunks.Count.Test().Be(1);

        await new RepositoryWriteService(git, git).ChangeBlockAsync(await Target(git, fixture), diff, 0, 1);

        Exactly(fixture.Git("show", ":0:sample.txt"), Text(Edit(lines, (5, "second change")), "\r\n"));
    }

    [Test]
    public async Task PartialPatchRejectsAnOutOfRangeRunWithInvalidBlock()
    {
        using var fixture = new GitFixture();
        var git = new GitInspector();
        var lines = Numbered(10);
        Commit(fixture, Text(lines));
        fixture.Write("sample.txt", Text(Edit(lines, (2, "first change"), (5, "second change"))));
        var diff = await Diff(git, fixture, Comparison.WorkingTree);
        diff.Hunks.Count.Test().Be(1);

        await Reject(() => Task.Run(() => PartialPatch.Select(diff.Patch, 0, 2, false)), "invalid_block");
        await Reject(() => Task.Run(() => PartialPatch.Select(diff.Patch, 0, -1, false)), "invalid_block");
    }

    [Test]
    public async Task RejectsAChangeOutsideTheHunk()
    {
        using var fixture = new GitFixture();
        var git = new GitInspector();
        var lines = Numbered(10);
        Commit(fixture, Text(lines));
        fixture.Write("sample.txt", Text(Edit(lines, (2, "first change"), (5, "second change"))));
        var diff = await Diff(git, fixture, Comparison.WorkingTree);
        var writes = new RepositoryWriteService(git, git);
        var target = await Target(git, fixture);

        await Reject(() => writes.ChangeBlockAsync(target, diff, 0, 2), "invalid_block");
        await Reject(() => writes.ChangeBlockAsync(target, diff, 0, -1), "invalid_block");
        fixture.Git("diff", "--cached").Test().Be("");
    }

    [Test]
    public async Task RefusesABlockWhenALineHoldsALoneCarriageReturn()
    {
        using var fixture = new GitFixture();
        var git = new GitInspector();
        var lines = Numbered(10);
        // Treesi's parser ends a line at a lone carriage return and Git does not, so their runs could differ.
        lines[3] = "keep\r  this";
        Commit(fixture, Text(lines));
        fixture.Write("sample.txt", Text(Edit(lines, (2, "first change"), (5, "second change"))));
        var diff = await Diff(git, fixture, Comparison.WorkingTree);
        diff.Hunks.Count.Test().Be(1);
        var target = await Target(git, fixture);

        await Reject(() => new RepositoryWriteService(git, git).ChangeBlockAsync(target, diff, 0, 1), "block_unavailable");

        fixture.Git("diff", "--cached").Test().Be("");
        Exactly(fixture.Git("show", ":0:sample.txt"), Text(lines));
    }

    private static string[] Numbered(int count) => Enumerable.Range(1, count).Select(line => $"Line {line}").ToArray();

    private static string[] Edit(string[] lines, params (int Index, string Text)[] changes)
    {
        var edited = lines.ToArray();
        foreach (var (index, text) in changes) edited[index] = text;
        return edited;
    }

    private static string Text(string[] lines, string newline = "\n") => string.Join(newline, lines) + newline;

    private static void Commit(GitFixture fixture, string text)
    {
        fixture.Write("sample.txt", text);
        fixture.Git("add", "--", "sample.txt");
        fixture.Git("-c", "commit.gpgSign=false", "-c", "core.hooksPath=", "commit", "-m", "test: replace the sample");
    }

    private static Task<FileDiff> Diff(GitInspector git, GitFixture fixture, Comparison comparison) =>
        new InspectionService(git).DiffAsync(fixture.Root, "sample.txt", comparison);

    // FluentOperations compares strings regardless of newline style, so line endings are checked ordinally.
    private static void Exactly(string actual, string expected)
    {
        actual.Replace("\r", "\\r", StringComparison.Ordinal).Test().Be(expected.Replace("\r", "\\r", StringComparison.Ordinal));
        string.Equals(actual, expected, StringComparison.Ordinal).Test().BeTrue();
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
