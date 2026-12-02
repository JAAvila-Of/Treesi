namespace Treesi.Desktop.Launch;

/// <summary>The exclusive per-identity file lock that decides which process owns the instance channel.</summary>
internal static class InstanceLock
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    /// <summary>Returns the held lock, or null when another process holds it.</summary>
    /// <exception cref="IOException">The runtime directory is unsafe or the lock file cannot be opened.</exception>
    public static IDisposable? TryAcquire(InstanceIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        EnsurePrivateDirectory(identity.RuntimeDirectory);
        try
        {
            // FileShare.None is a sharing lock on Windows and an exclusive flock on Unix.
            return new FileStream(identity.LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.None);
        }
        catch (IOException error) when (IsHeldElsewhere(error))
        {
            return null;
        }
    }

    private static void EnsurePrivateDirectory(string directory)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
        else Directory.CreateDirectory(directory, OwnerOnly);

        var info = new DirectoryInfo(directory);
        if (info.LinkTarget is not null || (info.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The instance runtime directory is a link.");
        if (!OperatingSystem.IsWindows() && File.GetUnixFileMode(directory) != OwnerOnly)
            throw new IOException("The instance runtime directory is not private to its owner.");
    }

    private static bool IsHeldElsewhere(IOException error)
    {
        if (error is FileNotFoundException or DirectoryNotFoundException or PathTooLongException) return false;
        // Windows reports ERROR_SHARING_VIOLATION or ERROR_LOCK_VIOLATION; Unix reports the raw EWOULDBLOCK
        // errno of flock, which is 11 on Linux and 35 on macOS and the BSDs.
        return OperatingSystem.IsWindows()
            ? (error.HResult & 0xFFFF) is 32 or 33
            : error.HResult is 11 or 35;
    }
}
