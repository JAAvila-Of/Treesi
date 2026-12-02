using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Domain;

namespace Treesi.Desktop.Tests;

[TestFixture]
public sealed class SearchEverywhereRankingTests
{
    private static readonly string[] Paths =
    [
        "src/Treesi.Desktop/MainWindow.Graph.cs",
        "src/Treesi.Desktop/MainWindow.cs",
        "docs/graph/overview.md",
        "Server/Reports/Accionista/AcerosArequipa/REN20370146994.cs",
        "tests/Graph.cs",
    ];

    [Test]
    public void FileNamesOutrankFoldersAndAnExactNameComesFirst()
    {
        var (rows, total) = SearchEverywhereRanking.Files(Paths, "graph.cs", 10);
        rows[0].Title.Test().Be("Graph.cs");
        rows.Select(row => row.Title).Test().Contain("MainWindow.Graph.cs");
        total.Test().Be(rows.Count);
        // Only the name is shown as the title; the folder goes beside it.
        rows[0].Detail.Test().Be("tests");
        rows[0].Highlights.SequenceEqual(Enumerable.Range(0, 8)).Test().BeTrue();
    }

    [Test]
    public void FoldersMatchWhenTheNameAloneDoesNot()
    {
        var (rows, _) = SearchEverywhereRanking.Files(Paths, "accion ren", 10);
        rows.Single().Title.Test().Be("REN20370146994.cs");
        rows.Single().Detail.Test().Be("Server/Reports/Accionista/AcerosArequipa");
    }

    [Test]
    public void TheLimitKeepsTheBestAndReportsHowManyMatched()
    {
        var (rows, total) = SearchEverywhereRanking.Files(Paths, "cs", 2);
        rows.Count.Test().Be(2);
        total.Test().Be(4);
    }

    [Test]
    public void ReferencesUseShortNamesAndTheCurrentBranchLeadsAnEmptySearch()
    {
        GraphReference[] references =
        [
            new("HEAD", new string('a', 40), "head"),
            new("refs/heads/main", new string('a', 40), "branch", true),
            new("refs/heads/feature/report", new string('b', 40), "branch"),
            new("refs/remotes/origin/feature/report", new string('b', 40), "remote"),
            new("refs/tags/v1.0", new string('c', 40), "tag"),
        ];
        var (found, _) = SearchEverywhereRanking.References(references, "report", 10);
        found.Select(row => row.Title).SequenceEqual(["feature/report", "origin/feature/report"]).Test().BeTrue();
        var (empty, _) = SearchEverywhereRanking.References(references, "", 10);
        empty[0].Title.Test().Be("main");
        empty.Any(row => row.Title == "HEAD").Test().BeFalse();
    }

    [Test]
    public void ChangesListEveryChangedFileWhenNothingIsTyped()
    {
        FileChange[] changes = [new("src/b.cs", null, ".", "M"), new("a.md", null, "A", ".")];
        var (rows, total) = SearchEverywhereRanking.Changes(changes, "", 10);
        rows.Select(row => row.Title).SequenceEqual(["a.md", "b.cs"]).Test().BeTrue();
        total.Test().Be(2);
        rows[0].Detail.Test().Be("Repository root");
    }

    [Test]
    public void CommitSubjectsHighlightTheTypedText()
    {
        var result = new CommitSearchResult("C:\\repo", "accion", CommitSearchScope.AllReferences,
            [new(new string('d', 40), "fix: Accionistas totals", "Ana Torres", "2026-11-20T10:00:00+00:00")], false);
        var row = SearchEverywhereRanking.Commits(result, "accion").Single();
        row.Title.Test().Be("fix: Accionistas totals");
        row.Highlights.SequenceEqual([5, 6, 7, 8, 9, 10]).Test().BeTrue();
        row.Meta.Test().Be("ddddddd");
        row.Detail.Contains("Ana Torres", StringComparison.Ordinal).Test().BeTrue();
    }

    private static TextSearchResult Found(params TextSearchMatch[] matches) =>
        new("C:\\repo", "total", TextSearchSource.WorkingCopy, null, matches, false);

    [Test]
    public void TextMatchesShowTheTrimmedLineWithTheMatchHighlightedAndWhereItIs()
    {
        var row = SearchEverywhereRanking.Text(Found(new TextSearchMatch("src/Reports/Report.cs", 42, 9, "    var total = rows.Count;")), new("total")).Single();
        row.Title.Test().Be("var total = rows.Count;");
        row.Highlights.SequenceEqual([4, 5, 6, 7, 8]).Test().BeTrue();
        row.Meta.Test().Be("Report.cs:42");
        row.Detail.Test().Be("src/Reports");
        var hit = (TextHit)row.Target;
        hit.Match.Column.Test().Be(9); hit.Length.Test().Be(5);
    }

    [Test]
    public void LongLinesAreCutAroundTheMatch()
    {
        var line = new string('a', 300) + " total " + new string('b', 300);
        var row = SearchEverywhereRanking.Text(Found(new TextSearchMatch("a.txt", 1, 302, line)), new("total")).Single();
        (row.Title.Length <= 162).Test().BeTrue();
        row.Title.StartsWith('…').Test().BeTrue(); row.Title.EndsWith('…').Test().BeTrue();
        string.Concat(row.Highlights.Select(index => row.Title[index])).Test().Be("total");
    }

    [Test]
    public void LinesKeptOnlyAroundTheMatchShowThatTheyContinue()
    {
        var window = new string('a', 40) + " render(view) " + new string('b', 40);
        var row = SearchEverywhereRanking.Text(Found(new TextSearchMatch("dist/app.js", 1, 1_000_042, window, LineOffset: 1_000_000, ClippedEnd: true)), new("render")).Single();
        row.Title.StartsWith('…').Test().BeTrue(); row.Title.EndsWith('…').Test().BeTrue();
        string.Concat(row.Highlights.Select(index => row.Title[index])).Test().Be("render");
    }

    [Test]
    public void RegularExpressionsHighlightTheirWholeMatch()
    {
        var row = SearchEverywhereRanking.Text(Found(new TextSearchMatch("a.cs", 3, 5, "var Total2 = 0;")), new("[A-Z]otal[0-9]", MatchCase: true, Regex: true)).Single();
        string.Concat(row.Highlights.Select(index => row.Title[index])).Test().Be("Total2");
    }

    [Test]
    public void HighlightSegmentsSplitTitlesAtMatchedLetters()
    {
        var segments = HighlightSegment.Split("MainWindow", [0, 4]);
        segments.Select(segment => (segment.Text, segment.IsMatch)).SequenceEqual([("M", true), ("ain", false), ("W", true), ("indow", false)]).Test().BeTrue();
    }
}
