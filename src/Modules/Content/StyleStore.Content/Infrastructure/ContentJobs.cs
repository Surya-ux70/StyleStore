using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StyleStore.Content.Admin;
using StyleStore.Content.Domain;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Content.Infrastructure;

/// <summary>
/// ContentChanged outbox event ({"tags": [...]}) → revalidate those storefront tags (LLD section 16) and drop the API's cached
/// public responses (PostgreSQL NOTIFY on the public cache channel).
/// </summary>
public sealed class ContentChangedHandler(IJobQueue jobs, CommerceDbContext db) : IOutboxHandler
{
    public const string Type = "ContentChanged";

    public string EventType => Type;

    /// <summary>The storefront tags for a page: the home page is tagged "home" (LLD), every page "page:{key}"; the header "navigation".</summary>
    public static string[] TagsFor(string key) => key switch
    {
        Page.Home => ["home", "page:home"],
        Page.Navigation => ["navigation"],
        _ => [$"page:{key}"],
    };

    public async Task HandleAsync(Guid messageId, string payloadJson, CancellationToken cancellationToken)
    {
        using var doc = JsonDocument.Parse(payloadJson);
        var tags = doc.RootElement.GetProperty("tags").EnumerateArray().Select(t => t.GetString()!).ToArray();
        await jobs.EnqueueAsync(SharedJobs.RevalidatePages, SharedJobs.RevalidatePayload(tags),
            new JobOptions(DedupeKey: $"reval:{string.Join(',', tags)}", MaxAttempts: 5), cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_notify({CatalogChanges.Channel}, 'content')", cancellationToken);
    }
}

/// <summary>
/// ContentSchedule (every minute): pages whose scheduled block has just started or ended are revalidated, and the next such
/// moment is worked out.
/// </summary>
public sealed class ContentScheduleHandler(CommerceDbContext db, IOutbox outbox, IClock clock) : IJobHandler
{
    public const string Type = "ContentSchedule";

    public static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    public async Task HandleAsync(JobContext job, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var due = await db.Set<Page>().Where(p => p.NextChangeAt != null && p.NextChangeAt <= now && p.PublishedAt != null).ToListAsync(cancellationToken);
        foreach (var page in due)
        {
            page.NextChangeAt = PageBlocks.NextChange(PageBlocks.Parse(page.BlocksJson), now);
            outbox.Enqueue(ContentChangedHandler.Type, new { tags = ContentChangedHandler.TagsFor(page.Key) });
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
