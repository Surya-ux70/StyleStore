using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using StyleStore.Persistence;
using StyleStore.Pricing.Admin;
using StyleStore.Pricing.Endpoints;
using StyleStore.Pricing.Infrastructure;
using StyleStore.Web;

namespace StyleStore.Pricing;

/// <summary>Pricing (LLD sections 5 and 8): coupons and the delivery fee rule, used by the bag and by checkout.</summary>
public static class PricingModule
{
    public static IServiceCollection AddPricing(this IServiceCollection services)
    {
        services.AddSingleton<IModelContribution, PricingModelContribution>();
        services.AddScoped<IPricingEngine, PricingEngine>();
        services.AddScoped<CouponAdmin>();
        services.AddOptions<TaxOptions>().BindConfiguration(TaxOptions.Section);
        services.AddSingleton<ITaxCalculator, GstCalculator>();
        return services;
    }

    public static IEndpointRouteBuilder MapPricing(this IEndpointRouteBuilder app)
    {
        CouponAdminEndpoints.Map(app.MapGroup("/api/v1/admin/coupons").RequireRateLimiting(PublicRateLimiting.PolicyName));
        return app;
    }
}
