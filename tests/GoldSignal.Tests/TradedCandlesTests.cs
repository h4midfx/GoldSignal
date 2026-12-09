using GoldSignal.Core;

namespace GoldSignal.Tests;

/// <summary>Phase 159: no dead candles from a closed gold market in charts and analysis.</summary>
public class TradedCandlesTests
{
    /// <summary>15-minute candles from a start time; range 8 when trading, 0.3 when "dead".</summary>
    private static List<Candle> Series(DateTime start, int count, Func<DateTime, bool>? dead = null)
    {
        var list = new List<Candle>();
        for (var i = 0; i < count; i++)
        {
            var t = start.AddMinutes(15 * i);
            var r = dead?.Invoke(t) == true ? 0.3 : 8;
            list.Add(new Candle(t, 3700, 3700 + r, 3700, 3700 + r / 2));
        }
        return list;
    }

    [Fact]
    public void Weekend_and_daily_break_candles_are_dropped()
    {
        // Friday 04.12.2026 12:00 UTC to Monday 07.12 12:00 UTC
        var all = Series(new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc), 72 * 4);
        var kept = TradedCandles.Only(all, 15);
        Assert.DoesNotContain(kept, c => c.TimeUtc.DayOfWeek == DayOfWeek.Saturday);
        Assert.DoesNotContain(kept, c => c.TimeUtc > new DateTime(2026, 12, 4, 22, 0, 0, DateTimeKind.Utc) && c.TimeUtc < new DateTime(2026, 12, 6, 23, 0, 0, DateTimeKind.Utc));
        Assert.Contains(kept, c => c.TimeUtc == new DateTime(2026, 12, 4, 21, 45, 0, DateTimeKind.Utc));   // last real candle
        Assert.Contains(kept, c => c.TimeUtc == new DateTime(2026, 12, 6, 23, 0, 0, DateTimeKind.Utc));    // the reopen
        Assert.Equal(all.Count - 49 * 4, kept.Count);   // Friday 22:00 to Sunday 23:00 UTC = 49 hours closed
    }

    [Fact]
    public void A_holiday_with_flat_candles_is_dropped_but_a_few_quiet_candles_stay()
    {
        var start = new DateTime(2026, 11, 24, 0, 0, 0, DateTimeKind.Utc);   // Tuesday
        // Thursday 26.11 from 19:00 to 21:45 UTC: Thanksgiving, the feed sends flat candles (12 of them)
        bool Holiday(DateTime t) => t >= new DateTime(2026, 11, 26, 19, 0, 0, DateTimeKind.Utc) && t < new DateTime(2026, 11, 26, 22, 0, 0, DateTimeKind.Utc);
        // Wednesday 25.11 03:00–03:45: four quiet candles in a normal session
        bool Quiet(DateTime t) => t >= new DateTime(2026, 11, 25, 3, 0, 0, DateTimeKind.Utc) && t < new DateTime(2026, 11, 25, 4, 0, 0, DateTimeKind.Utc);
        var all = Series(start, 3 * 96, t => Holiday(t) || Quiet(t));
        var kept = TradedCandles.Only(all, 15);
        Assert.DoesNotContain(kept, c => Holiday(c.TimeUtc));
        Assert.Equal(4, kept.Count(c => Quiet(c.TimeUtc)));
    }

    [Fact]
    public void Bigger_timeframes_keep_a_candle_that_holds_the_reopen()
    {
        // H4 candle Sunday 20:00–24:00 UTC holds the 23:00 reopen; Saturday's H4 candles go
        var h4 = Enumerable.Range(0, 18).Select(i => new Candle(new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc).AddHours(4 * i), 1, 9, 0, 5)).ToList();
        var kept = TradedCandles.Only(h4, 240);
        Assert.DoesNotContain(kept, c => c.TimeUtc.DayOfWeek == DayOfWeek.Saturday);
        Assert.Contains(kept, c => c.TimeUtc == new DateTime(2026, 12, 6, 20, 0, 0, DateTimeKind.Utc));
        Assert.DoesNotContain(kept, c => c.TimeUtc == new DateTime(2026, 12, 6, 16, 0, 0, DateTimeKind.Utc));
        Assert.Equal(h4.Count, TradedCandles.Only(h4, 1440).Count);   // daily candles: untouched
        Assert.Equal(240, TradedCandles.Minutes("4h"));
        Assert.Equal(0, TradedCandles.Minutes("odd"));
    }
}
