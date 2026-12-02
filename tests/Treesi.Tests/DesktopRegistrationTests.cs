using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Integration;

namespace Treesi.Tests;

[TestFixture]
public sealed class DesktopRegistrationTests
{
    private string root = null!;
    private string data = null!;
    private string installation = null!;
    private static readonly string Commit = new('a', 40);

    [SetUp]
    public void SetUp()
    {
        root = Directory.CreateTempSubdirectory("treesi-desktop-entry-").FullName;
        data = Path.Combine(root, "data"); installation = Path.Combine(root, "application with spaces");
    }

    [TearDown]
    public void TearDown() => Directory.Delete(root, true);

    [Test]
    public void StatusDoesNotCreateFilesAndRepeatedRegistrationIsIdempotent()
    {
        var registry = new DesktopRegistration(data);
        registry.Status().Status.Test().Be("absent"); Directory.Exists(data).Test().BeFalse();
        registry.Register(installation, Commit).Status.Test().Be("registered");
        var before = File.ReadAllBytes(registry.EntryPath); var time = File.GetLastWriteTimeUtc(registry.EntryPath);
        registry.Register(installation, Commit).Status.Test().Be("registered");
        File.ReadAllBytes(registry.EntryPath).SequenceEqual(before).Test().BeTrue();
        File.GetLastWriteTimeUtc(registry.EntryPath).Test().Be(time);
    }

    [TestCase(1)]
    [TestCase(2)]
    public void UnregisterUsesEmbeddedIdentityAfterApplicationFolderWasMoved(int entryVersion)
    {
        var registry = new DesktopRegistration(data);
        Directory.CreateDirectory(installation);
        Directory.CreateDirectory(Path.GetDirectoryName(registry.EntryPath)!);
        File.WriteAllText(registry.EntryPath, DesktopRegistration.Render(installation, Commit, entryVersion));
        Directory.Move(installation, Path.Combine(root, "relocated application"));
        registry.Status().Installation.Test().Be(installation);
        registry.Unregister().Status.Test().Be("absent");
        registry.Unregister().Status.Test().Be("absent");
        Directory.Exists(Path.Combine(root, "relocated application")).Test().BeTrue();
    }

    [Test]
    public void LegacyDescriptorIsRecognizedButNotSilentlyReplaced()
    {
        var registry = new DesktopRegistration(data);
        Directory.CreateDirectory(Path.GetDirectoryName(registry.EntryPath)!);
        var legacy = DesktopRegistration.Render(installation, Commit, 1);
        File.WriteAllText(registry.EntryPath, legacy);
        registry.Status().Status.Test().Be("registered");
        Action register = () => registry.Register(installation, Commit);
        register.Test().Throw<DesktopRegistrationException>();
        File.ReadAllText(registry.EntryPath).Test().Be(legacy);
        registry.Unregister().Status.Test().Be("absent");
        registry.Register(installation, Commit).Status.Test().Be("registered");
        File.ReadAllText(registry.EntryPath).Test().Contain("X-Treesi-EntryVersion=2\n");
    }

    [TestCase(1)]
    [TestCase(2)]
    public void ChangedIconOrUnknownVersionCannotAuthorizeRemoval(int entryVersion)
    {
        var registry = new DesktopRegistration(data);
        Directory.CreateDirectory(Path.GetDirectoryName(registry.EntryPath)!);
        var original = DesktopRegistration.Render(installation, Commit, entryVersion);
        var icon = original.Split('\n').Single(line => line.StartsWith("Icon=", StringComparison.Ordinal));
        foreach (var modified in new[] { original.Replace(icon, "Icon=/other/application.png", StringComparison.Ordinal), original.Replace("X-Treesi-EntryVersion=" + entryVersion, "X-Treesi-EntryVersion=3", StringComparison.Ordinal) })
        {
            File.WriteAllText(registry.EntryPath, modified);
            registry.Status().Status.Test().Be("modified");
            Action remove = () => registry.Unregister();
            remove.Test().Throw<DesktopRegistrationException>();
            File.ReadAllText(registry.EntryPath).Test().Be(modified);
        }
    }

    [Test]
    public void ForeignOrModifiedEntriesCannotBeOverwrittenOrRemoved()
    {
        var registry = new DesktopRegistration(data);
        Directory.CreateDirectory(Path.GetDirectoryName(registry.EntryPath)!);
        foreach (var text in new[] { "[Desktop Entry]\nName=Other application\n", DesktopRegistration.Render(installation, Commit) + "X-User-Note=keep\n" })
        {
            File.WriteAllText(registry.EntryPath, text);
            registry.Status().Status.Test().Be("modified");
            Action register = () => registry.Register(installation, Commit);
            Action remove = () => registry.Unregister();
            register.Test().Throw<DesktopRegistrationException>(); remove.Test().Throw<DesktopRegistrationException>();
            File.ReadAllText(registry.EntryPath).Test().Be(text);
        }
    }

    [Test]
    public void DifferentCandidateMustBeUnregisteredBeforeReplacement()
    {
        var registry = new DesktopRegistration(data);
        registry.Register(installation, Commit);
        Action replacement = () => registry.Register(Path.Combine(root, "other candidate"), new string('b', 40));
        replacement.Test().Throw<DesktopRegistrationException>();
        registry.Status().SourceCommit.Test().Be(Commit);
    }

    [TestCase(1)]
    [TestCase(2)]
    public void LiteralPercentSequencesAndUnicodeRemainRemovableInOlderEntries(int entryVersion)
    {
        var registry = new DesktopRegistration(data);
        var special = Path.Combine(root, "revisión %2F and # marker");
        Directory.CreateDirectory(Path.GetDirectoryName(registry.EntryPath)!);
        File.WriteAllText(registry.EntryPath, DesktopRegistration.Render(special, Commit, entryVersion));
        registry.Status().Installation.Test().Be(special);
        registry.Unregister().Status.Test().Be("absent");
    }

    [Test]
    public void PercentExecutableLocationCannotCreateABrokenMenuEntry()
    {
        var registry = new DesktopRegistration(data);
        try { registry.Register(Path.Combine(root, "application %U"), Commit); throw new InvalidOperationException("Registration unexpectedly succeeded."); }
        catch (DesktopRegistrationException error) { error.Code.Test().Be("unsupported_location"); }
        Directory.Exists(data).Test().BeFalse();
    }

    [Test]
    public void UnregisterPreservesOtherMenuEntriesAndPreferences()
    {
        var registry = new DesktopRegistration(data); registry.Register(installation, Commit);
        var other = Path.Combine(data, "applications", "other.desktop"); var preferences = Path.Combine(root, "preferences.json");
        File.WriteAllText(other, "other entry"); File.WriteAllText(preferences, "saved state");
        registry.Unregister();
        File.ReadAllText(other).Test().Be("other entry"); File.ReadAllText(preferences).Test().Be("saved state");
    }

    [Test]
    public void RelativeXdgDataHomeIsIgnoredAndEmptyUsesHomeDefault()
    {
        foreach (var configured in new string?[] { null, "", "relative/data" })
            DesktopRegistration.ResolveDataHome(root, configured).Test().Be(Path.Combine(root, ".local", "share"));
        DesktopRegistration.ResolveDataHome(root, data).Test().Be(data);
    }

    [Test]
    public void UnsupportedExecutablePathsDoNotCreateAnEntry()
    {
        var registry = new DesktopRegistration(data);
        foreach (var invalid in new[] { Path.Combine(root, "bad=path"), Path.Combine(root, "line\nbreak"), "relative" })
        { Action register = () => registry.Register(invalid, Commit); register.Test().Throw<ArgumentException>(); }
        Directory.Exists(data).Test().BeFalse();
    }

    [Test]
    public void ExcessiveEntryAndDirectoryAtEntryPathAreRefused()
    {
        var registry = new DesktopRegistration(data);
        Directory.CreateDirectory(Path.GetDirectoryName(registry.EntryPath)!);
        File.WriteAllText(registry.EntryPath, new string('x', 32769));
        Action remove = () => registry.Unregister(); remove.Test().Throw<DesktopRegistrationException>();
        File.Delete(registry.EntryPath); Directory.CreateDirectory(registry.EntryPath);
        remove.Test().Throw<DesktopRegistrationException>();
        Directory.Exists(registry.EntryPath).Test().BeTrue();
    }

    private string Bin => Path.Combine(root, "home", ".local", "bin");
    private string Shim => Path.Combine(Bin, "treesi");

    private static string ErrorCode(Action action)
    {
        try { action(); }
        catch (DesktopRegistrationException error) { return error.Code; }
        return "none";
    }

    [Test]
    public void RegisterWritesTheDetachedShimAndUnregisterRemovesOnlyIt()
    {
        var registry = new DesktopRegistration(data, Bin);
        registry.Register(installation, Commit).CommandStatus.Test().Be("registered");
        File.ReadAllBytes(Shim).SequenceEqual(new System.Text.UTF8Encoding(false).GetBytes(DesktopRegistration.RenderCommand(installation, Commit))).Test().BeTrue();
        if (!OperatingSystem.IsWindows()) File.GetUnixFileMode(Shim).Test().Be((UnixFileMode)0b111_101_101);
        var other = Path.Combine(Bin, "other-tool"); File.WriteAllText(other, "tool");
        registry.Unregister().CommandStatus.Test().Be("absent");
        File.Exists(Shim).Test().BeFalse(); File.Exists(other).Test().BeTrue(); Directory.Exists(Bin).Test().BeTrue();
    }

    [Test]
    public void ShimQuotesTheInstallPathLiterally()
    {
        var path = Path.Combine(root, "it's $HOME `x` \"q\" % # más");
        var script = DesktopRegistration.RenderCommand(path, Commit);
        script.Contains('\r').Test().BeFalse();
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        script.Split('\n').Single(line => line.StartsWith("app=", StringComparison.Ordinal)).Test().Be("app='" + full.Replace("'", @"'\''", StringComparison.Ordinal) + "/Treesi.Desktop'");
        script.Contains("cd ", StringComparison.Ordinal).Test().BeFalse();
        script.Split("\"$@\"").Length.Test().Be(3);
        script.Contains("setsid", StringComparison.Ordinal).Test().BeTrue();
        script.Contains("nohup", StringComparison.Ordinal).Test().BeTrue();
        script.Contains("</dev/null >/dev/null 2>&1 &", StringComparison.Ordinal).Test().BeTrue();
    }

    [Test]
    public void ForeignTreesiCommandBlocksRegistrationWithoutWritingAnything()
    {
        Directory.CreateDirectory(Bin);
        var good = DesktopRegistration.RenderCommand(installation, Commit);
        foreach (var text in new[] { "user script", good + "# extra\n", DesktopRegistration.RenderCommand(installation, new string('b', 40)) })
        {
            File.WriteAllText(Shim, text);
            var registry = new DesktopRegistration(data, Bin);
            ErrorCode(() => registry.Register(installation, Commit)).Test().Be("command_conflict");
            Directory.Exists(data).Test().BeFalse();
            File.ReadAllText(Shim).Test().Be(text);
            registry.Status().CommandStatus.Test().Be(text == good + "# extra\n" || text == "user script" ? "foreign" : "registered");
            registry.Unregister();
            File.ReadAllText(Shim).Test().Be(text);
        }
    }

    [Test]
    [Platform(Exclude = "Win")]
    public void ForeignCommandLinkIsAConflict()
    {
        Directory.CreateDirectory(Bin);
        File.CreateSymbolicLink(Shim, "/bin/true");
        ErrorCode(() => new DesktopRegistration(data, Bin).Register(installation, Commit)).Test().Be("command_conflict");
        new FileInfo(Shim).LinkTarget.Test().Be("/bin/true");
        Directory.Exists(data).Test().BeFalse();
    }

    [Test]
    public void UnregisterAfterMoveRemovesTheShim()
    {
        var registry = new DesktopRegistration(data, Bin);
        Directory.CreateDirectory(installation);
        registry.Register(installation, Commit);
        Directory.Move(installation, Path.Combine(root, "relocated application"));
        registry.Unregister().Status.Test().Be("absent");
        File.Exists(Shim).Test().BeFalse();
    }

    [Test]
    public void ExistingEntryGainsTheShimOnRepeat()
    {
        var registry = new DesktopRegistration(data, Bin);
        Directory.CreateDirectory(Path.GetDirectoryName(registry.EntryPath)!);
        var entry = DesktopRegistration.Render(installation, Commit);
        File.WriteAllText(registry.EntryPath, entry);
        registry.Register(installation, Commit).CommandStatus.Test().Be("registered");
        File.ReadAllText(registry.EntryPath).Test().Be(entry);
    }

    [Test]
    public void StatusReportsTheCommandWithoutCreatingDirectories()
    {
        var state = new DesktopRegistration(data, Bin).Status();
        state.CommandStatus.Test().Be("absent"); state.CommandPath.Test().Be(Shim);
        Directory.Exists(Bin).Test().BeFalse(); Directory.Exists(data).Test().BeFalse();
    }

    [Test]
    public void UnregisterRemovesTheEntryButKeepsAShimOfAnotherCommit()
    {
        var registry = new DesktopRegistration(data, Bin);
        Directory.CreateDirectory(Bin); Directory.CreateDirectory(Path.GetDirectoryName(registry.EntryPath)!);
        File.WriteAllText(registry.EntryPath, DesktopRegistration.Render(installation, Commit));
        var other = DesktopRegistration.RenderCommand(installation, new string('b', 40));
        File.WriteAllText(Shim, other);
        registry.Unregister().Status.Test().Be("absent");
        File.Exists(registry.EntryPath).Test().BeFalse();
        File.ReadAllText(Shim).Test().Be(other);
    }

    [Test]
    [Platform(Exclude = "Win")]
    public void StatusAndUnregisterTolerateALinkedCommandDirectory()
    {
        var registry = new DesktopRegistration(data);
        registry.Register(installation, Commit);
        var elsewhere = Directory.CreateDirectory(Path.Combine(root, "elsewhere")).FullName;
        File.WriteAllText(Path.Combine(elsewhere, "treesi"), DesktopRegistration.RenderCommand(installation, Commit));
        Directory.CreateDirectory(Path.GetDirectoryName(Bin)!);
        Directory.CreateSymbolicLink(Bin, elsewhere);
        var linked = new DesktopRegistration(data, Bin);
        linked.Status().CommandStatus.Test().Be("foreign");
        linked.Unregister().Status.Test().Be("absent");
        File.Exists(registry.EntryPath).Test().BeFalse();
        File.Exists(Path.Combine(elsewhere, "treesi")).Test().BeTrue();
    }

    [Test]
    [Platform(Exclude = "Win")]
    public void LinkedCommandDirectoryIsRefused()
    {
        var elsewhere = Directory.CreateDirectory(Path.Combine(root, "elsewhere")).FullName;
        Directory.CreateDirectory(Path.GetDirectoryName(Bin)!);
        Directory.CreateSymbolicLink(Bin, elsewhere);
        ErrorCode(() => new DesktopRegistration(data, Bin).Register(installation, Commit)).Test().Be("linked_path");
        Directory.Exists(data).Test().BeFalse();
        Directory.GetFileSystemEntries(elsewhere).Length.Test().Be(0);
    }
}
