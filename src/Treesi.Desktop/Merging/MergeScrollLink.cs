using AvaloniaEdit;
using Treesi.Domain;

namespace Treesi.Desktop.Merging;

/// <summary>
/// Keeps the merge editor's three panes at the matching place. The result is the hub: each side is linked to it through
/// that side's regions, mapped piecewise like the side-by-side diff (one to one between regions, interpolated inside a
/// region of different height), at the reading line and in pixels so wrapped rows still meet. A side that moves brings
/// the result along, and the result's move brings the other side, so any pane can lead.
/// </summary>
internal sealed class MergeScrollLink
{
    private readonly DiffScrollLink _current, _incoming;

    internal MergeScrollLink(TextEditor current, TextEditor result, TextEditor incoming, Func<MergeLayout?> layout,
        Func<bool> currentVisible, Func<bool> incomingVisible)
    {
        _current = new DiffScrollLink(current, result, () => layout()?.Blocks(MergeSide.Current), currentVisible);
        _incoming = new DiffScrollLink(incoming, result, () => layout()?.Blocks(MergeSide.Incoming), incomingVisible);
    }

    /// <summary>Brings a side level with the result, for a side shown again after the result scrolled without it.</summary>
    internal void Align(MergeSide side) => (side == MergeSide.Current ? _current : _incoming).Lead(fromBefore: false);

    /// <summary>Treats the panes' current offsets as matched, such as all three at the top after new text.</summary>
    internal void Hold(double current, double result, double incoming)
    {
        _current.Hold(current, result);
        _incoming.Hold(incoming, result);
    }
}
