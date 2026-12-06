using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Treesi.Domain;

namespace Treesi.Git;

/// <summary>Narrows a single-file text patch to one change run of one hunk, so that applying it moves only that run.</summary>
internal static partial class PartialPatch
{
    [GeneratedRegex(@"^@@ -(?<old>\d+)(?:,\d+)? \+(?<new>\d+)(?:,\d+)? @@(?<rest>.*)$")]
    private static partial Regex HunkHeader();

    /// <summary>
    /// Keeps the file header and hunk <paramref name="hunk"/> with only its change run <paramref name="change"/>. A run is a
    /// maximal sequence of consecutive added or removed lines. The other runs become what the target already holds: applied
    /// forward, their removed lines turn into context and their added lines go; applied in reverse, their added lines turn
    /// into context and their removed lines go. A missing-newline marker follows the line before it.
    /// </summary>
    internal static string Select(string patch, int hunk, int change, bool reverse)
    {
        // Keep Git's original line endings, quoted paths and end-of-file markers.
        var first = patch.IndexOf("\n@@ ", StringComparison.Ordinal);
        if (first < 0) throw new InspectionException("block_unavailable", "This diff has no editable text blocks.");
        var header = patch[..(first + 1)];
        var lines = header.Split('\n');
        if (lines.Length != 5 || !lines[0].StartsWith("diff --git ", StringComparison.Ordinal) ||
            !lines[1].StartsWith("index ", StringComparison.Ordinal) ||
            !(lines[1].EndsWith(" 100644", StringComparison.Ordinal) || lines[1].EndsWith(" 100755", StringComparison.Ordinal)) ||
            !lines[2].StartsWith("--- ", StringComparison.Ordinal) || !lines[3].StartsWith("+++ ", StringComparison.Ordinal))
            throw new InspectionException("block_unavailable", "Stage or unstage file mode changes and special files as a whole.");
        var start = first;
        for (var index = 0; index < hunk && start >= 0; index++)
            start = patch.IndexOf("\n@@ ", start + 1, StringComparison.Ordinal);
        if (hunk < 0 || start < 0) throw Unavailable();
        var end = patch.IndexOf("\n@@ ", start + 1, StringComparison.Ordinal);
        var rows = patch[(start + 1)..(end < 0 ? patch.Length : end + 1)].Split('\n');
        var range = HunkHeader().Match(rows[0]);
        if (!range.Success) throw Unavailable();
        // The diff parser also ends a line at a carriage return that no newline follows, so its blocks would no longer
        // match these rows. A CRLF row keeps its carriage return as the last character.
        if (rows.Any(row => row.AsSpan(0, Math.Max(0, row.Length - 1)).Contains('\r')))
            throw new InspectionException("block_unavailable", "Stage or unstage this file as a whole.");

        var body = new StringBuilder();
        int run = -1, oldCount = 0, newCount = 0;
        bool changing = false, keptPrevious = false;
        // Every line ends with a newline, which leaves one empty row after the last one.
        for (var index = 1; index < rows.Length - (rows[^1].Length == 0 ? 1 : 0); index++)
        {
            var row = rows[index];
            var marker = row.Length == 0 ? '\0' : row[0];
            if (marker == '\\')
            {
                if (keptPrevious) body.Append(row).Append('\n');
                continue;
            }
            if (marker == ' ')
            {
                changing = false;
                Keep(row);
                continue;
            }
            if (marker is not ('+' or '-')) throw new InspectionException("block_unavailable", "Stage or unstage this file as a whole.");
            if (!changing) run++;
            changing = true;
            if (run == change) Keep(row);
            else if (marker == (reverse ? '+' : '-')) Keep(" " + row[1..]);
            else keptPrevious = false;
        }
        if (change < 0 || change > run) throw new InspectionException("invalid_block", "Select a change block inside the hunk.");

        return header + string.Create(CultureInfo.InvariantCulture,
            $"@@ -{range.Groups["old"].Value},{oldCount} +{range.Groups["new"].Value},{newCount} @@{range.Groups["rest"].Value}\n") + body;

        void Keep(string row)
        {
            if (row[0] != '+') oldCount++;
            if (row[0] != '-') newCount++;
            body.Append(row).Append('\n');
            keptPrevious = true;
        }
    }

    private static InspectionException Unavailable() =>
        new("block_unavailable", "This change block is no longer available.");
}
