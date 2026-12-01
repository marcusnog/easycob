using EasyCob.Core.Modules.Messaging;

namespace EasyCob.IntegrationTests;

public sealed class CollectionScheduleTests
{
    [Fact]
    public void ScheduledAt_SaoPaulo_ReturnsNineLocal()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");

        var result = CollectionSchedule.ScheduledAt(new DateOnly(2027, 1, 10), -3, zone);

        Assert.Equal(new DateTimeOffset(2027, 1, 7, 12, 0, 0, TimeSpan.Zero), result);
        Assert.Equal(TimeSpan.Zero, result.Offset);
    }

    [Fact]
    public void ScheduledAt_NewYorkAcrossDst_ReturnsNineLocal()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

        Assert.Equal(new DateTimeOffset(2027, 1, 15, 14, 0, 0, TimeSpan.Zero), CollectionSchedule.ScheduledAt(new DateOnly(2027, 1, 15), 0, zone));
        Assert.Equal(new DateTimeOffset(2027, 7, 15, 13, 0, 0, TimeSpan.Zero), CollectionSchedule.ScheduledAt(new DateOnly(2027, 7, 15), 0, zone));
    }
}
