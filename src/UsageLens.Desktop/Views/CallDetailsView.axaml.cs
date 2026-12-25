using ReactiveUI.Avalonia;
using UsageLens.Desktop.ViewModels;

namespace UsageLens.Desktop.Views;

public sealed partial class CallDetailsView : ReactiveUserControl<CallDetailsViewModel>
{
    public CallDetailsView()
    {
        InitializeComponent();
    }
}
