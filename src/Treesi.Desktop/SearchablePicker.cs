using System.Collections;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;

namespace Treesi.Desktop;

public sealed record RevisionOption(string Value, string Label, string Detail)
{
    public override string ToString() => Value;
}

/// <summary>A committed value with a separate, transient search query.</summary>
public sealed class SearchablePicker : UserControl
{
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<SearchablePicker, string?>(nameof(Text));
    public static readonly StyledProperty<object?> SelectedItemProperty = AvaloniaProperty.Register<SearchablePicker, object?>(nameof(SelectedItem));
    public static readonly StyledProperty<bool> IsDropDownOpenProperty = AvaloniaProperty.Register<SearchablePicker, bool>(nameof(IsDropDownOpen));
    public static readonly StyledProperty<IEnumerable?> ItemsSourceProperty = AvaloniaProperty.Register<SearchablePicker, IEnumerable?>(nameof(ItemsSource));
    public static readonly StyledProperty<IDataTemplate?> ItemTemplateProperty = AvaloniaProperty.Register<SearchablePicker, IDataTemplate?>(nameof(ItemTemplate));
    public bool AllowCustomText { get; set; }
    public string CustomChoiceLabel { get => (string)_useRevision.Content!; set => _useRevision.Content = value; }
    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public object? SelectedItem { get => GetValue(SelectedItemProperty); set => SetValue(SelectedItemProperty, value); }
    public bool IsDropDownOpen { get => GetValue(IsDropDownOpenProperty); set => SetValue(IsDropDownOpenProperty, value); }
    public IEnumerable? ItemsSource { get => GetValue(ItemsSourceProperty); set => SetValue(ItemsSourceProperty, value); }
    public IDataTemplate? ItemTemplate { get => GetValue(ItemTemplateProperty); set => SetValue(ItemTemplateProperty, value); }
    public event EventHandler? DropDownOpened;
    public event EventHandler? DropDownClosed;
    public int SelectedIndex
    {
        get => Array.IndexOf(_items, SelectedItem);
        set => SelectedItem = value >= 0 && value < _items.Length ? _items[value] : null;
    }
    private object[] _items = [];
    private readonly Button _trigger;
    private readonly TextBlock _value;
    private readonly Popup _popup;
    private readonly Border _surface;
    private readonly TextBox _search;
    private readonly ListBox _choices;
    private readonly TextBlock _empty;
    private readonly Button _useRevision;
    private static readonly IDataTemplate DefaultChoiceTemplate = new FuncDataTemplate<object>((item, _) =>
    {
        var text = new TextBlock { Text = item?.ToString(), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(text, item?.ToString());
        return text;
    });

    public SearchablePicker()
    {
        Focusable = true; MinHeight = 32; Height = 32; FontSize = 12; HorizontalAlignment = HorizontalAlignment.Stretch;
        HorizontalContentAlignment = HorizontalAlignment.Stretch; VerticalContentAlignment = VerticalAlignment.Stretch;
        _value = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var stroke = new Pen { Thickness = 1.5, LineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        var chevron = new Image { Source = new DrawingImage(new GeometryDrawing { Geometry = Geometry.Parse("M1,2 L5,6 L9,2"), Pen = stroke }), Width = 10, Height = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        var caption = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        caption.Children.Add(_value); Grid.SetColumn(chevron, 1); caption.Children.Add(chevron);
        _trigger = new Button { Content = caption, Focusable = false, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 5) };
        stroke.Bind(Pen.BrushProperty, _trigger.GetObservable(Button.ForegroundProperty));
        _trigger.Classes.Add("picker-trigger");
        _trigger.Click += (_, _) => { Focus(); IsDropDownOpen = !IsDropDownOpen; };
        _search = new Appearance.SearchField { PlaceholderText = "Search…", Margin = new Thickness(4) };
        AutomationProperties.SetName(_search, "Search choices");
        _search.TextChanged += (_, _) => Filter();
        _choices = new ListBox { MaxHeight = 224, MinHeight = 0, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0, 2), AutoScrollToSelectedItem = true };
        _choices.Classes.Add("picker-choices");
        _choices.ItemTemplate = DefaultChoiceTemplate;
        ScrollViewer.SetHorizontalScrollBarVisibility(_choices, ScrollBarVisibility.Disabled);
        _choices.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left && e.Source is Control source && FindRow(source) is { } row)
            { Commit(row.DataContext); e.Handled = true; }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        _empty = new TextBlock { Text = "No matches", Margin = new Thickness(12, 8), IsVisible = false, FontSize = 12 };
        _empty.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("Text.Secondary"));
        _useRevision = new Button { IsVisible = false, Content = "Use entered revision", Margin = new Thickness(4), HorizontalAlignment = HorizontalAlignment.Stretch };
        _useRevision.Classes.Add("quiet"); _useRevision.Click += (_, _) => CommitCustom();
        var rows = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto") };
        rows.Children.Add(_search); Grid.SetRow(_choices, 1); rows.Children.Add(_choices);
        Grid.SetRow(_empty, 2); rows.Children.Add(_empty); Grid.SetRow(_useRevision, 3); rows.Children.Add(_useRevision);
        _surface = new Border { Child = rows, BorderThickness = new Thickness(1), Classes = { "picker-surface" } };
        _surface.Classes.Add("transient-surface");
        _surface.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Surface.Overlay"));
        _surface.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("Border.Default"));
        _surface.Bind(Border.BoxShadowProperty, new DynamicResourceExtension("Shadow.Overlay"));
        _popup = new Popup { Child = _surface, PlacementTarget = this, Placement = PlacementMode.BottomEdgeAlignedLeft, VerticalOffset = 5, IsLightDismissEnabled = true };
        _popup.Closed += (_, _) => IsDropDownOpen = false;
        _surface.AddHandler(KeyDownEvent, OnPopupKeyDown, RoutingStrategies.Tunnel);
        var root = new Grid(); root.Children.Add(_trigger); root.Children.Add(_popup); Content = root;
        KeyDown += (_, e) =>
        {
            if (e.Key is Key.Down or Key.Up or Key.Space or Key.Enter or Key.F4)
            { IsDropDownOpen = true; e.Handled = true; }
        };
        DetachedFromVisualTree += (_, _) => IsDropDownOpen = false;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (_value is null) return;
        if (change.Property == ItemsSourceProperty)
        { _items = ItemsSource?.Cast<object>().ToArray() ?? []; if (IsDropDownOpen) Filter(); }
        if (change.Property == ItemTemplateProperty) _choices.ItemTemplate = ItemTemplate ?? DefaultChoiceTemplate;
        if (change.Property == SelectedItemProperty && SelectedItem is { } item) Text = item.ToString();
        if (change.Property == TextProperty || change.Property == SelectedItemProperty)
        {
            var selected = _items.FirstOrDefault(option => option.ToString() == Text);
            _value.Text = selected is RevisionOption revision ? revision.Label : Text ?? "Choose…";
            ToolTip.SetTip(_trigger, Text);
            if (change.Property == TextProperty && !Equals(SelectedItem, selected)) SelectedItem = selected;
        }
        if (change.Property == IsDropDownOpenProperty)
        {
            if (IsDropDownOpen)
            {
                _search.Text = ""; Filter(); _surface.Width = MeasurePopupWidth();
                AutomationProperties.SetName(_search, (AutomationProperties.GetName(this) ?? "Choices") + " search");
                _popup.IsOpen = true; DropDownOpened?.Invoke(this, EventArgs.Empty);
                Dispatcher.UIThread.Post(() => { if (IsDropDownOpen) _search.Focus(); }, DispatcherPriority.Input);
            }
            else { _popup.IsOpen = false; DropDownClosed?.Invoke(this, EventArgs.Empty); }
        }
    }

    private double MeasurePopupWidth()
    {
        var width = Math.Max(240, Bounds.Width);
        foreach (var item in _items)
        {
            var content = ItemTemplate?.Build(item) ?? new TextBlock { Text = item.ToString(), FontSize = FontSize };
            if (content is null) continue;
            content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            width = Math.Max(width, content.DesiredSize.Width + 48);
        }
        return Math.Min(width, Math.Max(100, Math.Min(720, (TopLevel.GetTopLevel(this)?.ClientSize.Width ?? 736) - 16)));
    }
    private void Filter()
    {
        var query = _search.Text?.Trim() ?? "";
        var filtered = _items.Where(item => (item is RevisionOption option ? option.Label + " " + option.Detail + " " + option.Value : item.ToString() ?? "").Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        _choices.ItemsSource = filtered; _choices.SelectedItem = query.Length == 0 ? SelectedItem : null;
        _empty.IsVisible = filtered.Length == 0; _useRevision.IsVisible = AllowCustomText && query.Length > 0;
    }
    private ListBoxItem? FindRow(Control source)
    {
        for (var current = source; current is not null; current = current.Parent as Control)
            if (current is ListBoxItem row && _choices.IndexFromContainer(row) >= 0) return row;
        return null;
    }
    private void Commit(object? item)
    {
        if (item is null) return;
        SelectedItem = item; Text = item.ToString(); IsDropDownOpen = false; Focus();
    }
    private void CommitCustom()
    {
        if (!AllowCustomText || string.IsNullOrWhiteSpace(_search.Text)) return;
        Text = _search.Text.Trim(); IsDropDownOpen = false; Focus();
    }
    private void OnPopupKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape || e.Key == Key.Tab) { IsDropDownOpen = false; Focus(); e.Handled = true; }
        else if (e.Key is Key.Down or Key.Up)
        {
            var count = _choices.Items.Count;
            if (count > 0) _choices.SelectedIndex = Math.Clamp(_choices.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, count - 1);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            if (_choices.SelectedItem is { } item) Commit(item);
            else if (_choices.Items.Count > 0) Commit(_choices.Items[0]);
            else CommitCustom();
            e.Handled = true;
        }
    }
    public void SelectAll() { IsDropDownOpen = true; _search.SelectAll(); }
    protected override AutomationPeer OnCreateAutomationPeer() => new PickerAutomationPeer(this);

    private sealed class PickerAutomationPeer : ControlAutomationPeer, IExpandCollapseProvider, IValueProvider
    {
        private readonly SearchablePicker owner;
        public PickerAutomationPeer(SearchablePicker picker) : base(picker)
        { owner = picker; owner.PropertyChanged += OnOwnerPropertyChanged; }
        public ExpandCollapseState ExpandCollapseState => owner.IsDropDownOpen ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;
        public bool ShowsMenu => true;
        public bool IsReadOnly => !owner.AllowCustomText;
        public string? Value => owner.Text;
        public void Expand() => owner.IsDropDownOpen = true;
        public void Collapse() => owner.IsDropDownOpen = false;
        public void SetValue(string? value)
        {
            if (IsReadOnly) throw new InvalidOperationException("Choose a value from the list.");
            owner.Text = value;
        }
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ComboBox;
        private void OnOwnerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == TextProperty) RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty, e.OldValue, e.NewValue);
            if (e.Property == IsDropDownOpenProperty)
                RaisePropertyChangedEvent(ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty,
                    (bool)e.OldValue! ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed, ExpandCollapseState);
        }
    }
}
