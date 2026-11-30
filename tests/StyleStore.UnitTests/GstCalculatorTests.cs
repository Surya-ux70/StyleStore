using Microsoft.Extensions.Options;
using StyleStore.Pricing;

namespace StyleStore.UnitTests;

public class GstCalculatorTests
{
    private static GstCalculator Default() => new(Options.Create(new TaxOptions()));

    [Fact]
    public void Clothing_up_to_2500_a_piece_before_gst_is_5_percent_worked_out_of_the_inclusive_price()
    {
        // ₹1,050 inclusive = ₹1,000 + ₹50 GST.
        var tax = Default().Calculate("6205", 105_000, 1);

        Assert.Equal(5m, tax.Rate);
        Assert.Equal(5_000, tax.TaxMinor);
    }

    [Fact]
    public void The_band_is_per_piece_so_two_cheap_shirts_stay_at_5_percent()
    {
        var tax = Default().Calculate("6109", 400_000, 2); // ₹2,000 each

        Assert.Equal(5m, tax.Rate);
        Assert.Equal(19_048, tax.TaxMinor); // 400000 × 5 / 105 = 19047.6
    }

    [Theory]
    [InlineData(262_500, 5)] // exactly ₹2,500 before GST at 5%
    [InlineData(262_600, 18)]
    public void The_limit_is_on_the_value_before_gst(long amount, int rate) => Assert.Equal(rate, Default().Calculate("6203", amount, 1).Rate);

    [Fact]
    public void Codes_without_a_rule_use_the_default_rate()
    {
        var tax = Default().Calculate("4202", 118_000, 1); // a bag

        Assert.Equal(18m, tax.Rate);
        Assert.Equal(18_000, tax.TaxMinor);
    }

    [Fact]
    public void Configured_rules_replace_the_defaults_and_the_longest_prefix_wins()
    {
        var options = new TaxOptions
        {
            DefaultRate = 12m,
            Rules =
            [
                new TaxRule { HsnPrefix = "62", Bands = [new TaxBand { Rate = 5m }] },
                new TaxRule { HsnPrefix = "6203", Bands = [new TaxBand { Rate = 28m }] },
            ],
        };
        var calculator = new GstCalculator(Options.Create(options));

        Assert.Equal(28m, calculator.Calculate("620342", 10_000, 1).Rate);
        Assert.Equal(5m, calculator.Calculate("6205", 10_000, 1).Rate);
        Assert.Equal(12m, calculator.Calculate("6109", 10_000, 1).Rate);
    }

    [Fact]
    public void A_free_line_has_no_tax() => Assert.Equal(0, Default().Calculate("6205", 0, 1).TaxMinor);
}
