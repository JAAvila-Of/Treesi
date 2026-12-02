using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;

namespace Treesi.Desktop.Tests;

[TestFixture]
public sealed class WorkingTreeConfirmationTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [TestCase(WorkingTreeAction.Switch, "feature-x", "Files in this folder will change to feature-x.")]
    [TestCase(WorkingTreeAction.Pull, null, "Files in this folder will move forward to the upstream commits.")]
    [TestCase(WorkingTreeAction.SaveStash, null, "Tracked changes will leave this folder and be saved in a stash.")]
    [TestCase(WorkingTreeAction.ApplyStash, "WIP parser", "The stash “WIP parser” will write its changes into this folder.")]
    [TestCase(WorkingTreeAction.StartMerge, "feature-x", "Files in this folder will combine with feature-x. Conflicts are marked in place.")]
    [TestCase(WorkingTreeAction.ResolveConflict, "src/app.cs", "src/app.cs will be replaced with the chosen version.")]
    [TestCase(WorkingTreeAction.AbortMerge, null, "Staged changes and edits to conflicted files in this folder will be discarded.")]
    public void EffectCopyIsExact(WorkingTreeAction action, string? subject, string expected) =>
        WorkingTreeCopy.Effect(action, subject).Test().Be(expected);

    [Test]
    public void ActivityCopyDescribesFilesMetadataAndQuietPeriods()
    {
        WorkingTreeCopy.Activity(new(3, Now.AddSeconds(-40), ["c", "b", "a"], true, TimeSpan.FromMinutes(5)), Now, scoped: false)
            .Test().Be("3 files changed outside Treesi · last 40 s ago\nc, b, a · Git state changed too");
        WorkingTreeCopy.Activity(new(1, Now.AddMinutes(-2), ["src/agent.cs"], false, TimeSpan.FromMinutes(5)), Now, scoped: false)
            .Test().Be("1 file changed outside Treesi · last 2 min ago\nsrc/agent.cs");
        WorkingTreeCopy.Activity(new(0, Now.AddSeconds(-5), [], true, TimeSpan.FromMinutes(5)), Now, scoped: false)
            .Test().Be("Git state changed outside Treesi · 5 s ago");
        var quiet = new ExternalActivitySummary(0, null, [], false, TimeSpan.FromSeconds(35));
        WorkingTreeCopy.Activity(quiet, Now, scoped: false)
            .Test().Be("No changes outside Treesi in the last 35 s. Another tool may still be working here.");
        WorkingTreeCopy.Activity(quiet, Now, scoped: true).Test().BeNull();
    }

    [TestCase(0, "0 s")]
    [TestCase(59, "59 s")]
    [TestCase(60, "1 min")]
    [TestCase(299, "4 min")]
    [TestCase(300, "5 min")]
    public void DurationsUseSecondsThenWholeMinutes(int seconds, string expected) =>
        WorkingTreeCopy.Duration(TimeSpan.FromSeconds(seconds)).Test().Be(expected);

    [AvaloniaTest]
    public void ConfirmationRaisesConfirmAndCancelAndHidesActivityWhenAbsent()
    {
        var confirmation = new WorkingTreeConfirmation();
        var window = new Window { Content = confirmation, Width = 420, Height = 240 };
        try
        {
            window.Show(); Dispatcher.UIThread.RunJobs();
            confirmation.IsPending.Test().BeFalse();
            var confirmed = 0; var cancelled = 0;
            confirmation.Confirmed += () => confirmed++;
            confirmation.Cancelled += () => cancelled++;

            confirmation.Show("effect", null); Dispatcher.UIThread.RunJobs();
            confirmation.IsPending.Test().BeTrue();
            confirmation.FindControl<Button>("CancelButton")!.IsFocused.Test().BeTrue();
            confirmation.FindControl<TextBlock>("EffectText")!.Text.Test().Be("effect");
            confirmation.FindControl<TextBlock>("ActivityText")!.IsVisible.Test().BeFalse();
            confirmation.UpdateActivity("1 file changed outside Treesi"); Dispatcher.UIThread.RunJobs();
            confirmation.FindControl<TextBlock>("ActivityText")!.IsVisible.Test().BeTrue();

            var confirm = confirmation.FindControl<Button>("ConfirmButton")!;
            confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            confirmed.Test().Be(1);

            confirmation.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            cancelled.Test().Be(1);

            confirmation.CanConfirm = false;
            confirm.IsEnabled.Test().BeFalse();
            confirmation.Hide();
            confirmation.IsPending.Test().BeFalse();
        }
        finally { window.Close(); }
    }
}
