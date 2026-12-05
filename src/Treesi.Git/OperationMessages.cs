using System.Buffers;
using System.Globalization;
using System.Text;

namespace Treesi.Git;

// What Git's operation state files say, read without trusting their text for display.
internal static class OperationMessages
{
    private const string ConflictsHint = " Conflicts:";

    // Git appends "<comment> Conflicts:" and the conflicted paths to MERGE_MSG when a merge or pick stops on conflicts,
    // using core.commentChar or core.commentString. Null when no such line is found: the message cannot tell.
    public static bool? HadConflicts(string? mergeMessage)
    {
        if (mergeMessage is null) return null;
        foreach (var line in mergeMessage.Split('\n'))
        {
            var text = line.AsSpan().TrimEnd('\r');
            if (text.EndsWith(ConflictsHint, StringComparison.Ordinal) && IsCommentString(text[..^ConflictsHint.Length])) return true;
        }
        return null;
    }

    // A label the user can read as it is: no control, format (bidi or zero-width), line or paragraph separator characters, no
    // unpaired surrogates and no replacement character standing in for bytes that were not text.
    public static bool IsDisplaySafe(string name)
    {
        for (var index = 0; index < name.Length;)
        {
            if (Rune.DecodeFromUtf16(name.AsSpan(index), out var rune, out var used) != OperationStatus.Done || rune == Rune.ReplacementChar ||
                Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
                    or UnicodeCategory.ParagraphSeparator)
                return false;
            index += used;
        }
        return true;
    }

    private static bool IsCommentString(ReadOnlySpan<char> text)
    {
        var count = 0;
        foreach (var rune in text.EnumerateRunes())
            if (++count > 8 || Rune.IsLetterOrDigit(rune) || Rune.IsWhiteSpace(rune)) return false;
        return count > 0;
    }
}
