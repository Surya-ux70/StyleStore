using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using StyleStore.Identity.Auth;
using StyleStore.Identity.Customers;
using StyleStore.Identity.Endpoints;
using StyleStore.Identity.Infrastructure;
using StyleStore.Identity.Otp;
using StyleStore.Identity.Sms;
using StyleStore.Persistence;
using StyleStore.SharedKernel.Sms;

namespace StyleStore.Identity;

public static class IdentityModule
{
    /// <summary>Register after AddPlatform(): the model contributions are applied in registration order.</summary>
    public static IServiceCollection AddIdentity(this IServiceCollection services)
    {
        services.AddSingleton<IModelContribution, IdentityModelContribution>();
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
            .ValidateOnStart();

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

        services.AddSingleton<CsrfService>();
        services.AddSingleton<SessionCookies>();
        services.AddScoped<OtpService>();
        services.AddScoped<CustomerSessions>();
        services.AddScoped<CustomerAccounts>();
        services.AddScoped<SignInService>();

        // Customers sign in with the ss_session cookie; admins get their own scheme and cookie (see the admin tasks).
        services.AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, CustomerSessionHandler>(AuthConstants.CustomerScheme, null);
        services.AddAuthorization(options => options.AddPolicy(
            AuthConstants.CustomerPolicy,
            policy => policy.AddAuthenticationSchemes(AuthConstants.CustomerScheme).RequireAuthenticatedUser()));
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
        AuthEndpoints.Map(app.MapGroup("/api/v1/auth"));
        MeEndpoints.Map(app.MapGroup("/api/v1/me").RequireAuthorization(AuthConstants.CustomerPolicy));
        return app;
    }
}
