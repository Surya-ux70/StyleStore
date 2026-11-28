namespace StyleStore.Platform.Domain;

/// <summary>A domain event written in the same transaction as the change; the worker dispatches it.</summary>
public sealed class OutboxMessage
{
    public Guid Id { get; set; }

    public required string Type { get; set; }

    /// <summary>Raw JSON in a jsonb column.</summary>
    public string PayloadJson { get; set; } = "{}";

    public DateTimeOffset OccurredAt { get; set; }

    /// <summary>Null until dispatched.</summary>
    public DateTimeOffset? ProcessedAt { get; set; }

    public int Attempts { get; set; }

    public string? Error { get; set; }
}
