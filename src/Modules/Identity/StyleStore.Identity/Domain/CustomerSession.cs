namespace StyleStore.Identity.Domain;

/// <summary>
/// A signed-in browser. The cookie carries a random token; only its SHA-256 hash is stored, so a database
/// leak cannot be replayed. Revoking a session (logout, "sign out everywhere") sets <see cref="RevokedAt"/>.
/// </summary>
public sealed class CustomerSession
{
    public Guid Id { get; set; }

    public Guid CustomerId { get; set; }

    public Customer? Customer { get; set; }

    public required byte[] TokenHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset LastSeenAt { get; set; }

    /// <summary>Pushed forward on use (30-day sliding window).</summary>
    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }

    public System.Net.IPAddress? Ip { get; set; }

    public string? UserAgent { get; set; }
}
