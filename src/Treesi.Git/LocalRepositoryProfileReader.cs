using System.Text;
using System.Text.Json;
using Treesi.Application;

namespace Treesi.Git;

public sealed class LocalRepositoryProfileReader : IRepositoryProfileReader
{
    private readonly SemaphoreSlim _slots = new(4);
    public async Task<RepositoryProfile> ReadAsync(string root, CancellationToken cancellationToken = default)
    {
        await _slots.WaitAsync(cancellationToken);
        try { return await Task.Run(() => Read(root, cancellationToken), cancellationToken); }
        finally { _slots.Release(); }
    }

    private static RepositoryProfile Read(string root, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(root) || root.StartsWith("\\\\", StringComparison.Ordinal) || root.StartsWith("//", StringComparison.Ordinal)) return new([]);
        var technologies = new List<RepositoryTechnology>();
        void Add(string id, string name)
        {
            if (technologies.All(item => item.Id != id)) technologies.Add(new(id, name));
        }
        string? ReadFile(string relative)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var current = Path.GetFullPath(root);
                if (!Directory.Exists(current) || (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return null;
                foreach (var part in relative.Split('/'))
                {
                    current = Path.Combine(current, part);
                    if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return null;
                }
                using var stream = new FileStream(current, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                const int maximum = 131072;
                if (stream.Length > maximum) return null;
                var bytes = new byte[maximum + 1]; var length = stream.ReadAtLeast(bytes, maximum + 1, throwOnEndOfStream: false);
                return length > maximum ? null : new UTF8Encoding(false, true).GetString(bytes, 0, length);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
        }
        var package = ReadFile("package.json");
        var dependencies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (package is not null)
        {
            try
            {
                using var json = JsonDocument.Parse(package, new JsonDocumentOptions { MaxDepth = 32 });
                if (json.RootElement.ValueKind == JsonValueKind.Object)
                {
                    if (json.RootElement.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String) dependencies.Add(name.GetString()!);
                    foreach (var group in new[] { "dependencies", "devDependencies", "peerDependencies" })
                        if (json.RootElement.TryGetProperty(group, out var value) && value.ValueKind == JsonValueKind.Object)
                            foreach (var item in value.EnumerateObject()) dependencies.Add(item.Name);
                }
            }
            catch (JsonException) { }
        }
        if (dependencies.Contains("svelte") || ReadFile("svelte.config.js") is not null || ReadFile("packages/svelte/package.json") is not null) Add("svelte", "Svelte");
        if (dependencies.Contains("react") || dependencies.Contains("next")) Add("react", "React");
        if (dependencies.Contains("vue") || dependencies.Contains("nuxt")) Add("vue", "Vue");
        if (dependencies.Contains("@angular/core")) Add("angular", "Angular");
        var props = ReadFile("Directory.Packages.props");
        if (props?.Contains("Avalonia", StringComparison.Ordinal) == true) Add("avalonia", "Avalonia");
        var build = ReadFile("Directory.Build.props");
        var project = false;
        try
        {
            if (Directory.Exists(root) && (File.GetAttributes(root) & FileAttributes.ReparsePoint) == 0)
                foreach (var file in Directory.EnumerateFiles(root).Take(64))
                {
                    token.ThrowIfCancellationRequested();
                    if (file.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)) { project = true; break; }
                }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        if (project || props is not null || build is not null || ReadFile("global.json") is not null)
        { Add("dotnet", ".NET"); Add("csharp", "C#"); }
        if (dependencies.Contains("typescript") || ReadFile("tsconfig.json") is not null) Add("typescript", "TypeScript");
        if (package is not null) Add("javascript", "JavaScript");
        if (ReadFile("Cargo.toml") is not null) Add("rust", "Rust");
        if (ReadFile("go.mod") is not null) Add("go", "Go");
        if (ReadFile("pyproject.toml") is not null || ReadFile("requirements.txt") is not null) Add("python", "Python");
        if (ReadFile("pom.xml") is not null) Add("java", "Java");
        return new(technologies.Take(3).ToArray());
    }
}
