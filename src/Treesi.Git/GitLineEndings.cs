using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Treesi.Git;

/// <summary>
/// The user's system and global line-ending settings. Treesi ignores user-level Git configuration because it can run
/// programs (filters, text conversion, hooks); these keys only describe line-ending conversion, and without them a
/// Windows checkout using <c>core.autocrlf</c> looks as if every line changed. Repository configuration still wins.
/// </summary>
public sealed record GitLineEndings(string? AutoCrlf = null, string? Eol = null, string? SafeCrlf = null)
{
    public static GitLineEndings None { get; } = new();

    /// <summary>Directory for the generated baseline file; per-user application data by default.</summary>
    public string BaselineDirectory { get; init; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "Treesi", "git");

    /// <summary>Reads the user's settings without entering any repository. Any failure means no settings.</summary>
    public static GitLineEndings ReadUserDefaults(string gitExecutable = "git")
    {
        try
        {
            var start = new ProcessStartInfo(gitExecutable)
            {
                WorkingDirectory = Path.GetTempPath(),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(key);
            // Never discover a repository from the working directory; only system and global scopes are wanted.
            start.Environment["GIT_CEILING_DIRECTORIES"] = Path.GetTempPath();
            foreach (var arg in new[] { "config", "--show-scope", "-z", "--get-regexp", @"^core\.(autocrlf|eol|safecrlf)$" })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start);
            if (process is null) return None;
            var output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(5000)) { process.Kill(true); return None; }
            return Parse(output.GetAwaiter().GetResult());
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return None;
        }
    }

    /// <summary>Parses <c>git config --show-scope -z --get-regexp</c> output, keeping only system and global values.</summary>
    internal static GitLineEndings Parse(string output)
    {
        var result = None;
        var fields = output.Split('\0');
        for (var index = 0; index + 1 < fields.Length; index += 2)
        {
            if (fields[index] is not ("system" or "global")) continue;
            var entry = fields[index + 1];
            var split = entry.IndexOf('\n');
            var key = (split < 0 ? entry : entry[..split]).ToLowerInvariant();
            var value = split < 0 ? "true" : entry[(split + 1)..];
            result = key switch
            {
                "core.autocrlf" => Normalize(value, "input") is { } autocrlf ? result with { AutoCrlf = autocrlf } : result,
                "core.eol" => value.ToLowerInvariant() is "lf" or "crlf" or "native" ? result with { Eol = value.ToLowerInvariant() } : result,
                "core.safecrlf" => Normalize(value, "warn") is { } safecrlf ? result with { SafeCrlf = safecrlf } : result,
                _ => result
            };
        }
        return result;
    }

    /// <summary>Writes the settings as a configuration file named by its content; returns null when there is nothing to apply.</summary>
    internal string? WriteBaseline()
    {
        var text = new StringBuilder();
        if (AutoCrlf is not null) text.Append("\tautocrlf = ").Append(AutoCrlf).Append('\n');
        if (Eol is not null) text.Append("\teol = ").Append(Eol).Append('\n');
        if (SafeCrlf is not null) text.Append("\tsafecrlf = ").Append(SafeCrlf).Append('\n');
        if (text.Length == 0) return null;
        var content = "[core]\n" + text;
        var bytes = Encoding.UTF8.GetBytes(content);
        Directory.CreateDirectory(BaselineDirectory);
        var path = Path.Combine(BaselineDirectory, "line-endings-" + Convert.ToHexStringLower(SHA256.HashData(bytes))[..16] + ".gitconfig");
        if (File.Exists(path) && File.ReadAllText(path) == content) return path;
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllBytes(temporary, bytes);
        File.Move(temporary, path, overwrite: true);
        return path;
    }

    private static string? Normalize(string value, string extra) => value.ToLowerInvariant() switch
    {
        "true" or "yes" or "on" or "1" => "true",
        "false" or "no" or "off" or "0" => "false",
        var other when other == extra => extra,
        _ => null
    };
}
