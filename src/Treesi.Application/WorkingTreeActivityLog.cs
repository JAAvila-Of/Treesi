namespace Treesi.Application;

/// <summary>Outside activity seen in one working folder. Absence of activity is not proof that nothing else is working there.</summary>
public sealed record ExternalActivitySummary(int FileCount, DateTimeOffset? LastAt, IReadOnlyList<string> SamplePaths, bool MetadataChanged, TimeSpan ObservedFor);

/// <summary>Remembers recent monitor events per working folder, excluding writes Treesi performs itself.</summary>
public sealed class WorkingTreeActivityLog
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan OwnWriteTail = TimeSpan.FromSeconds(2);
    /// <summary>Longest pause, such as a refresh, after which the observation period continues instead of restarting.</summary>
    public static readonly TimeSpan ResumeGap = TimeSpan.FromSeconds(10);
    private const int SampleSize = 3;

    private static readonly StringComparer RootComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly object _gate = new();
    private readonly Dictionary<string, Folder> _folders = new(RootComparer);

    private sealed record Entry(DateTimeOffset At, IReadOnlyList<string> Paths, bool Metadata);

    private sealed class Folder(DateTimeOffset observedSince)
    {
        public DateTimeOffset ObservedSince { get; set; } = observedSince;
        public DateTimeOffset? PausedAt { get; set; }
        public List<Entry> Entries { get; } = [];
        public int OwnWrites { get; set; }
        public DateTimeOffset? OwnWriteEnded { get; set; }
    }

    public void BeginObserving(string root, DateTimeOffset at)
    {
        lock (_gate)
        {
            if (!_folders.TryGetValue(Normalize(root), out var folder)) { _folders.Add(Normalize(root), new Folder(at)); return; }
            if (folder.PausedAt is not { } paused) return;
            if (at - paused > ResumeGap) folder.ObservedSince = at;
            folder.PausedAt = null;
        }
    }

    /// <summary>Stops recording without forgetting recent activity, so a refresh does not hide it.</summary>
    public void PauseObserving(DateTimeOffset at)
    {
        lock (_gate)
            foreach (var folder in _folders.Values) folder.PausedAt ??= at;
    }

    public void StopObserving()
    {
        lock (_gate) _folders.Clear();
    }

    public void BeginOwnWrite(string root)
    {
        lock (_gate)
            if (_folders.TryGetValue(Normalize(root), out var folder)) folder.OwnWrites++;
    }

    public void EndOwnWrite(string root, DateTimeOffset at)
    {
        lock (_gate)
        {
            if (!_folders.TryGetValue(Normalize(root), out var folder)) return;
            folder.OwnWrites = Math.Max(0, folder.OwnWrites - 1);
            folder.OwnWriteEnded = at;
        }
    }

    public void Record(string root, IReadOnlyList<string> paths, bool metadata, DateTimeOffset at)
    {
        if (paths.Count == 0 && !metadata) return;
        lock (_gate)
        {
            if (!_folders.TryGetValue(Normalize(root), out var folder) || folder.PausedAt is not null || folder.OwnWrites > 0 ||
                folder.OwnWriteEnded is { } ended && at <= ended + OwnWriteTail) return;
            folder.Entries.RemoveAll(entry => entry.At <= at - Window);
            folder.Entries.Add(new(at, [.. paths], metadata));
        }
    }

    public ExternalActivitySummary Summarize(string root, DateTimeOffset now, string? scopePath = null)
    {
        lock (_gate)
        {
            if (!_folders.TryGetValue(Normalize(root), out var folder)) return new(0, null, [], false, TimeSpan.Zero);
            var observed = now - folder.ObservedSince;
            observed = observed < TimeSpan.Zero ? TimeSpan.Zero : observed > Window ? Window : observed;
            var recent = folder.Entries.Where(entry => entry.At > now - Window && entry.At <= now)
                .Select(entry => scopePath is null ? entry : entry with { Paths = entry.Paths.Where(path => path == scopePath).ToArray() })
                .Where(entry => entry.Paths.Count > 0 || entry.Metadata)
                .ToArray();
            var newestFirst = recent.Reverse().SelectMany(entry => entry.Paths.Reverse()).Distinct(StringComparer.Ordinal).ToArray();
            return new(newestFirst.Length, recent.Length == 0 ? null : recent.Max(entry => entry.At),
                newestFirst.Take(SampleSize).ToArray(), recent.Any(entry => entry.Metadata), observed);
        }
    }

    private static string Normalize(string root) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
}
