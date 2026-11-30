using Microsoft.Extensions.DependencyInjection;
using StyleStore.Persistence;
using StyleStore.Pricing.Infrastructure;

namespace StyleStore.Pricing;

/// <summary>Pricing (LLD sections 5 and 8): coupons and the delivery fee rule, used by the bag and by checkout.</summary>
public static class PricingModule
{
    public static IServiceCollection AddPricing(this IServiceCollection services)
    {
        services.AddSingleton<IModelContribution, PricingModelContribution>();
        services.AddScoped<IPricingEngine, PricingEngine>();
        return services;
    }
}
