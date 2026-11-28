namespace StyleStore.Platform.Domain;

/// <summary>Who did what to which record, with before and after values (platform.audit_log). Every admin write adds one.</summary>
public sealed class AuditLogEntry
{
    public long Id { get; set; }

    /// <summary>The admin who acted (user id or email).</summary>
    public required string Actor { get; set; }

    /// <summary>For example "product.update".</summary>
    public required string Action { get; set; }

    /// <summary>The kind of record, for example "product".</summary>
    public required string Entity { get; set; }

    /// <summary>The record's id, as text because ids are not all GUIDs.</summary>
    public string? EntityId { get; set; }

    /// <summary>Raw JSON in a nullable jsonb column.</summary>
    public string? BeforeJson { get; set; }

    /// <summary>Raw JSON in a nullable jsonb column.</summary>
    public string? AfterJson { get; set; }

    /// <summary>Set by the database default (now()).</summary>
    public DateTimeOffset CreatedAt { get; set; }
}
