using AvaloniaEdit.Document;
using Treesi.Domain;

namespace Treesi.Desktop.Merging;

/// <summary>
/// The changes of one editor operation on the result, such as a key, Enter with its indent, or Tab over several lines,
/// gathered so they map onto the session once. The editor reports each change against the text as the previous change
/// left it; the group keeps them as hunks that know both where they are now and where they were in the result of
/// <see cref="Snapshot"/>, the session the operation started from. Changes that overlap or touch become one hunk, and
/// the text between hunks is the snapshot's own.
/// </summary>
internal sealed class ResultChangeGroup(MergeSession snapshot)
{
    // In order and apart: an unchanged character always sits between two hunks.
    private readonly List<Hunk> _hunks = [];

    /// <summary>The session the operation started from; its result was the text before the first change.</summary>
    public MergeSession Snapshot { get; } = snapshot;

    /// <summary>
    /// Adds a change of the current text: <paramref name="removed"/> characters at <paramref name="offset"/> replaced by
    /// <paramref name="inserted"/> characters.
    /// </summary>
    public void Record(int offset, int removed, int inserted)
    {
        // Hunks wholly before the change only shift where the snapshot's text is.
        var first = 0;
        var before = 0;
        while (first < _hunks.Count && _hunks[first].NewEnd < offset)
        {
            before += _hunks[first].Delta;
            first++;
        }
        // Hunks the change overlaps or touches join it.
        int start = offset, end = offset + removed, through = before, last = first;
        for (; last < _hunks.Count && _hunks[last].NewStart <= offset + removed; last++)
        {
            start = Math.Min(start, _hunks[last].NewStart);
            end = Math.Max(end, _hunks[last].NewEnd);
            through += _hunks[last].Delta;
        }
        var oldStart = start - before;
        var hunk = new Hunk(oldStart, end - through - oldStart, start, end - start - removed + inserted);
        _hunks.RemoveRange(first, last - first);
        _hunks.Insert(first, hunk);
        for (var index = first + 1; index < _hunks.Count; index++)
            _hunks[index] = _hunks[index] with { NewStart = _hunks[index].NewStart + inserted - removed };
    }

    /// <summary>
    /// The hunks as changes of the snapshot's result, sorted and apart, with their new text read from
    /// <paramref name="text"/>, the text after the operation. What a hunk left as it was is trimmed, its end first, so a
    /// line break typed after a line stays at the end of that line; a hunk that changed nothing is dropped.
    /// </summary>
    public IReadOnlyList<MergeTextChange> Changes(ITextSource text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var result = Snapshot.Result;
        var changes = new List<MergeTextChange>(_hunks.Count);
        foreach (var hunk in _hunks)
        {
            int oldLength = hunk.OldLength, newLength = hunk.NewLength;
            var suffix = 0;
            while (suffix < oldLength && suffix < newLength
                && result[hunk.OldStart + oldLength - 1 - suffix] == text.GetCharAt(hunk.NewStart + newLength - 1 - suffix)) suffix++;
            oldLength -= suffix; newLength -= suffix;
            var prefix = 0;
            while (prefix < oldLength && prefix < newLength && result[hunk.OldStart + prefix] == text.GetCharAt(hunk.NewStart + prefix)) prefix++;
            oldLength -= prefix; newLength -= prefix;
            if (oldLength == 0 && newLength == 0) continue;
            changes.Add(new MergeTextChange(hunk.OldStart + prefix, oldLength, text.GetText(hunk.NewStart + prefix, newLength)));
        }
        return changes;
    }

    // A stretch of the snapshot's result, OldLength characters at OldStart, that is now NewLength characters at NewStart.
    private sealed record Hunk(int OldStart, int OldLength, int NewStart, int NewLength)
    {
        public int NewEnd => NewStart + NewLength;

        public int Delta => NewLength - OldLength;
    }
}
