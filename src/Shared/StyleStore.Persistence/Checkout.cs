namespace StyleStore.Persistence;

/// <summary>A bag line with today's price and stock, as checkout needs it. <see cref="Problem"/> as in the bag (null when it can be bought).</summary>
public sealed record CheckoutCartLine(
    Guid VariantId, Guid ProductId, string Title, string Colour, string Size, string Sku, string HsnCode, int Quantity, long UnitPriceMinor,
    long? CompareAtMinor, string? Problem);

public sealed record CheckoutCart(Guid CartId, string? CouponCode, IReadOnlyList<CheckoutCartLine> Lines);

/// <summary>The customer's bag for checkout (owned by the Cart module).</summary>
public interface ICheckoutCart
{
    Task<CheckoutCart?> LoadAsync(Guid customerId, CancellationToken cancellationToken = default);

    /// <summary>After an order: takes the bought units out of the bag and drops its coupon, in the caller's transaction.</summary>
    Task RemovePurchasedAsync(Guid cartId, IReadOnlyList<(Guid VariantId, int Quantity)> bought, CancellationToken cancellationToken = default);
}

/// <summary>A delivery address snapshot (stored on the order as JSON). <see cref="Phone"/> is E.164.</summary>
public sealed record DeliveryAddress(
    string Name, string Phone, string Line1, string? Line2, string? Landmark, string City, string StateCode, string State, string Pincode);

public sealed record CustomerContact(string Phone, string? Name, string? Email);

/// <summary>Customer details for checkout (owned by the Identity module).</summary>
public interface ICustomerDirectory
{
    Task<DeliveryAddress?> FindAddressAsync(Guid customerId, Guid addressId, CancellationToken cancellationToken = default);

    Task<CustomerContact?> GetContactAsync(Guid customerId, CancellationToken cancellationToken = default);
}

/// <summary>Whether a pincode gets deliveries and COD (owned by the Shipping module). Null when nobody can tell right now.</summary>
public sealed record DeliveryAnswer(bool Serviceable, bool Cod, DateOnly? EtaFrom, DateOnly? EtaTo);

public interface IDeliveryCheck
{
    Task<DeliveryAnswer?> CheckAsync(string pincode, CancellationToken cancellationToken = default);
}

/// <summary>
/// Stock held for checkout sessions (owned by the Inventory module, LLD section 11). Every change is one conditional UPDATE
/// per line, in ascending variant order, inside the caller's transaction.
/// </summary>
public interface IStockReservations
{
    /// <returns>Null when every line was reserved; otherwise the first variant that did not have enough (nothing is then
    /// changed once the caller rolls back).</returns>
    Task<Guid?> ReserveAsync(Guid checkoutSessionId, IReadOnlyList<(Guid VariantId, int Quantity)> lines, DateTimeOffset expiresAt, CancellationToken cancellationToken = default);

    /// <summary>Turns the session's active reservations into sales: on-hand and reserved both go down.</summary>
    Task CommitAsync(Guid checkoutSessionId, CancellationToken cancellationToken = default);

    /// <summary>Gives the session's active reservations back. Safe to call twice.</summary>
    Task ReleaseAsync(Guid checkoutSessionId, CancellationToken cancellationToken = default);
}

/// <summary>What a stored Idempotency-Key says about a request (LLD section 7).</summary>
public enum IdempotencyState
{
    /// <summary>First time: go ahead, then call Complete.</summary>
    New,

    /// <summary>Same key, same body, finished before: send the stored response.</summary>
    Replay,

    /// <summary>Same key with a different body: 409 IDEMPOTENCY_CONFLICT.</summary>
    Conflict,

    /// <summary>Same key, still running (a double click): 409, try again shortly.</summary>
    InProgress,
}

public sealed record IdempotencyBegin(IdempotencyState State, int? StatusCode = null, string? ResponseJson = null);

/// <summary>platform.idempotency_keys: a key's request hash and response, kept for 24 hours.</summary>
public interface IIdempotencyStore
{
    Task<IdempotencyBegin> BeginAsync(Guid key, string scope, byte[] requestHash, CancellationToken cancellationToken = default);

    Task CompleteAsync(Guid key, string scope, int statusCode, string responseJson, CancellationToken cancellationToken = default);

    /// <summary>Forgets the key after a failure worth retrying (a 5xx), so the same key can be used again.</summary>
    Task AbandonAsync(Guid key, string scope, CancellationToken cancellationToken = default);
}
