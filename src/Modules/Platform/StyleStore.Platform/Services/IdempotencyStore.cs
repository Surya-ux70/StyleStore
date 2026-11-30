using Npgsql;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Platform.Services;

/// <summary>
/// <see cref="IIdempotencyStore"/> over platform.idempotency_keys. Uses its own connection, outside the request's transaction,
/// so a second request with the same key sees the first one at once (and a rolled-back request still leaves its key).
/// </summary>
public sealed class IdempotencyStore(NpgsqlDataSource dataSource, IClock clock) : IIdempotencyStore
{
    public static readonly TimeSpan KeepFor = TimeSpan.FromHours(24);

    public async Task<IdempotencyBegin> BeginAsync(Guid key, string scope, byte[] requestHash, CancellationToken cancellationToken = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        var now = clock.UtcNow;

        // A key older than a day is forgotten and may be used again.
        await Execute(conn, "DELETE FROM platform.idempotency_keys WHERE key = @key AND scope = @scope AND created_at < @cutoff", cancellationToken,
            ("key", key), ("scope", scope), ("cutoff", now - KeepFor));
        var inserted = await Execute(conn,
            "INSERT INTO platform.idempotency_keys (key, scope, request_hash, created_at) VALUES (@key, @scope, @hash, @now) ON CONFLICT DO NOTHING",
            cancellationToken, ("key", key), ("scope", scope), ("hash", requestHash), ("now", now));
        if (inserted == 1)
        {
            return new IdempotencyBegin(IdempotencyState.New);
        }

        await using var read = new NpgsqlCommand("SELECT request_hash, status_code, response::text FROM platform.idempotency_keys WHERE key = @key AND scope = @scope", conn);
        read.Parameters.AddWithValue("key", key);
        read.Parameters.AddWithValue("scope", scope);
        await using var reader = await read.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return new IdempotencyBegin(IdempotencyState.InProgress); // removed in between; let the client retry
        }

        if (!((byte[])reader[0]).AsSpan().SequenceEqual(requestHash))
        {
            return new IdempotencyBegin(IdempotencyState.Conflict);
        }

        return reader.IsDBNull(1)
            ? new IdempotencyBegin(IdempotencyState.InProgress)
            : new IdempotencyBegin(IdempotencyState.Replay, reader.GetInt32(1), reader.IsDBNull(2) ? "null" : reader.GetString(2));
    }

    public async Task CompleteAsync(Guid key, string scope, int statusCode, string responseJson, CancellationToken cancellationToken = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        await Execute(conn, "UPDATE platform.idempotency_keys SET status_code = @status, response = @json::jsonb WHERE key = @key AND scope = @scope", cancellationToken,
            ("status", statusCode), ("json", responseJson), ("key", key), ("scope", scope));
    }

    public async Task AbandonAsync(Guid key, string scope, CancellationToken cancellationToken = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        await Execute(conn, "DELETE FROM platform.idempotency_keys WHERE key = @key AND scope = @scope", cancellationToken, ("key", key), ("scope", scope));
    }

    private static async Task<int> Execute(NpgsqlConnection conn, string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value);
        }

        return await cmd.ExecuteNonQueryAsync(cancellationToken);
    }
}
