using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Domain;

namespace Treesi.Desktop.Tests;

[TestFixture]
public sealed class SplitDiffTests
{
    [Test]
    public void EachSideShowsOnlyItsOwnLinesAndABlockConnectsThem()
    {
        var split = SplitDiff.Create(new FileDiff("sample", Comparison.WorkingTree, "", false,
        [new DiffHunk("@@ -10,3 +10,4 @@", [
            new DiffLine(DiffLineKind.Context, 10, 10, "context"),
            new DiffLine(DiffLineKind.Removed, 11, null, "old"),
            new DiffLine(DiffLineKind.Added, null, 11, "new"),
            new DiffLine(DiffLineKind.Added, null, 12, "extra"),
            new DiffLine(DiffLineKind.Context, 12, 13, "tail") ])]));
        // No filler rows: the left side has one changed line, the right side two.
        Rows(split.Before.Text)[2].Test().Be("-old");
        Rows(split.Before.Text)[3].Test().Be(" tail");
        Rows(split.After.Text)[3].Test().Be("+extra");
        Rows(split.After.Text)[4].Test().Be(" tail");
        split.Before.Lines[4].OldLine!.Value.Test().Be(12);
        split.After.Lines[5].NewLine!.Value.Test().Be(13);
        split.Blocks.Single().Test().Be(new DiffBlock(3, 1, 3, 2, DiffBlockKind.Modified));
        split.Before.RowKinds![3].Test().Be(DiffBlockKind.Modified);
        split.After.RowKinds![4].Test().Be(DiffBlockKind.Modified);
        split.Before.RowKinds.ContainsKey(4).Test().BeFalse();
    }

    [Test]
    public void RowsMapAcrossSidesOneToOneOutsideBlocksAndProportionallyInside()
    {
        var split = SplitDiff.Create(new FileDiff("sample", Comparison.WorkingTree, "", false,
        [new DiffHunk("@@ -10,3 +10,4 @@", [
            new DiffLine(DiffLineKind.Context, 10, 10, "context"),
            new DiffLine(DiffLineKind.Removed, 11, null, "old"),
            new DiffLine(DiffLineKind.Added, null, 11, "new"),
            new DiffLine(DiffLineKind.Added, null, 12, "extra"),
            new DiffLine(DiffLineKind.Context, 12, 13, "tail") ])]));
        split.MapRow(2, fromBefore: true).Test().Be(2);
        split.MapRow(3.5, fromBefore: true).Test().Be(4);
        split.MapRow(4, fromBefore: true).Test().Be(5);
        split.MapRow(4.5, fromBefore: false).Test().Be(3.75);
        split.MapRow(5, fromBefore: false).Test().Be(4);
    }

    [TestCase(DiffLineKind.Added, DiffBlockKind.Added)]
    [TestCase(DiffLineKind.Removed, DiffBlockKind.Deleted)]
    public void OneSidedChangesLeaveTheOppositeSideWithoutRows(DiffLineKind kind, DiffBlockKind expected)
    {
        var split = SplitDiff.Create(new FileDiff("sample", Comparison.WorkingTree, "", false,
        [new DiffHunk("@@ -0,0 +1 @@", [new DiffLine(kind, kind == DiffLineKind.Removed ? 1 : null,
            kind == DiffLineKind.Added ? 1 : null, "content")])]));
        var absent = kind == DiffLineKind.Added ? split.Before : split.After;
        var present = kind == DiffLineKind.Added ? split.After : split.Before;
        absent.Text.Test().Be("");
        absent.Lines.Count.Test().Be(0);
        present.Lines[1].Text.Test().Be("content");
        var block = split.Blocks.Single();
        block.Kind.Test().Be(expected);
        // The empty side stays at its insertion point while the other side moves through the block.
        split.MapRow(1.5, fromBefore: kind == DiffLineKind.Removed).Test().Be(1);
    }

    [Test]
    public void MultipleHunksKeepGapsExplicitAndDoNotInventSourceLines()
    {
        var split = SplitDiff.Create(new FileDiff("sample", Comparison.Head, "", false,
        [new DiffHunk("@@ -1 +1 @@", [new DiffLine(DiffLineKind.Context, 1, 1, "first")]),
         new DiffHunk("@@ -900 +900 @@", [new DiffLine(DiffLineKind.Added, null, 900, "last")])]));
        string.Join(",", split.After.HunkStarts!).Test().Be("1,2");
        string.Join(",", split.Before.HunkStarts!).Test().Be("1,2");
        // Only the second hunk changes anything, so it is the one block.
        string.Join(",", split.After.HunkLines).Test().Be("3");
        Rows(split.After.Text)[1].Test().Be("⋯ 898 unchanged lines");
        Rows(split.Before.Text)[1].Test().Be("⋯ 898 unchanged lines");
        split.After.Lines[3].NewLine!.Value.Test().Be(900);
        split.Before.Lines.Count.Test().Be(1);
        split.Blocks.Single().Test().Be(new DiffBlock(3, 0, 3, 1, DiffBlockKind.Added));
    }

    private static SplitDiff ModifiedSample() => SplitDiff.Create(new FileDiff("sample", Comparison.WorkingTree, "", false,
    [new DiffHunk("@@ -10,3 +10,4 @@", [
        new DiffLine(DiffLineKind.Context, 10, 10, "context"),
        new DiffLine(DiffLineKind.Removed, 11, null, "old"),
        new DiffLine(DiffLineKind.Added, null, 11, "new"),
        new DiffLine(DiffLineKind.Added, null, 12, "extra"),
        new DiffLine(DiffLineKind.Context, 12, 13, "tail") ])]));

    [Test]
    public void VisualMappingWithUniformRowsMatchesRowMapping()
    {
        var split = ModifiedSample();
        const double h = 20;
        // Each side starts with the hunk separator row.
        var before = new FixedRows(h, h, h, h, h);
        var after = new FixedRows(h, h, h, h, h, h);
        for (var y = 0.0; y <= 140; y += 3.7)
        {
            foreach (var fromBefore in new[] { true, false })
            {
                var expected = (split.MapRow(y / h + 1, fromBefore) - 1) * h;
                var actual = fromBefore ? split.MapVisual(y, true, before, after) : split.MapVisual(y, false, after, before);
                Math.Abs(actual - expected).Test().BeLessThan(1e-9);
            }
        }
    }

    [Test]
    public void WrappedContextRowsMapByTheirOwnHeight()
    {
        var split = SplitDiff.Create(new FileDiff("sample", Comparison.WorkingTree, "", false,
        [new DiffHunk("@@ -1,3 +1,3 @@", [
            new DiffLine(DiffLineKind.Context, 1, 1, "a"),
            new DiffLine(DiffLineKind.Context, 2, 2, "b"),
            new DiffLine(DiffLineKind.Context, 3, 3, "c")])]));
        var side = new FixedRows(20, 20, 60, 20);
        split.MapVisual(50, true, side, side).Test().Be(50);
        split.MapVisual(85, false, side, side).Test().Be(85);
    }

    [Test]
    public void InsideABlockTheSidesMapByPixelFraction()
    {
        var split = ModifiedSample();
        // The leading 20 px row is the hunk separator, so every position is the brief's value plus 20.
        var before = new FixedRows(20, 20, 20, 20, 20);
        var after = new FixedRows(20, 20, 20, 80, 20, 20);
        split.MapVisual(50, true, before, after).Test().Be(90);
        split.MapVisual(90, false, after, before).Test().Be(50);
        split.MapVisual(65, true, before, after).Test().Be(145);
    }

    [Test]
    public void AnInsertionPointHoldsTheOtherSideAtTheBlockStart()
    {
        var split = SplitDiff.Create(new FileDiff("sample", Comparison.WorkingTree, "", false,
        [new DiffHunk("@@ -1 +1,2 @@", [
            new DiffLine(DiffLineKind.Context, 1, 1, "context"),
            new DiffLine(DiffLineKind.Added, null, 2, "new")])]));
        var before = new FixedRows(20, 20);
        var after = new FixedRows(20, 20, 40);
        foreach (var y in new[] { 20.0, 25, 39.5, 59 })
            split.MapVisual(y, false, after, before).Test().Be(before.Top(2));
    }

    [Test]
    public void RowsBeyondTheDocumentExtrapolateWithTheDefaultHeight()
    {
        var split = SplitDiff.Create(new FileDiff("sample", Comparison.WorkingTree, "", false,
        [new DiffHunk("@@ -1,2 +1,2 @@", [
            new DiffLine(DiffLineKind.Context, 1, 1, "a"),
            new DiffLine(DiffLineKind.Context, 2, 2, "b")])]));
        var side = new FixedRows(20, 20, 60);
        split.MapVisual(110, true, side, side).Test().Be(110);
    }

    private sealed class FixedRows(double defaultHeight, params double[] heights) : IRowGeometry
    {
        public int LineCount => heights.Length;
        public double DefaultHeight => defaultHeight;

        public double Top(int row)
        {
            if (row < 1) return (row - 1) * defaultHeight;
            var top = 0.0;
            for (var index = 0; index < Math.Min(row - 1, heights.Length); index++) top += heights[index];
            return row - 1 > heights.Length ? top + (row - 1 - heights.Length) * defaultHeight : top;
        }

        public int RowAt(double y)
        {
            var row = 1;
            while (row < LineCount && Top(row + 1) <= y) row++;
            return row;
        }
    }

    private static string[] Rows(string text) => text.Replace("\r", "").Split('\n');

    [Test]
    public void MissingNewlineMetadataBelongsToItsOriginalSide()
    {
        var split = SplitDiff.Create(new FileDiff("sample", Comparison.WorkingTree, "", false,
        [new DiffHunk("@@ -1 +1 @@", [new DiffLine(DiffLineKind.Removed, 1, null, "old"),
            new DiffLine(DiffLineKind.Metadata, null, null, "\\ No newline at end of file"),
            new DiffLine(DiffLineKind.Added, null, 1, "new")])]));
        split.Before.Text.Contains("No newline", StringComparison.Ordinal).Test().BeTrue();
        split.After.Text.Contains("No newline", StringComparison.Ordinal).Test().BeFalse();
        split.Before.Lines[2].Kind.Test().Be(DiffLineKind.Metadata);
        // The marker is not a changed line, so one removal and one addition still read as a modification.
        split.Blocks.Single().Kind.Test().Be(DiffBlockKind.Modified);
    }
}
