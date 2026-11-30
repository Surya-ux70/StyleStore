namespace StyleStore.Platform.Domain;

/// <summary>A webhook call received from a provider (platform.webhook_events), kept once per provider and event id.</summary>
public sealed class WebhookEvent
{
    public required string Provider { get; set; }

    public required string EventId { get; set; }

    public required string PayloadJson { get; set; }

    public DateTimeOffset ReceivedAt { get; set; }

    public DateTimeOffset? ProcessedAt { get; set; }
}
