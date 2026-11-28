using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace StyleStore.Identity.Auth;

/// <summary>
/// Checks the SMS settings when the API starts, so a bad deploy fails at once instead of at the first shopper's OTP.
/// The console sender prints codes to the log, so it is refused anywhere except Development and Testing.
/// </summary>
public sealed class SmsOptionsValidator(IHostEnvironment environment) : IValidateOptions<SmsOptions>
{
    public static string EffectiveProvider(SmsOptions options, IHostEnvironment environment) =>
        !string.IsNullOrWhiteSpace(options.Provider)
            ? options.Provider.Trim()
            : IsLocal(environment) ? "Console" : "";

    public static bool IsLocal(IHostEnvironment environment) => environment.IsDevelopment() || environment.IsEnvironment("Testing");

    public ValidateOptionsResult Validate(string? name, SmsOptions options)
    {
        var provider = EffectiveProvider(options, environment);
        if (provider.Equals("Console", StringComparison.OrdinalIgnoreCase))
        {
            return IsLocal(environment)
                ? ValidateOptionsResult.Success
                : ValidateOptionsResult.Fail("Sms:Provider=Console prints OTP codes to the log and is only allowed in Development. Use Msg91.");
        }

        if (provider.Equals("Msg91", StringComparison.OrdinalIgnoreCase))
        {
            var missing = new List<string>();
            if (string.IsNullOrWhiteSpace(options.Msg91AuthKey))
            {
                missing.Add("Sms__Msg91AuthKey");
            }

            if (string.IsNullOrWhiteSpace(options.OtpTemplateId))
            {
                missing.Add("Sms__OtpTemplateId");
            }

            if (!Uri.TryCreate(options.Msg91BaseUrl, UriKind.Absolute, out _))
            {
                missing.Add("Sms__Msg91BaseUrl (a valid URL)");
            }

            return missing.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail("Sms:Provider=Msg91 needs " + string.Join(", ", missing) + ".");
        }

        return ValidateOptionsResult.Fail(
            string.IsNullOrEmpty(provider)
                ? "Sms__Provider is not set. Set it to Msg91 (Console is only for Development)."
                : $"Sms__Provider '{provider}' is not known. Use Msg91 or Console.");
    }
}
