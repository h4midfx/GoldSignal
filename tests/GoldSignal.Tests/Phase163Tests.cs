using GoldSignal.Core;
using Xunit;

public class Phase163Tests
{
    private static List<Candle> Bars(int minutes, int count) =>
        Enumerable.Range(0, count).Select(i => new Candle(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(i * minutes), 1, 2, 0.5, 1.5)).ToList();

    [Fact]
    public void Bar_size_is_read_from_the_candles()
    {
        Assert.Equal(5, SignalEngine.BarMinutes(Bars(5, 20)));
        Assert.Equal(15, SignalEngine.BarMinutes(Bars(15, 20)));
        Assert.Equal(15, SignalEngine.BarMinutes(Bars(15, 1)));
    }

    [Fact]
    public void Skipped_new_york_hour_blocks_signals()
    {
        var candles = Bars(15, 200);
        var now = new DateTime(2026, 12, 1, 23, 10, 0, DateTimeKind.Utc); // 18:10 in New York (Tuesday)
        var r = SignalEngine.Evaluate(candles, now, new SignalSettings { SkipHoursNy = [18] }, null, false);
        Assert.Equal("SKIP_HOUR", r.BlockedReason);
        Assert.Equal(18, MarketClock.NyHour(now));
    }

    [Fact]
    public void Max_open_per_market_defaults_to_one() =>
        Assert.Equal(1, new SignalSettings().MaxOpenPerMarket);
}

public class BacktestWindowTests
{
    [Fact]
    public void Live_window_is_the_live_candle_count() => Assert.Equal(1500, Backtester.LiveWindow);

    [Fact]
    public void Short_history_still_gets_tested()
    {
        var t0 = new DateTime(2026, 11, 2, 0, 0, 0, DateTimeKind.Utc);
        var candles = Enumerable.Range(0, 1200).Select(i => { var p = 2000 + 20 * Math.Sin(i / 15.0); return new Candle(t0.AddMinutes(15 * i), p, p + 2, p - 2, p + 1); }).ToList();
        var r = Backtester.Run(candles, new SignalSettings { MinScore = 0, KillzoneOnly = false });
        Assert.True(r.Candles > 0);
    }
}

public class MarketEntryTests
{
    [Fact]
    public void Market_mode_never_makes_limit_orders()
    {
        var t0 = new DateTime(2026, 11, 2, 0, 0, 0, DateTimeKind.Utc);
        var candles = Enumerable.Range(0, 3000).Select(i => { var p = 2000 + 30 * Math.Sin(i / 20.0) + i * 0.05; return new Candle(t0.AddMinutes(15 * i), p, p + 3, p - 3, p + 1); }).ToList();
        var r = Backtester.Run(candles, new SignalSettings { MinScore = 0, KillzoneOnly = false, EntryMode = "Market" });
        Assert.All(r.Trades, t => Assert.Equal(OrderType.Market, t.OrderType));
    }
}
