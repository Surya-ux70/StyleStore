namespace StyleStore.Persistence;

/// <summary>GST on one line: the rate and the tax inside the (tax-inclusive) line amount.</summary>
public sealed record LineTax(decimal Rate, long TaxMinor);

/// <summary>
/// GST for order lines (LLD section 5: GstCalculator, rates from configuration by HSN code and price band). Store prices
/// include GST, so the tax is worked out of the amount the shopper pays: tax = amount × rate ÷ (100 + rate).
/// </summary>
public interface ITaxCalculator
{
    /// <param name="hsnCode">The product's HSN code.</param>
    /// <param name="lineAmountMinor">What the shopper pays for the line after discounts, GST included.</param>
    /// <param name="quantity">Units in the line; price bands apply to the value of one piece.</param>
    LineTax Calculate(string hsnCode, long lineAmountMinor, int quantity);
}
