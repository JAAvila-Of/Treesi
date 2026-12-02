using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Git;

namespace Treesi.Tests;

[TestFixture]
public sealed class RepositoryProfileTests
{
    [Test]
    public async Task DeclaredFrameworkAndLanguagesAreBoundedToThreeWithoutRunningScripts()
    {
        using var fixture = new DirectoryFixture();
        File.WriteAllText(Path.Combine(fixture.Root, "package.json"), """{"name":"example","scripts":{"postinstall":"create unexpected.txt"},"devDependencies":{"svelte":"*","typescript":"*"}}""");
        var profile = await new LocalRepositoryProfileReader().ReadAsync(fixture.Root);
        profile.Technologies.Select(item => item.Id).SequenceEqual(["svelte", "typescript", "javascript"]).Test().BeTrue();
        File.Exists(Path.Combine(fixture.Root, "unexpected.txt")).Test().BeFalse();
    }

    [Test]
    public async Task CentralDotnetMetadataIsReadAsTextWithoutEvaluatingBuildLogic()
    {
        using var fixture = new DirectoryFixture();
        File.WriteAllText(Path.Combine(fixture.Root, "Directory.Packages.props"), "<Project><PackageVersion Include=\"Avalonia\" Version=\"12.1.6\" /></Project>");
        var profile = await new LocalRepositoryProfileReader().ReadAsync(fixture.Root);
        profile.Technologies.Select(item => item.Id).SequenceEqual(["avalonia", "dotnet", "csharp"]).Test().BeTrue();
    }

    [Test]
    public async Task StandaloneCsharpProjectsAreRecognizedWithoutEvaluatingTheProject()
    {
        using var fixture = new DirectoryFixture();
        File.WriteAllText(Path.Combine(fixture.Root, "Example.csproj"), "<Project />");
        var profile = await new LocalRepositoryProfileReader().ReadAsync(fixture.Root);
        profile.Technologies.Select(item => item.Id).SequenceEqual(["dotnet", "csharp"]).Test().BeTrue();
    }

    [Test]
    public async Task OversizedMissingAndInvalidMetadataDoNotBreakRepositoryNavigation()
    {
        using var fixture = new DirectoryFixture(); var reader = new LocalRepositoryProfileReader();
        File.WriteAllText(Path.Combine(fixture.Root, "package.json"), new string('x', 131073));
        (await reader.ReadAsync(fixture.Root)).Technologies.Count.Test().Be(0);
        File.WriteAllText(Path.Combine(fixture.Root, "package.json"), "{invalid");
        (await reader.ReadAsync(fixture.Root)).Technologies.Select(item => item.Id).SequenceEqual(["javascript"]).Test().BeTrue();
        (await reader.ReadAsync(Path.Combine(fixture.Root, "missing"))).Technologies.Count.Test().Be(0);
        (await reader.ReadAsync("\\\\unavailable-server\\repository")).Technologies.Count.Test().Be(0);
    }

    [Test]
    public async Task CancellationBeforeAdmissionDoesNotStartAnInspection()
    {
        using var token = new CancellationTokenSource(); token.Cancel();
        await new Func<Task>(() => new LocalRepositoryProfileReader().ReadAsync("unused", token.Token)).Test().ThrowAsync<OperationCanceledException>();
    }

    private sealed class DirectoryFixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "treesi-profile-" + Guid.NewGuid().ToString("N"));
        public DirectoryFixture() => Directory.CreateDirectory(Root);
        public void Dispose()
        {
            var full = Path.GetFullPath(Root); var temporary = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(temporary, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("treesi-profile-", StringComparison.Ordinal)) throw new InvalidOperationException("Fixture escaped its temporary directory.");
            Directory.Delete(full, recursive: true);
        }
    }
}
