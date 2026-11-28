using StyleStore.Identity;

namespace StyleStore.UnitTests;

public class PhoneNumberTests
{
    [Theory]
    [InlineData("9876543210", "+919876543210")]
    [InlineData("98765 43210", "+919876543210")]
    [InlineData("98765-43210", "+919876543210")]
    [InlineData("09876543210", "+919876543210")]
    [InlineData("919876543210", "+919876543210")]
    [InlineData("+919876543210", "+919876543210")]
    [InlineData("+91 98765 43210", "+919876543210")]
    [InlineData("+91-(98765)-43210", "+919876543210")]
    [InlineData("  9876543210  ", "+919876543210")]
    [InlineData("6000000000", "+916000000000")]
    [InlineData("7999999999", "+917999999999")]
    public void Common_ways_of_writing_an_Indian_mobile_number_become_E164(string input, string expected)
    {
        Assert.True(PhoneNumber.TryNormalise(input, out var e164));
        Assert.Equal(expected, e164);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("12345")]
    [InlineData("1234567890")] // landline-style start
    [InlineData("5876543210")] // mobiles start with 6-9
    [InlineData("98765432101")] // 11 digits without a leading 0
    [InlineData("987654321")] // 9 digits
    [InlineData("+449876543210")] // not India
    [InlineData("++919876543210")]
    [InlineData("9876543210+")]
    [InlineData("+9876543210")] // plus but no country code
    [InlineData("919876543210 ext 5")]
    [InlineData("98765abcde")]
    [InlineData("98765;43210")]
    [InlineData("'; DROP TABLE x;--")]
    [InlineData("٩٨٧٦٥٤٣٢١٠")] // non-ASCII digits are not accepted
    public void Anything_else_is_not_a_phone_number(string? input)
    {
        Assert.False(PhoneNumber.TryNormalise(input, out var e164));
        Assert.Equal("", e164);
    }

    [Fact]
    public void Very_long_input_is_rejected_without_trouble()
    {
        Assert.False(PhoneNumber.TryNormalise(new string('9', 10_000), out _));
    }

    [Theory]
    [InlineData("+919876543210", "*********3210")]
    [InlineData("123", "***")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Masking_keeps_only_the_last_four_digits(string? phone, string expected)
    {
        Assert.Equal(expected, PhoneNumber.Mask(phone));
    }
}
