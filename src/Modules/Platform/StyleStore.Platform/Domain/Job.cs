namespace StyleStore.Platform.Domain;

/// <summary>Stored as 'queued' | 'running' | 'done' | 'failed'. Queued must stay first (0): it is the column default.</summary>
public enum JobStatus
{
    Queued = 0,
    Running,
    Done,
    Failed,
}

/// <summary>A background job in the PostgreSQL-backed queue (platform.jobs).</summary>
public sealed class Job
{
    public Guid Id { get; set; }

    public required string Type { get; set; }

    /// <summary>Raw JSON in a jsonb column.</summary>
    public string PayloadJson { get; set; } = "{}";

    public JobStatus Status { get; set; } = JobStatus.Queued;

    public int Attempts { get; set; }

    public int MaxAttempts { get; set; } = 3;

    /// <summary>Earliest time the job may run. Set it explicitly for delayed jobs.</summary>
    public DateTimeOffset RunAfter { get; set; }

    public DateTimeOffset? LockedUntil { get; set; }

    public string? LastError { get; set; }

    /// <summary>When set, at most one job with this key can exist.</summary>
    public string? DedupeKey { get; set; }
}
