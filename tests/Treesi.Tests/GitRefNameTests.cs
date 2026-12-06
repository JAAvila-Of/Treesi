using System.Text;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Git;

namespace Treesi.Tests;

[TestFixture]
public sealed class GitRefNameTests
{
    // Git's bytes, as hex, and the text they read as.
    [TestCase("726566732f68656164732f6d61696e", "refs/heads/main")]
    [TestCase("726566732f68656164732f636166c3a9", "refs/heads/café")]
    [TestCase("6d61ff696e", @"ma\xFFin")]
    [TestCase("5cff", @"\x5C\xFF")]
    [TestCase("0aff", @"\x0A\xFF")]
    [TestCase("eda080", @"\xED\xA0\x80")]
    // Valid UTF-8 reads as itself, a backslash included: Git refuses a backslash in a ref name, so it never gives one.
    [TestCase("615c62", @"a\b")]
    public void ReadsGitsBytes(string hex, string text) =>
        string.Equals(GitRefName.Read(Convert.FromHexString(hex)), text, StringComparison.Ordinal).Test().BeTrue();

    // Whether the text names Git's bytes: only the exact spelling Read gives does.
    [TestCase("726566732f68656164732f636166c3a9", "refs/heads/café", true)]
    [TestCase("6d61ff696e", @"ma\xFFin", true)]
    [TestCase("5cff", @"\x5C\xFF", true)]
    [TestCase("6d61ff696e", @"ma\xffin", false)]
    [TestCase("6d61fe696e", @"ma\xFFin", false)]
    [TestCase("6d61ff696e", "ma�in", false)]
    [TestCase("6d61ff696e", @"ma\xZZin", false)]
    [TestCase("6d61ff", @"ma\xF", false)]
    [TestCase("6d61ff", @"ma\", false)]
    // An escape of a byte Read shows as itself is another spelling, not the name.
    [TestCase("6d61416ff6", @"ma\x41\x6F\xF6", false)]
    // A backslash in valid UTF-8 cannot be told from an escape, and Git never gives one, so it names nothing.
    [TestCase("615c62", @"a\b", false)]
    public void NamesOnlyTheBytesItWasReadFrom(string hex, string name, bool names) =>
        GitRefName.Names(Convert.FromHexString(hex), name).Test().Be(names);

    [Test]
    public void ALoneSurrogateNamesNothing()
    {
        // Text with half a surrogate pair has no UTF-8 bytes, so no name Git prints can be it.
        GitRefName.Names(Encoding.UTF8.GetBytes("refs/heads/main"), "refs/heads/main\uD800").Test().BeFalse();
        GitRefName.Names([0xED, 0xA0, 0x80], "\uD800").Test().BeFalse();
        // Git's bytes for a lone surrogate (CESU-8) are not UTF-8, so they read escaped, and that text names them.
        GitRefName.Names([0xED, 0xA0, 0x80], @"\xED\xA0\x80").Test().BeTrue();
    }
}
