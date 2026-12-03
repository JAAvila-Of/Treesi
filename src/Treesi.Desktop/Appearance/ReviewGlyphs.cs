using Avalonia.Media;

namespace Treesi.Desktop.Appearance;

public static class ReviewGlyphs
{
    public static Geometry Branch { get; } = Geometry.Parse("M5,6 V10 M5,9 C5,6 12,10 12,6 M7,4 A2,2 0 1 1 3,4 A2,2 0 1 1 7,4 M7,12 A2,2 0 1 1 3,12 A2,2 0 1 1 7,12 M14,4 A2,2 0 1 1 10,4 A2,2 0 1 1 14,4");
    /// <summary>A commit: a node on a line.</summary>
    public static Geometry Commit { get; } = Geometry.Parse("M8,1 V5 M8,11 V15 M11,8 A3,3 0 1 1 5,8 A3,3 0 1 1 11,8 Z");
    /// <summary>A panel split below, for showing or hiding a preview.</summary>
    public static Geometry Preview { get; } = Geometry.Parse("M2,3 H14 V13 H2 Z M2,9 H14");
    public static Geometry Worktree { get; } = Geometry.Parse("M2,11 H14 V14 H2 Z M4,11 V3 H12 V11 M6,6 H10 M6,8 H10");
    public static Geometry Folder { get; } = Geometry.Parse("M2,4 H6 L8,6 H14 V13 H2 Z M2,7 H14");
    public static Geometry FolderWrite { get; } = Geometry.Parse("M2,4 H6 L8,6 H14 V13 H2 Z M5,10 H11 M9,8 L11,10 L9,12");
    public static Geometry Eye { get; } = Geometry.Parse("M1,8 C4,3 12,3 15,8 C12,13 4,13 1,8 Z M10,8 A2,2 0 1 1 6,8 A2,2 0 1 1 10,8");
    public static Geometry Code { get; } = Geometry.Parse("M5,4 L1,8 L5,12 M11,4 L15,8 L11,12 M9,3 L7,13");
    public static Geometry Document { get; } = Geometry.Parse("M4,2 H9 L13,6 V14 H4 Z M9,2 V6 H13 M6,9 H11 M6,11 H10");
    public static Geometry Data { get; } = Geometry.Parse("M5,2 C2,2 4,7 1,8 C4,9 2,14 5,14 M11,2 C14,2 12,7 15,8 C12,9 14,14 11,14 M7,8 H9");
    public static Geometry Image { get; } = Geometry.Parse("M2,3 H14 V13 H2 Z M2,11 L6,7 L9,10 L11,8 L14,11 M10,6 H11");
    public static Geometry Terminal { get; } = Geometry.Parse("M1,3 H15 V13 H1 Z M4,6 L7,8 L4,10 M9,10 H12");
    public static Geometry Search { get; } = Geometry.Parse("M11,7 A4,4 0 1 1 3,7 A4,4 0 1 1 11,7 M10,10 L14,14");
    public static Geometry Tree { get; } = Geometry.Parse("M3,3 V13 H6 M3,8 H6 M8,3 H14 M8,8 H14 M8,13 H14");
    public static Geometry List { get; } = Geometry.Parse("M2,4 H3 M2,8 H3 M2,12 H3 M6,4 H14 M6,8 H14 M6,12 H14");
    /// <summary>Wrap lines: a long line that turns back under itself onto the next row.</summary>
    public static Geometry WrapLines { get; } = Geometry.Parse("M2,4 H14 M2,8 H12 A2,2 0 0 1 12,12 H8 M10,10 L8,12 L10,14 M2,12 H5");
    public static Geometry Check { get; } = Geometry.Parse("M3,8 L6,11 L13,4");
    public static Geometry ArrowUp { get; } = Geometry.Parse("M8,13.5 V2.5 M3.5,7 L8,2.5 L12.5,7");
    public static Geometry ArrowDown { get; } = Geometry.Parse("M8,2.5 V13.5 M3.5,9 L8,13.5 L12.5,9");
    /// <summary>Take toward the right: a double chevron, the current side's arrow into the result.</summary>
    public static Geometry TakeRight { get; } = Geometry.Parse("M2.5,3.5 L7,8 L2.5,12.5 M8.5,3.5 L13,8 L8.5,12.5");
    /// <summary>Take toward the left: a double chevron, the incoming side's arrow into the result.</summary>
    public static Geometry TakeLeft { get; } = Geometry.Parse("M13.5,3.5 L9,8 L13.5,12.5 M7.5,3.5 L3,8 L7.5,12.5");
    /// <summary>Take from both sides: two chevrons meeting in the middle.</summary>
    public static Geometry TakeBoth { get; } = Geometry.Parse("M2.5,3.5 L6.5,8 L2.5,12.5 M13.5,3.5 L9.5,8 L13.5,12.5");
    /// <summary>Resolve automatically: a hollow wand with a band near its tip and two four-pointed sparkles.</summary>
    public static Geometry Wand { get; } = Geometry.Parse("M1.69,11.69 L10.69,2.69 L12.81,4.81 L3.81,13.81 Z M8.99,4.39 L11.11,6.51 M3.6,2.1 Q3.94,3.46 5.3,3.8 Q3.94,4.14 3.6,5.5 Q3.26,4.14 1.9,3.8 Q3.26,3.46 3.6,2.1 Z M12.4,9.5 Q12.82,11.18 14.5,11.6 Q12.82,12.02 12.4,13.7 Q11.98,12.02 10.3,11.6 Q11.98,11.18 12.4,9.5 Z");
    /// <summary>Resolved automatically: one four-pointed sparkle, the wand's mark on a conflict it merged.</summary>
    public static Geometry Sparkle { get; } = Geometry.Parse("M8,2 Q9.2,6.8 14,8 Q9.2,9.2 8,14 Q6.8,9.2 2,8 Q6.8,6.8 8,2 Z");
    /// <summary>More actions: three small round dots.</summary>
    public static Geometry More { get; } = Geometry.Parse("M4.2,8 A1.2,1.2 0 1 1 1.8,8 A1.2,1.2 0 1 1 4.2,8 Z M9.2,8 A1.2,1.2 0 1 1 6.8,8 A1.2,1.2 0 1 1 9.2,8 Z M14.2,8 A1.2,1.2 0 1 1 11.8,8 A1.2,1.2 0 1 1 14.2,8 Z");
    public static Geometry Close { get; } = Geometry.Parse("M4,4 L12,12 M12,4 L4,12");
    public static Geometry Chevron { get; } = Geometry.Parse("M4,6 L8,10 L12,6");
    /// <summary>Needs attention: a rounded warning triangle with an exclamation mark.</summary>
    public static Geometry Attention { get; } = Geometry.Parse("M8,2 L14.5,13.5 H1.5 Z M8,6.5 V9.5 M8,11.5 V11.6");
    /// <summary>Details: a circle with a lowercase i.</summary>
    public static Geometry Info { get; } = Geometry.Parse("M14,8 A6,6 0 1 1 2,8 A6,6 0 1 1 14,8 Z M8,7.25 V11 M8,4.9 V5");
    public static Geometry References { get; } = Geometry.Parse("M8,2 L14,5 L8,8 L2,5 Z M2,8 L8,11 L14,8 M2,11 L8,14 L14,11");
    public static Geometry Head { get; } = Geometry.Parse("M13.5,8 A5.5,5.5 0 1 1 2.5,8 A5.5,5.5 0 1 1 13.5,8 Z M10,8 A2,2 0 1 1 6,8 A2,2 0 1 1 10,8 Z");
    public static Geometry Remote { get; } = Geometry.Parse("M4.5,12.5 C1.5,12.5 1.5,8 4.5,8 C4.5,4 10.5,3.5 11,7.5 C14.5,7.5 14.5,12.5 11.5,12.5 Z");
    public static Geometry Tag { get; } = Geometry.Parse("M2,2.5 H7.5 L13.5,8.5 L8.5,13.5 L2,7 Z M5.5,5.25 A0.75,0.75 0 1 1 4,5.25 A0.75,0.75 0 1 1 5.5,5.25 Z");
    /// <summary>Temporary repository: a rounded ghost with round eyes.</summary>
    public static Geometry Ghost { get; } = Geometry.Parse("M2,14.5 V7.5 C2,0.5 14,0.5 14,7.5 V14.5 L11,12.5 L8,14.5 L5,12.5 Z M6.85,7.4 A1.05,1.05 0 1 1 4.75,7.4 A1.05,1.05 0 1 1 6.85,7.4 Z M11.25,7.4 A1.05,1.05 0 1 1 9.15,7.4 A1.05,1.05 0 1 1 11.25,7.4 Z");

    /// <summary>Icon for a reference kind: head, branch, remote, tag or the all-references scope.</summary>
    public static Geometry ForReference(string kind) => kind switch
    {
        "all" => References,
        "head" => Head,
        "remote" => Remote,
        "tag" => Tag,
        _ => Branch
    };
}
