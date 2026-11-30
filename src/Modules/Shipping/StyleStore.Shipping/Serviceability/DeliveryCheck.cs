using StyleStore.Persistence;

namespace StyleStore.Shipping.Serviceability;

/// <summary><see cref="IDeliveryCheck"/> for checkout, over the same cached pincode data as the product page.</summary>
public sealed class DeliveryCheck(ServiceabilityService serviceability) : IDeliveryCheck
{
    public async Task<DeliveryAnswer?> CheckAsync(string pincode, CancellationToken cancellationToken = default)
    {
        var (outcome, result) = await serviceability.CheckAsync(pincode, cancellationToken);
        return outcome switch
        {
            ServiceabilityOutcome.Ok => new DeliveryAnswer(result!.Serviceable, result.Cod, result.EtaFrom, result.EtaTo),
            ServiceabilityOutcome.Invalid => new DeliveryAnswer(false, false, null, null),
            _ => null,
        };
    }
}
