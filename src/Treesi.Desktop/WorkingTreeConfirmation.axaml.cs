using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace Treesi.Desktop;

/// <summary>Inline second step for actions that change the working folder.</summary>
internal sealed partial class WorkingTreeConfirmation : UserControl
{
    public event Action? Confirmed;
    public event Action? Cancelled;

    public WorkingTreeConfirmation()
    {
        InitializeComponent();
        ConfirmButton.Click += (_, _) => Confirmed?.Invoke();
        CancelButton.Click += (_, _) => Cancelled?.Invoke();
        KeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape || !IsPending) return;
            args.Handled = true;
            Cancelled?.Invoke();
        };
    }

    public bool IsPending => IsVisible;

    public bool CanConfirm { set => ConfirmButton.IsEnabled = value; }

    public void Show(string effect, string? activity)
    {
        EffectText.Text = effect;
        UpdateActivity(activity);
        IsVisible = true;
        // Default to the safe choice so a held or repeated Enter cannot confirm unread.
        // Focus after layout: a control made visible in this pass cannot take focus yet.
        Dispatcher.UIThread.Post(() => { if (IsPending) CancelButton.Focus(); }, DispatcherPriority.Loaded);
    }

    public void UpdateActivity(string? activity)
    {
        ActivityText.Text = activity;
        ActivityText.IsVisible = activity is not null;
    }

    public void Hide()
    {
        IsVisible = false;
        EffectText.Text = null;
        UpdateActivity(null);
    }
}
