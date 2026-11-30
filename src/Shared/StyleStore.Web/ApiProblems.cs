using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace StyleStore.Web;

/// <summary>Stable, machine-readable error codes (LLD section 6). Clients switch on these, never on the title.</summary>
public static class ApiErrorCodes
{
    public const string ValidationFailed = "VALIDATION_FAILED";
    public const string NotFound = "NOT_FOUND";
    public const string Forbidden = "FORBIDDEN";
    public const string RateLimited = "RATE_LIMITED";
    public const string InternalError = "INTERNAL_ERROR";

    // Not in the LLD list: 401 needed a code, and an SMS outage is not the caller's mistake.
    public const string Unauthenticated = "UNAUTHENTICATED";
    public const string SmsUnavailable = "SMS_UNAVAILABLE";

    // Not in the LLD list either: the shipping provider is down and no saved answer exists for the pincode.
    public const string ShippingUnavailable = "SHIPPING_UNAVAILABLE";

    // From the LLD list (sign-in).
    public const string OtpInvalid = "OTP_INVALID";
    public const string OtpExpired = "OTP_EXPIRED";
    public const string OtpLocked = "OTP_LOCKED";

    // From the LLD list (bag and checkout, M5).
    public const string OutOfStock = "OUT_OF_STOCK";
    public const string PriceChanged = "PRICE_CHANGED";
    public const string CouponInvalid = "COUPON_INVALID";
    public const string PincodeNotServiceable = "PINCODE_NOT_SERVICEABLE";
    public const string CodNotAvailable = "COD_NOT_AVAILABLE";
    public const string CheckoutExpired = "CHECKOUT_EXPIRED";
    public const string PaymentVerificationFailed = "PAYMENT_VERIFICATION_FAILED";
    public const string IdempotencyConflict = "IDEMPOTENCY_CONFLICT";

    // Not in the LLD list: Razorpay could not create the order, so the shopper should retry or choose COD.
    public const string PaymentUnavailable = "PAYMENT_UNAVAILABLE";

    // Admin sign-in (not in the LLD list, which predates the admin API).
    public const string AccountLocked = "ACCOUNT_LOCKED";
}

/// <summary>
/// Every error the API returns is RFC 7807 problem details with a <c>code</c> extension. Endpoints use the
/// helpers here; <see cref="AddApiProblems"/> makes framework-generated errors (unknown route, unhandled
/// exception, bad JSON) follow the same shape.
/// </summary>
public static class ApiProblems
{
    private const string TypeBase = "https://stylestore.local/errors/";

    public static IResult Validation(IDictionary<string, string[]> errors, string title = "The request is not valid") =>
        Results.Problem(
            statusCode: StatusCodes.Status400BadRequest,
            title: title,
            type: TypeFor(ApiErrorCodes.ValidationFailed),
            extensions: new Dictionary<string, object?> { ["code"] = ApiErrorCodes.ValidationFailed, ["errors"] = errors });

    public static IResult NotFound(string title) =>
        Results.Problem(
            statusCode: StatusCodes.Status404NotFound,
            title: title,
            type: TypeFor(ApiErrorCodes.NotFound),
            extensions: new Dictionary<string, object?> { ["code"] = ApiErrorCodes.NotFound });

    /// <summary>Any problem with a stable code. Extensions are added next to <c>code</c> (for example <c>errors</c> or <c>attemptsLeft</c>).</summary>
    public static IResult Create(int status, string code, string title, IDictionary<string, object?>? extensions = null)
    {
        var all = new Dictionary<string, object?> { ["code"] = code };
        foreach (var (key, value) in extensions ?? new Dictionary<string, object?>())
        {
            all[key] = value;
        }

        return Results.Problem(statusCode: status, title: title, type: TypeFor(code), extensions: all);
    }

    public static IResult Unauthenticated(string title = "Sign in required") => Create(StatusCodes.Status401Unauthorized, ApiErrorCodes.Unauthenticated, title);

    public static IResult Forbidden(string title = "You do not have access to this") => Create(StatusCodes.Status403Forbidden, ApiErrorCodes.Forbidden, title);

    public static string TypeFor(string code) => TypeBase + code.ToLowerInvariant().Replace('_', '-');

    public static string? CodeFor(int status) => status switch
    {
        StatusCodes.Status400BadRequest => ApiErrorCodes.ValidationFailed,
        StatusCodes.Status401Unauthorized => ApiErrorCodes.Unauthenticated,
        StatusCodes.Status403Forbidden => ApiErrorCodes.Forbidden,
        StatusCodes.Status404NotFound => ApiErrorCodes.NotFound,
        StatusCodes.Status429TooManyRequests => ApiErrorCodes.RateLimited,
        >= 500 => ApiErrorCodes.InternalError,
        _ => null,
    };

    /// <summary>Registers problem details and gives every generated problem a <c>code</c> and a stable <c>type</c>.</summary>
    public static IServiceCollection AddApiProblems(this IServiceCollection services) =>
        services.AddProblemDetails(o => o.CustomizeProblemDetails = Customize);

    private static void Customize(ProblemDetailsContext context)
    {
        var problem = context.ProblemDetails;
        if (!problem.Extensions.ContainsKey("code") && problem.Status is { } status && CodeFor(status) is { } code)
        {
            problem.Extensions["code"] = code;
            problem.Type = TypeFor(code);
        }

        // Server errors never explain themselves to the caller; the trace id is enough to find the log line.
        if (problem.Status >= 500)
        {
            problem.Detail = null;
            problem.Title = "Something went wrong";
        }
    }
}
