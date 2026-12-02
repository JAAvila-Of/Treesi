namespace Treesi.Domain;

/// <summary>
/// Bounds for text shown in full. They are set well above ordinary source files, which are shown whole with full
/// context; only generated or data files this large are refused, to keep memory and loading time reasonable.
/// </summary>
public static class TextPreview
{
    /// <summary>Largest file, in bytes, read for a whole-file preview.</summary>
    public const int ByteLimit = 8 * 1024 * 1024;

    /// <summary>Largest patch, in characters, displayed or styled in the desktop.</summary>
    public const int CharacterLimit = 16_000_000;

    /// <summary>Human-readable form of <see cref="ByteLimit"/> for messages.</summary>
    public const string ByteLimitText = "8 MiB";
}
