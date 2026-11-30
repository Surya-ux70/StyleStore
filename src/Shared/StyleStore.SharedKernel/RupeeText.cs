using System.Globalization;

namespace StyleStore.SharedKernel;

/// <summary>Rupee amounts for messages shoppers read: "₹1,499" or "₹1,499.50", with Indian digit grouping.</summary>
public static class RupeeText
{
    public static string Format(long minor)
    {
        // Grouped by hand: the apps run with invariant globalization, so there is no en-IN culture data.
        var digits = Math.Abs(minor / 100).ToString(CultureInfo.InvariantCulture);
        var grouped = digits.Length <= 3 ? digits : digits[^3..];
        for (var end = digits.Length - 3; end > 0; end -= 2)
        {
            grouped = digits[Math.Max(0, end - 2)..end] + "," + grouped;
        }

        var paise = Math.Abs(minor % 100);
        return (minor < 0 ? "-₹" : "₹") + grouped + (paise == 0 ? "" : "." + paise.ToString("00", CultureInfo.InvariantCulture));
    }
}
