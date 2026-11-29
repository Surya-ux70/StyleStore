using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StyleStore.Inventory.Alerts;
using StyleStore.Web;

namespace StyleStore.Inventory.Endpoints;

public sealed record StockAlertBody(Guid? VariantId);

/// <summary>POST /api/v1/account/stock-alerts {variantId} → 201 (LLD section 6). The group requires a signed-in customer.</summary>
internal static class StockAlertEndpoints
{
    public static void Map(RouteGroupBuilder group) =>
        group.MapPost(string.Empty, async (StockAlertBody? body, ClaimsPrincipal user, StockAlerts alerts, CancellationToken ct) =>
        {
            if (body?.VariantId is not { } variantId || variantId == Guid.Empty)
            {
                return Invalid("variantId", "Choose a size.");
            }

            var (outcome, createdAt) = await alerts.SubscribeAsync(user.CustomerId(), variantId, ct);
            return outcome switch
            {
                StockAlertOutcome.Created => Results.Json(new { variantId, createdAt }, statusCode: StatusCodes.Status201Created),
                StockAlertOutcome.UnknownVariant => ApiProblems.NotFound("Size not found"),
                StockAlertOutcome.InStock => Invalid("variantId", "This size is in stock now."),
                StockAlertOutcome.NeedsEmail => Invalid("email", "Add your email so we can tell you when it is back."),
                _ => Invalid("variantId", $"You are already waiting for {StockAlerts.MaxPending} sizes. We will email you as they come back."),
            };
        });

    private static IResult Invalid(string field, string message) =>
        ApiProblems.Validation(new Dictionary<string, string[]> { [field] = [message] });
}
