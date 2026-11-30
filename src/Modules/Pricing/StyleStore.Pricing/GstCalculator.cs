using Microsoft.Extensions.Options;
using StyleStore.Persistence;

namespace StyleStore.Pricing;

/// <summary>A price band: pieces whose value before GST is at most <see cref="UpToMinor"/> (null = no upper limit) pay <see cref="Rate"/>.</summary>
public sealed class TaxBand
{
    public long? UpToMinor { get; set; }

    public decimal Rate { get; set; }
}

/// <summary>Rates for HSN codes starting with <see cref="HsnPrefix"/>; the longest matching prefix wins.</summary>
public sealed class TaxRule
{
    public string HsnPrefix { get; set; } = "";

    public List<TaxBand> Bands { get; set; } = [];
}

/// <summary>
/// GST settings (Tax__...). Without configuration the defaults are the rates in force since 22 September 2025 for clothing
/// and footwear: 5% when one piece is worth up to ₹2,500 before GST, 18% above; everything else 18%. Have an accountant
/// confirm these for the store's HSN codes.
/// </summary>
public sealed class TaxOptions
{
    public const string Section = "Tax";

    public decimal DefaultRate { get; set; } = 18m;

    public List<TaxRule> Rules { get; set; } = [];

    public static IReadOnlyList<TaxRule> DefaultRules { get; } = new[] { "61", "62", "63", "64" }
        .Select(prefix => new TaxRule { HsnPrefix = prefix, Bands = [new TaxBand { UpToMinor = 250_000, Rate = 5m }, new TaxBand { Rate = 18m }] })
        .ToList();
}

/// <summary><see cref="ITaxCalculator"/> from <see cref="TaxOptions"/>. Tax rounds half up to the paisa.</summary>
public sealed class GstCalculator(IOptions<TaxOptions> options) : ITaxCalculator
{
    public LineTax Calculate(string hsnCode, long lineAmountMinor, int quantity)
    {
        var rate = RateFor(hsnCode, lineAmountMinor, Math.Max(quantity, 1));
        var tax = (long)Math.Round(lineAmountMinor * rate / (100m + rate), 0, MidpointRounding.AwayFromZero);
        return new LineTax(rate, tax);
    }

    private decimal RateFor(string hsnCode, long lineAmountMinor, int quantity)
    {
        var settings = options.Value;
        var rules = settings.Rules.Count > 0 ? settings.Rules : TaxOptions.DefaultRules;
        var code = (hsnCode ?? "").Trim();
        var rule = rules.Where(r => r.HsnPrefix.Length > 0 && code.StartsWith(r.HsnPrefix, StringComparison.Ordinal))
            .OrderByDescending(r => r.HsnPrefix.Length).FirstOrDefault();
        if (rule is null || rule.Bands.Count == 0)
        {
            return settings.DefaultRate;
        }

        // A band's limit is on the piece's value before GST at that band's own rate.
        var perPiece = (decimal)lineAmountMinor / quantity;
        foreach (var band in rule.Bands.OrderBy(b => b.UpToMinor ?? long.MaxValue))
        {
            if (band.UpToMinor is not { } limit || perPiece * 100m / (100m + band.Rate) <= limit)
            {
                return band.Rate;
            }
        }

        return rule.Bands.Max(b => b.Rate);
    }
}
