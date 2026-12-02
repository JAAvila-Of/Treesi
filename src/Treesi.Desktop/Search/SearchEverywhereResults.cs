using System.Globalization;
using Avalonia.Media;
using Treesi.Desktop.Appearance;
using Treesi.Domain;

namespace Treesi.Desktop;

/// <summary>A run of a title that either matched the typed text or did not, for highlighting.</summary>
public sealed record HighlightSegment(string Text, bool IsMatch)
{
    public static IReadOnlyList<HighlightSegment> Split(string text, IReadOnlyList<int> positions)
    {
        var matched = new HashSet<int>(positions);
        var segments = new List<HighlightSegment>();
        var start = 0;
        for (var index = 1; index <= text.Length; index++)
            if (index == text.Length || matched.Contains(index) != matched.Contains(start))
            {
                segments.Add(new(text[start..index], matched.Contains(start)));
                start = index;
            }
        return segments;
    }
}

/// <summary>A place in a file: one-based line and column, and how many characters to select.</summary>
public sealed record TextLocation(int Line, int Column, int Length);

/// <summary>A line found by a text search, with where it was read from and how long the highlighted match is.</summary>
public sealed record TextHit(TextSearchMatch Match, TextSearchSource Source, string? CommitId, int Length);

/// <summary>A row in the global search list.</summary>
public abstract record SearchRow;

/// <summary>A group title in the All tab.</summary>
public sealed record SearchHeaderRow(string Title) : SearchRow;

/// <summary>Opens a category's own tab to see more of its results.</summary>
public sealed record SearchMoreRow(SearchCategory Category, string Label) : SearchRow;

/// <summary>A quiet line such as "Searching commits…" or a prefix reminder.</summary>
public sealed record SearchHintRow(string Text) : SearchRow;

/// <summary>A result that can be opened. <see cref="Target"/> holds what the navigation needs.</summary>
public sealed record SearchResultRow(SearchCategory Category, string Key, string Title, IReadOnlyList<int> Highlights, string Detail, string Meta, int Score, object Target) : SearchRow
{
    public IReadOnlyList<HighlightSegment> TitleSegments => HighlightSegment.Split(Title, Highlights);
    public bool HasFileIcon => Target is string or FileChange or TextHit;
    public string FileIcon => Target is TextHit hit ? FileTypeIcons.ForName(hit.Match.Path[(hit.Match.Path.LastIndexOf('/') + 1)..]) : HasFileIcon ? FileTypeIcons.ForName(Title) : "";
    public FontFamily FileIconFont => FileTypeIcons.Font;
    public Geometry? Glyph => Target switch
    {
        GraphReference reference => ReviewGlyphs.ForReference(reference.Kind),
        CommitSummary => ReviewGlyphs.Commit,
        _ => null
    };
    public bool HasGlyph => Glyph is not null;
    public RecentFileBadge? Badge => Target is FileChange change ? new ChangedFileItem(change).FirstBadge : null;
    public string AccessibleName => $"{Title}, {Category switch { SearchCategory.Files => "file", SearchCategory.Changes => "changed file", SearchCategory.References => "reference", SearchCategory.Text => "text match", _ => "commit" }}" +
        (Detail.Length > 0 ? ", " + Detail : "") + (Meta.Length > 0 ? ", " + Meta : "");
}

/// <summary>Orders each kind of result for the global search, best first.</summary>
public static class SearchEverywhereRanking
{
    private const int ExactName = 1000;

    /// <summary>
    /// Matches file names first. Typing a folder separator or several words also matches the folders, so
    /// "reports accion" finds a file inside Reports/Accionista. An exact name always leads.
    /// </summary>
    public static (IReadOnlyList<SearchResultRow> Rows, int Total) Files(IEnumerable<string> paths, string text, int limit) =>
        RankPaths(paths.Select(path => (path, (object)path)), text, limit, SearchCategory.Files, sortEmpty: false);

    public static (IReadOnlyList<SearchResultRow> Rows, int Total) Changes(IEnumerable<FileChange> changes, string text, int limit) =>
        RankPaths(changes.Select(change => (change.Path, (object)change)), text, limit, SearchCategory.Changes, sortEmpty: true);

    private static (IReadOnlyList<SearchResultRow>, int) RankPaths(IEnumerable<(string Path, object Target)> items, string text, int limit, SearchCategory category, bool sortEmpty)
    {
        var rows = new List<SearchResultRow>();
        var usePath = text.IndexOfAny(['/', '\\', ' ']) >= 0;
        foreach (var (path, target) in items)
        {
            var slash = path.LastIndexOf('/');
            var name = path[(slash + 1)..];
            var directory = slash < 0 ? "Repository root" : path[..slash];
            if (text.Length == 0)
            {
                if (sortEmpty) rows.Add(new(category, path, name, [], directory, "", 0, target));
                continue;
            }
            if (FuzzyMatcher.Match(text, name) is { } byName)
            {
                var score = byName.Score * 2 + (name.Equals(text.Trim(), StringComparison.OrdinalIgnoreCase) ? ExactName : 0);
                rows.Add(new(category, path, name, byName.Positions, directory, "", score, target));
            }
            else if (usePath && FuzzyMatcher.Match(text, path) is { } byPath)
            {
                var highlights = byPath.Positions.Where(position => position > slash).Select(position => position - slash - 1).ToArray();
                rows.Add(new(category, path, name, highlights, directory, "", byPath.Score, target));
            }
        }
        var ordered = rows.OrderByDescending(row => row.Score).ThenBy(row => row.Key.Length).ThenBy(row => row.Key, StringComparer.Ordinal).ToList();
        return (ordered.Take(limit).ToArray(), ordered.Count);
    }

    /// <summary>Matches branch, tag and remote names without their refs/ prefixes; with nothing typed, the current branch leads.</summary>
    public static (IReadOnlyList<SearchResultRow> Rows, int Total) References(IEnumerable<GraphReference> references, string text, int limit)
    {
        var rows = new List<SearchResultRow>();
        foreach (var reference in references.Where(item => item.Kind != "head").DistinctBy(item => item.Name))
        {
            var name = ShortName(reference.Name);
            var kind = reference.Kind switch { "remote" => "remote", "tag" => "tag", _ => reference.IsCurrent ? "current branch" : "local branch" };
            var detail = kind + " · " + reference.CommitId[..Math.Min(7, reference.CommitId.Length)];
            if (text.Length == 0) { rows.Add(new(SearchCategory.References, reference.Name, name, [], detail, "", reference.IsCurrent ? 1 : 0, reference)); continue; }
            if (FuzzyMatcher.Match(text, name) is not { } match) continue;
            rows.Add(new(SearchCategory.References, reference.Name, name, match.Positions, detail, "", match.Score + (name.Equals(text.Trim(), StringComparison.OrdinalIgnoreCase) ? ExactName : 0), reference));
        }
        var ordered = rows.OrderByDescending(row => row.Score).ThenBy(row => KindOrder(((GraphReference)row.Target).Kind)).ThenBy(row => row.Title, StringComparer.Ordinal).ToList();
        return (ordered.Take(limit).ToArray(), ordered.Count);
    }

    private static int KindOrder(string kind) => kind switch { "branch" => 0, "tag" => 1, _ => 2 };

    public static string ShortName(string name)
    {
        foreach (var prefix in new[] { "refs/heads/", "refs/tags/", "refs/remotes/" })
            if (name.StartsWith(prefix, StringComparison.Ordinal)) return name[prefix.Length..];
        return name;
    }

    private const int TextWidth = 160;

    /// <summary>
    /// One row per matching line, in the provider's order. The line is shown without its indentation, cut around the match
    /// when it is long, with the match highlighted; the file name and line number go beside it.
    /// </summary>
    public static IReadOnlyList<SearchResultRow> Text(TextSearchResult result, TextSearchQuery query) => result.Matches.Select(match =>
    {
        // A very long line arrives as a window around the match; ellipses show that it continues.
        var clippedStart = match.LineOffset > 0 ? "…" : "";
        var source = clippedStart + match.LineText + (match.ClippedEnd ? "…" : "");
        var (start, length) = LocateMatch(match.LineText, match.Column - match.LineOffset, query);
        start += clippedStart.Length;
        var indent = source.Length - source.TrimStart().Length;
        var shown = source.Trim();
        var offset = indent;
        if (shown.Length > TextWidth)
        {
            var from = Math.Clamp(start - indent - TextWidth / 3, 0, shown.Length - TextWidth);
            var prefix = from > 0 ? "…" : "";
            shown = prefix + shown.Substring(from, TextWidth) + (from + TextWidth < shown.Length ? "…" : "");
            offset = indent + from - prefix.Length;
        }
        var highlights = Enumerable.Range(start - offset, length).Where(index => index >= 0 && index < shown.Length).ToArray();
        var slash = match.Path.LastIndexOf('/');
        var name = match.Path[(slash + 1)..];
        var folder = slash < 0 ? "Repository root" : match.Path[..slash];
        return new SearchResultRow(SearchCategory.Text, $"{match.Path}:{match.Line}:{match.Column}", shown, highlights, folder, $"{name}:{match.Line}", 0,
            new TextHit(match, result.Source, result.CommitId, length));
    }).ToArray();

    /// <summary>Where the match starts in the line and how long it is, starting from the column Git reported.</summary>
    internal static (int Start, int Length) LocateMatch(string line, int column, TextSearchQuery query)
    {
        var from = Math.Clamp(column - 1, 0, line.Length);
        if (query.Regex)
        {
            try
            {
                var found = new System.Text.RegularExpressions.Regex(query.Text, (query.MatchCase ? System.Text.RegularExpressions.RegexOptions.None
                    : System.Text.RegularExpressions.RegexOptions.IgnoreCase) | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)).Match(line, from);
                if (found.Success && found.Length > 0) return (found.Index, found.Length);
            }
            catch (Exception error) when (error is ArgumentException or System.Text.RegularExpressions.RegexMatchTimeoutException) { }
        }
        else
        {
            var comparison = query.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            var index = line.IndexOf(query.Text, from, comparison);
            if (index < 0) index = line.IndexOf(query.Text, comparison);
            if (index >= 0) return (index, query.Text.Length);
        }
        // The two regular-expression dialects can differ; highlight the word where Git found the match.
        var end = from;
        while (end < line.Length && (char.IsLetterOrDigit(line[end]) || line[end] == '_')) end++;
        return (from, Math.Max(1, end - from));
    }

    /// <summary>Commits keep the provider's order: a matching ID first, then newest first.</summary>
    public static IReadOnlyList<SearchResultRow> Commits(CommitSearchResult result, string text)
    {
        var needle = text.Trim();
        return result.Items.Select(commit =>
        {
            var highlights = new List<int>();
            for (var index = commit.Subject.IndexOf(needle, StringComparison.OrdinalIgnoreCase); needle.Length > 0 && index >= 0;
                index = commit.Subject.IndexOf(needle, index + needle.Length, StringComparison.OrdinalIgnoreCase))
                highlights.AddRange(Enumerable.Range(index, needle.Length));
            var date = DateTimeOffset.TryParse(commit.AuthoredAt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var when)
                ? when.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.InvariantCulture) : commit.AuthoredAt;
            return new SearchResultRow(SearchCategory.Commits, commit.CommitId, commit.Subject, highlights, $"{commit.Author} · {date}", commit.CommitId[..7], 0, commit);
        }).ToArray();
    }
}
