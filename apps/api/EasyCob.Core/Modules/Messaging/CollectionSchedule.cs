namespace EasyCob.Core.Modules.Messaging;

public static class CollectionSchedule
{
    private static readonly TimeOnly SendTime = new(9, 0);

    /// <summary>Instante UTC das 09:00 locais de (vencimento + deslocamento) no fuso informado.</summary>
    public static DateTimeOffset ScheduledAt(DateOnly dueDate, int daysOffset, TimeZoneInfo zone)
    {
        var local = dueDate.AddDays(daysOffset).ToDateTime(SendTime, DateTimeKind.Unspecified);
        // Horário inexistente (salto de DST) avança pela diferença, como o relógio local faria.
        if (zone.IsInvalidTime(local)) local = local.AddHours(1);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }
}
