namespace StyleStore.Identity.Domain;

/// <summary>A shopper. Created on their first successful OTP verification; the phone number is their identity.</summary>
public sealed class Customer
{
    public Guid Id { get; set; }

    /// <summary>Indian mobile number in E.164 form, "+91" followed by ten digits starting 6-9.</summary>
    public required string Phone { get; set; }

    public string? Name { get; set; }

    /// <summary>Lower case. Unique when set, so a later Google sign-in can link by verified email.</summary>
    public string? Email { get; set; }

    /// <summary>Raw JSON object in a jsonb column, e.g. {"shirt":"M","jeans":"32"}.</summary>
    public string SavedSizesJson { get; set; } = "{}";

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? LastLoginAt { get; set; }
}
