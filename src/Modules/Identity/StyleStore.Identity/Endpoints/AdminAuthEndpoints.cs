using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StyleStore.Identity.Admin;
using StyleStore.Identity.Auth;
using StyleStore.Web;

namespace StyleStore.Identity.Endpoints;

public sealed record AdminLoginBody(string? Email, string? Password);

public sealed record AdminChallengeBody(string? ChallengeId, string? Code);

public sealed record AdminForgotBody(string? Email);

public sealed record AdminResetBody(string? Token, string? Password);

/// <summary>/api/v1/admin/auth (build plan, admin API reference). Sign-in is public; me and logout need an admin session.</summary>
internal static class AdminAuthEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPost("/login", async (AdminLoginBody? body, HttpContext http, AdminAuthService auth, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body?.Email) || string.IsNullOrEmpty(body.Password))
            {
                return ApiProblems.Validation(new Dictionary<string, string[]> { ["email"] = ["Enter your email and password."] });
            }

            var result = await auth.LoginAsync(body.Email, body.Password, AuthEndpoints.ClientIp(http), ct);
            return result.Status switch
            {
                AdminLoginStatus.Challenge => Results.Ok(new { challengeId = result.ChallengeToken, needsTotpSetup = result.NeedsTotpSetup }),
                AdminLoginStatus.Locked => Locked(http, result.RetryAfterSeconds),
                _ => ApiProblems.Unauthenticated("Email or password is wrong"),
            };
        });

        group.MapPost("/totp/setup", async (AdminChallengeBody? body, AdminAuthService auth, CancellationToken ct) =>
        {
            var result = await auth.SetupAsync(body?.ChallengeId, ct);
            return result.Status switch
            {
                TotpSetupStatus.Ready => Results.Ok(new { otpauthUri = result.OtpAuthUri, secret = result.Secret, recoveryCodes = result.RecoveryCodes }),
                TotpSetupStatus.AlreadySetUp => ApiProblems.Validation(new Dictionary<string, string[]> { ["challengeId"] = ["Two-factor sign-in is already set up. Enter a code instead."] }),
                _ => ApiProblems.Unauthenticated("Your sign-in expired. Start again"),
            };
        }).NeverCache();

        group.MapPost("/totp/confirm", async (AdminChallengeBody? body, HttpContext http, AdminAuthService auth, SessionCookies cookies, CancellationToken ct) =>
            SignedIn(http, cookies, await auth.ConfirmSetupAsync(
                body?.ChallengeId, body?.Code, AuthEndpoints.ClientIp(http), http.Request.Headers.UserAgent.ToString(),
                http.Request.Cookies[AuthConstants.AdminDeviceCookie], ct)));

        group.MapPost("/totp/verify", async (AdminChallengeBody? body, HttpContext http, AdminAuthService auth, SessionCookies cookies, CancellationToken ct) =>
            SignedIn(http, cookies, await auth.VerifyAsync(
                body?.ChallengeId, body?.Code, AuthEndpoints.ClientIp(http), http.Request.Headers.UserAgent.ToString(),
                http.Request.Cookies[AuthConstants.AdminDeviceCookie], ct)));

        group.MapPost("/logout", async (HttpContext http, AdminAuthService auth, SessionCookies cookies, CancellationToken ct) =>
        {
            if (http.Request.Cookies[AuthConstants.AdminCookie] is { Length: > 0 } token)
            {
                await auth.LogoutAsync(token, ct);
            }

            cookies.ClearAdmin(http.Response);
            return Results.NoContent();
        });

        group.MapGet("/me", async (ClaimsPrincipal user, AdminAuthService auth, CancellationToken ct) =>
            await auth.GetMeAsync(Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!), ct) is { } me
                ? Results.Ok(me)
                : ApiProblems.Unauthenticated("Admin sign-in required"))
            .RequireAuthorization(AuthConstants.AdminPolicy)
            .NeverCache();

        group.MapPost("/password/forgot", async (AdminForgotBody? body, AdminPasswordService passwords, CancellationToken ct) =>
        {
            await passwords.ForgotAsync(body?.Email, ct);
            return Results.Accepted(); // the same answer whether or not the email is an admin
        });

        group.MapPost("/password/reset", async (AdminResetBody? body, AdminPasswordService passwords, CancellationToken ct) =>
        {
            var result = await passwords.ResetAsync(body?.Token, body?.Password, ct);
            return result.Status switch
            {
                PasswordResetStatus.Done => Results.NoContent(),
                PasswordResetStatus.WeakPassword => ApiProblems.Validation(new Dictionary<string, string[]> { ["password"] = [result.Problem!] }),
                _ => ApiProblems.Validation(new Dictionary<string, string[]> { ["token"] = ["This link has expired or was already used. Ask for a new one."] }),
            };
        });
    }

    private static IResult SignedIn(HttpContext http, SessionCookies cookies, AdminSignInResult result)
    {
        switch (result.Status)
        {
            case AdminSignInStatus.SignedIn:
                cookies.SetAdmin(http.Response, result.SessionToken!);
                cookies.SetAdminDevice(http.Response, result.DeviceToken!);
                return Results.Ok(new { admin = result.Admin, recoveryCodesLeft = result.RecoveryCodesLeft });
            case AdminSignInStatus.InvalidCode:
                return ApiProblems.Create(
                    StatusCodes.Status400BadRequest, ApiErrorCodes.OtpInvalid, "That code is not right",
                    new Dictionary<string, object?> { ["attemptsLeft"] = result.AttemptsLeft });
            case AdminSignInStatus.Locked:
                return Locked(http, result.RetryAfterSeconds);
            case AdminSignInStatus.SetupRequired:
                return ApiProblems.Validation(new Dictionary<string, string[]> { ["challengeId"] = ["Set up your authenticator app first."] });
            case AdminSignInStatus.AlreadySetUp:
                return ApiProblems.Validation(new Dictionary<string, string[]> { ["challengeId"] = ["Two-factor sign-in is already set up. Enter a code instead."] });
            default:
                return ApiProblems.Unauthenticated("Your sign-in expired. Start again");
        }
    }

    private static IResult Locked(HttpContext http, int seconds)
    {
        http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        return ApiProblems.Create(
            StatusCodes.Status429TooManyRequests, ApiErrorCodes.AccountLocked, "Too many failed attempts. Try again later",
            new Dictionary<string, object?> { ["retryAfterSeconds"] = seconds });
    }
}
