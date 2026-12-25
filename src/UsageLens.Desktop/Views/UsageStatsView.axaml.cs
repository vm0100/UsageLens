using AtomUI.Desktop.Controls;
using ReactiveUI.Avalonia;
using UsageLens.Desktop.ViewModels;

namespace UsageLens.Desktop.Views;

public sealed partial class UsageStatsView : ReactiveUserControl<UsageStatsViewModel>
{
    public UsageStatsView()
    {
        InitializeComponent();
    }

    private void OnRangeDateViewerSelected(object? sender, RangeDateViewerSelectedEventArgs e)
    {
        if (e.Value is { Start: not null, End: not null })
        {
            DateTriggerButton.Flyout?.Hide();
        }
    }
}
