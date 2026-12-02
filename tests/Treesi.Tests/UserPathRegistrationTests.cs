using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Integration;

namespace Treesi.Tests;

[TestFixture]
public sealed class UserPathRegistrationTests
{
    private const string Entry = @"C:\Users\Ana\AppData\Local\Programs\Treesi Preview\bin";

    private static readonly string Long = string.Join(';',
        Enumerable.Range(0, 120).Select(i => $@"C:\Tools\segment-{i:D2}\with spaces\bin")
            .Append(@"%USERPROFILE%\.dotnet\tools").Append(@"%LOCALAPPDATA%\Microsoft\WindowsApps"));

    private sealed class FakeStore(PathValue? initial) : IUserPathStore
    {
        public PathValue? Value { get; private set; } = initial;
        public List<PathValue> Writes { get; } = [];
        public int Deletes { get; private set; }
        public int Notifications { get; private set; }
        public PathValue? Read() => Value;
        public void Write(PathValue value) { Writes.Add(value); Value = value; }
        public void Delete() { Deletes++; Value = null; }
        public void NotifyChanged() => Notifications++;
    }

    private static FakeStore Expand(string text) => new(new PathValue(text, PathValueKind.ExpandString));

    [Test]
    public void LongExpandPathRoundTripsByteForByte()
    {
        (Long.Length >= 4000).Test().BeTrue();
        var original = new PathValue(Long, PathValueKind.ExpandString);
        var store = new FakeStore(original);
        var registration = new UserPathRegistration(store, Entry);
        registration.Add().Status.Test().Be("added");
        store.Value!.Text.Test().Be(Long + ";" + Entry);
        store.Value.Kind.Test().Be(PathValueKind.ExpandString);
        store.Notifications.Test().Be(1);
        registration.Remove().Status.Test().Be("removed");
        store.Value.Test().Be(original);
    }

    [Test]
    public void VariableEntriesStayUnexpanded()
    {
        var store = Expand(Long);
        new UserPathRegistration(store, Entry).Add();
        store.Value!.Text.Contains(@"%USERPROFILE%\.dotnet\tools").Test().BeTrue();
        store.Value.Text.Replace(Entry, "").Contains(@"C:\Users\").Test().BeFalse();
    }

    [Test]
    public void AddIsIdempotentAndToleratesCaseAndTrailingSeparators()
    {
        var store = Expand("A");
        var registration = new UserPathRegistration(store, Entry);
        registration.Add().Status.Test().Be("added");
        registration.Add().Status.Test().Be("present");
        store.Writes.Count.Test().Be(1);
        var other = Expand("A;" + Entry.ToUpperInvariant() + "\\");
        new UserPathRegistration(other, Entry).Add().Status.Test().Be("present");
        other.Writes.Count.Test().Be(0);
        other.Notifications.Test().Be(0);
    }

    [Test]
    public void RemoveLeavesOtherEntriesIdentical()
    {
        Remove("A;;" + Entry + ";B;%X%").Test().Be("A;;B;%X%");
        Remove(Entry + ";B").Test().Be("B");
        Remove("A;" + Entry + "\\").Test().Be("A");

        var absent = Expand("A;B");
        new UserPathRegistration(absent, Entry).Remove().Status.Test().Be("absent");
        absent.Writes.Count.Test().Be(0);
        absent.Notifications.Test().Be(0);

        var variable = Expand(@"A;%LOCALAPPDATA%\Programs\Treesi Preview\bin");
        new UserPathRegistration(variable, Entry).Remove().Status.Test().Be("absent");
        variable.Writes.Count.Test().Be(0);

        var quoted = Expand("A;\"" + Entry + "\";B");
        new UserPathRegistration(quoted, Entry).Remove().Status.Test().Be("absent");
        quoted.Writes.Count.Test().Be(0);
    }

    private static string Remove(string text)
    {
        var store = Expand(text);
        new UserPathRegistration(store, Entry).Remove().Status.Test().Be("removed");
        return store.Value!.Text;
    }

    [Test]
    public void AbsentValueIsCreatedAsExpandStringAndDeletedOnRemove()
    {
        var store = new FakeStore(null);
        var registration = new UserPathRegistration(store, Entry);
        registration.Add().Status.Test().Be("added");
        store.Writes.Single().Test().Be(new PathValue(Entry, PathValueKind.ExpandString));
        registration.Remove().Status.Test().Be("removed");
        store.Deletes.Test().Be(1);
        store.Read().Test().BeNull();
    }

    [Test]
    public void PlainStringKindIsPreserved()
    {
        var store = new FakeStore(new PathValue("A", PathValueKind.String));
        new UserPathRegistration(store, Entry).Add();
        store.Value.Test().Be(new PathValue("A;" + Entry, PathValueKind.String));
    }

    [TestCase("relative")]
    [TestCase(@"C:\a;b")]
    [TestCase(@"C:\a""b")]
    [TestCase("C:\\a\tb")]
    public void UnsafeEntriesAreRefused(string entry)
    {
        Action create = () => _ = new UserPathRegistration(new FakeStore(null), entry);
        create.Test().Throw<ArgumentException>();
    }

    [Test]
    public void ExpandedVariableEntriesCountAsPresentButAreNeverRemoved()
    {
        Environment.SetEnvironmentVariable("TREESI_TEST_PROGRAMS", @"C:\Users\Ana\AppData\Local\Programs");
        try
        {
            var text = @"A;%TREESI_TEST_PROGRAMS%\Treesi Preview\bin";
            var store = Expand(text);
            var registration = new UserPathRegistration(store, Entry);
            registration.Add().Status.Test().Be("present");
            registration.Status().Status.Test().Be("present");
            store.Writes.Count.Test().Be(0);
            registration.Remove().Status.Test().Be("absent");
            store.Value!.Text.Test().Be(text);
            store.Writes.Count.Test().Be(0);
        }
        finally { Environment.SetEnvironmentVariable("TREESI_TEST_PROGRAMS", null); }
    }

    [Test]
    public void SemicolonTerminatedTextRoundTrips()
    {
        var original = new PathValue("A;B;", PathValueKind.ExpandString);
        var store = new FakeStore(original);
        var registration = new UserPathRegistration(store, Entry);
        registration.Add();
        store.Value!.Text.Test().Be("A;B;;" + Entry);
        registration.Remove();
        store.Value.Test().Be(original);
    }

    [Test]
    public void EmptyExistingValueGetsTheEntryAndBecomesAbsentAgainOnRemove()
    {
        var store = Expand("");
        var registration = new UserPathRegistration(store, Entry);
        registration.Add().Status.Test().Be("added");
        store.Value.Test().Be(new PathValue(Entry, PathValueKind.ExpandString));
        registration.Remove();
        store.Deletes.Test().Be(1);
        store.Read().Test().BeNull();
    }

    [Test]
    public void UnsupportedKindsAreRejectedAndNeverOverwritten()
    {
        UserPathValues.FromRegistry("x", 2).Test().Be(new PathValue("x", PathValueKind.ExpandString));
        UserPathValues.FromRegistry("x", 1).Test().Be(new PathValue("x", PathValueKind.String));
        foreach (var (raw, kind) in new (object, int)[]
        {
            (new[] { "a" }, 7), (1, 4),
            (1L, 11), (new byte[] { 1 }, 3)
        })
        {
            Action convert = () => UserPathValues.FromRegistry(raw, kind);
            convert.Test().Throw<InvalidDataException>();
        }
        var store = new ThrowingStore();
        Action add = () => new UserPathRegistration(store, Entry).Add();
        add.Test().Throw<InvalidDataException>();
        (store.Writes + store.Deletes + store.Notifications).Test().Be(0);
    }

    private sealed class ThrowingStore : IUserPathStore
    {
        public int Writes, Deletes, Notifications;
        public PathValue? Read() => throw new InvalidDataException("unsupported_path_kind");
        public void Write(PathValue value) => Writes++;
        public void Delete() => Deletes++;
        public void NotifyChanged() => Notifications++;
    }

    [Test]
    public void ExitCodesFollowTheInstallerContract()
    {
        UserPathCommand.ExitCode("add", new("added", Entry)).Test().Be(0);
        UserPathCommand.ExitCode("remove", new("removed", Entry)).Test().Be(0);
        UserPathCommand.ExitCode("add", new("present", Entry)).Test().Be(2);
        UserPathCommand.ExitCode("remove", new("absent", Entry)).Test().Be(2);
        UserPathCommand.ExitCode("status", new("present", Entry)).Test().Be(0);
        UserPathCommand.ExitCode("status", new("absent", Entry)).Test().Be(0);
    }

    [Test]
    public void PlatformAndCommandPreconditionsFailWithStableCodes()
    {
        Action platform = () => UserPathCommand.RequirePlatform(false);
        platform.Test().Throw<DesktopRegistrationException>();
        try { platform(); } catch (DesktopRegistrationException error) { error.Code.Test().Be("unsupported_platform"); }
        UserPathCommand.RequirePlatform(true);

        var root = Directory.CreateTempSubdirectory("treesi-path-command-").FullName;
        try
        {
            CodeOf(() => UserPathCommand.RequireCommand(root)).Test().Be("command_missing");
            var bin = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
            CodeOf(() => UserPathCommand.RequireCommand(root)).Test().Be("command_missing");
            File.WriteAllText(Path.Combine(bin, "treesi.cmd"), "@echo off");
            UserPathCommand.RequireCommand(root).Test().Be(bin);

            var target = Directory.CreateDirectory(Path.Combine(root, "real-bin")).FullName;
            File.WriteAllText(Path.Combine(target, "treesi.cmd"), "@echo off");
            var linked = Path.Combine(root, "linked");
            Directory.CreateDirectory(linked);
            try { Directory.CreateSymbolicLink(Path.Combine(linked, "bin"), target); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Assert.Ignore("Symbolic links are unavailable here."); }
            CodeOf(() => UserPathCommand.RequireCommand(linked)).Test().Be("linked_path");
        }
        finally { Directory.Delete(root, true); }
    }

    private static string CodeOf(Action action)
    {
        try { action(); }
        catch (DesktopRegistrationException error) { return error.Code; }
        return "none";
    }
}
