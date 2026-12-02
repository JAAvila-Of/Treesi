using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Domain;
using Treesi.Git;

namespace Treesi.Tests;

[TestFixture]
public sealed class RepositorySyncTests
{
    [Test]
    public async Task FetchUpdatesTrackingPullAdvancesAndPushPublishesTheSelectedCommit()
    {
        using var local = new GitFixture();
        using var server = new GitFixture();
        using var contributor = new GitFixture();
        var remote = ConfigureUpstream(local, server);
        var git = new GitInspector(allowLocalSyncForTests: true);
        var service = new RepositorySyncService(git);
        var original = await Target(git, local);
        var plan = await service.DescribeAsync(original);
        plan.Branch.Test().Be("refs/heads/main");
        var incoming = PublishChange(contributor, remote);

        await service.RunAsync(original, plan, RemoteSyncAction.Fetch, null);
        local.Git("rev-parse", "HEAD").Trim().Test().Be(original.Revision);
        local.Git("rev-parse", "refs/remotes/origin/main").Trim().Test().Be(incoming);
        await service.RunAsync(original, plan, RemoteSyncAction.Pull, null);
        local.Git("rev-parse", "HEAD").Trim().Test().Be(incoming);
        File.ReadAllText(Path.Combine(local.Root, "incoming.txt")).Trim().Test().Be("upstream update");

        local.Write("outgoing.txt", "local update\n");
        local.Git("add", "outgoing.txt");
        local.Git("commit", "-m", "test: write the outgoing change");
        var outgoing = await Target(git, local);
        await service.RunAsync(outgoing, plan, RemoteSyncAction.Push, null);
        server.Git("--git-dir=" + remote, "rev-parse", "refs/heads/main").Trim().Test().Be(outgoing.Revision);
    }

    [Test]
    public async Task PullPreservesLocalEditsAndStopsOnDivergence()
    {
        using var local = new GitFixture();
        using var server = new GitFixture();
        using var contributor = new GitFixture();
        var remote = ConfigureUpstream(local, server);
        var incoming = PublishChange(contributor, remote);
        var git = new GitInspector(allowLocalSyncForTests: true);
        var service = new RepositorySyncService(git);
        var original = await Target(git, local);
        var plan = await service.DescribeAsync(original);
        local.Write("local.txt", "keep this change\n");
        await Reject(() => service.RunAsync(original, plan, RemoteSyncAction.Pull, null), "working_tree_dirty");
        local.Git("rev-parse", "refs/remotes/origin/main").Trim().Test().Be(original.Revision);

        local.Git("add", "local.txt");
        local.Git("commit", "-m", "test: record the local change");
        var divergent = await Target(git, local);
        await Reject(() => service.RunAsync(divergent, plan, RemoteSyncAction.Pull, null), "non_fast_forward");
        await Reject(() => service.RunAsync(divergent, plan, RemoteSyncAction.Push, null), "sync_failed");
        local.Git("rev-parse", "HEAD").Trim().Test().Be(divergent.Revision);
        local.Git("rev-parse", "refs/remotes/origin/main").Trim().Test().Be(incoming);
        server.Git("--git-dir=" + remote, "rev-parse", "refs/heads/main").Trim().Test().Be(incoming);
        File.ReadAllText(Path.Combine(local.Root, "local.txt")).Trim().Test().Be("keep this change");
    }

    [Test]
    public async Task ProductionRejectsLocalAndCredentialedAddressesAndRevalidatesThePlan()
    {
        using var local = new GitFixture();
        using var server = new GitFixture();
        ConfigureUpstream(local, server);
        var git = new GitInspector();
        var service = new RepositorySyncService(git);
        var target = await Target(git, local);
        await Reject(() => service.DescribeAsync(target), "unsupported_remote");
        local.Git("remote", "set-url", "origin", "https://user:secret@example.invalid/repo.git");
        await Reject(() => service.DescribeAsync(target), "unsupported_remote");
        local.Git("remote", "set-url", "origin", "https://example.invalid/repo.git");
        var plan = await service.DescribeAsync(target);
        local.Git("remote", "set-url", "origin", "https://example.invalid/new.git");
        await Reject(() => service.RunAsync(target, plan, RemoteSyncAction.Fetch, null), "upstream_changed");
        local.Git("config", "http.followRedirects", "true");
        await Reject(() => service.DescribeAsync(target), "unsafe_remote_configuration");
    }

    private static string ConfigureUpstream(GitFixture local, GitFixture server)
    {
        var remote = Path.Combine(server.Root, "upstream.git").Replace('\\', '/');
        server.Git("init", "--bare", "--initial-branch=main", remote);
        local.Git("remote", "add", "origin", remote);
        local.Git("push", "--set-upstream", "origin", "main");
        return remote;
    }

    private static string PublishChange(GitFixture contributor, string remote)
    {
        contributor.Git("fetch", remote, "refs/heads/main");
        contributor.Git("reset", "--hard", "FETCH_HEAD");
        contributor.Write("incoming.txt", "upstream update\n");
        contributor.Git("add", "incoming.txt");
        contributor.Git("commit", "-m", "test: publish the incoming change");
        contributor.Git("push", remote, "main");
        return contributor.Git("rev-parse", "HEAD").Trim();
    }

    private static async Task<RepositoryWriteTarget> Target(GitInspector git, GitFixture fixture)
    {
        var worktree = (await git.CatalogAsync(fixture.Root)).Targets.Single(item => item.WorktreeRoot is not null);
        return new(worktree.WorktreeRoot!, worktree.Branch, worktree.CommitId);
    }

    private static async Task Reject(Func<Task> action, string code) =>
        (await Assert.ThrowsAsync<InspectionException>(async () => await action()))!.Code.Test().Be(code);
}
