using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Styling;

namespace Treesi.Desktop;

/// <summary>
/// Motion for diff navigation: a short eased scroll to a destination and a fading highlight where it lands.
/// Both are skipped when the window has reduced motion, so the jump is immediate.
/// </summary>
internal static class DiffMotion
{
    internal static readonly TimeSpan ShortestScroll = TimeSpan.FromMilliseconds(180), LongestScroll = TimeSpan.FromMilliseconds(420);
    internal static readonly TimeSpan FlashDuration = TimeSpan.FromMilliseconds(600);
    private static readonly ConditionalWeakTable<object, CancellationTokenSource> Running = new();

    /// <summary>The most recent scroll or highlight, so tests and callers can wait for the motion to settle.</summary>
    internal static Task Pending { get; private set; } = Task.CompletedTask;

    internal static bool Enabled(Visual visual) => TopLevel.GetTopLevel(visual)?.Classes.Contains("motion-enabled") == true;

    /// <summary>
    /// Scrolls to a vertical offset, easing out when motion is enabled. Longer distances take a little longer, up to
    /// <see cref="LongestScroll"/>, so the eye can follow them. A newer scroll of the same viewer replaces this one.
    /// </summary>
    /// <returns>True when the scroll reached its destination; false when a newer scroll replaced it.</returns>
    internal static Task<bool> ScrollAsync(ScrollViewer scroller, double target)
    {
        // One journey at a time per window: in the split layout the sides take turns leading, so a jump that starts on
        // one side must stop a jump still travelling on the other, or the two would pull the linked sides apart.
        Cancel(Journey(scroller));
        var from = scroller.Offset.Y;
        if (!Enabled(scroller) || Math.Abs(target - from) < 1)
        {
            scroller.Offset = scroller.Offset.WithY(target);
            return Task.FromResult(true);
        }
        var screens = Math.Abs(target - from) / Math.Max(scroller.Viewport.Height, 1);
        var duration = TimeSpan.FromMilliseconds(Math.Clamp(ShortestScroll.TotalMilliseconds + 80 * screens,
            ShortestScroll.TotalMilliseconds, LongestScroll.TotalMilliseconds));
        var running = RunAsync(Journey(scroller), duration, new CubicEaseOut(),
            value => scroller.Offset = scroller.Offset.WithY(from + (target - from) * value),
            () => scroller.Offset = scroller.Offset.WithY(target));
        Pending = running;
        return running;
    }

    /// <summary>Runs a highlight that starts fully visible and fades out; reports its strength from 1 to 0.</summary>
    internal static Task FlashAsync(object owner, Visual context, Action<double> strength)
    {
        Cancel(owner);
        if (!Enabled(context)) { strength(0); return Task.CompletedTask; }
        strength(1);
        var running = RunAsync(owner, FlashDuration, new QuadraticEaseIn(), value => strength(1 - value), () => strength(0));
        Pending = running;
        return running;
    }

    /// <summary>Stops any eased scroll of a viewer, for example when a person starts dragging.</summary>
    internal static void Stop(ScrollViewer scroller) => Cancel(Journey(scroller));

    /// <summary>What a scroll's journey belongs to: its window, or the viewer itself before it is shown.</summary>
    private static object Journey(ScrollViewer scroller) => (object?)TopLevel.GetTopLevel(scroller) ?? scroller;

    private static void Cancel(object owner)
    {
        if (!Running.TryGetValue(owner, out var running)) return;
        running.Cancel(); Running.Remove(owner);
    }

    private static async Task<bool> RunAsync(object owner, TimeSpan duration, Easing easing, Action<double> step, Action finish)
    {
        var cancellation = new CancellationTokenSource(); var token = cancellation.Token;
        Running.AddOrUpdate(owner, cancellation);
        var progress = new Progress();
        progress.PropertyChanged += (_, change) =>
        {
            // Only animated values count: when the animation ends Avalonia drops its value, and that reset must not move anything.
            if (change.Property == Progress.ValueProperty && change.Priority == Avalonia.Data.BindingPriority.Animation && !cancellation.IsCancellationRequested)
                step(progress.Value);
        };
        var start = new KeyFrame { Cue = new Cue(0) }; start.Setters.Add(new Setter(Progress.ValueProperty, 0d));
        var end = new KeyFrame { Cue = new Cue(1) }; end.Setters.Add(new Setter(Progress.ValueProperty, 1d));
        var animation = new Animation { Duration = duration, Easing = easing, Children = { start, end } };
        try { await animation.RunAsync(progress, token); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally
        {
            if (!cancellation.IsCancellationRequested)
            {
                finish();
                Running.Remove(owner);
            }
        }
        var landed = !cancellation.IsCancellationRequested;
        cancellation.Dispose();
        return landed;
    }

    /// <summary>An animatable value from 0 to 1 that drives the motion.</summary>
    private sealed class Progress : Animatable
    {
        public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<Progress, double>(nameof(Value));
        public double Value => GetValue(ValueProperty);
    }
}
