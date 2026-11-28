using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

namespace StyleStore.Identity.Auth;

/// <summary>
/// Signed double-submit tokens (LLD section 7). The token is random bytes plus an HMAC of them under a key derived from
/// Auth:OtpHmacKey. The browser holds it in a cookie and sends it back in the X-CSRF-Token header; a request passes only
/// if both match and the signature is ours, so a cookie planted from another site cannot be turned into a valid token.
/// </summary>
public sealed class CsrfService(IOptions<AuthOptions> options)
{
    private const int RandomBytes = 16;

    private byte[] Key => HMACSHA256.HashData(Encoding.UTF8.GetBytes(options.Value.OtpHmacKey), "csrf-v1"u8);

    public string NewToken()
    {
        var random = RandomNumberGenerator.GetBytes(RandomBytes);
        return WebEncoders.Base64UrlEncode(random) + "." + WebEncoders.Base64UrlEncode(HMACSHA256.HashData(Key, random));
    }

    /// <summary>True if the token was issued by this server.</summary>
    public bool IsValid(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 200)
        {
            return false;
        }

        var parts = token.Split('.');
        if (parts.Length != 2)
        {
            return false;
        }

        try
        {
            var random = WebEncoders.Base64UrlDecode(parts[0]);
            var signature = WebEncoders.Base64UrlDecode(parts[1]);
            return random.Length == RandomBytes
                && CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(Key, random), signature);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>The check for an unsafe request: header and cookie are the same, and the token is genuine.</summary>
    public bool Matches(string? header, string? cookie) =>
        !string.IsNullOrEmpty(header)
        && !string.IsNullOrEmpty(cookie)
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(header), Encoding.UTF8.GetBytes(cookie))
        && IsValid(header);
}
