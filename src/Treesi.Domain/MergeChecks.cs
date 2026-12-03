using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml;

namespace Treesi.Domain;

/// <summary>What a <see cref="MergeWarning"/> found in a merge result.</summary>
public enum MergeWarningKind
{
    /// <summary>The result keeps a name one side introduced, but drops it from another block of that side.</summary>
    MissingCounterpart,
    /// <summary>The result opens more brackets of a kind than it closes, or the other way round, while every version balances them.</summary>
    UnbalancedBrackets,
    /// <summary>The result is not valid JSON or XML while every version is.</summary>
    InvalidStructure,
    /// <summary>Both sides were taken and bring the same line, so it appears twice.</summary>
    DuplicateLines,
    /// <summary>A conflict marker line is left in the result.</summary>
    LeftoverMarker
}

/// <summary>
/// A possible problem in a merge result, attached to the region that shows it. These are hints worked out from the
/// texts alone, without compiling anything, so a warning can be wrong and never blocks writing the result.
/// </summary>
/// <param name="Region">The region of the session the warning is about.</param>
/// <param name="Names">What it concerns: identifiers for a missing counterpart, the bracket pair, the repeated lines or the parser's message.</param>
/// <param name="Side">For a missing counterpart, the side that introduced the names.</param>
/// <param name="RelatedRegion">For a missing counterpart, the block of that side that leaves them out.</param>
/// <param name="Count">For unbalanced brackets, how many more opening than closing brackets the result has (negative when fewer).</param>
public sealed record MergeWarning(int Region, MergeWarningKind Kind, IReadOnlyList<string> Names, MergeSide? Side = null, int? RelatedRegion = null,
    int Count = 0);

/// <summary>
/// Quick, language-agnostic checks of a merge result: names one side introduced in several blocks but the result only
/// partly keeps, unbalanced brackets, invalid JSON or XML, lines repeated by taking both sides, and conflict markers
/// left behind. Each check only reports what the three versions themselves do not already have, so a file that was
/// already unbalanced or invalid produces no warning. Nothing here runs the project's tools or reads other files.
/// </summary>
public static class MergeChecks
{
    /// <summary>Results larger than this are not checked, so typing in a very large file stays immediate.</summary>
    public const int CharacterLimit = 2 * 1024 * 1024;

    internal const int MinimumNameLength = 3;

    /// <summary>The warnings for <paramref name="session"/>, ordered by region; empty when nothing was found or the file is too large.</summary>
    public static IReadOnlyList<MergeWarning> Check(MergeSession session, string path, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(path);
        if (session.Result.Length > CharacterLimit || session.Regions.Count == 0) return [];
        var versions = Versions.For(session.Model);
        if (versions.TooLarge) return [];
        var language = MergeCheckLanguage.For(path);
        var warnings = new List<MergeWarning>();
        warnings.AddRange(LeftoverMarkers(session, versions));
        token.ThrowIfCancellationRequested();
        warnings.AddRange(DuplicateLines(session));
        if (language.IsCode)
        {
            token.ThrowIfCancellationRequested();
            warnings.AddRange(MissingCounterparts(session, versions, language, token));
            token.ThrowIfCancellationRequested();
            warnings.AddRange(UnbalancedBrackets(session, versions, language));
        }
        if (language.Structure != MergeStructure.None)
        {
            token.ThrowIfCancellationRequested();
            warnings.AddRange(InvalidStructure(session, versions, language.Structure));
        }
        return [.. warnings.OrderBy(warning => warning.Region)];
    }

    // A name one side introduced (absent from the base) in two or more of its blocks is something those blocks share, such
    // as a field declared in one and used in another. When the result keeps it in some of those blocks but a block already
    // decided leaves it out, the blocks the result keeps it in are flagged. Undecided conflicts are not counted yet.
    private static IEnumerable<MergeWarning> MissingCounterparts(MergeSession session, Versions versions, MergeCheckLanguage language,
        CancellationToken token)
    {
        var regions = session.Regions;
        var baseNames = versions.BaseNames(language);
        var resultNames = regions.Select(state => Versions.Names(state.Text, language)).ToArray();
        var found = new Dictionary<(int Region, MergeSide Side, int Related), SortedSet<string>>();
        foreach (var side in new[] { MergeSide.Current, MergeSide.Incoming })
        {
            var introduced = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            for (var index = 0; index < regions.Count; index++)
            {
                if (!Changes(regions[index].Region, side)) continue;
                foreach (var name in Versions.Names(SideText(regions[index].Region, side), language))
                {
                    if (baseNames.Contains(name)) continue;
                    if (!introduced.TryGetValue(name, out var places)) introduced[name] = places = [];
                    places.Add(index);
                }
            }
            token.ThrowIfCancellationRequested();
            foreach (var (name, places) in introduced)
            {
                if (places.Count < 2) continue;
                var kept = places.Where(index => resultNames[index].Contains(name)).ToArray();
                var dropped = places.Where(index => !resultNames[index].Contains(name) && regions[index].Status != MergeRegionStatus.Pending).ToArray();
                if (kept.Length == 0 || dropped.Length == 0) continue;
                foreach (var region in kept)
                {
                    var key = (region, side, dropped[0]);
                    if (!found.TryGetValue(key, out var names)) found[key] = names = new SortedSet<string>(StringComparer.Ordinal);
                    names.Add(name);
                }
            }
        }
        return found.Select(pair => new MergeWarning(pair.Key.Region, MergeWarningKind.MissingCounterpart, [.. pair.Value],
            pair.Key.Side, pair.Key.Related));
    }

    // Brackets are counted over whole texts, skipping strings and comments, so a region boundary inside a comment or a
    // string never miscounts. When every version balances a kind and the result does not, the regions whose own text is
    // off balance for that kind are flagged.
    private static IEnumerable<MergeWarning> UnbalancedBrackets(MergeSession session, Versions versions, MergeCheckLanguage language)
    {
        var regions = session.Regions;
        var versionTotals = versions.Brackets.GetOrAdd(language, key => versions.Texts.Select(text => Brackets(text, key, null).Total).ToArray());
        var (total, perRegion) = Brackets(session.Result, language, session.Spans);
        for (var kind = 0; kind < BracketPairs.Length; kind++)
        {
            if (total[kind] == 0 || versionTotals.Any(counts => counts[kind] != 0)) continue;
            var pair = BracketPairs[kind];
            var flagged = Enumerable.Range(0, regions.Count)
                .Where(index => perRegion![index][kind] != 0 && regions[index].Region.Kind != MergeRegionKind.Unchanged).ToArray();
            // When only unchanged text is off balance on its own, the decided regions together are what moved it.
            if (flagged.Length == 0)
                flagged = Enumerable.Range(0, regions.Count).Where(index => regions[index].Region.Kind != MergeRegionKind.Unchanged).Take(1).ToArray();
            foreach (var region in flagged)
                yield return new MergeWarning(region, MergeWarningKind.UnbalancedBrackets, [pair[0].ToString(), pair[1].ToString()], Count: total[kind]);
        }
    }

    private static readonly string[] BracketPairs = ["()", "[]", "{}"];

    private static (int[] Total, int[][]? PerRegion) Brackets(string text, MergeCheckLanguage language, IReadOnlyList<(int Start, int Length)>? spans)
    {
        var total = new int[BracketPairs.Length];
        var perRegion = spans?.Select(_ => new int[BracketPairs.Length]).ToArray();
        var region = 0;
        var index = 0;
        while (index < text.Length)
        {
            var next = SkipQuoted(text, index, language);
            if (next != index) { index = next; continue; }
            var character = text[index];
            for (var kind = 0; kind < BracketPairs.Length; kind++)
            {
                var delta = character == BracketPairs[kind][0] ? 1 : character == BracketPairs[kind][1] ? -1 : 0;
                if (delta == 0) continue;
                total[kind] += delta;
                if (spans is not null && perRegion is not null)
                {
                    while (region < spans.Count - 1 && index >= spans[region].Start + spans[region].Length) region++;
                    perRegion[region][kind] += delta;
                }
            }
            index++;
        }
        return (total, perRegion);
    }

    // The end of a comment or string starting at index, or index itself when none starts there.
    internal static int SkipQuoted(string text, int index, MergeCheckLanguage language)
    {
        var comment = SkipComment(text, index, language);
        if (comment != index) return comment;
        var character = text[index];
        if (character is '"' or '`' || character == '\'' && language.SingleQuoteStrings)
        {
            var position = index + 1;
            while (position < text.Length && text[position] != character)
            {
                // A string never runs past its line, except a backquoted template.
                if (text[position] == '\n' && character != '`') return position;
                position += text[position] == '\\' ? 2 : 1;
            }
            return Math.Min(position + 1, text.Length);
        }
        return index;
    }

    // The end of a comment starting at index, or index itself when none starts there.
    internal static int SkipComment(string text, int index, MergeCheckLanguage language)
    {
        var character = text[index];
        var next = index + 1 < text.Length ? text[index + 1] : '\0';
        if (language.SlashComments && character == '/' && next == '/') return LineEnd(text, index);
        if (language.SlashComments && character == '/' && next == '*')
        {
            var end = text.IndexOf("*/", index + 2, StringComparison.Ordinal);
            return end < 0 ? text.Length : end + 2;
        }
        if (language.HashComments && character == '#') return LineEnd(text, index);
        return index;

        static int LineEnd(string text, int from)
        {
            var end = text.IndexOf('\n', from);
            return end < 0 ? text.Length : end;
        }
    }

    // Parses the result as JSON or XML only when all three versions parse, and flags the region holding the error.
    private static IEnumerable<MergeWarning> InvalidStructure(MergeSession session, Versions versions, MergeStructure structure)
    {
        var regions = session.Regions;
        if (!versions.Parse.GetOrAdd(structure, key => versions.Texts.All(text => text.Length == 0 || Parse(text, key) is null))) yield break;
        if (Parse(session.Result, structure) is not { } error) yield break;
        var offset = OffsetOfLine(session.Result, error.Line);
        var region = Enumerable.Range(0, regions.Count).LastOrDefault(index => session.Spans[index].Start <= offset);
        yield return new MergeWarning(region, MergeWarningKind.InvalidStructure, [structure == MergeStructure.Json ? "JSON" : "XML", error.Message]);
    }

    private static (int Line, string Message)? Parse(string text, MergeStructure structure)
    {
        if (structure == MergeStructure.Json)
        {
            try
            {
                using var document = JsonDocument.Parse(text.TrimStart('\uFEFF'),
                    new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                return null;
            }
            catch (JsonException error) { return ((int)(error.LineNumber ?? 0) + 1, FirstSentence(error.Message)); }
        }
        // No DTD processing and no resolver: a document type or an external entity can neither run nor fetch anything.
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true };
        try
        {
            using var reader = XmlReader.Create(new StringReader(text.TrimStart('﻿')), settings);
            while (reader.Read()) { }
            return null;
        }
        catch (XmlException error) { return (Math.Max(error.LineNumber, 1), FirstSentence(error.Message)); }
    }

    private static string FirstSentence(string message)
    {
        var end = message.IndexOf(". ", StringComparison.Ordinal);
        return (end < 0 ? message : message[..end]).TrimEnd('.');
    }

    private static int OffsetOfLine(string text, int line)
    {
        var offset = 0;
        for (var current = 1; current < line && offset < text.Length; current++)
        {
            var end = text.IndexOf('\n', offset);
            if (end < 0) return text.Length;
            offset = end + 1;
        }
        return offset;
    }

    // Taking both sides of a conflict joins their texts; a line both of them kept from the base then appears twice, such
    // as an import each side kept while adding its own. Lines both sides added on their own, such as an attribute over two
    // new methods, repeat legitimately, and so do lines that are only punctuation or very short.
    private static IEnumerable<MergeWarning> DuplicateLines(MergeSession session)
    {
        for (var index = 0; index < session.Regions.Count; index++)
        {
            var state = session.Regions[index];
            if (state.Region.Kind != MergeRegionKind.Conflict || state.Taken.Count < 2) continue;
            var current = MeaningfulLines(state.Region.Current);
            var kept = MeaningfulLines(state.Region.Base);
            var repeated = MeaningfulLines(state.Region.Incoming).Where(line => current.Contains(line) && kept.Contains(line))
                .Distinct(StringComparer.Ordinal).ToArray();
            if (repeated.Length > 0) yield return new MergeWarning(index, MergeWarningKind.DuplicateLines, repeated);
        }
    }

    private static HashSet<string> MeaningfulLines(string text) =>
        text.Split('\n').Select(line => line.Trim()).Where(line => line.Length >= 4 && line.Any(char.IsLetterOrDigit)).ToHashSet(StringComparer.Ordinal);

    // A line of seven or more of the same marker character at the start, which none of the three versions has.
    private static IEnumerable<MergeWarning> LeftoverMarkers(MergeSession session, Versions versions)
    {
        var known = versions.Markers;
        for (var index = 0; index < session.Regions.Count; index++)
        {
            var left = Markers(session.Regions[index].Text).Where(marker => !known.Contains(marker)).Distinct(StringComparer.Ordinal).ToArray();
            if (left.Length > 0) yield return new MergeWarning(index, MergeWarningKind.LeftoverMarker, left);
        }
    }

    internal static IEnumerable<string> Markers(string text) =>
        text.Split('\n').Select(line => line.TrimEnd('\r')).Where(IsMarker);

    private static bool IsMarker(string line)
    {
        if (line.Length < 7 || line[0] is not ('<' or '=' or '>' or '|')) return false;
        var run = 0;
        while (run < line.Length && line[run] == line[0]) run++;
        return run >= 7 && (run == line.Length ? line[0] == '=' : line[run] == ' ' && line[0] != '=');
    }

    private static bool Changes(MergeRegion region, MergeSide side) => region.Kind switch
    {
        MergeRegionKind.Conflict or MergeRegionKind.Both => true,
        MergeRegionKind.Current => side == MergeSide.Current,
        MergeRegionKind.Incoming => side == MergeSide.Incoming,
        _ => false
    };

    private static string SideText(MergeRegion region, MergeSide side) => side == MergeSide.Current ? region.Current : region.Incoming;
}

/// <summary>
/// What the checks need from the three versions of a merge: their whole texts, the base's names, conflict markers and,
/// per language, bracket totals and whether they parse. They never change for a model, so every session of it shares them,
/// and typing in the result only redoes the work that depends on the result.
/// </summary>
internal sealed class Versions
{
    private static readonly ConditionalWeakTable<MergeModel, Versions> Known = new();
    private static readonly ConcurrentDictionary<(bool Slash, bool Hash), ConditionalWeakTable<string, HashSet<string>>> NamesOf = new();
    private readonly Lazy<HashSet<string>> _markers;

    private Versions(MergeModel model)
    {
        Texts =
        [
            string.Concat(model.Regions.Select(region => region.Base)),
            string.Concat(model.Regions.Select(region => region.Current)),
            string.Concat(model.Regions.Select(region => region.Incoming))
        ];
        TooLarge = Texts.Any(text => text.Length > MergeChecks.CharacterLimit);
        _markers = new(() => Texts.SelectMany(MergeChecks.Markers).ToHashSet(StringComparer.Ordinal));
    }

    public static Versions For(MergeModel model) => Known.GetValue(model, static key => new Versions(key));

    /// <summary>The base, current and incoming files, whole.</summary>
    public string[] Texts { get; }

    public bool TooLarge { get; }

    /// <summary>The names in the base, outside its comments.</summary>
    public HashSet<string> BaseNames(MergeCheckLanguage language) => Names(Texts[0], language);

    /// <summary>The marker lines the versions themselves contain, which the result may keep.</summary>
    public HashSet<string> Markers => _markers.Value;

    public ConcurrentDictionary<MergeCheckLanguage, int[][]> Brackets { get; } = new();

    public ConcurrentDictionary<MergeStructure, bool> Parse { get; } = new();

    /// <summary>
    /// The names in a text outside its comments, kept per text object: region texts are shared by every session of a model.
    /// A comment that mentions a name neither declares nor uses it. Strings are read, since interpolation uses names in them.
    /// </summary>
    public static HashSet<string> Names(string text, MergeCheckLanguage language) =>
        NamesOf.GetOrAdd((language.SlashComments, language.HashComments), static _ => new())
            .GetValue(text, key => Scan(key, language));

    // Identifiers: a letter or underscore followed by letters, digits or underscores, at least three characters long.
    private static HashSet<string> Scan(string text, MergeCheckLanguage language)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        while (index < text.Length)
        {
            // A string is skipped whole so a comment opener inside it is not taken for one, then its names are read.
            var skipped = MergeChecks.SkipQuoted(text, index, language);
            if (skipped != index)
            {
                if (MergeChecks.SkipComment(text, index, language) == index) names.UnionWith(Scan(text[(index + 1)..skipped], Plain));
                index = skipped;
                continue;
            }
            if (!(char.IsLetter(text[index]) || text[index] == '_')) { index++; continue; }
            var start = index;
            while (index < text.Length && (char.IsLetterOrDigit(text[index]) || text[index] == '_')) index++;
            // A name glued to a preceding digit is part of a number such as 0x1F or 10m, not an identifier.
            if (index - start >= MergeChecks.MinimumNameLength && (start == 0 || !char.IsDigit(text[start - 1]))) names.Add(text[start..index]);
        }
        return names;
    }

    private static readonly MergeCheckLanguage Plain = new(false, false, false, false, MergeStructure.None);
}

/// <summary>Which structured format a file is parsed as, if any.</summary>
public enum MergeStructure { None, Json, Xml }

/// <summary>How the checks read a file, chosen from its extension.</summary>
public sealed record MergeCheckLanguage(bool IsCode, bool SlashComments, bool HashComments, bool SingleQuoteStrings, MergeStructure Structure)
{
    private static readonly HashSet<string> SlashCode = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".java", ".js", ".jsx", ".mjs", ".cjs", ".ts", ".tsx", ".c", ".h", ".cc", ".cpp", ".cxx", ".hpp", ".hh", ".go", ".rs",
        ".kt", ".kts", ".swift", ".scala", ".dart", ".groovy", ".gradle", ".m", ".mm", ".php", ".css", ".scss", ".less", ".fs", ".fsx"
    };

    private static readonly HashSet<string> HashCode = new(StringComparer.OrdinalIgnoreCase)
    {
        ".py", ".rb", ".sh", ".bash", ".zsh", ".ps1", ".psm1", ".pl", ".r", ".jl", ".ex", ".exs", ".nim", ".cr"
    };

    private static readonly HashSet<string> Xml = new(StringComparer.OrdinalIgnoreCase)
    {
        ".xml", ".csproj", ".fsproj", ".vbproj", ".props", ".targets", ".xaml", ".axaml", ".resx", ".config", ".svg", ".plist", ".nuspec", ".xsd"
    };

    /// <summary>The way to read <paramref name="path"/>: code with slash or hash comments, JSON, XML, or plain text that gets only the generic checks.</summary>
    public static MergeCheckLanguage For(string path)
    {
        var extension = Path.GetExtension(path);
        if (extension.Equals(".json", StringComparison.OrdinalIgnoreCase) || extension.Equals(".jsonc", StringComparison.OrdinalIgnoreCase))
            return new(false, false, false, false, MergeStructure.Json);
        if (Xml.Contains(extension)) return new(false, false, false, false, MergeStructure.Xml);
        // Single quotes are strings or character literals in these languages; where they mean something else (a Rust
        // lifetime), every version is read the same way, and only a difference from the versions is ever reported.
        if (SlashCode.Contains(extension)) return new(true, true, false, true, MergeStructure.None);
        if (HashCode.Contains(extension)) return new(true, false, true, true, MergeStructure.None);
        return new(false, false, false, false, MergeStructure.None);
    }
}
