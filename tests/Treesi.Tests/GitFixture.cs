using System.Diagnostics;
using System.Text;

namespace Treesi.Tests;

internal sealed class GitFixture : IDisposable
{
    // Kept as spelled: on macOS the temporary folder sits under the /var link, which covers paths reached through a link.
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "treesi-tests-" + Guid.NewGuid().ToString("N"));

    // The root as Git prints it, with every link along the way resolved.
    public string GitRoot => Path.GetFullPath(Git("rev-parse", "--show-toplevel").TrimEnd('\r', '\n'));

    public GitFixture(bool sha256 = false, bool initialCommit = true, string? refFormat = null)
    {
        Directory.CreateDirectory(Root);
        List<string> init = ["init", "--initial-branch=main"];
        if (sha256) init.Add("--object-format=sha256");
        // A Git that cannot create this ref format fails the test with its own message.
        if (refFormat is not null) init.Add("--ref-format=" + refFormat);
        Git([.. init]);
        Git("config", "user.name", "Treesi Test");
        Git("config", "user.email", "tests@example.invalid");
        Git("config", "core.autocrlf", "false");
        Write("sample.txt", "first\nold\nlast\n");
        if (!initialCommit) return;
        Git("add", "--", "sample.txt");
        Git("-c", "commit.gpgSign=false", "-c", "core.hooksPath=", "commit", "-m", "test: create fixture");
    }

    public void Write(string name, string text) => File.WriteAllText(Path.Combine(Root, name), text, new UTF8Encoding(false));

    public string Git(params string[] args) => Run(args, allowFailure: false);

    // For commands that legitimately stop with a non-zero exit code, such as a merge that leaves conflicts.
    public string GitAllowingFailure(params string[] args) => Run(args, allowFailure: true);

    private string Run(string[] args, bool allowFailure)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = Root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray()) start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(15000)) { process.Kill(true); throw new TimeoutException("Fixture Git timed out."); }
        if (process.ExitCode != 0 && !allowFailure) throw new InvalidOperationException(error.GetAwaiter().GetResult());
        return output.GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        var full = Path.GetFullPath(Root);
        var temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(temp, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("treesi-tests-", StringComparison.Ordinal))
            throw new InvalidOperationException("Fixture cleanup escaped the temporary test directory.");
        // A Git process that was just cancelled can hold a handle for a moment on Windows; retry briefly, then report it.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (!Directory.Exists(full)) return;
                foreach (var file in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(full, recursive: true);
                return;
            }
            catch (Exception error) when (attempt < 10 && error is IOException or UnauthorizedAccessException) { Thread.Sleep(100 * attempt); }
        }
    }
}
