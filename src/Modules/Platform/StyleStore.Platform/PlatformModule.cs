using Microsoft.Extensions.DependencyInjection;
using StyleStore.Persistence;
using StyleStore.Platform.Infrastructure;
using StyleStore.Platform.Outbox;
using StyleStore.Platform.Services;

namespace StyleStore.Platform;

public static class PlatformModule
{
    public static IServiceCollection AddPlatform(this IServiceCollection services)
    {
        services.AddSingleton<IModelContribution, PlatformModelContribution>();
        services.AddScoped<IAuditLog, EfAuditLog>();
        services.AddScoped<IOutbox, EfOutbox>();
        return services;
    }

    /// <summary>Adds the outbox dispatcher. Only the worker calls this; the API just writes events.</summary>
    public static IServiceCollection AddOutboxDispatcher(this IServiceCollection services)
    {
        services.AddSingleton<OutboxDispatcher>();
        return services;
    }
}
