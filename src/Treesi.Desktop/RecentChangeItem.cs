using System.ComponentModel;
using Treesi.Domain;

namespace Treesi.Desktop;

public sealed class RecentChangeItem(RecentChangeTarget target) : INotifyPropertyChanged
{
    public Avalonia.Media.Geometry Icon => Target.WorktreeRoot is null ? Appearance.ReviewGlyphs.Branch : Appearance.ReviewGlyphs.Worktree;
    public RecentChangeTarget Target { get; internal set; } = target;
    public RepositorySnapshot? Snapshot { get; internal set; }
    internal long ReadVersion { get; set; }
    public DateTimeOffset? ObservedAt { get; internal set; }
    public bool Unseen { get; internal set; }
    public double PulseOpacity { get; internal set; }
    public string MonitorState { get; internal set; } = target.WorktreeRoot is null ? "Last commit" : target.IsUnavailable ? "Unavailable" : target.GitDirectory is null ? "Paused · monitor limit" : "Live";
    public string Name => Target.Name;
    public string Location => Target.WorktreeRoot ?? "No active worktree";
    public string Count => Snapshot is null ? "" : Snapshot.Files.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public bool HasCount => Snapshot is not null;
    public string Activity => ObservedAt is { } time ? Relative(time) : Target.WorktreeRoot is null && Target.CommitTime is { } committed ? "Last commit · " + Relative(committed)
        : Snapshot is null ? "Not inspected" : Snapshot.Files.Count > 0 ? "Existing changes" : "No changes detected";
    public string Details => Location + "\n" + MonitorState + (ObservedAt is { } time ? "\nLast detected by Treesi: " + time.ToLocalTime().ToString("O") : "");
    public event PropertyChangedEventHandler? PropertyChanged;
    public override string ToString() => Name + " · " + Activity + " · " + MonitorState;
    internal void Notify() => PropertyChanged?.Invoke(this, new(null));
    private static string Relative(DateTimeOffset value)
    {
        var elapsed = DateTimeOffset.UtcNow - value;
        return elapsed.TotalSeconds < 60 ? "Just now" : elapsed.TotalMinutes < 60 ? $"{(int)elapsed.TotalMinutes} min ago"
            : elapsed.TotalHours < 24 ? $"{(int)elapsed.TotalHours} h ago" : $"{(int)elapsed.TotalDays} d ago";
    }
}
