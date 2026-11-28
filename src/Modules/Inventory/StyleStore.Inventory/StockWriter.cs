using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Inventory;

/// <summary>
/// Stock changes as single SQL statements on the request's connection and transaction: the row is locked while it changes,
/// on-hand never drops below reserved (the change is refused instead), and a movement row records the difference.
/// </summary>
public sealed class StockWriter(CommerceDbContext db, IClock clock) : IStockWriter
{
    public Task<StockChange> SetOnHandAsync(Guid variantId, int onHand, string reason, Guid? refId = null, CancellationToken cancellationToken = default) =>
        ChangeAsync(variantId, "@value", onHand, reason, refId, cancellationToken);

    public Task<StockChange> AdjustAsync(Guid variantId, int delta, string reason, Guid? refId = null, CancellationToken cancellationToken = default) =>
        ChangeAsync(variantId, "old.on_hand + @value", delta, reason, refId, cancellationToken);

    public async Task<bool> TryRemoveAsync(IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken = default)
    {
        if (variantIds.Count == 0)
        {
            return true;
        }

        await db.Database.OpenConnectionAsync(cancellationToken);
        var connection = db.Database.GetDbConnection();
        var transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        var ids = variantIds.ToArray();

        await using (var check = Command(connection, transaction,
            """
            SELECT EXISTS (SELECT 1 FROM inventory.stock WHERE variant_id = ANY(@ids) AND (on_hand > 0 OR reserved > 0))
                OR EXISTS (SELECT 1 FROM inventory.reservations WHERE variant_id = ANY(@ids) AND status = 'active')
            """, ("ids", ids)))
        {
            if ((bool)(await check.ExecuteScalarAsync(cancellationToken))!)
            {
                return false;
            }
        }

        await ExecuteAsync(connection, transaction,
            "DELETE FROM inventory.movements WHERE variant_id = ANY(@ids); DELETE FROM inventory.reservations WHERE variant_id = ANY(@ids); DELETE FROM inventory.stock WHERE variant_id = ANY(@ids);",
            cancellationToken, ("ids", ids));
        return true;
    }

    private async Task<StockChange> ChangeAsync(Guid variantId, string newValueSql, int value, string reason, Guid? refId, CancellationToken cancellationToken)
    {
        await db.Database.OpenConnectionAsync(cancellationToken);
        var connection = db.Database.GetDbConnection();
        var transaction = db.Database.CurrentTransaction?.GetDbTransaction();

        await ExecuteAsync(connection, transaction, "INSERT INTO inventory.stock (variant_id, on_hand) VALUES (@variant, 0) ON CONFLICT (variant_id) DO NOTHING",
            cancellationToken, ("variant", variantId));

        int before, reserved, after;
        await using (var update = Command(connection, transaction,
            $"""
            WITH old AS (SELECT on_hand, reserved FROM inventory.stock WHERE variant_id = @variant FOR UPDATE)
            UPDATE inventory.stock s SET on_hand = {newValueSql}, version = s.version + 1
              FROM old
             WHERE s.variant_id = @variant AND {newValueSql} >= old.reserved AND {newValueSql} >= 0
            RETURNING old.on_hand, old.reserved, s.on_hand
            """, ("variant", variantId), ("value", value)))
        await using (var reader = await update.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
            {
                await reader.CloseAsync();
                await using var read = Command(connection, transaction, "SELECT on_hand, reserved FROM inventory.stock WHERE variant_id = @variant", ("variant", variantId));
                await using var current = await read.ExecuteReaderAsync(cancellationToken);
                await current.ReadAsync(cancellationToken);
                return new StockChange(false, current.GetInt32(0), current.GetInt32(0), current.GetInt32(1));
            }

            (before, reserved, after) = (reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2));
        }

        if (after != before)
        {
            await ExecuteAsync(connection, transaction,
                "INSERT INTO inventory.movements (variant_id, delta, reason, ref_id, created_at) VALUES (@variant, @delta, @reason, @ref, @now)",
                cancellationToken, ("variant", variantId), ("delta", after - before), ("reason", reason), ("ref", refId), ("now", clock.UtcNow));
        }

        return new StockChange(true, before, after, reserved);
    }

    private static DbCommand Command(DbConnection connection, DbTransaction? transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        foreach (var (name, value) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }

        return command;
    }

    private static async Task ExecuteAsync(DbConnection connection, DbTransaction? transaction, string sql, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        await using var command = Command(connection, transaction, sql, parameters);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
