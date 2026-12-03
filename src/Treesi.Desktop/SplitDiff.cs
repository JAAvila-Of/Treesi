using System.Text;
using Treesi.Domain;

namespace Treesi.Desktop;

/// <summary>How a run of changed lines reads: replaced lines, new lines only, or removed lines only.</summary>
public enum DiffBlockKind { Modified, Added, Deleted }

/// <summary>
/// One run of changes in the side-by-side layout. Each side states its first row and how many rows it has;
/// a side with no rows marks where the other side's lines would sit, before <c>Row</c>.
/// </summary>
public sealed record DiffBlock(int BeforeRow, int BeforeCount, int AfterRow, int AfterCount, DiffBlockKind Kind)
{
    public static DiffBlockKind Classify(int removed, int added) =>
        removed > 0 && added > 0 ? DiffBlockKind.Modified : added > 0 ? DiffBlockKind.Added : DiffBlockKind.Deleted;
}

/// <summary>Text shown in a diff editor, the source line behind each row, navigation rows, separators and each changed row's block kind.</summary>
/// <param name="HunkLines">
/// The navigation rows: the first row of each run of changed lines, in every context mode. These are the change blocks
/// the counter and Alt+Up/Down move through.
/// </param>
/// <param name="HunkStarts">
/// The first row of each of the provider's hunks (its separator when it has one), for actions that work on whole hunks,
/// such as staging a block. A hunk can hold several runs.
/// </param>
public sealed record DiffDocument(string Text, IReadOnlyDictionary<int, DiffLine> Lines, IReadOnlyList<int> HunkLines, IReadOnlyList<int>? ChangeLines = null,
    IReadOnlyList<int>? Separators = null, IReadOnlyDictionary<int, DiffBlockKind>? RowKinds = null,
    IReadOnlyDictionary<int, DiffBlockKind>? Insertions = null, IReadOnlyList<int>? HunkStarts = null);

/// <summary>
/// The side-by-side layout: each side shows only its own lines, without filler rows, and <see cref="Blocks"/> connects
/// the runs that differ. Unchanged rows and separators correspond one to one.
/// </summary>
public sealed record SplitDiff(DiffDocument Before, DiffDocument After, IReadOnlyList<DiffBlock> Blocks)
{
    public static SplitDiff Create(FileDiff diff)
    {
        var before = new Side(); var after = new Side();
        var blocks = new List<DiffBlock>();
        for (var hunkIndex = 0; hunkIndex < diff.Hunks.Count; hunkIndex++)
        {
            var hunk = diff.Hunks[hunkIndex];
            before.Hunks.Add(before.Row + 1); after.Hunks.Add(after.Row + 1);
            if (DiffSourceMap.Separator(diff, hunkIndex) is { } separator)
            {
                before.AppendSeparator(separator); after.AppendSeparator(separator);
            }
            for (var index = 0; index < hunk.Lines.Count;)
            {
                var line = hunk.Lines[index];
                if (line.Kind is not (DiffLineKind.Added or DiffLineKind.Removed))
                {
                    before.Append(line); after.Append(line); index++;
                    continue;
                }
                var removed = new List<DiffLine>(); var added = new List<DiffLine>();
                var previousKind = line.Kind;
                while (index < hunk.Lines.Count && hunk.Lines[index].Kind is DiffLineKind.Added or DiffLineKind.Removed or DiffLineKind.Metadata)
                {
                    line = hunk.Lines[index++];
                    if (line.Kind != DiffLineKind.Metadata) previousKind = line.Kind;
                    // A missing-newline marker belongs to the side of the line it follows.
                    (previousKind == DiffLineKind.Removed ? removed : added).Add(line);
                }
                var kind = DiffBlock.Classify(removed.Count(item => item.Kind != DiffLineKind.Metadata), added.Count(item => item.Kind != DiffLineKind.Metadata));
                var block = new DiffBlock(before.Row + 1, removed.Count, after.Row + 1, added.Count, kind);
                before.Changes.Add(block.BeforeRow); after.Changes.Add(block.AfterRow);
                if (removed.Count == 0) before.Insertions[block.BeforeRow] = kind;
                if (added.Count == 0) after.Insertions[block.AfterRow] = kind;
                foreach (var item in removed) before.Append(item, kind);
                foreach (var item in added) after.Append(item, kind);
                blocks.Add(block);
            }
        }
        return new SplitDiff(before.Document(), after.Document(), blocks);
    }

    /// <summary>
    /// Maps a fractional row on one side to the matching row on the other. Unchanged stretches move one to one;
    /// inside a block the position is interpolated, and a side without rows stays at its insertion point.
    /// </summary>
    public double MapRow(double row, bool fromBefore)
    {
        double sourceStart = 1, targetStart = 1;
        foreach (var block in Blocks)
        {
            var (blockSource, sourceCount, blockTarget, targetCount) = fromBefore
                ? (block.BeforeRow, block.BeforeCount, block.AfterRow, block.AfterCount)
                : (block.AfterRow, block.AfterCount, block.BeforeRow, block.BeforeCount);
            if (row < blockSource) return targetStart + (row - sourceStart);
            if (row < blockSource + sourceCount)
                return blockTarget + (targetCount == 0 ? 0 : (row - blockSource) * targetCount / sourceCount);
            sourceStart = blockSource + sourceCount; targetStart = blockTarget + targetCount;
        }
        return targetStart + (row - sourceStart);
    }

    /// <summary>
    /// Maps a vertical position on one side to the matching position on the other, in pixels, so wrapped rows keep
    /// their own height. Unchanged rows correspond one to one and keep their fraction; inside a block the position
    /// moves by pixel fraction, and a side without rows stays at its insertion point.
    /// </summary>
    internal double MapVisual(double y, bool fromBefore, IRowGeometry source, IRowGeometry target) => MapVisual(Blocks, y, fromBefore, source, target);

    /// <summary>
    /// <see cref="MapVisual(double, bool, IRowGeometry, IRowGeometry)"/> through any run of blocks in row order, such as
    /// the regions of a merge between one side and its result.
    /// </summary>
    internal static double MapVisual(IReadOnlyList<DiffBlock> blocks, double y, bool fromBefore, IRowGeometry source, IRowGeometry target)
    {
        if (source.LineCount == 0 || target.LineCount == 0) return y;
        var row = source.RowAt(y);
        var rowTop = source.Top(row);
        var fraction = (y - rowTop) / Math.Max(source.Top(row + 1) - rowTop, 1e-6);
        int sourceStart = 1, targetStart = 1;
        foreach (var block in blocks)
        {
            var (blockSource, sourceCount, blockTarget, targetCount) = fromBefore
                ? (block.BeforeRow, block.BeforeCount, block.AfterRow, block.AfterCount)
                : (block.AfterRow, block.AfterCount, block.BeforeRow, block.BeforeCount);
            if (row < blockSource) return AtFraction(targetStart + (row - sourceStart));
            if (row < blockSource + sourceCount)
            {
                var blockTop = source.Top(blockSource);
                var progress = (y - blockTop) / Math.Max(source.Top(blockSource + sourceCount) - blockTop, 1e-6);
                var targetTop = target.Top(blockTarget);
                return targetCount == 0 ? targetTop : targetTop + progress * (target.Top(blockTarget + targetCount) - targetTop);
            }
            sourceStart = blockSource + sourceCount; targetStart = blockTarget + targetCount;
        }
        return AtFraction(targetStart + (row - sourceStart));

        double AtFraction(int targetRow)
        {
            var top = target.Top(targetRow);
            return top + fraction * (target.Top(targetRow + 1) - top);
        }
    }

    private sealed class Side
    {
        private readonly StringBuilder _text = new();
        private readonly Dictionary<int, DiffLine> _lines = [];
        private readonly Dictionary<int, DiffBlockKind> _kinds = [];
        private readonly List<int> _separators = [];
        public int Row { get; private set; }
        public List<int> Hunks { get; } = [];
        public List<int> Changes { get; } = [];
        public Dictionary<int, DiffBlockKind> Insertions { get; } = [];

        public void AppendSeparator(string text) { _text.AppendLine(text); _separators.Add(++Row); }

        public void Append(DiffLine line, DiffBlockKind? kind = null)
        {
            _text.AppendLine(DiffSourceMap.Display(line)); _lines[++Row] = line;
            if (kind is { } value) _kinds[Row] = value;
        }

        public DiffDocument Document() => new(_text.ToString(), _lines, Changes, Changes, _separators, _kinds, Insertions, Hunks);
    }
}
