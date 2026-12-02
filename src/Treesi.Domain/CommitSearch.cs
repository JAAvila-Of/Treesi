namespace Treesi.Domain;

/// <summary>Where a commit search looks: every branch, tag and remote-tracking branch, or only the checked-out branch.</summary>
public enum CommitSearchScope { AllReferences, CurrentBranch }

/// <summary>
/// Finds commits whose message or author contains <see cref="Text"/>, ignoring case and treating it as literal text,
/// or whose ID starts with it.
/// </summary>
public sealed record CommitSearchQuery(string Text, CommitSearchScope Scope = CommitSearchScope.AllReferences, int Limit = 50)
{
    public const int MaximumLength = 200;
    public const int MaximumLimit = 50;

    public void Validate(string repository)
    {
        if (string.IsNullOrWhiteSpace(repository) || repository.Contains('\0'))
            throw new InspectionException("invalid_path", "Choose a repository path without NUL characters.");
        if (string.IsNullOrWhiteSpace(Text) || Text.Length > MaximumLength || Text.Any(char.IsControl))
            throw new InspectionException("invalid_commit_search", "Search for 1 to 200 characters without control characters.");
        if (!Enum.IsDefined(Scope) || Limit is < 1 or > MaximumLimit)
            throw new InspectionException("invalid_commit_search", "Commit searches return 1 to 50 results from all references or the current branch.");
    }

    /// <summary>True when the text could be the start of a commit ID.</summary>
    public bool LooksLikeCommitId => Text.Trim() is { Length: >= 4 and <= 64 } id && id.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F');
}

/// <summary>Commits found for a search, newest first; <see cref="HasMore"/> reports that more matched than were returned.</summary>
public sealed record CommitSearchResult(string Root, string Text, CommitSearchScope Scope, IReadOnlyList<CommitSummary> Items, bool HasMore,
    string ContentTrust = "untrusted");
