using System.Globalization;
using System.Text;

namespace Treesi.Git;

/// <summary>
/// A ref name as Git prints it. Git accepts names that are not UTF-8, and such a name still has to name the branch a write
/// target checks, so it reads as text with every byte outside printable ASCII, and the backslash, written as <c>\xHH</c>.
/// Git refuses a backslash in a ref name, so that text never names another ref. A name in UTF-8 reads as itself.
/// </summary>
internal static class GitRefName
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static string Read(ReadOnlySpan<byte> name)
    {
        try { return StrictUtf8.GetString(name); }
        catch (DecoderFallbackException) { }
        var text = new StringBuilder(name.Length * 2);
        foreach (var value in name)
        {
            if (value is >= 0x20 and < 0x7F && value != (byte)'\\') text.Append((char)value);
            else text.Append(CultureInfo.InvariantCulture, $"\\x{value:X2}");
        }
        return text.ToString();
    }

    /// <summary>Whether Git's bytes are the name <paramref name="name"/> was read from.</summary>
    public static bool Names(ReadOnlySpan<byte> bytes, string name) => Bytes(name) is { } expected && bytes.SequenceEqual(expected);

    // The bytes a name read by Read came from; null for text Read never gives.
    private static byte[]? Bytes(string name)
    {
        if (!name.Contains('\\'))
        {
            try { return StrictUtf8.GetBytes(name); }
            catch (EncoderFallbackException) { return null; }
        }
        var bytes = new List<byte>(name.Length);
        for (var index = 0; index < name.Length; index++)
        {
            var character = name[index];
            if (character is >= ' ' and < '\x7F' and not '\\') { bytes.Add((byte)character); continue; }
            if (character != '\\' || index + 4 > name.Length || name[index + 1] != 'x' ||
                !byte.TryParse(name.AsSpan(index + 2, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
                return null;
            bytes.Add(value);
            index += 3;
        }
        // Only the spelling Read gives stands for these bytes.
        byte[] result = [.. bytes];
        return Read(result) == name ? result : null;
    }
}
