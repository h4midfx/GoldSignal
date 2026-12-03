using GoldSignal.Core;
using GoldSignal.Web.Services;

namespace GoldSignal.Tests;

/// <summary>Phase 23: prop-firm rules mode.</summary>
public class Phase23Tests
{
    private static readonly DateTime Now = new(2026, 12, 3, 14, 0, 0, DateTimeKind.Utc); // 15:00 in Prague

    private static PropRules Ftmo() => PropGuard.Preset("FTMO", Now.AddDays(-10));

    private static Signal Closed(DateTime closed, double r) =>
        new() { CreatedUtc = closed.AddHours(-2), ClosedUtc = closed, Status = SignalStatus.Closed, ResultR = r };

    [Fact]
    public void Presets_and_safe_risk()
    {
        var p = Ftmo();
        Assert.Equal((5, 10), (p.DailyLossPct, p.MaxLossPct));
        Assert.Equal(1, PropGuard.SafeRisk(p, 2));      // never more than 1%
        Assert.Equal(0.5, PropGuard.SafeRisk(p, 0.5));  // lower wishes are kept
        Assert.Equal(0.75, PropGuard.SafeRisk(new PropRules { DailyLossPct = 3, MaxLossPct = 6 }, 1)); // a quarter of the daily limit
        Assert.Throws<ArgumentException>(() => PropGuard.Preset("Nope", Now));
    }

    [Fact]
    public void A_fresh_challenge_allows_the_signal()
    {
        var c = PropGuard.Check(Ftmo(), 1, [], Now);
        Assert.True(c.Ok);
        Assert.Equal(1, c.RiskPct);
    }

    [Fact]
    public void Four_losses_today_stop_the_fifth_signal()
    {
        // 4 × -1R at 1% = -4% today; one more 1% loss is 5%, past 80% of the 5% daily limit (4%).
        Signal[] today = [Closed(Now.AddHours(-7), -1), Closed(Now.AddHours(-5), -1), Closed(Now.AddHours(-3), -1), Closed(Now.AddHours(-1), -1)];
        var c = PropGuard.Check(Ftmo(), 1, today, Now);
        Assert.False(c.Ok);
        Assert.Equal("DAILY", c.Reason);
        Assert.Equal(-4, c.TodayPct);
        Assert.True(PropGuard.Check(Ftmo(), 1, today[..3], Now).Ok); // after 3 losses the 4th still fits (exactly 4%)

        // The same losses yesterday (before midnight in Prague) only count for the max loss.
        Signal[] yesterday = [.. today.Select(s => Closed(s.ClosedUtc!.Value.AddDays(-1), -1))];
        Assert.True(PropGuard.Check(Ftmo(), 1, yesterday, Now).Ok);
    }

    [Fact]
    public void Open_signals_count_as_possible_losses()
    {
        Signal[] lost = [Closed(Now.AddHours(-3), -1), Closed(Now.AddHours(-2), -1)];
        Assert.True(PropGuard.Check(Ftmo(), 1, lost, Now).Ok); // 2% lost + 1% new = 3% ≤ 4%
        Signal[] open = [new() { CreatedUtc = Now.AddHours(-1), Status = SignalStatus.Active }, new() { CreatedUtc = Now.AddMinutes(-30), Status = SignalStatus.Pending }];
        Assert.False(PropGuard.Check(Ftmo(), 1, [.. lost, .. open], Now).Ok); // + 2% still open = 5% > 4%
    }

    [Fact]
    public void Max_loss_is_counted_since_the_challenge_start()
    {
        var p = Ftmo();
        var days = Enumerable.Range(1, 8).Select(d => Closed(Now.AddDays(-d), -1)).ToList(); // -8% over 8 days, + 1% > 80% of 10%
        var c = PropGuard.Check(p, 1, days, Now);
        Assert.False(c.Ok);
        Assert.Equal("MAX", c.Reason);

        p.StartUtc = Now.AddHours(-1); // new challenge: old losses do not count
        Assert.True(PropGuard.Check(p, 1, days, Now).Ok);
    }

    [Fact]
    public void Money_check_for_auto_trade()
    {
        var p = Ftmo();
        Assert.True(PropGuard.CheckMoney(p, 100_000, 100_000, 99_000, 1_000).Ok);    // -1% today + 1% = 2%
        var daily = PropGuard.CheckMoney(p, 100_000, 100_000, 96_500, 1_000);       // -3.5% + 1% = 4.5% > 4%
        Assert.Equal("DAILY", daily.Reason);
        Assert.Equal(-3.5, daily.TodayPct);
        var max = PropGuard.CheckMoney(p, 100_000, 93_000, 92_900, 1_000);          // -7.1% total + 1% > 8%
        Assert.Equal("MAX", max.Reason);
    }

    [Fact]
    public void Personal_lots_use_the_prop_risk()
    {
        var sub = new Subscriber { AccountSize = 10_000, RiskPercent = 2 };
        var sig = new Signal { Entry = 3650, StopLoss = 3640 };
        var (_, normal) = SubscriberBot.PersonalLots(sub, sig);
        var (_, prop) = SubscriberBot.PersonalLots(sub, sig, PropGuard.SafeRisk(Ftmo(), sub.RiskPercent));
        Assert.Equal(200, normal);
        Assert.Equal(100, prop);
    }
}
