namespace Treesi.Desktop.Launch;

/// <summary>Shared acceptance rules for paths arriving from outside the process (drops and external launches).</summary>
internal static class LaunchPathRules
{
    private const int MaximumPathLength = 4096;

    public static bool IsAcceptable(string path)
    {
        if (path.Length == 0 || path.Length > MaximumPathLength) return false;
        foreach (var character in path)
            if (char.IsControl(character)) return false;
        if (!Path.IsPathFullyQualified(path)) return false;
        // Refuse UNC, extended-length and device paths on Windows, whichever separator kind starts them.
        return !(OperatingSystem.IsWindows() && path.Length >= 2 && IsSeparator(path[0]) && IsSeparator(path[1]));
    }

    private static bool IsSeparator(char character) => character is '\\' or '/';
}
