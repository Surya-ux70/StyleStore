using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StyleStore.Orders.Checkout;
using StyleStore.Persistence;
using StyleStore.Web;

namespace StyleStore.Orders.Endpoints;

/// <summary>
/// /api/v1/checkout (LLD section 6, signed-in customers). Every call needs an Idempotency-Key header (a UUID): the same key
/// with the same body replays the first answer, a different body is 409 IDEMPOTENCY_CONFLICT (LLD section 7).
/// </summary>
public static class CheckoutEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPost("/sessions", async (StartCheckoutRequest? body, HttpContext http, ClaimsPrincipal user, CheckoutService checkout, IIdempotencyStore keys, CancellationToken ct) =>
            await IdempotentAsync(http, keys, $"checkout:create:{user.CustomerId()}", body, () => checkout.StartAsync(user.CustomerId(), body, ct), ct));

        group.MapPost("/sessions/{id:guid}/confirm", async (Guid id, ConfirmCheckoutRequest? body, HttpContext http, ClaimsPrincipal user, ConfirmCheckout confirm, IIdempotencyStore keys, CancellationToken ct) =>
            await IdempotentAsync(http, keys, $"checkout:confirm:{id}", body, () => confirm.ConfirmAsync(user.CustomerId(), id, body, ct), ct));
    }

    /// <summary>Runs <paramref name="action"/> once per Idempotency-Key and stores its answer for replay (not 5xx answers, which may be retried).</summary>
    internal static async Task<IResult> IdempotentAsync<TBody>(
        HttpContext http, IIdempotencyStore keys, string scope, TBody body, Func<Task<CheckoutAnswer>> action, CancellationToken ct)
    {
        if (!Guid.TryParse(http.Request.Headers["Idempotency-Key"].ToString(), out var key))
        {
            return ApiProblems.Validation(new Dictionary<string, string[]> { ["Idempotency-Key"] = ["Send an Idempotency-Key header (a UUID)."] }, "Idempotency-Key missing");
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body, CheckoutService.Json)));
        var begin = await keys.BeginAsync(key, scope, hash, ct);
        switch (begin.State)
        {
            case IdempotencyState.Replay:
                http.Response.Headers["Idempotent-Replayed"] = "true";
                return Results.Text(begin.ResponseJson!, begin.StatusCode >= 400 ? "application/problem+json" : "application/json", Encoding.UTF8, begin.StatusCode);
            case IdempotencyState.Conflict:
                return ApiProblems.Create(StatusCodes.Status409Conflict, ApiErrorCodes.IdempotencyConflict, "This Idempotency-Key was already used for a different request.");
            case IdempotencyState.InProgress:
                return ApiProblems.Create(StatusCodes.Status409Conflict, ApiErrorCodes.IdempotencyConflict, "The same request is still being processed. Try again in a moment.");
        }

        CheckoutAnswer answer;
        try
        {
            answer = await action();
        }
        catch
        {
            await keys.AbandonAsync(key, scope, CancellationToken.None);
            throw;
        }

        var json = JsonSerializer.Serialize(answer.Body, CheckoutService.Json);
        if (answer.Retryable || answer.StatusCode >= 500)
        {
            await keys.AbandonAsync(key, scope, CancellationToken.None);
        }
        else
        {
            await keys.CompleteAsync(key, scope, answer.StatusCode, json, CancellationToken.None);
        }

        return Results.Text(json, answer.IsProblem ? "application/problem+json" : "application/json", Encoding.UTF8, answer.StatusCode);
    }
}
