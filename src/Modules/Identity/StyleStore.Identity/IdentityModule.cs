using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using StyleStore.Identity.Admin;
using StyleStore.Identity.Auth;
using StyleStore.Identity.Customers;
using StyleStore.Identity.Endpoints;
using StyleStore.Identity.Infrastructure;
using StyleStore.Identity.Otp;
using StyleStore.Identity.Sms;
using StyleStore.Persistence;
using StyleStore.SharedKernel.Sms;
using StyleStore.Web;

namespace StyleStore.Identity;

public static class IdentityModule
{
    /// <summary>Register after AddPlatform(): the model contributions are applied in registration order.</summary>
    public static IServiceCollection AddIdentity(this IServiceCollection services)
    {
        services.AddSingleton<IModelContribution, IdentityModelContribution>();
        services.AddScoped<ICustomerDirectory, CustomerDirectory>();
        return services;
    }

    /// <summary>
    /// SMS sending (MSG91, or the console in Development), validated at start-up. The API gets it through AddIdentityAuth;
    /// the worker calls it directly to send order messages.
    /// </summary>
    public static IServiceCollection AddSmsSending(this IServiceCollection services)
    {
        services.AddOptions<SmsOptions>().BindConfiguration(SmsOptions.Section).ValidateOnStart();
        services.AddSingleton<IValidateOptions<SmsOptions>, SmsOptionsValidator>();
        services.AddHttpClient<Msg91SmsSender>(client => client.Timeout = TimeSpan.FromSeconds(10));
        services.AddTransient<ConsoleSmsSender>();
        services.AddTransient<ISmsSender>(sp =>
        {
            var provider = SmsOptionsValidator.EffectiveProvider(sp.GetRequiredService<IOptions<SmsOptions>>().Value, sp.GetRequiredService<IHostEnvironment>());
            return provider.Equals("Msg91", StringComparison.OrdinalIgnoreCase)
                ? sp.GetRequiredService<Msg91SmsSender>()
                : sp.GetRequiredService<ConsoleSmsSender>();
        });
        return services;
    }

    /// <summary>
    /// The sign-in services (OTP, SMS, sessions, CSRF). Only the API calls this: it needs secrets the worker does not
    /// have, and it refuses to start without them.
    /// </summary>
    public static IServiceCollection AddIdentityAuth(this IServiceCollection services)
    {
        services.AddOptions<AuthOptions>()
            .BindConfiguration(AuthOptions.Section)
            .Validate(
                o => o.OtpHmacKey.Length >= AuthOptions.MinKeyLength,
                $"Auth__OtpHmacKey must be set to at least {AuthOptions.MinKeyLength} characters (generate one with: openssl rand -base64 48).")
            .Validate(
                o => o.TotpKeyBytes() is not null,
                "Auth__TotpEncryptionKey must be the base64 of exactly 32 bytes (generate one with: openssl rand -base64 32).")
            .ValidateOnStart();

        services.AddSmsSending();

        services.AddSingleton<CsrfService>();
        services.AddSingleton<SessionCookies>();
        services.AddScoped<OtpService>();
        services.AddScoped<CustomerSessions>();
        services.AddScoped<CustomerAccounts>();
        services.AddScoped<Wishlist>();
        services.AddScoped<Addresses>();
        services.AddScoped<SignInService>();
        services.AddScoped<AdminAuthService>();
        services.AddScoped<AdminPasswordService>();
        services.AddScoped<AdminUsersService>();
        services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, PermissionHandler>();

        // Customers sign in with ss_session, admins with ss_admin: two schemes, never interchangeable.
        services.AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, CustomerSessionHandler>(AuthConstants.CustomerScheme, null)
            .AddScheme<AuthenticationSchemeOptions, AdminSessionHandler>(AuthConstants.AdminScheme, null);
        services.AddAuthorization(options =>
        {
            options.AddPolicy(AuthConstants.CustomerPolicy, policy => policy.AddAuthenticationSchemes(AuthConstants.CustomerScheme).RequireAuthenticatedUser());
            options.AddPolicy(AuthConstants.AdminPolicy, policy => policy.AddAuthenticationSchemes(AuthConstants.AdminScheme).RequireAuthenticatedUser());
        });
        return services;
    }

    /// <summary>CSRF check, then authentication and authorization. Goes after routing and the response cache.</summary>
    public static IApplicationBuilder UseIdentityAuth(this IApplicationBuilder app)
    {
        app.UseMiddleware<CsrfMiddleware>();
        app.UseAuthentication();
        return app.UseAuthorization();
    }

    public static IEndpointRouteBuilder MapIdentity(this IEndpointRouteBuilder app)
    {
        // Customers: the general public limit; the OTP rules add their own per-phone and per-IP limits.
        AuthEndpoints.Map(app.MapGroup("/api/v1/auth").RequireRateLimiting(PublicRateLimiting.PolicyName));
        MeEndpoints.Map(app.MapGroup("/api/v1/me").RequireAuthorization(AuthConstants.CustomerPolicy).RequireRateLimiting(PublicRateLimiting.PolicyName));
        WishlistEndpoints.Map(app.MapGroup("/api/v1/account/wishlist").RequireCustomer().RequireRateLimiting(PublicRateLimiting.PolicyName));
        AddressEndpoints.Map(app.MapGroup("/api/v1/account/addresses").RequireCustomer().RequireRateLimiting(PublicRateLimiting.PolicyName));

        // Admin sign-in: a stricter per-IP limit on top of the per-account lockout.
        AdminAuthEndpoints.Map(app.MapGroup("/api/v1/admin/auth").RequireRateLimiting(PublicRateLimiting.AuthPolicyName));

        // Admin areas: every endpoint declares its permission (RequirePermission); the group adds the general limit.
        AdminUsersEndpoints.Map(app.MapGroup("/api/v1/admin/users").RequireRateLimiting(PublicRateLimiting.PolicyName));
        return app;
    }
}
