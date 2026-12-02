using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Treesi.Desktop.Tests;

internal static class ModalTestActions
{
    public static void ItemAction(Window window, string listName)
    {
        using (window.CaptureRenderedFrame()) { }
        var list = window.FindControl<ListBox>(listName)!;
        var button = list.ContainerFromIndex(list.SelectedIndex)!.GetVisualDescendants().OfType<Button>().Single(item => item.Classes.Contains("item-actions"));
        button.Flyout!.ShowAt(button);
        Dispatcher.UIThread.RunJobs();
        ((MenuFlyout)button.Flyout).Items.OfType<MenuItem>().Single().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        button.Flyout.Hide();
    }
    public static void Dismiss(Window window)
    {
        using (window.CaptureRenderedFrame()) { }
        var outside = new Point(window.ClientSize.Width - 2, window.ClientSize.Height - 2);
        window.MouseMove(outside); window.MouseDown(outside, MouseButton.Left); window.MouseUp(outside, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }
}
