using System.Text;

namespace Treesi.Domain;

/// <summary>
/// Merges the two sides of a conflict word by word when their edits stay apart. Used to find conflicts that are
/// simple enough to resolve without asking.
/// </summary>
public static class WordMerge
{
    /// <summary>The most tokens any side may have; larger conflicts are never merged automatically.</summary>
    public const int MaxTokens = 4_000;

    /// <summary>
    /// Merges <paramref name="current"/> and <paramref name="incoming"/> against <paramref name="base"/>. Tokens are runs
    /// of letters, digits and underscores, runs of whitespace (line breaks included), or single other characters. Each
    /// side's edits come from a token LCS with the base. Returns false, with an empty <paramref name="merged"/>, when an
    /// edit on one side overlaps or touches (no base token between them, or the same insertion point) an edit on the
    /// other side that is not identical, or when any side has more than <see cref="MaxTokens"/> tokens.
    /// </summary>
    public static bool TryMerge(string @base, string current, string incoming, out string merged)
    {
        ArgumentNullException.ThrowIfNull(@base);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(incoming);
        merged = string.Empty;
        var baseTokens = Tokenize(@base);
        var currentTokens = Tokenize(current);
        var incomingTokens = Tokenize(incoming);
        if (baseTokens is null || currentTokens is null || incomingTokens is null) return false;

        var currentEdits = Edits(baseTokens, currentTokens);
        var incomingEdits = Edits(baseTokens, incomingTokens);
        var edits = new List<Edit>(currentEdits.Count + incomingEdits.Count);
        int c = 0, i = 0;
        while (c < currentEdits.Count || i < incomingEdits.Count)
        {
            if (c == currentEdits.Count) { edits.Add(incomingEdits[i++]); continue; }
            if (i == incomingEdits.Count) { edits.Add(currentEdits[c++]); continue; }
            var mine = currentEdits[c];
            var theirs = incomingEdits[i];
            if (mine.Touches(theirs))
            {
                if (!mine.SameAs(theirs)) return false;
                edits.Add(mine);
                c++;
                i++;
            }
            else if (mine.Start < theirs.Start) { edits.Add(mine); c++; }
            else { edits.Add(theirs); i++; }
        }

        var text = new StringBuilder(Math.Max(current.Length, incoming.Length));
        var at = 0;
        foreach (var edit in edits)
        {
            for (; at < edit.Start; at++) text.Append(baseTokens[at]);
            foreach (var token in edit.Added) text.Append(token);
            at = edit.End;
        }
        for (; at < baseTokens.Count; at++) text.Append(baseTokens[at]);
        merged = text.ToString();
        return true;
    }

    // Null when the text has more than MaxTokens tokens.
    private static List<string>? Tokenize(string text)
    {
        var tokens = new List<string>();
        for (var start = 0; start < text.Length;)
        {
            if (tokens.Count == MaxTokens) return null;
            var kind = Kind(text[start]);
            var end = start + 1;
            if (kind != TokenKind.Other)
                while (end < text.Length && Kind(text[end]) == kind) end++;
            else if (char.IsHighSurrogate(text[start]) && end < text.Length && char.IsLowSurrogate(text[end])) end++;
            tokens.Add(text[start..end]);
            start = end;
        }
        return tokens;
    }

    private static TokenKind Kind(char character) =>
        char.IsLetterOrDigit(character) || character == '_' ? TokenKind.Word
        : char.IsWhiteSpace(character) ? TokenKind.Space
        : TokenKind.Other;

    // The side's edits against the base, in base order, from a token LCS. Matching is greedy from the start (common
    // prefix and suffix first, then the LCS walked forwards), so an edit sits as late as an equally long match allows.
    private static List<Edit> Edits(List<string> baseTokens, List<string> side)
    {
        var prefix = 0;
        while (prefix < baseTokens.Count && prefix < side.Count && baseTokens[prefix] == side[prefix]) prefix++;
        var suffix = 0;
        while (suffix < baseTokens.Count - prefix && suffix < side.Count - prefix
            && baseTokens[^(suffix + 1)] == side[^(suffix + 1)]) suffix++;

        var n = baseTokens.Count - prefix - suffix;
        var m = side.Count - prefix - suffix;
        var edits = new List<Edit>();
        if (n == 0 && m == 0) return edits;

        // lengths[x, y]: LCS length of base[prefix + x..] and side[prefix + y..] within the middle stretch. Token
        // counts are capped at MaxTokens, so lengths fit a ushort.
        var lengths = new ushort[n + 1, m + 1];
        for (var x = n - 1; x >= 0; x--)
            for (var y = m - 1; y >= 0; y--)
                lengths[x, y] = baseTokens[prefix + x] == side[prefix + y]
                    ? (ushort)(lengths[x + 1, y + 1] + 1)
                    : Math.Max(lengths[x + 1, y], lengths[x, y + 1]);

        int a = 0, b = 0, editBase = 0, editSide = 0;
        while (a < n || b < m)
        {
            if (a < n && b < m && baseTokens[prefix + a] == side[prefix + b])
            {
                AddEdit(edits, prefix, editBase, a, side, editSide, b);
                a++;
                b++;
                editBase = a;
                editSide = b;
            }
            else if (b == m || (a < n && lengths[a + 1, b] >= lengths[a, b + 1])) a++;
            else b++;
        }
        AddEdit(edits, prefix, editBase, n, side, editSide, m);
        return edits;
    }

    private static void AddEdit(List<Edit> edits, int prefix, int baseStart, int baseEnd, List<string> side, int sideStart, int sideEnd)
    {
        if (baseStart == baseEnd && sideStart == sideEnd) return;
        edits.Add(new Edit(prefix + baseStart, prefix + baseEnd, side.GetRange(prefix + sideStart, sideEnd - sideStart)));
    }

    private enum TokenKind { Word, Space, Other }

    // Replaces base tokens [Start, End) with Added.
    private sealed record Edit(int Start, int End, IReadOnlyList<string> Added)
    {
        // Overlapping, adjacent or at the same insertion point: no untouched base token between the two edits.
        public bool Touches(Edit other) => Start <= other.End && other.Start <= End;

        public bool SameAs(Edit other) => Start == other.Start && End == other.End && Added.SequenceEqual(other.Added, StringComparer.Ordinal);
    }
}
