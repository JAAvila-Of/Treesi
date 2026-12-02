using System.Text.RegularExpressions;

namespace Treesi.Integration;

public enum PathValueKind { String, ExpandString }

public sealed record PathValue(string Text, PathValueKind Kind);

/// <summary>Port over the per-user PATH value. Values are always raw and never expanded.</summary>
public interface IUserPathStore
{
    PathValue? Read();
    void Write(PathValue value);
    void Delete();
    void NotifyChanged();
}

public sealed record UserPathState(string Status, string Entry);

public sealed partial class UserPathRegistration
{
    private readonly IUserPathStore store;
    private readonly string entry;
    private readonly string normalizedEntry;
    private readonly string literalEntry;

    public UserPathRegistration(IUserPathStore store, string entry)
    {
        if (!QualifiedWindowsPath().IsMatch(entry) || entry.Any(character => character is ';' or '"' || char.IsControl(character)))
            throw new ArgumentException("The PATH entry must be a fully qualified Windows path without ';', '\"' or control characters.", nameof(entry));
        this.store = store;
        this.entry = entry;
        normalizedEntry = Normalize(entry);
        literalEntry = LiteralKey(entry);
    }

    public UserPathState Status() => new(store.Read() is { } value && Segments(value.Text).Any(Matches) ? "present" : "absent", entry);

    public UserPathState Add()
    {
        var current = store.Read();
        if (current is not null && Segments(current.Text).Any(Matches)) return new("present", entry);
        store.Write(current switch
        {
            null => new PathValue(entry, PathValueKind.ExpandString),
            { Text.Length: 0 } => current with { Text = entry },
            _ => current with { Text = current.Text + ";" + entry }
        });
        store.NotifyChanged();
        return new("added", entry);
    }

    public UserPathState Remove()
    {
        var current = store.Read();
        if (current is null) return new("absent", entry);
        var text = current.Text;
        var changed = false;
        while (true)
        {
            var segments = text.Split(';');
            var index = Array.FindIndex(segments, segment => LiteralKey(segment).Equals(literalEntry, StringComparison.OrdinalIgnoreCase));
            if (index < 0) break;
            changed = true;
            text = segments.Length == 1 ? "" : index == 0
                ? string.Join(';', segments.Skip(1))
                : string.Join(';', segments.Take(index).Concat(segments.Skip(index + 1)));
        }
        if (!changed) return new("absent", entry);
        if (text.Length == 0) store.Delete(); else store.Write(current with { Text = text });
        store.NotifyChanged();
        return new("removed", entry);
    }

    private static string[] Segments(string text) => text.Split(';');

    private bool Matches(string segment) => Normalize(segment) == normalizedEntry
        || Normalize(Environment.ExpandEnvironmentVariables(segment)) == normalizedEntry;

    // Remove is stricter than Add: only case and a trailing separator are ignored, so quoted or padded user entries stay.
    private static string LiteralKey(string value) => value.TrimEnd('\\', '/');

    private static string Normalize(string value) => value.Trim().Trim('"').TrimEnd('\\', '/').ToUpperInvariant();

    [GeneratedRegex(@"\A(?:[A-Za-z]:[\\/]|\\\\[^\\/]+[\\/])")]
    private static partial Regex QualifiedWindowsPath();
}

/// <summary>Pure interpretation of a raw registry value, kept apart from the Windows-only adapter so it is testable everywhere.</summary>
public static class UserPathValues
{
    // Values of Microsoft.Win32.RegistryValueKind.String and ExpandString, kept numeric so this stays platform-neutral.
    private const int RegString = 1;
    private const int RegExpandString = 2;

    public static PathValue FromRegistry(object raw, int kind) => (raw, kind) switch
    {
        (string text, RegString) => new PathValue(text, PathValueKind.String),
        (string text, RegExpandString) => new PathValue(text, PathValueKind.ExpandString),
        _ => throw new InvalidDataException("unsupported_path_kind")
    };
}

/// <summary>CLI contract pieces for the Windows path verbs, testable without the registry.</summary>
public static class UserPathCommand
{
    public static void RequirePlatform(bool windows)
    {
        if (!windows) throw new DesktopRegistrationException("unsupported_platform", "The user PATH entry is available only on Windows.");
    }

    public static int ExitCode(string verb, UserPathState state) => verb != "status" && state.Status is "present" or "absent" ? 2 : 0;

    /// <summary>Refuses to add an entry unless the package carries bin/treesi.cmd outside any link. Returns the bin directory.</summary>
    public static string RequireCommand(string root)
    {
        var bin = Path.Combine(root, "bin");
        var command = Path.Combine(bin, "treesi.cmd");
        if (!Directory.Exists(bin) || !File.Exists(command)) throw new DesktopRegistrationException("command_missing", @"The package has no bin\treesi.cmd command.");
        DesktopRegistration.RefuseLink(root, true);
        DesktopRegistration.RefuseLink(bin, true);
        DesktopRegistration.RefuseLink(command, false);
        return bin;
    }
}
