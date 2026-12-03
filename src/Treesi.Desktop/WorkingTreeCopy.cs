using System.Globalization;
using Treesi.Application;

namespace Treesi.Desktop;

/// <summary>Actions that rewrite files in the working folder or move its checked-out commit.</summary>
public enum WorkingTreeAction { Switch, Pull, SaveStash, ApplyStash, StartMerge, ResolveConflict, AbortMerge, ApplyResolution }

internal static class WorkingTreeCopy
{
    public static string Effect(WorkingTreeAction action, string? subject) => action switch
    {
        WorkingTreeAction.Switch => $"Files in this folder will change to {subject}.",
        WorkingTreeAction.Pull => "Files in this folder will move forward to the upstream commits.",
        WorkingTreeAction.SaveStash => "Tracked changes will leave this folder and be saved in a stash.",
        WorkingTreeAction.ApplyStash => $"The stash “{subject}” will write its changes into this folder.",
        WorkingTreeAction.StartMerge => $"Files in this folder will combine with {subject}. Conflicts are marked in place.",
        WorkingTreeAction.ResolveConflict => $"{subject} will be replaced with the chosen version.",
        WorkingTreeAction.AbortMerge => "Staged changes and edits to conflicted files in this folder will be discarded.",
        WorkingTreeAction.ApplyResolution => $"Write the result to {subject} and mark it resolved.",
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    public static string? Activity(ExternalActivitySummary summary, DateTimeOffset now, bool scoped)
    {
        if (summary.FileCount > 0)
        {
            var files = summary.FileCount == 1 ? "1 file" : $"{summary.FileCount} files";
            var git = summary.MetadataChanged ? " · Git state changed too" : "";
            return $"{files} changed outside Treesi · last {Duration(now - summary.LastAt!.Value)} ago\n{string.Join(", ", summary.SamplePaths)}{git}";
        }
        if (summary.MetadataChanged) return $"Git state changed outside Treesi · {Duration(now - summary.LastAt!.Value)} ago";
        return scoped ? null : $"No changes outside Treesi in the last {Duration(summary.ObservedFor)}. Another tool may still be working here.";
    }

    public static string Duration(TimeSpan span)
    {
        var seconds = Math.Max(0, (int)span.TotalSeconds);
        return seconds < 60
            ? seconds.ToString(CultureInfo.InvariantCulture) + " s"
            : Math.Max(1, seconds / 60).ToString(CultureInfo.InvariantCulture) + " min";
    }
}
