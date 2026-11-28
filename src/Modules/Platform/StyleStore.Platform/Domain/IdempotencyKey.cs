namespace StyleStore.Platform.Domain;

/// <summary>A stored Idempotency-Key and its response, kept for 24 hours. The key is unique per scope.</summary>
public sealed class IdempotencyKey
{
    public Guid Key { get; set; }

    public required string Scope { get; set; }

    public required byte[] RequestHash { get; set; }

    /// <summary>Raw JSON in a nullable jsonb column; null while the first request is still running.</summary>
    public string? ResponseJson { get; set; }

    public int? StatusCode { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
