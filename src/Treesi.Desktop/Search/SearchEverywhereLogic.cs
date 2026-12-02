using Avalonia.Input;

namespace Treesi.Desktop;

/// <summary>The kinds of result the global search finds; <see cref="All"/> shows the best of each.</summary>
public enum SearchCategory { All, Files, Changes, References, Commits, Text }

/// <summary>
/// Detects Shift pressed and released twice on its own in quick succession, the gesture that opens the global search.
/// A Shift held down, used to type another key, or separated from the first tap by another key does not count.
/// </summary>
public sealed class ShiftShiftGesture
{
    /// <summary>The longest press that still counts as a tap.</summary>
    public static readonly TimeSpan TapLimit = TimeSpan.FromMilliseconds(300);
    /// <summary>The longest time from the first tap's release to the second tap's release.</summary>
    public static readonly TimeSpan PairWindow = TimeSpan.FromMilliseconds(400);
    private DateTimeOffset? _pressedAt, _firstTapAt;
    private bool _interrupted;

    public static bool IsShift(Key key) => key is Key.LeftShift or Key.RightShift;

    public void KeyDown(Key key, DateTimeOffset at)
    {
        if (!IsShift(key)) { _interrupted = true; _firstTapAt = null; return; }
        // Key repeat while Shift is held sends more presses; only the first one starts the tap.
        if (_pressedAt is not null) return;
        _pressedAt = at; _interrupted = false;
    }

    /// <returns>True when this release completes the double tap.</returns>
    public bool KeyUp(Key key, DateTimeOffset at)
    {
        if (!IsShift(key) || _pressedAt is not { } pressed) return false;
        _pressedAt = null;
        if (_interrupted || at - pressed > TapLimit) { _firstTapAt = null; return false; }
        if (_firstTapAt is { } first && at - first <= PairWindow) { _firstTapAt = null; return true; }
        _firstTapAt = at;
        return false;
    }

    public void Reset() { _pressedAt = _firstTapAt = null; _interrupted = false; }
}

/// <summary>A fuzzy match: its score, higher is better, and the positions of the matched characters for highlighting.</summary>
public sealed record FuzzyMatch(int Score, IReadOnlyList<int> Positions);

/// <summary>
/// Matches typed letters in order anywhere in a candidate, ignoring case. Starts of words (after a separator, at a
/// lower-to-upper change or a letter-digit change) and consecutive letters score higher, gaps score lower, so "mwg"
/// finds MainWindow.Graph.cs ahead of names where the letters are scattered. Every space-separated term must match.
/// </summary>
public static class FuzzyMatcher
{
    private const int Letter = 16, Start = 12, WordStart = 10, Run = 8;

    public static FuzzyMatch? Match(string query, string candidate)
    {
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length == 0) return new(0, []);
        var total = 0; var positions = new SortedSet<int>();
        foreach (var term in terms)
        {
            if (MatchTerm(term, candidate) is not { } match) return null;
            total += match.Score;
            positions.UnionWith(match.Positions);
        }
        return new(total, positions.ToArray());
    }

    private static FuzzyMatch? MatchTerm(string term, string candidate)
    {
        // A cheap in-order check rejects most candidates before the scoring pass.
        var next = 0;
        foreach (var character in term)
        {
            next = IndexOf(candidate, character, next);
            if (next < 0) return null;
            next++;
        }
        int m = term.Length, n = candidate.Length;
        var score = new int[m, n]; var from = new int[m, n];
        for (var i = 0; i < m; i++)
        {
            var best = int.MinValue; var bestAt = -1;
            for (var j = 0; j < n; j++)
            {
                score[i, j] = int.MinValue;
                // Best earlier match for the previous letter, allowing a gap before j - 1.
                if (i > 0 && j >= 2 && score[i - 1, j - 2] != int.MinValue && score[i - 1, j - 2] + (j - 2) > best)
                {
                    best = score[i - 1, j - 2] + (j - 2); bestAt = j - 2;
                }
                if (char.ToLowerInvariant(candidate[j]) != char.ToLowerInvariant(term[i])) continue;
                var gain = Letter + Bonus(candidate, j);
                if (i == 0) { score[i, j] = gain - Math.Min(j, 8); from[i, j] = -1; continue; }
                var consecutive = j >= 1 && score[i - 1, j - 1] != int.MinValue ? score[i - 1, j - 1] + Run : int.MinValue;
                var gapped = bestAt >= 0 ? best - (j - 1) : int.MinValue;
                if (consecutive == int.MinValue && gapped == int.MinValue) continue;
                if (consecutive >= gapped) { score[i, j] = consecutive + gain; from[i, j] = j - 1; }
                else { score[i, j] = gapped + gain; from[i, j] = bestAt; }
            }
        }
        var end = -1;
        for (var j = 0; j < n; j++) if (score[m - 1, j] != int.MinValue && (end < 0 || score[m - 1, j] > score[m - 1, end])) end = j;
        if (end < 0) return null;
        var positions = new int[m];
        for (int i = m - 1, j = end; i >= 0; j = from[i, j], i--) positions[i] = j;
        return new(score[m - 1, end], positions);
    }

    private static int IndexOf(string text, char character, int start)
    {
        var lower = char.ToLowerInvariant(character);
        for (var index = start; index < text.Length; index++) if (char.ToLowerInvariant(text[index]) == lower) return index;
        return -1;
    }

    private static int Bonus(string text, int index)
    {
        if (index == 0) return Start;
        char previous = text[index - 1], current = text[index];
        if (previous is '/' or '\\' or '.' or '_' or '-' or ' ' or '(' or ':') return WordStart;
        if (char.IsLower(previous) && char.IsUpper(current)) return WordStart;
        if (char.IsLetter(previous) != char.IsLetter(current) && char.IsLetterOrDigit(previous) && char.IsLetterOrDigit(current)) return WordStart / 2;
        return 0;
    }
}

/// <summary>A typed prefix that jumps to a category: /f files, /c commits, /b branches and tags, /x changes.</summary>
public sealed record SearchPrefix(SearchCategory? Category, string Text, bool ShowsHelp)
{
    public static readonly IReadOnlyList<(string Prefix, SearchCategory Category, string Label)> All =
    [
        ("/f", SearchCategory.Files, "Files"),
        ("/c", SearchCategory.Commits, "Commits"),
        ("/b", SearchCategory.References, "Branches & tags"),
        ("/x", SearchCategory.Changes, "Changes"),
        ("/t", SearchCategory.Text, "Text in files"),
    ];

    public static SearchPrefix Parse(string input)
    {
        var text = input.TrimStart();
        if (text is "/" or "/?") return new(null, "", true);
        foreach (var (prefix, category, _) in All)
            if (text.Equals(prefix, StringComparison.OrdinalIgnoreCase)) return new(category, "", false);
            else if (text.StartsWith(prefix + " ", StringComparison.OrdinalIgnoreCase)) return new(category, text[(prefix.Length + 1)..].Trim(), false);
        return new(null, input.Trim(), false);
    }
}
