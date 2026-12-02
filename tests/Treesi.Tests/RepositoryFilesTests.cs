using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Domain;
using Treesi.Git;

namespace Treesi.Tests;

[TestFixture]
public sealed class RepositoryFilesTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task BrowsesLiteralPathsAndAttributesPinnedContentAfterHeadMoves(bool sha256)
    {
        using var fixture = new GitFixture(sha256);
        const string path = "docs/literal [file].txt";
        Directory.CreateDirectory(Path.Combine(fixture.Root, "docs"));
        fixture.Write(path, "original\nsecond\n");
        fixture.Write("docs/binary.dat", "header\0data");
        fixture.Git("add", "--", "docs");
        fixture.Git("-c", "commit.gpgSign=false", "-c", "core.hooksPath=", "commit", "-m", "feat: add documents");
        var original = fixture.Git("rev-parse", "HEAD").Trim();
        fixture.Write(path, "original\nupdated\n");
        fixture.Git("add", "--", path);
        fixture.Git("-c", "commit.gpgSign=false", "-c", "core.hooksPath=", "commit", "-m", "feat: update document");
        var git = new GitInspector();
        var tree = await git.ResolveTreeAsync(fixture.Root, "HEAD");
        fixture.Git("reset", "--hard", original);
        fixture.Write(path, "dirty working copy\n");

        var root = await git.ListDirectoryAsync(tree, null);
        root.Single(entry => entry.Name == "docs").Kind.Test().Be(RepositoryEntryKind.Directory);
        var children = await git.ListDirectoryAsync(tree, "docs");
        children.Count.Test().Be(2);
        children.Single(entry => entry.Path == path).Kind.Test().Be(RepositoryEntryKind.File);
        var file = await git.ReadFileAsync(tree, path);
        file.Text.Test().Be("original\nupdated\n");
        file.LineCount.Test().Be(2);
        (await git.ReadFileAsync(tree, "docs/binary.dat")).LineCount.Test().Be(0);
        (await git.ReadFileAsync(tree, "docs/binary.dat")).Text.Test().BeNull();
        var blame = await git.BlameAsync(tree, path, 1, 2);
        blame[0].CommitId.Test().Be(original);
        blame[1].CommitId.Test().Be(tree.CommitId);
        blame[1].Number.Test().Be(2);
        blame[1].Text.Test().Be("updated");
        blame[1].Summary.Test().Be("feat: update document");
        var history = await git.PageAsync(tree.Root, new(tree.CommitId, path));
        history.Items.Count.Test().Be(2);
        history.Items[0].CommitId.Test().Be(tree.CommitId);
        var rejected = await Assert.ThrowsAsync<InspectionException>(async () => await git.ReadFileAsync(tree, "../outside"));
        rejected!.Code.Test().Be("invalid_path");
    }

    [Test]
    public async Task ListingFilesForSearchReturnsEveryFileOfThePinnedTree()
    {
        using var fixture = new GitFixture();
        Directory.CreateDirectory(Path.Combine(fixture.Root, "src", "deep"));
        fixture.Write("src/deep/name with space.cs", "class A {}\n");
        fixture.Write("src/app.cs", "class B {}\n");
        fixture.Git("add", "--", "src");
        fixture.Git("-c", "commit.gpgSign=false", "-c", "core.hooksPath=", "commit", "-m", "feat: add sources");
        var git = new GitInspector();
        var tree = await git.ResolveTreeAsync(fixture.Root, "HEAD");
        fixture.Write("later.txt", "not committed\n");

        var files = await git.ListFilesAsync(tree);

        files.Select(file => file.Path).OrderBy(path => path, StringComparer.Ordinal)
            .SequenceEqual(["sample.txt", "src/app.cs", "src/deep/name with space.cs"]).Test().BeTrue();
        files.Single(file => file.Path == "src/deep/name with space.cs").Name.Test().Be("name with space.cs");
        files.All(file => file.Kind == RepositoryEntryKind.File).Test().BeTrue();
    }

    [Test]
    public async Task CheckedOutRevisionReportsBranchDetachedAndUnbornHeads()
    {
        using var fixture = new GitFixture();
        var git = new GitInspector();
        var commit = fixture.Git("rev-parse", "HEAD").Trim();
        var status = fixture.Git("status", "--porcelain");

        var branch = await git.ReadCheckedOutAsync(fixture.Root);
        branch.Branch.Test().Be("refs/heads/main");
        branch.CommitId.Test().Be(commit);

        fixture.Git("checkout", "--detach");
        var detached = await git.ReadCheckedOutAsync(fixture.Root);
        detached.Branch.Test().BeNull();
        detached.CommitId.Test().Be(commit);
        fixture.Git("status", "--porcelain").Test().Be(status);

        using var unborn = new GitFixture(initialCommit: false);
        var empty = await git.ReadCheckedOutAsync(unborn.Root);
        empty.Branch.Test().Be("refs/heads/main");
        empty.CommitId.Test().BeNull();
    }
}
