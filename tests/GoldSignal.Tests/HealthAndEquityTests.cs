using GoldSignal.Core;
using GoldSignal.Web.Services;

namespace GoldSignal.Tests;

public class HealthAndEquityTests
{
    // Wednesday 3 Dec 2026, 14:00 UTC: gold market open.
    private static readonly DateTime Open = new(2026, 12, 3, 14, 0, 0, DateTimeKind.Utc);

    private static List<Candle> EndingAt(DateTime lastOpenUtc) =>
        Enumerable.Range(0, 10).Select(i => new Candle(lastOpenUtc.AddMinutes(-15 * (9 - i)), 1, 2, 0.5, 1.5)).ToList();

    [Fact]
    public void Fresh_prices_are_not_stale() =>
        Assert.False(SignalWorker.IsStale(EndingAt(Open.AddMinutes(-30)), Open));

    [Fact]
    public void Prices_older_than_an_hour_are_stale_while_market_is_open() =>
        Assert.True(SignalWorker.IsStale(EndingAt(Open.AddMinutes(-90)), Open));

    [Fact]
    public void No_prices_at_all_is_stale() => Assert.True(SignalWorker.IsStale([], Open));

    [Fact]
    public void Old_prices_are_fine_on_the_weekend_and_just_after_the_open()
    {
        var saturday = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
        Assert.False(SignalWorker.IsStale(EndingAt(saturday.AddDays(-1)), saturday));
        // Sunday 18:30 New York = 23:30 UTC: market opened 30 minutes ago, Friday's candles are still the newest.
        var justOpened = new DateTime(2026, 12, 6, 23, 30, 0, DateTimeKind.Utc);
        Assert.False(SignalWorker.IsStale(EndingAt(justOpened.AddDays(-2)), justOpened));
    }

    [Fact]
    public void Equity_picture_is_a_png_and_empty_without_trades()
    {
        Assert.Empty(ChartImage.RenderEquity([], 0.3, Open));
        var png = ChartImage.RenderEquity([(Open, 1.0), (Open.AddDays(1), 0.0), (Open.AddDays(2), 2.5)], 0.3, Open);
        Assert.True(png.Length > 1000);
        Assert.Equal(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }, png[..4]);
    }
}
