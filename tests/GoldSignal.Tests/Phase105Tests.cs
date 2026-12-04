using GoldSignal.Core;
using GoldSignal.Web.Services;

namespace GoldSignal.Tests;

/// <summary>Phases 105–110: signals CSV, monthly report, marking rate, reset settings, London-open switch.</summary>
public class Phase105Tests
{
    [Fact]
    public void Signals_csv_has_feedback_columns()
    {
        var s = new Signal { Id = 3, Side = Side.Buy, Entry = 2650, StopLoss = 2640, Status = SignalStatus.Closed, ResultR = 1.5, SentTo = [1, 2], Ratings = new() { [1] = true } };
        var users = new List<Subscriber> { new() { ChatId = 1, Journal = new() { [3] = true } }, new() { ChatId = 2, Journal = new() { [3] = false } } };
        var lines = AdminDashboard.SignalsCsv([s, new Signal { Id = 4, IsDemo = true }], users).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.EndsWith(",2,1,1,1,0", lines[1]);
        Assert.StartsWith("3,", lines[1]);
    }

    [Fact]
    public void Monthly_report_has_its_own_title()
    {
        var now = DateTime.UtcNow;
        var all = new[] { new Signal { Id = 1, Status = SignalStatus.Closed, ResultR = -1, ClosedUtc = now.AddDays(-10) } };
        var u = new Subscriber { ChatId = 5, Journal = new() { [1] = true } };
        var text = MemberTools.WeekText(u, all, [u], now.AddDays(-30), "en", month: true)!;
        Assert.Contains("Your month", text);
        Assert.Contains("next month", text);
        Assert.Contains("place this month", text);
    }

    [Fact]
    public void Journal_shows_how_much_is_marked()
    {
        var all = new[] { new Signal { Id = 1, SentTo = [5] }, new Signal { Id = 2, SentTo = [5] } };
        var u = new Subscriber { ChatId = 5, Journal = new() { [1] = true } };
        Assert.Contains("Marked: 50% of your signals", MemberTools.JournalText(u, all, "en"));
    }

    [Fact]
    public void Reset_keeps_language_zone_and_lots()
    {
        var u = new Subscriber
        {
            Lang = "en", TimeZone = "Asia/Kabul", AccountSize = 5000, PhotoOff = true, WeeklyOff = true, SessionPing = true,
            QuietFrom = 22, QuietTo = 7, MinScore = 85, OnlySide = "buy", MaxPerDay = 2, NewsSkip = true,
        };
        MemberTools.ResetSettings(u);
        Assert.False(u.PhotoOff || u.WeeklyOff || u.SessionPing || u.NewsSkip);
        Assert.Null(u.QuietFrom);
        Assert.Null(u.OnlySide);
        Assert.Equal(0, u.MinScore + u.MaxPerDay);
        Assert.Equal("en", u.Lang);
        Assert.Equal("Asia/Kabul", u.TimeZone);
        Assert.Equal(5000, u.AccountSize);
        var (_, markup) = SubscriberBot.SettingsPanel(u, null, false, false);
        Assert.Contains("us:reset", markup);
        Assert.Contains("us:session", markup);
    }
}
