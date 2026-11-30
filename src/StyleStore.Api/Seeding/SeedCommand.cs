using Microsoft.EntityFrameworkCore;
using StyleStore.Catalog.Domain;
using StyleStore.Migrations;
using StyleStore.SharedKernel;

namespace StyleStore.Api.Seeding;

/// <summary>
/// `dotnet run --project src/StyleStore.Api -- seed [--reset] [--seed N] [--connection "..."]`.
/// Applies pending migrations, then fills an empty catalog with sample data. Refuses to run in Production.
/// </summary>
public static class SeedCommand
{
    private static readonly string Usage =
        "Usage: seed [--reset] [--seed <number>] [--connection <npgsql connection string>]\n" +
        "  --reset       wipe catalog, inventory and outbox data first, then seed again (development only)\n" +
        "  --seed        random seed for reproducible data (default " + CatalogSeeder.DefaultRandomSeed + ")\n" +
        "  --connection  overrides ConnectionStrings__Default";

    // Every table the seeder writes. No CASCADE on purpose: if a later module references these
    // tables, the reset fails loudly instead of silently wiping that module's data too.
    private const string ResetSql =
        "TRUNCATE TABLE catalog.variant_facets, catalog.collection_products, catalog.product_categories, " +
        "catalog.media, catalog.variants, catalog.colours, catalog.products, catalog.collections, " +
        "catalog.categories, catalog.size_charts, catalog.brands, " +
        "inventory.stock, inventory.reservations, inventory.movements, inventory.stock_alerts, cart.cart_lines, platform.outbox_messages " +
        "RESTART IDENTITY";

    /// <summary>Returns null when <paramref name="args"/> is not the seed command; otherwise the process exit code.</summary>
    public static async Task<int?> TryRunAsync(
        string[] args,
        TextWriter? stdout = null,
        TextWriter? stderr = null,
        string? environmentName = null,
        IClock? clock = null,
        CancellationToken cancellationToken = default)
    {
        if (args.Length == 0 || !string.Equals(args[0], "seed", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        stdout ??= Console.Out;
        stderr ??= Console.Error;

        if (!TryParse(args[1..], out var reset, out var randomSeed, out var connection, out var parseError))
        {
            await stderr.WriteLineAsync($"{parseError}\n{Usage}");
            return 1;
        }

        // ASP.NET treats an unset environment as Production, so do the same.
        var environment = environmentName ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Production";
        if (string.Equals(environment, "Production", StringComparison.OrdinalIgnoreCase))
        {
            await stderr.WriteLineAsync(
                "Refusing to seed sample data in Production. Set ASPNETCORE_ENVIRONMENT=Development (or Staging) to seed.");
            return 1;
        }

        connection ??= Environment.GetEnvironmentVariable("ConnectionStrings__Default");
        if (string.IsNullOrWhiteSpace(connection))
        {
            await stderr.WriteLineAsync("No connection string. Set ConnectionStrings__Default in .env or pass --connection.");
            return 1;
        }

        try
        {
            await using var db = CommerceDbContextFactory.Create(connection);
            await db.Database.MigrateAsync(cancellationToken);

            var existing = await db.Set<Product>().CountAsync(cancellationToken);
            if (existing > 0 && !reset)
            {
                await stdout.WriteLineAsync(
                    $"Catalog already has {existing} products; nothing to do. Use --reset to wipe and re-seed (development only).");
                return 0;
            }

            if (reset)
            {
                await db.Database.ExecuteSqlRawAsync(ResetSql, cancellationToken);
                db.ChangeTracker.Clear();
            }

            var summary = await new CatalogSeeder(db, clock ?? new SystemClock(), randomSeed).SeedAsync(cancellationToken);
            await stdout.WriteLineAsync($"Seeded {summary}.");
            return 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await stderr.WriteLineAsync($"Seed failed: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    private static bool TryParse(
        string[] args, out bool reset, out int randomSeed, out string? connection, out string? error)
    {
        reset = false;
        randomSeed = CatalogSeeder.DefaultRandomSeed;
        connection = null;
        error = null;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--reset":
                    reset = true;
                    break;
                case "--seed" when i + 1 < args.Length && int.TryParse(args[i + 1], out var parsed):
                    randomSeed = parsed;
                    i++;
                    break;
                case "--connection" when i + 1 < args.Length:
                    connection = args[++i];
                    break;
                default:
                    error = $"Unknown or incomplete option: {args[i]}";
                    return false;
            }
        }

        return true;
    }
}
