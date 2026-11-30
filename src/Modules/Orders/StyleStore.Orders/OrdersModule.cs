using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using StyleStore.Orders.Infrastructure;
using StyleStore.Persistence;

namespace StyleStore.Orders;

/// <summary>Orders and checkout (LLD sections 9 to 11): checkout sessions, order creation and the order state machine.</summary>
public static class OrdersModule
{
    public static IServiceCollection AddOrders(this IServiceCollection services)
    {
        services.AddSingleton<IModelContribution, OrdersModelContribution>();
        services.AddScoped<OrderNumbers>();
        return services;
    }

    public static IEndpointRouteBuilder MapOrders(this IEndpointRouteBuilder app) => app;
}
