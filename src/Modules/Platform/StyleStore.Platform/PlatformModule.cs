using Microsoft.Extensions.DependencyInjection;
using StyleStore.Persistence;
using StyleStore.Platform.Infrastructure;

namespace StyleStore.Platform;

public static class PlatformModule
{
    public static IServiceCollection AddPlatform(this IServiceCollection services)
    {
        services.AddSingleton<IModelContribution, PlatformModelContribution>();
        return services;
    }
}
