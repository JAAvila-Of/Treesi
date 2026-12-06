using System.Text.Json;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Cli;
using Treesi.Domain;
using Treesi.Git;

namespace Treesi.Tests;

[TestFixture]
public sealed class TextSearchTests
{
    private static ITextSearchService Search() => new InstrumentedTextSearchService(new TextSearchService(new GitInspector()));

    private static GitFixture Repository()
    {
        var fixture = new GitFixture();
        Directory.CreateDirectory(Path.Combine(fixture.Root, "src"));
        fixture.Write("src/Report.cs", "var total = rows.Count;\nvar Total = 0;\nvar subtotal = 1;\n");
        fixture.Write("notes.md", "the total is shown\n");
        fixture.Git("add", "--", ".");
        fixture.Git("-c", "commit.gpgSign=false", "-c", "core.hooksPath=", "commit", "-m", "test: add text");
        return fixture;
    }

    [Test]
    public async Task LiteralTextIgnoresCaseByDefaultAndReportsLinesAndColumns()
    {
        using var fixture = Repository();
        var found = await Search().SearchAsync(fixture.Root, new("total"));
        found.Matches.Count.Test().Be(4);
        var first = found.Matches.First(match => match.Path == "src/Report.cs");
        first.Line.Test().Be(1); first.Column.Test().Be(5); first.LineText.Test().Be("var total = rows.Count;");
        found.HasMore.Test().BeFalse();
        found.ContentTrust.Test().Be("untrusted");
    }

    [Test]
    public async Task CaseWholeWordAndMasksNarrowTheMatches()
    {
        using var fixture = Repository();
        (await Search().SearchAsync(fixture.Root, new("Total", MatchCase: true))).Matches.Single().Line.Test().Be(2);
        (await Search().SearchAsync(fixture.Root, new("total", WholeWord: true))).Matches.Any(match => match.LineText.Contains("subtotal", StringComparison.Ordinal)).Test().BeFalse();
        (await Search().SearchAsync(fixture.Root, new("total", FileMasks: ["*.md"]))).Matches.Single().Path.Test().Be("notes.md");
    }

    [Test]
    public async Task RegularExpressionsAreOptInAndInvalidOnesFailClearly()
    {
        using var fixture = Repository();
        (await Search().SearchAsync(fixture.Root, new("t.tal"))).Matches.Count.Test().Be(0);
        (await Search().SearchAsync(fixture.Root, new("var [A-Z]otal", MatchCase: true, Regex: true))).Matches.Single().Line.Test().Be(2);
        var failure = await new Func<Task>(() => Search().SearchAsync(fixture.Root, new("total(", Regex: true))).Test().ThrowAsync<InspectionException>();
        failure.Which(error => error.Code.Test().Be("invalid_pattern"));
    }

    [Test]
    public async Task ReadingGitsWholeOutputAlwaysYieldsItsExitCode()
    {
        // On Linux and macOS the end of Git's output can arrive before its exit is seen. A reader that took everything
        // must still get the exit code, or an invalid pattern reads as a search cut short with no matches.
        using var fixture = Repository();
        var git = new GitProcess("git", TimeSpan.FromSeconds(15));
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var (exit, stopped) = await git.RunStreamingAsync(fixture.Root, ["grep", "-E", "-e", "total(", "--"],
                (stream, token) => stream.CopyToAsync(Stream.Null, token), CancellationToken.None);
            stopped.Test().BeFalse();
            exit.Test().Be(128);
        }
    }

    [Test]
    public async Task TheWorkingCopyIncludesUncommittedAndUntrackedTextButCommittedDoesNot()
    {
        using var fixture = Repository();
        fixture.Write("src/Report.cs", "var grandtotal = 2;\n");
        fixture.Write("draft.txt", "a new total\n");
        var working = await Search().SearchAsync(fixture.Root, new("total"));
        working.Matches.Select(match => match.Path).Test().Contain("draft.txt");
        working.Matches.Single(match => match.Path == "src/Report.cs").LineText.Test().Be("var grandtotal = 2;");
        var committed = await Search().SearchAsync(fixture.Root, new("total", Source: TextSearchSource.Committed));
        committed.Matches.Any(match => match.Path == "draft.txt").Test().BeFalse();
        committed.Matches.Count(match => match.Path == "src/Report.cs").Test().Be(3);
        committed.CommitId.Test().Be(fixture.Git("rev-parse", "HEAD").Trim());
    }

    [Test]
    public async Task ResultsStopAtTheLimitAndSayThereAreMore()
    {
        using var fixture = Repository();
        var found = await Search().SearchAsync(fixture.Root, new("total", Limit: 2));
        found.Matches.Count.Test().Be(2);
        found.HasMore.Test().BeTrue();
    }

    [Test]
    public async Task HugeMinifiedLinesNeitherExceedTheOutputLimitNorHideTheMatch()
    {
        using var fixture = Repository();
        // Twelve bundles of twenty two-megabyte lines would be far more than the 16 MiB output limit if read whole.
        var line = new string('a', 1_000_000) + " render(view) " + new string('b', 1_000_000);
        var bundle = string.Join('\n', Enumerable.Repeat(line, 20)) + "\n";
        Directory.CreateDirectory(Path.Combine(fixture.Root, "dist"));
        for (var index = 0; index < 12; index++) fixture.Write($"dist/bundle{index:00}.js", bundle);
        var found = await Search().SearchAsync(fixture.Root, new("render"));
        found.Matches.Count.Test().Be(200);
        found.HasMore.Test().BeTrue();
        var first = found.Matches[0];
        // Only a window around the match is kept, and it still shows the match where the column says.
        (first.LineText.Length <= 2_000).Test().BeTrue();
        (first.LineOffset > 0).Test().BeTrue();
        first.ClippedEnd.Test().BeTrue();
        first.Column.Test().Be(1_000_002);
        first.LineText.Substring(first.Column - 1 - first.LineOffset, 6).Test().Be("render");
    }

    [Test]
    public async Task WorkingFilesAreReadOnlyInsideTheRepository()
    {
        using var fixture = Repository();
        fixture.Write("src/Report.cs", "changed\n");
        var reader = new TextSearchService(new GitInspector());
        (await reader.ReadWorkingFileAsync(fixture.Root, "src/Report.cs")).Text.Test().Be("changed\n");
        foreach (var path in new[] { "../outside.txt", "/etc/passwd", "src\\Report.cs", "" })
        {
            var failure = await new Func<Task>(() => reader.ReadWorkingFileAsync(fixture.Root, path)).Test().ThrowAsync<InspectionException>();
            failure.Which(error => error.Code.Test().Be("invalid_path"));
        }
    }

    [TestCase("a")]
    [TestCase("tab\there")]
    public async Task ShortOrControlCharacterQueriesAreRejected(string text)
    {
        using var fixture = Repository();
        var failure = await new Func<Task>(() => Search().SearchAsync(fixture.Root, new(text))).Test().ThrowAsync<InspectionException>();
        failure.Which(error => error.Code.Test().Be("invalid_text_search"));
    }

    [TestCase("*.cs", "src/Report.cs", true)]
    [TestCase("*.CS", "src/Report.cs", true)]
    [TestCase("*.cs", "src/Report.csx", false)]
    [TestCase("src/*.cs", "src/Report.cs", true)]
    [TestCase("src/*.cs", "src/deep/Report.cs", false)]
    [TestCase("src/**/*.cs", "src/deep/Report.cs", true)]
    [TestCase("src/**/*.cs", "src/Report.cs", true)]
    [TestCase("Repo?t.cs", "lib/Report.cs", true)]
    public void MasksMatchNamesOrWholePaths(string mask, string path, bool expected) =>
        TextSearchQuery.MatchesMask([mask], path).Test().Be(expected);

    [TestCase("../*.cs")]
    [TestCase(":(top)*.cs")]
    [TestCase("*.cs;rm")]
    public async Task MasksMustBeSimplePatterns(string mask)
    {
        using var fixture = Repository();
        var failure = await new Func<Task>(() => Search().SearchAsync(fixture.Root, new("total", FileMasks: [mask]))).Test().ThrowAsync<InspectionException>();
        failure.Which(error => error.Code.Test().Be("invalid_text_search"));
    }

    [Test]
    public async Task TheCommandLineSearchesTextAsJson()
    {
        using var fixture = Repository();
        using var output = new StringWriter();
        var git = new GitInspector();
        (await CommandLine.RunAsync(["search-text", fixture.Root, "total", "--source", "committed", "--mask", "*.md", "--whole-word"], output,
            new InspectionService(git), textSearch: Search())).Test().Be(0);
        using var json = JsonDocument.Parse(output.ToString());
        var data = json.RootElement.GetProperty("data");
        data.GetProperty("matches")[0].GetProperty("path").GetString().Test().Be("notes.md");
        data.GetProperty("source").GetString().Test().Be("committed");
        using var failure = new StringWriter();
        (await CommandLine.RunAsync(["search-text", fixture.Root, "total", "--source", "elsewhere"], failure, new InspectionService(git), textSearch: Search()) != 0).Test().BeTrue();
    }
}
