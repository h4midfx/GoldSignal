using GoldSignal.Core;
using GoldSignal.Web.Services;
using Xunit;

public class NewsScenarioTests
{
    private static readonly DateTime Release = new(2026, 12, 10, 13, 30, 0, DateTimeKind.Utc);

    private static List<Candle> Candles(double jump)
    {
        var t0 = Release.AddMinutes(-15 * 200);
        var list = Enumerable.Range(0, 200).Select(i => { var p = 3700 + 3 * Math.Sin(i / 5.0); return new Candle(t0.AddMinutes(15 * i), p, p + 2, p - 2, p); }).ToList();
        var last = list[^1].Close;
        list.Add(new Candle(Release, last, last + Math.Max(0, jump) + 1, last + Math.Min(0, jump) - 1, last + jump));
        return list;
    }

    private static IGrouping<DateTime, NewsEvent> Cpi() =>
        NewsScenario.Releases([new NewsEvent(Release, "USD", "CPI m/m", "High", "0.3%", "0.4%"), new NewsEvent(Release, "EUR", "X", "High", null, null)]).Single();

    [Theory]
    [InlineData("CPI m/m", -1)]
    [InlineData("Non-Farm Employment Change", -1)]
    [InlineData("Unemployment Rate", 1)]
    [InlineData("Unemployment Claims", 1)]
    [InlineData("FOMC Press Conference", 0)]
    public void Knows_which_way_a_higher_number_pushes_gold(string title, int expected) =>
        Assert.Equal(expected, NewsScenario.GoldIfHigher(title));

    [Fact]
    public void Before_text_lists_both_scenarios_and_only_usd_events()
    {
        var text = NewsScenario.BeforeText(Cpi(), Candles(0), new SignalSettings(), t => t.ToString("HH:mm"));
        Assert.Contains("CPI m/m", text);
        Assert.Contains("بیشتر از 0.3%", text);
        Assert.Contains("کمتر از 0.3%", text);
        Assert.Contains("نه پیش‌بینی", text);
    }

    [Fact]
    public void Big_drop_after_cpi_points_to_a_higher_number()
    {
        var text = NewsScenario.AfterText(Cpi(), Candles(-25), t => t.ToString("HH:mm"))!;
        Assert.Contains("🔴 پایین", text);
        Assert.Contains("احتمالاً بیشتر از پیش‌بینی", text);
    }

    [Fact]
    public void Small_move_says_near_forecast() =>
        Assert.Contains("نزدیک پیش‌بینی", NewsScenario.AfterText(Cpi(), Candles(0.5), t => t.ToString("HH:mm"))!);

    [Fact]
    public void No_reaction_text_before_the_release_candle_exists() =>
        Assert.Null(NewsScenario.AfterText(Cpi(), Candles(0).SkipLast(1).ToList(), t => t.ToString("HH:mm")));
}
