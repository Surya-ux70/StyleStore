namespace StyleStore.Shipping.Serviceability;

/// <summary>What the provider says about a pincode: where it is, whether couriers deliver there, COD, and days to deliver.</summary>
public sealed record ProviderAnswer(string? City, string? StateCode, bool Serviceable, bool Cod, int? EtaDaysMin, int? EtaDaysMax);

/// <summary>Raised when the provider cannot answer right now (outage, timeout). Not the shopper's fault.</summary>
public sealed class ShippingProviderUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The pincode lookup of the shipping provider (LLD section 13). <see cref="FakeServiceabilityProvider"/> serves local
/// development, tests and staging until Shiprocket is plugged in (M5).
/// </summary>
public interface IServiceabilityProvider
{
    /// <summary>The answer for a 6-digit pincode, or null when the pincode does not exist.</summary>
    Task<ProviderAnswer?> CheckAsync(string pincode, CancellationToken cancellationToken = default);
}
