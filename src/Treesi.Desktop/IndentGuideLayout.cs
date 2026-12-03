using AvaloniaEdit.Document;

namespace Treesi.Desktop;

/// <summary>The width of one indentation level, in columns, and whether the text indents with tabs.</summary>
internal readonly record struct IndentUnit(int Size, bool Tabs)
{
    /// <summary>The column where the text of <paramref name="level"/> begins, given the column where code starts.</summary>
    public int GuideColumn(int contentStart, int level)
    {
        var size = Math.Max(1, Size);
        var column = contentStart;
        for (var i = 0; i < level; i++)
            column = Tabs ? (column / size + 1) * size : column + size;
        return column;
    }
}

/// <summary>The innermost block around the caret: its guide level and the rows (1-based, inclusive) it spans.</summary>
internal readonly record struct ActiveGuide(int Level, int FirstRow, int LastRow);

/// <summary>Tells the layout where the code of a row starts, so presentation prefixes such as diff markers are not indentation.</summary>
internal interface IIndentRowSource
{
    /// <summary>
    /// A column; <see cref="IndentGuideLayout.BreakRow"/> for a row that ends indentation runs; or
    /// <see cref="IndentGuideLayout.BlankRow"/> for a row with no code of its own, such as diff metadata, which keeps its
    /// block's depth for the rows around it but draws no guide.
    /// </summary>
    int ContentStart(int row);
}

/// <summary>Infers indentation levels lazily and with bounded scans. Rows are 1-based document line numbers.</summary>
internal sealed class IndentGuideLayout
{
    public const int BreakRow = -1, BlankRow = -2, DefaultSize = 4, SampleLimit = 2_000, ScanLimit = 200, ActiveScanLimit = 5_000;

    private readonly TextDocument _document;
    private readonly IIndentRowSource? _rows;
    private readonly int _tabSize;
    private readonly Dictionary<int, int> _depths = [];
    private IndentUnit? _unit;

    /// <param name="unit">The unit already inferred for this text, kept across small edits so typing never samples again.</param>
    public IndentGuideLayout(TextDocument document, IIndentRowSource? rows, int tabSize, IndentUnit? unit = null)
    {
        _document = document;
        _rows = rows;
        _tabSize = Math.Max(1, tabSize);
        _unit = unit;
    }

    /// <summary>The unit, once it has been inferred or given.</summary>
    public IndentUnit? KnownUnit => _unit;

    public int RowsMeasured { get; private set; }

    public void ResetCounter() => RowsMeasured = 0;

    public IndentUnit Unit => _unit ??= Infer();

    private enum Kind { Code, Blank, Break }

    private readonly record struct Measure(Kind Kind, int ContentStart, int Column, bool TabLed, bool Indented);

    private Measure MeasureRow(int row)
    {
        if (row < 1 || row > _document.LineCount) return new(Kind.Break, 0, 0, false, false);
        var start = _rows?.ContentStart(row) ?? 0;
        if (start == BreakRow) return new(Kind.Break, 0, 0, false, false);
        if (start == BlankRow || start < 0) return new(Kind.Blank, 0, 0, false, false);
        var line = _document.GetLineByNumber(row);
        RowsMeasured++;
        var column = start;
        var tabLed = false;
        var indented = false;
        for (var i = start; i < line.Length; i++)
        {
            var c = _document.GetCharAt(line.Offset + i);
            if (c == ' ') column++;
            else if (c == '\t')
            {
                if (!indented) tabLed = true;
                column = (column / _tabSize + 1) * _tabSize;
            }
            else
            {
                return new(Kind.Code, start, column, tabLed, indented);
            }
            indented = true;
        }
        return new(Kind.Blank, start, 0, false, false);
    }

    private IndentUnit Infer()
    {
        var rows = new List<Measure>();
        var segments = new List<int>();
        var segment = 0;
        var examined = 0;
        for (var row = 1; row <= _document.LineCount && rows.Count < SampleLimit && examined < SampleLimit * 4; row++, examined++)
        {
            var measure = MeasureRow(row);
            if (measure.Kind == Kind.Break) segment++;
            else if (measure.Kind == Kind.Code)
            {
                rows.Add(measure);
                segments.Add(segment);
            }
        }

        var indentedRows = rows.Count(r => r.Indented);
        if (indentedRows == 0) return new IndentUnit(DefaultSize, false);
        if (rows.Count(r => r.TabLed) * 2 >= indentedRows) return new IndentUnit(_tabSize, true);

        // Space-led rows only, as (segment, column relative to where code starts). Rows across a break are never neighbours.
        var sequence = new List<(int Segment, int Column)>();
        for (var i = 0; i < rows.Count; i++)
            if (!rows[i].TabLed) sequence.Add((segments[i], rows[i].Column - rows[i].ContentStart));

        var indented = sequence.Where(r => r.Column > 0).Select(r => r.Column).ToList();
        if (indented.Count == 0) return new IndentUnit(DefaultSize, false);

        // A parent opens a deeper row; its step is the increase. Only parents that are indented say anything about the grid.
        var steps = new List<int>();
        var parents = new List<int>();
        for (var i = 0; i + 1 < sequence.Count; i++)
        {
            if (sequence[i].Segment != sequence[i + 1].Segment || sequence[i + 1].Column <= sequence[i].Column) continue;
            steps.Add(sequence[i + 1].Column - sequence[i].Column);
            if (sequence[i].Column > 0) parents.Add(sequence[i].Column);
        }

        bool Share(Func<int, bool> test, int percent) => indented.Count(test) * 100 >= indented.Count * percent;
        bool Aligned(int size) => parents.Count == 0 || parents.Count(c => c % size != 0) * 4 < parents.Count;

        if (Share(c => c % 8 == 0, 70) && steps.Contains(8) && Aligned(8) && parents.Count > 0) return new IndentUnit(8, false);
        if (Share(c => c % 4 == 0, 50) && Aligned(4)) return new IndentUnit(4, false);
        if (Share(c => c % 3 == 0, 70) && steps.Contains(3) && Aligned(3) && parents.Count > 0) return new IndentUnit(3, false);
        if (Share(c => c % 2 == 0, 70) && steps.Contains(2)) return new IndentUnit(2, false);
        return new IndentUnit(DefaultSize, false);
    }

    public int Depth(int row)
    {
        if (_depths.TryGetValue(row, out var cached)) return cached;
        var depth = ComputeDepth(row);
        _depths[row] = depth;
        return depth;
    }

    private int ComputeDepth(int row)
    {
        var measure = MeasureRow(row);
        if (measure.Kind == Kind.Break) return 0;
        if (measure.Kind == Kind.Code) return CodeDepth(measure);
        return Math.Min(NeighbourDepth(row, -1), NeighbourDepth(row, 1));
    }

    private int CodeDepth(Measure measure)
    {
        var unit = Unit;
        var level = 0;
        while (unit.GuideColumn(measure.ContentStart, level + 1) <= measure.Column) level++;
        return level;
    }

    /// <summary>The depth of the nearest code row in a direction, or 0 at a break, the scan limit or the document edge.</summary>
    private int NeighbourDepth(int row, int step)
    {
        var other = NearestCode(row, step);
        return other < 0 ? 0 : Depth(other);
    }

    private int NearestCode(int row, int step)
    {
        for (var i = 1; i <= ScanLimit; i++)
        {
            var candidate = row + step * i;
            if (candidate < 1 || candidate > _document.LineCount) return -1;
            var kind = MeasureRow(candidate).Kind;
            if (kind == Kind.Break) return -1;
            if (kind == Kind.Code) return candidate;
        }
        return -1;
    }

    public ActiveGuide? Active(int firstRow, int lastRow)
    {
        var count = _document.LineCount;
        if (count == 0) return null;
        firstRow = Math.Clamp(firstRow, 1, count);
        lastRow = Math.Clamp(lastRow, firstRow, count);
        var k = Math.Min(Level(firstRow), Level(lastRow));
        if (k < 0) return null;

        var anchor = firstRow;
        if (Depth(anchor) <= k)
        {
            anchor = NearestCode(firstRow, 1);
            if (anchor < 0 || Depth(anchor) <= k) return null;
        }

        // A break has depth 0, never deeper than k, so the depth test alone stops the block there.
        var first = anchor;
        for (var i = 0; i < ActiveScanLimit && first > 1 && Depth(first - 1) > k; i++) first--;
        var last = anchor;
        for (var i = 0; i < ActiveScanLimit && last < count && Depth(last + 1) > k; i++) last++;
        return new ActiveGuide(k, first, last);
    }

    private int Level(int row)
    {
        var depth = Depth(row);
        var next = NearestCode(row, 1);
        return next >= 0 && Depth(next) > depth ? depth : depth - 1;
    }
}
