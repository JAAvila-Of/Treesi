using Treesi.Domain;

namespace Treesi.Application;

public interface IRecentChangesReader
{
    Task<RecentChangesCatalog> CatalogAsync(string repository, CancellationToken cancellationToken = default);
    Task<RepositorySnapshot> ChangesAsync(RecentChangeTarget target, RepositorySnapshot? previous,
        RepositoryActivity? activity, CancellationToken cancellationToken = default);
    Task<FileDiff> DiffAsync(RepositorySnapshot snapshot, string path, Comparison comparison, DiffOptions options, CancellationToken cancellationToken = default);
}

public interface IRepositoryActivitySource
{
    IDisposable Subscribe(RecentChangeTarget target, Action<RepositoryActivity> changed);
}

public sealed class InstrumentedRecentChangesReader(IRecentChangesReader inner) : IRecentChangesReader
{
    public Task<RecentChangesCatalog> CatalogAsync(string repository, CancellationToken cancellationToken = default) =>
        InstrumentedInspectionService.MeasureAsync("recent.catalog", () => inner.CatalogAsync(repository, cancellationToken));
    public Task<RepositorySnapshot> ChangesAsync(RecentChangeTarget target, RepositorySnapshot? previous, RepositoryActivity? activity, CancellationToken cancellationToken = default) =>
        InstrumentedInspectionService.MeasureAsync("recent.changes", () => inner.ChangesAsync(target, previous, activity, cancellationToken));
    public Task<FileDiff> DiffAsync(RepositorySnapshot snapshot, string path, Comparison comparison, DiffOptions options, CancellationToken cancellationToken = default) =>
        InstrumentedInspectionService.MeasureAsync("recent.diff", () => inner.DiffAsync(snapshot, path, comparison, options, cancellationToken));
}

/// <summary>Groups bursts into bounded batches; a single consumer preserves fairness during continuous writes.</summary>
public sealed class RecentChangesMonitor : IDisposable
{
    private readonly System.Threading.Channels.Channel<bool> _wake = System.Threading.Channels.Channel.CreateBounded<bool>(1);
    private readonly Dictionary<string, RepositoryActivity> _pending = new(StringComparer.Ordinal);
    private readonly List<IDisposable> _subscriptions = [];
    private readonly HashSet<string> _targets = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    public Task Completion { get; }
    public RecentChangesMonitor(IRepositoryActivitySource source, IEnumerable<RecentChangeTarget> targets,
        Func<IReadOnlyList<RepositoryActivity>, CancellationToken, Task> receive, TimeSpan? batchWindow = null,
        Action<RepositoryActivity>? observed = null)
    {
        var watched = targets.ToArray();
        foreach (var target in watched) _targets.Add(target.Id);
        foreach (var target in watched)
        {
            // Observers see each source event as it arrives, before batching bounds or merges its paths.
            try { _subscriptions.Add(source.Subscribe(target, activity => { if (!_stop.IsCancellationRequested) observed?.Invoke(activity); Enqueue(activity); })); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            { Enqueue(new(target.Id, [], Resync: true, Error: "Live monitoring is unavailable. Refresh to retry.")); }
        }
        Completion = Task.Run(async () =>
        {
            try
            {
                while (await _wake.Reader.WaitToReadAsync(_stop.Token))
                {
                    await Task.Delay(batchWindow ?? TimeSpan.FromMilliseconds(300), _stop.Token);
                    RepositoryActivity[] batch;
                    lock (_gate) { batch = _pending.Values.ToArray(); _pending.Clear(); while (_wake.Reader.TryRead(out _)) { } }
                    _stop.Token.ThrowIfCancellationRequested(); await receive(batch, _stop.Token);
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        });
    }
    private void Enqueue(RepositoryActivity activity)
    {
        lock (_gate)
        {
            if (_stop.IsCancellationRequested || !_targets.Contains(activity.TargetId)) return;
            _pending.TryGetValue(activity.TargetId, out var previous);
            var paths = (previous?.Paths ?? []).Concat(activity.Paths).Distinct(StringComparer.Ordinal).Take(257).ToArray();
            _pending[activity.TargetId] = activity with
            {
                Paths = paths.Length > 256 ? [] : paths,
                Resync = activity.Resync || previous?.Resync == true || paths.Length > 256,
                Metadata = activity.Metadata || previous?.Metadata == true,
                References = activity.References || previous?.References == true,
                WatchTopology = activity.WatchTopology || previous?.WatchTopology == true,
                Error = activity.Error ?? previous?.Error
            };
            _wake.Writer.TryWrite(true);
        }
    }
    public void Dispose()
    {
        lock (_gate) { if (_stop.IsCancellationRequested) return; _stop.Cancel(); _pending.Clear(); }
        foreach (var subscription in _subscriptions) subscription.Dispose();
        _wake.Writer.TryComplete();
    }
    public void Resynchronize()
    { foreach (var target in _targets) Enqueue(new(target, [], Metadata: true, Resync: true)); }
}
