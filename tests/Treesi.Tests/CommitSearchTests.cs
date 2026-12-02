using System.Text.Json;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Cli;
using Treesi.Domain;
using Treesi.Git;

namespace Treesi.Tests;

[TestFixture]
public sealed class CommitSearchTests
{
    private static ICommitSearchService Search() => new InstrumentedCommitSearchService(new CommitSearchService(new GitInspector()));

    private static string Commit(GitFixture fixture, string message, string author = "Treesi Test")
    {
        fixture.Write("sample.txt", message + "\n");
        fixture.Git("add", "--", ".");
        fixture.Git("-c", "commit.gpgSign=false", "-c", "core.hooksPath=", "-c", $"user.name={author}", "commit", "-m", message);
        return fixture.Git("rev-parse", "HEAD").Trim();
    }

    [Test]
    public async Task MessagesMatchAsLiteralTextAcrossBranchesIgnoringCase()
    {
        using var fixture = new GitFixture();
        var report = Commit(fixture, "fix(report): Accionistas totals");
        fixture.Git("checkout", "-q", "-b", "feature");
        var feature = Commit(fixture, "feat: accionistas export");
        fixture.Git("checkout", "-q", "main");
        Commit(fixture, "docs: unrelated change");
        var found = await Search().SearchAsync(fixture.Root, new("ACCIONISTAS"));
        found.Items.Select(item => item.CommitId).Order().SequenceEqual(new[] { report, feature }.Order()).Test().BeTrue();
        found.HasMore.Test().BeFalse();
        found.ContentTrust.Test().Be("untrusted");
        // Regular-expression characters are matched literally.
        (await Search().SearchAsync(fixture.Root, new("fix(report)"))).Items.Single().CommitId.Test().Be(report);
        (await Search().SearchAsync(fixture.Root, new("fix.report"))).Items.Count.Test().Be(0);
    }

    [Test]
    public async Task AuthorsAndCommitIdsAlsoMatch()
    {
        using var fixture = new GitFixture();
        var ana = Commit(fixture, "chore: tidy", "Ana Torres");
        Commit(fixture, "chore: more", "Luis Vega");
        (await Search().SearchAsync(fixture.Root, new("torres"))).Items.Single().CommitId.Test().Be(ana);
        var byId = await Search().SearchAsync(fixture.Root, new(ana[..7]));
        byId.Items.First().CommitId.Test().Be(ana);
        byId.Items.First().Author.Test().Be("Ana Torres");
    }

    [Test]
    public async Task TheCurrentBranchScopeLeavesOtherBranchesOut()
    {
        using var fixture = new GitFixture();
        fixture.Git("checkout", "-q", "-b", "feature");
        Commit(fixture, "feat: only on feature");
        fixture.Git("checkout", "-q", "main");
        (await Search().SearchAsync(fixture.Root, new("only on feature"))).Items.Count.Test().Be(1);
        (await Search().SearchAsync(fixture.Root, new("only on feature", CommitSearchScope.CurrentBranch))).Items.Count.Test().Be(0);
    }

    [Test]
    public async Task ResultsStopAtTheLimitNewestFirstAndSayThereAreMore()
    {
        using var fixture = new GitFixture();
        var ids = new List<string>();
        for (var i = 1; i <= 4; i++) ids.Add(Commit(fixture, $"step {i}"));
        var found = await Search().SearchAsync(fixture.Root, new("step", Limit: 3));
        found.Items.Count.Test().Be(3);
        found.HasMore.Test().BeTrue();
        found.Items.First().CommitId.Test().Be(ids[^1]);
    }

    [Test]
    public async Task TheCommandLineSearchesCommitsAsJsonAndRejectsUnknownFlags()
    {
        using var fixture = new GitFixture();
        var report = Commit(fixture, "fix: accionistas report");
        using var output = new StringWriter();
        var git = new GitInspector();
        (await CommandLine.RunAsync(["search-commits", fixture.Root, "accionistas", "--scope", "current", "--limit", "5"], output, new InspectionService(git),
            commitSearch: Search())).Test().Be(0);
        using var json = JsonDocument.Parse(output.ToString());
        var data = json.RootElement.GetProperty("data");
        data.GetProperty("items")[0].GetProperty("commitId").GetString().Test().Be(report);
        data.GetProperty("scope").GetString().Test().Be("currentBranch");
        data.GetProperty("contentTrust").GetString().Test().Be("untrusted");
        using var capabilities = new StringWriter();
        await CommandLine.RunAsync(["capabilities"], capabilities, new InspectionService(git), commitSearch: Search());
        capabilities.ToString().Contains("\"search-commits\"", StringComparison.Ordinal).Test().BeTrue();
        foreach (var flags in new[] { new[] { "--scope", "everything" }, ["--limit", "0"], ["--regex", "yes"], ["--limit"] })
        {
            using var failure = new StringWriter();
            (await CommandLine.RunAsync(["search-commits", fixture.Root, "x", .. flags], failure, new InspectionService(git), commitSearch: Search()) != 0).Test().BeTrue();
        }
    }

    [TestCase("")]
    [TestCase("   ")]
    [TestCase("tab\there")]
    public async Task EmptyOrControlCharacterQueriesAreRejected(string text)
    {
        using var fixture = new GitFixture();
        var failure = await new Func<Task>(() => Search().SearchAsync(fixture.Root, new(text))).Test().ThrowAsync<InspectionException>();
        failure.Which(error => error.Code.Test().Be("invalid_commit_search"));
    }

    [Test]
    public async Task LongQueriesAndOutOfRangeLimitsAreRejected()
    {
        using var fixture = new GitFixture();
        foreach (var query in new CommitSearchQuery[] { new(new string('a', CommitSearchQuery.MaximumLength + 1)), new("a", Limit: 0), new("a", Limit: CommitSearchQuery.MaximumLimit + 1) })
        {
            var failure = await new Func<Task>(() => Search().SearchAsync(fixture.Root, query)).Test().ThrowAsync<InspectionException>();
            failure.Which(error => error.Code.Test().Be("invalid_commit_search"));
        }
    }
}
