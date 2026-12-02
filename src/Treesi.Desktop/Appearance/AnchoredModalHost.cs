using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Treesi.Desktop.Appearance;

public sealed class AnchoredModalHost
{
    /// <param name="Centered">Placed near the top centre of the window instead of beside its anchor, like a command palette.</param>
    /// <param name="OwnsTab">The panel uses Tab itself, for example to switch tabs, so the host does not cycle focus with it.</param>
    private sealed record Entry(Border Panel, Func<Control> Anchor, Action Dismiss, double Width, bool Centered, bool OwnsTab);
    private readonly Window _window;
    private readonly Canvas _layer;
    private readonly Border _outside;
    private readonly Action<Control> _reveal;
    private readonly Action<Control>? _stop;
    private readonly List<Entry> _entries = [];
    private Entry? _active;
    private Control? _invoker, _lastButton;
    private bool _changing;
    public Control? Active => _active?.Panel;

    public AnchoredModalHost(Window window, Canvas layer, Border outside, Action<Control> reveal, Action<Control>? stop = null)
    {
        _window = window; _layer = layer; _outside = outside; _reveal = reveal; _stop = stop;
        outside.PointerPressed += (_, args) => { Dismiss(); args.Handled = true; };
        window.AddHandler(InputElement.PointerPressedEvent, (_, args) =>
        {
            if (args.Source is Control source)
                _lastButton = source as Button ?? source.FindAncestorOfType<Button>();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.SizeChanged += (_, _) => Place();
        window.Opened += (_, _) => Place();
        window.AddHandler(InputElement.KeyDownEvent, (_, args) =>
        {
            _lastButton = args.Key is Key.Space or Key.Enter ? window.FocusManager?.GetFocusedElement() as Button : null;
            if (_active is null || _active.OwnsTab || args.Key != Key.Tab || (args.KeyModifiers & ~KeyModifiers.Shift) != 0) return;
            var targets = _active.Panel.GetVisualDescendants().OfType<Control>()
                .Where(control => control.Focusable && control.IsEffectivelyVisible && control.IsEffectivelyEnabled)
                .Where(control => control is not ListBoxItem item || item.IsSelected)
                .Where(control => control is not ListBox list || list.ContainerFromIndex(list.SelectedIndex) is null).ToList();
            if (targets.Count == 0) return;
            var index = targets.FindIndex(control => control.IsFocused);
            if (index < 0) index = targets.FindIndex(control => control.IsKeyboardFocusWithin);
            var step = args.KeyModifiers == KeyModifiers.Shift ? -1 : 1;
            if (index < 0) index = step > 0 ? -1 : 0;
            targets[(index + step + targets.Count) % targets.Count].Focus(NavigationMethod.Tab);
            args.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    public void Register(Border panel, Func<Control> anchor, Action dismiss, bool centered = false, bool ownsTab = false)
    {
        var entry = new Entry(panel, anchor, dismiss, double.IsNaN(panel.Width) ? 460 : panel.Width, centered, ownsTab);
        _entries.Add(entry);
        if (panel.Parent is Panel parent) parent.Children.Remove(panel);
        _layer.Children.Add(panel);
        panel.Margin = default; panel.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        panel.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
        panel.Classes.Add("anchored-modal");
        panel.ClearValue(Border.CornerRadiusProperty); panel.ClearValue(Border.PaddingProperty);
        panel.ClearValue(Border.BackgroundProperty);
        panel.BorderThickness = new Thickness(1);
        panel.ClearValue(Border.BoxShadowProperty);
        panel.ClipToBounds = false;
        KeyboardNavigation.SetTabNavigation(panel, KeyboardNavigationMode.Cycle);
        if (panel.Child is StackPanel content)
        {
            panel.Child = null;
            panel.Child = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        }
        panel.PropertyChanged += (_, args) =>
        {
            if (_changing || args.Property != Visual.IsVisibleProperty) return;
            if (panel.IsVisible) Open(entry);
            else { _stop?.Invoke(panel); if (_active == entry) { _active = null; _outside.IsVisible = false; } }
        };
        panel.SizeChanged += (_, _) => { if (_active == entry) Place(); };
    }

    private void Open(Entry entry)
    {
        var anchor = _lastButton is { IsEffectivelyVisible: true } button && !entry.Panel.IsVisualAncestorOf(button) ? button : entry.Anchor();
        _lastButton = null;
        _changing = true;
        try
        {
            if (_active is { } previous && previous != entry) previous.Dismiss();
            foreach (var other in _entries.Where(other => other != entry)) other.Panel.IsVisible = false;
            // A centred panel opens from anywhere, often from the keyboard, so focus returns to wherever it was.
            _active = entry; _invoker = entry.Centered && _window.FocusManager?.GetFocusedElement() is Control focused && !entry.Panel.IsVisualAncestorOf(focused) ? focused : anchor;
            _outside.IsVisible = true;
            Place(); _reveal(entry.Panel);
        }
        finally { _changing = false; }
        Dispatcher.UIThread.Post(Place, DispatcherPriority.Loaded);
    }

    public bool Dismiss()
    {
        if (_active is not { } current) return false;
        current.Dismiss(); current.Panel.IsVisible = false;
        _active = null; _outside.IsVisible = false;
        if (_invoker is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }) _invoker.Focus(NavigationMethod.Tab);
        else _window.FindControl<Button>("WorkspacePickerButton")?.Focus(NavigationMethod.Tab);
        return true;
    }

    public void Place()
    {
        if (_active is not { } current) return;
        var width = _window.ClientSize.Width > 0 ? _window.ClientSize.Width : _window.Width;
        var height = _window.ClientSize.Height > 0 ? _window.ClientSize.Height : _window.Height;
        var panel = current.Panel;
        panel.Width = Math.Min(current.Width, width - 16); panel.MaxHeight = height - 16;
        panel.Measure(new Size(width - 16, height - 16));
        var desired = panel.DesiredSize;
        if (current.Centered)
        {
            var left = Math.Max(8, (width - desired.Width) / 2);
            var top = Math.Clamp(height * .08, 8, Math.Max(8, height - desired.Height - 8));
            Canvas.SetLeft(panel, left); Canvas.SetTop(panel, top);
            panel.RenderTransformOrigin = new RelativePoint(.5, 0, RelativeUnit.Relative);
            return;
        }
        var anchor = _invoker ?? current.Anchor();
        var point = anchor.TranslatePoint(default, _window) ?? new Point(8, 36);
        var x = Math.Clamp(point.X, 8, Math.Max(8, width - desired.Width - 8));
        var y = point.Y + anchor.Bounds.Height + 6;
        if (y + desired.Height > height - 8 && point.Y - desired.Height - 6 >= 8) y = point.Y - desired.Height - 6;
        y = Math.Clamp(y, 8, Math.Max(8, height - desired.Height - 8));
        Canvas.SetLeft(panel, x); Canvas.SetTop(panel, y);
        panel.RenderTransformOrigin = new RelativePoint(
            Math.Clamp((point.X + anchor.Bounds.Width / 2 - x) / Math.Max(1, desired.Width), 0, 1),
            Math.Clamp((point.Y + anchor.Bounds.Height / 2 - y) / Math.Max(1, desired.Height), 0, 1), RelativeUnit.Relative);
    }
}
