using System.Security.Cryptography;
using System.Text;

namespace StyleStore.Payments.Gateway;

/// <summary>Razorpay's signatures: lower-case hex HMAC-SHA256, compared in constant time.</summary>
public static class Signatures
{
    public static string Hmac(string secret, string message) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(message)));

    public static bool Matches(string secret, string message, string? signature)
    {
        if (string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(signature))
        {
            return false;
        }

        var expected = Encoding.ASCII.GetBytes(Hmac(secret, message));
        var given = Encoding.ASCII.GetBytes(signature.Trim().ToLowerInvariant());
        return CryptographicOperations.FixedTimeEquals(expected, given);
    }

    /// <summary>The checkout widget's signature covers "order_id|payment_id".</summary>
    public static string PaymentMessage(string orderId, string paymentId) => orderId + "|" + paymentId;
}
