using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using StyleStore.Catalog.Domain;
using StyleStore.Catalog.Infrastructure;
using StyleStore.Persistence;

namespace StyleStore.Catalog.Admin;

public sealed record AdminSizeChart(Guid Id, string Name, JsonElement Measurements, int ProductCount);

/// <summary>measurements: {"S": {"chest_cm": 96, "length_cm": 70}, "M": {...}}; every size has the same measurements.</summary>
public sealed record SizeChartInput(string? Name, JsonElement? Measurements);

/// <summary>Size charts (LLD: catalog.size_charts). A chart in use cannot be deleted; a change refreshes its products' pages.</summary>
public sealed partial class SizeChartAdmin(CommerceDbContext db, IOutbox outbox, IAuditLog audit)
{
    public const int MaxSizes = 30;
    public const int MaxMeasurements = 10;

    [GeneratedRegex("^[a-z][a-z0-9_]{0,39}$")]
    private static partial Regex MeasurementKey();

    public async Task<IReadOnlyList<AdminSizeChart>> ListAsync(CancellationToken cancellationToken = default)
    {
        var rows = await db.Set<SizeChart>().AsNoTracking().OrderBy(c => c.Name)
            .Select(c => new { c.Id, c.Name, c.MeasurementsJson, Products = db.Set<Product>().Count(p => p.SizeChartId == c.Id && p.Status != ProductStatus.Archived) })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(r => new AdminSizeChart(r.Id, r.Name, JsonDocument.Parse(r.MeasurementsJson).RootElement.Clone(), r.Products))];
    }

    public async Task<AdminResult<AdminSizeChart>> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        (await ListAsync(cancellationToken)).FirstOrDefault(c => c.Id == id) is { } chart ? AdminResult<AdminSizeChart>.Ok(chart) : AdminResult<AdminSizeChart>.NotFound();

    public async Task<AdminResult<AdminSizeChart>> CreateAsync(Guid actorId, SizeChartInput? input, CancellationToken cancellationToken = default)
    {
        var (name, measurements, errors) = await CheckAsync(input, null, cancellationToken);
        if (errors.Count > 0)
        {
            return AdminResult<AdminSizeChart>.Invalid(errors);
        }

        var chart = new SizeChart { Id = Guid.CreateVersion7(), Name = name, MeasurementsJson = measurements };
        db.Add(chart);
        audit.Record(ProductAdmin.Actor(actorId), "size_chart.created", "size_chart", chart.Id.ToString(), after: new { name, measurements });
        await db.SaveChangesAsync(cancellationToken);
        return AdminResult<AdminSizeChart>.Created((await GetAsync(chart.Id, cancellationToken)).Value!);
    }

    public async Task<AdminResult<AdminSizeChart>> UpdateAsync(Guid actorId, Guid id, SizeChartInput? input, CancellationToken cancellationToken = default)
    {
        var chart = await db.Set<SizeChart>().FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (chart is null)
        {
            return AdminResult<AdminSizeChart>.NotFound();
        }

        var (name, measurements, errors) = await CheckAsync(input, id, cancellationToken);
        if (errors.Count > 0)
        {
            return AdminResult<AdminSizeChart>.Invalid(errors);
        }

        var before = new { chart.Name, measurements = chart.MeasurementsJson };
        (chart.Name, chart.MeasurementsJson) = (name, measurements);
        audit.Record(ProductAdmin.Actor(actorId), "size_chart.updated", "size_chart", id.ToString(), before, new { name, measurements });
        foreach (var productId in await db.Set<Product>().Where(p => p.SizeChartId == id).Select(p => p.Id).ToListAsync(cancellationToken))
        {
            outbox.Enqueue(ProductChangedHandler.Type, new { productId });
        }

        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    public async Task<AdminResult<bool>> DeleteAsync(Guid actorId, Guid id, CancellationToken cancellationToken = default)
    {
        var chart = await db.Set<SizeChart>().FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (chart is null)
        {
            return AdminResult<bool>.NotFound();
        }

        var used = await db.Set<Product>().CountAsync(p => p.SizeChartId == id, cancellationToken);
        if (used > 0)
        {
            return AdminResult<bool>.Invalid("sizeChart", $"{used} products use this size chart. Change them first.");
        }

        db.Remove(chart);
        audit.Record(ProductAdmin.Actor(actorId), "size_chart.deleted", "size_chart", id.ToString(), new { chart.Name, measurements = chart.MeasurementsJson });
        await db.SaveChangesAsync(cancellationToken);
        return AdminResult<bool>.Ok(true);
    }

    private async Task<(string Name, string Measurements, Dictionary<string, string[]> Errors)> CheckAsync(SizeChartInput? input, Guid? id, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var name = input?.Name?.Trim() ?? "";
        if (name.Length is 0 or > 100)
        {
            errors["name"] = ["A name of 1 to 100 characters."];
        }
        else if (await db.Set<SizeChart>().AnyAsync(c => c.Name.ToLower() == name.ToLower() && c.Id != id, cancellationToken))
        {
            errors["name"] = ["Another size chart has this name."];
        }

        return (name, CheckMeasurements(input?.Measurements, errors), errors);
    }

    /// <summary>Checks and tidies the measurements; returns them as JSON (numbers rounded to one decimal).</summary>
    public static string CheckMeasurements(JsonElement? input, Dictionary<string, string[]> errors)
    {
        const string Field = "measurements";
        if (input is not { ValueKind: JsonValueKind.Object } table)
        {
            errors[Field] = ["Give each size's measurements, e.g. {\"M\": {\"chest_cm\": 100, \"length_cm\": 72}}."];
            return "{}";
        }

        var sizes = table.EnumerateObject().ToList();
        if (sizes.Count is 0 or > MaxSizes)
        {
            errors[Field] = [$"1 to {MaxSizes} sizes."];
            return "{}";
        }

        var result = new Dictionary<string, Dictionary<string, decimal>>();
        string[]? keys = null;
        foreach (var size in sizes)
        {
            var label = size.Name.Trim();
            if (label.Length is 0 or > 10 || result.ContainsKey(label))
            {
                errors[$"{Field}.{size.Name}"] = ["Size names are 1 to 10 characters, each used once."];
                continue;
            }

            if (size.Value.ValueKind != JsonValueKind.Object || size.Value.EnumerateObject().Count() is 0 or > MaxMeasurements)
            {
                errors[$"{Field}.{label}"] = [$"1 to {MaxMeasurements} measurements per size."];
                continue;
            }

            var row = new Dictionary<string, decimal>();
            foreach (var measurement in size.Value.EnumerateObject())
            {
                if (!MeasurementKey().IsMatch(measurement.Name))
                {
                    errors[$"{Field}.{label}.{measurement.Name}"] = ["Measurement names are lower case with underscores, e.g. chest_cm."];
                }
                else if (measurement.Value.ValueKind != JsonValueKind.Number || !measurement.Value.TryGetDecimal(out var value) || value is <= 0 or > 1000)
                {
                    errors[$"{Field}.{label}.{measurement.Name}"] = ["A number above 0 and at most 1000."];
                }
                else
                {
                    row[measurement.Name] = Math.Round(value, 1);
                }
            }

            var rowKeys = row.Keys.Order(StringComparer.Ordinal).ToArray();
            keys ??= rowKeys;
            if (!keys.SequenceEqual(rowKeys) && !errors.Keys.Any(k => k.StartsWith($"{Field}.{label}.", StringComparison.Ordinal)))
            {
                errors[$"{Field}.{label}"] = [$"Every size needs the same measurements ({string.Join(", ", keys)})."];
            }

            result[label] = row;
        }

        return JsonSerializer.Serialize(result);
    }
}
