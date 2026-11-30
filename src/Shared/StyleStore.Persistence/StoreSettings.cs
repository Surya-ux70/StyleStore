namespace StyleStore.Persistence;

/// <summary>
/// Delivery fee rule (Build Plan M5: "free above a threshold, flat fee below"). The fee applies when the bag, after coupon
/// discounts, is below <see cref="FreeAboveMinor"/>. A threshold of 0 means delivery is always free.
/// </summary>
public sealed record ShippingSettings(long FreeAboveMinor, long FeeMinor)
{
    public const string Key = "shipping";

    public static ShippingSettings Default { get; } = new(99_900, 7_900);
}

/// <summary>
/// Cash on delivery rules (LLD section 9, Build Plan M5 "COD rules engine"). Pincodes must also allow COD (shipping data).
/// </summary>
/// <param name="Enabled">False turns COD off for everyone.</param>
/// <param name="MaxOrderMinor">COD is offered only up to this order total (after discounts and delivery, before the COD fee).</param>
/// <param name="FeeMinor">Added to COD orders; 0 for none.</param>
/// <param name="MaxRefusedDeliveries">Customers with this many COD orders refused at the door (returned to origin) can no longer use COD.</param>
/// <param name="MaxOrdersPerPhonePerDay">COD orders one phone may place in a day (IST).</param>
/// <param name="ConfirmAboveMinor">COD orders above this total wait for the customer to confirm; null for none.</param>
/// <param name="ConfirmFirstOrder">A customer's first COD order waits for confirmation.</param>
public sealed record CodSettings(
    bool Enabled, long MaxOrderMinor, long FeeMinor, int MaxRefusedDeliveries, int MaxOrdersPerPhonePerDay, long? ConfirmAboveMinor, bool ConfirmFirstOrder)
{
    public const string Key = "cod";

    public static CodSettings Default { get; } = new(true, 500_000, 4_900, 2, 2, null, false);
}

/// <summary>
/// Store-wide rules the owner changes in the admin (platform.settings, one JSON value per key). A key with no row reads as
/// the default the caller passes, so a fresh database works without any setup.
/// </summary>
public interface IStoreSettings
{
    Task<T> GetAsync<T>(string key, T fallback, CancellationToken cancellationToken = default) where T : class;

    /// <summary>Saves the value in the caller's transaction (the caller writes the audit entry).</summary>
    Task SetAsync<T>(string key, T value, CancellationToken cancellationToken = default) where T : class;
}
