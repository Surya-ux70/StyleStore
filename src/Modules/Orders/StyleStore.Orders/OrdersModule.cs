using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using StyleStore.Orders.Checkout;
using StyleStore.Orders.Endpoints;
using StyleStore.Orders.Infrastructure;
using StyleStore.Persistence;
using StyleStore.Web;

namespace StyleStore.Orders;

/// <summary>Orders and checkout (LLD sections 9 to 11): checkout sessions, order creation and the order state machine.</summary>
public static class OrdersModule
{
    public static IServiceCollection AddOrders(this IServiceCollection services)
    {
        services.AddSingleton<IModelContribution, OrdersModelContribution>();
        services.AddScoped<OrderNumbers>();
        services.AddOptions<CheckoutOptions>().BindConfiguration("Razorpay");
        services.AddScoped<CodPolicy>();
        services.AddScoped<CheckoutService>();
        services.AddScoped<FinalizeCheckout>();
        services.AddScoped<ConfirmCheckout>();
        services.AddJobHandler<FinalizeCheckoutHandler>(SharedJobs.FinalizeCheckout, TimeSpan.FromSeconds(30));
        return services;
    }

    public static IEndpointRouteBuilder MapOrders(this IEndpointRouteBuilder app)
    {
        CheckoutEndpoints.Map(app.MapGroup("/api/v1/checkout").RequireCustomer().RequireRateLimiting(PublicRateLimiting.CheckoutPolicyName).NeverCache());
        return app;
    }
}
