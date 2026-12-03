namespace Treesi.Desktop.Appearance;

/// <summary>
/// The window's reading choices applied to every code viewer: one wrap setting for all of them, and the merge editor's
/// layout, kept in the store when they can be saved and for the session otherwise.
/// </summary>
internal sealed class ReadingPreferences(IReadingPreferenceStore? store)
{
    private readonly List<(CodeEditor Editor, Func<bool>? Leads)> _editors = [];

    public bool WordWrap { get; private set; } = store?.LoadWordWrap() ?? false;

    /// <summary>The merge editor's side width and folded sides, as last chosen.</summary>
    public MergeLayoutPreference MergeLayout { get; private set; } = Normalize(store?.LoadMergeLayout());

    /// <summary>Raised after the wrap setting changes, so every toggle can show it.</summary>
    public event Action? Changed;

    /// <summary>
    /// Applies the current setting to an editor and keeps it in step from now on. <paramref name="leads"/> tells whether
    /// the editor decides where it scrolls when wrap changes; a passive split side answers false and follows its partner.
    /// </summary>
    public void Attach(CodeEditor editor, Func<bool>? leads = null)
    {
        _editors.Add((editor, leads));
        editor.ApplyWordWrap(WordWrap, keepReadingRow: false);
    }

    /// <summary>Changes the setting for every attached editor; false when it applies only for this session.</summary>
    public bool SetWordWrap(bool wrap)
    {
        if (wrap == WordWrap) return true;
        WordWrap = wrap;
        foreach (var (editor, leads) in _editors) editor.ApplyWordWrap(wrap, keepReadingRow: leads?.Invoke() ?? true);
        Changed?.Invoke();
        return store?.SaveWordWrap(wrap) ?? true;
    }

    /// <summary>Remembers the merge editor's layout; false when it applies only for this session.</summary>
    public bool SetMergeLayout(MergeLayoutPreference layout)
    {
        layout = Normalize(layout);
        if (layout == MergeLayout) return true;
        MergeLayout = layout;
        return store?.SaveMergeLayout(layout) ?? true;
    }

    private static MergeLayoutPreference Normalize(MergeLayoutPreference? layout) => layout is null ? MergeLayoutPreference.Default
        : layout with { MergeSideWidth = MergeLayoutPreference.SideWidthOrDefault(layout.MergeSideWidth) };
}
