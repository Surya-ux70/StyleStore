using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using StyleStore.Payments.Endpoints;
using StyleStore.Payments.Gateway;
using StyleStore.Payments.Infrastructure;
using StyleStore.Persistence;
using StyleStore.Web;

namespace StyleStore.Payments;

public sealed record FakePayRequest(string? OrderId, bool? Succeed, string? Method);

/// <summary>
/// Payments (LLD sections 5, 8 and 9): Razorpay behind <see cref="IPaymentGateway"/> (a fake in Development and tests),
/// payment and refund records, and the Razorpay webhook.
/// </summary>
public static class PaymentsModule
{
    public static IServiceCollection AddPayments(this IServiceCollection services)
    {
        services.AddSingleton<IModelContribution, PaymentsModelContribution>();
        services.AddOptions<RazorpayOptions>().BindConfiguration(RazorpayOptions.Section).ValidateOnStart();
        services.AddSingleton<IValidateOptions<RazorpayOptions>, RazorpayOptionsValidator>();
        services.AddHttpClient<RazorpayGateway>(client => client.Timeout = TimeSpan.FromSeconds(20));
        // Development shares the fake's payments between the API and the worker through a file; tests keep them in memory.
        services.AddSingleton(sp => new FakePaymentGateway(sp.GetRequiredService<IHostEnvironment>().IsDevelopment()
            ? sp.GetRequiredService<IOptions<RazorpayOptions>>().Value.FakeStateFile ?? Path.Combine(Path.GetTempPath(), "stylestore-fake-razorpay.json")
            : null));
        services.AddTransient<IPaymentGateway>(sp =>
            RazorpayOptionsValidator.EffectiveProvider(sp.GetRequiredService<IOptions<RazorpayOptions>>().Value).Equals("Razorpay", StringComparison.OrdinalIgnoreCase)
                ? sp.GetRequiredService<RazorpayGateway>()
                : sp.GetRequiredService<FakePaymentGateway>());
        services.AddScoped<IPaymentLedger, PaymentLedger>();
        services.AddScoped<RazorpayWebhook>();
        return services;
    }

    public static IEndpointRouteBuilder MapPayments(this IEndpointRouteBuilder app)
    {
        // Not rate limited (LLD section 7): the signature is checked first.
        app.MapPost("/api/v1/webhooks/razorpay", (HttpRequest request, RazorpayWebhook webhook, CancellationToken ct) => webhook.HandleAsync(request, ct))
            .WithMetadata(new CsrfExempt());

        var environment = app.ServiceProvider.GetRequiredService<IHostEnvironment>();
        var options = app.ServiceProvider.GetRequiredService<IOptions<RazorpayOptions>>().Value;
        if (RazorpayOptionsValidator.IsLocal(environment) && RazorpayOptionsValidator.EffectiveProvider(options).Equals("Fake", StringComparison.OrdinalIgnoreCase))
        {
            // Development and tests only, with the fake gateway: plays the Razorpay widget so checkout can be tried without an account.
            app.MapPost("/api/v1/dev/payments/pay", (FakePayRequest? body, FakePaymentGateway fake) =>
            {
                if (string.IsNullOrWhiteSpace(body?.OrderId))
                {
                    return ApiProblems.Validation(new Dictionary<string, string[]> { ["orderId"] = ["Send the Razorpay order id."] });
                }

                try
                {
                    var (paymentId, signature) = fake.Pay(body.OrderId, body.Succeed ?? true, body.Method ?? "upi");
                    return Results.Ok(new { razorpayOrderId = body.OrderId, razorpayPaymentId = paymentId, razorpaySignature = signature });
                }
                catch (InvalidOperationException)
                {
                    return ApiProblems.NotFound("No such order");
                }
            });
        }

        return app;
    }
}
