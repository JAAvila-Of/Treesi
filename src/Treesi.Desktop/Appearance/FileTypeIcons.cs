using System.Text.Json;
using Avalonia.Media;
using Avalonia.Platform;

namespace Treesi.Desktop.Appearance;

internal static class FileTypeIcons
{
    public static FontFamily Font { get; } = new("avares://Treesi.Desktop/Assets/FileIcons#seti");
    private static readonly Lazy<Catalog> Icons = new(Load);

    public static string ForName(string name)
    {
        var catalog = Icons.Value;
        if (catalog.Names.TryGetValue(name, out var exact)) return exact;
        for (var dot = name.IndexOf('.'); dot >= 0; dot = name.IndexOf('.', dot + 1))
            if (catalog.Extensions.TryGetValue(name[(dot + 1)..], out var extension)) return extension;
        return catalog.Default;
    }

    private static Catalog Load()
    {
        using var stream = AssetLoader.Open(new Uri("avares://Treesi.Desktop/Assets/FileIcons/Seti.json"));
        using var json = JsonDocument.Parse(stream);
        Dictionary<string, string> Read(string key) => json.RootElement.GetProperty(key).EnumerateObject()
            .ToDictionary(property => property.Name, property => property.Value.GetString()!, StringComparer.OrdinalIgnoreCase);
        return new(Read("fileNames"), Read("fileExtensions"), json.RootElement.GetProperty("default").GetString()!);
    }

    private sealed record Catalog(Dictionary<string, string> Names, Dictionary<string, string> Extensions, string Default);
}
