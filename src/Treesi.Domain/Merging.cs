using System.Text;

namespace Treesi.Domain;

/// <summary>How a stretch of a three-way merge relates to its base. <see cref="Both"/> is an identical change on both sides.</summary>
public enum MergeRegionKind { Unchanged, Current, Incoming, Both, Conflict }

/// <summary>
/// <see cref="Exact"/> models come from the version-control merge itself, so every change knows its side.
/// <see cref="MarkersOnly"/> models only know the conflict blocks still written in the working file.
/// </summary>
public enum MergeSourceMode { Exact, MarkersOnly }

/// <summary>
/// One stretch of a merge. Texts are whole lines including their line breaks; an empty string means no lines.
/// For <see cref="MergeRegionKind.Current"/>, <see cref="MergeRegionKind.Incoming"/> and <see cref="MergeRegionKind.Both"/>
/// the untouched side equals <see cref="Base"/>; for <see cref="MergeRegionKind.Unchanged"/> all three are equal.
/// A region that <see cref="MergeSession.Edit"/> collapsed from several joins their texts instead: it is a
/// <see cref="MergeRegionKind.Conflict"/> when any of them was, <see cref="MergeRegionKind.Unchanged"/> only when all of
/// them were, and otherwise the first change's kind, so its untouched side may differ from its base.
/// </summary>
public sealed record MergeRegion(MergeRegionKind Kind, string Base, string Current, string Incoming);

public sealed record MergeModel(IReadOnlyList<MergeRegion> Regions, MergeSourceMode Mode)
{
    /// <summary>The merge's starting text: non-conflict regions take their merged side, conflicts take the base.</summary>
    public string GitResult => string.Concat(Regions.Select(MergedText));

    public int ConflictCount => Regions.Count(region => region.Kind == MergeRegionKind.Conflict);

    internal static string MergedText(MergeRegion region) => region.Kind switch
    {
        MergeRegionKind.Current or MergeRegionKind.Both => region.Current,
        MergeRegionKind.Incoming => region.Incoming,
        _ => region.Base
    };
}

/// <summary>The labels and marker width a three-way merge output was produced with.</summary>
public sealed record MergeMarkers(string Current, string Base, string Incoming, int Size)
{
    public string CurrentLine => Marker('<', Current);
    public string BaseLine => Marker('|', Base);
    public string SeparatorLine => new('=', Size);
    public string IncomingLine => Marker('>', Incoming);

    private string Marker(char symbol, string label) => label.Length == 0 ? new string(symbol, Size) : new string(symbol, Size) + " " + label;
}

/// <summary>Builds merge models from a diff3-style merge output and the base-to-side hunks, or from a working file's markers.</summary>
public static class MergeModelBuilder
{
    /// <summary>Git's default conflict marker width, used unless the file's <c>conflict-marker-size</c> says otherwise.</summary>
    public const int DefaultWorkingMarkerSize = 7;

    /// <summary>
    /// Splits a diff3-style merge output into regions and attributes each non-conflict change to its side using the
    /// zero-context hunks from the base to each side. Returns null when that attribution does not reproduce the output.
    /// </summary>
    public static MergeModel? FromGit(string diff3Output, MergeMarkers markers, IReadOnlyList<DiffHunk> currentHunks,
        IReadOnlyList<DiffHunk> incomingHunks, string baseText)
    {
        ArgumentNullException.ThrowIfNull(diff3Output);
        ArgumentNullException.ThrowIfNull(markers);
        ArgumentNullException.ThrowIfNull(currentHunks);
        ArgumentNullException.ThrowIfNull(incomingHunks);
        ArgumentNullException.ThrowIfNull(baseText);
        var marks = new MarkerLines(markers);
        var current = ReadChanges(currentHunks);
        var incoming = ReadChanges(incomingHunks);
        if (current is null || incoming is null) return null;

        var baseLines = SplitLines(baseText);
        var output = SplitLines(diff3Output);
        var regions = new List<MergeRegion>();
        int b = 0, o = 0, c = 0, i = 0;
        while (o < output.Count || b < baseLines.Count || c < current.Count || i < incoming.Count)
        {
            if (o < output.Count && IsLine(output[o], marks.Open))
            {
                var conflict = ReadConflict(output, ref o, marks, baseLines, b, current, ref c, incoming, ref i, out var baseCount);
                if (conflict is null) return null;
                regions.Add(conflict);
                b += baseCount;
                continue;
            }

            var next = Math.Min(c < current.Count ? current[c].Start : int.MaxValue, i < incoming.Count ? incoming[i].Start : int.MaxValue);
            if (b < next)
            {
                var start = b;
                var limit = Math.Min(next, baseLines.Count);
                while (b < limit && o < output.Count && !IsLine(output[o], marks.Open) && output[o] == baseLines[b]) { b++; o++; }
                if (b == start) return null;
                var text = Join(baseLines, start, b - start);
                regions.Add(new MergeRegion(MergeRegionKind.Unchanged, text, text, text));
                continue;
            }

            var fromCurrent = c < current.Count && current[c].Start == b;
            var fromIncoming = i < incoming.Count && incoming[i].Start == b;
            if (!fromCurrent && !fromIncoming) return null;
            var change = fromCurrent ? current[c] : incoming[i];
            if (fromCurrent && fromIncoming && !change.SameAs(incoming[i])) return null;
            if (!RemovesBaseLines(change, baseLines)) return null;
            var added = TakeAdded(output, ref o, change, marks);
            if (added is null) return null;
            var removed = Join(baseLines, b, change.Removed.Count);
            regions.Add((fromCurrent, fromIncoming) switch
            {
                (true, true) => new MergeRegion(MergeRegionKind.Both, removed, added, added),
                (true, false) => new MergeRegion(MergeRegionKind.Current, removed, added, removed),
                _ => new MergeRegion(MergeRegionKind.Incoming, removed, removed, added)
            });
            b += change.Removed.Count;
            if (fromCurrent) c++;
            if (fromIncoming) i++;
        }

        var model = new MergeModel(regions, MergeSourceMode.Exact);
        return NormalizeLineBreaks(Rebuild(model, marks)) == NormalizeLineBreaks(diff3Output) ? model : null;
    }

    /// <summary>
    /// Reads the conflict blocks Git wrote into a working file with markers <paramref name="workingMarkerSize"/> wide
    /// (Git's default is 7). Text outside complete blocks is unchanged, and conflicts without a base section have an
    /// empty base.
    /// </summary>
    public static MergeModel FromMarkers(string workingText, int workingMarkerSize = DefaultWorkingMarkerSize)
    {
        ArgumentNullException.ThrowIfNull(workingText);
        ArgumentOutOfRangeException.ThrowIfLessThan(workingMarkerSize, 1);
        var lines = SplitLines(workingText);
        var regions = new List<MergeRegion>();
        var plain = new StringBuilder();
        for (var index = 0; index < lines.Count;)
        {
            if (WorkingMarker(lines[index], workingMarkerSize) == '<' && ReadMarkerBlock(lines, index + 1, workingMarkerSize) is { } found)
            {
                FlushUnchanged(regions, plain);
                regions.Add(found.Block);
                index = found.Next;
            }
            else plain.Append(lines[index++]);
        }
        FlushUnchanged(regions, plain);
        return new MergeModel(regions, MergeSourceMode.MarkersOnly);
    }

    /// <summary>
    /// True when the working file is exactly <paramref name="styledOutput"/>: a merge output produced in the working
    /// file's conflict style with <paramref name="styledMarkers"/>. Compares with LF line breaks, without the label text
    /// after marker runs, and with the styled markers' width mapped to the working file's
    /// <paramref name="workingMarkerSize"/> (Git's default is 7).
    /// </summary>
    public static bool MatchesWorkingFile(string styledOutput, MergeMarkers styledMarkers, string workingText,
        int workingMarkerSize = DefaultWorkingMarkerSize)
    {
        ArgumentNullException.ThrowIfNull(styledOutput);
        ArgumentNullException.ThrowIfNull(styledMarkers);
        ArgumentNullException.ThrowIfNull(workingText);
        ArgumentOutOfRangeException.ThrowIfLessThan(workingMarkerSize, 1);
        return CanonicalWorkingText(ToWorkingMarkers(styledOutput, styledMarkers, workingMarkerSize), workingMarkerSize)
            == CanonicalWorkingText(workingText, workingMarkerSize);
    }

    private static MergeRegion? ReadConflict(List<string> output, ref int o, MarkerLines markers, List<string> baseLines, int b,
        List<Change> current, ref int c, List<Change> incoming, ref int i, out int baseCount)
    {
        baseCount = 0;
        var at = o + 1;
        var currentSection = ReadSection(output, ref at, markers.Base, markers);
        var baseSection = currentSection is null ? null : ReadSection(output, ref at, markers.Separator, markers);
        var incomingSection = baseSection is null ? null : ReadSection(output, ref at, markers.Close, markers);
        if (incomingSection is null || b + baseSection!.Count > baseLines.Count) return null;
        var end = b + baseSection.Count;
        for (var k = 0; k < baseSection.Count; k++)
            if (!Content(baseSection[k]).SequenceEqual(Content(baseLines[b + k]))) return null;

        var currentText = SideText(currentSection!, baseLines, b, end, current, ref c);
        var incomingText = SideText(incomingSection, baseLines, b, end, incoming, ref i);
        if (currentText is null || incomingText is null) return null;
        o = at;
        baseCount = end - b;
        return new MergeRegion(MergeRegionKind.Conflict, Join(baseLines, b, end - b), currentText, incomingText);
    }

    private static List<string>? ReadSection(List<string> output, ref int at, string terminator, MarkerLines markers)
    {
        var section = new List<string>();
        for (; at < output.Count; at++)
        {
            if (IsLine(output[at], terminator)) { at++; return section; }
            if (markers.IsAny(output[at])) return null;
            section.Add(output[at]);
        }
        return null;
    }

    // Applies the side's changes that start inside [b, end] to the base lines and checks them against the conflict
    // section. Git ends every conflict section with a line break, so a side whose last line has none gets it back.
    private static string? SideText(List<string> section, List<string> baseLines, int b, int end, List<Change> changes, ref int next)
    {
        var expected = new List<(string Content, bool HasLineBreak)>();
        var cursor = b;
        for (; next < changes.Count && changes[next].Start <= end; next++)
        {
            var change = changes[next];
            if (change.Start < cursor || change.Removed.Count > end - change.Start || !RemovesBaseLines(change, baseLines)) return null;
            for (; cursor < change.Start; cursor++) expected.Add(BaseEntry(baseLines, cursor));
            expected.AddRange(change.Added.Select((text, index) => (text, index < change.Added.Count - 1 || change.AddedHasLineBreak)));
            cursor = change.Start + change.Removed.Count;
        }
        for (; cursor < end; cursor++) expected.Add(BaseEntry(baseLines, cursor));

        if (expected.Count != section.Count) return null;
        for (var k = 0; k < section.Count; k++)
            if (!Content(section[k]).SequenceEqual(expected[k].Content)) return null;
        var text = string.Concat(section);
        return expected.Count > 0 && !expected[^1].HasLineBreak ? Content(text).ToString() : text;
    }

    private static (string, bool) BaseEntry(List<string> baseLines, int index) => (Content(baseLines[index]).ToString(), baseLines[index].EndsWith('\n'));

    private static bool RemovesBaseLines(Change change, List<string> baseLines)
    {
        if (change.Start > baseLines.Count || change.Removed.Count > baseLines.Count - change.Start) return false;
        for (var k = 0; k < change.Removed.Count; k++)
            if (!Content(baseLines[change.Start + k]).SequenceEqual(change.Removed[k])) return false;
        return true;
    }

    private static string? TakeAdded(List<string> output, ref int o, Change change, MarkerLines markers)
    {
        if (o + change.Added.Count > output.Count) return null;
        for (var k = 0; k < change.Added.Count; k++)
            if (IsLine(output[o + k], markers.Open) || !Content(output[o + k]).SequenceEqual(change.Added[k])) return null;
        var text = Join(output, o, change.Added.Count);
        o += change.Added.Count;
        return text;
    }

    private static string Rebuild(MergeModel model, MarkerLines markers)
    {
        var text = new StringBuilder();
        foreach (var region in model.Regions)
        {
            if (region.Kind != MergeRegionKind.Conflict) { text.Append(MergeModel.MergedText(region)); continue; }
            text.Append(markers.Open).Append('\n');
            AppendSection(text, region.Current);
            text.Append(markers.Base).Append('\n');
            AppendSection(text, region.Base);
            text.Append(markers.Separator).Append('\n');
            AppendSection(text, region.Incoming);
            text.Append(markers.Close).Append('\n');
        }
        return text.ToString();
    }

    private static void AppendSection(StringBuilder text, string section)
    {
        text.Append(section);
        if (section.Length > 0 && !section.EndsWith('\n')) text.Append('\n');
    }

    private static (MergeRegion Block, int Next)? ReadMarkerBlock(List<string> lines, int index, int size)
    {
        var current = new StringBuilder();
        var baseText = new StringBuilder();
        var incoming = new StringBuilder();
        var section = current;
        var stage = '<';
        for (; index < lines.Count; index++)
        {
            var marker = WorkingMarker(lines[index], size);
            switch (stage, marker)
            {
                case ('<', '|'): stage = '|'; section = baseText; continue;
                case ('<' or '|', '='): stage = '='; section = incoming; continue;
                case ('=', '>'): return (new MergeRegion(MergeRegionKind.Conflict, baseText.ToString(), current.ToString(), incoming.ToString()), index + 1);
                case (_, '<' or '|' or '=' or '>'): return null;
            }
            section.Append(lines[index]);
        }
        return null;
    }

    // The marker symbol when the line is a working-file marker exactly `size` wide, otherwise '\0'.
    private static char WorkingMarker(string line, int size)
    {
        var content = Content(line);
        if (content.Length < size) return '\0';
        var symbol = content[0];
        if (symbol is not ('<' or '|' or '=' or '>')) return '\0';
        for (var k = 1; k < size; k++)
            if (content[k] != symbol) return '\0';
        if (symbol == '=') return content.Length == size ? symbol : '\0';
        return content.Length == size || content[size] == ' ' ? symbol : '\0';
    }

    private static void FlushUnchanged(List<MergeRegion> regions, StringBuilder plain)
    {
        if (plain.Length == 0) return;
        var text = plain.ToString();
        regions.Add(new MergeRegion(MergeRegionKind.Unchanged, text, text, text));
        plain.Clear();
    }

    // Rewrites the exact merge markers, at their own width, as unlabeled working-file markers `size` wide.
    private static string ToWorkingMarkers(string styledOutput, MergeMarkers markers, int size)
    {
        var marks = new MarkerLines(markers);
        var text = new StringBuilder();
        foreach (var line in SplitLines(styledOutput))
        {
            if (IsLine(line, marks.Open)) text.Append('<', size).Append('\n');
            else if (IsLine(line, marks.Base)) text.Append('|', size).Append('\n');
            else if (IsLine(line, marks.Separator)) text.Append('=', size).Append('\n');
            else if (IsLine(line, marks.Close)) text.Append('>', size).Append('\n');
            else text.Append(line);
        }
        return text.ToString();
    }

    // LF line breaks and `size`-wide marker lines without their labels. Both compared texts go through it, so
    // marker-like content lines are treated alike on each side.
    private static string CanonicalWorkingText(string text, int size)
    {
        var result = new StringBuilder();
        foreach (var line in SplitLines(NormalizeLineBreaks(text)))
        {
            var marker = WorkingMarker(line, size);
            if (marker == '\0') result.Append(line);
            else result.Append(marker, size).Append('\n');
        }
        return result.ToString();
    }

    private static List<Change>? ReadChanges(IReadOnlyList<DiffHunk> hunks)
    {
        var changes = new List<Change>(hunks.Count);
        foreach (var hunk in hunks)
        {
            var removed = new List<string>();
            var added = new List<string>();
            int? firstRemoved = null;
            var addedHasLineBreak = true;
            DiffLineKind? previous = null;
            foreach (var line in hunk.Lines)
            {
                switch (line.Kind)
                {
                    case DiffLineKind.Removed when added.Count == 0:
                        firstRemoved ??= line.OldLine;
                        removed.Add(line.Text);
                        break;
                    case DiffLineKind.Added:
                        added.Add(line.Text);
                        break;
                    case DiffLineKind.Metadata:
                        if (previous == DiffLineKind.Added && line.Text.StartsWith('\\')) addedHasLineBreak = false;
                        break;
                    default:
                        return null;
                }
                if (line.Kind != DiffLineKind.Metadata) previous = line.Kind;
            }

            int start;
            if (removed.Count > 0)
            {
                if (firstRemoved is not { } oldLine || oldLine < 1) return null;
                start = oldLine - 1;
            }
            else if (added.Count == 0 || OldStart(hunk.Header) is not { } insertionPoint) return null;
            else start = insertionPoint;

            if (changes.Count > 0 && (long)start < (long)changes[^1].Start + changes[^1].Removed.Count) return null;
            changes.Add(new Change(start, removed, added, addedHasLineBreak));
        }
        return changes;
    }

    // The old start of a `@@ -a[,b] +c[,d] @@` header: the line a pure insertion follows.
    private static int? OldStart(string header)
    {
        if (!header.StartsWith("@@ -", StringComparison.Ordinal)) return null;
        var value = 0;
        var index = 4;
        for (; index < header.Length && char.IsAsciiDigit(header[index]); index++)
        {
            value = value * 10 + (header[index] - '0');
            if (value > 100_000_000) return null;
        }
        return index > 4 ? value : null;
    }

    private static List<string> SplitLines(string text)
    {
        var lines = new List<string>();
        for (var start = 0; start < text.Length;)
        {
            var end = text.IndexOf('\n', start);
            if (end < 0) { lines.Add(text[start..]); break; }
            lines.Add(text[start..(end + 1)]);
            start = end + 1;
        }
        return lines;
    }

    private static string Join(List<string> lines, int start, int count) => string.Concat(lines.GetRange(start, count));

    private static bool IsLine(string line, string content) => Content(line).SequenceEqual(content);

    // The line without its line break.
    private static ReadOnlySpan<char> Content(string line) =>
        line.EndsWith("\r\n", StringComparison.Ordinal) ? line.AsSpan(0, line.Length - 2) : line.EndsWith('\n') ? line.AsSpan(0, line.Length - 1) : line;

    private static string NormalizeLineBreaks(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    // The marker lines of one merge output, built once instead of on every comparison.
    private sealed class MarkerLines(MergeMarkers markers)
    {
        public string Open { get; } = markers.CurrentLine;
        public string Base { get; } = markers.BaseLine;
        public string Separator { get; } = markers.SeparatorLine;
        public string Close { get; } = markers.IncomingLine;

        public bool IsAny(string line) => IsLine(line, Open) || IsLine(line, Base) || IsLine(line, Separator) || IsLine(line, Close);
    }

    private sealed record Change(int Start, IReadOnlyList<string> Removed, IReadOnlyList<string> Added, bool AddedHasLineBreak)
    {
        public bool SameAs(Change other) => Start == other.Start && Removed.Count == other.Removed.Count
            && AddedHasLineBreak == other.AddedHasLineBreak && Added.SequenceEqual(other.Added, StringComparer.Ordinal);
    }
}
