using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using StyleStore.Cart.Endpoints;
using StyleStore.Cart.Infrastructure;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Cart;

/// <summary>
/// The bag (LLD sections 4 and 6). A guest's bag is found through the ss_cart cookie and joins the customer's bag at
/// sign-in. Prices and stock are read live on every request; coupons and shipping come from the Pricing rules.
/// </summary>
public static class CartModule
{
    public static IServiceCollection AddCart(this IServiceCollection services)
    {
        services.AddSingleton<IModelContribution, CartModelContribution>();
        services.AddScoped<CartService>();
        services.AddScoped<CartReader>();
        services.AddScoped<CartQueries>();
        services.AddScoped<CartCoupons>();
        services.AddScoped<ICheckoutCart, CheckoutCartReader>();
        services.AddSingleton<CartCookie>();
        services.AddScoped<ICustomerSignInHandler, CartMerge>();
        services.AddJobHandler<CleanupExpiredCartsHandler>(CleanupExpiredCartsHandler.Type, TimeSpan.FromMinutes(5), maxConcurrency: 1);
        services.AddRecurringJob(CleanupExpiredCartsHandler.Type, TimeSpan.FromDays(1));
        return services;
    }

    public static IEndpointRouteBuilder MapCart(this IEndpointRouteBuilder app) => app.MapCartEndpoints();
}
