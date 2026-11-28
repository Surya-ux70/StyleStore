namespace StyleStore.Persistence;

/// <summary>
/// Records an admin action in platform.audit_log: who, what, which record, before and after (LLD section 17).
/// The row is added to the current <see cref="CommerceDbContext"/>, so it is saved in the same transaction as the change
/// it describes: no change without its audit row, and no audit row for a change that rolled back.
/// </summary>
public interface IAuditLog
{
    /// <param name="actor">"admin:{id}", "cli" or "system".</param>
    /// <param name="action">Dotted verb, e.g. "admin.invited", "admin.role_changed".</param>
    /// <param name="before">Serialised to JSON; never pass secrets (passwords, hashes, tokens).</param>
    void Record(string actor, string action, string entity, string? entityId, object? before = null, object? after = null);

    /// <summary>How many rows this instance (one per request) has recorded. Used to catch admin writes that forget to audit.</summary>
    int RecordedCount { get; }
}

/// <summary>
/// Queues a domain event in platform.outbox_messages, in the same transaction as the change (LLD section 5). The worker's
/// dispatcher delivers it to the handlers for its type.
/// </summary>
public interface IOutbox
{
    void Enqueue(string type, object payload);
}
