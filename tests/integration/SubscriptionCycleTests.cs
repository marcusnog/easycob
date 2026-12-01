using EasyCob.Core.Modules.Billing;

namespace EasyCob.IntegrationTests;

public sealed class SubscriptionCycleTests
{
    [Fact]
    public void Next_Day31FromJanuary_ReturnsLastDayOfFebruary()
    {
        Assert.Equal(new DateOnly(2027, 2, 28), SubscriptionCycle.Next(new DateOnly(2027, 1, 31), 31));
    }

    [Fact]
    public void Next_Day31FromFebruary_ReturnsMarch31()
    {
        Assert.Equal(new DateOnly(2027, 3, 31), SubscriptionCycle.Next(new DateOnly(2027, 2, 28), 31));
    }

    [Fact]
    public void Next_LeapYear_ReturnsFebruary29()
    {
        Assert.Equal(new DateOnly(2028, 2, 29), SubscriptionCycle.Next(new DateOnly(2028, 1, 29), 29));
    }

    [Fact]
    public void Next_Day10_KeepsDayAcrossMonths()
    {
        Assert.Equal(new DateOnly(2027, 1, 10), SubscriptionCycle.Next(new DateOnly(2026, 12, 10), 10));
    }

    [Fact]
    public void IsIssuable_FiveDaysBeforeDue_ReturnsTrue()
    {
        Assert.True(SubscriptionCycle.IsIssuable(new DateOnly(2027, 1, 10), new DateOnly(2027, 1, 5)));
    }

    [Fact]
    public void IsIssuable_SixDaysBeforeDue_ReturnsFalse()
    {
        Assert.False(SubscriptionCycle.IsIssuable(new DateOnly(2027, 1, 10), new DateOnly(2027, 1, 4)));
    }
}
