using GoldSignal.Core;
using GoldSignal.Web.Services;

namespace GoldSignal.Tests;

/// <summary>Phases 126–130: goal note, mark earlier signals, 30-day leaderboard.</summary>
public class Phase126Tests
{
    private static Signal C(long id, double r, DateTime closed) => new() { Id = id, Status = SignalStatus.Closed, ResultR = r, CreatedUtc = closed.AddHours(-1), ClosedUtc = closed, SentTo = [5] };

    [Fact]
    public void Goal_note_once_per_month()
    {
        var now = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
        var all = new[] { C(1, 4, new DateTime(2026, 12, 3)), C(2, 2, new DateTime(2026, 12, 10)) };
        var u = new Subscriber { ChatId = 5, Journal = all.ToDictionary(s => s.Id, _ => true) };
        Assert.Null(MemberTools.GoalJustReached(u, all, now));
        u.MonthlyGoalR = 10;
        Assert.Null(MemberTools.GoalJustReached(u, all, now));
        u.MonthlyGoalR = 5;
        Assert.Equal("2026-12", MemberTools.GoalJustReached(u, all, now));
        u.LastGoalFor = "2026-12";
        Assert.Null(MemberTools.GoalJustReached(u, all, now));
    }

    [Fact]
    public void Unmarked_panel_lists_newest_with_buttons()
    {
        var all = Enumerable.Range(1, 9).Select(i => C(i, 1, new DateTime(2026, 12, i))).ToList();
        all.Add(new Signal { Id = 20, IsDemo = true, SentTo = [5] });
        var u = new Subscriber { ChatId = 5, Journal = new() { [9] = true } };
        var list = MemberTools.Unmarked(u, all);
        Assert.Equal([8L, 7, 6, 5, 4, 3], list.Select(s => s.Id));
        var (text, markup) = MemberTools.UnmarkedPanel(u, all, "en");
        Assert.Contains("#8 XAUUSD BUY — +1R", text);
        Assert.Contains("uj:t:8", markup);
        Assert.Contains("uj:s:3", markup);
        Assert.DoesNotContain("uj:t:9", markup);
        u.Journal = all.ToDictionary(s => s.Id, _ => false);
        Assert.Contains("marked them all", MemberTools.UnmarkedPanel(u, all, "en").Text);
    }

    [Fact]
    public void Thirty_day_leaderboard_title()
    {
        var now = DateTime.UtcNow;
        var all = new[] { C(1, 2, now.AddDays(-20)) };
        var u = new Subscriber { ChatId = 5, Name = "Zed", Journal = new() { [1] = true } };
        Assert.Contains("No", MemberTools.LeaderboardText([u], all, now.AddDays(-7), 5, "en").Split('\n')[^2]);
        var month = MemberTools.LeaderboardText([u], all, now.AddDays(-30), 5, "en", month: true);
        Assert.Contains("Last 30 days", month);
        Assert.Contains("+2R", month);
        Assert.Contains("30-day", MemberTools.WhatsNewEn);
    }
}
