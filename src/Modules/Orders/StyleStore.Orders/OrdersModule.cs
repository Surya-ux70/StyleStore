using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using StyleStore.Orders.Checkout;
using StyleStore.Orders.Endpoints;
using StyleStore.Orders.Infrastructure;
using StyleStore.Orders.Jobs;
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
        services.AddScoped<OrderQueries>();
        services.AddScoped<IOutboxHandler, OrderPlacedHandler>();
        services.AddScoped<IOutboxHandler, OrderCancelledHandler>();
        services.AddScoped<IOutboxHandler, CheckoutRefundedHandler>();
        services.AddJobHandler<FinalizeCheckoutHandler>(SharedJobs.FinalizeCheckout, TimeSpan.FromSeconds(30));
        services.AddJobHandler<ReleaseExpiredReservationsHandler>(ReleaseExpiredReservationsHandler.Type, TimeSpan.FromMinutes(1), maxConcurrency: 1);
        services.AddRecurringJob(ReleaseExpiredReservationsHandler.Type, TimeSpan.FromMinutes(1));
        services.AddJobHandler<ReconcilePaymentsHandler>(ReconcilePaymentsHandler.Type, TimeSpan.FromMinutes(2), maxConcurrency: 1);
        services.AddRecurringJob(ReconcilePaymentsHandler.Type, TimeSpan.FromMinutes(15));
        services.AddJobHandler<CancelUnconfirmedCodHandler>(CancelUnconfirmedCodHandler.Type, TimeSpan.FromMinutes(1), maxConcurrency: 1);
        services.AddRecurringJob(CancelUnconfirmedCodHandler.Type, TimeSpan.FromMinutes(15));
        return services;
    }

    public static IEndpointRouteBuilder MapOrders(this IEndpointRouteBuilder app)
    {
        CheckoutEndpoints.Map(app.MapGroup("/api/v1/checkout").RequireCustomer().RequireRateLimiting(PublicRateLimiting.CheckoutPolicyName).NeverCache());
        AccountOrderEndpoints.Map(app.MapGroup("/api/v1/account/orders").RequireCustomer().RequireRateLimiting(PublicRateLimiting.PolicyName));
        return app;
    }
}
