using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StyleStore.Persistence;
using StyleStore.Web;

namespace StyleStore.Platform.Endpoints;

/// <summary>Both rule sets the settings page edits.</summary>
public sealed record AdminSettings(ShippingSettings Shipping, CodSettings Cod);

/// <summary>
/// /api/v1/admin/settings (settings.write, owner): the delivery fee rule and the COD rules. Each PUT replaces one rule set,
/// is validated and audited with before and after.
/// </summary>
public static class SettingsEndpoints
{
    private const long MaxRupeesMinor = 100_000_000; // ₹10,00,000

    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet(string.Empty, async (IStoreSettings settings, CancellationToken ct) => Results.Ok(new AdminSettings(
                await settings.GetAsync(ShippingSettings.Key, ShippingSettings.Default, ct),
                await settings.GetAsync(CodSettings.Key, CodSettings.Default, ct))))
            .RequirePermission(Permissions.SettingsWrite).NeverCache();

        group.MapPut("/shipping", async (ShippingSettings? body, ClaimsPrincipal user, IStoreSettings settings, IAuditLog audit, CommerceDbContext db, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (body is null || body.FreeAboveMinor is < 0 or > MaxRupeesMinor)
            {
                errors["freeAboveMinor"] = ["Enter a free-delivery threshold from ₹0 (always free) to ₹10,00,000."];
            }

            if (body is null || body.FeeMinor is < 0 or > 100_000)
            {
                errors["feeMinor"] = ["Enter a delivery fee from ₹0 to ₹1,000."];
            }

            return errors.Count > 0 ? ApiProblems.Validation(errors) : await SaveAsync(ShippingSettings.Key, body!, ShippingSettings.Default, user, settings, audit, db, ct);
        }).RequirePermission(Permissions.SettingsWrite);

        group.MapPut("/cod", async (CodSettings? body, ClaimsPrincipal user, IStoreSettings settings, IAuditLog audit, CommerceDbContext db, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (body is null)
            {
                return ApiProblems.Validation(new Dictionary<string, string[]> { ["enabled"] = ["Send the COD rules."] });
            }

            if (body.MaxOrderMinor is < 100 or > MaxRupeesMinor)
            {
                errors["maxOrderMinor"] = ["Enter a COD limit from ₹1 to ₹10,00,000."];
            }

            if (body.FeeMinor is < 0 or > 100_000)
            {
                errors["feeMinor"] = ["Enter a COD fee from ₹0 to ₹1,000."];
            }

            if (body.MaxRefusedDeliveries is < 1 or > 20)
            {
                errors["maxRefusedDeliveries"] = ["Enter 1 to 20 refused deliveries."];
            }

            if (body.MaxOrdersPerPhonePerDay is < 1 or > 20)
            {
                errors["maxOrdersPerPhonePerDay"] = ["Enter 1 to 20 orders a day."];
            }

            if (body.ConfirmAboveMinor is < 100 or > MaxRupeesMinor)
            {
                errors["confirmAboveMinor"] = ["Enter an amount from ₹1, or leave it empty for none."];
            }

            return errors.Count > 0 ? ApiProblems.Validation(errors) : await SaveAsync(CodSettings.Key, body, CodSettings.Default, user, settings, audit, db, ct);
        }).RequirePermission(Permissions.SettingsWrite);
    }

    private static async Task<IResult> SaveAsync<T>(
        string key, T value, T fallback, ClaimsPrincipal user, IStoreSettings settings, IAuditLog audit, CommerceDbContext db, CancellationToken ct)
        where T : class
    {
        var before = await settings.GetAsync(key, fallback, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await settings.SetAsync(key, value, ct);
        audit.Record($"admin:{user.FindFirstValue(ClaimTypes.NameIdentifier)}", "settings.saved", "settings", key, before, value);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(value);
    }
}
