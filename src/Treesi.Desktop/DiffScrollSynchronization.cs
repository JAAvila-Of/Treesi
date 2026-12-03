using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;

namespace Treesi.Desktop;

/// <summary>
/// Keeps the two sides of a split diff at the matching place. The sides are paired at the reading line, a third of the
/// way down, which is also where navigation places its destination, so a destination lines up on both sides even when
/// a block of different height sits above it. Without filler rows the sides differ in length, so the reading line's
/// position is mapped through the split's blocks rather than copied as an offset. The mapping works in pixels, so rows
/// wrapped to different heights on each side still meet at the reading line.
/// </summary>
internal sealed class DiffScrollLink
{
    /// <summary>Where the eye reads and where navigation lands, as a fraction of the editor's height.</summary>
    internal const double ReadingLine = 1 / 3d;
    private readonly TextEditor _before, _after;
    private readonly Func<IReadOnlyList<DiffBlock>?> _blocks;
    private readonly Func<bool> _visible;
    // The last vertical offset each side was seen at, or set to by this link. Only a change from it is a real move.
    private double _seenBefore = double.NaN, _seenAfter = double.NaN;
    private bool _following;
    // The side of the last real move, which later corrections map from and never move.
    private bool? _leader;
    // Corrections made since that move; wrapped rows measured late settle within a few layouts, so more would oscillate.
    private int _settles;
    private const int MaximumSettles = 3;

    internal DiffScrollLink(TextEditor before, TextEditor after, Func<SplitDiff?> split, Func<bool> visible)
        : this(before, after, () => split()?.Blocks, visible) { }

    /// <summary>Links two editors whose rows correspond outside <paramref name="blocks"/> and are interpolated inside them.</summary>
    internal DiffScrollLink(TextEditor before, TextEditor after, Func<IReadOnlyList<DiffBlock>?> blocks, Func<bool> visible)
    {
        _before = before; _after = after; _blocks = blocks; _visible = visible;
        before.AddHandler(ScrollViewer.ScrollChangedEvent, (_, change) => Scrolled(change, fromBefore: true));
        after.AddHandler(ScrollViewer.ScrollChangedEvent, (_, change) => Scrolled(change, fromBefore: false));
        before.TextArea.TextView.VisualLinesChanged += (_, _) => Settle();
        after.TextArea.TextView.VisualLinesChanged += (_, _) => Settle();
    }

    /// <summary>
    /// Treats offsets set together on both sides, such as a restored session, as already matched, so their scroll
    /// notifications do not move either side.
    /// </summary>
    internal void Hold(double before, double after) { _seenBefore = before; _seenAfter = after; _leader = null; _settles = 0; }

    /// <summary>
    /// Brings the other side level with one side now, as if that side had just moved: for a side that was hidden while
    /// its partner scrolled.
    /// </summary>
    internal void Lead(bool fromBefore)
    {
        if (fromBefore) _seenBefore = double.NaN; else _seenAfter = double.NaN;
        Follow(fromBefore);
    }

    /// <summary>
    /// The offset that puts a row at the reading line of an editor. With wrap on, a column past the first puts the
    /// visual row that holds it there instead of the line's first row.
    /// </summary>
    internal static double ReadingOffset(TextEditor editor, ScrollViewer scroller, int row, int column = 1)
    {
        var view = editor.TextArea.TextView;
        var top = column > 1 && editor.WordWrap
            ? view.GetVisualPosition(new TextViewPosition(row, column), VisualYPosition.LineTop).Y
            : view.GetVisualTopByDocumentLine(row);
        return Math.Clamp(top - scroller.Viewport.Height * ReadingLine, 0, Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height));
    }

    // The pending correction of each editor, replaced when a newer request arrives.
    private static readonly ConditionalWeakTable<TextView, EventHandler> Keeping = new();

    /// <summary>
    /// Scrolls a row, or the wrapped row of a column, to the reading line. Rows are measured only when they are shown, so
    /// heights near the destination can change once it is on screen: rows grow when wrap was just turned on, and keep their
    /// wrapped heights until laid out again when it was just turned off. The offset is therefore corrected after each of
    /// the next two layouts, unless the person has scrolled meanwhile; with stable heights the correction changes nothing.
    /// </summary>
    internal static void KeepReading(TextEditor editor, ScrollViewer scroller, int row, int column = 1)
    {
        var view = editor.TextArea.TextView;
        StopKeeping(editor);
        if (editor.Document is not { LineCount: > 0 } document) return;
        row = Math.Clamp(row, 1, document.LineCount);
        var set = Scroll(ReadingOffset(editor, scroller, row, column));
        var passes = 0;
        EventHandler? correct = null;
        correct = (_, _) =>
        {
            // Someone else moved the editor, usually the person scrolling: their offset wins.
            if (Math.Abs(scroller.Offset.Y - set) > .5 || row > (editor.Document?.LineCount ?? 0)) { Stop(); return; }
            if (++passes >= 2) Stop();
            var wanted = ReadingOffset(editor, scroller, row, column);
            if (Math.Abs(wanted - set) > .5) set = Scroll(wanted);
        };
        view.VisualLinesChanged += correct;
        Keeping.AddOrUpdate(view, correct);

        double Scroll(double offset)
        {
            scroller.Offset = scroller.Offset.WithY(offset);
            return scroller.Offset.Y;
        }
        void Stop()
        {
            view.VisualLinesChanged -= correct;
            if (Keeping.TryGetValue(view, out var current) && current == correct) Keeping.Remove(view);
        }
    }

    /// <summary>Drops an editor's pending reading-row correction, so a side that now follows its partner is not pulled back.</summary>
    internal static void StopKeeping(TextEditor editor)
    {
        var view = editor.TextArea.TextView;
        if (Keeping.TryGetValue(view, out var pending)) { view.VisualLinesChanged -= pending; Keeping.Remove(view); }
    }

    private void Scrolled(ScrollChangedEventArgs change, bool fromBefore)
    {
        Follow(fromBefore);
        // A resized side rewraps without any scrolling, so it earns a fresh set of corrections. This notification arrives
        // after the layout's own pass, so the correction runs here rather than waiting a frame. A changed extent alone does
        // not count: the follower measuring its own rows changes it, and resetting then would never stop correcting.
        if (change.ViewportDelta == default) return;
        _settles = 0;
        Settle();
    }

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
        _leader = fromBefore; _settles = 0;
        var wanted = _blocks() is { } blocks ? Map(source, origin, target, destination, blocks, fromBefore) : origin.Offset.Y;
        wanted = Math.Clamp(wanted, 0, Math.Max(0, destination.Extent.Height - destination.Viewport.Height));
        if (Math.Abs(wanted - destination.Offset.Y) < .1) return;
        MoveFollower(destination, wanted, fromBefore);
    }

    /// <summary>
    /// With wrap on, rows are measured only once they are shown, so after a move the rows near either reading line can
    /// change height and leave the sides apart. Each layout maps again from the side that last moved and corrects only
    /// the other side, at most <see cref="MaximumSettles"/> times per move, so the sides cannot pull each other back
    /// and forth. With wrap off heights never change and the pass does nothing.
    /// </summary>
    private void Settle()
    {
        if (_following || _leader is not { } fromBefore || !(_before.WordWrap || _after.WordWrap) || _settles >= MaximumSettles || !_visible()) return;
        var (source, target) = fromBefore ? (_before, _after) : (_after, _before);
        if (_blocks() is not { } blocks || source.FindDescendantOfType<ScrollViewer>() is not { } origin || target.FindDescendantOfType<ScrollViewer>() is not { } destination) return;
        // The follower moved without this link: the person scrolled it, and its scroll notification will make it lead.
        if (Math.Abs(destination.Offset.Y - (fromBefore ? _seenAfter : _seenBefore)) >= .5) return;
        var wanted = Math.Clamp(Map(source, origin, target, destination, blocks, fromBefore), 0, Math.Max(0, destination.Extent.Height - destination.Viewport.Height));
        if (Math.Abs(wanted - destination.Offset.Y) < .5) return;
        _settles++;
        MoveFollower(destination, wanted, fromBefore);
    }

    /// <summary>Moves the side that follows, recording the offset so its own scroll notification is not taken as a move.</summary>
    private void MoveFollower(ScrollViewer destination, double wanted, bool fromBefore)
    {
        _following = true;
        try
        {
            if (fromBefore) _seenAfter = wanted; else _seenBefore = wanted;
            destination.Offset = destination.Offset.WithY(wanted);
        }
        finally { _following = false; }
    }

    private static double Map(TextEditor source, ScrollViewer origin, TextEditor target, ScrollViewer destination, IReadOnlyList<DiffBlock> blocks, bool fromBefore)
    {
        var from = source.TextArea.TextView; var to = target.TextArea.TextView;
        if (source.Document is not { LineCount: > 0 } || target.Document is not { LineCount: > 0 } || from.DefaultLineHeight <= 0) return origin.Offset.Y;
        var reading = origin.Offset.Y + origin.Viewport.Height * ReadingLine;
        return SplitDiff.MapVisual(blocks, reading, fromBefore, VisualRows.Geometry(from), VisualRows.Geometry(to)) - destination.Viewport.Height * ReadingLine;
    }
}
