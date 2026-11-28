namespace StyleStore.Api.Seeding;

/// <summary>EAN-13 barcode helpers. Seeded barcodes start with 890, the GS1 prefix for India.</summary>
public static class Ean13
{
    /// <summary>Appends the check digit to a 12-digit body.</summary>
    public static string WithCheckDigit(string twelveDigits)
    {
        if (twelveDigits.Length != 12 || !twelveDigits.All(char.IsAsciiDigit))
        {
            throw new ArgumentException("An EAN-13 body is exactly 12 digits.", nameof(twelveDigits));
        }

        return twelveDigits + CheckDigit(twelveDigits);
    }

    public static bool IsValid(string code) =>
        code.Length == 13 && code.All(char.IsAsciiDigit) && code[12] - '0' == CheckDigit(code[..12]);

    private static int CheckDigit(string twelveDigits)
    {
        var sum = 0;
        for (var i = 0; i < 12; i++)
        {
            sum += (twelveDigits[i] - '0') * (i % 2 == 0 ? 1 : 3);
        }

        return (10 - (sum % 10)) % 10;
    }
}
