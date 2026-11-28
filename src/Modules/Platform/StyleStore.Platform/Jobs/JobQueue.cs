using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Platform.Jobs;

/// <summary>
/// Inserts into platform.jobs through the request's DbContext, so it joins the caller's transaction. Dedupe uses the unique
/// index on dedupe_key: a live job keeps its key, and a finished one clears it, so the same key can be queued again later.
/// </summary>
public sealed class JobQueue(CommerceDbContext db, IClock clock) : IJobQueue
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<bool> EnqueueAsync(string type, object payload, JobOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new JobOptions();
        var runAfter = clock.UtcNow + (options.Delay ?? TimeSpan.Zero);
        var json = JsonSerializer.Serialize(payload, Json);
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO platform.jobs (id, type, payload, status, attempts, max_attempts, run_after, dedupe_key)
            VALUES ({Guid.CreateVersion7()}, {type}, {json}::jsonb, 'queued', 0, {options.MaxAttempts}, {runAfter}, {options.DedupeKey})
            ON CONFLICT (dedupe_key) DO NOTHING
            """,
            cancellationToken);
        return inserted == 1;
    }
}
