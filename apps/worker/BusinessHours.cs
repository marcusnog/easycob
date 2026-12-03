namespace EasyCob.Worker;

public static class BusinessHours
{
    public static DateTimeOffset NextOpening(DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        var date = DateOnly.FromDateTime(local);
        while (true)
        {
            var opening = date.ToDateTime(new TimeOnly(8, 0));
            var closing = date.ToDateTime(new TimeOnly(date.DayOfWeek == DayOfWeek.Saturday ? 14 : 20, 0));
            if (date.DayOfWeek != DayOfWeek.Sunday && !IsNationalHoliday(date))
            {
                if (local < opening) return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(opening, zone));
                if (local < closing) return now;
            }
            date = date.AddDays(1);
        }
    }

    private static bool IsNationalHoliday(DateOnly date)
    {
        return (date.Month, date.Day) is (1, 1) or (4, 21) or (5, 1) or (9, 7) or (10, 12) or (11, 2) or (11, 15) or (11, 20) or (12, 25);
    }
}
