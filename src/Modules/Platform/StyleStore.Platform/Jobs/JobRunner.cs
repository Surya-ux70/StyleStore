using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Platform.Jobs;

/// <summary>
/// Runs platform.jobs (LLD section 15). Claims due jobs with FOR UPDATE SKIP LOCKED, so several workers never take the same
/// job; sets status running with a lock that expires after the type's timeout; on success marks it done and frees its
/// dedupe key; on failure retries after 30 s × 2^attempts (±20 % jitter) until max_attempts, then marks it failed. A janitor
/// re-queues jobs whose lock expired (a worker that crashed mid-job). Each job type has its own concurrency limit.
/// </summary>
public sealed class JobRunner(
    NpgsqlDataSource dataSource, IServiceScopeFactory scopes, IEnumerable<JobHandlerRegistration> registrations, IClock clock,
    ILogger<JobRunner> logger, IEnumerable<RecurringJob>? recurring = null)
{
    public static readonly TimeSpan BackoffBase = TimeSpan.FromSeconds(30);
    private const int MaxErrorLength = 1000;

    private readonly Dictionary<string, JobHandlerRegistration> _byType = registrations.ToDictionary(r => r.JobType);
    private readonly Dictionary<string, SemaphoreSlim> _slots = registrations.ToDictionary(r => r.JobType, r => new SemaphoreSlim(r.MaxConcurrency));
    private readonly List<RecurringJob> _recurring = [.. recurring ?? []];
    private readonly Dictionary<string, DateTimeOffset> _nextRecurring = [];

    public IReadOnlyCollection<string> JobTypes => _byType.Keys;

    /// <summary>Queues each recurring job that is due (all of them on the first call). Returns how many were queued.</summary>
    public async Task<int> EnqueueRecurringAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        var queued = 0;
        foreach (var job in _recurring.Where(j => _byType.ContainsKey(j.JobType)))
        {
            if (_nextRecurring.TryGetValue(job.JobType, out var next) && now < next)
            {
                continue;
            }

            await using var scope = scopes.CreateAsyncScope();
            if (await scope.ServiceProvider.GetRequiredService<IJobQueue>().EnqueueAsync(job.JobType, new { }, new JobOptions(job.DedupeKey), cancellationToken))
            {
                queued++;
            }

            _nextRecurring[job.JobType] = now + job.Every;
        }

        return queued;
    }

    /// <summary>
    /// One pass: claims as many due jobs as there are free slots and starts them. Returns the started tasks (the hosted
    /// service lets them run on; tests await them).
    /// </summary>
    public async Task<IReadOnlyList<Task>> StartDueAsync(CancellationToken stoppingToken)
    {
        var started = new List<Task>();
        foreach (var (type, registration) in _byType)
        {
            var slots = _slots[type];
            var free = slots.CurrentCount;
            if (free == 0)
            {
                continue;
            }

            foreach (var job in await ClaimAsync(type, free, registration.Timeout, stoppingToken))
            {
                await slots.WaitAsync(stoppingToken);
                started.Add(Task.Run(async () =>
                {
                    try
                    {
                        await ExecuteAsync(job, registration, stoppingToken);
                    }
                    finally
                    {
                        slots.Release();
                    }
                }, CancellationToken.None));
            }
        }

        return started;
    }

    /// <summary>Runs every due job, and any that become due while running, until none are left (tests and one-off runs).</summary>
    public async Task<int> DrainAsync(CancellationToken cancellationToken = default)
    {
        var total = 0;
        for (var pass = 0; pass < 1000; pass++)
        {
            var started = await StartDueAsync(cancellationToken);
            if (started.Count == 0)
            {
                return total;
            }

            total += started.Count;
            await Task.WhenAll(started);
        }

        return total;
    }

    /// <summary>Re-queues (or fails, if out of attempts) jobs whose worker stopped before finishing.</summary>
    public async Task<int> RecoverAbandonedAsync(CancellationToken cancellationToken = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        return await conn.ExecuteAsync(new CommandDefinition(
            """
            UPDATE platform.jobs
               SET status = CASE WHEN attempts >= max_attempts THEN 'failed' ELSE 'queued' END,
                   dedupe_key = CASE WHEN attempts >= max_attempts THEN NULL ELSE dedupe_key END,
                   locked_until = NULL,
                   last_error = 'The worker stopped before the job finished.'
             WHERE status = 'running' AND locked_until < @now
            """, new { now = clock.UtcNow }, cancellationToken: cancellationToken));
    }

    private async Task<IReadOnlyList<ClaimedJob>> ClaimAsync(string type, int limit, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        var rows = await conn.QueryAsync<ClaimedJob>(new CommandDefinition(
            """
            UPDATE platform.jobs j
               SET status = 'running', attempts = j.attempts + 1, locked_until = @lockedUntil
             WHERE j.id IN (SELECT id FROM platform.jobs
                             WHERE status = 'queued' AND type = @type AND run_after <= @now
                             ORDER BY run_after
                             LIMIT @limit
                             FOR UPDATE SKIP LOCKED)
            RETURNING j.id AS Id, j.type AS Type, j.payload::text AS PayloadJson, j.attempts AS Attempts, j.max_attempts AS MaxAttempts
            """,
            new { type, now, limit, lockedUntil = now + timeout + TimeSpan.FromSeconds(30) },
            cancellationToken: cancellationToken));
        return rows.ToList();
    }

    private async Task ExecuteAsync(ClaimedJob job, JobHandlerRegistration registration, CancellationToken stoppingToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeout.CancelAfter(registration.Timeout);
        string? error = null;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var handler = (IJobHandler)scope.ServiceProvider.GetRequiredService(registration.HandlerType);
            await handler.HandleAsync(new JobContext(job.Id, job.PayloadJson, job.Attempts), timeout.Token);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return; // shutting down: the janitor re-queues it when the lock expires
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            error = $"Timed out after {registration.Timeout.TotalSeconds:0} s.";
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }

        await using var conn = await dataSource.OpenConnectionAsync(CancellationToken.None);
        if (error is null)
        {
            await conn.ExecuteAsync(
                "UPDATE platform.jobs SET status = 'done', locked_until = NULL, dedupe_key = NULL, last_error = NULL WHERE id = @id",
                new { id = job.Id });
            return;
        }

        var giveUp = job.Attempts >= job.MaxAttempts;
        var jitter = 0.8 + (Random.Shared.NextDouble() * 0.4);
        var retryAt = clock.UtcNow + TimeSpan.FromSeconds(BackoffBase.TotalSeconds * Math.Pow(2, job.Attempts) * jitter);
        await conn.ExecuteAsync(
            """
            UPDATE platform.jobs
               SET status = @status, run_after = @retryAt, locked_until = NULL, last_error = @error,
                   dedupe_key = CASE WHEN @giveUp THEN NULL ELSE dedupe_key END
             WHERE id = @id
            """,
            new { id = job.Id, status = giveUp ? "failed" : "queued", retryAt, error = error.Length > MaxErrorLength ? error[..MaxErrorLength] : error, giveUp });

        if (giveUp)
        {
            logger.LogError("Job {JobId} ({Type}) failed after {Attempts} attempts: {Error}", job.Id, job.Type, job.Attempts, error);
        }
        else
        {
            logger.LogWarning("Job {JobId} ({Type}) attempt {Attempt} failed, retrying at {RetryAt}: {Error}", job.Id, job.Type, job.Attempts, retryAt, error);
        }
    }

    private sealed class ClaimedJob
    {
        public Guid Id { get; set; }

        public string Type { get; set; } = "";

        public string PayloadJson { get; set; } = "{}";

        public int Attempts { get; set; }

        public int MaxAttempts { get; set; }
    }
}
