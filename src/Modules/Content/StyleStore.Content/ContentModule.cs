using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using StyleStore.Content.Admin;
using StyleStore.Content.Endpoints;
using StyleStore.Content.Infrastructure;
using StyleStore.Content.Public;
using StyleStore.Persistence;
using StyleStore.Web;

namespace StyleStore.Content;

/// <summary>Pages built from blocks (home, campaigns), the navigation menu and offer strip. Looks and articles arrive in M7.</summary>
public static class ContentModule
{
    public static IServiceCollection AddContent(this IServiceCollection services)
    {
        services.AddSingleton<IModelContribution, ContentModelContribution>();
        services.AddScoped<PageBlocks>();
        services.AddScoped<PublicPages>();
        services.AddScoped<NavigationMenu>();
        services.AddScoped<PageAdmin>();
        services.AddScoped<NavigationAdmin>();
        services.AddScoped<IOutboxHandler, ContentChangedHandler>();
        services.AddJobHandler<ContentScheduleHandler>(ContentScheduleHandler.Type, TimeSpan.FromMinutes(1), maxConcurrency: 1);
        services.AddRecurringJob(ContentScheduleHandler.Type, ContentScheduleHandler.Every);
        return services;
    }

    public static IEndpointRouteBuilder MapContent(this IEndpointRouteBuilder app)
    {
        ContentEndpoints.MapPublic(app.MapGroup("/api/v1/content").RequireRateLimiting(PublicRateLimiting.PolicyName));
        ContentEndpoints.MapPages(app.MapGroup("/api/v1/admin/pages").RequireRateLimiting(PublicRateLimiting.PolicyName));
        ContentEndpoints.MapNavigation(app.MapGroup("/api/v1/admin/navigation").RequireRateLimiting(PublicRateLimiting.PolicyName));
        return app;
    }
}
