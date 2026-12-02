using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Treesi.Desktop;

/// <summary>A text block that shows the letters a search matched in the accent colour and a heavier weight.</summary>
public sealed class HighlightedTextBlock : TextBlock
{
    public static readonly StyledProperty<IReadOnlyList<HighlightSegment>?> SegmentsProperty =
        AvaloniaProperty.Register<HighlightedTextBlock, IReadOnlyList<HighlightSegment>?>(nameof(Segments));

    protected override Type StyleKeyOverride => typeof(TextBlock);

    public IReadOnlyList<HighlightSegment>? Segments { get => GetValue(SegmentsProperty); set => SetValue(SegmentsProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SegmentsProperty) Rebuild();
    }

    private void Rebuild()
    {
        Inlines ??= [];
        Inlines.Clear();
        foreach (var segment in Segments ?? [])
        {
            var run = new Run(segment.Text);
            if (segment.IsMatch)
            {
                run.FontWeight = FontWeight.SemiBold;
                run.Bind(TextElement.ForegroundProperty, this.GetResourceObservable("Accent.Primary"));
            }
            Inlines.Add(run);
        }
    }
}
