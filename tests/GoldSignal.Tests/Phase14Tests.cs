using GoldSignal.Core;
using GoldSignal.Web.Services;

namespace GoldSignal.Tests;

public class Phase14Tests
{
    [Fact]
    public async Task Demo_silver_has_its_own_prices_near_31_with_3_decimals()
    {
        var demo = new DemoCandleProvider();
        var gold = await demo.GetM15Async(200, CancellationToken.None);
        var silver = await demo.GetM15Async("XAG/USD", 200, CancellationToken.None);
        Assert.Equal(200, silver.Count);
        Assert.InRange(silver[^1].Close, 10, 60);
        Assert.InRange(gold[^1].Close, 1000, 10000);
        Assert.Contains(silver, c => Math.Round(c.Close, 2) != c.Close); // 3 decimals used
        // Asking again continues the same series.
        var again = await demo.GetM15Async("XAG/USD", 200, CancellationToken.None);
        Assert.Equal(silver[^1], again[^1]);
    }

    [Fact]
    public void Silver_update_text_names_the_market_and_uses_3_decimals()
    {
        var s = new Signal { Id = 3, Symbol = "XAG/USD", Side = Side.Buy, Entry = 31.255 };
        var text = TelegramNotifier.UpdateMessage(s, "TP1");
        Assert.Contains("XAGUSD", text);
        Assert.Contains("31.255", text);
        var gold = TelegramNotifier.UpdateMessage(new Signal { Id = 4, Entry = 3650.5 }, "TP1");
        Assert.DoesNotContain("XAUUSD", gold); // gold messages stay as they were
        Assert.Contains("3650.50", gold);
    }

    [Fact]
    public void Silver_chart_renders()
    {
        var t = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        var candles = Enumerable.Range(0, 100).Select(i => new Candle(t.AddMinutes(15 * i), 31 + i * 0.001, 31.05 + i * 0.001, 30.95 + i * 0.001, 31.01 + i * 0.001)).ToList();
        var s = new Signal { Id = 1, Symbol = "XAG/USD", Side = Side.Buy, Entry = 31.1, StopLoss = 30.9, Tp1 = 31.3, Tp2 = 31.5, Tp3 = 31.9, ZoneTop = 31.12, ZoneBottom = 31.08 };
        var png = ChartImage.Render(candles, s, null);
        Assert.True(png.Length > 1000);
    }
}
