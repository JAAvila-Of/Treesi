using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace Treesi.Desktop.Launch;

/// <summary>
/// Names the single Treesi instance of one user, one desktop session and one installation,
/// and the private directory that holds its lock and, on Unix, its socket.
/// </summary>
internal sealed record InstanceIdentity(string Key, string RuntimeDirectory)
{
    /// <summary>The longest Unix socket path every supported platform accepts (macOS sun_path).</summary>
    public const int MaximumSocketPathBytes = 104;

    public string LockPath => Path.Combine(RuntimeDirectory, Key + ".lock");
    public string ChannelName => "Treesi-" + Key;
    public string SocketPath => Path.Combine(RuntimeDirectory, Key + ".sock");

    public static string ComputeKey(string user, int session, string installDirectory)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(installDirectory);
        var text = user + "\n" + session.ToString(CultureInfo.InvariantCulture) + "\n" + NormalizeInstallDirectory(installDirectory);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }

    public static InstanceIdentity Current()
    {
        if (OperatingSystem.IsWindows())
        {
            var user = Environment.UserDomainName + "\\" + Environment.UserName;
            var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
            if (!Path.IsPathFullyQualified(localData)) throw new IOException("The local application data folder is unavailable.");
            return new InstanceIdentity(ComputeKey(user, CurrentSessionId(), AppContext.BaseDirectory), Path.Combine(localData, "Treesi", "run"));
        }

        var uid = NativeMethods.geteuid().ToString(CultureInfo.InvariantCulture);
        var home = Environment.GetEnvironmentVariable("HOME");
        if (string.IsNullOrEmpty(home)) home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);
        var directory = UnixRuntimeDirectory(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"), home);
        var identity = new InstanceIdentity(ComputeKey(uid, 0, AppContext.BaseDirectory), directory);
        if (Encoding.UTF8.GetByteCount(identity.SocketPath) > MaximumSocketPathBytes)
            throw new IOException("The instance socket path is too long for this platform.");
        return identity;
    }

    // Process.SessionId takes about 10 ms because it reads every process on the machine; this lookup is a single call.
    [SupportedOSPlatform("windows")]
    private static int CurrentSessionId()
    {
        if (NativeMethods.ProcessIdToSessionId((uint)Environment.ProcessId, out var session)) return (int)session;
        using var process = Process.GetCurrentProcess();
        return process.SessionId;
    }

    /// <summary>
    /// The per-user runtime directory on Unix: <c>$XDG_RUNTIME_DIR/treesi</c> when that is absolute, otherwise
    /// <c>$HOME/.cache/treesi/run</c>. The shared temporary directory is never used, because another user could
    /// create a predictable name there first.
    /// </summary>
    /// <exception cref="IOException">Neither an absolute runtime directory nor an absolute home directory is known.</exception>
    public static string UnixRuntimeDirectory(string? xdgRuntimeDirectory, string? homeDirectory)
    {
        if (!string.IsNullOrEmpty(xdgRuntimeDirectory) && Path.IsPathFullyQualified(xdgRuntimeDirectory))
            return Path.Combine(xdgRuntimeDirectory, "treesi");
        if (string.IsNullOrEmpty(homeDirectory) || !Path.IsPathFullyQualified(homeDirectory))
            throw new IOException("No private runtime directory is available.");
        return Path.Combine(homeDirectory, ".cache", "treesi", "run");
    }

    private static string NormalizeInstallDirectory(string installDirectory)
    {
        if (!OperatingSystem.IsWindows()) return Path.TrimEndingDirectorySeparator(installDirectory);
        // Windows paths are case-insensitive and ignore trailing spaces, so equivalent spellings share one key.
        return Path.TrimEndingDirectorySeparator(installDirectory.Trim()).ToUpperInvariant();
    }
}
