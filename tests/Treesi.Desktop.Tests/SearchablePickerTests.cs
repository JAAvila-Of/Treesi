using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JAAvila.FluentOperations;
using NUnit.Framework;

namespace Treesi.Desktop.Tests;

[TestFixture]
public sealed class SearchablePickerTests
{
    private static void Frame(TopLevel window) { Dispatcher.UIThread.RunJobs(); using var frame = window.CaptureRenderedFrame(); }
    private static (Popup popup, TopLevel root, TextBox search, ListBox list) Open(Window window, SearchablePicker picker)
    {
        picker.IsDropDownOpen = true; Frame(window);
        var popup = picker.GetVisualDescendants().OfType<Popup>().Single();
        var root = TopLevel.GetTopLevel(popup.Child!)!; Frame(root);
        return (popup, root, popup.Child!.GetVisualDescendants().OfType<TextBox>().Single(), popup.Child!.GetVisualDescendants().OfType<ListBox>().Single());
    }
    private static void Press(TopLevel root, Key key)
    {
        root.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
        root.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null); Frame(root);
    }

    [AvaloniaTest, TestCase("light"), TestCase("dark")]
    public void PointerSelectionCommitsClosesAndReopensWithoutAFilter(string theme)
    {
        var picker = new SearchablePicker { ItemsSource = new[] { "Branches", "Tags", "Commits" }, SelectedIndex = 0, Width = 240 };
        var window = new Window { Content = picker, Width = 800, Height = 500, RequestedThemeVariant = theme == "light" ? Avalonia.Styling.ThemeVariant.Light : Avalonia.Styling.ThemeVariant.Dark };
        try
        {
            window.Show(); Frame(window);
            var (popup, root, search, list) = Open(window, picker);
            search.Text = "tag"; Frame(root);
            picker.Text.Test().Be("Branches"); list.Items.Count.Test().Be(1);
            var row = (ListBoxItem)list.ContainerFromIndex(0)!;
            row.Bounds.Height.Test().BeLessThanOrEqualTo(30d);
            var point = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), root)!.Value;
            root.MouseDown(point, MouseButton.Left); root.MouseUp(point, MouseButton.Left); Frame(window);
            picker.Text.Test().Be("Tags"); picker.SelectedIndex.Test().Be(1); picker.IsDropDownOpen.Test().BeFalse();
            Dispatcher.UIThread.RunJobs(); picker.IsDropDownOpen.Test().BeFalse();
            var reopened = Open(window, picker);
            reopened.search.Text.Test().Be(""); reopened.list.Items.Count.Test().Be(3);
            if (Environment.GetEnvironmentVariable("TREESI_RENDER_OUTPUT") is { Length: > 0 } output)
            {
                Directory.CreateDirectory(output); using var image = reopened.root.CaptureRenderedFrame();
                image!.Save(Path.Combine(output, "picker-" + theme + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            }
            Press(reopened.root, Key.Escape); picker.IsDropDownOpen.Test().BeFalse(); picker.Text.Test().Be("Tags");
            reopened = Open(window, picker); reopened.search.Text = "discard"; Frame(reopened.root);
            reopened.root.MouseDown(new Point(4, 4), MouseButton.Left); reopened.root.MouseUp(new Point(4, 4), MouseButton.Left); Frame(window);
            picker.IsDropDownOpen.Test().BeFalse(); picker.Text.Test().Be("Tags");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void LongestOffscreenChoiceDeterminesWidthAndOnlyTheListScrolls()
    {
        var items = Enumerable.Range(0, 80).Select(i => i == 79 ? "feature/a-long-branch-name-only-at-the-end-of-the-list" : "branch/" + i).ToArray();
        var picker = new SearchablePicker { ItemsSource = items, SelectedIndex = 0, Width = 180 };
        var window = new Window { Content = picker, Width = 800, Height = 500 };
        try
        {
            window.Show(); Frame(window); var (popup, root, search, list) = Open(window, picker);
            var width = popup.Child!.Bounds.Width; width.Test().BeGreaterThan(330d);
            var top = search.TranslatePoint(default, root)!.Value;
            list.ScrollIntoView(items[79]); Frame(root);
            popup.Child.Bounds.Width.Test().Be(width); search.TranslatePoint(default, root)!.Value.Test().Be(top);
            search.Text = "branch/1"; Frame(root); popup.Child.Bounds.Width.Test().Be(width);
            search.Text = "no-such-branch"; Frame(root); popup.Child.Bounds.Width.Test().Be(width); list.Items.Count.Test().Be(0);
            picker.Text.Test().Be("branch/0"); Press(root, Key.Escape); picker.Text.Test().Be("branch/0");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void KeyboardAndAutomationKeepQuerySeparateAndAcceptExplicitRevisionText()
    {
        var picker = new SearchablePicker { ItemsSource = new[] { "HEAD", "main" }, Text = "HEAD", AllowCustomText = true, Width = 240 };
        var window = new Window { Content = picker, Width = 800, Height = 500 };
        try
        {
            window.Show(); Frame(window);
            var peer = ControlAutomationPeer.CreatePeerForElement(picker)!;
            peer.GetAutomationControlType().Test().Be(AutomationControlType.ComboBox);
            var provider = (IExpandCollapseProvider)peer; provider.Expand(); Frame(window);
            var opened = Open(window, picker); opened.search.Text = "main"; Frame(opened.root); Press(opened.root, Key.Down); Press(opened.root, Key.Enter);
            picker.Text.Test().Be("main"); picker.IsDropDownOpen.Test().BeFalse();
            opened = Open(window, picker); opened.search.Text = "HEAD~17"; Frame(opened.root); Press(opened.root, Key.Enter);
            picker.Text.Test().Be("HEAD~17"); picker.IsDropDownOpen.Test().BeFalse();
            ((IValueProvider)peer).Value.Test().Be("HEAD~17");
            opened = Open(window, picker); opened.search.Text = "discard this"; Frame(opened.root); Press(opened.root, Key.Escape);
            picker.Text.Test().Be("HEAD~17"); provider.Expand(); Frame(window); provider.Collapse(); Frame(window); picker.IsDropDownOpen.Test().BeFalse();
        }
        finally { window.Close(); }
    }
}
