using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Domain;
using Treesi.Git;

namespace Treesi.Tests;

[TestFixture]
public sealed class GitLineEndingsTests
{
    private string _baseline = null!;

    [SetUp]
    public void CreateBaselineDirectory()
    {
        _baseline = Path.Combine(Path.GetTempPath(), "treesi-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_baseline);
    }

    [TearDown]
    public void DeleteBaselineDirectory() => Directory.Delete(_baseline, recursive: true);

    [Test]
    public void ParsingKeepsTheLastUserLevelValueOfEachLineEndingKey()
    {
        var output = "system\0core.autocrlf\ntrue\0global\0core.autocrlf\ninput\0" +
            "local\0core.eol\ncrlf\0system\0core.eol\nbogus\0" +
            "global\0core.safecrlf\0command\0core.autocrlf\nfalse\0system\0filter.lfs.process\ngit-lfs\0";

        var parsed = GitLineEndings.Parse(output);

        parsed.AutoCrlf.Test().Be("input");
        parsed.Eol.Test().BeNull();
        parsed.SafeCrlf.Test().Be("true");
    }

    [TestCase("yes", "true")]
    [TestCase("On", "true")]
    [TestCase("0", "false")]
    [TestCase("INPUT", "input")]
    [TestCase("maybe", null)]
    public void ParsingNormalizesGitBooleans(string value, string? expected) =>
        GitLineEndings.Parse($"system\0core.autocrlf\n{value}\0").AutoCrlf.Test().Be(expected);

    [Test]
    public async Task StatusAndDiffFollowTheUsersAutoCrlf()
    {
        using var fixture = CrlfCheckout();

        (await Changed(new GitInspector(), fixture)).Test().BeTrue();
        var following = new GitInspector(lineEndings: new GitLineEndings(AutoCrlf: "true") { BaselineDirectory = _baseline });
        (await Changed(following, fixture)).Test().BeFalse();

        fixture.Write("sample.txt", "first\r\nnew\r\nlast\r\n");
        var diff = await new InspectionService(following).DiffAsync(fixture.Root, "sample.txt", Comparison.WorkingTree);
        diff.Hunks.SelectMany(hunk => hunk.Lines).Count(line => line.Kind != DiffLineKind.Context).Test().Be(2);
    }

    [Test]
    public async Task RepositoryLineEndingSettingsStillWin()
    {
        using var fixture = CrlfCheckout();
        fixture.Git("config", "core.autocrlf", "false");
        var following = new GitInspector(lineEndings: new GitLineEndings(AutoCrlf: "true") { BaselineDirectory = _baseline });

        (await Changed(following, fixture)).Test().BeTrue();
    }

    [Test]
    public async Task SwitchingWritesFilesWithTheUsersLineEndings()
    {
        using var fixture = new GitFixture();
        fixture.Git("config", "--unset", "core.autocrlf");
        fixture.Git("switch", "-c", "other");
        fixture.Write("sample.txt", "first\nother\nlast\n");
        fixture.Git("-c", "commit.gpgSign=false", "-c", "core.hooksPath=", "commit", "-am", "test: change on other");
        fixture.Git("switch", "main");
        var git = new GitInspector(lineEndings: new GitLineEndings(AutoCrlf: "true") { BaselineDirectory = _baseline });

        await new RepositoryWriteService(git).ChangeBranchAsync(await Target(git, fixture), "other", BranchChange.Switch);

        // Count carriage returns: string assertions treat CRLF and LF as equal.
        File.ReadAllBytes(Path.Combine(fixture.Root, "sample.txt")).Count(value => value == (byte)'\r').Test().Be(3);
    }

    [Test]
    public void UserLevelSettingsAreWrittenOnlyAsLineEndingKeys()
    {
        var settings = new GitLineEndings(AutoCrlf: "true", Eol: "crlf", SafeCrlf: "warn") { BaselineDirectory = _baseline };

        var file = settings.WriteBaseline()!;

        File.ReadAllText(file).Test().Be("[core]\n\tautocrlf = true\n\teol = crlf\n\tsafecrlf = warn\n");
        new GitLineEndings { BaselineDirectory = _baseline }.WriteBaseline().Test().BeNull();
    }

    /// <summary>A file checked out with CRLF under autocrlf and then rewritten unchanged, as a build or an editor save does.</summary>
    private static GitFixture CrlfCheckout()
    {
        var fixture = new GitFixture();
        fixture.Git("config", "--unset", "core.autocrlf");
        File.Delete(Path.Combine(fixture.Root, "sample.txt"));
        fixture.Git("-c", "core.autocrlf=true", "checkout", "--", "sample.txt");
        File.SetLastWriteTimeUtc(Path.Combine(fixture.Root, "sample.txt"), DateTime.UtcNow.AddMinutes(1));
        return fixture;
    }

    private static async Task<RepositoryWriteTarget> Target(GitInspector git, GitFixture fixture)
    {
        var worktree = (await git.CatalogAsync(fixture.Root)).Targets.Single(item => item.WorktreeRoot is not null);
        return new(worktree.WorktreeRoot!, worktree.Branch, worktree.CommitId);
    }

    private static async Task<bool> Changed(GitInspector git, GitFixture fixture) =>
        (await new InspectionService(git).InspectAsync(fixture.Root)).Files.Any(file => file.Path == "sample.txt");
}
