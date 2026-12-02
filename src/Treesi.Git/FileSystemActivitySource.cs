using Treesi.Application;
using Treesi.Domain;

namespace Treesi.Git;

/// <summary>File events invalidate Git snapshots; events never supply authoritative status.</summary>
public sealed class FileSystemActivitySource : IRepositoryActivitySource
{
    public IDisposable Subscribe(RecentChangeTarget target, Action<RepositoryActivity> changed)
    {
        if (target.WorktreeRoot is null || target.GitDirectory is null || target.CommonDirectory is null) throw new ArgumentException("A resolved working tree is required.");
        var watchers = new List<FileSystemWatcher>();
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        void Add(string directory, bool recursive, bool metadata, bool catalog = false)
        {
            if (!Directory.Exists(directory)) return;
            var watcher = new FileSystemWatcher(directory) { IncludeSubdirectories = recursive, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size };
            watchers.Add(watcher);
            void Notify(string path)
            {
                if (metadata)
                {
                    if (catalog) { changed(new(target.Id, [], Metadata: true, References: true, Resync: true, WatchTopology: true)); return; }
                    var relative = Path.GetRelativePath(directory, path).Replace('\\', '/');
                    if (relative is "HEAD" or "index" or "MERGE_HEAD" or "CHERRY_PICK_HEAD" or "REVERT_HEAD" or "REBASE_HEAD" or "rebase-merge" or "rebase-apply" && !string.Equals(directory, target.GitDirectory, comparison)) return;
                    if (recursive || relative is "HEAD" or "index" or "MERGE_HEAD" or "CHERRY_PICK_HEAD" or "REVERT_HEAD" or "REBASE_HEAD" or "rebase-merge" or "rebase-apply" or "config" or "config.worktree" or "packed-refs" or "exclude" or "refs" or "reftable" or "worktrees")
                        changed(new(target.Id, [], Metadata: !recursive && relative is not "packed-refs", Resync: relative is "refs" or "reftable" or "worktrees", References: recursive || relative is "HEAD" or "packed-refs" or "refs" or "reftable" or "worktrees", WatchTopology: relative is "refs" or "reftable" or "worktrees"));
                }
                else
                {
                    var relative = Path.GetRelativePath(target.WorktreeRoot, path).Replace('\\', '/');
                    if (relative == ".git" || relative.StartsWith(".git/", comparison)) return;
                    changed(new(target.Id, [relative], Metadata: Path.GetFileName(relative) == ".gitignore"));
                }
            }
            watcher.Changed += (_, args) => Notify(args.FullPath);
            watcher.Created += (_, args) => Notify(args.FullPath);
            watcher.Deleted += (_, args) => Notify(args.FullPath);
            watcher.Renamed += (_, args) => { Notify(args.OldFullPath); Notify(args.FullPath); };
            watcher.Error += (_, _) => changed(new(target.Id, [], Metadata: true, Resync: true, Error: "Monitoring lost events. State was resynchronized; refresh if live updates stop."));
            watcher.EnableRaisingEvents = true;
        }
        try
        {
            Add(target.WorktreeRoot, true, false);
            Add(target.GitDirectory, false, true);
            if (!string.Equals(target.GitDirectory, target.CommonDirectory, comparison)) Add(target.CommonDirectory, false, true);
            Add(Path.Combine(target.CommonDirectory, "refs"), true, true);
            Add(Path.Combine(target.CommonDirectory, "reftable"), true, true);
            Add(Path.Combine(target.CommonDirectory, "info"), false, true);
            Add(Path.Combine(target.CommonDirectory, "worktrees"), false, true, catalog: true);
            return new Subscription(watchers);
        }
        catch { foreach (var watcher in watchers) watcher.Dispose(); throw; }
    }
    private sealed class Subscription(List<FileSystemWatcher> watchers) : IDisposable
    {
        public void Dispose() { foreach (var watcher in watchers) watcher.Dispose(); }
    }
}
