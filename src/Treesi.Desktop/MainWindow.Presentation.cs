using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace Treesi.Desktop;

public sealed partial class MainWindow
{
    private bool _filesPanelVisible = true;
    private bool _focusMode;
    private double? _preferredSidebarWidth;
    private bool _applyingPresentation, _sidebarSyncQueued;

    private void InitializePresentation()
    {
        Required<Button>("ToggleFilesButton").Click += (_, _) => ToggleFilesPanel();
        Required<Button>("FocusWorkspaceButton").Click += (_, _) => SetFocusMode(!_focusMode);
        SizeChanged += (_, _) => ApplyPresentation();
        foreach (var (gridName, gripName) in new[] { ("WorkspaceColumns", "FilesSeparator"), ("GraphColumns", "GraphSeparator") })
        {
            var grid = Required<Grid>(gridName);
            grid.ColumnDefinitions[0].PropertyChanged += (_, args) =>
            {
                if (_applyingPresentation || args.Property != ColumnDefinition.WidthProperty || !grid.ColumnDefinitions[0].Width.IsAbsolute) return;
                _preferredSidebarWidth = grid.ColumnDefinitions[0].Width.Value;
                if (_sidebarSyncQueued) return;
                _sidebarSyncQueued = true;
                Dispatcher.UIThread.Post(() => { _sidebarSyncQueued = false; if (!_closed) ApplyPresentation(); }, DispatcherPriority.Render);
            };
            var grip = Required<GridSplitter>(gripName);
            grip.DoubleTapped += (_, args) => { _preferredSidebarWidth = null; ApplyPresentation(); args.Handled = true; };
            grip.KeyDown += (_, args) =>
            {
                if (args.Key is not (Key.Home or Key.End)) return;
                _preferredSidebarWidth = args.Key == Key.Home ? 180 : MaximumSidebarWidth;
                ApplyPresentation(); args.Handled = true;
            };
        }
        ApplyPresentation();
    }

    private void ToggleFilesPanel()
    {
        if (_focusMode)
        {
            _focusMode = false;
            _filesPanelVisible = true;
        }
        else _filesPanelVisible = !_filesPanelVisible;
        ApplyPresentation();
    }

    private void SetFocusMode(bool enabled)
    {
        _focusMode = enabled;
        ApplyPresentation();
    }

    private void ApplyPresentation()
    {
        if (_applyingPresentation) return;
        _applyingPresentation = true;
        try { ApplyPresentationCore(); }
        finally { _applyingPresentation = false; }
    }

    private double MaximumSidebarWidth => Math.Min(420, (ClientSize.Width > 0 ? ClientSize.Width : Width) * .38);

    private void ApplyPresentationCore()
    {
        var panel = Required<Control>("FilesPanel");
        var header = Required<Control>("WorkspaceHeader");
        var moveFocus = (_focusMode && header.IsKeyboardFocusWithin)
            || ((!_filesPanelVisible || _focusMode) && (panel.IsKeyboardFocusWithin || _graphVisible && Required<Control>("GraphSidebar").IsKeyboardFocusWithin));
        var visible = _filesPanelVisible && !_focusMode;
        panel.IsVisible = visible;
        Required<Control>("FilesSeparator").IsVisible = visible;
        var columns = Required<Grid>("WorkspaceColumns").ColumnDefinitions;
        var sidebarWidth = Math.Clamp(_preferredSidebarWidth ?? ((ClientSize.Width > 0 ? ClientSize.Width : Width) < 1000 ? 180 : 210), 180, MaximumSidebarWidth);
        columns[0].MinWidth = visible ? 180 : 0; columns[0].MaxWidth = visible ? MaximumSidebarWidth : 0;
        columns[0].Width = new GridLength(visible ? sidebarWidth : 0);
        columns[1].Width = new GridLength(visible ? 1 : 0);
        columns[2].Width = new GridLength(1, GridUnitType.Star);
        Required<Grid>("RepositoryTabBar").ColumnDefinitions[0].Width = new GridLength(sidebarWidth);
        Required<Grid>("WorkspaceHeader").ColumnDefinitions[0].Width = new GridLength(sidebarWidth);
        var graphColumns = Required<Grid>("GraphColumns").ColumnDefinitions;
        graphColumns[0].MinWidth = visible ? 180 : 0; graphColumns[0].MaxWidth = visible ? MaximumSidebarWidth : 0;
        graphColumns[0].Width = new GridLength(visible ? sidebarWidth : 0); graphColumns[1].Width = new GridLength(visible ? 1 : 0);
        graphColumns[2].Width = new GridLength(1, GridUnitType.Star);
        Required<Control>("GraphSidebar").IsVisible = visible;
        Required<Control>("GraphSeparator").IsVisible = visible;
        header.IsVisible = !_focusMode;
        var focusButton = Required<Button>("FocusWorkspaceButton");
        focusButton.Content = _focusMode ? "Exit focus" : "Focus";
        AutomationProperties.SetName(focusButton, _focusMode ? "Exit focus mode" : "Enter focus mode");
        AutomationProperties.SetName(Required<Button>("ToggleFilesButton"), visible ? "Hide file panel" : "Show file panel");
        if (moveFocus)
        {
            if (_graphVisible) ListRegion(Required<ListBox>("GraphCommits"), Required<TextBox>("GraphStartInput")).Focus();
            else if (!ActiveEditor.TextArea.Focus()) Required<Button>("ToggleFilesButton").Focus();
        }
    }
}
