using AvaloniaEdit.Rendering;

namespace Treesi.Desktop;

/// <summary>Vertical placement of document rows, measured in pixels so wrapped rows can differ in height.</summary>
internal interface IRowGeometry
{
    int LineCount { get; }
    double DefaultHeight { get; }

    /// <summary>
    /// Top of a row. Rows before the first extend upward and rows past the last extend downward by the default
    /// height, so <c>Top(LineCount + 1)</c> is the document bottom.
    /// </summary>
    double Top(int row);

    /// <summary>The row, from 1 to <see cref="LineCount"/>, that holds the vertical position.</summary>
    int RowAt(double y);
}

/// <summary>Row placement read from the editor's height tree, never from a whole-document layout.</summary>
internal static class VisualRows
{
    public static double Top(TextView view, int row)
    {
        var lines = view.Document?.LineCount ?? 0;
        if (row < 1) return (row - 1) * view.DefaultLineHeight;
        return row <= lines
            ? view.GetVisualTopByDocumentLine(row)
            : view.DocumentHeight + (row - lines - 1) * view.DefaultLineHeight;
    }

    public static double Bottom(TextView view, int row) => Top(view, row + 1);

    public static IRowGeometry Geometry(TextView view) => new TextViewRows(view);

    private sealed class TextViewRows(TextView view) : IRowGeometry
    {
        public int LineCount => view.Document?.LineCount ?? 0;
        public double DefaultHeight => view.DefaultLineHeight;
        public double Top(int row) => VisualRows.Top(view, row);
        public int RowAt(double y) => view.GetDocumentLineByVisualTop(Math.Max(0, y))?.LineNumber ?? 1;
    }
}
