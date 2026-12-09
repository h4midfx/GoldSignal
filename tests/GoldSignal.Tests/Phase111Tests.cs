using GoldSignal.Core;
using GoldSignal.Web.Services;

namespace GoldSignal.Tests;

/// <summary>Phases 111–115: streaks and «📊 My breakdown».</summary>
public class Phase111Tests
{
    private static Signal Closed(long id, double r, DateTime created, Side side = Side.Buy, int score = 80) => new()
    {
        Id = id, Status = SignalStatus.Closed, ResultR = r, CreatedUtc = created, ClosedUtc = created.AddHours(2), Side = side, Score = score,
    };

    [Fact]
    public void Streaks_track_current_and_best()
    {
        var t = new DateTime(2026, 11, 2, 8, 0, 0, DateTimeKind.Utc);
        var list = new[] { Closed(1, 1, t), Closed(2, 2, t.AddHours(3)), Closed(3, 1, t.AddHours(6)), Closed(4, -1, t.AddHours(9)), Closed(5, 0, t.AddHours(10)), Closed(6, -1, t.AddHours(12)) };
        var (cur, win, best) = MemberTools.Streaks(list);
        Assert.Equal(2, cur);
        Assert.False(win);
        Assert.Equal(3, best);
        var u = new Subscriber { ChatId = 5, Journal = list.ToDictionary(s => s.Id, _ => true) };
        Assert.Contains("2 losses in a row", MemberTools.JournalText(u, list, "en"));
    }

    [Fact]
    public void Session_by_utc_hour()
    {
        var d = new DateTime(2026, 11, 2, 0, 0, 0, DateTimeKind.Utc);
        Assert.Contains("Asia", MemberTools.SessionOf(d.AddHours(23), "en"));
        Assert.Contains("Asia", MemberTools.SessionOf(d.AddHours(3), "en"));
        Assert.Equal("🇬🇧 London", MemberTools.SessionOf(d.AddHours(9), "en"));
        Assert.Contains("London + New York", MemberTools.SessionOf(d.AddHours(13), "en"));
        Assert.Equal("🇺🇸 New York", MemberTools.SessionOf(d.AddHours(18), "en"));
    }

    [Fact]
    public void Breakdown_needs_three_trades_and_hints_the_filter()
    {
        var mon = new DateTime(2026, 11, 2, 9, 0, 0, DateTimeKind.Utc);
        var u = new Subscriber { ChatId = 5, Journal = new() { [1] = true, [2] = true } };
        var few = new[] { Closed(1, 1, mon), Closed(2, 1, mon) };
        Assert.Contains("at least 3", MemberTools.BreakdownText(u, few, "en"));

        var all = new[]
        {
            Closed(1, 2, mon, score: 90), Closed(2, -1, mon.AddDays(1).AddHours(5), Side.Sell), Closed(3, -1, mon.AddDays(1), Side.Sell),
            Closed(4, -1, mon.AddHours(10)), Closed(5, 3, mon.AddDays(2), score: 88),
        };
        u.Journal = all.ToDictionary(s => s.Id, _ => true);
        var text = MemberTools.BreakdownText(u, all, "en");
        Assert.Contains("By session", text);
        Assert.Contains("🔴 Sell: <b>-2R</b>", text);
        Assert.Contains("Average time in a trade: 2 h", text);
        Assert.Contains("Best day: Wednesday", text);
        Assert.Contains("85 and above: <b>+5R</b>", text);
        Assert.Contains("Strong signals worked better", text);
        Assert.Contains("بر اساس سشن", MemberTools.BreakdownText(u, all, "fa"));
    }
}
