namespace Treesi.Domain;

/// <summary>Where a text search looks: the files on disk now, or the files of the checked-out commit.</summary>
public enum TextSearchSource { WorkingCopy, Committed }

/// <summary>
/// Finds lines that contain <see cref="Text"/>. The text is literal unless <see cref="Regex"/> is set; matching ignores case
/// unless <see cref="MatchCase"/> is set. <see cref="FileMasks"/> limits the search to file name patterns such as <c>*.cs</c>.
/// </summary>
public sealed record TextSearchQuery(string Text, TextSearchSource Source = TextSearchSource.WorkingCopy, bool MatchCase = false,
    bool WholeWord = false, bool Regex = false, IReadOnlyList<string>? FileMasks = null, int Limit = 200)
{
    public const int MinimumLength = 2, MaximumLength = 200, MaximumLimit = 200, MaximumMasks = 10, MatchesPerFile = 20;

    public void Validate(string repository)
    {
        if (string.IsNullOrWhiteSpace(repository) || repository.Contains('\0'))
            throw new InspectionException("invalid_path", "Choose a repository path without NUL characters.");
        if (Text is null || Text.Length is < MinimumLength or > MaximumLength || string.IsNullOrWhiteSpace(Text) || Text.Any(char.IsControl))
            throw new InspectionException("invalid_text_search", "Search for 2 to 200 characters without control characters.");
        if (!Enum.IsDefined(Source) || Limit is < 1 or > MaximumLimit)
            throw new InspectionException("invalid_text_search", "Text searches return 1 to 200 matches from the working copy or the checked-out commit.");
        if (FileMasks is { } masks && (masks.Count > MaximumMasks || masks.Any(mask => !IsSimpleMask(mask))))
            throw new InspectionException("invalid_text_search", "Use up to 10 file patterns made of letters, digits, *, ?, ., -, _ and /, such as *.cs.");
    }

    /// <summary>A file name pattern without traversal, Git pathspec magic or shell characters.</summary>
    public static bool IsSimpleMask(string mask) =>
        mask.Length is > 0 and <= 100 && !mask.Contains("..", StringComparison.Ordinal) && !mask.StartsWith('/') && !mask.StartsWith(':')
        && mask.All(character => char.IsLetterOrDigit(character) || character is '*' or '?' or '.' or '-' or '_' or '/');

    /// <summary>
    /// True when a repository path matches one of the patterns, ignoring case. A pattern without "/" matches the file name
    /// (<c>*.cs</c>); with "/" it matches the whole path, where <c>**</c> spans folders (<c>src/**/*.cs</c>).
    /// </summary>
    public static bool MatchesMask(IReadOnlyList<string> masks, string path)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];
        return masks.Any(mask => System.Text.RegularExpressions.Regex.IsMatch(mask.Contains('/') ? path : name, MaskPattern(mask),
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)));
    }

    private static string MaskPattern(string mask) => "^" + System.Text.RegularExpressions.Regex.Escape(mask)
        .Replace(@"\*\*/", "(?:.*/)?", StringComparison.Ordinal).Replace(@"\*\*", ".*", StringComparison.Ordinal)
        .Replace(@"\*", "[^/]*", StringComparison.Ordinal).Replace(@"\?", "[^/]", StringComparison.Ordinal) + "$";

    /// <summary>Splits "*.cs, *.md" into its patterns.</summary>
    public static IReadOnlyList<string> ParseMasks(string? text) =>
        (text ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>
/// One matching line: its file, one-based line and column of the first match, and the line's text. A very long line is
/// kept only around the match: <see cref="LineText"/> then starts at character <see cref="LineOffset"/> of the line, and
/// <see cref="ClippedEnd"/> says the line continues after it.
/// </summary>
public sealed record TextSearchMatch(string Path, int Line, int Column, string LineText, int LineOffset = 0, bool ClippedEnd = false);

/// <summary>Matching lines, in file order; <see cref="CommitId"/> is set when the committed files were searched.</summary>
public sealed record TextSearchResult(string Root, string Text, TextSearchSource Source, string? CommitId, IReadOnlyList<TextSearchMatch> Matches,
    bool HasMore, string ContentTrust = "untrusted");
