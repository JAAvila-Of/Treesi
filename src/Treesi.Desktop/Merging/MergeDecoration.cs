using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using Treesi.Domain;

namespace Treesi.Desktop.Merging;

/// <summary>One of the merge editor's three panes.</summary>
public enum MergePane { Current, Result, Incoming }

/// <summary>The theme resources a region is painted with: its rows' background and the accent at their left edge.</summary>
internal readonly record struct MergeTone(string Background, string Marker);

/// <summary>
/// Chooses each region's colour in each pane. Red is an unresolved conflict in all three panes. A side's own change
/// without conflict is purple, or green when it only adds lines. A conflict side taken is purple and one discarded is
/// grey; the result stays red until both sides are decided. In the result, whatever is applied keeps the purple
/// family, fainter. Blue stays reserved for interaction.
/// </summary>
internal static class MergeTones
{
    public static readonly MergeTone Conflict = new("Merge.ConflictBackground", "Merge.ConflictMarker");
    public static readonly MergeTone Change = new("Merge.ChangeBackground", "Merge.ChangeMarker");
    public static readonly MergeTone Added = new("Diff.AddBackground", "Diff.AddMarker");
    public static readonly MergeTone Applied = new("Merge.ChangeAppliedBackground", "Merge.ChangeMarker");
    /// <summary>A conflict side the person discarded: grey, so it reads as set aside.</summary>
    public static readonly MergeTone Discarded = new("Diff.DeletedBackground", "Diff.DeletedMarker");

    /// <summary>The rule drawn where a region has no rows in a pane: red for a conflict, grey where lines were removed.</summary>
    public const string DeletionRule = "Merge.DeletionRule";

    /// <summary>The tone of a region in a pane, or null when the pane shows it without colour.</summary>
    public static MergeTone? For(MergePane pane, MergeRegionState state)
    {
        var region = state.Region;
        if (region.Kind == MergeRegionKind.Unchanged) return null;
        if (pane == MergePane.Result)
            return state.Status switch
            {
                MergeRegionStatus.Pending => Conflict,
                MergeRegionStatus.Reverted or MergeRegionStatus.Unchanged => null,
                _ => Applied
            };
        var side = pane == MergePane.Current ? MergeSide.Current : MergeSide.Incoming;
        // A conflict side shows the decision on it: grey once discarded, purple once taken, red while undecided.
        if (region.Kind == MergeRegionKind.Conflict)
            return state.Discarded.Contains(side) ? Discarded
                : state.Taken.Contains(side) ? Applied
                : state.Status == MergeRegionStatus.Pending ? Conflict : null;
        var changed = region.Kind == MergeRegionKind.Both || region.Kind == (side == MergeSide.Current ? MergeRegionKind.Current : MergeRegionKind.Incoming);
        if (!changed) return null;
        return region.Base.Length == 0 ? Added : Change;
    }

    /// <summary>The rule for a region without rows in a pane.</summary>
    public static string Rule(MergeTone tone) => tone == Conflict ? Conflict.Marker : DeletionRule;
}

/// <summary>
/// Paints one pane of the merge editor: each region's rows in its tone with an accent at the left edge, and a rule where
/// the region has no rows in this pane. The target region, the one navigation landed on and Alt+Left/Right act on, is
/// framed in the interaction colour in every pane, coloured or not, so the eye finds it on each side. Brushes are resolved
/// on every draw, so a theme change only needs a redraw.
/// </summary>
internal sealed class MergeDecoration : IBackgroundRenderer
{
    private readonly TextEditor _editor;
    private readonly MergePane _pane;
    private Dictionary<int, MergeTone> _rows = [];
    private List<(int Row, string Key)> _rules = [];
    private IReadOnlyList<MergeRows> _runs = [];
    private int? _target;
    private IReadOnlySet<int> _warned = new HashSet<int>();

    /// <summary>The regions with a possible problem, marked with an amber bar at the pane's right edge.</summary>
    internal IReadOnlySet<int> Warned
    {
        get => _warned;
        set { _warned = value; Refresh(); }
    }

    public MergeDecoration(TextEditor editor, MergePane pane)
    {
        _editor = editor; _pane = pane;
        editor.TextArea.TextView.BackgroundRenderers.Add(this);
        editor.ActualThemeVariantChanged += (_, _) => Refresh();
    }

    public KnownLayer Layer => KnownLayer.Background;

    public void Show(MergeSession session, MergeLayout layout)
    {
        var rows = new Dictionary<int, MergeTone>();
        var rules = new List<(int, string)>();
        var runs = _pane switch { MergePane.Current => layout.Current, MergePane.Incoming => layout.Incoming, _ => layout.Result };
        for (var index = 0; index < session.Regions.Count; index++)
        {
            if (MergeTones.For(_pane, session.Regions[index]) is not { } tone) continue;
            var run = runs[index];
            if (run.Count == 0) rules.Add((run.Start, MergeTones.Rule(tone)));
            for (var row = run.Start; row < run.Start + run.Count; row++) rows[row] = tone;
        }
        _rows = rows; _rules = rules; _runs = runs;
        Refresh();
    }

    public void Clear() { _rows = []; _rules = []; _runs = []; _target = null; _warned = new HashSet<int>(); Refresh(); }

    /// <summary>The region framed as the target, or null when there is none.</summary>
    internal int? Target
    {
        get => _target;
        set { if (_target == value) return; _target = value; Refresh(); }
    }

    /// <summary>The rows the target frame spans: its first row and count, a count of 0 being an insertion point.</summary>
    internal MergeRows? TargetRows => _target is { } target && target < _runs.Count ? _runs[target] : null;

    /// <summary>The background resource of a row, or null when the row is not coloured.</summary>
    internal string? BackgroundKey(int row) => _rows.TryGetValue(row, out var tone) ? tone.Background : null;

    private void Refresh() => _editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (!textView.VisualLinesValid) return;
        var width = textView.Bounds.Width;
        foreach (var visual in textView.VisualLines)
        {
            if (!_rows.TryGetValue(visual.FirstDocumentLine.LineNumber, out var tone)) continue;
            var top = visual.VisualTop - textView.VerticalOffset;
            drawingContext.FillRectangle(Brush(tone.Background), new Rect(0, top, width, visual.Height));
            drawingContext.FillRectangle(Brush(tone.Marker), new Rect(0, top, 2, visual.Height));
        }
        var lineCount = textView.Document?.LineCount ?? 0;
        if (lineCount == 0) return;
        foreach (var (row, key) in _rules)
        {
            var top = VisualRows.Top(textView, Math.Min(row, lineCount + 1));
            // Whole pixels keep the rule crisp instead of a blurred hairline.
            drawingContext.FillRectangle(Brush(key), new Rect(0, Math.Round(top - textView.VerticalOffset) - 1, width, 2));
        }
        DrawWarned(textView, drawingContext, lineCount, width);
        if (TargetRows is { } run) DrawTarget(textView, drawingContext, run, lineCount, width);
    }

    // A frame around the target's rows with a wider bar at the left edge; an insertion point gets a thicker rule with a
    // short bar, so a region without rows on this side still shows where it lands.
    private void DrawTarget(TextView textView, DrawingContext drawingContext, MergeRows run, int lineCount, double width)
    {
        var accent = Brush(TargetBrush);
        var top = Math.Round(VisualRows.Top(textView, Math.Min(run.Start, lineCount + 1)) - textView.VerticalOffset);
        if (run.Count == 0)
        {
            drawingContext.FillRectangle(accent, new Rect(0, top - 1, width, 2));
            drawingContext.FillRectangle(accent, new Rect(0, top - 5, 4, 10));
            return;
        }
        var bottom = Math.Round(VisualRows.Top(textView, Math.Min(run.Start + run.Count, lineCount + 1)) - textView.VerticalOffset);
        if (bottom < 0 || top > textView.Bounds.Height) return;
        drawingContext.FillRectangle(accent, new Rect(0, top, width, 1));
        drawingContext.FillRectangle(accent, new Rect(0, bottom - 1, width, 1));
        drawingContext.FillRectangle(accent, new Rect(width - 1, top, 1, bottom - top));
        drawingContext.FillRectangle(accent, new Rect(0, top, 4, bottom - top));
    }

    // An amber bar along the right edge of each region with a possible problem; a region without rows gets a short one at its insertion point.
    private void DrawWarned(TextView textView, DrawingContext drawingContext, int lineCount, double width)
    {
        if (_warned.Count == 0) return;
        var amber = Brush(WarningBrush);
        foreach (var region in _warned)
        {
            if (region >= _runs.Count) continue;
            var run = _runs[region];
            var top = Math.Round(VisualRows.Top(textView, Math.Min(run.Start, lineCount + 1)) - textView.VerticalOffset);
            var bottom = run.Count == 0 ? top + 6
                : Math.Round(VisualRows.Top(textView, Math.Min(run.Start + run.Count, lineCount + 1)) - textView.VerticalOffset);
            if (bottom < 0 || top > textView.Bounds.Height) continue;
            drawingContext.FillRectangle(amber, new Rect(width - 4, run.Count == 0 ? top - 3 : top, 4, Math.Max(bottom - top, 1)));
        }
    }

    /// <summary>The theme resource a possible problem is marked with: amber, apart from every change colour and from interaction blue.</summary>
    internal const string WarningBrush = "Status.Warning";

    /// <summary>The theme resource the target is framed with: the interaction colour.</summary>
    internal const string TargetBrush = "Accent.Primary";

    private IBrush Brush(string name) => _editor.FindResource(_editor.ActualThemeVariant, name) as IBrush ?? Brushes.Transparent;
}
