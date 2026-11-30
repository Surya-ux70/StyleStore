using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using StyleStore.Inventory.Admin;
using StyleStore.Inventory.Alerts;
using StyleStore.Inventory.Endpoints;
using StyleStore.Inventory.Infrastructure;
using StyleStore.Persistence;
using StyleStore.Web;

namespace StyleStore.Inventory;

public static class InventoryModule
{
    /// <summary>Register after AddCatalog(): the model contributions are applied in registration order.</summary>
    public static IServiceCollection AddInventory(this IServiceCollection services)
    {
        services.AddSingleton<IModelContribution, InventoryModelContribution>();
        services.AddScoped<IStockWriter, StockWriter>();
        services.AddScoped<IStockReservations, StockReservations>();
        services.AddScoped<InventoryAdmin>();
        services.AddScoped<StockAlerts>();
        services.AddJobHandler<NotifyBackInStockHandler>(NotifyBackInStockHandler.Type, TimeSpan.FromMinutes(2), maxConcurrency: 1);
        services.AddRecurringJob(NotifyBackInStockHandler.Type, NotifyBackInStockHandler.Every);
        return services;
    }

    public static IEndpointRouteBuilder MapInventory(this IEndpointRouteBuilder app)
    {
        InventoryEndpoints.Map(app.MapGroup("/api/v1/admin/inventory").RequireRateLimiting(PublicRateLimiting.PolicyName));
        StockAlertEndpoints.Map(app.MapGroup("/api/v1/account/stock-alerts").RequireCustomer().RequireRateLimiting(PublicRateLimiting.PolicyName));
        return app;
    }
}
