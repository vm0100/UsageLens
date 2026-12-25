using Microsoft.Extensions.DependencyInjection;
using ReactiveUI;
using UsageLens.Desktop.Navigation;
using UsageLens.Desktop.Shell;
using UsageLens.Desktop.ViewModels;

namespace UsageLens.Desktop.Bootstrap;

public static class DesktopServiceCollectionExtensions
{
    public static IServiceCollection AddUsageLensDesktop(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        return services
            .AddSingleton<TrayPopoverWindow>()
            .AddSingleton<TrayPopoverViewModel>()
            .AddScoped<IScreen, HostScreen>()
            .AddScoped<MainWindow>()
            .AddScoped<MainWindowViewModel>()
            .AddScoped<UsageStatsViewModel>()
            .AddScoped<CallDetailsViewModel>()
            .AddKeyedScoped<IRoutableViewModel>(
                "stats",
                static (sp, _) => sp.GetRequiredService<UsageStatsViewModel>())
            .AddKeyedScoped<IRoutableViewModel>(
                "calls",
                static (sp, _) => sp.GetRequiredService<CallDetailsViewModel>());
    }
}
