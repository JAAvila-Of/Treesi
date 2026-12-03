using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Domain;

namespace Treesi.Desktop.Tests;

[TestFixture]
public sealed class DiffDocumentTests
{
    private const string FileHeader = "diff --git a/src/Report.cs b/src/Report.cs\nindex b86e270b5..d1fac0ac2 100644\n--- a/src/Report.cs\n+++ b/src/Report.cs\n";

    private static FileDiff TwoHunks() => new("src/Report.cs", Comparison.WorkingTree,
        FileHeader + "@@ -1,3 +1,3 @@\n first\n-old\n+new\n third\n@@ -60,2 +60,3 @@ namespace Alfa.Reports\n sixty\n+added\n sixty-one\n", false,
        [new DiffHunk("@@ -1,3 +1,3 @@", [
            new DiffLine(DiffLineKind.Context, 1, 1, "first"),
            new DiffLine(DiffLineKind.Removed, 2, null, "old"),
            new DiffLine(DiffLineKind.Added, null, 2, "new"),
            new DiffLine(DiffLineKind.Context, 3, 3, "third")]),
         new DiffHunk("@@ -60,2 +60,3 @@ namespace Alfa.Reports", [
            new DiffLine(DiffLineKind.Context, 60, 60, "sixty"),
            new DiffLine(DiffLineKind.Added, null, 61, "added"),
            new DiffLine(DiffLineKind.Context, 61, 62, "sixty-one")])]);

    private static string[] Rows(string text) => text.Replace("\r", "").Split('\n');

    [Test]
    public void UnifiedTextLeavesOutGitHeadersAndSeparatesHunksByTheLinesTheySkip()
    {
        var document = DiffSourceMap.UnifiedDocument(TwoHunks());
        var rows = Rows(document.Text);
        document.Text.Contains("diff --git", StringComparison.Ordinal).Test().BeFalse();
        document.Text.Contains("index ", StringComparison.Ordinal).Test().BeFalse();
        document.Text.Contains("+++ ", StringComparison.Ordinal).Test().BeFalse();
        document.Text.Contains("@@", StringComparison.Ordinal).Test().BeFalse();
        // The first hunk starts at line 1, so nothing is skipped and no separator precedes it.
        rows[0].Test().Be(" first");
        document.Lines[1].OldLine.Test().Be(1);
        rows[4].Test().Be("⋯ 56 unchanged lines · namespace Alfa.Reports");
        document.Separators!.SequenceEqual([5]).Test().BeTrue();
        document.Lines.ContainsKey(5).Test().BeFalse();
        document.Lines[7].NewLine.Test().Be(61);
        // Navigation moves through runs of changed lines; the hunks stay known for actions that apply them.
        document.HunkLines.SequenceEqual([2, 7]).Test().BeTrue();
        document.HunkStarts!.SequenceEqual([1, 5]).Test().BeTrue();
        DiffSourceMap.Unified(TwoHunks()).Keys.Order().SequenceEqual(document.Lines.Keys.Order()).Test().BeTrue();
        // A removal followed by an addition reads as one modified block; a lone addition reads as added.
        document.RowKinds![2].Test().Be(DiffBlockKind.Modified); document.RowKinds[3].Test().Be(DiffBlockKind.Modified);
        document.RowKinds[7].Test().Be(DiffBlockKind.Added); document.RowKinds.ContainsKey(1).Test().BeFalse();
    }

    [Test]
    public void SplitSidesShareTheSameSeparators()
    {
        var split = SplitDiff.Create(TwoHunks());
        var before = Rows(split.Before.Text); var after = Rows(split.After.Text);
        // The removed and added lines share one row, so the separator is the fourth row on both sides.
        before[0].Test().Be(" first"); after[0].Test().Be(" first");
        before[3].Test().Be("⋯ 56 unchanged lines · namespace Alfa.Reports");
        after[3].Test().Be(before[3]);
        split.Before.Separators!.SequenceEqual([4]).Test().BeTrue();
        split.After.HunkStarts!.SequenceEqual([1, 4]).Test().BeTrue();
        split.After.HunkLines.SequenceEqual(split.After.ChangeLines!).Test().BeTrue();
    }

    [TestCase("@@ -10,3 +10,4 @@", "⋯ 9 unchanged lines")]
    [TestCase("@@ -2 +2 @@", "⋯ 1 unchanged line")]
    [TestCase("@@ -1,2 +1,2 @@ class Report", "class Report")]
    [TestCase("@@ -0,0 +1 @@", null)]
    [TestCase("@@ -1 +1 @@", null)]
    public void TheFirstSeparatorNamesOnlyWhatPrecedesTheHunk(string header, string? expected) =>
        DiffSourceMap.Separator(new FileDiff("a", Comparison.Head, "", false, [new DiffHunk(header, [])]), 0).Test().Be(expected);

    [Test]
    public void AnInsertionAfterALineSkipsThroughThatLine()
    {
        var diff = new FileDiff("a", Comparison.Head, "", false,
            [new DiffHunk("@@ -1,2 +1,2 @@", []), new DiffHunk("@@ -74,0 +75 @@", [])]);
        DiffSourceMap.Separator(diff, 1).Test().Be("⋯ 72 unchanged lines");
    }

    [Test]
    public void PatchesWithoutHunksKeepOnlyMeaningfulGitLines()
    {
        var diff = new FileDiff("tool.sh", Comparison.Head, "diff --git a/tool.sh b/tool.sh\nold mode 100644\nnew mode 100755\n", false, []);
        DiffSourceMap.UnifiedDocument(diff).Text.Test().Be("old mode 100644\nnew mode 100755\n");
        var binary = new FileDiff("logo.png", Comparison.Head, "diff --git a/logo.png b/logo.png\nindex 1..2 100644\nBinary files a/logo.png and b/logo.png differ\n", true, []);
        DiffSourceMap.UnifiedDocument(binary).Text.Test().Be("Binary files a/logo.png and b/logo.png differ\n");
    }
}
