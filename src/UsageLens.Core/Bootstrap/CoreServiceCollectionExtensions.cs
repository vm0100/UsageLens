using Microsoft.Extensions.DependencyInjection;
using UsageLens.Core.Services;
using UsageLens.Core.Storage;

namespace UsageLens.Core.Bootstrap;

public static class CoreServiceCollectionExtensions
{
    public static IServiceCollection AddUsageLensCore(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        return services
            .AddSingleton<UsageLedgerStore>()
            .AddSingleton<AntigravitySyncJob>()
            .AddSingleton<UsageDataService>();
    }
}
