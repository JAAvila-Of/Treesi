namespace Treesi.Domain;

public sealed record RecentChangeTarget(string Id, string? Branch, string? WorktreeRoot, string? CommitId,
    DateTimeOffset? CommitTime, string? GitDirectory = null, string? CommonDirectory = null, bool IsUnavailable = false)
{
    public string Name => Branch?.StartsWith("refs/heads/", StringComparison.Ordinal) == true ? Branch[11..]
        : WorktreeRoot is not null ? Path.GetFileName(Path.TrimEndingDirectorySeparator(WorktreeRoot)) : "Detached HEAD";
}

public sealed record RecentChangesCatalog(string Root, IReadOnlyList<RecentChangeTarget> Targets, bool HasMore = false);
public sealed record RepositoryActivity(string TargetId, IReadOnlyList<string> Paths, bool Metadata = false, bool Resync = false, string? Error = null, bool References = false, bool WatchTopology = false);
