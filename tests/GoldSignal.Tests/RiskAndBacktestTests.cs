using GoldSignal.Core;

namespace GoldSignal.Tests;

public class RiskAndBacktestTests
{
    private static readonly DateTime Day = new(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc);

    private static Signal Closed(double r, double riskMoney, int hour, bool? taken = null) => new()
    {
        Status = SignalStatus.Closed, ResultR = r, RiskMoney = riskMoney, Taken = taken,
        ClosedUtc = Day.AddHours(hour), Entry = 100, StopLoss = 98,
    };

    private static readonly RiskSettings Prop = new() { Balance = 10000, RiskPercent = 0.5, DailyLossPercent = 5, MaxDrawdownPercent = 10 };

    [Fact]
    public void Fresh_account_can_trade_with_half_percent()
    {
        var r = RiskRules.Evaluate([], Prop, Day);
        Assert.True(r.CanTrade);
        Assert.Equal(50, r.NextRiskMoney);
        Assert.Equal(500, r.DailyLimit);
        Assert.Equal(1000, r.DrawdownLimit);
    }

    [Fact]
    public void Two_losses_in_a_row_today_stop_trading()
    {
        var r = RiskRules.Evaluate([Closed(1.5, 50, 8), Closed(-1, 50, 10), Closed(-1, 50, 12)], Prop, Day);
        Assert.False(r.CanTrade);
        Assert.Equal("LOSS_STREAK", r.BlockReason);
        Assert.Equal(2, r.LossesInRowToday);
        Assert.Equal(-25, r.TodayPnl);

        // Losses from yesterday don't count for today's streak.
        var yesterday = RiskRules.Evaluate([Closed(-1, 50, -5), Closed(-1, 50, -3)], Prop, Day);
        Assert.True(yesterday.CanTrade);
    }

    [Fact]
    public void Daily_limit_counts_the_next_trade_and_open_risk()
    {
        // Lost 450 today: 450 + next 50 = 500, exactly the limit → still allowed.
        Assert.True(RiskRules.Evaluate([Closed(-1, 450, 9)], Prop, Day).CanTrade);
        // Lost 460: 460 + 50 > 500 → stop.
        Assert.Equal("DAILY_LIMIT", RiskRules.Evaluate([Closed(-1, 460, 9)], Prop, Day).BlockReason);

        var open = new Signal { Status = SignalStatus.Active, RiskMoney = 40, Entry = 100, StopLoss = 98 };
        var withOpen = RiskRules.Evaluate([Closed(-1, 420, 9), open], Prop, Day);
        Assert.Equal(460, withOpen.DailyUsed);
        Assert.False(withOpen.CanTrade);
    }

    [Fact]
    public void Skipped_signals_do_not_count()
    {
        var r = RiskRules.Evaluate([Closed(-1, 460, 9, taken: false)], Prop, Day);
        Assert.True(r.CanTrade);
        Assert.Equal(0, r.TotalPnl);
    }

    [Fact]
    public void Max_drawdown_uses_the_starting_balance()
    {
        // -950 on past days: 950 + next risk 45.25 (0.5% of 9050) = 995.25 ≤ 1000 → allowed.
        var r19 = RiskRules.Evaluate(Enumerable.Range(0, 19).Select(i => Closed(-1, 50, -24 - i)).ToList(), Prop, Day);
        Assert.Equal(9050, r19.Equity);
        Assert.True(r19.CanTrade);
        // -1000: no room left.
        var r20 = RiskRules.Evaluate(Enumerable.Range(0, 20).Select(i => Closed(-1, 50, -24 - i)).ToList(), Prop, Day);
        Assert.Equal("MAX_DRAWDOWN", r20.BlockReason);
    }

    [Fact]
    public void Lot_size_for_xauusd()
    {
        Assert.Equal(0.05, RiskRules.Lots(50, 4096.80, 4106.03, 100));
        Assert.Equal(0.25, RiskRules.Lots(50, 100, 98, 100));
    }

    [Fact]
    public void Backtest_summarizes_trades()
    {
        var rng = new Random(5);
        var candles = new List<Candle>();
        var t = new DateTime(2026, 9, 7, 0, 0, 0, DateTimeKind.Utc);
        double price = 4000, drift = 0;
        var regime = 0;
        while (candles.Count < 2500)
        {
            t = t.AddMinutes(15);
            if (!MarketClock.IsMarketOpen(t)) continue;
            if (regime-- <= 0) { drift = (rng.NextDouble() - 0.5) * 1.2; regime = rng.Next(20, 120); }
            var close = price + drift + (rng.NextDouble() - 0.5) * 8;
            candles.Add(new Candle(t, price, Math.Max(price, close) + rng.NextDouble() * 2, Math.Min(price, close) - rng.NextDouble() * 2, close));
            price = close;
        }

        var result = Backtester.Run(candles, new SignalSettings());

        Assert.True(result.Signals > 0);
        Assert.Equal(result.Closed, result.Wins + result.Losses + result.BreakEven);
        Assert.Equal(result.Closed, result.Equity.Count);
        Assert.Equal(result.TotalR, result.Months.Sum(m => m.R), 1);
        Assert.True(result.MaxDrawdownR >= 0);
        // One trade at a time: no two trades overlap.
        var ordered = result.Trades.OrderBy(x => x.CreatedUtc).ToList();
        for (var i = 1; i < ordered.Count; i++)
            Assert.True(ordered[i].CreatedUtc >= (ordered[i - 1].ClosedUtc ?? DateTime.MaxValue));
    }
}
