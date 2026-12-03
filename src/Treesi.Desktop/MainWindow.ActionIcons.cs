using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Controls.Shapes;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Treesi.Desktop;

public sealed partial class MainWindow
{
    private void InitializeActionIcons()
    {
        const string folder = "M3,3 H6 Q7,3 8,4 L9,5 H13 Q15,5 15,7 V12 Q15,14 13,14 H3 Q1,14 1,12 V5 Q1,3 3,3 Z M1,7 H15";
        const string file = "M5,1 H9 L13,5 V13 Q13,15 11,15 H5 Q3,15 3,13 V3 Q3,1 5,1 Z M9,1 V4 Q9,5 10,5 H13";
        const string plus = "M8,2 L8,14 M2,8 L14,8";
        const string open = "M2,3 L7,3 M2,3 L2,14 L13,14 L13,9 M7,8 L14,1 M9,1 L14,1 L14,6";
        const string settings = "M8,1 L10,3 L13,3 L13,6 L15,8 L13,10 L13,13 L10,13 L8,15 L6,13 L3,13 L3,10 L1,8 L3,6 L3,3 L6,3 Z M10.5,8 A2.5,2.5 0 1 1 5.5,8 A2.5,2.5 0 1 1 10.5,8";
        const string history = "M2,5 A6,6 0 1 1 2,11 M1,1 L1,6 L6,6 M8,4 L8,8 L11,10";
        const string branches = "M4,4 L4,12 M4,8 C4,5 12,10 12,4 M6,2 A2,2 0 1 1 2,2 A2,2 0 1 1 6,2 M6,14 A2,2 0 1 1 2,14 A2,2 0 1 1 6,14 M14,2 A2,2 0 1 1 10,2 A2,2 0 1 1 14,2";
        const string graph = "M4,4 V12 M12,4 V6 Q12,9 8,9 H4 M6,2 A2,2 0 1 1 2,2 A2,2 0 1 1 6,2 M6,14 A2,2 0 1 1 2,14 A2,2 0 1 1 6,14 M14,2 A2,2 0 1 1 10,2 A2,2 0 1 1 14,2";
        const string worktree = "M2,11 H14 V14 H2 Z M4,11 V3 H12 V11 M6,6 H10 M6,8 H10";
        const string compare = "M3,2 H6 V14 H3 Q1,14 1,12 V4 Q1,2 3,2 Z M10,2 H13 Q15,2 15,4 V12 Q15,14 13,14 H10 Z M3,6 H4 M12,9 H13 M12.5,8.5 V9.5";
        foreach (var (name, data, iconOnly) in new (string, string, bool)[]
        {
            ("SettingsButton", settings, true), ("WorktreesButton", worktree, true), ("NewWorktreeButton", plus, false),
            ("RecentChangesButton", "M1,8 H4 L6,2 L10,14 L12,8 H15", true),
            ("RecentRefreshButton", history, true),
            ("OpenFolderButton", folder, false), ("OpenFileButton", file, false), ("ResumeWorkspaceButton", open, false),
            ("NewWorkspaceGroupButton", plus, false), ("DiscoverWorktreesButton", branches, false), ("OpenWorkspaceRepositoryButton", open, false),
            ("AddCurrentWorkspaceRepositoryButton", plus, false), ("AddWorkspaceRepositoryButton", folder, false), ("ReplaceWorkspaceRepositoryButton", folder, false),
            ("CreateFirstWorkspaceButton", plus, false), ("RefreshWorktreesButton", history, false), ("OpenWorktreeButton", open, false),
            ("BrowseFilesViewButton", folder, true), ("GraphViewButton", graph, true), ("HistoryButton", history, false), ("CompareRevisionsButton", compare, true)
        })
        {
            var button = Required<Button>(name);
            var label = button.Content?.ToString() ?? name;
            if (string.IsNullOrEmpty(AutomationProperties.GetName(button))) AutomationProperties.SetName(button, label);
            var icon = new Image { Source = CreateActionGlyph(Geometry.Parse(data), button.GetObservable(Button.ForegroundProperty)), Width = 14, Height = 14, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            var content = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            content.Children.Add(icon);
            if (!iconOnly) content.Children.Add(new TextBlock { Text = label.TrimStart('+', ' '), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
            else { ToolTip.SetTip(button, ToolTip.GetTip(button) ?? label); button.MinWidth = 30; }
            button.Content = content;
        }
    }

    private static DrawingImage CreateActionGlyph(Geometry geometry, IObservable<IBrush?> foreground)
    {
        var pen = new Pen { Thickness = 1.5, LineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        pen.Bind(Pen.BrushProperty, foreground);
        // Drawing bounds include the stroke, so asymmetric paths remain visually centered.
        return new DrawingImage(new GeometryDrawing { Geometry = geometry, Pen = pen });
    }

    private void RevealActionMenu(object? sender, EventArgs args)
    {
        if (sender is not MenuFlyout menu) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (menu.IsOpen && menu.Items.OfType<MenuItem>().FirstOrDefault()?.FindAncestorOfType<MenuFlyoutPresenter>() is { } presenter)
            {
                presenter.RenderTransformOrigin = new RelativePoint(.5, 0, RelativeUnit.Relative);
                _motion.Reveal(presenter);
                EventHandler? closed = null;
                closed = (_, _) => { _motion.Stop(presenter); menu.Closed -= closed; };
                menu.Closed += closed;
            }
        }, DispatcherPriority.Loaded);
    }
}
