using Avalonia.Controls;
using Avalonia.VisualTree;
using AvaloniaEdit;

namespace Treesi.Desktop;

/// <summary>
/// Keeps editors shown side by side at the same horizontal offset, so a long line read across them stays at the same
/// column in each. Columns line up one to one, so the offset is copied rather than mapped. An editor whose lines are all
/// shorter stops at its own end, and that stop is not taken as a move: when the others come back, so does it.
/// </summary>
internal sealed class HorizontalScrollLink
{
    private readonly TextEditor[] _editors;
    private readonly Func<TextEditor, bool> _visible;
    // The offset each editor was last seen at, or asked to go to by this link. Only a change from it is a real move.
    private readonly double[] _seen;
    private readonly double[] _asked;
    private bool _following;

    internal HorizontalScrollLink(Func<TextEditor, bool> visible, params TextEditor[] editors)
    {
        _editors = editors; _visible = visible;
        _seen = new double[editors.Length];
        _asked = new double[editors.Length];
        for (var index = 0; index < editors.Length; index++)
        {
            var leader = index;
            editors[index].AddHandler(ScrollViewer.ScrollChangedEvent, (_, _) => Scrolled(leader));
        }
    }

    /// <summary>Treats every editor as at the left edge, such as after new text scrolled them all home.</summary>
    internal void Hold()
    {
        Array.Clear(_seen);
        Array.Clear(_asked);
    }

    /// <summary>Brings <paramref name="editor"/> to the others' offset, for an editor shown again after they scrolled without it.</summary>
    internal void Align(TextEditor editor, TextEditor from)
    {
        var target = Array.IndexOf(_editors, editor);
        if (target < 0 || Scroller(from) is not { } origin) return;
        Move(target, origin.Offset.X);
    }

    private void Scrolled(int leader)
    {
        if (_following || !_visible(_editors[leader]) || Scroller(_editors[leader]) is not { } origin) return;
        var offset = origin.Offset.X;
        if (Math.Abs(offset - _seen[leader]) < .5) return;
        _seen[leader] = offset;
        // An editor that could not go as far as it was asked, because its lines end sooner, has not moved by itself.
        if (offset < _asked[leader] - .5 && Math.Abs(offset - MaximumOffset(origin)) < .5) return;
        _asked[leader] = offset;
        for (var index = 0; index < _editors.Length; index++)
            if (index != leader) Move(index, offset);
    }

    private void Move(int index, double offset)
    {
        if (Scroller(_editors[index]) is not { } destination) return;
        _asked[index] = offset;
        _following = true;
        try { destination.Offset = destination.Offset.WithX(Math.Min(offset, MaximumOffset(destination))); }
        finally { _following = false; }
        _seen[index] = destination.Offset.X;
    }

    private static double MaximumOffset(ScrollViewer scroller) => Math.Max(0, scroller.Extent.Width - scroller.Viewport.Width);

    private static ScrollViewer? Scroller(TextEditor editor) => editor.FindDescendantOfType<ScrollViewer>();
}
