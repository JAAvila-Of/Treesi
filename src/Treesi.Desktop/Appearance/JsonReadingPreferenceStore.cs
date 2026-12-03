using System.Text.Json;

namespace Treesi.Desktop.Appearance;

/// <summary>
/// How the merge editor lays out its sides: the fraction of the three panes' width each side takes, and which sides are
/// folded to a strip.
/// </summary>
public sealed record MergeLayoutPreference(double MergeSideWidth, bool MergeCurrentFolded, bool MergeIncomingFolded)
{
    /// <summary>
    /// The narrowest side, and the widest: a third of the shared width, so the result is never narrower than a side
    /// whichever sides are folded.
    /// </summary>
    public const double MinimumSideWidth = 0.1, MaximumSideWidth = 1d / 3;

    /// <summary>Each side a quarter, the result half, nothing folded.</summary>
    public static MergeLayoutPreference Default { get; } = new(0.25, false, false);

    /// <summary>
    /// A usable side width: a fraction outside the allowed range is brought inside it, and anything that is not a
    /// fraction of the width falls back to the default.
    /// </summary>
    public static double SideWidthOf(double? width) =>
        width is { } value && double.IsFinite(value) && value is > 0 and < 1 ? Math.Clamp(value, MinimumSideWidth, MaximumSideWidth) : Default.MergeSideWidth;
}

/// <summary>Reading preferences shared by every code viewer: whether long lines wrap, and the merge editor's layout.</summary>
public interface IReadingPreferenceStore
{
    bool LoadWordWrap();
    bool SaveWordWrap(bool wrap);
    MergeLayoutPreference LoadMergeLayout() => MergeLayoutPreference.Default;
    bool SaveMergeLayout(MergeLayoutPreference layout) => true;
}

public sealed class JsonReadingPreferenceStore(string? settingsPath = null) : IReadingPreferenceStore
{
    private readonly string _path = settingsPath ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Treesi", "reading.json");

    public bool LoadWordWrap() => Read()?.WordWrap == true;

    public bool SaveWordWrap(bool wrap) => Write((Read() ?? new Preference(false, null, false, false)) with { WordWrap = wrap });

    public MergeLayoutPreference LoadMergeLayout() => Read() is { } saved
        ? new(MergeLayoutPreference.SideWidthOf(saved.MergeSideWidth), saved.MergeCurrentFolded, saved.MergeIncomingFolded)
        : MergeLayoutPreference.Default;

    public bool SaveMergeLayout(MergeLayoutPreference layout) =>
        Write((Read() ?? new Preference(false, null, false, false)) with
        {
            MergeSideWidth = MergeLayoutPreference.SideWidthOf(layout.MergeSideWidth),
            MergeCurrentFolded = layout.MergeCurrentFolded,
            MergeIncomingFolded = layout.MergeIncomingFolded
        });

    // Keys written by older versions are kept and missing ones read as their defaults, so every version shares the file.
    private Preference? Read()
    {
        try
        {
            using var stream = File.OpenRead(_path);
            return stream.Length <= 4096 ? JsonSerializer.Deserialize<Preference>(stream) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private bool Write(Preference preference)
    {
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            File.WriteAllText(temporary, JsonSerializer.Serialize(preference));
            File.Move(temporary, _path, overwrite: true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private sealed record Preference(bool WordWrap, double? MergeSideWidth, bool MergeCurrentFolded, bool MergeIncomingFolded);
}
