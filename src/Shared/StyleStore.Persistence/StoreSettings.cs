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
/// Store-wide rules the owner changes in the admin (platform.settings, one JSON value per key). A key with no row reads as
/// the default the caller passes, so a fresh database works without any setup.
/// </summary>
public interface IStoreSettings
{
    Task<T> GetAsync<T>(string key, T fallback, CancellationToken cancellationToken = default) where T : class;

    /// <summary>Saves the value in the caller's transaction (the caller writes the audit entry).</summary>
    Task SetAsync<T>(string key, T value, CancellationToken cancellationToken = default) where T : class;
}
