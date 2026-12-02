using GoldSignal.Core;

namespace GoldSignal.Tests;

public class CoreTests
{
    // Wednesday 2 Dec 2026, 12:00 UTC = 07:00 New York (market open, NY killzone).
    private static readonly DateTime Start = new(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc);

    private static Candle C(int i, double o, double h, double l, double c) => new(Start.AddMinutes(15 * i), o, h, l, c);

    [Fact]
    public void Aggregate_builds_h1_and_h4_from_m15()
    {
        var m15 = Enumerable.Range(0, 32).Select(i => C(i, 100 + i, 101 + i, 99 + i, 100.5 + i)).ToList();
        var h1 = CandleMath.Aggregate(m15, Timeframe.H1);
        var h4 = CandleMath.Aggregate(m15, Timeframe.H4);

        Assert.Equal(8, h1.Count);
        Assert.Equal(2, h4.Count);
        Assert.Equal(100, h4[0].Open);
        Assert.Equal(101 + 15, h4[0].High);
        Assert.Equal(99, h4[0].Low);
        Assert.Equal(100.5 + 15, h4[0].Close);
    }

    [Fact]
    public void Structure_finds_bos_then_choch()
    {
        // Down move making lower lows, then a strong rally above the last lower high.
        double[] closes = [110, 108, 109, 106, 104, 105, 107, 105, 102, 100, 101, 103, 102, 99, 97, 98, 101, 104, 107, 110, 112];
        var candles = closes.Select((c, i) => C(i, i == 0 ? c : closes[i - 1], Math.Max(c, i == 0 ? c : closes[i - 1]) + 0.5,
            Math.Min(c, i == 0 ? c : closes[i - 1]) - 0.5, c)).ToList();

        var s = Smc.Structure(candles, 2);

        Assert.Contains(s.Breaks, b => b.Direction == Direction.Bearish);
        var last = s.Breaks[^1];
        Assert.Equal(Direction.Bullish, last.Direction);
        Assert.Equal(BreakKind.CHoCH, last.Kind);
        Assert.Equal(Direction.Bullish, s.Trend);
    }

    [Fact]
    public void Fvg_detects_bullish_gap_and_filling()
    {
        var c = new List<Candle>
        {
            C(0, 100, 101, 99, 100.5),
            C(1, 100.5, 106, 100.4, 105.5), // displacement
            C(2, 105.5, 107, 103, 106),     // low 103 > high 101 → gap 101–103
            C(3, 106, 106.5, 102, 104),     // touches the gap
        };
        var atr = CandleMath.Atr(c);
        var fvg = Assert.Single(Smc.FindFvgs(c, atr));
        Assert.Equal(Direction.Bullish, fvg.Direction);
        Assert.Equal(103, fvg.Top);
        Assert.Equal(101, fvg.Bottom);
        Assert.True(fvg.Mitigated);
        Assert.False(fvg.Filled);
    }

    private static Signal BuySignal(OrderType type = OrderType.Market) => new()
    {
        Side = Side.Buy, OrderType = type, Entry = 100, StopLoss = 98, Tp1 = 103, Tp2 = 105, Tp3 = 108,
        CurrentStop = 98, LastCandleUtc = Start.AddMinutes(-15),
        Status = type == OrderType.Market ? SignalStatus.Active : SignalStatus.Pending,
        ExpiresUtc = type == OrderType.Limit ? Start.AddMinutes(45) : null,
    };

    [Fact]
    public void Tracker_stop_loss_is_minus_one_r()
    {
        var s = BuySignal();
        SignalTracker.Update(s, [C(0, 100, 101, 97.9, 98.5)]);
        Assert.Equal(SignalStatus.Closed, s.Status);
        Assert.Equal(-1, s.ResultR);
    }

    [Fact]
    public void Tracker_tp1_then_break_even()
    {
        var s = BuySignal();
        SignalTracker.Update(s, [C(0, 100, 103.2, 99.5, 103), C(1, 103, 103.5, 99.9, 100.5)]);
        Assert.Equal(SignalStatus.Closed, s.Status);
        Assert.Equal(1, s.TpHit);
        Assert.Equal(0.75, s.ResultR); // 50% × 1.5R
    }

    [Fact]
    public void Tracker_all_targets()
    {
        var s = BuySignal();
        SignalTracker.Update(s, [C(0, 100, 103.5, 99.5, 103), C(1, 103, 105.5, 102, 105), C(2, 105, 108.5, 104, 108)]);
        Assert.Equal("tp3", s.CloseReason);
        Assert.Equal(0.5 * 1.5 + 0.3 * 2.5 + 0.2 * 4, s.ResultR!.Value, 2);
    }

    [Fact]
    public void Tracker_limit_fills_or_expires()
    {
        var filled = BuySignal(OrderType.Limit);
        SignalTracker.Update(filled, [C(0, 101, 102, 100.8, 101.5), C(1, 101.5, 101.6, 99.8, 100.2)]);
        Assert.Equal(SignalStatus.Active, filled.Status);
        Assert.Equal(Start.AddMinutes(15), filled.FilledUtc);

        var expired = BuySignal(OrderType.Limit);
        SignalTracker.Update(expired, Enumerable.Range(0, 5).Select(i => C(i, 101, 102, 100.5, 101.5)).ToList());
        Assert.Equal(SignalStatus.Expired, expired.Status);

        var ranAway = BuySignal(OrderType.Limit);
        SignalTracker.Update(ranAway, [C(0, 101, 103.5, 100.5, 103)]);
        Assert.Equal(SignalStatus.Cancelled, ranAway.Status);
    }

    [Fact]
    public void Tracker_sell_result_is_positive_when_price_falls()
    {
        var s = new Signal
        {
            Side = Side.Sell, OrderType = OrderType.Market, Entry = 100, StopLoss = 102, Tp1 = 97, Tp2 = 95, Tp3 = 92,
            CurrentStop = 102, Status = SignalStatus.Active, LastCandleUtc = Start.AddMinutes(-15),
        };
        SignalTracker.Update(s, [C(0, 100, 100.5, 96.5, 97), C(1, 97, 100.2, 96.8, 100.1)]);
        Assert.Equal(0.75, s.ResultR);
    }

    [Theory]
    [InlineData("2026-12-05T12:00:00Z", false)] // Saturday
    [InlineData("2026-12-06T22:00:00Z", false)] // Sunday 17:00 New York
    [InlineData("2026-12-06T23:30:00Z", true)]  // Sunday 18:30 New York
    [InlineData("2026-12-02T22:30:00Z", false)] // daily break 17:30 New York
    [InlineData("2026-12-02T12:00:00Z", true)]
    [InlineData("2026-12-04T22:30:00Z", false)] // Friday after close
    [InlineData("2026-07-01T21:30:00Z", false)] // summer: 17:30 New York
    public void Market_hours(string utc, bool open) =>
        Assert.Equal(open, MarketClock.IsMarketOpen(DateTime.Parse(utc).ToUniversalTime()));

    [Fact]
    public void London_session_and_killzone_follow_time_zones()
    {
        var now = new DateTime(2026, 12, 2, 8, 30, 0, DateTimeKind.Utc); // 08:30 London, 03:30 New York
        var snap = MarketClock.Snapshot(now);
        var london = snap.Sessions.Single(s => s.Key == "london");
        Assert.True(london.IsOpen);
        Assert.Equal(new DateTime(2026, 12, 2, 8, 0, 0, DateTimeKind.Utc), london.StartUtc);
        Assert.Equal("kz_london", snap.ActiveKillzone);

        var summer = MarketClock.Snapshot(new DateTime(2026, 7, 1, 7, 30, 0, DateTimeKind.Utc));
        Assert.Equal(new DateTime(2026, 7, 1, 7, 0, 0, DateTimeKind.Utc), summer.Sessions.Single(s => s.Key == "london").StartUtc);
    }

    [Fact]
    public void News_blackout_only_for_high_impact_usd()
    {
        var nfp = new NewsEvent(Start.AddHours(13.5), "USD", "Non-Farm Employment Change", "High", "50K", "40K");
        var eur = new NewsEvent(Start.AddHours(13.5), "EUR", "ECB Press Conference", "High", null, null);
        var low = new NewsEvent(Start.AddHours(13.5), "USD", "Some low report", "Low", null, null);
        NewsEvent[] events = [nfp, eur, low];

        Assert.Equal(nfp, NewsFilter.ActiveBlackout(events, Start.AddHours(13.1), 30, 30));
        Assert.Equal(nfp, NewsFilter.ActiveBlackout(events, Start.AddHours(13.9), 30, 30));
        Assert.Null(NewsFilter.ActiveBlackout(events, Start.AddHours(12.9), 30, 30));
        Assert.Null(NewsFilter.ActiveBlackout(events, Start.AddHours(14.1), 30, 30));
    }
}
