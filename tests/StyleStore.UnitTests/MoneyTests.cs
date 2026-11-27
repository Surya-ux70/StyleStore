using StyleStore.SharedKernel;
using Xunit;

namespace StyleStore.UnitTests;

public class MoneyTests
{
    [Fact]
    public void Rupees_are_stored_as_paise()
        => Assert.Equal(129900, Money.FromRupees(1299).Minor);

    [Fact]
    public void Addition_and_multiplication_are_exact()
        => Assert.Equal(new Money(5997), new Money(1999) * 3);

    [Theory]
    [InlineData(99900, 10, 9990)]
    [InlineData(1999, 15, 300)]   // 299.85 rounds half-up to 300
    [InlineData(0, 50, 0)]
    public void Percent_discount_rounds_half_up(long minor, decimal percent, long expected)
        => Assert.Equal(expected, new Money(minor).PercentOf(percent).Minor);

    [Fact]
    public void Formats_as_indian_rupees()
        => Assert.Equal("Rs. 1,299.50", new Money(129950).ToString());
}
