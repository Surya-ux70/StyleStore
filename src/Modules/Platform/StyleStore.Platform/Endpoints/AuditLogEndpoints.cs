using System.Globalization;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npgsql;
using StyleStore.Web;

namespace StyleStore.Platform.Endpoints;

public sealed record AuditEntry(
    long Id, string Actor, string? ActorEmail, string Action, string Entity, string? EntityId, JsonElement? Before, JsonElement? After, DateTimeOffset CreatedAt);

public sealed record AuditPage(IReadOnlyList<AuditEntry> Items, string? NextCursor);

/// <summary>
/// GET /api/v1/admin/audit-log (owner): who did what, newest first. Filters: actor ("admin:{id}" or an admin's email),
/// action, entity, entityId, from and to (ISO dates, to is exclusive); cursor and limit (default 50, at most 200).
/// </summary>
internal static class AuditLogEndpoints
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;

    public static void Map(RouteGroupBuilder group) =>
        group.MapGet(string.Empty, async (HttpRequest request, NpgsqlDataSource dataSource, CancellationToken ct) =>
            {
                var errors = new Dictionary<string, string[]>();
                var q = request.Query;
                var limit = ParseInt(q["limit"], DefaultLimit, 1, MaxLimit, "limit", errors);
                var cursor = ParseLong(q["cursor"], "cursor", errors);
                var from = ParseTime(q["from"], "from", errors);
                var to = ParseTime(q["to"], "to", errors);
                if (errors.Count > 0)
                {
                    return ApiProblems.Validation(errors);
                }

                var actor = Text(q["actor"]);
                var parameters = new
                {
                    actor = actor is not null && !actor.Contains('@', StringComparison.Ordinal) ? actor : null,
                    actorEmail = actor is not null && actor.Contains('@', StringComparison.Ordinal) ? actor.ToLowerInvariant() : null,
                    action = Text(q["action"]),
                    entity = Text(q["entity"]),
                    entityId = Text(q["entityId"]),
                    from,
                    to,
                    cursor,
                    take = limit + 1,
                };

                await using var conn = await dataSource.OpenConnectionAsync(ct);
                // The admin's email is shown next to "admin:{id}" (a read of the identity schema, no code reference to it).
                var rows = (await conn.QueryAsync<Row>(new CommandDefinition(
                    """
                    SELECT a.id AS Id, a.actor AS Actor, u.email AS ActorEmail, a.action AS Action, a.entity AS Entity,
                           a.entity_id AS EntityId, a.before::text AS Before, a.after::text AS After, a.created_at AS CreatedAt
                      FROM platform.audit_log a
                      LEFT JOIN identity.admin_users u ON a.actor = 'admin:' || u.id::text
                     WHERE (@actor::text IS NULL OR a.actor = @actor)
                       AND (@actorEmail::text IS NULL OR u.email = @actorEmail)
                       AND (@action::text IS NULL OR a.action = @action)
                       AND (@entity::text IS NULL OR a.entity = @entity)
                       AND (@entityId::text IS NULL OR a.entity_id = @entityId)
                       AND (@from::timestamptz IS NULL OR a.created_at >= @from)
                       AND (@to::timestamptz IS NULL OR a.created_at < @to)
                       AND (@cursor::bigint IS NULL OR a.id < @cursor)
                     ORDER BY a.id DESC
                     LIMIT @take
                    """, parameters, cancellationToken: ct))).ToList();

                var page = rows.Take(limit).Select(r => new AuditEntry(
                    r.Id, r.Actor, r.ActorEmail, r.Action, r.Entity, r.EntityId, Json(r.Before), Json(r.After), r.CreatedAt)).ToList();
                var next = rows.Count > limit ? page[^1].Id.ToString(CultureInfo.InvariantCulture) : null;
                return Results.Ok(new AuditPage(page, next));
            })
            .RequirePermission(Permissions.AuditRead)
            .NeverCache();

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim()[..Math.Min(value.Trim().Length, 200)];

    private static JsonElement? Json(string? text)
    {
        if (text is null)
        {
            return null;
        }

        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private static int ParseInt(string? text, int fallback, int min, int max, string name, Dictionary<string, string[]> errors)
    {
        if (string.IsNullOrEmpty(text))
        {
            return fallback;
        }

        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < min)
        {
            errors[name] = [$"{name} must be a whole number from {min} to {max}."];
            return fallback;
        }

        return Math.Min(value, max);
    }

    private static long? ParseLong(string? text, string name, Dictionary<string, string[]> errors)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
        {
            errors[name] = [$"{name} is not valid. Start again without it."];
            return null;
        }

        return value;
    }

    private static DateTimeOffset? ParseTime(string? text, string name, Dictionary<string, string[]> errors)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value))
        {
            errors[name] = [$"{name} must be a date such as 2026-11-28 or 2026-11-28T10:00:00Z."];
            return null;
        }

        return value.ToUniversalTime();
    }

    private sealed class Row
    {
        public long Id { get; set; }

        public string Actor { get; set; } = "";

        public string? ActorEmail { get; set; }

        public string Action { get; set; } = "";

        public string Entity { get; set; } = "";

        public string? EntityId { get; set; }

        public string? Before { get; set; }

        public string? After { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
    }
}
