using System.Text.RegularExpressions;

namespace StyleStore.Identity;

/// <summary>Indian mobile numbers. The store keeps and sends only the E.164 form, "+91" and ten digits starting 6-9.</summary>
public static partial class PhoneNumber
{
    [GeneratedRegex(@"^[6-9][0-9]{9}$")]
    private static partial Regex TenDigits();

    /// <summary>
    /// Accepts "9876543210", "09876543210", "919876543210", "+91 98765-43210" and similar; returns false for anything
    /// that is not an Indian mobile number.
    /// </summary>
    public static bool TryNormalise(string? input, out string e164)
    {
        e164 = "";
        if (string.IsNullOrWhiteSpace(input) || input.Length > 30)
        {
            return false;
        }

        var hasPlus = input.TrimStart().StartsWith('+');
        var digits = new string(input.Where(char.IsAsciiDigit).ToArray());
        // Only spaces, dashes, brackets and one leading plus may be mixed in with the digits.
        if (input.Any(c => !char.IsAsciiDigit(c) && c is not (' ' or '-' or '(' or ')' or '+')) || input.Count(c => c == '+') > (hasPlus ? 1 : 0))
        {
            return false;
        }

        var national = digits switch
        {
            { Length: 10 } when !hasPlus => digits,
            { Length: 11 } when digits[0] == '0' && !hasPlus => digits[1..],
            { Length: 12 } when digits.StartsWith("91", StringComparison.Ordinal) => digits[2..],
            _ => "",
        };
        if (!TenDigits().IsMatch(national))
        {
            return false;
        }

        e164 = "+91" + national;
        return true;
    }

    /// <summary>"+919876543210" becomes "******3210": logs never carry a full phone number.</summary>
    public static string Mask(string? phone) =>
        string.IsNullOrEmpty(phone) ? "" : phone.Length <= 4 ? new string('*', phone.Length) : new string('*', phone.Length - 4) + phone[^4..];
}
