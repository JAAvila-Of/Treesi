using Treesi.Domain;

namespace Treesi.Desktop;

/// <summary>How a comparison colours its changes.</summary>
public enum DiffColorScheme
{
    /// <summary>Removed lines red and added lines green, the way most tools read a comparison.</summary>
    Classic,

    /// <summary>
    /// Each run of changes takes its block's colour: replaced lines blue on both sides, new lines green, removed lines
    /// grey. Used while reviewing a conflict, where the two sides are versions to choose between rather than old and new.
    /// </summary>
    Blocks
}

/// <summary>
/// The colour family of a changed row, an insertion rule or an overview mark. <see cref="Conflict"/> and
/// <see cref="Change"/> are the merge editor's unresolved conflicts and one-sided changes.
/// </summary>
public enum DiffTone { Added, Removed, Modified, Deleted, Conflict, Change, Warning }

/// <summary>Chooses the tone of each change for a colour scheme and names the theme resources of every tone.</summary>
public static class DiffColors
{
    /// <summary>The tone of a row, or null for unchanged rows.</summary>
    /// <param name="block">The block kind of the run the row belongs to, if any.</param>
    public static DiffTone? Row(DiffColorScheme scheme, DiffBlockKind? block, DiffLineKind? line)
    {
        if (scheme == DiffColorScheme.Blocks && block is { } kind) return Block(kind);
        return line switch { DiffLineKind.Added => DiffTone.Added, DiffLineKind.Removed => DiffTone.Removed, _ => null };
    }

    /// <summary>
    /// The tone of the rule that marks where the other side has lines this side lacks. In the classic scheme it takes
    /// the colour of the missing lines: green where lines were added, red where they were removed.
    /// </summary>
    public static DiffTone Insertion(DiffColorScheme scheme, DiffBlockKind block) =>
        scheme == DiffColorScheme.Blocks ? Block(block) : block == DiffBlockKind.Added ? DiffTone.Added : DiffTone.Removed;

    /// <summary>The tones of a block's left and right sides.</summary>
    public static (DiffTone Before, DiffTone After) Sides(DiffColorScheme scheme, DiffBlockKind block) =>
        scheme == DiffColorScheme.Blocks ? (Block(block), Block(block)) : block switch
        {
            DiffBlockKind.Added => (DiffTone.Added, DiffTone.Added),
            DiffBlockKind.Deleted => (DiffTone.Removed, DiffTone.Removed),
            _ => (DiffTone.Removed, DiffTone.Added)
        };

    private static DiffTone Block(DiffBlockKind block) => block switch
    {
        DiffBlockKind.Modified => DiffTone.Modified,
        DiffBlockKind.Added => DiffTone.Added,
        _ => DiffTone.Deleted
    };

    public static string Background(DiffTone tone) => tone switch
    {
        DiffTone.Added => "Diff.AddBackground",
        DiffTone.Removed => "Diff.RemoveBackground",
        DiffTone.Modified => "Diff.ModifiedBackground",
        DiffTone.Conflict => "Merge.ConflictBackground",
        DiffTone.Change => "Merge.ChangeBackground",
        DiffTone.Warning => "Status.WarningSoft",
        _ => "Diff.DeletedBackground"
    };

    public static string Marker(DiffTone tone) => tone switch
    {
        DiffTone.Added => "Diff.AddMarker",
        DiffTone.Removed => "Diff.RemoveMarker",
        DiffTone.Modified => "Diff.ModifiedMarker",
        DiffTone.Conflict => "Merge.ConflictMarker",
        DiffTone.Change => "Merge.ChangeMarker",
        DiffTone.Warning => "Status.Warning",
        _ => "Diff.DeletedMarker"
    };

    public static string Text(DiffTone tone) => tone switch
    {
        DiffTone.Added => "Diff.AddText",
        DiffTone.Removed => "Diff.RemoveText",
        DiffTone.Modified or DiffTone.Change => "Diff.ModifiedText",
        DiffTone.Conflict => "Diff.RemoveText",
        _ => "Diff.DeletedText"
    };

    /// <summary>The stronger background for the words that changed inside a line.</summary>
    public static string Inline(DiffTone tone) => tone switch
    {
        DiffTone.Added => "Diff.AddInline",
        DiffTone.Modified or DiffTone.Change => "Diff.ModifiedInline",
        _ => "Diff.RemoveInline"
    };
}
