using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StyleStore.Migrations;
using StyleStore.Persistence;
using StyleStore.Platform;
using StyleStore.Platform.Jobs;
using StyleStore.SharedKernel;

namespace StyleStore.IntegrationTests;

/// <summary>The worker's job runner against a real database: dedupe, delay, retries with backoff, timeouts, concurrency, crashes.</summary>
public class JobRunnerTests
{
    public sealed class Probe
    {
        public ConcurrentQueue<string> Ran { get; } = new();

        public int FailuresLeft;

        public int Running;

        public int MaxRunning;
    }

    public sealed class RecordingHandler(Probe probe) : IJobHandler
    {
        public Task HandleAsync(JobContext job, CancellationToken cancellationToken)
        {
            probe.Ran.Enqueue(job.PayloadJson);
            if (Interlocked.Decrement(ref probe.FailuresLeft) >= 0)
            {
                throw new InvalidOperationException($"planned failure on attempt {job.Attempt}");
            }

            return Task.CompletedTask;
        }
    }

    public sealed class SlowHandler(Probe probe) : IJobHandler
    {
        public async Task HandleAsync(JobContext job, CancellationToken cancellationToken)
        {
            var now = Interlocked.Increment(ref probe.Running);
            int seen;
            while ((seen = probe.MaxRunning) < now && Interlocked.CompareExchange(ref probe.MaxRunning, now, seen) != seen)
            {
            }

            await Task.Delay(150, cancellationToken);
            Interlocked.Decrement(ref probe.Running);
            probe.Ran.Enqueue(job.PayloadJson);
        }
    }

    public sealed class HangingHandler : IJobHandler
    {
        public Task HandleAsync(JobContext job, CancellationToken cancellationToken) => Task.Delay(Timeout.Infinite, cancellationToken);
    }

    private sealed class Worker : IAsyncDisposable
    {
        private readonly ServiceProvider _services;

        public Worker(string connectionString, FakeClock clock, Probe probe)
        {
            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Default"] = connectionString }).Build());
            services.AddLogging(b => b.SetMinimumLevel(LogLevel.None));
            services.AddSingleton<IClock>(clock);
            services.AddSingleton(probe);
            services.AddPersistence();
            services.AddPlatform();
            services.AddJobHandler<RecordingHandler>("Record", TimeSpan.FromSeconds(10));
            services.AddJobHandler<SlowHandler>("Slow", TimeSpan.FromSeconds(10), maxConcurrency: 2);
            services.AddJobHandler<HangingHandler>("Hang", TimeSpan.FromMilliseconds(200));
            services.AddJobRunner();
            _services = services.BuildServiceProvider();
        }

        public JobRunner Runner => _services.GetRequiredService<JobRunner>();

        public async Task<bool> EnqueueAsync(string type, object payload, JobOptions? options = null)
        {
            using var scope = _services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<IJobQueue>().EnqueueAsync(type, payload, options);
        }

        public IServiceScope Scope() => _services.CreateScope();

        public ValueTask DisposeAsync() => _services.DisposeAsync();
    }

    private static async Task<TempDatabase> MigratedAsync()
    {
        var database = await TempDatabase.CreateAsync();
        await using var context = CommerceDbContextFactory.Create(database.ConnectionString);
        await context.Database.MigrateAsync();
        return database;
    }

    private static Task<List<(string Status, int Attempts, string? DedupeKey, string? Error, DateTime RunAfter)>> Jobs(TempDatabase db) =>
        TestDb.QueryAsync(db.ConnectionString,
            "SELECT status, attempts, dedupe_key, last_error, run_after FROM platform.jobs ORDER BY run_after",
            r => (r.GetString(0), r.GetInt32(1), r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetDateTime(4)));

    [Fact]
    public async Task A_job_runs_once_and_is_marked_done_with_its_dedupe_key_freed()
    {
        await using var db = await MigratedAsync();
        var probe = new Probe();
        await using var worker = new Worker(db.ConnectionString, new FakeClock(), probe);
        await worker.EnqueueAsync("Record", new { n = 1 }, new JobOptions(DedupeKey: "record:1"));

        Assert.Equal(1, await worker.Runner.DrainAsync());
        Assert.Equal(0, await worker.Runner.DrainAsync());

        Assert.Single(probe.Ran);
        Assert.Equal(1, System.Text.Json.JsonDocument.Parse(probe.Ran.Single()).RootElement.GetProperty("n").GetInt32());
        Assert.Equal(("done", 1, (string?)null, (string?)null), (await Jobs(db)).Select(j => (j.Status, j.Attempts, j.DedupeKey, j.Error)).Single());
    }

    [Fact]
    public async Task A_live_job_with_the_same_dedupe_key_absorbs_new_requests_until_it_finishes()
    {
        await using var db = await MigratedAsync();
        await using var worker = new Worker(db.ConnectionString, new FakeClock(), new Probe());

        Assert.True(await worker.EnqueueAsync("Record", new { }, new JobOptions(DedupeKey: "facets:abc")));
        Assert.False(await worker.EnqueueAsync("Record", new { }, new JobOptions(DedupeKey: "facets:abc")));
        Assert.Single(await Jobs(db));

        await worker.Runner.DrainAsync();
        Assert.True(await worker.EnqueueAsync("Record", new { }, new JobOptions(DedupeKey: "facets:abc"))); // free again once done
        Assert.Equal(2, (await Jobs(db)).Count);
    }

    [Fact]
    public async Task A_delayed_job_waits_for_its_time()
    {
        await using var db = await MigratedAsync();
        var clock = new FakeClock();
        var probe = new Probe();
        await using var worker = new Worker(db.ConnectionString, clock, probe);
        await worker.EnqueueAsync("Record", new { }, new JobOptions(Delay: TimeSpan.FromSeconds(30)));

        Assert.Equal(0, await worker.Runner.DrainAsync());
        clock.Advance(TimeSpan.FromSeconds(31));
        Assert.Equal(1, await worker.Runner.DrainAsync());
        Assert.Single(probe.Ran);
    }

    [Fact]
    public async Task A_failing_job_is_retried_with_growing_backoff_then_marked_failed_with_the_reason()
    {
        await using var db = await MigratedAsync();
        var clock = new FakeClock();
        var probe = new Probe { FailuresLeft = 10 };
        await using var worker = new Worker(db.ConnectionString, clock, probe);
        await worker.EnqueueAsync("Record", new { }, new JobOptions(DedupeKey: "doomed", MaxAttempts: 3));

        await worker.Runner.DrainAsync();
        var first = (await Jobs(db)).Single();
        Assert.Equal(("queued", 1), (first.Status, first.Attempts));
        Assert.Contains("planned failure on attempt 1", first.Error);
        var wait = (new DateTimeOffset(first.RunAfter, TimeSpan.Zero) - clock.UtcNow).TotalSeconds;
        Assert.InRange(wait, 60 * 0.8 - 1, 60 * 1.2 + 1); // 30 s × 2^1, ±20 %

        clock.Advance(TimeSpan.FromMinutes(2));
        await worker.Runner.DrainAsync();
        var second = (await Jobs(db)).Single();
        Assert.Equal(("queued", 2), (second.Status, second.Attempts));
        Assert.InRange((new DateTimeOffset(second.RunAfter, TimeSpan.Zero) - clock.UtcNow).TotalSeconds, 120 * 0.8 - 1, 120 * 1.2 + 1);

        clock.Advance(TimeSpan.FromMinutes(5));
        await worker.Runner.DrainAsync();
        var last = (await Jobs(db)).Single();
        Assert.Equal(("failed", 3, (string?)null), (last.Status, last.Attempts, last.DedupeKey));
        Assert.Contains("attempt 3", last.Error);

        clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(0, await worker.Runner.DrainAsync()); // failed jobs stay failed
    }

    [Fact]
    public async Task A_job_that_runs_too_long_is_stopped_and_counted_as_a_failure()
    {
        await using var db = await MigratedAsync();
        await using var worker = new Worker(db.ConnectionString, new FakeClock(), new Probe());
        await worker.EnqueueAsync("Hang", new { });

        await worker.Runner.DrainAsync();

        var job = (await Jobs(db)).Single();
        Assert.Equal("queued", job.Status);
        Assert.Contains("Timed out", job.Error);
    }

    [Fact]
    public async Task No_more_than_the_type_s_limit_run_at_once()
    {
        await using var db = await MigratedAsync();
        var probe = new Probe();
        await using var worker = new Worker(db.ConnectionString, new FakeClock(), probe);
        for (var i = 0; i < 6; i++)
        {
            await worker.EnqueueAsync("Slow", new { i });
        }

        var tasks = new List<Task>();
        for (var pass = 0; pass < 200 && probe.Ran.Count < 6; pass++)
        {
            tasks.AddRange(await worker.Runner.StartDueAsync(default));
            await Task.Delay(20);
        }

        await Task.WhenAll(tasks);
        Assert.Equal(6, probe.Ran.Count);
        Assert.Equal(2, probe.MaxRunning);
    }

    [Fact]
    public async Task Two_workers_never_run_the_same_job()
    {
        await using var db = await MigratedAsync();
        var clock = new FakeClock();
        var probe = new Probe();
        await using var a = new Worker(db.ConnectionString, clock, probe);
        await using var b = new Worker(db.ConnectionString, clock, probe);
        for (var i = 0; i < 40; i++)
        {
            await a.EnqueueAsync("Record", new { i });
        }

        await Task.WhenAll(a.Runner.DrainAsync(), b.Runner.DrainAsync());

        Assert.Equal(40, probe.Ran.Count);
        Assert.Equal(40, probe.Ran.Distinct().Count());
        Assert.All(await Jobs(db), j => Assert.Equal(("done", 1), (j.Status, j.Attempts)));
    }

    [Fact]
    public async Task The_janitor_requeues_jobs_a_crashed_worker_left_running_and_fails_those_out_of_attempts()
    {
        await using var db = await MigratedAsync();
        var clock = new FakeClock();
        await using var worker = new Worker(db.ConnectionString, clock, new Probe());
        await TestDb.ExecAsync(db.ConnectionString,
            """
            INSERT INTO platform.jobs (id, type, payload, status, attempts, max_attempts, locked_until, dedupe_key) VALUES
              (gen_random_uuid(), 'Record', '{}', 'running', 1, 3, @past, 'k1'),
              (gen_random_uuid(), 'Record', '{}', 'running', 3, 3, @past, 'k2'),
              (gen_random_uuid(), 'Record', '{}', 'running', 1, 3, @future, 'k3')
            """, ("past", clock.UtcNow.AddMinutes(-1)), ("future", clock.UtcNow.AddMinutes(5)));

        Assert.Equal(2, await worker.Runner.RecoverAbandonedAsync());

        var rows = await TestDb.QueryAsync(db.ConnectionString, "SELECT coalesce(dedupe_key, '-'), status FROM platform.jobs ORDER BY attempts, locked_until NULLS FIRST",
            r => (r.GetString(0), r.GetString(1)));
        Assert.Contains(("k1", "queued"), rows);
        Assert.Contains(("-", "failed"), rows);
        Assert.Contains(("k3", "running"), rows); // still within its time: not touched
    }

    [Fact]
    public async Task A_job_queued_in_a_transaction_that_rolls_back_never_exists()
    {
        await using var db = await MigratedAsync();
        await using var worker = new Worker(db.ConnectionString, new FakeClock(), new Probe());
        using var scope = worker.Scope();
        var context = scope.ServiceProvider.GetRequiredService<CommerceDbContext>();

        await using (var tx = await context.Database.BeginTransactionAsync())
        {
            await scope.ServiceProvider.GetRequiredService<IJobQueue>().EnqueueAsync("Record", new { });
            await tx.RollbackAsync();
        }

        Assert.Empty(await Jobs(db));
    }
}
