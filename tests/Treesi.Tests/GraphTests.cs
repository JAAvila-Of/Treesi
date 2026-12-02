using System.Security.Cryptography;
using System.Text.Json;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Cli;
using Treesi.Domain;
using Treesi.Git;

namespace Treesi.Tests;

[TestFixture]
public sealed class GraphTests
{
    private static IGraphService Service() => new InstrumentedGraphService(new GraphService(new GitInspector()));

    [Test]
    public async Task OpensCurrentBranchAndReadsGraphEvenWhenWorkingStatusFails()
    {
        using var fixture = new GitFixture();
        var index = Path.Combine(fixture.Root, ".git", "index");
        File.WriteAllText(index, "invalid index");
        var git = new GitInspector();
        var inspector = new InstrumentedInspectionService(new InspectionService(git));
        var selection = await inspector.OpenForHistoryAsync(Path.Combine(fixture.Root, "sample.txt"));
        selection.SelectedPath.Test().Be("sample.txt");
        selection.Files.Count.Test().Be(0);
        var error = await Assert.ThrowsAsync<InspectionException>(async () => await inspector.InspectAsync(fixture.Root));
        error!.Code.Test().Be("git_failed");
        var graph = await new GraphService(git).ReadAsync(selection.Root, new("HEAD"));
        graph.Commits.Count.Test().Be(1);
        graph.Scope.References.Single(reference => reference.IsCurrent).Name.Test().Be("refs/heads/main");
        File.ReadAllText(index).Test().Be("invalid index");
    }

    [Test]
    public async Task ATagWithMissingObjectsDoesNotHideTheHeadGraph()
    {
        using var fixture = new GitFixture();
        fixture.Write(".git/refs/tags/missing-objects", new string('f', 40) + "\n");
        var graph = await Service().ReadAsync(fixture.Root, new("HEAD"));
        graph.Commits.Count.Test().Be(1);
        graph.Scope.ReferencesLimited.Test().BeTrue();
        graph.Scope.References.Single(reference => reference.IsCurrent).Name.Test().Be("refs/heads/main");
    }

    [Test]
    public async Task GraphDoesNotTransferLargeCommitBodies()
    {
        using var fixture = new GitFixture();
        var parent = fixture.Git("rev-parse", "HEAD").Trim();
        fixture.Write(".git/message.txt", "test: long commit body\n\n" + new string('x', 2200000) + "\n");
        fixture.Git("-c", "commit.gpgSign=false", "-c", "core.hooksPath=", "commit", "--allow-empty", "-F", ".git/message.txt");
        var graph = await Service().ReadAsync(fixture.Root, new("HEAD"));
        graph.Commits[0].Subject.Test().Be("test: long commit body");
        graph.Commits[0].Parents.Single().Test().Be(parent);
    }
    private static string Commit(GitFixture fixture, string name, string message)
    {
        fixture.Write(name, message + "\n"); fixture.Git("add", "--", name);
        fixture.Git("-c", "commit.gpgSign=false", "-c", "core.hooksPath=", "commit", "-m", message);
        return fixture.Git("rev-parse", "HEAD").Trim();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task MergeTopologyAndReferencesAreRealWithoutMutatingIndexOrObjects(bool sha256)
    {
        using var fixture = new GitFixture(sha256); var initial = fixture.Git("rev-parse", "HEAD").Trim();
        fixture.Git("branch", "feature"); var main = Commit(fixture, "main.txt", "feat: main");
        fixture.Git("checkout", "feature"); var feature = Commit(fixture, "feature.txt", "feat: feature");
        fixture.Git("checkout", "main");
        fixture.Git("-c", "commit.gpgSign=false", "-c", "core.hooksPath=", "merge", "--no-ff", "feature", "-m", "merge: combine\n\ncommit forged-record\nparent forged-parent");
        var merge = fixture.Git("rev-parse", "HEAD").Trim();
        fixture.Git("-c", "tag.gpgSign=false", "tag", "-a", "v1", "-m", "Release");
        fixture.Git("update-ref", "refs/remotes/origin/feature", feature);
        var index = SHA256.HashData(File.ReadAllBytes(Path.Combine(fixture.Root, ".git", "index")));
        var objects = Directory.GetFiles(Path.Combine(fixture.Root, ".git", "objects"), "*", SearchOption.AllDirectories).Length;
        var page = await Service().ReadAsync(fixture.Root, new());
        page.Commits.Count.Test().Be(4); page.HasMore.Test().BeFalse(); page.IsShallow.Test().BeFalse();
        page.Commits[0].CommitId.Test().Be(merge); page.Commits[0].Subject.Test().Be("merge: combine");
        page.Commits[0].Parents.SequenceEqual([main, feature]).Test().BeTrue();
        page.Commits.Last().CommitId.Test().Be(initial); page.Commits.Last().Parents.Count.Test().Be(0);
        page.Scope.References.Any(item => item.Name == "refs/tags/v1" && item.CommitId == merge && item.Kind == "tag").Test().BeTrue();
        page.Scope.References.Any(item => item.Name == "refs/remotes/origin/feature" && item.CommitId == feature).Test().BeTrue();
        page.Scope.References.Single(item => item.IsCurrent).Name.Test().Be("refs/heads/main");
        SHA256.HashData(File.ReadAllBytes(Path.Combine(fixture.Root, ".git", "index"))).SequenceEqual(index).Test().BeTrue();
        Directory.GetFiles(Path.Combine(fixture.Root, ".git", "objects"), "*", SearchOption.AllDirectories).Length.Test().Be(objects);
    }

    [Test]
    public async Task SupplementalTagWindowDoesNotMarkACompleteInventoryAsLimited()
    {
        using var fixture = new GitFixture();
        var id = fixture.Git("rev-parse", "HEAD").Trim();
        fixture.Write(".git/packed-refs", "# pack-refs with: sorted\n" + string.Join('\n', Enumerable.Range(0, 40).Select(index => $"{id} refs/tags/release-{index:D3}")) + "\n");
        var page = await Service().ReadAsync(fixture.Root, new());
        page.Scope.ReferencesLimited.Test().BeFalse();
        page.Scope.References.Count(item => item.Kind == "tag").Test().Be(40);
    }

    [Test]
    public async Task DeferredHeadCatalogRestoresLocalBranchesWithoutChangingPinnedTips()
    {
        using var fixture = new GitFixture();
        var id = fixture.Git("rev-parse", "HEAD").Trim();
        fixture.Write(".git/packed-refs", "# pack-refs with: sorted\n" +
            string.Join('\n', Enumerable.Range(0, 63).Select(index => $"{id} refs/heads/review-{index:D3}")) + "\n");
        var service = Service();
        var initial = await service.ReadAsync(fixture.Root, new("HEAD", DeferReferences: true));
        initial.Commits.Count.Test().Be(1);
        initial.Scope.References.Count.Test().Be(2);
        var catalog = await service.ReadReferencesAsync(initial.Scope);
        catalog!.References.Count(item => item.Kind == "branch").Test().Be(64);
        catalog.Tips.SequenceEqual(initial.Scope.Tips).Test().BeTrue();
        catalog.References.Single(item => item.IsCurrent).Name.Test().Be("refs/heads/main");
        var expanded = await service.ReadAsync(fixture.Root, new("HEAD", Scope: catalog));
        expanded.Scope.References.SequenceEqual(catalog.References).Test().BeTrue();
    }

    [Test]
    public async Task MissingRemoteObjectsDoNotHideLocalBranchesInTheDeferredCatalog()
    {
        using var fixture = new GitFixture();
        var id = fixture.Git("rev-parse", "HEAD").Trim();
        fixture.Write(".git/packed-refs", $"# pack-refs with: sorted\n{id} refs/heads/review\n{new string('f', 40)} refs/remotes/origin/missing\n");
        var service = Service();
        var initial = await service.ReadAsync(fixture.Root, new("HEAD", DeferReferences: true));
        var catalog = await service.ReadReferencesAsync(initial.Scope);
        catalog!.ReferencesLimited.Test().BeTrue();
        catalog.References.Any(item => item.Name == "refs/heads/review").Test().BeTrue();
        catalog.References.Any(item => item.Name == "refs/remotes/origin/missing").Test().BeFalse();
        catalog.Tips.SequenceEqual(initial.Scope.Tips).Test().BeTrue();
    }

    [Test]
    public async Task RemoteReferenceOverflowCannotHideTagsOrTheCurrentBranch()
    {
        using var fixture = new GitFixture();
        var id = fixture.Git("rev-parse", "HEAD").Trim();
        fixture.Write(".git/packed-refs", "# pack-refs with: sorted\n" + string.Join('\n', Enumerable.Range(0, 205).Select(index => $"{id} refs/remotes/origin/branch-{index:D3}")) + "\n");
        fixture.Git("tag", "v1"); fixture.Git("tag", "v2");
        var page = await Service().ReadAsync(fixture.Root, new());
        page.Scope.ReferencesLimited.Test().BeTrue(); page.Scope.References.Count.Test().Be(GraphQuery.MaximumReferences);
        page.Scope.References.Single(item => item.IsCurrent).Name.Test().Be("refs/heads/main");
        page.Scope.References.Count(item => item.Kind == "tag").Test().Be(2);
        page.Scope.References.Any(item => item.Kind == "remote").Test().BeTrue();
        page.Scope.References.Select(item => item.Name).Distinct(StringComparer.Ordinal).Count().Test().Be(GraphQuery.MaximumReferences);
    }

    [Test]
    public async Task DetachedHeadDoesNotLabelAnEqualBranchAsCurrent()
    {
        using var fixture = new GitFixture();
        var first = await Service().ReadAsync(fixture.Root, new());
        first.Scope.References.Single(item => item.IsCurrent).Name.Test().Be("refs/heads/main");
        fixture.Git("checkout", "--detach", "HEAD");
        var detached = await Service().ReadAsync(fixture.Root, new());
        detached.Scope.References.Any(item => item.IsCurrent).Test().BeFalse();
        detached.Scope.References.Any(item => item.Kind == "head").Test().BeTrue();
        detached.Scope.References.Any(item => item.Kind == "branch").Test().BeTrue();
        var pinned = await Service().ReadAsync(fixture.Root, new(Scope: first.Scope));
        pinned.Scope.References.Single(item => item.IsCurrent).Name.Test().Be("refs/heads/main");
    }

    [Test]
    public async Task ExpandingPinnedTipsKeepsPrefixWhenBranchesMove()
    {
        using var fixture = new GitFixture();
        for (var i = 0; i < 5; i++) Commit(fixture, "sample.txt", "feat: change " + i);
        var service = Service(); var first = await service.ReadAsync(fixture.Root, new(Limit: 2));
        first.HasMore.Test().BeTrue(); var newest = Commit(fixture, "sample.txt", "feat: newest");
        var expanded = await service.ReadAsync(fixture.Root, new(Limit: 4, Scope: first.Scope));
        expanded.Scope.Test().Be(first.Scope);
        expanded.Commits.Take(2).Select(item => item.CommitId).SequenceEqual(first.Commits.Select(item => item.CommitId)).Test().BeTrue();
        expanded.Commits.Any(item => item.CommitId == newest).Test().BeFalse();
        var refreshed = await service.ReadAsync(fixture.Root, new(Limit: 2)); refreshed.Commits[0].CommitId.Test().Be(newest);
    }

    [Test]
    public async Task ShallowBoundaryRetainsItsTrueParentAndUnbornRepositoryIsEmpty()
    {
        using var fixture = new GitFixture(); var parent = fixture.Git("rev-parse", "HEAD").Trim();
        var head = Commit(fixture, "sample.txt", "fix: boundary");
        File.WriteAllText(Path.Combine(fixture.Root, ".git", "shallow"), head + "\n");
        var page = await Service().ReadAsync(fixture.Root, new());
        page.IsShallow.Test().BeTrue(); page.Commits.Count.Test().Be(1); page.Commits[0].Parents.Single().Test().Be(parent);
        File.Delete(Path.Combine(fixture.Root, ".git", "shallow"));
        fixture.Git("checkout", "--orphan", "empty"); fixture.Git("update-ref", "-d", "refs/heads/main");
        var empty = await Service().ReadAsync(fixture.Root, new()); empty.Commits.Count.Test().Be(0); empty.Scope.Tips.Count.Test().Be(0);
        var emptyHead = await Service().ReadAsync(fixture.Root, new("HEAD")); emptyHead.Commits.Count.Test().Be(0); emptyHead.Scope.Reference.Test().Be("HEAD");
    }

    [Test]
    public async Task CliExposesBoundedGraphAndRejectsAmbiguousFlags()
    {
        using var fixture = new GitFixture(); var git = new GitInspector(); var graph = Service();
        using var output = new StringWriter();
        (await CommandLine.RunAsync(["graph", fixture.Root, "--start", "HEAD", "--limit", "1"], output, new InspectionService(git), graphs: graph)).Test().Be(0);
        using var json = JsonDocument.Parse(output.ToString());
        json.RootElement.GetProperty("data").GetProperty("commits").GetArrayLength().Test().Be(1);
        json.RootElement.GetProperty("contentTrust").GetString().Test().Be("untrusted");
        foreach (var flags in new[] { new[] { "--limit", "1001" }, new[] { "--start", "--all" }, new[] { "--limit", "1", "--limit", "2" } })
        {
            using var failure = new StringWriter();
            (await CommandLine.RunAsync(["graph", fixture.Root, .. flags], failure, new InspectionService(git), graphs: graph) != 0).Test().BeTrue();
        }
    }

    [Test]
    public async Task ProviderCannotForgeTopologyOrSwitchPinnedTips()
    {
        var root = Path.GetFullPath("."); var child = new string('a', 40); var parent = new string('b', 40);
        var scope = new GraphScope(root, [child], [new("HEAD", child, "head")]);
        var commits = new[] { new GraphCommit(parent, [], "root", "Example", "2026-01-01"), new GraphCommit(child, [parent], "child", "Example", "2026-01-01") };
        var service = new GraphService(new Reader(new(scope, commits, 200, false, false)));
        await new Func<Task>(() => service.ReadAsync(root, new())).Test().ThrowAsync<InspectionException>();
        service = new GraphService(new Reader(new(scope with { Tips = [parent] }, commits.Reverse().ToArray(), 200, false, false)));
        await new Func<Task>(() => service.ReadAsync(root, new(Scope: scope))).Test().ThrowAsync<InspectionException>();
    }

    private sealed class Reader(CommitGraphPage page) : IGraphReader
    {
        public Task<CommitGraphPage> ReadGraphAsync(string repository, GraphQuery query, CancellationToken cancellationToken = default) => Task.FromResult(page);
    }
}
