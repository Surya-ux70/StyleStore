using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using StyleStore.Persistence;
using StyleStore.Platform.Endpoints;
using StyleStore.Platform.Infrastructure;
using StyleStore.Platform.Jobs;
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
        services.AddScoped<IJobQueue, JobQueue>();
        services.AddScoped<IStoreSettings, StoreSettingsStore>();
        services.AddScoped<IWebhookInbox, WebhookInbox>();
        services.AddScoped<IIdempotencyStore, IdempotencyStore>();

        services.AddOptions<RevalidateOptions>().BindConfiguration(RevalidateOptions.Section);
        services.AddHttpClient<RevalidatePagesHandler>(client => client.Timeout = TimeSpan.FromSeconds(20));
        services.AddSingleton(new JobHandlerRegistration(SharedJobs.RevalidatePages, typeof(RevalidatePagesHandler), TimeSpan.FromSeconds(30), 4));
        return services;
    }

    /// <summary>Platform endpoints in the API: the dashboard, the owner's audit log and background jobs.</summary>
    public static IEndpointRouteBuilder MapPlatform(this IEndpointRouteBuilder app)
    {
        AuditLogEndpoints.Map(app.MapGroup("/api/v1/admin/audit-log").RequireRateLimiting(PublicRateLimiting.PolicyName));
        JobsEndpoints.Map(app.MapGroup("/api/v1/admin/jobs").RequireRateLimiting(PublicRateLimiting.PolicyName));
        DashboardEndpoints.Map(app.MapGroup("/api/v1/admin/dashboard").RequireRateLimiting(PublicRateLimiting.PolicyName));
        SettingsEndpoints.Map(app.MapGroup("/api/v1/admin/settings").RequireRateLimiting(PublicRateLimiting.PolicyName));
        return app;
    }

    /// <summary>Adds the outbox dispatcher. Only the worker calls this; the API just writes events.</summary>
    public static IServiceCollection AddOutboxDispatcher(this IServiceCollection services)
    {
        services.AddSingleton<OutboxDispatcher>();
        return services;
    }

    /// <summary>Adds the job runner. Only the worker calls this.</summary>
    public static IServiceCollection AddJobRunner(this IServiceCollection services)
    {
        services.AddSingleton<JobRunner>();
        return services;
    }
}
