using Microsoft.Extensions.DependencyInjection;

namespace StyleStore.Persistence;

/// <param name="DedupeKey">While a job with this key is queued or running, enqueueing another does nothing (LLD section 15).</param>
/// <param name="Delay">Run no sooner than this; used to debounce (for example facet rebuilds, 30 s).</param>
public sealed record JobOptions(string? DedupeKey = null, TimeSpan? Delay = null, int MaxAttempts = 3);

/// <summary>
/// Adds work to platform.jobs for the worker. Runs in the caller's database transaction when there is one, so a job is
/// queued only if the change that needs it is committed.
/// </summary>
public interface IJobQueue
{
    /// <returns>False when a live job with the same dedupe key already exists.</returns>
    Task<bool> EnqueueAsync(string type, object payload, JobOptions? options = null, CancellationToken cancellationToken = default);
}

/// <summary>What a handler gets: the job id, its JSON payload and which attempt this is (1 for the first).</summary>
public sealed record JobContext(Guid JobId, string PayloadJson, int Attempt);

/// <summary>
/// Does one type of job. A handler that throws is retried with backoff until its job's attempts run out, then the job is
/// marked failed with the message. Handlers must be idempotent: a job can run more than once (for example after a crash).
/// </summary>
public interface IJobHandler
{
    Task HandleAsync(JobContext job, CancellationToken cancellationToken);
}

/// <summary>How the worker runs a job type: which handler, how long it may take and how many may run at once.</summary>
public sealed record JobHandlerRegistration(string JobType, Type HandlerType, TimeSpan Timeout, int MaxConcurrency);

public static class JobServiceCollectionExtensions
{
    public static IServiceCollection AddJobHandler<THandler>(
        this IServiceCollection services, string jobType, TimeSpan timeout, int maxConcurrency = 4)
        where THandler : class, IJobHandler
    {
        services.AddScoped<THandler>();
        services.AddSingleton(new JobHandlerRegistration(jobType, typeof(THandler), timeout, maxConcurrency));
        return services;
    }

    /// <summary>
    /// Queues a job of <paramref name="jobType"/> (payload {}) when the worker starts and then every <paramref name="every"/>.
    /// The dedupe key "recurring:{type}" keeps it to one live job even with several workers.
    /// </summary>
    public static IServiceCollection AddRecurringJob(this IServiceCollection services, string jobType, TimeSpan every)
    {
        services.AddSingleton(new RecurringJob(jobType, every));
        return services;
    }
}

/// <summary>A job the worker queues on a schedule (see <see cref="JobServiceCollectionExtensions.AddRecurringJob"/>).</summary>
public sealed record RecurringJob(string JobType, TimeSpan Every)
{
    public string DedupeKey => $"recurring:{JobType}";
}

/// <summary>Job types more than one module enqueues.</summary>
public static class SharedJobs
{
    /// <summary>Tells Next.js to revalidate cache tags (LLD section 16). Payload: {"tags": ["product:…", "catalog"]}.</summary>
    public const string RevalidatePages = "RevalidatePages";

    /// <summary>Creates the order for a paid or COD checkout session (LLD section 15). Payload: {"sessionId": "...", "providerPaymentId": "..."}.</summary>
    public const string FinalizeCheckout = "FinalizeCheckout";

    public static string FinalizeDedupeKey(Guid sessionId) => $"checkout:{sessionId}";

    /// <summary>Sends one SMS through the configured sender (LLD section 15: SendSms, dedupe "{event}:{id}:sms"). Payload: {"to", "template", "variables"}.</summary>
    public const string SendSms = "SendSms";

    public static object RevalidatePayload(params string[] tags) => new { tags };
}

/// <summary>Event types more than one module raises (outbox).</summary>
public static class SharedEvents
{
    /// <summary>A product's data, photos or stock changed: payload {"productId": "..."}. Rebuilds facets and revalidates pages.</summary>
    public const string ProductChanged = "ProductChanged";
}
