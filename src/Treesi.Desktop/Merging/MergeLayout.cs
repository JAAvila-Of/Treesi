using System.Runtime.CompilerServices;
using Treesi.Domain;

namespace Treesi.Desktop.Merging;

/// <summary>A run of rows in one pane: the first row, from 1, and how many rows it has. A run without rows sits before <see cref="Start"/>.</summary>
public readonly record struct MergeRows(int Start, int Count);

/// <summary>
/// Where each region of a merge sits in the three panes. Every pane shows only its own lines, without filler rows, so a
/// region can be taller in one pane than in another; the channels and the scrolling join regions across panes instead.
/// </summary>
public sealed class MergeLayout
{
    private MergeLayout(IReadOnlyList<MergeRows> current, IReadOnlyList<MergeRows> result, IReadOnlyList<MergeRows> incoming, IReadOnlyList<bool> linked)
    {
        Current = current; Result = result; Incoming = incoming; _linked = linked;
    }

    // Whether a region joins the panes as a block whatever its rows: a change, a conflict or a hand edit.
    private readonly IReadOnlyList<bool> _linked;
    private IReadOnlyList<DiffBlock>? _currentBlocks, _incomingBlocks;

    /// <summary>Each region's rows in the current side, which shows the current text of every region.</summary>
    public IReadOnlyList<MergeRows> Current { get; }

    /// <summary>Each region's rows in the result, which shows the session's text of every region.</summary>
    public IReadOnlyList<MergeRows> Result { get; }

    /// <summary>Each region's rows in the incoming side, which shows the incoming text of every region.</summary>
    public IReadOnlyList<MergeRows> Incoming { get; }

    public static MergeLayout Create(MergeSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var states = session.Regions;
        return new(Runs(states.Select(state => state.Region.Current)), ResultRuns(states.Select(state => state.Text)),
            Runs(states.Select(state => state.Region.Incoming)), states.Select(Linked).ToArray());
    }

    /// <summary>The rows of one side.</summary>
    public IReadOnlyList<MergeRows> Side(MergeSide side) => side == MergeSide.Current ? Current : Incoming;

    /// <summary>
    /// Every changed, conflicting or hand-edited region, and any other region whose rows differ between
    /// <paramref name="side"/> and the result, as a block from the side's rows (before) to the result's rows (after), so
    /// rows between blocks correspond one to one and rows inside a block are interpolated.
    /// </summary>
    public IReadOnlyList<DiffBlock> Blocks(MergeSide side) => side == MergeSide.Current
        ? _currentBlocks ??= CreateBlocks(side)
        : _incomingBlocks ??= CreateBlocks(side);

    private DiffBlock[] CreateBlocks(MergeSide side)
    {
        var rows = Side(side);
        var blocks = new List<DiffBlock>();
        for (var index = 0; index < _linked.Count; index++)
        {
            var (from, to) = (rows[index], Result[index]);
            if (!_linked[index] && from.Count == to.Count) continue;
            blocks.Add(new DiffBlock(from.Start, from.Count, to.Start, to.Count, DiffBlock.Classify(from.Count, to.Count)));
        }
        return [.. blocks];
    }

    /// <summary>
    /// Whether a region always joins the panes as a block: anything but untouched unchanged text. Typing into unchanged
    /// text makes it an edited region whose rows in the result no longer match the sides'.
    /// </summary>
    internal static bool Linked(MergeRegionState state) =>
        state.Region.Kind != MergeRegionKind.Unchanged || state.Status == MergeRegionStatus.Edited;

    // The result's rows. A decided conflict after an unterminated line starts with the break that ends that line, so it
    // adds no row of its own for it: the line it ends is already counted by the region before.
    private static MergeRows[] ResultRuns(IEnumerable<string> texts)
    {
        var runs = new List<MergeRows>();
        var row = 1;
        var unterminated = false;
        foreach (var text in texts)
        {
            var count = CachedLines(text);
            if (unterminated && text.Length > 0 && text[0] is '\n' or '\r') count--;
            runs.Add(new MergeRows(row, count));
            row += count;
            if (text.Length > 0) unterminated = text[^1] is not ('\n' or '\r');
        }
        return [.. runs];
    }

    private static MergeRows[] Runs(IEnumerable<string> texts)
    {
        var runs = new List<MergeRows>();
        var row = 1;
        foreach (var text in texts)
        {
            var count = CachedLines(text);
            runs.Add(new MergeRows(row, count));
            row += count;
        }
        return [.. runs];
    }

    // Sessions derived from one another share the texts of every region they did not change, so each text is counted
    // once: a hand edit in a large file counts only the region it changed.
    private static readonly ConditionalWeakTable<string, StrongBox<int>> Counted = new();

    private static int CachedLines(string text) =>
        text.Length < 256 ? Lines(text) : Counted.GetValue(text, static key => new StrongBox<int>(Lines(key))).Value;

    /// <summary>Lines in a run of whole lines, counting CR LF, LF and a lone CR as breaks the way the editor does; a last line without a break counts too.</summary>
    internal static int Lines(string text)
    {
        var count = 0;
        var rest = text.AsSpan();
        while (rest.IndexOfAny('\r', '\n') is var found and >= 0)
        {
            count++;
            var crlf = rest[found] == '\r' && found + 1 < rest.Length && rest[found + 1] == '\n';
            rest = rest[(found + (crlf ? 2 : 1))..];
        }
        return text.Length > 0 && text[^1] is not ('\n' or '\r') ? count + 1 : count;
    }
}
