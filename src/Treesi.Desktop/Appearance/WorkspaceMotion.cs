using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace Treesi.Desktop.Appearance;

public sealed class WorkspaceMotion(Control owner) : IDisposable
{
    private CancellationTokenSource? _running;
    private Control? _target;
    private bool _reduced, _disposed;
    public Task Pending { get; private set; } = Task.CompletedTask;
    public bool Reduced
    {
        get => _reduced;
        set
        {
            _reduced = value;
            owner.Classes.Set("motion-enabled", !value && !_disposed);
            if (value) Stop();
        }
    }

    public void Reveal(Control target)
    {
        Stop();
        if (_reduced || _disposed || !target.IsVisible) return;
        _target = target;
        var cancellation = _running = new CancellationTokenSource();
        Pending = AnimateAsync(target, cancellation);
    }

    private static async Task AnimateAsync(Control target, CancellationTokenSource cancellation)
    {
        var modal = target.Classes.Contains("anchored-modal");
        var surface = modal || target.Classes.Contains("transient-surface") || target is MenuFlyoutPresenter;
        var transform = surface && (target.RenderTransform is null || target.RenderTransform.Value == Matrix.Identity);
        var originalTransform = target.RenderTransform;
        TransformGroup? entranceTransform = null;
        var start = new KeyFrame { Cue = new Cue(0) };
        var end = new KeyFrame { Cue = new Cue(1) };
        start.Setters.Add(new Setter(Visual.OpacityProperty, surface ? 0d : .88d));
        end.Setters.Add(new Setter(Visual.OpacityProperty, 1d));
        if (transform)
        {
            entranceTransform = new TransformGroup { Children = { new ScaleTransform(), new TranslateTransform() } };
            target.RenderTransform = entranceTransform;
            start.Setters.Add(new Setter(ScaleTransform.ScaleXProperty, .985d));
            start.Setters.Add(new Setter(ScaleTransform.ScaleYProperty, .985d));
            start.Setters.Add(new Setter(TranslateTransform.YProperty, 4d));
            end.Setters.Add(new Setter(ScaleTransform.ScaleXProperty, 1d));
            end.Setters.Add(new Setter(ScaleTransform.ScaleYProperty, 1d));
            end.Setters.Add(new Setter(TranslateTransform.YProperty, 0d));
        }
        var animation = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(modal ? 220 : surface ? 160 : 150),
            Easing = surface ? new SplineEasing(.16, 1, .3, 1) : new CubicEaseOut(),
            Children = { start, end }
        };
        try { await animation.RunAsync(target, cancellation.Token); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally
        {
            if (entranceTransform is not null && ReferenceEquals(target.RenderTransform, entranceTransform))
                target.RenderTransform = originalTransform;
        }
    }

    public void Stop()
    {
        _running?.Cancel(); _running?.Dispose(); _running = null;
        _target = null;
    }

    public void Stop(Control target) { if (ReferenceEquals(_target, target)) Stop(); }

    public void Dispose() { _disposed = true; Stop(); owner.Classes.Remove("motion-enabled"); }
}
