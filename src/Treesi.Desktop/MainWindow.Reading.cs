using Avalonia.Controls.Primitives;
using Treesi.Desktop.Appearance;

namespace Treesi.Desktop;

public sealed partial class MainWindow
{
    internal const string WrapNotSaved = "Wrap preference changed for this session; it could not be saved.";
    private ReadingPreferences _reading = null!;

    /// <summary>
    /// Applies the wrap preference to the comparison, merge editor and search preview viewers and keeps the toolbar toggle
    /// in step with it, whichever toggle changed it. Of the split sides only the focused one keeps its reading row; the
    /// other follows, and the merge editor's sides follow its result.
    /// </summary>
    private void InitializeReading(IReadingPreferenceStore? store)
    {
        _reading = new ReadingPreferences(store);
        _reading.Attach(Required<ReadOnlyDiffEditor>("DiffEditor"));
        _reading.Attach(Required<ReadOnlyDiffEditor>("BeforeEditor"), () => ActiveEditor == _before);
        _reading.Attach(Required<ReadOnlyDiffEditor>("AfterEditor"), () => ActiveEditor == _after);
        _reading.Attach(Required<ReadOnlyDiffEditor>("SearchPreviewCode"));
        _reading.Attach(Required<ReadOnlyDiffEditor>("SearchPreviewDiff"));
        _mergeEditor.Attach(_reading);
        var toggle = Required<ToggleButton>("WrapLinesToggle");
        toggle.IsChecked = _reading.WordWrap;
        toggle.IsCheckedChanged += (_, _) =>
        {
            if (!_reading.SetWordWrap(toggle.IsChecked == true)) _status.Text = WrapNotSaved;
        };
        _reading.Changed += () => toggle.IsChecked = _reading.WordWrap;
    }
}
