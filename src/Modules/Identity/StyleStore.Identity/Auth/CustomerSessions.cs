using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using StyleStore.Identity.Domain;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Identity.Auth;

/// <summary>Creates and revokes sign-in sessions. The cookie holds a random token; the database holds only its SHA-256 hash.</summary>
public sealed class CustomerSessions(CommerceDbContext db, IClock clock)
{
    private const int MaxUserAgentLength = 300;

    public static byte[] HashToken(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    public async Task<(string Token, DateTimeOffset ExpiresAt)> CreateAsync(
        Guid customerId, IPAddress? ip, string? userAgent, CancellationToken cancellationToken = default)
    {
        var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var now = clock.UtcNow;
        var expires = now + AuthConstants.SessionLifetime;

        db.Add(new CustomerSession
        {
            Id = Guid.CreateVersion7(),
            CustomerId = customerId,
            TokenHash = HashToken(token),
            CreatedAt = now,
            LastSeenAt = now,
            ExpiresAt = expires,
            Ip = ip,
            UserAgent = userAgent is { Length: > MaxUserAgentLength } ? userAgent[..MaxUserAgentLength] : userAgent,
        });
        await db.SaveChangesAsync(cancellationToken);
        return (token, expires);
    }

    /// <summary>Ends the session that belongs to this cookie value. Unknown or already ended sessions are ignored.</summary>
    public async Task RevokeAsync(string token, CancellationToken cancellationToken = default)
    {
        var hash = HashToken(token);
        var now = clock.UtcNow;
        await db.Set<CustomerSession>()
            .Where(s => s.TokenHash == hash && s.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now), cancellationToken);
    }
}
