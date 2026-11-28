namespace StyleStore.SharedKernel;

/// <summary>Cookie that carries a guest's bag token (LLD: "cart cookie"). The Cart module (M5) owns it; sign-in only reads it.</summary>
public static class GuestCartCookie
{
    public const string Name = "ss_cart";
}

/// <summary>
/// Runs after a shopper signs in. The Cart module implements this to merge the guest bag into the customer's bag.
/// Handlers must be quick and must not assume they are the only ones; a handler that throws is logged and ignored,
/// because a shopper must never be locked out by a problem in something else.
/// </summary>
public interface ICustomerSignInHandler
{
    /// <param name="guestCartToken">Value of the <see cref="GuestCartCookie.Name"/> cookie, or null if the shopper had no bag.</param>
    Task OnSignedInAsync(Guid customerId, string? guestCartToken, CancellationToken cancellationToken = default);
}
