using System.Diagnostics;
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

    // The same folder beside the fixture as Git spells it, for comparing with the paths Git lists.
    private static string RealBeside(GitFixture fixture, string name) => fixture.GitRoot + "-" + name;

    private static bool Same(string left, string right) =>
        string.Equals(Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    // A junction on Windows, which needs no privilege, and a symbolic link elsewhere.
    private static void Link(string link, string target)
    {
        if (!OperatingSystem.IsWindows()) { Directory.CreateSymbolicLink(link, target); return; }
        Run("cmd", "/c", "mklink", "/J", link, target);
        if (new DirectoryInfo(link).LinkTarget is null) throw new InvalidOperationException("Could not create a junction at " + link);
    }

    private static void Run(string program, params string[] args)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        output.GetAwaiter().GetResult();
        if (process.ExitCode != 0) throw new InvalidOperationException(program + " failed: " + error);
    }

    // Removes the links themselves, never what they point to.
    private static void Unlink(params string[] links)
    {
        foreach (var link in links)
            if (!OperatingSystem.IsWindows()) File.Delete(link);
            else if (Directory.Exists(link)) Directory.Delete(link);
    }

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
            list.Items.Single(item => Same(item.Root, RealBeside(fixture, "topic"))).Branch.Test().Be("refs/heads/topic");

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
            (await Reads().ListAsync(fixture.Root)).Items.Single(item => Same(item.Root, RealBeside(fixture, "linked"))).IsLocked.Test().BeTrue();
            await Reject(() => Writes().RemoveAsync(fixture.Root, linked), "worktree_locked");
            Directory.Exists(linked).Test().BeTrue();
            await Writes().SetLockAsync(fixture.Root, linked, false);
            (await Reads().ListAsync(fixture.Root)).Items.Single(item => Same(item.Root, RealBeside(fixture, "linked"))).IsLocked.Test().BeFalse();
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
            (await Reads().ListAsync(fixture.Root)).Items.Single(item => Same(item.Root, RealBeside(fixture, "gone"))).IsPrunable.Test().BeTrue();
            await Reject(() => Writes().RemoveAsync(fixture.Root, gone), "worktree_missing");

            await Writes().PruneAsync(fixture.Root);
            var list = await Reads().ListAsync(fixture.Root);
            list.Items.Count.Test().Be(2);
            list.Items.Any(item => Same(item.Root, RealBeside(fixture, "kept"))).Test().BeTrue();
            fixture.Git("rev-parse", "--verify", "refs/heads/gone").Trim().Length.Test().BePositive();
        }
        finally { Delete(gone, kept); }
    }

    [Test]
    public async Task AddingAWorktreeWorksThroughALinkedParent()
    {
        using var fixture = new GitFixture();
        // The repository and the chosen folder's parent are both reached through a link, as everything under /var is on macOS.
        var repository = Beside(fixture, "via-repo"); var parent = Beside(fixture, "parent"); var viaParent = Beside(fixture, "via-parent");
        Directory.CreateDirectory(parent);
        try
        {
            Link(repository, fixture.Root); Link(viaParent, parent);
            var folder = Path.Combine(viaParent, "linked"); var gone = Path.Combine(viaParent, "gone");
            var realFolder = Path.Combine(RealBeside(fixture, "parent"), "linked"); var realGone = Path.Combine(RealBeside(fixture, "parent"), "gone");

            await Writes().AddAsync(repository, new WorktreeAddition(folder, "linked", true));
            fixture.Git("-C", realFolder, "symbolic-ref", "HEAD").Trim().Test().Be("refs/heads/linked");
            (await Reads().ListAsync(repository)).Items.Count(item => Same(item.Root, realFolder)).Test().Be(1);

            // Each later request names the worktree through the link too.
            await Writes().SetLockAsync(repository, folder, true);
            (await Reads().ListAsync(repository)).Items.Single(item => Same(item.Root, realFolder)).IsLocked.Test().BeTrue();
            await Reject(() => Writes().RemoveAsync(repository, folder), "worktree_locked");
            await Writes().SetLockAsync(repository, folder, false);
            (await Reads().ListAsync(repository)).Items.Single(item => Same(item.Root, realFolder)).IsLocked.Test().BeFalse();
            await Reject(() => Writes().RemoveAsync(repository, repository), "main_worktree");
            await Writes().RemoveAsync(repository, folder);
            Directory.Exists(realFolder).Test().BeFalse();

            await Writes().AddAsync(repository, new WorktreeAddition(gone, "gone", true));
            Delete(realGone);
            await Reject(() => Writes().RemoveAsync(repository, gone), "worktree_missing");
            await Writes().PruneAsync(repository);
            (await Reads().ListAsync(repository)).Items.Count.Test().Be(1);
        }
        finally { Unlink(repository, viaParent); Delete(parent); }
    }

    [Test]
    public async Task AFolderInsideAWorktreeReachedThroughALinkIsStillRefused()
    {
        using var fixture = new GitFixture();
        var linked = Beside(fixture, "linked"); var toMain = Beside(fixture, "to-main"); var toLinked = Beside(fixture, "to-linked");
        try
        {
            await Writes().AddAsync(fixture.Root, new WorktreeAddition(linked, "linked", true));
            Link(toMain, fixture.Root); Link(toLinked, linked);
            // Spelled through a link, these folders are still inside the main worktree and inside the linked one.
            await Reject(() => Writes().AddAsync(fixture.Root, new WorktreeAddition(Path.Combine(toMain, "nested"), "nested", true)), "invalid_worktree_path");
            await Reject(() => Writes().AddAsync(fixture.Root, new WorktreeAddition(Path.Combine(toLinked, "deep", "nested"), "nested", true)), "invalid_worktree_path");
            Directory.Exists(Path.Combine(fixture.Root, "nested")).Test().BeFalse();
            Directory.Exists(Path.Combine(linked, "deep")).Test().BeFalse();
            fixture.GitAllowingFailure("show-ref", "--verify", "refs/heads/nested").Test().NotContain("refs/heads/nested");
        }
        finally { Unlink(toMain, toLinked); Delete(linked); }
    }

    [Test]
    public async Task AChosenFolderThatIsItselfALinkIsRefused()
    {
        using var fixture = new GitFixture();
        var inside = Path.Combine(fixture.Root, "empty"); var outside = Beside(fixture, "empty"); var missing = Beside(fixture, "missing");
        var intoMain = Beside(fixture, "into-main"); var elsewhere = Beside(fixture, "elsewhere"); var dangling = Beside(fixture, "dangling");
        Directory.CreateDirectory(inside); Directory.CreateDirectory(outside);
        try
        {
            Link(intoMain, inside); Link(elsewhere, outside); Link(dangling, missing);
            // Git would write through the link into its target: an empty folder inside the main worktree, anywhere else, or one it would create.
            await Reject(() => Writes().AddAsync(fixture.Root, new WorktreeAddition(intoMain, "into-main", true)), "unsupported_link");
            await Reject(() => Writes().AddAsync(fixture.Root, new WorktreeAddition(elsewhere, "elsewhere", true)), "unsupported_link");
            await Reject(() => Writes().AddAsync(fixture.Root, new WorktreeAddition(dangling, "dangling", true)), "unsupported_link");
            Directory.EnumerateFileSystemEntries(inside).Any().Test().BeFalse();
            Directory.EnumerateFileSystemEntries(outside).Any().Test().BeFalse();
            Path.Exists(missing).Test().BeFalse();
            (await Reads().ListAsync(fixture.Root)).Items.Count.Test().Be(1);
            fixture.Git("branch", "--list").Trim().Test().Be("* main");
        }
        finally { Unlink(intoMain, elsewhere, dangling); Delete(outside, missing); }
    }

    [Test]
    public void RelativeLinksResolveFromTheFolderHoldingThem()
    {
        using var fixture = new GitFixture();
        var deep = Path.Combine(fixture.Root, "real", "deep");
        var jump = Path.Combine(fixture.Root, "jump"); var hop = Path.Combine(deep, "hop"); var back = Path.Combine(fixture.Root, "back");
        Directory.CreateDirectory(Path.Combine(deep, "end"));
        try
        {
            try
            {
                // A relative target, a target that goes through another link, and a '..' right after a link.
                Directory.CreateSymbolicLink(jump, Path.Combine("real", "deep", "end"));
                Directory.CreateSymbolicLink(hop, Path.Combine("..", "..", "jump"));
                Directory.CreateSymbolicLink(back, Path.Combine("jump", ".."));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Assert.Ignore("Creating symbolic links on Windows needs Developer Mode or administrator rights: " + error.Message);
            }

            GitInspector.RealPath(Path.Combine(hop, "new", "leaf")).Test().Be(Path.Combine(fixture.GitRoot, "real", "deep", "end", "new", "leaf"));
            // Unix steps back from the link's target, while Windows joins the target to the link's folder as text. The
            // system itself finds the marker there.
            var stepped = OperatingSystem.IsWindows() ? fixture.GitRoot : Path.Combine(fixture.GitRoot, "real", "deep");
            File.WriteAllText(Path.Combine(stepped, "here.txt"), "");
            File.Exists(Path.Combine(back, "here.txt")).Test().BeTrue();
            GitInspector.RealPath(Path.Combine(back, "new")).Test().Be(Path.Combine(stepped, "new"));
        }
        // On Windows the last link points at the folder holding it, which a recursive cleanup would follow forever.
        finally { Unlink(back, hop, jump); }
    }

    [Test]
    public async Task ALinkThatCannotBeReadIsRefused()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Ignore("Only Windows lets a caller go through a link whose target it may not read.");
            return;
        }
        using var fixture = new GitFixture();
        var hidden = Beside(fixture, "hidden");
        var user = "*" + System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        try
        {
            Link(hidden, fixture.Root);
            Run("icacls", hidden, "/L", "/deny", user + ":(R)");
            // The target cannot be read, yet the system still goes through the link into the main worktree.
            Directory.Exists(Path.Combine(hidden, ".git")).Test().BeTrue();
            await Reject(() => Writes().AddAsync(fixture.Root, new WorktreeAddition(Path.Combine(hidden, "nested"), "nested", true)), "unsupported_link");
            Directory.Exists(Path.Combine(fixture.Root, "nested")).Test().BeFalse();
            fixture.Git("branch", "--list").Trim().Test().Be("* main");
        }
        finally
        {
            if (Directory.Exists(hidden)) { Run("icacls", hidden, "/L", "/remove:d", user); Unlink(hidden); }
        }
    }

    [Test]
    public void SteppingBackOutOfAMissingFolderStillResolvesTheLinkAfterIt()
    {
        using var fixture = new GitFixture();
        var folder = Beside(fixture, "links"); var main = Path.Combine(folder, "main"); var through = Path.Combine(folder, "through");
        Directory.CreateDirectory(folder);
        try
        {
            Link(main, fixture.Root);
            try { Directory.CreateSymbolicLink(through, Path.Combine("missing", "..", "main")); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Assert.Ignore("Creating symbolic links on Windows needs Developer Mode or administrator rights: " + error.Message);
            }

            GitInspector.RealPath(Path.Combine(through, "new")).Test().Be(Path.Combine(fixture.GitRoot, "new"));
        }
        finally { Unlink(through, main); Delete(folder); }
    }

    [Test]
    public async Task DevicePathsAreRefused()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Ignore("Device paths exist only on Windows.");
            return;
        }
        using var fixture = new GitFixture();
        var folder = Beside(fixture, "device");
        try
        {
            await Reject(() => Writes().AddAsync(fixture.Root, new WorktreeAddition(@"\\?\" + folder, "device", true)), "invalid_worktree_path");
            await Reject(() => Writes().AddAsync(fixture.Root, new WorktreeAddition(@"\\.\" + folder, "device", true)), "invalid_worktree_path");
            await Reject(() => Writes().AddAsync(fixture.Root, new WorktreeAddition(@"//?/" + folder, "device", true)), "invalid_worktree_path");
            Directory.Exists(folder).Test().BeFalse();
            fixture.Git("branch", "--list").Trim().Test().Be("* main");
        }
        finally { Delete(folder); }
    }

    // Under a name longer than any file system allows (255). Every system refuses to look it up at once, without waiting on a
    // network: Windows with an invalid-name error and Unix with ENAMETOOLONG, both plain I/O errors, as for an offline share
    // or a drive that is not ready. Neither says the folder is simply not there. Git sorts it before the fixture's siblings.
    private static readonly string TooLong = new('a', 300);

    private static string Unreachable(string parent, string name) => Path.Combine(parent, TooLong, name);

    [Test]
    public async Task AWorktreeOnAnUnreachablePathDoesNotBlockTheOthers()
    {
        using var fixture = new GitFixture();
        var away = Beside(fixture, "away"); var kept = Beside(fixture, "kept"); var fresh = Beside(fixture, "fresh");
        try
        {
            await Writes().AddAsync(fixture.Root, new WorktreeAddition(away, "away", true));
            await Writes().AddAsync(fixture.Root, new WorktreeAddition(kept, "kept", true));
            // Git's record now places the first linked worktree somewhere the system cannot reach. Git lists it before kept.
            var record = Directory.GetDirectories(Path.Combine(fixture.Root, ".git", "worktrees"))
                .Select(folder => Path.Combine(folder, "gitdir")).Single(file => File.ReadAllText(file).Contains("-away", StringComparison.Ordinal));
            var parent = Path.GetDirectoryName(fixture.GitRoot)!;
            File.WriteAllText(record, Path.Combine(Unreachable(parent, "away"), ".git").Replace('\\', '/') + "\n");
            var listed = (await Reads().ListAsync(fixture.Root)).Items;
            listed.Count.Test().Be(3);
            Same(listed[1].Root, Unreachable(parent, "away")).Test().BeTrue();

            await Writes().AddAsync(fixture.Root, new WorktreeAddition(fresh, "fresh", true));
            fixture.Git("-C", fresh, "symbolic-ref", "HEAD").Trim().Test().Be("refs/heads/fresh");
            await Writes().SetLockAsync(fixture.Root, kept, true);
            (await Reads().ListAsync(fixture.Root)).Items.Single(item => Same(item.Root, RealBeside(fixture, "kept"))).IsLocked.Test().BeTrue();
            await Writes().SetLockAsync(fixture.Root, kept, false);
            await Writes().RemoveAsync(fixture.Root, kept);
            Directory.Exists(kept).Test().BeFalse();
        }
        finally { Delete(away, kept, fresh); }
    }

    [Test]
    public async Task AnUnreachableChosenFolderIsRefusedClearly()
    {
        using var fixture = new GitFixture();
        await Reject(() => Writes().AddAsync(fixture.Root, new WorktreeAddition(Unreachable(Path.GetTempPath(), "lost"), "lost", true)), "invalid_worktree_path");
        fixture.Git("branch", "--list").Trim().Test().Be("* main");
    }

    [Test]
    public void ARegisteredRootThatCannotBeReachedIsKeptAsWritten()
    {
        var unreachable = Unreachable(Path.GetTempPath(), "away");
        var expected = Path.Join(GitInspector.RealPath(Path.GetTempPath()), TooLong, "away");
        GitInspector.RealPath(unreachable, tolerant: true).Test().Be(expected);
        string? code = null;
        try { GitInspector.RealPath(unreachable); }
        catch (IOException) { code = "io"; }
        code.Test().Be("io");
    }

    [Test]
    public async Task ALoopOfLinksIsRefused()
    {
        using var fixture = new GitFixture();
        var first = Beside(fixture, "first"); var second = Beside(fixture, "second");
        try
        {
            Link(first, second); Link(second, first);
            await Reject(() => Writes().AddAsync(fixture.Root, new WorktreeAddition(Path.Combine(first, "new"), "new", true)), "unsupported_link");
            await Reject(() => Writes().RemoveAsync(fixture.Root, Path.Combine(first, "new")), "unsupported_link");
            fixture.Git("branch", "--list").Trim().Test().Be("* main");
        }
        finally { Unlink(first, second); }
    }
}
