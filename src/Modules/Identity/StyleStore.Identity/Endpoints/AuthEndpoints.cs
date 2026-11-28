using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StyleStore.Identity.Auth;
using StyleStore.Identity.Customers;
using StyleStore.Identity.Otp;
using StyleStore.SharedKernel;
using StyleStore.Web;

namespace StyleStore.Identity.Endpoints;

public sealed record OtpRequestBody(string? Phone);

public sealed record OtpVerifyBody(Guid? RequestId, string? Code);

/// <summary>/api/v1/auth: CSRF token, OTP request and verify, logout (LLD section 6).</summary>
internal static class AuthEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/csrf", (HttpContext http, CsrfService csrf, SessionCookies cookies) =>
        {
            // Keep the browser's token if it is still ours, so several tabs agree.
            var existing = http.Request.Cookies[AuthConstants.CsrfCookie];
            var token = csrf.IsValid(existing) ? existing! : csrf.NewToken();
            cookies.SetCsrf(http.Response, token);
            return Results.Ok(new { token });
        }).NeverCache();

        group.MapPost("/otp/request", async (OtpRequestBody? body, HttpContext http, OtpService otp, CancellationToken ct) =>
        {
            var result = await otp.RequestAsync(body?.Phone, ClientIp(http), ct);
            return result.Status switch
            {
                OtpIssueStatus.Sent => Results.Json(
                    new { requestId = result.RequestId, resendAfterSeconds = result.RetryAfterSeconds },
                    statusCode: StatusCodes.Status202Accepted),
                OtpIssueStatus.InvalidPhone => ApiProblems.Validation(
                    new Dictionary<string, string[]> { ["phone"] = ["Enter a valid 10-digit Indian mobile number."] }),
                OtpIssueStatus.TooSoon => Wait(http, ApiErrorCodes.RateLimited, "Please wait before asking for another code", result.RetryAfterSeconds),
                OtpIssueStatus.PhoneLimit or OtpIssueStatus.IpLimit =>
                    Wait(http, ApiErrorCodes.RateLimited, "Too many codes requested. Try again later", result.RetryAfterSeconds),
                OtpIssueStatus.Locked => Wait(http, ApiErrorCodes.OtpLocked, "Too many wrong codes. Try again later", result.RetryAfterSeconds),
                _ => ApiProblems.Create(
                    StatusCodes.Status503ServiceUnavailable, ApiErrorCodes.SmsUnavailable, "We could not send the code. Please try again"),
            };
        });

        group.MapPost("/otp/verify", async (
            OtpVerifyBody? body, HttpContext http, OtpService otp, SignInService signIn, SessionCookies cookies, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (body?.RequestId is null || body.RequestId == Guid.Empty)
            {
                errors["requestId"] = ["requestId is required."];
            }

            if (string.IsNullOrWhiteSpace(body?.Code))
            {
                errors["code"] = ["code is required."];
            }

            if (errors.Count > 0)
            {
                return ApiProblems.Validation(errors);
            }

            var result = await otp.VerifyAsync(body!.RequestId!.Value, body.Code!.Trim(), ct);
            switch (result.Status)
            {
                case OtpVerifyStatus.Verified:
                    var signedIn = await signIn.SignInAsync(
                        result.Phone!,
                        ClientIp(http),
                        http.Request.Headers.UserAgent.ToString(),
                        http.Request.Cookies[AuthConstants.SessionCookie],
                        http.Request.Cookies[GuestCartCookie.Name],
                        ct);
                    cookies.SetSession(http.Response, signedIn.SessionToken, signedIn.Lifetime);
                    return Results.Ok(new { customer = signedIn.Profile });
                case OtpVerifyStatus.Expired:
                    return ApiProblems.Create(StatusCodes.Status400BadRequest, ApiErrorCodes.OtpExpired, "That code has expired. Request a new one");
                case OtpVerifyStatus.Locked:
                    return Wait(http, ApiErrorCodes.OtpLocked, "Too many wrong codes. Try again later", result.RetryAfterSeconds);
                default:
                    return ApiProblems.Create(
                        StatusCodes.Status400BadRequest,
                        ApiErrorCodes.OtpInvalid,
                        "That code is not right",
                        new Dictionary<string, object?> { ["attemptsLeft"] = result.AttemptsLeft });
            }
        });

        group.MapPost("/logout", async (HttpContext http, CustomerSessions sessions, SessionCookies cookies, CancellationToken ct) =>
        {
            // Signing out when already signed out is not an error: the end state is the same.
            if (http.Request.Cookies[AuthConstants.SessionCookie] is { Length: > 0 } token)
            {
                await sessions.RevokeAsync(token, ct);
            }

            cookies.ClearSession(http.Response);
            return Results.NoContent();
        });
    }

    /// <summary>429 with a Retry-After header and a stable code.</summary>
    private static IResult Wait(HttpContext http, string code, string title, int seconds)
    {
        http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        return ApiProblems.Create(
            StatusCodes.Status429TooManyRequests, code, title, new Dictionary<string, object?> { ["retryAfterSeconds"] = seconds });
    }

    internal static IPAddress? ClientIp(HttpContext http)
    {
        var ip = http.Connection.RemoteIpAddress;
        return ip is { IsIPv4MappedToIPv6: true } ? ip.MapToIPv4() : ip;
    }
}
