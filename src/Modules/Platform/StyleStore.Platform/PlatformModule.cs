using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using StyleStore.Persistence;
using StyleStore.Platform.Endpoints;
using StyleStore.Platform.Infrastructure;
using StyleStore.Platform.Outbox;
using StyleStore.Platform.Services;
using StyleStore.Web;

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

    /// <summary>Platform endpoints in the API: the owner's audit log.</summary>
    public static IEndpointRouteBuilder MapPlatform(this IEndpointRouteBuilder app)
    {
        AuditLogEndpoints.Map(app.MapGroup("/api/v1/admin/audit-log").RequireRateLimiting(PublicRateLimiting.PolicyName));
        return app;
    }

    /// <summary>Adds the outbox dispatcher. Only the worker calls this; the API just writes events.</summary>
    public static IServiceCollection AddOutboxDispatcher(this IServiceCollection services)
    {
        services.AddSingleton<OutboxDispatcher>();
        return services;
    }
}
