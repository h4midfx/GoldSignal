using GoldSignal.Core;
using GoldSignal.Web.Services;

namespace GoldSignal.Tests;

/// <summary>Phases 77–83: quiet hours, copy button, ratings, weekly personal report, settings toggles.</summary>
public class Phase77Tests
{
    [Fact]
    public void Quiet_hours_work_across_midnight()
    {
        Assert.True(MemberTools.InQuiet(22, 7, 23));
        Assert.True(MemberTools.InQuiet(22, 7, 3));
        Assert.False(MemberTools.InQuiet(22, 7, 7));
        Assert.False(MemberTools.InQuiet(22, 7, 12));
        Assert.True(MemberTools.InQuiet(0, 8, 0));
        Assert.False(MemberTools.InQuiet(null, null, 3));
        Assert.Equal("22:00–07:00", MemberTools.QuietName(22, 7, "en"));
        Assert.Equal("off", MemberTools.QuietName(null, null, "en"));
    }

    [Fact]
    public void Copy_text_has_all_levels_and_a_copy_button()
    {
        var s = new Signal { Id = 3, Side = Side.Sell, OrderType = OrderType.Limit, Entry = 2650.5, StopLoss = 2660, Tp1 = 2640, Tp2 = 2630, Tp3 = 2615.25 };
        var text = MemberTools.CopyText(s);
        Assert.Equal("XAUUSD SELL LIMIT 2650.5 SL 2660 TP1 2640 TP2 2630 TP3 2615.25", text);
        var json = MemberTools.JournalButtons(3, "en", copy: text);
        Assert.Contains("\"copy_text\":{\"text\":\"XAUUSD SELL LIMIT", json);
    }

    [Fact]
    public void Ratings_count_only_recent_closed_signals()
    {
        var now = DateTime.UtcNow;
        var a = new Signal { Id = 1, ClosedUtc = now.AddDays(-2), Ratings = new() { [1] = true, [2] = true, [3] = false } };
        var old = new Signal { Id = 2, ClosedUtc = now.AddDays(-40), Ratings = new() { [1] = false } };
        Assert.Equal((2, 1), MemberTools.Ratings([a, old], now.AddDays(-30)));
        Assert.Contains("rt:u:9", MemberTools.RateButtons(9, "fa"));
        Assert.True(MemberTools.Skipped(new Subscriber { Journal = new() { [9] = false } }, 9));
    }

    [Fact]
    public void Weekly_report_sums_only_taken_trades()
    {
        var now = DateTime.UtcNow;
        Signal C(long id, double r) => new() { Id = id, Status = SignalStatus.Closed, ResultR = r, ClosedUtc = now.AddDays(-1) };
        var all = new[] { C(1, 2), C(2, -1), C(3, 3) };
        var u = new Subscriber { ChatId = 5, Name = "Ali", Journal = new() { [1] = true, [2] = true, [3] = false }, AccountSize = 1000, RiskPercent = 1 };
        var text = MemberTools.WeekText(u, all, [u], now.AddDays(-7), "en")!;
        Assert.Contains("Closed trades: <b>2</b> (1 won, 1 lost)", text);
        Assert.Contains("+1R", text);
        Assert.Contains("$+10", text);
        Assert.Contains("<b>1</b> of 1", text);
        Assert.Null(MemberTools.WeekText(new Subscriber { ChatId = 6 }, all, [u], now.AddDays(-7), "en"));
    }

    [Fact]
    public void Settings_panel_has_the_new_switches()
    {
        var (text, markup) = SubscriberBot.SettingsPanel(new Subscriber { Lang = "en", QuietFrom = 23, QuietTo = 8, PhotoOff = true }, null, false, false);
        Assert.Contains("Quiet hours (no sound): 23:00–08:00", text);
        Assert.Contains("Chart picture with signals: off", text);
        foreach (var key in new[] { "us:quiet", "us:progress", "us:photo", "us:weekly" }) Assert.Contains(key, markup);
    }
}
