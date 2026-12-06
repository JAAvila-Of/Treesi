using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Domain;
using Treesi.Git;

namespace Treesi.Tests;

[TestFixture]
public sealed class ComparisonHistoryTests
{
    private static string Commit(GitFixture fixture, string file, string message)
    {
        fixture.Write(file, message); fixture.Git("add", "--", file);
        fixture.Git("-c", "commit.gpgSign=false", "-c", "core.hooksPath=", "commit", "-m", message);
        return fixture.Git("rev-parse", "HEAD").Trim();
    }

    [TestCase(false), TestCase(true)]
    public async Task ComparisonCommitsExcludeBaseStayPinnedAndReverseDirection(bool sha256)
    {
        using var fixture = new GitFixture(sha256); var git = new GitInspector();
        var initial = fixture.Git("rev-parse", "HEAD").Trim();
        fixture.Git("checkout", "-b", "feature");
        var first = Commit(fixture, "feature.txt", "feat: first feature");
        var second = Commit(fixture, "feature.txt", "feat: second feature");
        fixture.Git("checkout", "main"); var main = Commit(fixture, "main.txt", "fix: main only");
        var revisions = new RevisionService(git); var history = new ComparisonHistoryService(git);
        var endpoints = await revisions.ResolveAsync(fixture.Root, new("main", "feature"));
        var page = await history.ReadAsync(new(endpoints, Limit: 1));
        page.Items.Single().CommitId.Test().Be(second); page.NextOffset.Test().Be(1);
        fixture.Git("checkout", "feature"); Commit(fixture, "feature.txt", "feat: moving tip");
        var next = await history.ReadAsync(new(endpoints, page.NextOffset!.Value, 1));
        next.Items.Single().CommitId.Test().Be(first); next.NextOffset.Test().BeNull();
        var reverse = new RevisionEndpoints(endpoints.Root, endpoints.TargetName, endpoints.TargetCommitId, endpoints.BaseName, endpoints.BaseCommitId, endpoints.TargetCommitId, RevisionComparisonMode.Direct);
        (await history.ReadAsync(new(reverse))).Items.Single().CommitId.Test().Be(main);
        var root = new RevisionEndpoints(endpoints.Root, initial, initial, initial, initial, initial, RevisionComparisonMode.Direct, true);
        (await history.ReadAsync(new(root))).Items.Single().CommitId.Test().Be(initial);
        fixture.Git("rev-parse", "feature").Trim().Test().NotBe(second);
    }

    [Test]
    public async Task UnchangedRangesAreEmptyAndCancelledReadsDoNotRunToCompletion()
    {
        using var fixture = new GitFixture(); var git = new GitInspector(); var revisions = new RevisionService(git);
        var endpoints = await revisions.ResolveAsync(fixture.Root, new("HEAD", "HEAD"));
        var history = new ComparisonHistoryService(git);
        (await history.ReadAsync(new(endpoints))).Items.Count.Test().Be(0);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        var wasCancelled = false;
        try { await history.ReadAsync(new(endpoints), cancelled.Token); }
        catch (OperationCanceledException) { wasCancelled = true; }
        wasCancelled.Test().BeTrue();
        Action invalid = () => new ComparisonHistoryQuery(endpoints, 10001).Validate(); invalid.Test().Throw<InspectionException>();
    }
}
