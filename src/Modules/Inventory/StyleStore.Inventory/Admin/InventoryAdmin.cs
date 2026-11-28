using System.Globalization;
using System.Text;
using Dapper;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using StyleStore.Persistence;

namespace StyleStore.Inventory.Admin;

public sealed record InventoryRow(
    Guid VariantId, Guid ProductId, string ProductTitle, string Colour, string Size, string Sku, int OnHand, int Reserved, int Available,
    int LowStockThreshold, bool IsActive, bool Low);

public sealed record InventoryPage(IReadOnlyList<InventoryRow> Items, string? NextCursor, long Total);

public sealed record AdjustmentInput(Guid? VariantId, int? SetOnHand, int? Delta, string? Reason);

public sealed record ImportLine(int Line, string Sku, int? Before, int? After, string? Error);

public sealed record ImportReport(bool Applied, int Changed, int Unchanged, int Errors, IReadOnlyList<ImportLine> Lines);

public enum InventoryOutcome
{
    Ok,
    NotFound,
    Invalid,
}

public sealed record InventoryResult<T>(InventoryOutcome Outcome, T? Value = default, Dictionary<string, string[]>? Errors = null);

/// <summary>
/// The admin inventory page (build plan 7.4): the variant grid, adjustments with a reason, CSV export and import with a dry run,
/// and low-stock thresholds. Every change records a movement and an audit row and emits ProductChanged, so in-stock facets and
/// the storefront follow.
/// </summary>
public sealed class InventoryAdmin(CommerceDbContext db, NpgsqlDataSource dataSource, IStockWriter stock, IOutbox outbox, IAuditLog audit)
{
    public const int MaxImportRows = 10_000;
    public const int MaxOnHand = 100_000;

    // Catalog data (titles, colours, SKUs) is read in SQL; the Inventory module has no code reference to Catalog.
    private const string GridFrom =
        """
          FROM catalog.variants v
          JOIN catalog.products p ON p.id = v.product_id
          JOIN catalog.colours c ON c.id = v.colour_id
          LEFT JOIN inventory.stock s ON s.variant_id = v.id
         WHERE p.status <> 'archived'
           AND (@q::text IS NULL OR v.sku ILIKE @q || '%' OR p.title ILIKE '%' || @q || '%')
           AND (NOT @lowOnly OR (v.is_active AND coalesce(s.on_hand - s.reserved, 0) <= coalesce(s.low_stock_threshold, 3)))
        """;

    public async Task<InventoryPage> ListAsync(string? q, bool lowOnly, string? cursor, int limit, CancellationToken cancellationToken = default)
    {
        var (afterTitle, afterSku) = DecodeCursor(cursor);
        var search = string.IsNullOrWhiteSpace(q) ? null : q.Trim().Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
        var parameters = new { q = search, lowOnly, afterTitle, afterSku, take = limit + 1 };
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        var rows = (await conn.QueryAsync<InventoryRow>(new CommandDefinition(
            $"""
            SELECT v.id AS VariantId, p.id AS ProductId, p.title AS ProductTitle, c.name AS Colour, v.size AS Size, v.sku AS Sku,
                   coalesce(s.on_hand, 0) AS OnHand, coalesce(s.reserved, 0) AS Reserved, coalesce(s.on_hand - s.reserved, 0) AS Available,
                   coalesce(s.low_stock_threshold, 3) AS LowStockThreshold, v.is_active AS IsActive,
                   (v.is_active AND coalesce(s.on_hand - s.reserved, 0) <= coalesce(s.low_stock_threshold, 3)) AS Low
            {GridFrom}
               AND (@afterTitle::text IS NULL OR (p.title, v.sku) > (@afterTitle, @afterSku))
             ORDER BY p.title, v.sku
             LIMIT @take
            """, parameters, cancellationToken: cancellationToken))).ToList();
        var total = await conn.ExecuteScalarAsync<long>(new CommandDefinition($"SELECT count(*) {GridFrom}", parameters, cancellationToken: cancellationToken));
        var page = rows.Take(limit).ToList();
        return new InventoryPage(page, rows.Count > limit ? EncodeCursor(page[^1].ProductTitle, page[^1].Sku) : null, total);
    }

    public async Task<InventoryResult<InventoryRow>> AdjustAsync(Guid actorId, AdjustmentInput? input, CancellationToken cancellationToken = default)
    {
        var errors = new Dictionary<string, string[]>();
        var reason = input?.Reason?.Trim() ?? "";
        if (reason.Length is < 3 or > 200)
        {
            errors["reason"] = ["Say why (3 to 200 characters), e.g. \"Recount after delivery\"."];
        }

        if ((input?.SetOnHand is null) == (input?.Delta is null))
        {
            errors["setOnHand"] = ["Send either setOnHand (the new count) or delta (units added or removed)."];
        }
        else if (input?.SetOnHand is < 0 or > MaxOnHand)
        {
            errors["setOnHand"] = [$"On hand is 0 to {MaxOnHand}."];
        }
        else if (input?.Delta is 0 or < -MaxOnHand or > MaxOnHand)
        {
            errors["delta"] = ["delta is a non-zero number of units."];
        }

        if (input?.VariantId is not { } variantId)
        {
            errors["variantId"] = ["variantId is required."];
            return new InventoryResult<InventoryRow>(InventoryOutcome.Invalid, Errors: errors);
        }

        if (errors.Count > 0)
        {
            return new InventoryResult<InventoryRow>(InventoryOutcome.Invalid, Errors: errors);
        }

        var productId = await ProductOfAsync(variantId, cancellationToken);
        if (productId is null)
        {
            return new InventoryResult<InventoryRow>(InventoryOutcome.NotFound);
        }

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        var change = input.SetOnHand is { } exact
            ? await stock.SetOnHandAsync(variantId, exact, reason, null, cancellationToken)
            : await stock.AdjustAsync(variantId, input.Delta!.Value, reason, null, cancellationToken);
        if (!change.Ok)
        {
            return new InventoryResult<InventoryRow>(InventoryOutcome.Invalid, Errors: new()
            {
                [input.SetOnHand is null ? "delta" : "setOnHand"] = [$"{change.Reserved} are reserved for checkouts and {change.Before} are on hand; the count cannot go below what is reserved or below zero."],
            });
        }

        audit.Record($"admin:{actorId}", "stock.adjusted", "variant", variantId.ToString(), new { onHand = change.Before }, new { onHand = change.After, reason });
        outbox.Enqueue(SharedEvents.ProductChanged, new { productId });
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return new InventoryResult<InventoryRow>(InventoryOutcome.Ok, await RowAsync(variantId, cancellationToken));
    }

    public async Task<InventoryResult<InventoryRow>> SetThresholdAsync(Guid actorId, Guid variantId, int? threshold, CancellationToken cancellationToken = default)
    {
        if (threshold is not (>= 0 and <= 1000))
        {
            return new InventoryResult<InventoryRow>(InventoryOutcome.Invalid, Errors: new() { ["lowStockThreshold"] = ["The low-stock threshold is 0 to 1000."] });
        }

        var productId = await ProductOfAsync(variantId, cancellationToken);
        if (productId is null)
        {
            return new InventoryResult<InventoryRow>(InventoryOutcome.NotFound);
        }

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO inventory.stock (variant_id, on_hand) VALUES ({variantId}, 0) ON CONFLICT (variant_id) DO NOTHING", cancellationToken);
        var before = await db.Set<Domain.StockItem>().Where(s => s.VariantId == variantId).Select(s => s.LowStockThreshold).SingleAsync(cancellationToken);
        await db.Set<Domain.StockItem>().Where(s => s.VariantId == variantId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LowStockThreshold, threshold.Value), cancellationToken);
        audit.Record($"admin:{actorId}", "stock.threshold_changed", "variant", variantId.ToString(), new { lowStockThreshold = before }, new { lowStockThreshold = threshold });
        outbox.Enqueue(SharedEvents.ProductChanged, new { productId });
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return new InventoryResult<InventoryRow>(InventoryOutcome.Ok, await RowAsync(variantId, cancellationToken));
    }

    /// <summary>CSV of every variant (not archived products): sku, product, colour, size, on hand, reserved, available.</summary>
    public async Task<string> ExportCsvAsync(CancellationToken cancellationToken = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        var rows = await conn.QueryAsync<InventoryRow>(new CommandDefinition(
            $"""
            SELECT v.id AS VariantId, p.id AS ProductId, p.title AS ProductTitle, c.name AS Colour, v.size AS Size, v.sku AS Sku,
                   coalesce(s.on_hand, 0) AS OnHand, coalesce(s.reserved, 0) AS Reserved, coalesce(s.on_hand - s.reserved, 0) AS Available,
                   coalesce(s.low_stock_threshold, 3) AS LowStockThreshold, v.is_active AS IsActive, false AS Low
            {GridFrom}
             ORDER BY p.title, v.sku
            """, new { q = (string?)null, lowOnly = false }, cancellationToken: cancellationToken));
        var csv = new StringBuilder("sku,product,colour,size,on_hand,reserved,available\n");
        foreach (var r in rows)
        {
            csv.Append(CultureInfo.InvariantCulture, $"{Field(r.Sku)},{Field(r.ProductTitle)},{Field(r.Colour)},{Field(r.Size)},{r.OnHand},{r.Reserved},{r.Available}\n");
        }

        return csv.ToString();
    }

    /// <summary>
    /// CSV "sku,on_hand" (a header row first). The dry run reports every line without changing anything. The real run applies
    /// all lines in one transaction, or none if any line has an error.
    /// </summary>
    public async Task<InventoryResult<ImportReport>> ImportCsvAsync(Guid actorId, string csv, bool dryRun, CancellationToken cancellationToken = default)
    {
        var lines = csv.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        if (lines.Length == 0 || !lines[0].Trim().TrimStart('﻿').Equals("sku,on_hand", StringComparison.OrdinalIgnoreCase))
        {
            return new InventoryResult<ImportReport>(InventoryOutcome.Invalid, Errors: new() { ["file"] = ["The first line must be the header: sku,on_hand"] });
        }

        var parsed = new List<(int Line, string Sku, int? OnHand, string? Error)>();
        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var cells = line.Split(',');
            var sku = cells[0].Trim().Trim('"').ToUpperInvariant();
            if (cells.Length != 2)
            {
                parsed.Add((i + 1, sku, null, "Each line is sku,on_hand."));
            }
            else if (!int.TryParse(cells[1].Trim().Trim('"'), NumberStyles.None, CultureInfo.InvariantCulture, out var onHand) || onHand > MaxOnHand)
            {
                parsed.Add((i + 1, sku, null, $"on_hand must be a whole number from 0 to {MaxOnHand}."));
            }
            else if (parsed.Any(p => p.Sku == sku))
            {
                parsed.Add((i + 1, sku, null, "This SKU appears more than once."));
            }
            else
            {
                parsed.Add((i + 1, sku, onHand, null));
            }
        }

        if (parsed.Count > MaxImportRows)
        {
            return new InventoryResult<ImportReport>(InventoryOutcome.Invalid, Errors: new() { ["file"] = [$"At most {MaxImportRows} rows per file."] });
        }

        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        var known = (await conn.QueryAsync<(string Sku, Guid VariantId, Guid ProductId, int OnHand, int Reserved)>(new CommandDefinition(
            """
            SELECT v.sku, v.id, v.product_id, coalesce(s.on_hand, 0), coalesce(s.reserved, 0)
              FROM catalog.variants v LEFT JOIN inventory.stock s ON s.variant_id = v.id
             WHERE v.sku = ANY(@skus)
            """, new { skus = parsed.Select(p => p.Sku).ToArray() }, cancellationToken: cancellationToken))).ToDictionary(k => k.Sku);

        var report = parsed.Select(p =>
        {
            if (p.Error is not null)
            {
                return new ImportLine(p.Line, p.Sku, null, null, p.Error);
            }

            if (!known.TryGetValue(p.Sku, out var current))
            {
                return new ImportLine(p.Line, p.Sku, null, null, "No variant has this SKU.");
            }

            return p.OnHand < current.Reserved
                ? new ImportLine(p.Line, p.Sku, current.OnHand, null, $"{current.Reserved} are reserved; on hand cannot go below that.")
                : new ImportLine(p.Line, p.Sku, current.OnHand, p.OnHand, null);
        }).ToList();

        var errorCount = report.Count(r => r.Error is not null);
        var changes = report.Where(r => r.Error is null && r.Before != r.After).ToList();
        var summary = new ImportReport(false, changes.Count, report.Count(r => r.Error is null) - changes.Count, errorCount, report);
        if (dryRun)
        {
            // Changes nothing, but an uploaded stock file is still worth a line in the audit log (and the guard expects one).
            audit.Record($"admin:{actorId}", "stock.import_checked", "inventory", null, after: new { lines = report.Count, changes = changes.Count, errors = errorCount });
            await db.SaveChangesAsync(cancellationToken);
            return new InventoryResult<ImportReport>(InventoryOutcome.Ok, summary);
        }

        if (errorCount > 0)
        {
            return new InventoryResult<ImportReport>(InventoryOutcome.Invalid, summary, new() { ["file"] = [$"{errorCount} lines have errors; nothing was changed. Fix them and try again."] });
        }

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        foreach (var line in changes)
        {
            var variant = known[line.Sku];
            var change = await stock.SetOnHandAsync(variant.VariantId, line.After!.Value, "csv_import", null, cancellationToken);
            if (!change.Ok)
            {
                // Stock was reserved between the check and now: give up on the whole file, as promised.
                return new InventoryResult<ImportReport>(InventoryOutcome.Invalid, summary, new() { ["file"] = [$"Line {line.Line}: stock changed while importing; nothing was changed. Try again."] });
            }
        }

        audit.Record($"admin:{actorId}", "stock.imported", "inventory", null, after: new { changed = changes.Count, lines = changes.Select(c => new { c.Sku, c.Before, c.After }).ToArray() });
        foreach (var productId in changes.Select(c => known[c.Sku].ProductId).Distinct())
        {
            outbox.Enqueue(SharedEvents.ProductChanged, new { productId });
        }

        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return new InventoryResult<ImportReport>(InventoryOutcome.Ok, summary with { Applied = true });
    }

    private async Task<Guid?> ProductOfAsync(Guid variantId, CancellationToken cancellationToken)
    {
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        return await conn.ExecuteScalarAsync<Guid?>(new CommandDefinition("SELECT product_id FROM catalog.variants WHERE id = @variantId", new { variantId }, cancellationToken: cancellationToken));
    }

    private async Task<InventoryRow> RowAsync(Guid variantId, CancellationToken cancellationToken)
    {
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        return await conn.QuerySingleAsync<InventoryRow>(new CommandDefinition(
            """
            SELECT v.id AS VariantId, p.id AS ProductId, p.title AS ProductTitle, c.name AS Colour, v.size AS Size, v.sku AS Sku,
                   coalesce(s.on_hand, 0) AS OnHand, coalesce(s.reserved, 0) AS Reserved, coalesce(s.on_hand - s.reserved, 0) AS Available,
                   coalesce(s.low_stock_threshold, 3) AS LowStockThreshold, v.is_active AS IsActive,
                   (v.is_active AND coalesce(s.on_hand - s.reserved, 0) <= coalesce(s.low_stock_threshold, 3)) AS Low
              FROM catalog.variants v JOIN catalog.products p ON p.id = v.product_id JOIN catalog.colours c ON c.id = v.colour_id
              LEFT JOIN inventory.stock s ON s.variant_id = v.id
             WHERE v.id = @variantId
            """, new { variantId }, cancellationToken: cancellationToken));
    }

    /// <summary>Quotes a CSV field when needed, and stops spreadsheet formula injection (=, +, -, @ at the start).</summary>
    private static string Field(string value)
    {
        var safe = value.Length > 0 && "=+-@".Contains(value[0], StringComparison.Ordinal) ? "'" + value : value;
        return safe.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + safe.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : safe;
    }

    private static string EncodeCursor(string title, string sku) => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(title + "\u001f" + sku));

    public static (string? Title, string? Sku) DecodeCursor(string? cursor)
    {
        if (string.IsNullOrEmpty(cursor))
        {
            return (null, null);
        }

        var parts = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(cursor)).Split('\u001f');
        return parts.Length == 2 ? (parts[0], parts[1]) : throw new FormatException("Not an inventory cursor.");
    }
}
