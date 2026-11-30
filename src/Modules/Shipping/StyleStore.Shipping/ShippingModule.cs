using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using StyleStore.Persistence;
using StyleStore.Shipping.Infrastructure;
using StyleStore.Shipping.Serviceability;
using StyleStore.Web;

namespace StyleStore.Shipping;

/// <summary>
/// Shipping (LLD section 13). M4: the pincode check (GET /shipping/serviceability) over shipping.pincodes, answered by
/// <see cref="FakeServiceabilityProvider"/>. Shiprocket, shipping fees and shipments arrive in M5 and M6.
/// </summary>
public static class ShippingModule
{
    public static IServiceCollection AddShipping(this IServiceCollection services)
    {
        services.AddSingleton<IModelContribution, ShippingModelContribution>();
        services.AddSingleton<IServiceabilityProvider, FakeServiceabilityProvider>();
        services.AddScoped<ServiceabilityService>();
        services.AddScoped<IDeliveryCheck, DeliveryCheck>();
        return services;
    }

    public static IEndpointRouteBuilder MapShipping(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/shipping").RequireRateLimiting(PublicRateLimiting.PolicyName);
        group.MapGet("/serviceability", async (string? pincode, ServiceabilityService service, CancellationToken ct) =>
        {
            var (outcome, result) = await service.CheckAsync(pincode, ct);
            return outcome switch
            {
                ServiceabilityOutcome.Ok => Results.Ok(result),
                ServiceabilityOutcome.Invalid => ApiProblems.Validation(
                    new Dictionary<string, string[]> { ["pincode"] = ["Enter a 6-digit pincode."] }, "Check the pincode"),
                _ => ApiProblems.Create(
                    StatusCodes.Status503ServiceUnavailable, ApiErrorCodes.ShippingUnavailable, "Delivery dates are not available right now. Try again in a minute."),
            };
        }).CachePublicly();
        return app;
    }
}
