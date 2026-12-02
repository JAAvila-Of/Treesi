using System.Text;
using System.Text.Json;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Packaging;

namespace Treesi.Tests;

[TestFixture]
public sealed class WindowsInstallerTests
{
    private string root = null!;
    private string payload = null!;

    [SetUp]
    public void SetUp()
    {
        root = Directory.CreateTempSubdirectory("treesi-installer-tests-").FullName;
        payload = Directory.CreateDirectory(Path.Combine(root, "payload")).FullName;
        foreach (var member in new[] { "Treesi.Desktop.exe", "Treesi.Cli.exe", "Treesi.Integration.exe", "LICENSE-MIT", "LICENSE-APACHE", "docs/$release-note.txt" })
        {
            var path = PackageFiles.Within(payload, member);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "original fixture bytes");
        }
        PackageFiles.WriteInventory(payload, new string('a', 40), "win-x64", "0.1.0-preview.1");
    }

    [TearDown]
    public void TearDown() => Directory.Delete(root, true);

    [Test]
    public void InstallerCarriesExactlyTheReviewedPayloadAndItsAdditionalNotices()
    {
        var plan = WindowsInstaller.ReadPayload(payload);
        plan.Files.Count.Test().Be(7);
        var license = Path.Combine(root, "COPYING"); File.WriteAllText(license, "original NSIS license");
        var template = Path.Combine(root, "template.nsi"); File.WriteAllText(template, "; fixture template");
        var output = Path.Combine(root, "installer");
        WindowsInstaller.Generate(payload, license, template, output);
        var staged = Path.Combine(output, "payload");
        foreach (var file in plan.Files) PackageFiles.Hash(PackageFiles.Within(staged, file.Path)).Test().Be(file.Sha256);
        File.ReadAllText(Path.Combine(staged, "third-party/nsis/COPYING.txt")).Test().Be("original NSIS license");
        using var inventory = JsonDocument.Parse(File.ReadAllText(Path.Combine(staged, "installation-files.json")));
        inventory.RootElement.GetProperty("files").GetArrayLength().Test().Be(8);
        Directory.GetFiles(payload, "*", SearchOption.AllDirectories).Length.Test().Be(7);
    }

    [Test]
    public void ChangedBytesAndUnlistedFilesCannotEnterAnInstaller()
    {
        var file = Path.Combine(payload, "Treesi.Cli.exe");
        File.WriteAllText(file, "modified fixture bytes");
        Action tampered = () => WindowsInstaller.ReadPayload(payload);
        tampered.Test().Throw<InvalidDataException>();
        File.WriteAllText(file, "original fixture bytes");
        File.WriteAllText(Path.Combine(payload, "unreviewed.txt"), "extra file");
        tampered.Test().Throw<InvalidDataException>();
    }

    [TestCase("../outside.txt")]
    [TestCase("AUX.txt")]
    [TestCase("trailing. ")]
    [TestCase("bad\ncommand.txt")]
    [TestCase("file:stream")]
    public void UnsafeWindowsMembersAreRefusedBeforeStaging(string member)
    {
        File.WriteAllText(Path.Combine(payload, "package-manifest.json"), JsonSerializer.Serialize(new
        {
            schemaVersion = "1",
            runtimeIdentifier = "win-x64",
            productVersion = "0.1.0-preview.1",
            sourceCommit = new string('a', 40),
            files = new[] { new { path = member, bytes = 1, sha256 = "invalid" } }
        }));
        Action read = () => WindowsInstaller.ReadPayload(payload);
        read.Test().Throw<InvalidDataException>();
    }

    [Test]
    public void OtherPlatformCannotBePackagedAsAWindowsInstaller()
    {
        PackageFiles.WriteInventory(payload, new string('a', 40), "osx-arm64", "0.1.0-preview.1");
        Action read = () => WindowsInstaller.ReadPayload(payload);
        read.Test().Throw<InvalidDataException>();
    }

    [Test]
    public void WindowsCandidateWithoutTheIntegrationHelperIsRefused()
    {
        File.Delete(Path.Combine(payload, "Treesi.Integration.exe"));
        File.Delete(Path.Combine(payload, "package-manifest.json"));
        PackageFiles.WriteInventory(payload, new string('a', 40), "win-x64", "0.1.0-preview.1");
        Action read = () => WindowsInstaller.ReadPayload(payload);
        read.Test().Throw<InvalidDataException>();
    }

    [Test]
    public void CommandLaunchersStartTheDesktopDetachedWithExactBytes()
    {
        var bin = Path.Combine(Repository(), "eng", "installers", "bin");
        Encoding.Latin1.GetString(File.ReadAllBytes(Path.Combine(bin, "treesi.cmd")))
            .Test().Be("@echo off\r\nstart \"\" \"%~dp0..\\Treesi.Desktop.exe\" %*\r\n");
        Encoding.Latin1.GetString(File.ReadAllBytes(Path.Combine(bin, "treesi")))
            .Test().Be("#!/bin/sh\n\"$(dirname \"$0\")/../Treesi.Desktop.exe\" \"$@\" >/dev/null 2>&1 &\n");
        Directory.GetFiles(bin).Length.Test().Be(2);
    }

    [Test]
    public void InstallerRecordsItsEntryPointsAndRemovesThemBeforeThePayload()
    {
        var repository = Repository();
        var script = File.ReadAllText(Path.Combine(repository, "eng", "installers", "Windows.nsi")).Replace("\r\n", "\n", StringComparison.Ordinal);
        script.Test().Contain("!insertmacro MUI_PAGE_WELCOME\n!insertmacro MUI_PAGE_COMPONENTS\n!insertmacro MUI_PAGE_INSTFILES\n")
            .Contain("Section \"Treesi Preview\" SecCore\n  SectionIn RO\n")
            .Contain("Section \"Add treesi command and Explorer menu\" SecIntegration\n")
            .Contain("\"Adds the treesi command to your user PATH and Open with Treesi to File Explorer folder menus. Other accounts are not changed.\"")
            .Contain("\"/NOINTEGRATION\"")
            .Contain("nsExec::ExecToLog '\"$INSTDIR\\Treesi.Integration.exe\" path add'")
            .Contain("'\"$INSTDIR\\Treesi.Desktop.exe\" \"%V\"'")
            .Contain("'\"$INSTDIR\\Treesi.Desktop.exe\",0'")
            .Contain("\"Software\\Classes\\Directory\\shell\\Treesi\"")
            .Contain("\"Software\\Classes\\Directory\\Background\\shell\\Treesi\"")
            .Contain("The treesi command could not be added to your user PATH. You can add \"$INSTDIR\\bin\" manually.")
            .Contain("!define PATH_READY_NOTE \" Open a new terminal to use the treesi command.\"")
            .Contain("Open Treesi Preview from the Start menu.$PathNote$\\r$\\n")
            .NotContain("\"Environment\"");
        // The finish page mentions the command only when setup actually added the PATH entry.
        script.Split('\n').Single(line => line.StartsWith("!define MUI_FINISHPAGE_TEXT ", StringComparison.Ordinal)).Test().NotContain("new terminal");
        var integration = Body(script, "Section \"Add treesi command and Explorer menu\" SecIntegration");
        integration.Test().Contain("${If} $0 S== \"0\"\n    StrCpy $1 1\n    StrCpy $PathNote \"${PATH_READY_NOTE}\"\n  ${ElseIf} $0 S!= \"2\"");
        script.Split("StrCpy $PathNote").Length.Test().Be(2);
        var core = Body(script, "Section \"Treesi Preview\" SecCore");
        core.Test().Contain("\"TreesiPathEntry\" 0").Contain("\"TreesiExplorerMenu\" 0");
        var uninstall = Body(script, "Section \"Uninstall\"");
        var order = new[]
        {
            "ReadRegDWORD $1 HKCU \"${UNINSTALL_KEY}\" \"TreesiPathEntry\"",
            "ReadRegDWORD $2 HKCU \"${UNINSTALL_KEY}\" \"TreesiExplorerMenu\"",
            "nsExec::ExecToLog '\"$INSTDIR\\Treesi.Integration.exe\" path remove'",
            "Remove \"$INSTDIR\\bin\" from your user PATH manually.",
            "DeleteRegKey HKCU \"${FOLDER_MENU_KEY}\"",
            "DeleteRegKey HKCU \"${BACKGROUND_MENU_KEY}\"",
            "Delete \"$INSTDIR\\bin\\treesi.cmd\"",
            "Delete \"$INSTDIR\\bin\\treesi\"",
            "RMDir \"$INSTDIR\\bin\"",
            "!insertmacro RemovePayload"
        }.Select(step => uninstall.IndexOf(step, StringComparison.Ordinal)).ToArray();
        order.All(index => index >= 0).Test().BeTrue();
        order.SequenceEqual(order.Order()).Test().BeTrue();
        Body(script, "Function un.onInit").Test().Contain("GetFileAttributesW(w \"$INSTDIR\\bin\") i.r0'\n  ${If} $0 != -1\n    IntOp $0 $0 & 0x400\n    ${If} $0 != 0\n      MessageBox MB_OK|MB_ICONSTOP \"The installation bin folder is a link. Nothing was removed.\" /SD IDOK");
        File.ReadAllText(Path.Combine(repository, "tools", "Build-WindowsInstaller.ps1")).Test().Contain("eng/installers/bin/*");
    }

    private static string Body(string script, string start)
    {
        var from = script.IndexOf(start, StringComparison.Ordinal);
        if (from < 0) return "";
        var end = script.IndexOf(start.StartsWith("Function", StringComparison.Ordinal) ? "\nFunctionEnd" : "\nSectionEnd", from, StringComparison.Ordinal);
        return end < 0 ? "" : script[from..end];
    }

    private static string Repository()
    {
        for (var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Treesi.slnx")) && File.Exists(Path.Combine(directory.FullName, "eng", "installers", "Windows.nsi")))
                return directory.FullName;
        throw new DirectoryNotFoundException("The repository root was not found above the test directory.");
    }
}
