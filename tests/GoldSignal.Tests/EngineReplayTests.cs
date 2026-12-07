using GoldSignal.Core;
using Xunit.Abstractions;

namespace GoldSignal.Tests;

/// <summary>
/// Runs the engine candle by candle over random price data (like live trading) and checks
/// that every signal it produces is well formed. This is not a measure of profitability.
/// </summary>
public class EngineReplayTests(ITestOutputHelper output)
{
    private static List<Candle> RandomWalk(int seed, int count)
    {
        var rng = new Random(seed);
        var list = new List<Candle>();
        var t = new DateTime(2026, 10, 5, 0, 0, 0, DateTimeKind.Utc);
        double price = 4000, drift = 0;
        var regime = 0;
        while (list.Count < count)
        {
            t = t.AddMinutes(15);
            if (!MarketClock.IsMarketOpen(t)) continue;
            if (regime-- <= 0) { drift = (rng.NextDouble() - 0.5) * 1.2; regime = rng.Next(20, 120); }
            double G() => Math.Sqrt(-2 * Math.Log(1 - rng.NextDouble())) * Math.Cos(2 * Math.PI * rng.NextDouble());
            var close = price + drift + G() * 3;
            var high = Math.Max(price, close) + Math.Abs(G()) * 1.8;
            var low = Math.Min(price, close) - Math.Abs(G()) * 1.8;
            list.Add(new Candle(t, price, high, low, close));
            price = close;
        }
        return list;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(42)]
    public void Replay_produces_valid_signals(int seed)
    {
        var candles = RandomWalk(seed, 2500);
        var settings = new SignalSettings();
        var signals = new List<Signal>();
        Signal? open = null;

        for (var i = 400; i < candles.Count; i++)
        {
            var window = candles.GetRange(i - 400, 401);
            var now = window[^1].TimeUtc.AddMinutes(15).AddSeconds(20);
            if (open is not null)
            {
                SignalTracker.Update(open, window);
                if (!open.IsOpen) open = null;
            }
            if (open is not null) continue;

            var result = SignalEngine.Evaluate(window, now, settings, null, isDemo: true);
            if (result.Signal is not { } s || signals.Any(x => x.SetupKey == s.SetupKey)) continue;

            var buy = s.Side == Side.Buy;
            Assert.True(buy ? s.StopLoss < s.Entry : s.StopLoss > s.Entry, "stop on the wrong side");
            Assert.True(buy ? s.Entry < s.Tp1 && s.Tp1 < s.Tp2 && s.Tp2 < s.Tp3 : s.Entry > s.Tp1 && s.Tp1 > s.Tp2 && s.Tp2 > s.Tp3, "targets out of order");
            Assert.True(s.ZoneTop >= s.ZoneBottom);
            Assert.InRange(s.Score, settings.MinScore, 100);
            if (s.OrderType == OrderType.Limit)
                Assert.True(buy ? s.Entry <= window[^1].Close : s.Entry >= window[^1].Close, "limit entry must wait for a pullback");
            if (s.Side == Side.Sell) Assert.DoesNotContain("DISCOUNT", s.Reasons);

            s.Id = signals.Count + 1;
            signals.Add(s);
            open = s;
        }

        var closed = signals.Where(x => x.ResultR is not null).ToList();
        output.WriteLine($"seed {seed}: {signals.Count} signals " +
                         $"({signals.Count(x => x.Side == Side.Buy)} buy / {signals.Count(x => x.Side == Side.Sell)} sell, " +
                         $"{signals.Count(x => x.OrderType == OrderType.Market)} market), " +
                         $"{closed.Count} closed, {signals.Count(x => x.Status == SignalStatus.Expired)} expired, " +
                         $"total {closed.Sum(x => x.ResultR!.Value):0.##}R");
        Assert.NotEmpty(signals);
    }

    [Fact]
    public void No_signal_when_news_or_market_closed()
    {
        var candles = RandomWalk(3, 600);
        var news = new NewsEvent(DateTime.UtcNow, "USD", "CPI", "High", null, null);
        var r = SignalEngine.Evaluate(candles, candles[^1].TimeUtc.AddMinutes(16), new SignalSettings(), news, true);
        Assert.Null(r.Signal);
        Assert.Equal("NEWS", r.BlockedReason);

        var saturday = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal("MARKET_CLOSED", SignalEngine.Evaluate(candles, saturday, new SignalSettings(), null, true).BlockedReason);
        Assert.Equal("MARKET_CLOSED", SignalEngine.Evaluate(candles, saturday, new SignalSettings(), null, true, "XAG/USD").BlockedReason);
        // crypto trades all week: Saturday is not closed for BTC/ETH
        Assert.NotEqual("MARKET_CLOSED", SignalEngine.Evaluate(candles, saturday, new SignalSettings(), null, true, "BTC/USD").BlockedReason);
        Assert.NotEqual("MARKET_CLOSED", SignalEngine.Evaluate(candles, saturday, new SignalSettings(), null, true, "ETH/USD").BlockedReason);
    }

    [Fact]
    public void Crypto_killzones_count_on_the_weekend_too()
    {
        // Saturday 08:00 New York (13:00 UTC in winter) = New York killzone by the clock; gold has none (closed)
        var saturday = new DateTime(2026, 12, 5, 13, 0, 0, DateTimeKind.Utc);
        Assert.Equal("kz_newyork", MarketClock.KillzoneByClock(saturday));
        Assert.Null(MarketClock.Snapshot(saturday).ActiveKillzone);
        Assert.Equal("kz_london", MarketClock.KillzoneByClock(new DateTime(2026, 12, 6, 8, 0, 0, DateTimeKind.Utc)));
        Assert.Null(MarketClock.KillzoneByClock(new DateTime(2026, 12, 6, 18, 0, 0, DateTimeKind.Utc)));
        Assert.True(MarketClock.IsAlwaysOpen("BTC/USD"));
        Assert.False(MarketClock.IsAlwaysOpen("XAU/USD"));
        Assert.False(MarketClock.IsAlwaysOpen(null));
    }
}
