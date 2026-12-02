using Treesi.Domain;

namespace Treesi.Desktop;

internal sealed class DiffSyntaxUpgrade
{
    private CancellationTokenSource? _request;
    internal Task Pending { get; private set; } = Task.CompletedTask;

    internal void Start(FileDiff diff, DiffPresentation initial, Action<DiffPresentation> apply)
    {
        Cancel();
        if (diff.Hunks.Count == 0 || TextMateColorizer.ScopeFor(diff.Path, initial.Language) is not { } scope) return;
        var request = _request = new CancellationTokenSource();
        Pending = RunAsync(scope, diff, initial, apply, request);
    }

    internal void Cancel()
    {
        var previous = _request;
        _request = null;
        previous?.Cancel();
        Pending = Task.CompletedTask;
    }

    private async Task RunAsync(string scope, FileDiff diff, DiffPresentation initial, Action<DiffPresentation> apply, CancellationTokenSource request)
    {
        var token = request.Token;
        try
        {
            var styled = await Task.Run(() => TextMateColorizer.TryColorDiff(scope, diff, initial, token), token);
            if (_request == request && !token.IsCancellationRequested && styled is not null) apply(styled);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (_request == request) _request = null;
            request.Dispose();
        }
    }
}
