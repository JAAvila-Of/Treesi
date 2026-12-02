using Avalonia;
using Avalonia.Input;

namespace Treesi.Desktop;

public sealed partial class RepositoryFilesView
{
    private double _preferredAttributionWidth = BlameMargin.DefaultWidth;

    private void InitializeBlameResize()
    {
        (double X, double Width)? start = null;
        UpdateBlameWidth();
        BlamePane.SizeChanged += (_, _) => UpdateBlameWidth();
        BlameAttributionGrip.PointerPressed += (_, args) =>
        {
            if (!args.GetCurrentPoint(BlameAttributionGrip).Properties.IsLeftButtonPressed) return;
            _blame.DismissTooltip();
            BlameAttributionGrip.Focus();
            if (args.ClickCount == 2) ResizeBlame(BlameMargin.DefaultWidth);
            else
            {
                start = (args.GetPosition(BlamePane).X, _blame.AttributionWidth);
                args.Pointer.Capture(BlameAttributionGrip);
            }
            args.Handled = true;
        };
        BlameAttributionGrip.PointerMoved += (_, args) =>
        {
            if (start is not { } drag || args.Pointer.Captured != BlameAttributionGrip) return;
            ResizeBlame(drag.Width + args.GetPosition(BlamePane).X - drag.X);
            args.Handled = true;
        };
        BlameAttributionGrip.PointerReleased += (_, args) =>
        {
            if (args.Pointer.Captured != BlameAttributionGrip) return;
            start = null;
            args.Pointer.Capture(null);
            args.Handled = true;
        };
        BlameAttributionGrip.PointerCaptureLost += (_, _) => start = null;
        BlameAttributionGrip.KeyDown += (_, args) =>
        {
            if (args.Key is not (Key.Left or Key.Right or Key.Home)) return;
            var step = args.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 24 : 8;
            ResizeBlame(args.Key == Key.Home ? BlameMargin.DefaultWidth
                : _blame.AttributionWidth + (args.Key == Key.Left ? -step : step));
            args.Handled = true;
        };
    }

    private double MaximumAttributionWidth => Math.Max(BlameMargin.MinimumWidth,
        Math.Min(560, BlamePane.Bounds.Width - BlameMargin.NumberWidth - 180));

    private void ResizeBlame(double width)
    {
        _preferredAttributionWidth = Math.Clamp(width, BlameMargin.MinimumWidth, MaximumAttributionWidth);
        UpdateBlameWidth();
    }

    private void UpdateBlameWidth()
    {
        var width = BlamePane.Bounds.Width > 0
            ? Math.Min(_preferredAttributionWidth, MaximumAttributionWidth) : _preferredAttributionWidth;
        _blame.SetAttributionWidth(width);
        BlameAttributionGrip.Margin = new Thickness(width - BlameAttributionGrip.Width / 2, 0, 0, 0);
    }
}
