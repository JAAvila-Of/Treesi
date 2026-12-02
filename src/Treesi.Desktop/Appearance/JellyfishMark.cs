using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using System.Diagnostics;

namespace Treesi.Desktop.Appearance;

/// <summary>An animated derivative of the Treesi mark, using local vector strokes only.</summary>
public sealed class JellyfishMark : Control
{
    public static readonly StyledProperty<bool> IsActiveProperty = AvaloniaProperty.Register<JellyfishMark, bool>(nameof(IsActive));
    public static readonly StyledProperty<double> PhaseProperty = AvaloniaProperty.Register<JellyfishMark, double>(nameof(Phase));
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(1000d / 30) };
    private long _lastFrame;
    private TopLevel? _owner;
    public bool IsActive { get => GetValue(IsActiveProperty); set => SetValue(IsActiveProperty, value); }
    public double Phase { get => GetValue(PhaseProperty); set => SetValue(PhaseProperty, value); }
    public bool IsSwimming => _timer.IsEnabled;

    // Colors are sampled from the original full-detail brand mark, not the monochrome app icon.
    private static readonly IBrush Bell = Gradient("#279DBB", "#44BFA4", "#49C387", true);
    private static readonly IBrush Left = Gradient("#49AC96", "#218BC6", "#4D5FAF");
    private static readonly IBrush Right = Gradient("#44BFA4", "#629598", "#B61E9D");
    private static readonly IBrush Center = Gradient("#44BFA4", "#2D79C1", "#865EA4");
    private static readonly Pen BellPen = new(Bell, 7.2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
    private static readonly Pen[] Pens = [new(Left, 7.2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), new(Center, 7.2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), new(Right, 7.2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round)];
    private static readonly Geometry BellGeometry = Geometry.Parse("M73,113 C52,110 40,104 42,88 C44,43 84,12 126,12 C171,12 207,42 214,88 C218,104 206,110 184,113 M66,102 Q128,82 190,102 M128,27 C153,28 175,39 187,55 M195,70 L199,80");

    static JellyfishMark() => AffectsRender<JellyfishMark>(PhaseProperty);
    public JellyfishMark()
    {
        IsHitTestVisible = false;
        _timer.Tick += (_, _) =>
        {
            if (!IsActive || !IsEffectivelyVisible) { _timer.Stop(); return; }
            var now = Stopwatch.GetTimestamp();
            Phase = (Phase + Stopwatch.GetElapsedTime(_lastFrame, now).TotalSeconds * 2.4) % (Math.PI * 2);
            _lastFrame = now;
        };
        AttachedToVisualTree += (_, _) => { _owner = TopLevel.GetTopLevel(this); if (_owner is not null) _owner.PropertyChanged += OwnerChanged; UpdateTimer(); };
        DetachedFromVisualTree += (_, _) => { _timer.Stop(); if (_owner is not null) _owner.PropertyChanged -= OwnerChanged; _owner = null; };
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsActiveProperty || change.Property == IsVisibleProperty) UpdateTimer();
    }

    private void UpdateTimer()
    {
        if (IsActive && IsEffectivelyVisible && _owner is { IsVisible: true } && _owner is not Window { WindowState: WindowState.Minimized })
        { if (!_timer.IsEnabled) { _lastFrame = Stopwatch.GetTimestamp(); _timer.Start(); } }
        else _timer.Stop();
    }

    private void OwnerChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property == IsVisibleProperty || args.Property == Window.WindowStateProperty) UpdateTimer();
    }

    private static IBrush Gradient(string first, string middle, string last, bool horizontal = false) => new LinearGradientBrush
    {
        StartPoint = new RelativePoint(horizontal ? 40 : 0, horizontal ? 0 : 108, RelativeUnit.Absolute),
        EndPoint = new RelativePoint(horizontal ? 214 : 0, horizontal ? 0 : 285, RelativeUnit.Absolute),
        GradientStops = [new(Color.Parse(first), 0), new(Color.Parse(middle), .55), new(Color.Parse(last), 1)]
    };

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var scale = Math.Min(Bounds.Width / 256, Bounds.Height / 296) * .94;
        if (scale <= 0 || !double.IsFinite(scale)) return;
        var phase = double.IsFinite(Phase) ? Phase : 0;
        using var placement = context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation((Bounds.Width - 256 * scale) / 2, (Bounds.Height - 296 * scale) / 2));
        using var bob = context.PushTransform(Matrix.CreateTranslation(0, -3 * Math.Sin(phase)));

        Point Wave(double x, double y, int lane)
        {
            var depth = Math.Clamp((y - 110) / 170, 0, 1);
            return new(x + depth * depth * 10 * Math.Sin(phase - depth * 2.6 + lane * .7), y + depth * 3 * Math.Sin(phase + lane * .55));
        }
        void Stroke(int lane, int color, Point start, params Point[] curves)
        {
            var geometry = new StreamGeometry();
            using (var path = geometry.Open())
            {
                path.BeginFigure(Wave(start.X, start.Y, lane), false);
                for (var i = 0; i < curves.Length; i += 3)
                    path.CubicBezierTo(Wave(curves[i].X, curves[i].Y, lane), Wave(curves[i + 1].X, curves[i + 1].Y, lane), Wave(curves[i + 2].X, curves[i + 2].Y, lane));
                path.EndFigure(false);
            }
            context.DrawGeometry(null, Pens[color], geometry);
        }
        void Node(double x, double y, int lane, int color) => context.DrawEllipse(null, Pens[color], Wave(x, y, lane), 7.6, 7.6);

        Stroke(0, 0, new(73, 112), new(73, 125), new(75, 145), new(69, 154), new(60, 169), new(39, 169), new(28, 156)); Node(21, 151, 0, 0);
        Stroke(6, 2, new(184, 112), new(182, 130), new(181, 147), new(188, 157), new(199, 170), new(220, 167), new(230, 156)); Node(237, 151, 6, 2);
        Stroke(1, 0, new(92, 110), new(92, 142), new(94, 164), new(77, 176), new(58, 191), new(36, 177), new(26, 185), new(18, 191), new(18, 202), new(18, 205)); Node(18, 213, 1, 0);
        Stroke(1, 0, new(71, 180), new(71, 190), new(67, 203), new(81, 202), new(85, 202), new(88, 202), new(92, 202));
        Stroke(2, 0, new(110, 108), new(109, 125), new(110, 141), new(110, 155));
        Stroke(2, 1, new(128, 108), new(128, 143), new(130, 156), new(115, 171), new(97, 187), new(91, 190), new(91, 215), new(91, 240), new(96, 256), new(78, 258)); Node(70, 258, 2, 1);
        Stroke(2, 1, new(91, 225), new(84, 225), new(75, 225), new(65, 225)); Node(57, 225, 2, 1);
        Stroke(3, 1, new(128, 141), new(130, 161), new(149, 174), new(136, 191), new(123, 211), new(101, 215), new(108, 239), new(113, 253), new(129, 257), new(128, 272)); Node(128, 280, 3, 1);
        Stroke(4, 2, new(146, 109), new(146, 145), new(145, 161), new(158, 177), new(175, 190), new(165, 202), new(168, 214), new(171, 225), new(182, 226), new(193, 226)); Node(201, 226, 4, 2);
        Stroke(4, 2, new(137, 200), new(158, 215), new(143, 237), new(164, 251), new(172, 257), new(177, 258), new(182, 258)); Node(190, 258, 4, 2);
        Stroke(5, 2, new(165, 111), new(165, 147), new(165, 165), new(181, 176), new(199, 190), new(220, 178), new(230, 185), new(238, 190), new(240, 201), new(240, 205)); Node(240, 213, 5, 2);
        Stroke(5, 2, new(169, 197), new(180, 197), new(188, 199), new(188, 182));

        var pulse = 1 + .018 * Math.Sin(phase);
        using var bellPulse = context.PushTransform(Matrix.CreateTranslation(-128, -108) * Matrix.CreateScale(pulse, 1 / pulse) * Matrix.CreateTranslation(128, 108));
        context.DrawGeometry(null, BellPen, BellGeometry);
    }
}
