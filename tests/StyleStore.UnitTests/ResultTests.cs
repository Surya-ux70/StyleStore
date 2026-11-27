using StyleStore.SharedKernel;
using Xunit;

namespace StyleStore.UnitTests;

public class ResultTests
{
    [Fact]
    public void Ok_carries_value()
    {
        var r = Result<int>.Ok(7);
        Assert.True(r.IsSuccess);
        Assert.Equal(7, r.Value);
    }

    [Fact]
    public void Fail_carries_stable_code()
    {
        var r = Result<int>.Fail("OUT_OF_STOCK", "Size M is sold out");
        Assert.False(r.IsSuccess);
        Assert.Equal("OUT_OF_STOCK", r.Error!.Code);
    }
}
