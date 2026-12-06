using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.VisualTree;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Desktop.Appearance;
using Treesi.Domain;

namespace Treesi.Desktop.Tests;

[TestFixture]
public sealed class VisualAlignmentTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "alignment", "treesi");

    [AvaloniaTest, TestCase("light"), TestCase("dark")]
    public async Task PaintedGlyphsAndTabTitleAreOpticallyCentered(string theme)
    {
        var window = new MainWindow(new Inspector(), null, new ThemeController(Avalonia.Application.Current!, new Preferences(theme)));
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            window.FindControl<CheckBox>("ReduceMotionToggle")!.IsChecked = true;
            using (window.CaptureRenderedFrame()) { }
            var modeButtons = new[] { "RecentChangesButton", "GraphViewButton", "CompareRevisionsButton", "BrowseFilesViewButton" }
                .Select(name => window.FindControl<Button>(name)!).ToArray();
            var graph = modeButtons[1];
            foreach (var button in modeButtons)
            {
                button.Classes.Contains("view-mode").Test().BeTrue();
                button.Bounds.Size.Test().Be(graph.Bounds.Size);
                (((StackPanel)button.Content!).Children.Single() is Image).Test().BeTrue();
                button.Classes.Set("active-mode", false);
            }
            foreach (var button in modeButtons)
            {
                button.Background.Test().Be(graph.Background);
                button.BorderBrush.Test().Be(graph.BorderBrush);
                button.Classes.Set("active-mode", true);
                button.Background.Test().Be(window.FindResource(window.ActualThemeVariant, "Accent.Soft"));
                button.Classes.Set("active-mode", false);
            }
            foreach (var name in modeButtons.Select(button => button.Name!).Append("SettingsButton"))
            {
                var button = window.FindControl<Button>(name)!; button.IsEnabled = true; button.Foreground = Brushes.Magenta;
                var ink = InkBounds(window, button);
                var origin = button.TranslatePoint(default, window)!.Value;
                TestContext.WriteLine($"{name}: ink offset {ink.Center.X - origin.X - button.Bounds.Width / 2:0.00}, {ink.Center.Y - origin.Y - button.Bounds.Height / 2:0.00}");
                (Math.Abs(ink.Center.X - origin.X - button.Bounds.Width / 2) <= .75).Test().BeTrue();
                (Math.Abs(ink.Center.Y - origin.Y - button.Bounds.Height / 2) <= .75).Test().BeTrue();
            }
            // Vector icons in icon buttons sit at the optical centre of the button, both ways.
            window.FindControl<Button>("SearchEverywhereButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            using (window.CaptureRenderedFrame()) { }
            foreach (var name in new[] { "SearchEverywhereButton", "SearchPreviewToggle" })
            {
                var button = window.FindControl<Control>(name)!;
                var icon = button.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().First();
                icon.Stroke = Brushes.Magenta;
                var ink = InkBounds(window, button);
                var origin = button.TranslatePoint(default, window)!.Value;
                TestContext.WriteLine($"{name}: ink offset {ink.Center.X - origin.X - button.Bounds.Width / 2:0.00}, {ink.Center.Y - origin.Y - button.Bounds.Height / 2:0.00}");
                (Math.Abs(ink.Center.X - origin.X - button.Bounds.Width / 2) <= .75).Test().BeTrue();
                (Math.Abs(ink.Center.Y - origin.Y - button.Bounds.Height / 2) <= .75).Test().BeTrue();
            }
            window.FindControl<Border>("SearchEverywherePanel")!.IsVisible = false;
            var tab = window.FindControl<TabStrip>("RepositoryTabs")!.ContainerFromIndex(0)!;
            var title = tab.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == "treesi");
            var avatar = tab.GetVisualDescendants().OfType<Border>().Single(border => border.Width == 20 && border.Child is TextBlock);
            title.Foreground = Brushes.Magenta;
            var titleInk = InkBounds(window, title); var avatarOrigin = avatar.TranslatePoint(default, window)!.Value;
            TestContext.WriteLine($"Tab title: ink offset {titleInk.Center.Y - avatarOrigin.Y - avatar.Bounds.Height / 2:0.00}");
            // Outside Windows the system fonts differ (no bundled UI font), so the Segoe-tuned padding leaves the title ink up to 2.5 px off.
            (Math.Abs(titleInk.Center.Y - avatarOrigin.Y - avatar.Bounds.Height / 2) <= (OperatingSystem.IsWindows() ? .75 : 3)).Test().BeTrue();
            // The temporary-tab ghost is about as wide as it is tall and sits on the avatar's centre line.
            var ghost = tab.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Single(path => ReferenceEquals(path.Data, ReviewGlyphs.Ghost));
            ghost.IsEffectivelyVisible.Test().BeTrue();
            ghost.Stroke = Brushes.Magenta;
            var ghostInk = InkBounds(window, ghost);
            TestContext.WriteLine($"Ghost: ink {ghostInk.Width:0.00} x {ghostInk.Height:0.00}, offset {ghostInk.Center.Y - avatarOrigin.Y - avatar.Bounds.Height / 2:0.00}");
            (ghostInk.Width >= ghostInk.Height * .95).Test().BeTrue();
            (Math.Abs(ghostInk.Center.Y - avatarOrigin.Y - avatar.Bounds.Height / 2) <= .75).Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest, TestCase("review-glyph"), TestCase("graph-reference-glyph"), TestCase("graph-badge-icon")]
    public void WideAndTallGlyphsAreCentredInTheirCell(string glyphClass)
    {
        // A glyph that is not square must not hug the top or left edge of its box.
        var cells = new[] { ReviewGlyphs.Commit, ReviewGlyphs.Remote, ReviewGlyphs.Eye, ReviewGlyphs.Preview }.Select(geometry =>
        {
            var path = new Avalonia.Controls.Shapes.Path { Data = geometry, Stroke = Brushes.Magenta, Classes = { glyphClass } };
            if (glyphClass == "graph-badge-icon") { path.MaxWidth = 12; path.MaxHeight = 12; }
            return new Border { Width = 28, Height = 28, Child = path };
        }).ToArray();
        var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Margin = new Thickness(10) };
        foreach (var cell in cells) row.Children.Add(cell);
        var window = new Window { Width = 220, Height = 60, Content = row, Background = Brushes.White };
        try
        {
            window.Show();
            using (window.CaptureRenderedFrame()) { }
            foreach (var cell in cells)
            {
                var ink = InkBounds(window, cell);
                var origin = cell.TranslatePoint(default, window)!.Value;
                TestContext.WriteLine($"{glyphClass}: ink offset {ink.Center.X - origin.X - 14:0.00}, {ink.Center.Y - origin.Y - 14:0.00}");
                (Math.Abs(ink.Center.X - origin.X - 14) <= .75).Test().BeTrue();
                (Math.Abs(ink.Center.Y - origin.Y - 14) <= .75).Test().BeTrue();
            }
        }
        finally { window.Close(); }
    }

    internal static Rect InkBounds(Window window, Control region)
    {
        using var frame = window.CaptureRenderedFrame(); using var pixels = frame!.Lock();
        (pixels.Format == PixelFormat.Bgra8888 || pixels.Format == PixelFormat.Rgba8888).Test().BeTrue();
        var scaleX = frame.PixelSize.Width / window.ClientSize.Width; var scaleY = frame.PixelSize.Height / window.ClientSize.Height;
        var point = region.TranslatePoint(default, window)!.Value;
        var minX = int.MaxValue; var minY = int.MaxValue; var maxX = -1; var maxY = -1;
        for (var y = Math.Max(0, (int)Math.Floor(point.Y * scaleY)); y < Math.Min(frame.PixelSize.Height, Math.Ceiling((point.Y + region.Bounds.Height) * scaleY)); y++)
            for (var x = Math.Max(0, (int)Math.Floor(point.X * scaleX)); x < Math.Min(frame.PixelSize.Width, Math.Ceiling((point.X + region.Bounds.Width) * scaleX)); x++)
            {
                var address = pixels.Address + y * pixels.RowBytes + x * 4;
                var first = System.Runtime.InteropServices.Marshal.ReadByte(address); var green = System.Runtime.InteropServices.Marshal.ReadByte(address + 1); var third = System.Runtime.InteropServices.Marshal.ReadByte(address + 2);
                if (first < 150 || third < 150 || green > 100) continue;
                minX = Math.Min(minX, x); minY = Math.Min(minY, y); maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y);
            }
        (maxX >= minX && maxY >= minY).Test().BeTrue();
        return new(minX / scaleX, minY / scaleY, (maxX - minX + 1) / scaleX, (maxY - minY + 1) / scaleY);
    }

    private sealed class Preferences(string theme) : IThemePreferenceStore { public string? Load() => theme; public bool Save(string value) => true; }
    private sealed class Inspector : IInspectionService
    {
        public Task<RepositorySnapshot> InspectAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(new RepositorySnapshot(Root, null, []));
        public Task<FileDiff> DiffAsync(string repository, string path, Comparison comparison, CancellationToken cancellationToken = default, DiffOptions? options = null) => Task.FromResult(new FileDiff(path, comparison, "", false, []));
    }
}
