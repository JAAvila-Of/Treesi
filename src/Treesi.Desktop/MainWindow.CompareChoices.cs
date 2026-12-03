using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Treesi.Domain;

namespace Treesi.Desktop;

public sealed partial class MainWindow
{
    private static readonly string[] ComparisonTypes = ["Branches", "Commits", "Tags", "Commits across branches", "Any revision", "Working tree"];
    private IReadOnlyList<RevisionReference> _comparisonReferences = [];
    private IReadOnlyList<RevisionOption> _comparisonCommitChoices = [];
    private CancellationTokenSource? _loadingCrossCommits;
    private bool _updatingCompareChoices;
    private int CompareType => Required<SearchablePicker>("ComparisonTypeSelector").SelectedIndex;
    private static readonly FuncDataTemplate<RevisionOption> RevisionChoiceTemplate = new((item, _) =>
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 16 };
        row.Children.Add(new TextBlock { Text = item?.Label, FontSize = 12, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis });
        var detail = new TextBlock { Text = item?.Detail, FontSize = 10, Opacity = .75, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
        Grid.SetColumn(detail, 1); row.Children.Add(detail);
        ToolTip.SetTip(row, item?.Label + "\n" + item?.Detail);
        return row;
    });

    private void InitializeCompareChoices()
    {
        Required<SearchablePicker>("ComparisonTypeSelector").ItemsSource = ComparisonTypes;
        Required<SearchablePicker>("ComparisonTypeSelector").SelectedIndex = 4;
        Required<SearchablePicker>("RevisionModeSelector").ItemsSource = new[] { "Direct difference", "Merge base difference" };
        Required<SearchablePicker>("RevisionModeSelector").SelectedIndex = 0;
        Required<SearchablePicker>("WorkingComparisonSelector").ItemsSource = new[] { "Working tree vs index", "Index vs HEAD", "Working tree vs HEAD" };
        Required<SearchablePicker>("WorkingComparisonSelector").SelectedIndex = 0;
        Required<SearchablePicker>("ComparisonTypeSelector").PropertyChanged += (_, args) =>
        {
            if (!_updatingCompareChoices && args.Property == SearchablePicker.SelectedItemProperty && CompareType >= 0)
            {
                ApplyComparisonChoiceFilter(true);
                if (Required<Control>("RevisionPanel").IsVisible) PendingInspection = LoadComparisonChoicesAsync();
            }
        };
        foreach (var name in new[] { "ComparisonBaseBranch", "ComparisonTargetBranch" })
            Required<SearchablePicker>(name).PropertyChanged += (_, args) =>
            {
                if (!_updatingCompareChoices && args.Property == SearchablePicker.SelectedItemProperty && args.NewValue is RevisionOption && CompareType == 3)
                    PendingInspection = LoadCrossBranchCommitsAsync();
            };
    }

    private void ApplyComparisonChoiceFilter(bool defaults = false)
    {
        _updatingCompareChoices = true;
        try
        {
            var type = CompareType;
            Required<Grid>("RevisionPanelLayout").Height = type == 3 ? 360 : type == 5 ? 210 : 270;
            Required<Control>("ComparisonBranchPickers").IsVisible = type == 3;
            Required<Control>("ComparisonRevisionPickers").IsVisible = type != 5;
            Required<Control>("ComparisonRevisionMode").IsVisible = type != 5;
            Required<Control>("WorkingComparisonSelector").IsVisible = type == 5;
            Required<Control>("ChangesViewButton").IsVisible = type == 5;
            Required<Control>("ApplyRevisionButton").IsVisible = type != 5;
            var refs = _comparisonReferences.Select(item => new RevisionOption(item.Name, ShortRevision(item.Name), item.Kind + " · " + item.ObjectId[..Math.Min(12, item.ObjectId.Length)])).ToArray();
            var branches = refs.Where(item => item.Value.StartsWith("refs/heads/", StringComparison.Ordinal) || item.Value.StartsWith("refs/remotes/", StringComparison.Ordinal)).ToArray();
            SetPickerOptions("ComparisonBaseBranch", branches, defaults);
            SetPickerOptions("ComparisonTargetBranch", branches, defaults);
            if (type == 3) return;
            IReadOnlyList<RevisionOption> options = type switch
            {
                0 => branches,
                1 => _comparisonCommitChoices,
                2 => refs.Where(item => item.Value.StartsWith("refs/tags/", StringComparison.Ordinal)).ToArray(),
                _ => refs.Concat(_comparisonCommitChoices).Prepend(new("HEAD", "HEAD", "Current checkout")).ToArray()
            };
            SetPickerOptions("BaseRevisionInput", options, defaults);
            SetPickerOptions("TargetRevisionInput", options, defaults);
        }
        finally { _updatingCompareChoices = false; }
    }

    private void SetPickerOptions(string name, IReadOnlyList<RevisionOption> options, bool defaults)
    {
        var picker = Required<SearchablePicker>(name); var text = picker.Text;
        picker.ItemTemplate = RevisionChoiceTemplate;
        picker.ItemsSource = options;
        if ((defaults || string.IsNullOrWhiteSpace(text)) && options.Count > 0) picker.SelectedIndex = name.Contains("Base", StringComparison.Ordinal) && options.Count > 1 ? 1 : 0;
        else { picker.Text = text; picker.SelectedItem = options.FirstOrDefault(item => item.Value == text); }
    }

    private async Task LoadComparisonChoicesAsync()
    {
        if (_snapshot is null || _revisions is null) return;
        _listingReferences?.Cancel(); _listingReferences?.Dispose();
        var cancellation = _listingReferences = new CancellationTokenSource(); var token = cancellation.Token; var root = _snapshot.Root;
        Required<TextBlock>("ComparisonDraftNotice").Text = "Reading local choices…";
        try
        {
            var refs = await _revisions.ReferencesAsync(root, token);
            if (_closed || cancellation.IsCancellationRequested || _listingReferences != cancellation || _snapshot?.Root != root) return;
            var graphRefs = _graphReferenceScope?.References.Select(item => new RevisionReference(item.Name, item.CommitId, item.Kind)) ?? [];
            _comparisonReferences = refs.Items.Concat(graphRefs).DistinctBy(item => item.Name, StringComparer.Ordinal).Take(400).ToArray();
            if (CompareType is 1 or 4 && _history is not null)
            {
                try
                {
                    var page = await _history.PageAsync(root, new("HEAD", Limit: 50), token);
                    if (cancellation.IsCancellationRequested || _listingReferences != cancellation || _snapshot?.Root != root) return;
                    _comparisonCommitChoices = page.Items.Select(CommitOption).ToArray();
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception) { _comparisonCommitChoices = []; }
            }
            ApplyComparisonChoiceFilter();
            Required<TextBlock>("ComparisonDraftNotice").Text = CompareType is 1 or 3 ? "Search up to 50 commits per branch by message, author or ID. Paste a full ID to compare older commits." :
                refs.HasMore ? "Reference choices are limited. Paste a complete local ref or commit ID if omitted." : "Search local refs or paste a full commit ID. Comparisons do not fetch or change branches.";
            if (CompareType == 3) await LoadCrossBranchCommitsAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!_closed && !cancellation.IsCancellationRequested && _listingReferences == cancellation)
                Required<TextBlock>("ComparisonDraftNotice").Text = (error is InspectionException known ? known.Message : "Local choices could not be read.") + " You can still enter complete revision names or commit IDs.";
        }
    }

    private async Task LoadCrossBranchCommitsAsync()
    {
        if (_snapshot is null || _history is null || CompareType != 3) return;
        _loadingCrossCommits?.Cancel(); _loadingCrossCommits?.Dispose();
        var cancellation = _loadingCrossCommits = new CancellationTokenSource(); var token = cancellation.Token; var root = _snapshot.Root;
        var baseBranch = Required<SearchablePicker>("ComparisonBaseBranch");
        var targetBranch = Required<SearchablePicker>("ComparisonTargetBranch");
        var from = (baseBranch.SelectedItem as RevisionOption)?.Value ?? baseBranch.Text;
        var to = (targetBranch.SelectedItem as RevisionOption)?.Value ?? targetBranch.Text;
        if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to)) return;
        try
        {
            var pages = await Task.WhenAll(_history.PageAsync(root, new(from, Limit: 50), token), _history.PageAsync(root, new(to, Limit: 50), token));
            if (_closed || cancellation.IsCancellationRequested || _loadingCrossCommits != cancellation || _snapshot?.Root != root || CompareType != 3) return;
            _updatingCompareChoices = true;
            try
            {
                SetPickerOptions("BaseRevisionInput", pages[0].Items.Select(CommitOption).ToArray(), true);
                SetPickerOptions("TargetRevisionInput", pages[1].Items.Select(CommitOption).ToArray(), true);
            }
            finally { _updatingCompareChoices = false; }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!_closed && !cancellation.IsCancellationRequested && _loadingCrossCommits == cancellation)
                Required<TextBlock>("ComparisonDraftNotice").Text = error is InspectionException known ? known.Message : "Commit choices could not be read. Enter complete commit IDs to continue.";
        }
    }

    private static RevisionOption CommitOption(CommitSummary commit) => new(commit.CommitId, HistoryCommitItem.Preview(commit.Subject, 100), commit.CommitId[..12] + " · " + HistoryCommitItem.Preview(commit.Author, 60));
    private static string ShortRevision(string value) => value.StartsWith("refs/heads/", StringComparison.Ordinal) ? value[11..] : value.StartsWith("refs/remotes/", StringComparison.Ordinal) ? value[13..] : value.StartsWith("refs/tags/", StringComparison.Ordinal) ? value[10..] : value;
}
