using ReactiveUI;

namespace UsageLens.Desktop.Navigation;

public sealed class HostScreen(IServiceProvider services) : ReactiveObject, IScreen
{
    public IServiceProvider Services => services;

    public RoutingState Router { get; } = new();
}
