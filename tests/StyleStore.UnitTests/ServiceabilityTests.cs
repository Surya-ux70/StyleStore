using StyleStore.SharedKernel;
using StyleStore.Shipping.Domain;
using StyleStore.Shipping.Serviceability;

namespace StyleStore.UnitTests;

public class ServiceabilityTests
{
    [Theory]
    [InlineData("560001", "Bengaluru", "KA", 2, 3, true)]
    [InlineData("110001", "New Delhi", "DL", 2, 3, true)]
    [InlineData("411014", "Pune", "MH", 2, 3, true)]
    [InlineData("403001", "Panaji", "GA", 3, 5, true)]
    [InlineData("248001", "Dehradun", "UK", 3, 5, true)]
    [InlineData("781001", "Guwahati", "AS", 6, 9, true)]
    [InlineData("793001", null, "ML", 6, 9, false)]
    [InlineData("744101", null, "AN", 6, 9, false)]
    [InlineData("626001", null, "TN", 3, 5, true)]
    [InlineData("560099", "Bengaluru", "KA", 2, 3, false)]
    public void The_fake_answers_by_postal_area(string pincode, string? city, string state, int min, int max, bool cod)
    {
        var answer = FakeServiceabilityProvider.Answer(pincode);

        Assert.NotNull(answer);
        Assert.True(answer.Serviceable);
        Assert.Equal(city, answer.City);
        Assert.Equal(state, answer.StateCode);
        Assert.Equal((min, max), (answer.EtaDaysMin, answer.EtaDaysMax));
        Assert.Equal(cod, answer.Cod);
        Assert.NotNull(IndianStates.Name(answer.StateCode));
    }

    [Fact]
    public void Army_postal_pincodes_exist_but_are_not_serviceable()
    {
        var answer = FakeServiceabilityProvider.Answer("901234");

        Assert.NotNull(answer);
        Assert.False(answer.Serviceable);
        Assert.False(answer.Cod);
    }

    [Theory]
    [InlineData("350001")] // 35 is not a postal circle
    [InlineData("012345")]
    [InlineData("56001")]
    [InlineData("56000a")]
    public void Pincodes_that_cannot_exist_get_no_answer(string pincode) => Assert.Null(FakeServiceabilityProvider.Answer(pincode));

    [Theory]
    [InlineData("560001", true)]
    [InlineData("012345", false)]
    [InlineData("5600011", false)]
    [InlineData("56 001", false)]
    [InlineData("５６０００１", false)] // full-width digits are not ASCII digits
    [InlineData(null, false)]
    public void Only_six_ascii_digits_not_starting_with_zero_are_valid(string? pincode, bool valid) =>
        Assert.Equal(valid, ServiceabilityService.IsValid(pincode));

    [Fact]
    public void Delivery_dates_count_from_today_in_india_not_utc()
    {
        var row = new Pincode { Code = "560001", Serviceable = true, Cod = true, EtaDaysMin = 2, EtaDaysMax = 3, StateCode = "KA", City = "Bengaluru" };

        // 20:00 UTC on 1 December is 01:30 on 2 December in India.
        var result = ServiceabilityService.ToResult(row, new DateTimeOffset(2026, 12, 1, 20, 0, 0, TimeSpan.Zero));

        Assert.Equal(new DateOnly(2026, 12, 4), result.EtaFrom);
        Assert.Equal(new DateOnly(2026, 12, 5), result.EtaTo);
        Assert.Equal("Karnataka", result.State);
        Assert.Equal("KA", result.StateCode);
        Assert.True(result.Cod);
    }

    [Fact]
    public void An_unserviceable_or_unknown_pincode_has_no_dates_and_no_cod()
    {
        var now = new DateTimeOffset(2026, 12, 1, 6, 0, 0, TimeSpan.Zero);

        var unknown = ServiceabilityService.ToResult(ServiceabilityService.ToRow("350001", null, now), now);
        var blocked = ServiceabilityService.ToResult(
            ServiceabilityService.ToRow("901234", new ProviderAnswer(null, null, Serviceable: false, Cod: true, 2, 3), now), now);

        foreach (var result in new[] { unknown, blocked })
        {
            Assert.False(result.Serviceable);
            Assert.False(result.Cod);
            Assert.Null(result.EtaFrom);
            Assert.Null(result.EtaTo);
        }
    }
}
