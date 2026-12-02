using System.Text.Json;

namespace Treesi.Desktop.Appearance;

/// <summary>Reading preferences shared by every code viewer: for now, whether long lines wrap.</summary>
public interface IReadingPreferenceStore
{
    bool LoadWordWrap();
    bool SaveWordWrap(bool wrap);
}

public sealed class JsonReadingPreferenceStore(string? settingsPath = null) : IReadingPreferenceStore
{
    private readonly string _path = settingsPath ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Treesi", "reading.json");

    public bool LoadWordWrap()
    {
        try
        {
            using var stream = File.OpenRead(_path);
            return stream.Length <= 4096 && JsonSerializer.Deserialize<Preference>(stream)?.WordWrap == true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }

    public bool SaveWordWrap(bool wrap)
    {
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            File.WriteAllText(temporary, JsonSerializer.Serialize(new Preference(wrap)));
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

    private sealed record Preference(bool WordWrap);
}
