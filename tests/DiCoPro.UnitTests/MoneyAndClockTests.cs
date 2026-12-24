using DiCoPro.BuildingBlocks;
using Xunit;

namespace DiCoPro.UnitTests;

public sealed class MoneyAndClockTests
{
    [Fact]
    public void Money_PerformsExactCentavoArithmeticWithoutDrift()
    {
        var principal = Money.Php(10_000m);
        var serviceCharge = principal.MultiplyByRate(0.03m);
        var savingsRetention = principal.MultiplyByRate(0.005m);
        var netProceeds = principal - serviceCharge - savingsRetention;

        Assert.Equal(300.00m, serviceCharge.Amount);
        Assert.Equal(50.00m, savingsRetention.Amount);
        Assert.Equal(9_650.00m, netProceeds.Amount);
        Assert.Equal(965_000L, netProceeds.ToCentavos());
    }

    [Fact]
    public void ManilaBusinessClock_ProvidesValidUtcAndBusinessDate()
    {
        var clock = new ManilaBusinessClock();
        Assert.Equal(TimeSpan.Zero, clock.UtcNow.Offset);
        Assert.True(clock.BusinessDate.Year >= 2026);
    }
}
