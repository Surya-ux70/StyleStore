namespace StyleStore.Identity.Domain;

/// <summary>One OTP sent to a phone. Only a hash of the code is kept; the code itself is never stored or logged.</summary>
public sealed class OtpRequest
{
    public Guid Id { get; set; }

    /// <summary>E.164, same form as <see cref="Customer.Phone"/>.</summary>
    public required string Phone { get; set; }

    /// <summary>HMAC-SHA256 of the code, keyed with Auth:OtpHmacKey.</summary>
    public required byte[] CodeHash { get; set; }

    /// <summary>Wrong guesses so far.</summary>
    public int Attempts { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>Set when the code was used successfully; a code works once.</summary>
    public DateTimeOffset? ConsumedAt { get; set; }

    /// <summary>Set when the guesses ran out: the phone can neither verify nor request a new code until then.</summary>
    public DateTimeOffset? LockedUntil { get; set; }

    /// <summary>Caller's address, for the per-IP limit.</summary>
    public System.Net.IPAddress? Ip { get; set; }
}
