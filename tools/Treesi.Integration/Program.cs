using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;

namespace Treesi.Integration;

internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            if (args is ["path", ..]) return RunPath(args);
            if (!OperatingSystem.IsLinux()) throw new DesktopRegistrationException("unsupported_platform", "Desktop menu registration is available only on Linux.");
            return RunLinux(args);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or JsonException or InvalidOperationException or KeyNotFoundException or System.Security.SecurityException)
        {
            Write(new { schemaVersion = "1", ok = false, data = (object?)null, error = new { code = (error as DesktopRegistrationException)?.Code ?? "integration_error", message = error.Message } });
            return 1;
        }
    }

    [SupportedOSPlatform("linux")]
    private static int RunLinux(string[] args)
    {
        if (GetEffectiveUserId() == 0) throw new DesktopRegistrationException("elevated_user", "Run this helper as the desktop user without sudo.");
        var home = Environment.GetEnvironmentVariable("HOME") ?? "";
        var registration = new DesktopRegistration(DesktopRegistration.ResolveDataHome(home, Environment.GetEnvironmentVariable("XDG_DATA_HOME")), DesktopRegistration.ResolveCommandDirectory(home));
        DesktopRegistrationState state;
        switch (args)
        {
            case ["status"]: state = registration.Status(); break;
            case ["unregister"]: state = registration.Unregister(); break;
            case ["register"]:
                var (root, commit) = PackageIdentity();
                state = registration.Register(root, commit); break;
            default: throw new DesktopRegistrationException("usage", "Expected register, status or unregister.");
        }
        Write(new { schemaVersion = "1", ok = true, data = state, error = (object?)null });
        return 0;
    }

    private static int RunPath(string[] args)
    {
        if (!OperatingSystem.IsWindows()) { UserPathCommand.RequirePlatform(false); return 1; }
        if (args is not ["path", "add" or "remove" or "status"]) throw new DesktopRegistrationException("usage", "Expected path add, path remove or path status.");
        return RunWindowsPath(args[1]);
    }

    [SupportedOSPlatform("windows")]
    private static int RunWindowsPath(string verb)
    {
        var root = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var bin = Path.Combine(root, "bin");
        if (verb == "add") UserPathCommand.RequireCommand(root);
        var registration = new UserPathRegistration(new RegistryUserPathStore(), bin);
        var state = verb switch { "add" => registration.Add(), "remove" => registration.Remove(), _ => registration.Status() };
        Write(new { schemaVersion = "1", ok = true, data = state, error = (object?)null });
        return UserPathCommand.ExitCode(verb, state);
    }

    [SupportedOSPlatform("linux")]
    private static (string Root, string Commit) PackageIdentity()
    {
        var root = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        DesktopRegistration.RefuseLink(root, true);
        var manifest = Path.Combine(root, "package-manifest.json");
        var desktop = Path.Combine(root, "Treesi.Desktop");
        DesktopRegistration.RefuseLink(manifest, false); DesktopRegistration.RefuseLink(desktop, false);
        if ((File.GetUnixFileMode(desktop) & UnixFileMode.UserExecute) == 0) throw new InvalidDataException("The Desktop executable has no user execute permission.");
        if (new FileInfo(manifest).Length > 4 * 1024 * 1024) throw new InvalidDataException("Package inventory exceeds its limit.");
        using var document = JsonDocument.Parse(File.ReadAllText(manifest));
        var value = document.RootElement;
        var commit = value.GetProperty("sourceCommit").GetString()!;
        var version = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        if (value.GetProperty("schemaVersion").GetString() != "1" || value.GetProperty("runtimeIdentifier").GetString() != "linux-x64" || !version.EndsWith("+" + commit, StringComparison.Ordinal))
            throw new InvalidDataException("Package identity does not match this integration helper.");
        foreach (var name in new[] { "Treesi.Desktop", "treesi-icon.png" })
        {
            var path = Path.Combine(root, name);
            DesktopRegistration.RefuseLink(path, false);
            var member = value.GetProperty("files").EnumerateArray().Single(entry => entry.GetProperty("path").GetString() == name);
            using var stream = File.OpenRead(path);
            if (name == "treesi-icon.png" && stream.Length > 1024 * 1024) throw new InvalidDataException("The desktop icon exceeds its limit.");
            if (stream.Length != member.GetProperty("bytes").GetInt64() || Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant() != member.GetProperty("sha256").GetString())
                throw new InvalidDataException("A desktop entry asset differs from the package inventory.");
        }
        return (root, commit);
    }

    private static void Write(object value) => Console.WriteLine(JsonSerializer.Serialize(value, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    [DllImport("libc", EntryPoint = "geteuid")] private static extern uint GetEffectiveUserId();
}
