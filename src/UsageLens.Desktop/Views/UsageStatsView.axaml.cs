using ReactiveUI.Avalonia;
using UsageLens.Desktop.ViewModels;

namespace UsageLens.Desktop.Views;

public sealed partial class UsageStatsView : ReactiveUserControl<UsageStatsViewModel>
{
    public UsageStatsView()
    {
        InitializeComponent();
    }
}
