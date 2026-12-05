using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Domain;
using Treesi.Git;

namespace Treesi.Tests;

[TestFixture]
public sealed class RecentChangesTests
{
    [Test]
    public async Task RecentSnapshotCarriesTheOperationState()
    {
        using var fixture = new GitFixture();
        fixture.Git("checkout", "-b", "topic"); fixture.Write("sample.txt", "first\ntopic\nlast\n");
        fixture.Git("-c", "commit.gpgSign=false", "-c", "core.hooksPath=", "commit", "-a", "-m", "test: topic edit");
        fixture.Git("checkout", "main"); fixture.Write("sample.txt", "first\nmain\nlast\n");
        fixture.Git("-c", "commit.gpgSign=false", "-c", "core.hooksPath=", "commit", "-a", "-m", "test: main edit");
        fixture.GitAllowingFailure("-c", "commit.gpgSign=false", "-c", "core.hooksPath=", "merge", "topic");
        var git = new GitInspector(); var target = (await git.CatalogAsync(fixture.Root)).Targets.Single(item => item.Branch == "refs/heads/main");
        (await git.ChangesAsync(target, null, null)).Operation.Test().Be(new RepositoryOperationState(RepositoryOperationKind.Merge, 1) { HadConflicts = true });
    }

    [Test]
    public async Task RecentSnapshotCountsConflictBlocks()
    {
        using var fixture = ConflictPlayground.Create();
        var git = new GitInspector(); var target = (await git.CatalogAsync(fixture.Root)).Targets.Single(item => item.Branch == "refs/heads/main");
        var snapshot = await git.ChangesAsync(target, null, null);
        int Blocks(RepositorySnapshot from, string path) => from.Files.Single(file => file.Path == path).ConflictBlocks;
        Blocks(snapshot, "src/Orders.cs").Test().Be(3);
        Blocks(snapshot, "README.md").Test().Be(1);
        Blocks(snapshot, "config/settings.json").Test().Be(1);
        // Only conflicted files are read; merged and added files report none.
        Blocks(snapshot, "src/Util.cs").Test().Be(0);
        Blocks(snapshot, "docs/pricing.md").Test().Be(0);
        // A full inspection counts the same way.
        (await git.InspectAsync(fixture.Root)).Files.Single(file => file.Path == "src/Orders.cs").ConflictBlocks.Test().Be(3);

        // A change reported for one file counts it again: one block resolved by hand, and a marker line that is not a
        // conflict start (eight '<' or no space) is left out. Other files keep their counts.
        var orders = Path.Combine(fixture.Root, "src", "Orders.cs");
        var text = File.ReadAllText(orders);
        var first = text.IndexOf("<<<<<<< ", StringComparison.Ordinal);
        var end = text.IndexOf(">>>>>>> ", first, StringComparison.Ordinal);
        end = text.IndexOf('\n', end) + 1;
        File.WriteAllText(orders, text[..first] + "<<<<<<<< not a marker\n<<<<<<<x\n" + text[end..]);
        var edited = await git.ChangesAsync(target, snapshot, new(target.Id, ["src/Orders.cs"]));
        Blocks(edited, "src/Orders.cs").Test().Be(2);
        Blocks(edited, "README.md").Test().Be(1);

        // A marker at the end of the file without a line break still counts; CRLF lines count too.
        fixture.Write("README.md", "start\r\n<<<<<<< HEAD\r\nmine\r\n=======\r\ntheirs\r\n>>>>>>> topic\r\n<<<<<<<");
        Blocks(await git.ChangesAsync(target, edited, new(target.Id, ["README.md"])), "README.md").Test().Be(2);

        // Larger than 2 MiB: not read, so the count is unknown.
        File.WriteAllText(orders, text + new string('x', 2 * 1024 * 1024));
        Blocks(await git.ChangesAsync(target, edited, new(target.Id, ["src/Orders.cs"])), "src/Orders.cs").Test().Be(0);
    }

    [Test]
    public async Task ConflictBlocksAreCountedOffTheCallerThreadWithinABudget()
    {
        using var fixture = ConflictPlayground.Create();
        var readme = new FileInfo(Path.Combine(fixture.Root, "README.md")).Length;
        var settings = new FileInfo(Path.Combine(fixture.Root, "config", "settings.json")).Length;
        var reads = new System.Collections.Concurrent.ConcurrentQueue<(string Path, int Thread, SynchronizationContext? Context)>();
        var git = new GitInspector
        {
            ConflictCountObserver = path => reads.Enqueue((path, Environment.CurrentManagedThreadId, SynchronizationContext.Current)),
            // Room for README.md and settings.json only: Orders.cs, listed last, is left out.
            ConflictCountBudget = readme + settings,
        };
        var target = (await git.CatalogAsync(fixture.Root)).Targets.Single(item => item.Branch == "refs/heads/main");

        // The caller stands for the UI thread: one thread with its own synchronization context.
        using var caller = new SingleThreadContext();
        var snapshot = await caller.Run(() => git.ChangesAsync(target, null, null));

        // The budget is spent after the second file, so Orders.cs is not even opened.
        reads.Select(read => read.Path).Test().BeSequenceEqualTo(["README.md", "config/settings.json"]);
        reads.All(read => read.Thread != caller.ThreadId && read.Context is null).Test().BeTrue();
        int Blocks(string path) => snapshot.Files.Single(file => file.Path == path).ConflictBlocks;
        Blocks("README.md").Test().Be(1);
        Blocks("config/settings.json").Test().Be(1);
        Blocks("src/Orders.cs").Test().Be(0);

        // A budget spent on a file that did not fit stops the counting: nothing after it is read.
        reads.Clear();
        git.ConflictCountBudget = readme - 1;
        snapshot = await caller.Run(() => git.ChangesAsync(target, null, null));
        reads.Select(read => read.Path).Test().BeSequenceEqualTo(["README.md"]);
        snapshot.Files.Where(file => file.IsConflicted).All(file => file.ConflictBlocks == 0).Test().BeTrue();
    }

    [Test]
    public void ConflictStartsAreFoundAcrossReadPieces()
    {
        var text = System.Text.Encoding.UTF8.GetBytes(
            "<<<<<<< HEAD\nmine\n=======\ntheirs\n>>>>>>> topic\r\n<<<<<<<\r\n<<<<<<<< eight\n<<<<<<<x\n <<<<<<< indented\n<<<<<<<\n<<<<<<<");
        GitInspector.CountConflictStarts(text).Test().Be(4);
        foreach (var piece in new[] { 1, 2, 3, 7, 8, 64 })
        {
            var counter = new GitInspector.ConflictStartCounter();
            for (var start = 0; start < text.Length; start += piece) counter.Add(text.AsSpan(start, Math.Min(piece, text.Length - start)));
            counter.Complete().Test().Be(4);
        }
        GitInspector.CountConflictStarts([]).Test().Be(0);
        GitInspector.CountConflictStarts("<<<<<<<\r"u8).Test().Be(1);
    }

    // Runs work on one dedicated thread that posts every continuation back to itself, like a UI dispatcher.
    private sealed class SingleThreadContext : SynchronizationContext, IDisposable
    {
        private readonly System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = [];
        private readonly Thread _thread;

        public SingleThreadContext()
        {
            _thread = new Thread(() =>
            {
                SetSynchronizationContext(this);
                foreach (var (callback, state) in _queue.GetConsumingEnumerable()) callback(state);
            })
            { IsBackground = true };
            _thread.Start();
        }

        public int ThreadId => _thread.ManagedThreadId;

        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

        public Task<T> Run<T>(Func<Task<T>> work)
        {
            var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(async _ =>
            {
                try { done.SetResult(await work()); }
                catch (Exception error) { done.SetException(error); }
            }, null);
            return done.Task;
        }

        public void Dispose() => _queue.CompleteAdding();
    }

    [TestCase(false), TestCase(true)]
    public async Task CatalogAndDeltasSeparateWorktreesAndRetainOtherChangedPaths(bool sha256)
    {
        using var fixture = new GitFixture(sha256); using var holder = new GitFixture(); var linked = Path.Combine(holder.Root, "worktree");
        fixture.Git("branch", "inactive"); fixture.Git("worktree", "add", "-b", "linked", linked);
        var git = new GitInspector(); var catalog = await git.CatalogAsync(fixture.Root);
        catalog.Targets.Count.Test().Be(3);
        var main = catalog.Targets.Single(target => target.Branch == "refs/heads/main");
        var other = catalog.Targets.Single(target => target.Branch == "refs/heads/linked");
        catalog.Targets.Single(target => target.Branch == "refs/heads/inactive").WorktreeRoot.Test().BeNull();
        other.GitDirectory!.Contains("worktrees", StringComparison.Ordinal).Test().BeTrue();
        var initial = await git.ChangesAsync(main, null, null);
        fixture.Write("sample.txt", "first\nchanged\nlast\n"); fixture.Write("new.txt", "new");
        var full = await git.ChangesAsync(main, initial, new(main.Id, [], Resync: true)); full.Files.Count.Test().Be(2);
        fixture.Git("add", "new.txt");
        var staged = await git.ChangesAsync(main, full, new(main.Id, ["new.txt"]));
        staged.Files.Single(file => file.Path == "new.txt").IndexStatus.Test().Be("A");
        staged.Files.Any(file => file.Path == "sample.txt").Test().BeTrue();
        fixture.Write("sample.txt", "first\nchanged again\nlast\n");
        var indexPath = Path.Combine(main.GitDirectory!, "index"); var before = File.ReadAllBytes(indexPath);
        var next = await git.ChangesAsync(main, staged, new(main.Id, ["sample.txt"]));
        var diff = await git.DiffAsync(next, "sample.txt", Comparison.WorkingTree, DiffOptions.Default);
        diff.Patch.Contains("+changed again", StringComparison.Ordinal).Test().BeTrue();
        File.ReadAllBytes(indexPath).SequenceEqual(before).Test().BeTrue();
        (await git.ChangesAsync(other, null, null)).Files.Count.Test().Be(0);
        fixture.Git("checkout", "--", "sample.txt");
        var reverted = await git.ChangesAsync(main, next, new(main.Id, ["sample.txt"]));
        reverted.Files.Count.Test().Be(1); reverted.Files.Single().Path.Test().Be("new.txt");
    }

    [Test]
    public async Task RealFileEventsIncludeAtomicReplacementAndIgnoreRepositoryObjects()
    {
        using var fixture = new GitFixture(); var git = new GitInspector();
        var target = (await git.CatalogAsync(fixture.Root)).Targets.Single();
        var received = new TaskCompletionSource<RepositoryActivity>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = new FileSystemActivitySource().Subscribe(target, activity =>
        { if (activity.Paths.Contains("sample.txt")) received.TrySetResult(activity); });
        fixture.Write("replacement.tmp", "first\nreplacement\nlast\n");
        File.Move(Path.Combine(fixture.Root, "replacement.tmp"), Path.Combine(fixture.Root, "sample.txt"), true);
        var activity = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        activity.TargetId.Test().Be(target.Id);
        (await git.ChangesAsync(target, null, activity)).Files.Any(file => file.Path == "sample.txt").Test().BeTrue();
        fixture.Write(".gitignore", "ignored/\n"); Directory.CreateDirectory(Path.Combine(fixture.Root, "ignored")); fixture.Write("ignored/generated.txt", "noise");
        (await git.ChangesAsync(target, null, null)).Files.Any(file => file.Path.StartsWith("ignored/", StringComparison.Ordinal)).Test().BeFalse();
        var beforeIgnoreChange = await git.ChangesAsync(target, null, null);
        fixture.Write(".gitignore", "");
        (await git.ChangesAsync(target, beforeIgnoreChange, new(target.Id, [".gitignore"]))).Files.Any(file => file.Path == "ignored/generated.txt").Test().BeTrue();
    }

    [TestCase("CHERRY_PICK_HEAD", false), TestCase("REVERT_HEAD", false), TestCase("REBASE_HEAD", false), TestCase("rebase-merge", true), TestCase("rebase-apply", true)]
    public async Task MonitorReportsOperationMarkers(string marker, bool directory)
    {
        using var fixture = new GitFixture(); var git = new GitInspector();
        var target = (await git.CatalogAsync(fixture.Root)).Targets.Single();
        var path = Path.Combine(target.GitDirectory!, marker);
        var created = new TaskCompletionSource<RepositoryActivity>(TaskCreationOptions.RunContinuationsAsynchronously);
        var deleted = new TaskCompletionSource<RepositoryActivity>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = new FileSystemActivitySource().Subscribe(target, activity =>
        {
            if (!activity.Metadata) return;
            var exists = directory ? Directory.Exists(path) : File.Exists(path);
            (exists ? created : deleted).TrySetResult(activity);
        });
        if (directory) Directory.CreateDirectory(path); else File.WriteAllText(path, "0000000000000000000000000000000000000000\n");
        (await created.Task.WaitAsync(TimeSpan.FromSeconds(10))).Metadata.Test().BeTrue();
        if (directory) Directory.Delete(path); else File.Delete(path);
        var removal = await deleted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        removal.Metadata.Test().BeTrue(); removal.References.Test().BeFalse(); removal.Resync.Test().BeFalse();
    }

    [Test]
    public async Task SnapshotDiffRetainsConfigurationChecksAndRejectsRetargetedWorktrees()
    {
        using var fixture = new GitFixture(); var git = new GitInspector();
        var target = (await git.CatalogAsync(fixture.Root)).Targets.Single();
        var snapshot = await git.ChangesAsync(target, null, null);
        fixture.Git("config", "filter.test.clean", "unexpected-command"); var rejected = false;
        try { await git.DiffAsync(snapshot, "sample.txt", Comparison.WorkingTree, DiffOptions.Default); }
        catch (InspectionException error) { rejected = error.Code == "unsafe_configuration"; }
        rejected.Test().BeTrue(); fixture.Git("config", "--unset", "filter.test.clean");
        var child = Path.Combine(fixture.Root, "child"); Directory.CreateDirectory(child); rejected = false;
        try { await git.ChangesAsync(target with { WorktreeRoot = child }, null, null); }
        catch (InspectionException error) { rejected = error.Code == "repository_changed"; }
        rejected.Test().BeTrue();
    }

    [Test]
    public async Task BurstsAreBoundedAndSingleConsumerDoesNotLoseEventsArrivingDuringARead()
    {
        var source = new Signals(); var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<IReadOnlyList<RepositoryActivity>>(TaskCreationOptions.RunContinuationsAsynchronously);
        IReadOnlyList<RepositoryActivity>? initial = null; var calls = 0;
        using var monitor = new RecentChangesMonitor(source, [new("one", "refs/heads/main", "/repo", null, null)], async (batch, token) =>
        {
            if (Interlocked.Increment(ref calls) == 1) { initial = batch; first.TrySetResult(); await release.Task.WaitAsync(token); }
            else second.TrySetResult(batch);
        }, TimeSpan.FromMilliseconds(30));
        for (var i = 0; i < 2000; i++) source.Send(new("one", ["file/" + i]));
        await first.Task.WaitAsync(TimeSpan.FromSeconds(5)); initial!.Single().Resync.Test().BeTrue();
        initial!.Single().Paths.Count.Test().BeLessThanOrEqualTo(256);
        source.Send(new("one", ["late.txt"])); release.TrySetResult();
        (await second.Task.WaitAsync(TimeSpan.FromSeconds(5))).Single().Paths.Contains("late.txt").Test().BeTrue();
        monitor.Dispose(); await monitor.Completion.WaitAsync(TimeSpan.FromSeconds(5)); source.Disposed.Test().BeTrue();
        var count = calls; source.Send(new("one", ["after.txt"])); calls.Test().Be(count);
    }
    private sealed class Signals : IRepositoryActivitySource
    {
        private Action<RepositoryActivity>? _send; public bool Disposed;
        public IDisposable Subscribe(RecentChangeTarget target, Action<RepositoryActivity> changed) { _send = changed; return new Stop(() => Disposed = true); }
        public void Send(RepositoryActivity activity) { if (!Disposed) _send?.Invoke(activity); }
        private sealed class Stop(Action stop) : IDisposable { public void Dispose() => stop(); }
    }

    [Test]
    public void ObserverSeesEverySourceEventImmediatelyButNotResynchronization()
    {
        var source = new Signals(); var seen = new List<RepositoryActivity>();
        var monitor = new RecentChangesMonitor(source, [new("one", "refs/heads/main", "/repo", null, null)], (_, _) => Task.CompletedTask,
            TimeSpan.FromSeconds(30), observed: activity => { lock (seen) seen.Add(activity); });
        for (var i = 0; i < 300; i++) source.Send(new("one", ["file/" + i]));
        seen.Count.Test().Be(300);
        seen.SelectMany(activity => activity.Paths).Distinct().Count().Test().Be(300);
        monitor.Resynchronize();
        seen.Count.Test().Be(300);
        monitor.Dispose();
        source.Send(new("one", ["after.txt"]));
        seen.Count.Test().Be(300);
    }

    [Test]
    public async Task NewSubscriptionsCanReconcileWithoutWaitingForAnotherDiskEvent()
    {
        var source = new Signals(); var received = new TaskCompletionSource<RepositoryActivity>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var monitor = new RecentChangesMonitor(source, [new("one", "refs/heads/main", "/repo", null, null)], (batch, _) =>
        { received.TrySetResult(batch.Single()); return Task.CompletedTask; }, TimeSpan.FromMilliseconds(10));
        monitor.Resynchronize();
        var activity = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        activity.Resync.Test().BeTrue(); activity.Metadata.Test().BeTrue(); activity.TargetId.Test().Be("one");
        monitor.Dispose(); await monitor.Completion.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
