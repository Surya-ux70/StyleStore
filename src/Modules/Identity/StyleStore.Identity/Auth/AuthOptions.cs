namespace StyleStore.Identity.Auth;

/// <summary>Configuration section "Auth": secrets the sign-in code needs. Set them in .env or the environment, never in code.</summary>
public sealed class AuthOptions
{
    public const string Section = "Auth";
    public const int MinKeyLength = 32;

    /// <summary>Key for the HMAC-SHA256 that hashes OTP codes (Auth__OtpHmacKey). At least 32 characters; generate with `openssl rand -base64 48`.</summary>
    public string OtpHmacKey { get; set; } = "";

    /// <summary>Whether cookies carry the Secure flag (Auth__CookieSecure). Unset means yes everywhere except Development and Testing.</summary>
    public bool? CookieSecure { get; set; }

    /// <summary>
    /// Base64 of 32 random bytes (Auth__TotpEncryptionKey): encrypts admins' authenticator secrets at rest. Generate with
    /// `openssl rand -base64 32`. Changing it makes every admin set up two-factor sign-in again.
    /// </summary>
    public string TotpEncryptionKey { get; set; } = "";

    /// <summary>The decoded <see cref="TotpEncryptionKey"/>, or null when it is not 32 bytes of base64.</summary>
    public byte[]? TotpKeyBytes()
    {
        try
        {
            var bytes = Convert.FromBase64String(TotpEncryptionKey);
            return bytes.Length == 32 ? bytes : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

/// <summary>Configuration section "Sms": which provider sends text messages and how to reach it.</summary>
public sealed class SmsOptions
{
    public const string Section = "Sms";

    /// <summary>"Console" (prints the message to the log; only allowed in Development and Testing) or "Msg91". Empty means Console in Development and Testing, an error elsewhere.</summary>
    public string Provider { get; set; } = "";

    public string Msg91AuthKey { get; set; } = "";

    /// <summary>The DLT-approved OTP template's ID on MSG91.</summary>
    public string OtpTemplateId { get; set; } = "";

    /// <summary>DLT template IDs for order messages (M5). An empty ID means that message is not sent by SMS (logged instead).</summary>
    public string OrderPlacedTemplateId { get; set; } = "";

    public string OrderNeedsConfirmationTemplateId { get; set; } = "";

    public string OrderCancelledTemplateId { get; set; } = "";

    public string PaymentRefundedTemplateId { get; set; } = "";

    /// <summary>The DLT-registered sender ID (header), sent along with the template.</summary>
    public string SenderId { get; set; } = "";

    /// <summary>Name of the template placeholder that carries the code (MSG91 shows it as ##OTP##).</summary>
    public string OtpVariableName { get; set; } = "OTP";

    public string Msg91BaseUrl { get; set; } = "https://control.msg91.com";
}
