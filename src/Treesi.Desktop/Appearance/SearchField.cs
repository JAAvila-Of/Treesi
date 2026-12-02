using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Path = Avalonia.Controls.Shapes.Path;

namespace Treesi.Desktop.Appearance;

public sealed class SearchField : TextBox
{
    protected override Type StyleKeyOverride => typeof(TextBox);

    public SearchField()
    {
        Classes.Add("search-field");
        InnerLeftContent = new Path { Classes = { "review-glyph", "search-glyph" }, Data = ReviewGlyphs.Search, IsHitTestVisible = false };
        var clear = new Button
        {
            Classes = { "quiet", "search-clear" },
            Content = new Path { Classes = { "review-glyph" }, Data = ReviewGlyphs.Close },
            IsVisible = !string.IsNullOrEmpty(Text)
        };
        AutomationProperties.SetName(clear, "Clear search");
        ToolTip.SetTip(clear, "Clear search");
        clear.Click += (_, _) => { Focus(); SetCurrentValue(TextProperty, ""); };
        TextChanged += (_, _) => clear.IsVisible = !string.IsNullOrEmpty(Text);
        InnerRightContent = clear;
    }
}
