using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Desktop.Appearance;

namespace Treesi.Desktop.Tests;

[TestFixture]
public sealed class GraphicsPreferenceTests
{
    private sealed class Store : IGraphicsPreferenceStore
    {
        public GraphicsMode Mode; public bool Writable = true; public int Writes;
        public GraphicsMode Load() => Mode;
        public bool Save(GraphicsMode mode) { Writes++; if (!Writable) return false; Mode = mode; return true; }
    }

    [Test]
    public void SoftwareSkipsHardwareDetectionAndChangesOnlyApplyAfterRestart()
    {
        var store = new Store(); var current = new GraphicsPreferences(store);
        current.UseSoftware(() => true).Test().BeFalse();
        current.UseSoftware(() => null).Test().BeFalse();
        current.UseSoftware(() => false).Test().BeTrue();
        current.Save(GraphicsMode.Software).Test().BeTrue();
        current.RequiresRestart.Test().BeTrue();
        current.UseSoftware(() => true).Test().BeFalse();
        var restarted = new GraphicsPreferences(store);
        restarted.UseSoftware(() => throw new InvalidOperationException("Hardware must not be probed in software mode.")).Test().BeTrue();
        restarted.RequiresRestart.Test().BeFalse();
        current.Save(GraphicsMode.Automatic).Test().BeTrue(); current.RequiresRestart.Test().BeFalse();
        store.Writable = false;
        current.Save(GraphicsMode.Software).Test().BeFalse(); current.Saved.Test().Be(GraphicsMode.Automatic);
    }

    [Test]
    public void StoredPreferenceIsBoundedAndUnknownValuesFallBackToAutomatic()
    {
        var directory = Path.Combine(Path.GetTempPath(), "treesi-graphics-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "graphics.json"); var store = new JsonGraphicsPreferenceStore(path);
        try
        {
            store.Load().Test().Be(GraphicsMode.Automatic);
            store.Save(GraphicsMode.Software).Test().BeTrue(); store.Load().Test().Be(GraphicsMode.Software);
            store.Save((GraphicsMode)99).Test().BeFalse(); store.Load().Test().Be(GraphicsMode.Software);
            foreach (var content in new[] { "invalid", "{\"Mode\":\"future-driver\"}", "{\"Mode\":4}", new string(' ', 4097) })
            { File.WriteAllText(path, content); store.Load().Test().Be(GraphicsMode.Automatic); }
            store.Save(GraphicsMode.Automatic).Test().BeTrue(); store.Load().Test().Be(GraphicsMode.Automatic);
            Directory.GetFiles(directory, "*.tmp").Length.Test().Be(0);
            var blocked = Path.Combine(directory, "blocked"); Directory.CreateDirectory(blocked);
            new JsonGraphicsPreferenceStore(blocked).Save(GraphicsMode.Software).Test().BeFalse();
            Directory.GetFiles(directory, "*.tmp").Length.Test().Be(0); Directory.Delete(blocked);
        }
        finally { if (File.Exists(path)) File.Delete(path); if (Directory.Exists(directory)) Directory.Delete(directory); }
    }

    [AvaloniaTest, TestCase("dark"), TestCase("light")]
    public void ModalDraftCanBeCancelledAndFailedSavesRemainVisible(string theme)
    {
        var store = new Store(); var preferences = new GraphicsPreferences(store);
        var window = SettingsWindow(preferences, theme);
        try
        {
            window.Show(); OpenGraphics(window);
            var selector = window.FindControl<ComboBox>("GraphicsModeSelector")!;
            selector.SelectedIndex = 1;
            using var frame = window.CaptureRenderedFrame();
            store.Writes.Test().Be(0); preferences.RequiresRestart.Test().BeFalse();
            store.Writable = false;
            window.FindControl<Button>("SaveGraphicsSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.FindControl<Control>("SettingsPanel")!.IsVisible.Test().BeTrue();
            window.FindControl<Control>("GraphicsSaveError")!.IsVisible.Test().BeTrue();
            preferences.Saved.Test().Be(GraphicsMode.Automatic);
            ModalTestActions.Dismiss(window);
            window.FindControl<Control>("SettingsPanel")!.IsVisible.Test().BeFalse();
            preferences.Saved.Test().Be(GraphicsMode.Automatic);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void ModalPersistsTheSelectionWithoutChangingTheActiveMode()
    {
        var store = new Store(); var preferences = new GraphicsPreferences(store);
        var window = SettingsWindow(preferences, "dark");
        try
        {
            window.Show(); OpenGraphics(window);
            window.FindControl<ComboBox>("GraphicsModeSelector")!.SelectedIndex = 1;
            window.FindControl<Button>("SaveGraphicsSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.FindControl<Control>("SettingsPanel")!.IsVisible.Test().BeFalse();
            preferences.Startup.Test().Be(GraphicsMode.Automatic); preferences.RequiresRestart.Test().BeTrue();
            new GraphicsPreferences(store).Startup.Test().Be(GraphicsMode.Software);
            OpenGraphics(window);
            window.FindControl<ComboBox>("GraphicsModeSelector")!.SelectedIndex.Test().Be(1);
        }
        finally { window.Close(); }
    }

    private static MainWindow SettingsWindow(GraphicsPreferences preferences, string theme) => new(new EmptyInspector(), null,
        new ThemeController(Avalonia.Application.Current!, new ThemeStore(theme)), graphics: preferences);
    private static void OpenGraphics(MainWindow window)
    {
        window.FindControl<Button>("SettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.FindControl<ListBox>("SettingsGroups")!.SelectedIndex = 1;
    }
    private sealed class ThemeStore(string theme) : IThemePreferenceStore { public string? Load() => theme; public bool Save(string value) => true; }
    private sealed class EmptyInspector : Treesi.Application.IInspectionService
    {
        public Task<Treesi.Domain.RepositorySnapshot> InspectAsync(string path, CancellationToken cancellationToken = default) => throw new InvalidOperationException();
        public Task<Treesi.Domain.FileDiff> DiffAsync(string repository, string path, Treesi.Domain.Comparison comparison, CancellationToken cancellationToken = default, Treesi.Domain.DiffOptions? options = null) => throw new InvalidOperationException();
    }
}
