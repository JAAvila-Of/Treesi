using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Domain;
using Treesi.Git;

namespace Treesi.Tests;

/// <summary>Source files of several megabytes are shown in full; only output beyond <see cref="TextPreview"/> is refused.</summary>
[TestFixture]
public sealed class TextPreviewLimitTests
{
    private const int SeveralMegabytes = 3 * 1024 * 1024;

    [Test]
    public async Task FullContextShowsASourceFileOfSeveralMegabytes()
    {
        using var fixture = new GitFixture();
        var lines = Lines(SeveralMegabytes);
        fixture.Write("sample.txt", string.Join('\n', lines) + "\n"); Commit(fixture);
        lines[lines.Length / 2] = "changed"; fixture.Write("sample.txt", string.Join('\n', lines) + "\n");

        var diff = await new GitInspector().DiffAsync(fixture.Root, "sample.txt", Comparison.WorkingTree, options: new(FullContext: true));

        diff.Hunks.Single().Lines.Count.Test().Be(lines.Length + 1);
    }

    [Test]
    public async Task FullContextBeyondThePreviewLimitFailsExplicitly()
    {
        using var fixture = new GitFixture();
        var lines = Lines(TextPreview.ByteLimit * 2 + 1024);
        fixture.Write("sample.txt", string.Join('\n', lines) + "\n"); Commit(fixture);
        lines[lines.Length / 2] = "changed"; fixture.Write("sample.txt", string.Join('\n', lines) + "\n");
        var inspector = new GitInspector();

        (await inspector.DiffAsync(fixture.Root, "sample.txt", Comparison.WorkingTree)).Hunks.Count.Test().Be(1);
        var failure = await new Func<Task>(() => inspector.DiffAsync(fixture.Root, "sample.txt", Comparison.WorkingTree, options: new(FullContext: true)))
            .Test().ThrowAsync<InspectionException>();
        failure.Which(error => error.Code.Test().Be("output_limit"));
    }

    [Test]
    public async Task NewFilesOfSeveralMegabytesArePreviewedAndLargerOnesRefused()
    {
        using var fixture = new GitFixture();
        fixture.Write("large.txt", string.Join('\n', Lines(SeveralMegabytes)) + "\n");
        fixture.Write("huge.txt", new string('x', TextPreview.ByteLimit + 1));
        var service = new InspectionService(new GitInspector());

        (await service.DiffAsync(fixture.Root, "large.txt", Comparison.WorkingTree)).Hunks.Count.Test().Be(1);
        var failure = await new Func<Task>(() => service.DiffAsync(fixture.Root, "huge.txt", Comparison.WorkingTree)).Test().ThrowAsync<InspectionException>();
        failure.Which(error =>
        {
            error.Code.Test().Be("output_limit");
            error.Message.Test().Be("This new file exceeds the 8 MiB preview limit.");
        });
    }

    [Test]
    public async Task RepositoryFilesOfSeveralMegabytesAreReadable()
    {
        using var fixture = new GitFixture();
        fixture.Write("large.txt", string.Join('\n', Lines(SeveralMegabytes)) + "\n");
        fixture.Write("huge.txt", new string('x', TextPreview.ByteLimit + 1));
        fixture.Git("add", "--", "large.txt", "huge.txt"); Commit(fixture);
        var git = new GitInspector();
        var tree = await git.ResolveTreeAsync(fixture.Root, "HEAD");

        (await git.ReadFileAsync(tree, "large.txt")).Text!.Length.Test().BeGreaterThan(SeveralMegabytes - 1);
        var failure = await new Func<Task>(() => git.ReadFileAsync(tree, "huge.txt")).Test().ThrowAsync<InspectionException>();
        failure.Which(error => error.Message.Test().Be("This file exceeds the 8 MiB text preview limit."));
    }

    [Test]
    public async Task ABlockInALargeDiffCanBeStaged()
    {
        using var fixture = new GitFixture();
        var lines = Lines(1024 * 1024);
        fixture.Write("sample.txt", string.Join('\n', lines) + "\n"); Commit(fixture);
        for (var row = 0; row < lines.Length; row += 4) lines[row] += " changed";
        fixture.Write("sample.txt", string.Join('\n', lines) + "\n");
        var git = new GitInspector();
        var worktree = (await git.CatalogAsync(fixture.Root)).Targets.Single(item => item.WorktreeRoot is not null);
        var diff = await new InspectionService(git).DiffAsync(fixture.Root, "sample.txt", Comparison.WorkingTree);
        (diff.Patch.Length > 200_000).Test().BeTrue();

        await new RepositoryWriteService(git, git).ChangeBlockAsync(new(worktree.WorktreeRoot!, worktree.Branch, worktree.CommitId), diff, 0, 0);

        fixture.Git("diff", "--cached", "--name-only").Trim().Test().Be("sample.txt");
    }

    /// <summary>Numbered 150-character lines totalling about <paramref name="bytes"/>.</summary>
    private static string[] Lines(int bytes) =>
        Enumerable.Range(0, bytes / 151 + 1).Select(index => index.ToString("D8", System.Globalization.CultureInfo.InvariantCulture) + new string('a', 142)).ToArray();

    private static void Commit(GitFixture fixture)
    {
        fixture.Git("add", "-A");
        fixture.Git("-c", "commit.gpgSign=false", "-c", "core.hooksPath=", "commit", "-m", "test: large file");
    }
}
