using Treesi.Domain;

namespace Treesi.Desktop;

public sealed record DiffSourceAnchor(int? OldLine, int? NewLine, DiffLineKind Kind, int Column, string SelectedText);

public static partial class DiffSourceMap
{
    public static IReadOnlyDictionary<int, DiffLine> Unified(FileDiff diff) => UnifiedDocument(diff).Lines;

    /// <summary>
    /// Builds the unified view from the parsed hunks. Git's file header is left out because the viewer already names the file,
    /// and each hunk header becomes a quiet separator that says how many unchanged lines it skips.
    /// </summary>
    /// <remarks>
    /// <see cref="DiffDocument.HunkLines"/> holds the navigation rows, one per run of changed lines in every context mode,
    /// so nearby edits that Git keeps in one hunk are still separate blocks. <see cref="DiffDocument.HunkStarts"/> keeps
    /// the hunks for actions that work on them.
    /// </remarks>
    public static DiffDocument UnifiedDocument(FileDiff diff)
    {
        var text = new System.Text.StringBuilder();
        var rows = new Dictionary<int, DiffLine>(); var hunks = new List<int>(); var changes = new List<int>(); var separators = new List<int>();
        var kinds = new Dictionary<int, DiffBlockKind>();
        var row = 0;
        if (diff.Hunks.Count == 0)
        {
            // Without hunks, keep only what Git says about the file itself, such as a mode change or binary content.
            var kept = string.Join('\n', diff.Patch.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Where(line => !IsFileHeader(line)));
            return new(kept, rows, changes, changes, separators, kinds, HunkStarts: hunks);
        }
        for (var index = 0; index < diff.Hunks.Count; index++)
        {
            hunks.Add(row + 1);
            if (Separator(diff, index) is { } separator)
            {
                text.Append(separator).Append('\n'); separators.Add(++row);
            }
            var changing = false; var run = new List<int>(); int removed = 0, added = 0;
            void Close()
            {
                var kind = DiffBlock.Classify(removed, added);
                foreach (var member in run) kinds[member] = kind;
                run.Clear(); removed = added = 0; changing = false;
            }
            foreach (var line in diff.Hunks[index].Lines)
            {
                text.Append(Display(line)).Append('\n'); rows[++row] = line;
                if (line.Kind is DiffLineKind.Added or DiffLineKind.Removed)
                {
                    if (!changing) changes.Add(row);
                    changing = true; run.Add(row);
                    if (line.Kind == DiffLineKind.Added) added++; else removed++;
                }
                else if (line.Kind == DiffLineKind.Metadata) { if (changing) run.Add(row); }
                else if (changing) Close();
            }
            if (changing) Close();
        }
        return new(text.ToString(), rows, changes, changes, separators, kinds, HunkStarts: hunks);
    }

    /// <summary>Describes what a hunk skips, or null when nothing precedes it and Git named no enclosing scope.</summary>
    public static string? Separator(FileDiff diff, int index)
    {
        var header = HunkRange().Match(diff.Hunks[index].Header);
        if (!header.Success) return diff.Hunks[index].Header;
        var start = OldRange(header).Start;
        var previous = 0;
        if (index > 0 && HunkRange().Match(diff.Hunks[index - 1].Header) is { Success: true } before) previous = OldRange(before).End;
        var skipped = start - previous - 1;
        var scope = header.Groups["scope"].Value.Trim();
        var parts = new List<string>(2);
        if (skipped > 0) parts.Add($"⋯ {skipped:N0} unchanged {(skipped == 1 ? "line" : "lines")}");
        if (scope.Length > 0) parts.Add(scope);
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    /// <summary>The first old line a hunk shows and the last old line it covers; an insertion covers no old line.</summary>
    private static (int Start, int End) OldRange(System.Text.RegularExpressions.Match header)
    {
        var start = int.Parse(header.Groups["start"].Value, System.Globalization.CultureInfo.InvariantCulture);
        var count = header.Groups["count"].Success ? int.Parse(header.Groups["count"].Value, System.Globalization.CultureInfo.InvariantCulture) : 1;
        return count == 0 ? (start + 1, start) : (start, start + count - 1);
    }

    private static bool IsFileHeader(string line) =>
        line.StartsWith("diff --git ", StringComparison.Ordinal) || line.StartsWith("index ", StringComparison.Ordinal)
        || line.StartsWith("--- ", StringComparison.Ordinal) || line.StartsWith("+++ ", StringComparison.Ordinal)
        || line.StartsWith("new file mode ", StringComparison.Ordinal) || line.StartsWith("deleted file mode ", StringComparison.Ordinal);

    internal static string Display(DiffLine line) => line.Kind switch
    {
        DiffLineKind.Added => "+",
        DiffLineKind.Removed => "-",
        DiffLineKind.Context => " ",
        _ => ""
    } + line.Text;

    [System.Text.RegularExpressions.GeneratedRegex(@"^@@ -(?<start>\d+)(?:,(?<count>\d+))? \+\d+(?:,\d+)? @@ ?(?<scope>.*)$")]
    private static partial System.Text.RegularExpressions.Regex HunkRange();

    public static DiffSourceAnchor? Capture(IReadOnlyDictionary<int, DiffLine> rows, int row, int column, string selectedText)
    {
        KeyValuePair<int, DiffLine>? nearest = null;
        foreach (var candidate in rows)
        {
            if (candidate.Value.OldLine is null && candidate.Value.NewLine is null) continue;
            if (nearest is null || Math.Abs(candidate.Key - row) < Math.Abs(nearest.Value.Key - row)) nearest = candidate;
        }
        if (nearest is not { Value: var line }) return null;
        return new(line.OldLine, line.NewLine, line.Kind, Math.Max(1, column), selectedText);
    }

    public static int? Locate(IReadOnlyDictionary<int, DiffLine> rows, DiffSourceAnchor anchor)
    {
        int? fallback = null;
        foreach (var (row, line) in rows)
        {
            var sameSource = anchor.NewLine is not null ? line.NewLine == anchor.NewLine : line.OldLine == anchor.OldLine;
            if (!sameSource) continue;
            if (line.Kind == anchor.Kind) return row;
            fallback ??= row;
        }
        return fallback;
    }
}
