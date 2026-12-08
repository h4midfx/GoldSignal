namespace GoldSignal.Core;

public sealed record SessionDef(string Key, string TimeZoneId, TimeSpan Start, TimeSpan End, bool IsKillzone);

public sealed record SessionWindow(string Key, DateTime StartUtc, DateTime EndUtc, bool IsOpen, bool IsKillzone);

public sealed record MarketClockSnapshot(DateTime NowUtc, bool MarketOpen, IReadOnlyList<SessionWindow> Sessions, string? ActiveKillzone);

public sealed record AsianRange(double High, double Low, DateTime StartUtc, DateTime EndUtc);

/// <summary>
/// Gold (XAUUSD) trading hours and the forex sessions. All times are computed from real time zones,
/// so summer/winter time changes are handled automatically.
/// </summary>
public static class MarketClock
{
    private static readonly TimeZoneInfo NewYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

    public static readonly IReadOnlyList<SessionDef> Sessions =
    [
        new("sydney", "Australia/Sydney", TimeSpan.FromHours(7), TimeSpan.FromHours(16), false),
        new("tokyo", "Asia/Tokyo", TimeSpan.FromHours(9), TimeSpan.FromHours(18), false),
        new("london", "Europe/London", TimeSpan.FromHours(8), TimeSpan.FromHours(17), false),
        new("newyork", "America/New_York", TimeSpan.FromHours(8), TimeSpan.FromHours(17), false),
        // ICT killzones, defined in New York time.
        new("kz_asia", "America/New_York", TimeSpan.FromHours(20), TimeSpan.FromHours(24), true),
        new("kz_london", "America/New_York", TimeSpan.FromHours(2), TimeSpan.FromHours(5), true),
        new("kz_newyork", "America/New_York", TimeSpan.FromHours(7), TimeSpan.FromHours(10), true),
    ];

    /// <summary>Gold trades Sunday 18:00 to Friday 17:00 New York time, with a daily break 17:00–18:00.</summary>
    public static bool IsMarketOpen(DateTime utc)
    {
        var ny = TimeZoneInfo.ConvertTimeFromUtc(utc, NewYork);
        var t = ny.TimeOfDay;
        return ny.DayOfWeek switch
        {
            DayOfWeek.Saturday => false,
            DayOfWeek.Sunday => t >= TimeSpan.FromHours(18),
            DayOfWeek.Friday => t < TimeSpan.FromHours(17),
            _ => t < TimeSpan.FromHours(17) || t >= TimeSpan.FromHours(18),
        };
    }

    /// <summary>Crypto (BTC, ETH) trades all week, so gold's closed hours do not apply to it.</summary>
    public static bool IsAlwaysOpen(string? symbol) =>
        symbol is not null && (symbol.StartsWith("BTC", StringComparison.OrdinalIgnoreCase) || symbol.StartsWith("ETH", StringComparison.OrdinalIgnoreCase));

    /// <summary>The London or New York killzone at this time by the clock alone, also when gold is closed (for crypto).</summary>
    /// <summary>Phase 163: the hour (0-23) in New York.</summary>
    public static int NyHour(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(utc, NewYork).Hour;

    public static string? KillzoneByClock(DateTime nowUtc)
    {
        var ny = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, NewYork).TimeOfDay;
        foreach (var def in Sessions.Where(s => s.IsKillzone && s.Key != "kz_asia"))
            if (ny >= def.Start && ny < def.End) return def.Key;
        return null;
    }

    public static MarketClockSnapshot Snapshot(DateTime nowUtc)
    {
        var windows = Sessions.Select(s => Occurrence(s, nowUtc)).OfType<SessionWindow>().ToList();
        var kz = windows.FirstOrDefault(w => w.IsKillzone && w.IsOpen && w.Key != "kz_asia")?.Key;
        return new MarketClockSnapshot(nowUtc, IsMarketOpen(nowUtc), windows, kz);
    }

    /// <summary>The current or next time this session runs while the gold market is open.</summary>
    public static SessionWindow? Occurrence(SessionDef def, DateTime nowUtc)
    {
        var tz = TimeZoneInfo.FindSystemTimeZoneById(def.TimeZoneId);
        var localToday = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, tz).Date;
        for (var offset = -1; offset <= 7; offset++)
        {
            var day = localToday.AddDays(offset);
            var start = ToUtc(day, def.Start, tz);
            var end = ToUtc(day, def.End, tz);
            if (end <= nowUtc) continue;
            if (!IsMarketOpen(start) && !IsMarketOpen(start + (end - start) / 2) && !IsMarketOpen(end.AddMinutes(-1))) continue;
            var open = start <= nowUtc && nowUtc < end && IsMarketOpen(nowUtc);
            return new SessionWindow(def.Key, start, end, open, def.IsKillzone);
        }
        return null;
    }

    /// <summary>High and low of the most recent finished Asian killzone (20:00–00:00 New York).</summary>
    public static AsianRange? LastAsianRange(IReadOnlyList<Candle> c, DateTime nowUtc)
    {
        var nyToday = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, NewYork).Date;
        for (var offset = 0; offset >= -3; offset--)
        {
            var day = nyToday.AddDays(offset);
            var start = ToUtc(day, TimeSpan.FromHours(20), NewYork);
            var end = ToUtc(day, TimeSpan.FromHours(24), NewYork);
            if (end > nowUtc) continue;
            double high = double.MinValue, low = double.MaxValue;
            var any = false;
            foreach (var x in c)
            {
                if (x.TimeUtc < start || x.TimeUtc >= end) continue;
                any = true;
                high = Math.Max(high, x.High);
                low = Math.Min(low, x.Low);
            }
            if (any) return new AsianRange(high, low, start, end);
        }
        return null;
    }

    private static DateTime ToUtc(DateTime localDate, TimeSpan time, TimeZoneInfo tz)
    {
        var local = DateTime.SpecifyKind(localDate.Date + time, DateTimeKind.Unspecified);
        if (tz.IsInvalidTime(local)) local = local.AddHours(1);
        return TimeZoneInfo.ConvertTimeToUtc(local, tz);
    }
}
