using Microsoft.Extensions.DependencyInjection;
using ReactiveUI;

namespace UsageLens.Desktop.Navigation;

public static class ScreenNavigationExtensions
{
    public static void NavigateTo(this IScreen screen, string path, bool resetStack = false)
    {
        ArgumentNullException.ThrowIfNull(screen);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var hostScreen = (HostScreen)screen;
        var viewModel = hostScreen.Services.GetRequiredKeyedService<IRoutableViewModel>(path);
        var command = resetStack ? screen.Router.NavigateAndReset : screen.Router.Navigate;
        command.Execute(viewModel).Subscribe(static _ => { });
    }
}
