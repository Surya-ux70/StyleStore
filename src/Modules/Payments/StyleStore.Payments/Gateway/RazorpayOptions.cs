using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace StyleStore.Payments.Gateway;

/// <summary>Razorpay settings (Razorpay__...). Without a key id the built-in fake is used, which only Development and Testing allow.</summary>
public sealed class RazorpayOptions
{
    public const string Section = "Razorpay";

    /// <summary>"Razorpay" or "Fake". Unset: Razorpay when a key id is set, otherwise Fake (local only).</summary>
    public string? Provider { get; set; }

    public string? KeyId { get; set; }

    public string? KeySecret { get; set; }

    public string? WebhookSecret { get; set; }

    public string BaseUrl { get; set; } = "https://api.razorpay.com/v1/";

    /// <summary>Development only: where the fake gateway keeps its payments (default: stylestore-fake-razorpay.json in the temp folder).</summary>
    public string? FakeStateFile { get; set; }

    /// <summary>The store name shown in the checkout widget.</summary>
    public string MerchantName { get; set; } = "StyleStore";
}

/// <summary>Fails start-up on a bad Razorpay configuration instead of at the first shopper's payment.</summary>
public sealed class RazorpayOptionsValidator(IHostEnvironment environment) : IValidateOptions<RazorpayOptions>
{
    public static bool IsLocal(IHostEnvironment environment) => environment.IsDevelopment() || environment.IsEnvironment("Testing");

    public static string EffectiveProvider(RazorpayOptions options) =>
        !string.IsNullOrWhiteSpace(options.Provider) ? options.Provider.Trim() : string.IsNullOrWhiteSpace(options.KeyId) ? "Fake" : "Razorpay";

    public ValidateOptionsResult Validate(string? name, RazorpayOptions options)
    {
        var provider = EffectiveProvider(options);
        if (provider.Equals("Fake", StringComparison.OrdinalIgnoreCase))
        {
            return IsLocal(environment)
                ? ValidateOptionsResult.Success
                : ValidateOptionsResult.Fail("Razorpay__KeyId, Razorpay__KeySecret and Razorpay__WebhookSecret must be set (the fake gateway is only for Development).");
        }

        if (!provider.Equals("Razorpay", StringComparison.OrdinalIgnoreCase))
        {
            return ValidateOptionsResult.Fail($"Razorpay__Provider '{provider}' is not known. Use Razorpay or Fake.");
        }

        var missing = new[] { ("Razorpay__KeyId", options.KeyId), ("Razorpay__KeySecret", options.KeySecret), ("Razorpay__WebhookSecret", options.WebhookSecret) }
            .Where(p => string.IsNullOrWhiteSpace(p.Item2)).Select(p => p.Item1).ToList();
        return missing.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail("Razorpay needs " + string.Join(", ", missing) + ".");
    }
}
