using System.Security.Claims;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npgsql;
using StyleStore.Persistence;
using StyleStore.SharedKernel;
using StyleStore.Web;

namespace StyleStore.Platform.Endpoints;

public sealed record JobSummary(
    Guid Id, string Type, string Status, int Attempts, int MaxAttempts, DateTimeOffset RunAfter, string? LastError, string? DedupeKey, JsonElement Payload);

/// <summary>GET /api/v1/admin/jobs and POST /api/v1/admin/jobs/{id}/retry (owner): background work that failed, and a second chance.</summary>
internal static class JobsEndpoints
{
    private static readonly string[] Statuses = ["queued", "running", "done", "failed"];

    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet(string.Empty, async (string? status, string? type, int? limit, NpgsqlDataSource dataSource, CancellationToken ct) =>
            {
                if (status is not null && !Statuses.Contains(status))
                {
                    return ApiProblems.Validation(new Dictionary<string, string[]> { ["status"] = ["status must be queued, running, done or failed."] });
                }

                var take = Math.Clamp(limit ?? 50, 1, 200);
                await using var conn = await dataSource.OpenConnectionAsync(ct);
                var rows = await conn.QueryAsync<Row>(new CommandDefinition(
                    """
                    SELECT id AS Id, type AS Type, status AS Status, attempts AS Attempts, max_attempts AS MaxAttempts, run_after AS RunAfter,
                           last_error AS LastError, dedupe_key AS DedupeKey, payload::text AS Payload
                      FROM platform.jobs
                     WHERE (@status::text IS NULL OR status = @status) AND (@type::text IS NULL OR type = @type)
                     ORDER BY run_after DESC, id DESC
                     LIMIT @take
                    """, new { status, type, take }, cancellationToken: ct));
                return Results.Ok(new
                {
                    items = rows.Select(r =>
                    {
                        using var doc = JsonDocument.Parse(r.Payload);
                        return new JobSummary(r.Id, r.Type, r.Status, r.Attempts, r.MaxAttempts, r.RunAfter, r.LastError, r.DedupeKey, doc.RootElement.Clone());
                    }).ToList(),
                });
            })
            .RequirePermission(Permissions.JobsManage)
            .NeverCache();

        group.MapPost("/{id:guid}/retry", async (Guid id, ClaimsPrincipal user, CommerceDbContext db, IAuditLog audit, IClock clock, CancellationToken ct) =>
            {
                var job = await db.Set<Domain.Job>().FindAsync([id], ct);
                if (job is null)
                {
                    return ApiProblems.NotFound("Job not found");
                }

                if (job.Status != Domain.JobStatus.Failed)
                {
                    return ApiProblems.Validation(new Dictionary<string, string[]> { ["status"] = ["Only failed jobs can be retried."] });
                }

                var before = new { status = "failed", job.Attempts, job.LastError };
                job.Status = Domain.JobStatus.Queued;
                job.Attempts = 0;
                job.RunAfter = clock.UtcNow;
                job.LastError = null;
                audit.Record($"admin:{user.FindFirstValue(ClaimTypes.NameIdentifier)}", "job.retried", "job", id.ToString(), before, new { status = "queued" });
                await db.SaveChangesAsync(ct);
                return Results.Ok(new { id, status = "queued" });
            })
            .RequirePermission(Permissions.JobsManage);
    }

    private sealed class Row
    {
        public Guid Id { get; set; }

        public string Type { get; set; } = "";

        public string Status { get; set; } = "";

        public int Attempts { get; set; }

        public int MaxAttempts { get; set; }

        public DateTimeOffset RunAfter { get; set; }

        public string? LastError { get; set; }

        public string? DedupeKey { get; set; }

        public string Payload { get; set; } = "{}";
    }
}
