using System.Text.Json;
using StyleStore.Persistence;
using StyleStore.Platform.Domain;
using StyleStore.SharedKernel;

namespace StyleStore.Platform.Services;

/// <summary>Adds audit rows to the request's DbContext; they are written by the caller's SaveChanges.</summary>
public sealed class EfAuditLog(CommerceDbContext db, IClock clock) : IAuditLog
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public int RecordedCount { get; private set; }

    public void Record(string actor, string action, string entity, string? entityId, object? before = null, object? after = null)
    {
        db.Add(new AuditLogEntry
        {
            Actor = actor,
            Action = action,
            Entity = entity,
            EntityId = entityId,
            BeforeJson = before is null ? null : JsonSerializer.Serialize(before, Json),
            AfterJson = after is null ? null : JsonSerializer.Serialize(after, Json),
            CreatedAt = clock.UtcNow,
        });
        RecordedCount++;
    }
}

/// <summary>Adds outbox rows to the request's DbContext; they are written by the caller's SaveChanges.</summary>
public sealed class EfOutbox(CommerceDbContext db, IClock clock) : IOutbox
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public void Enqueue(string type, object payload) =>
        db.Add(new OutboxMessage
        {
            Id = Guid.CreateVersion7(),
            Type = type,
            PayloadJson = JsonSerializer.Serialize(payload, Json),
            OccurredAt = clock.UtcNow,
        });
}
