using System.Net;
using Microsoft.Extensions.Logging;
using StyleStore.Identity.Auth;
using StyleStore.SharedKernel;

namespace StyleStore.Identity.Customers;

public sealed record SignInResult(CustomerProfile Profile, string SessionToken, TimeSpan Lifetime);

/// <summary>
/// What happens after a code has been verified: find or create the customer, end any session the browser already had
/// (a new one is issued, so a session id planted before sign-in is worthless), start a session, and tell the
/// registered handlers, such as the cart merge. A handler that fails is logged and ignored.
/// </summary>
public sealed class SignInService(
    CustomerAccounts accounts, CustomerSessions sessions, IEnumerable<ICustomerSignInHandler> handlers, ILogger<SignInService> logger)
{
    public async Task<SignInResult> SignInAsync(
        string phone, IPAddress? ip, string? userAgent, string? previousSessionToken, string? guestCartToken,
        CancellationToken cancellationToken = default)
    {
        var customer = await accounts.FindOrCreateAsync(phone, cancellationToken);

        if (!string.IsNullOrEmpty(previousSessionToken))
        {
            await sessions.RevokeAsync(previousSessionToken, cancellationToken);
        }

        var (token, _) = await sessions.CreateAsync(customer.Id, ip, userAgent, cancellationToken);

        foreach (var handler in handlers)
        {
            try
            {
                await handler.OnSignedInAsync(customer.Id, guestCartToken, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Sign-in handler {Handler} failed for customer {CustomerId}; the sign-in continues",
                    handler.GetType().Name, customer.Id);
            }
        }

        logger.LogInformation("Customer {CustomerId} signed in ({Phone})", customer.Id, PhoneNumber.Mask(phone));
        return new SignInResult(CustomerAccounts.ToProfile(customer), token, AuthConstants.SessionLifetime);
    }
}
