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
        string.Join(",", split.After.HunkLines).Test().Be("1,2");
        string.Join(",", split.Before.HunkLines).Test().Be("1,2");
        Rows(split.After.Text)[1].Test().Be("⋯ 898 unchanged lines");
        Rows(split.Before.Text)[1].Test().Be("⋯ 898 unchanged lines");
        split.After.Lines[3].NewLine!.Value.Test().Be(900);
        split.Before.Lines.Count.Test().Be(1);
        split.Blocks.Single().Test().Be(new DiffBlock(3, 0, 3, 1, DiffBlockKind.Added));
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
