using System.Security.Cryptography;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Domain;
using Treesi.Git;

namespace Treesi.Tests;

[TestFixture]
public sealed class WorktreeWriteTests
{
    private static WorktreeWriteService Writes() => new(new GitInspector());
    private static IWorktreeService Reads() => new WorktreeService(new GitInspector());

    // A folder beside the fixture, outside every worktree, removed with it.
    private static string Beside(GitFixture fixture, string name) => fixture.Root + "-" + name;

    private static void Delete(params string[] folders)
    {
        foreach (var folder in folders.Where(Directory.Exists))
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task Reject(Func<Task> action, string code)
    {
        string? actual = null;
        try { await action(); }
        catch (InspectionException exception) { actual = exception.Code; }
        actual.Test().Be(code);
    }

    private static bool Same(string left, string right) =>
        string.Equals(Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    [Test]
    public async Task AddingAWorktreeWritesOnlyIntoTheNewFolder()
    {
        using var fixture = new GitFixture();
        var fresh = Beside(fixture, "fresh"); var topic = Beside(fixture, "topic");
        try
        {
            // The folder the request comes from keeps its changes and its index untouched.
            fixture.Write("work.txt", "in progress\n");
            var index = SHA256.HashData(File.ReadAllBytes(Path.Combine(fixture.Root, ".git", "index")));
            var head = fixture.Git("rev-parse", "HEAD").Trim();

            await Writes().AddAsync(fixture.Root, new WorktreeAddition(fresh, "feature/fresh", CreateBranch: true));
            fixture.Git("rev-parse", "refs/heads/feature/fresh").Trim().Test().Be(head);
            fixture.Git("-C", fresh, "symbolic-ref", "HEAD").Trim().Test().Be("refs/heads/feature/fresh");

            fixture.Git("branch", "topic");
            await Writes().AddAsync(fixture.Root, new WorktreeAddition(topic, "topic", CreateBranch: false));
            var list = await Reads().ListAsync(fixture.Root);
            list.Items.Count.Test().Be(3);
            list.Items.Single(item => Same(item.Root, topic)).Branch.Test().Be("refs/heads/topic");

            File.ReadAllText(Path.Combine(fixture.Root, "work.txt")).Test().Be("in progress\n");
            SHA256.HashData(File.ReadAllBytes(Path.Combine(fixture.Root, ".git", "index"))).SequenceEqual(index).Test().BeTrue();
            fixture.Git("symbolic-ref", "HEAD").Trim().Test().Be("refs/heads/main");
        }
        finally { Delete(fresh, topic); }
    }

    [Test]
    public async Task AddingRefusesWhatGitWouldTangle()
    {
        using var fixture = new GitFixture();
        var taken = Beside(fixture, "taken"); var other = Beside(fixture, "other");
        try
        {
            // A branch already checked out, here or in another worktree.
            await Reject(() => Writes().AddAsync(fixture.Root, new WorktreeAddition(other, "main", false)), "branch_checked_out");
            await Reject(() => Writes().AddAsync(fixture.Root, new WorktreeAddition(other, "main", true)), "branch_exists");
            await Reject(() => Writes().AddAsync(fixture.Root, new WorktreeAddition(other, "missing", false)), "branch_unavailable");
            await Reject(() => Writes().AddAsync(fixture.Root, new WorktreeAddition(other, "bad..name", true)), "invalid_branch");
            // A folder inside the repository's own worktree, or one that already holds files.
            await Reject(() => Writes().AddAsync(fixture.Root, new WorktreeAddition(Path.Combine(fixture.Root, "nested"), "nested", true)), "invalid_worktree_path");
            Directory.CreateDirectory(taken); File.WriteAllText(Path.Combine(taken, "keep.txt"), "mine");
            await Reject(() => Writes().AddAsync(fixture.Root, new WorktreeAddition(taken, "taken", true)), "worktree_path_exists");
            File.ReadAllText(Path.Combine(taken, "keep.txt")).Test().Be("mine");
            await Reject(() => Writes().AddAsync(fixture.Root, new WorktreeAddition("relative", "x", true)), "invalid_worktree_path");

            // A checkout hook the person relies on is not skipped silently.
            File.WriteAllText(Path.Combine(fixture.Root, ".git", "hooks", "post-checkout"), "#!/bin/sh\nexit 0\n");
            await Reject(() => Writes().AddAsync(fixture.Root, new WorktreeAddition(other, "other", true)), "hooks_configured");
            Directory.Exists(other).Test().BeFalse();
            fixture.GitAllowingFailure("show-ref", "--verify", "refs/heads/other").Test().NotContain("refs/heads/other");
        }
        finally { Delete(taken, other); }
    }

    [Test]
    public async Task RemovingKeepsTheBranchAndRefusesAWorktreeWithChanges()
    {
        using var fixture = new GitFixture();
        var clean = Beside(fixture, "clean"); var dirty = Beside(fixture, "dirty");
        try
        {
            await Writes().AddAsync(fixture.Root, new WorktreeAddition(clean, "clean", true));
            await Writes().AddAsync(fixture.Root, new WorktreeAddition(dirty, "dirty", true));
            File.WriteAllText(Path.Combine(dirty, "draft.txt"), "unsaved work\n");

            await Writes().RemoveAsync(fixture.Root, clean);
            Directory.Exists(clean).Test().BeFalse();
            fixture.Git("rev-parse", "--verify", "refs/heads/clean").Trim().Length.Test().BePositive();

            await Reject(() => Writes().RemoveAsync(fixture.Root, dirty), "git_write_failed");
            File.ReadAllText(Path.Combine(dirty, "draft.txt")).Test().Be("unsaved work\n");
            // The main worktree holds the repository, and the worktree a request comes from cannot remove itself.
            await Reject(() => Writes().RemoveAsync(dirty, fixture.Root), "main_worktree");
            await Reject(() => Writes().RemoveAsync(dirty, dirty), "current_worktree");
            await Reject(() => Writes().RemoveAsync(fixture.Root, Beside(fixture, "unknown")), "worktree_unavailable");
        }
        finally { Delete(clean, dirty); }
    }

    [Test]
    public async Task LockingProtectsAWorktreeUntilItIsUnlocked()
    {
        using var fixture = new GitFixture();
        var linked = Beside(fixture, "linked");
        try
        {
            await Writes().AddAsync(fixture.Root, new WorktreeAddition(linked, "linked", true));
            await Writes().SetLockAsync(fixture.Root, linked, true);
            (await Reads().ListAsync(fixture.Root)).Items.Single(item => Same(item.Root, linked)).IsLocked.Test().BeTrue();
            await Reject(() => Writes().RemoveAsync(fixture.Root, linked), "worktree_locked");
            Directory.Exists(linked).Test().BeTrue();
            await Writes().SetLockAsync(fixture.Root, linked, false);
            (await Reads().ListAsync(fixture.Root)).Items.Single(item => Same(item.Root, linked)).IsLocked.Test().BeFalse();
            await Writes().RemoveAsync(fixture.Root, linked);
            Directory.Exists(linked).Test().BeFalse();
        }
        finally { Delete(linked); }
    }

    [Test]
    public async Task CleaningUpDropsOnlyRecordsWhoseFolderIsGone()
    {
        using var fixture = new GitFixture();
        var gone = Beside(fixture, "gone"); var kept = Beside(fixture, "kept");
        try
        {
            await Writes().AddAsync(fixture.Root, new WorktreeAddition(gone, "gone", true));
            await Writes().AddAsync(fixture.Root, new WorktreeAddition(kept, "kept", true));
            Delete(gone);
            (await Reads().ListAsync(fixture.Root)).Items.Single(item => Same(item.Root, gone)).IsPrunable.Test().BeTrue();
            await Reject(() => Writes().RemoveAsync(fixture.Root, gone), "worktree_missing");

            await Writes().PruneAsync(fixture.Root);
            var list = await Reads().ListAsync(fixture.Root);
            list.Items.Count.Test().Be(2);
            list.Items.Any(item => Same(item.Root, kept)).Test().BeTrue();
            fixture.Git("rev-parse", "--verify", "refs/heads/gone").Trim().Length.Test().BePositive();
        }
        finally { Delete(gone, kept); }
    }
}
