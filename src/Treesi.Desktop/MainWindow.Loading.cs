using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Treesi.Desktop.Appearance;

namespace Treesi.Desktop;

public sealed partial class MainWindow
{
    private object? _repositoryLoaderOwner;
    private readonly CancellationTokenSource _startupLifetime = new();
    private static readonly TimeSpan MinimumStartupSplash = TimeSpan.FromSeconds(1.5);
    public Task PendingStartup { get; private set; } = Task.CompletedTask;

    private void InitializeLoading(string? initialPath, bool showStartupSplash)
    {
        var splash = Required<Control>("StartupSplash");
        splash.IsVisible = showStartupSplash;
        Opened += (_, _) => PendingStartup = RunStartupAsync(initialPath, showStartupSplash);
        Closed += (_, _) =>
        {
            _startupLifetime.Cancel();
            Required<JellyfishMark>("StartupJellyfish").IsActive = false;
            Required<JellyfishMark>("RepositoryJellyfish").IsActive = false;
            _startupLifetime.Dispose();
        };
    }

    private async Task RunStartupAsync(string? initialPath, bool splash)
    {
        if (!splash) { if (initialPath is not null) await OpenRepositoryAsync(initialPath); return; }
        var mark = Required<JellyfishMark>("StartupJellyfish");
        mark.IsActive = true;
        var token = _startupLifetime.Token;
        try
        {
            // Give the splash its first frame before starting optional repository I/O.
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            if (_closed) return;
            var visible = Stopwatch.StartNew();
            if (initialPath is not null) await OpenRepositoryAsync(initialPath);
            if (_closed) return;
            var remaining = MinimumStartupSplash - visible.Elapsed;
            if (remaining > TimeSpan.Zero) await Task.Delay(remaining, token);
            token.ThrowIfCancellationRequested();
            await DepartStartupAsync(token);
        }
        catch (OperationCanceledException) { }
        finally
        {
            mark.IsActive = false;
            Required<Control>("StartupSplash").IsVisible = false;
        }
    }

    private async Task DepartStartupAsync(CancellationToken token)
    {
        var splash = Required<Control>("StartupSplash"); var mark = Required<JellyfishMark>("StartupJellyfish");
        var caption = Required<Control>("StartupWordmark");
        var translation = new TranslateTransform(); mark.RenderTransform = translation;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var elapsed = Stopwatch.StartNew();
        const double duration = 560;
        var distance = ClientSize.Height / 2 + mark.Bounds.Height;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000d / 30) };
        timer.Tick += (_, _) =>
        {
            var progress = Math.Clamp(elapsed.Elapsed.TotalMilliseconds / duration, 0, 1);
            var eased = progress * progress * (3 - 2 * progress);
            translation.Y = -distance * progress * progress;
            caption.Opacity = 1 - eased;
            splash.Opacity = 1 - Math.Clamp((eased - .35) / .65, 0, 1);
            if (progress >= 1) { timer.Stop(); completion.TrySetResult(); }
        };
        using var registration = token.Register(() => Dispatcher.UIThread.Post(() => { timer.Stop(); completion.TrySetCanceled(token); }));
        timer.Start();
        try { await completion.Task; }
        finally { timer.Stop(); }
    }

    private void BeginRepositoryLoader(object owner, string message)
    {
        _repositoryLoaderOwner = owner;
        Required<TextBlock>("RepositoryLoadingCaption").Text = message;
        Required<Control>("RepositoryLoading").IsVisible = true;
        Required<JellyfishMark>("RepositoryJellyfish").IsActive = !Required<Control>("StartupSplash").IsVisible;
    }

    private void EndRepositoryLoader(object owner)
    {
        if (!ReferenceEquals(owner, _repositoryLoaderOwner)) return;
        StopRepositoryLoader();
    }

    private void StopRepositoryLoader()
    {
        _repositoryLoaderOwner = null;
        Required<JellyfishMark>("RepositoryJellyfish").IsActive = false;
        Required<Control>("RepositoryLoading").IsVisible = false;
    }
}
