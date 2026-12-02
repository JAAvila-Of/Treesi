using System.Text.Json;

namespace Treesi.Desktop;

/// <summary>Remembers whether the global search shows its preview.</summary>
public interface ISearchPreferenceStore
{
    bool LoadPreviewVisible();
    bool SavePreviewVisible(bool visible);
}

public sealed class JsonSearchPreferenceStore(string? settingsPath = null) : ISearchPreferenceStore
{
    private readonly string _path = settingsPath ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Treesi", "search.json");

    public bool LoadPreviewVisible()
    {
        try
        {
            using var stream = File.OpenRead(_path);
            return stream.Length > 4096 || JsonSerializer.Deserialize<Preference>(stream)?.PreviewVisible != false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return true; }
    }

    public bool SavePreviewVisible(bool visible)
    {
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            File.WriteAllText(temporary, JsonSerializer.Serialize(new Preference(visible)));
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

    private sealed record Preference(bool PreviewVisible);
}
