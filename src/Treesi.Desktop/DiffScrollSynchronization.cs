using Avalonia.Controls;
using Avalonia.VisualTree;
using AvaloniaEdit;

namespace Treesi.Desktop;

/// <summary>
/// Keeps the two sides of a split diff at the matching place. The sides are paired at the reading line, a third of the
/// way down, which is also where navigation places its destination, so a destination lines up on both sides even when
/// a block of different height sits above it. Without filler rows the sides differ in length, so the reading line's row
/// is mapped through the split's blocks rather than copied as a pixel offset.
/// </summary>
internal sealed class DiffScrollLink
{
    /// <summary>Where the eye reads and where navigation lands, as a fraction of the editor's height.</summary>
    internal const double ReadingLine = 1 / 3d;
    private readonly TextEditor _before, _after;
    private readonly Func<SplitDiff?> _split;
    private readonly Func<bool> _visible;
    // The last vertical offset each side was seen at, or set to by this link. Only a change from it is a real move.
    private double _seenBefore = double.NaN, _seenAfter = double.NaN;
    private bool _following;

    internal DiffScrollLink(TextEditor before, TextEditor after, Func<SplitDiff?> split, Func<bool> visible)
    {
        _before = before; _after = after; _split = split; _visible = visible;
        before.AddHandler(ScrollViewer.ScrollChangedEvent, (_, _) => Follow(fromBefore: true));
        after.AddHandler(ScrollViewer.ScrollChangedEvent, (_, _) => Follow(fromBefore: false));
    }

    /// <summary>
    /// Treats offsets set together on both sides, such as a restored session, as already matched, so their scroll
    /// notifications do not move either side.
    /// </summary>
    internal void Hold(double before, double after) { _seenBefore = before; _seenAfter = after; }

    /// <summary>The offset that puts a row at the reading line of an editor.</summary>
    internal static double ReadingOffset(TextEditor editor, ScrollViewer scroller, int row) =>
        Math.Clamp(editor.TextArea.TextView.GetVisualTopByDocumentLine(row) - scroller.Viewport.Height * ReadingLine,
            0, Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height));

    private void Follow(bool fromBefore)
    {
        if (_following || !_visible()) return;
        var (source, target) = fromBefore ? (_before, _after) : (_after, _before);
        if (source.FindDescendantOfType<ScrollViewer>() is not { } origin || target.FindDescendantOfType<ScrollViewer>() is not { } destination) return;
        // Only a real vertical move leads. Horizontal scrolling, a size change, or the notification for an offset this
        // link set itself must not move the other side: mapping through a block that one side lacks is not reversible,
        // so answering those would pull the leading side away from where it is.
        var seen = fromBefore ? _seenBefore : _seenAfter;
        if (Math.Abs(origin.Offset.Y - seen) < .5) return;
        if (fromBefore) _seenBefore = origin.Offset.Y; else _seenAfter = origin.Offset.Y;
        var wanted = _split() is { } split ? Map(source, origin, target, destination, split, fromBefore) : origin.Offset.Y;
        wanted = Math.Clamp(wanted, 0, Math.Max(0, destination.Extent.Height - destination.Viewport.Height));
        if (Math.Abs(wanted - destination.Offset.Y) < .1) return;
        _following = true;
        try
        {
            if (fromBefore) _seenAfter = wanted; else _seenBefore = wanted;
            destination.Offset = destination.Offset.WithY(wanted);
        }
        finally { _following = false; }
    }

    private static double Map(TextEditor source, ScrollViewer origin, TextEditor target, ScrollViewer destination, SplitDiff split, bool fromBefore)
    {
        var from = source.TextArea.TextView; var to = target.TextArea.TextView;
        if (source.Document is not { LineCount: > 0 } || target.Document is not { LineCount: > 0 } document || from.DefaultLineHeight <= 0) return origin.Offset.Y;
        var reading = origin.Offset.Y + origin.Viewport.Height * ReadingLine;
        var line = from.GetDocumentLineByVisualTop(Math.Max(0, reading))?.LineNumber ?? 1;
        var row = line + (reading - from.GetVisualTopByDocumentLine(line)) / from.DefaultLineHeight;
        var mapped = split.MapRow(row, fromBefore);
        var whole = Math.Clamp((int)Math.Floor(mapped), 1, document.LineCount);
        var y = to.GetVisualTopByDocumentLine(whole) + (mapped - whole) * to.DefaultLineHeight;
        return y - destination.Viewport.Height * ReadingLine;
    }
}
