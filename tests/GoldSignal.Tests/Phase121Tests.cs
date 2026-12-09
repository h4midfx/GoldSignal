using GoldSignal.Core;
using GoldSignal.Web.Services;

namespace GoldSignal.Tests;

/// <summary>Phases 121–125: monthly goal, personal size and expiry in open signals.</summary>
public class Phase121Tests
{
    private static Signal C(long id, double r, DateTime closed) => new() { Id = id, Status = SignalStatus.Closed, ResultR = r, CreatedUtc = closed.AddHours(-1), ClosedUtc = closed, SentTo = [5] };

    [Fact]
    public void Goal_cycles_and_shows_a_bar()
    {
        Assert.Equal(5, MemberTools.NextGoal(0));
        Assert.Equal(20, MemberTools.NextGoal(10));
        Assert.Equal(0, MemberTools.NextGoal(20));
        Assert.Equal("▰▰▰▰▰▰▱▱▱▱", MemberTools.Bar(0.6));
        Assert.Equal("▱▱▱▱▱▱▱▱▱▱", MemberTools.Bar(-1));

        var now = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
        var all = new[] { C(1, 4, new DateTime(2026, 12, 3)), C(2, 2, new DateTime(2026, 12, 10)), C(3, 9, new DateTime(2026, 11, 28)) };
        var u = new Subscriber { ChatId = 5, Journal = all.ToDictionary(s => s.Id, _ => true) };
        Assert.DoesNotContain("Monthly goal", MemberTools.JournalText(u, all, "en", now));
        u.MonthlyGoalR = 10;
        Assert.Contains("Monthly goal: +6R of +10R ▰▰▰▰▰▰▱▱▱▱ 60%", MemberTools.JournalText(u, all, "en", now));
        u.MonthlyGoalR = 5;
        Assert.Contains("reached", MemberTools.JournalText(u, all, "en", now));
        MemberTools.ResetSettings(u);
        Assert.Equal(0, u.MonthlyGoalR);
    }

    [Fact]
    public void Monthly_report_shows_the_goal()
    {
        var from = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        var all = new[] { C(3, 9, new DateTime(2026, 11, 28)) };
        var u = new Subscriber { ChatId = 5, MonthlyGoalR = 20, Journal = new() { [3] = true } };
        Assert.Contains("+9R of +20R", MemberTools.WeekText(u, all, [u], from, "en", month: true));
    }

    [Fact]
    public void Open_limit_signal_shows_my_size_and_expiry()
    {
        var now = new DateTime(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc);
        var s = new Signal
        {
            Id = 9, Symbol = "XAUUSD", Side = Side.Buy, OrderType = OrderType.Limit, Status = SignalStatus.Pending,
            Entry = 2600, StopLoss = 2590, Tp1 = 2615, SentTo = [5], ExpiresUtc = now.AddHours(2).AddMinutes(30),
        };
        var u = new Subscriber { ChatId = 5, AccountSize = 10000, RiskPercent = 1 };
        var text = MemberTools.OpenSignalsText([s], 2603, 5, false, "en", u, now);
        Assert.Contains("Your size: <b>0.1 lots</b> (risk $100)", text);
        Assert.Contains("Cancelled in 2h 30m if not filled", text);
        Assert.Contains("goal", MemberTools.WhatsNewEn);
    }
}
