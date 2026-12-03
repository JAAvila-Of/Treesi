using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Treesi.Domain;

namespace Treesi.Desktop.Merging;

/// <summary>
/// The marks inside a folded side's strip: one short red tick for each unresolved conflict, placed along the strip in
/// proportion to where the conflict sits in that side, so a folded side still shows where the work is.
/// </summary>
public sealed class MergeFoldMarks : Control
{
    private IReadOnlyList<double> _positions = [];

    public MergeFoldMarks()
    {
        IsHitTestVisible = false;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    /// <summary>The marked positions, from 0 at the top of the side to 1 at its end.</summary>
    internal IReadOnlyList<double> Positions => _positions;

    internal void Show(MergeSession? session, MergeLayout? layout, MergeSide side)
    {
        var positions = new List<double>();
        if (session is not null && layout is not null)
        {
            var rows = layout.Side(side);
            var total = rows.Count == 0 ? 0 : rows[^1].Start + rows[^1].Count - 1;
            for (var index = 0; index < session.Regions.Count; index++)
                if (session.Regions[index].Status == MergeRegionStatus.Pending)
                    positions.Add(total <= 1 ? 0 : Math.Clamp((rows[index].Start - 1d) / total, 0, 1));
        }
        _positions = positions;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (_positions.Count == 0 || this.FindResource(ActualThemeVariant, "Merge.ConflictMarker") is not IBrush brush) return;
        const double Tick = 3;
        var width = Math.Max(0, Bounds.Width - 8);
        foreach (var position in _positions)
            context.FillRectangle(brush, new Rect(4, Math.Round(position * Math.Max(0, Bounds.Height - Tick)), width, Tick), 1.5f);
    }
}
