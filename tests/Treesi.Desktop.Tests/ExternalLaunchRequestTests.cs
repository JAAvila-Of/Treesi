using System.Text;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Desktop.Launch;

namespace Treesi.Desktop.Tests;

[TestFixture]
public sealed class ExternalLaunchRequestTests
{
    private static byte[] Frame(string text) => Encoding.UTF8.GetBytes(text);

    // A valid frame padded with JSON whitespace to an exact length, so only the size check can reject it.
    private static byte[] Padded(int length)
    {
        var json = "{\"version\":1,\"path\":null}";
        return Frame(json + new string(' ', length - json.Length - 1) + "\n");
    }

    [Test]
    public void ArgumentsResolveAgainstTheLaunchingDirectory()
    {
        var cwd = Path.Combine(Path.GetTempPath(), "launch cwd & más #1");
        LaunchRequest.FromArguments(["."], cwd).Path.Test().Be(Path.TrimEndingDirectorySeparator(cwd));
        LaunchRequest.FromArguments(["sub/dir"], cwd).Path.Test().Be(Path.Combine(cwd, "sub", "dir"));
        LaunchRequest.FromArguments([Path.Combine(cwd, "x") + Path.DirectorySeparatorChar], cwd).Path.Test().Be(Path.Combine(cwd, "x"));
        LaunchRequest.FromArguments([], cwd).Path.Test().BeNull();
        LaunchRequest.FromArguments([""], cwd).Path.Test().BeNull();
        LaunchRequest.FromArguments(["a", "b"], cwd).Path.Test().Be(Path.Combine(cwd, "a"));
        LaunchRequest.FromArguments(["100% #x & ünï"], cwd).Path.Test().Be(Path.Combine(cwd, "100% #x & ünï"));
        if (OperatingSystem.IsWindows())
            LaunchRequest.FromArguments(["C:\\"], cwd).Path.Test().Be("C:\\");
        else
            LaunchRequest.FromArguments(["/"], cwd).Path.Test().Be("/");
    }

    // Windows argument splitting turns a backslash before a closing quote into a literal quote: "%V" at a drive root
    // arrives as C:" and "D:\dir\" arrives as D:\dir".
    [Test]
    [Platform(Include = "Win")]
    public void WindowsTrailingQuoteLeftByArgumentSplittingIsReadAsTheSeparator()
    {
        var cwd = Path.GetTempPath();
        LaunchRequest.FromArguments(["C:\""], cwd).Path.Test().Be("C:\\");
        LaunchRequest.FromArguments(["D:\\dir\""], cwd).Path.Test().Be("D:\\dir");
        LaunchRequest.FromArguments(["D:\\my dir & más\""], cwd).Path.Test().Be("D:\\my dir & más");
        LaunchRequest.FromArguments(["D:\\a\"b\""], cwd).Path.Test().Be("D:\\a\"b\"");
    }

    [Test]
    [Platform(Exclude = "Win")]
    public void TrailingQuoteIsLiteralOutsideWindows()
    {
        var cwd = Path.Combine(Path.GetTempPath(), "launch cwd");
        LaunchRequest.FromArguments(["dir\""], cwd).Path.Test().Be(Path.Combine(cwd, "dir\""));
    }

    [Test]
    public void RequestsRoundTripAndMalformedFramesAreRejected()
    {
        var path = OperatingSystem.IsWindows() ? "C:\\repo % 50 & más" : "/tmp/repo % 50 & más";
        LaunchRequest.Parse(new LaunchRequest(path).Serialize())!.Path.Test().Be(path);
        var awkward = Path.Combine(Path.GetTempPath(), "repo # 1 & más") + Path.DirectorySeparatorChar;
        LaunchRequest.Parse(new LaunchRequest(awkward).Serialize())!.Path.Test().Be(awkward);
        LaunchRequest.Parse(new LaunchRequest(null).Serialize())!.Path.Test().BeNull();

        LaunchRequest.Parse(Padded(LaunchRequest.MaximumFrameBytes)).Test().NotBeNull();
        LaunchRequest.Parse(Padded(LaunchRequest.MaximumFrameBytes + 1)).Test().BeNull();
        LaunchRequest.Parse(Frame("not json\n")).Test().BeNull();
        LaunchRequest.Parse(Frame("{\"version\":1,\"path\":null}")).Test().BeNull();
        LaunchRequest.Parse(Frame("{\"version\":2,\"path\":null}\n")).Test().BeNull();
        LaunchRequest.Parse(Frame("{\"version\":1,\"path\":5}\n")).Test().BeNull();
        LaunchRequest.Parse(Frame("{\"version\":1,\"path\":null,\"run\":\"x\"}\n")).Test().BeNull();
        LaunchRequest.Parse(new byte[] { 0xFF, 0x0A }).Test().BeNull();
    }

    [Test]
    public void PathRulesMatchTheFileDropRules()
    {
        LaunchPathRules.IsAcceptable(Path.GetFullPath(Path.GetTempPath())).Test().BeTrue();
        LaunchPathRules.IsAcceptable("relative").Test().BeFalse();
        LaunchPathRules.IsAcceptable(Path.GetTempPath() + "a\0b").Test().BeFalse();
        LaunchPathRules.IsAcceptable(Path.GetTempPath() + "a\nb").Test().BeFalse();
        LaunchPathRules.IsAcceptable(Path.GetTempPath() + new string('a', 4097)).Test().BeFalse();
        if (OperatingSystem.IsWindows())
        {
            LaunchPathRules.IsAcceptable("\\\\server\\share").Test().BeFalse();
            LaunchPathRules.IsAcceptable("\\\\?\\C:\\x").Test().BeFalse();
            LaunchPathRules.IsAcceptable("//server/share").Test().BeFalse();
            LaunchPathRules.IsAcceptable("//?/C:/x").Test().BeFalse();
            LaunchPathRules.IsAcceptable("/\\server\\share").Test().BeFalse();
            LaunchPathRules.IsAcceptable("\\/server/share").Test().BeFalse();
        }
    }
}
