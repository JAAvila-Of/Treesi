namespace Treesi.Domain;

/// <summary>Recognises conflict-block marker lines left in a merge result.</summary>
public static class ConflictMarkers
{
    /// <summary>
    /// True when <paramref name="result"/> has a line opening or closing a conflict block (seven or more <c>&lt;</c> or
    /// <c>&gt;</c> characters followed by a space or the line end) that none of <paramref name="knownTexts"/> contains:
    /// files may hold such lines legitimately. Line breaks are ignored.
    /// </summary>
    public static bool HasUnknownMarker(string result, IEnumerable<string> knownTexts)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(knownTexts);
        HashSet<string>? known = null;
        foreach (var line in Lines(result))
        {
            if (!IsMarker(line)) continue;
            known ??= knownTexts.SelectMany(Lines).Where(IsMarker).ToHashSet(StringComparer.Ordinal);
            if (!known.Contains(line)) return true;
        }
        return false;
    }

    private static bool IsMarker(string line)
    {
        if (line.Length < 7 || line[0] is not ('<' or '>')) return false;
        var run = 1;
        while (run < line.Length && line[run] == line[0]) run++;
        return run >= 7 && (run == line.Length || line[run] == ' ');
    }

    private static IEnumerable<string> Lines(string text) =>
        text.Split('\n').Select(line => line.EndsWith('\r') ? line[..^1] : line);
}
