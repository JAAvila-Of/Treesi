using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Treesi.Desktop.Appearance;

public static class BrandImages
{
    private static readonly Lazy<Bitmap> Light = new(() => Load("light"));
    private static readonly Lazy<Bitmap> Dark = new(() => Load("dark"));
    public static Bitmap Small(ThemeDefinition theme) => theme == ThemeCatalog.Dark ? Light.Value : Dark.Value;
    private static Bitmap Load(string variant) => new(AssetLoader.Open(new Uri($"avares://Treesi.Desktop/Assets/treesi-symbol-{variant}.png")));
}
