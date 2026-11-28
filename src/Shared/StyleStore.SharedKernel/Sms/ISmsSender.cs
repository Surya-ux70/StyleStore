namespace StyleStore.SharedKernel.Sms;

/// <summary>The DLT-registered templates the store sends. Each maps to a template ID in configuration.</summary>
public enum SmsTemplate
{
    /// <summary>"Your StyleStore code is ##OTP##". Variable: OTP.</summary>
    Otp,
}

/// <param name="ToPhone">E.164 number, e.g. +919876543210.</param>
/// <param name="Variables">Values for the template placeholders, by name.</param>
public sealed record SmsMessage(string ToPhone, SmsTemplate Template, IReadOnlyDictionary<string, string> Variables);

/// <summary>
/// Sends one SMS. Implementations: MSG91 for real, a console printer for local development. Throws when the
/// provider rejects the message, so callers can tell the shopper to try again.
/// </summary>
public interface ISmsSender
{
    Task SendAsync(SmsMessage message, CancellationToken cancellationToken = default);
}
