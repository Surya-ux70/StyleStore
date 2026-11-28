namespace StyleStore.Persistence;

/// <summary>
/// Reacts to one type of outbox event. Modules implement this for the events they care about; the
/// worker's dispatcher finds handlers by <see cref="EventType"/>. Handlers must be idempotent: an event
/// can be delivered more than once.
/// </summary>
public interface IOutboxHandler
{
    string EventType { get; }

    Task HandleAsync(Guid messageId, string payloadJson, CancellationToken cancellationToken);
}
