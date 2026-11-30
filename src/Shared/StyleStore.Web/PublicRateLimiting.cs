using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace StyleStore.Web;

/// <summary>
/// The "public catalog GETs: 120 per minute per IP" rule from the LLD. Endpoints opt in with
/// <c>.RequireRateLimiting(PublicRateLimiting.PolicyName)</c>; other groups get their own policies later.
/// The limit is <c>RateLimit:PermitPerMinute</c> (default 120). Requests answered from the cache still count.
/// </summary>
public static class PublicRateLimiting
{
    public const string PolicyName = "public-catalog";

    /// <summary>Stricter limit for admin sign-in (RateLimit:AuthPermitPerMinute, default 20 per IP per minute).</summary>
    public const string AuthPolicyName = "auth";
    public const int DefaultAuthPermitPerMinute = 20;
    public const int DefaultPermitPerMinute = 120;

    /// <summary>Bag writes (RateLimit:CartPermitPerMinute, default 60 per bag per minute).</summary>
    public const string CartPolicyName = "cart";
    public const int DefaultCartPermitPerMinute = 60;

    /// <summary>Checkout (RateLimit:CheckoutPermitPerMinute, default 10 per customer per minute).</summary>
    public const string CheckoutPolicyName = "checkout";
    public const int DefaultCheckoutPermitPerMinute = 10;

    public static IServiceCollection AddPublicRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(o => o.RejectionStatusCode = StatusCodes.Status429TooManyRequests);

        // Configured lazily so it sees the final configuration (environment, .env, test overrides).
        services.AddOptions<RateLimiterOptions>().Configure<IConfiguration>((options, config) =>
        {
            var permit = config.GetValue("RateLimit:PermitPerMinute", DefaultPermitPerMinute);
            options.AddPolicy(PolicyName, context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = permit, Window = TimeSpan.FromMinutes(1) }));

            var authPermit = config.GetValue("RateLimit:AuthPermitPerMinute", DefaultAuthPermitPerMinute);
            options.AddPolicy(AuthPolicyName, context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = authPermit, Window = TimeSpan.FromMinutes(1) }));

            // Bag changes: 60 per minute per bag (the ss_cart cookie, or the IP before there is one).
            var cartPermit = config.GetValue("RateLimit:CartPermitPerMinute", DefaultCartPermitPerMinute);
            options.AddPolicy(CartPolicyName, context => RateLimitPartition.GetFixedWindowLimiter(
                context.Request.Cookies["ss_cart"] is { Length: > 0 } cart ? "cart:" + cart : "ip:" + (context.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
                _ => new FixedWindowRateLimiterOptions { PermitLimit = cartPermit, Window = TimeSpan.FromMinutes(1) }));

            // Checkout: 10 per minute per customer (the session cookie), or per IP without one.
            var checkoutPermit = config.GetValue("RateLimit:CheckoutPermitPerMinute", DefaultCheckoutPermitPerMinute);
            options.AddPolicy(CheckoutPolicyName, context => RateLimitPartition.GetFixedWindowLimiter(
                context.Request.Cookies["ss_session"] is { Length: > 0 } session ? "session:" + session : "ip:" + (context.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
                _ => new FixedWindowRateLimiterOptions { PermitLimit = checkoutPermit, Window = TimeSpan.FromMinutes(1) }));

            options.OnRejected = async (rejected, cancellationToken) =>
            {
                var http = rejected.HttpContext;
                if (rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    http.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                }

                http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                await http.RequestServices.GetRequiredService<IProblemDetailsService>().TryWriteAsync(new ProblemDetailsContext
                {
                    HttpContext = http,
                    ProblemDetails = new ProblemDetails { Status = StatusCodes.Status429TooManyRequests, Title = "Too many requests" },
                });
            };
        });

        return services;
    }
}
