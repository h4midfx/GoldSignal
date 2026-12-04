using GoldSignal.Core;
using GoldSignal.Web.Services;

namespace GoldSignal.Tests;

/// <summary>Phases 117–120: open signals panel, month-by-month breakdown, what's new.</summary>
public class Phase117Tests
{
    [Fact]
    public void Open_signals_show_live_r_and_only_what_the_member_got()
    {
        var active = new Signal { Id = 7, Side = Side.Sell, Status = SignalStatus.Active, Entry = 2650, StopLoss = 2660, Tp1 = 2640, Tp2 = 2630, Tp3 = 2620, SentTo = [5] };
        var pending = new Signal { Id = 8, Side = Side.Buy, OrderType = OrderType.Limit, Status = SignalStatus.Pending, Entry = 2600, StopLoss = 2590, Tp1 = 2615, SentTo = [9] };
        var text = MemberTools.OpenSignalsText([active, pending], 2645, 5, admin: false, "en");
        Assert.Contains("#7", text);
        Assert.DoesNotContain("#8", text);
        Assert.Contains("now +0.5R · to TP1: 5", text);

        var adminText = MemberTools.OpenSignalsText([active, pending], 2645, 1, admin: true, "en");
        Assert.Contains("Waiting for entry — 45 away", adminText);

        Assert.Contains("not sent to you", MemberTools.OpenSignalsText([pending], 2645, 5, false, "en"));
        Assert.Contains("No open signals", MemberTools.OpenSignalsText([], null, 5, false, "en"));
        Assert.Contains("سیگنال‌های باز", MemberTools.OpenSignalsText([active], 2645, 5, false, "fa"));
    }

    [Fact]
    public void Breakdown_has_month_by_month()
    {
        Signal C(long id, double r, DateTime d) => new() { Id = id, Status = SignalStatus.Closed, ResultR = r, CreatedUtc = d, ClosedUtc = d.AddHours(1) };
        var all = new[] { C(1, 2, new DateTime(2026, 10, 5, 9, 0, 0)), C(2, -1, new DateTime(2026, 11, 3, 9, 0, 0)), C(3, 1, new DateTime(2026, 11, 10, 9, 0, 0)) };
        var u = new Subscriber { ChatId = 5, Journal = all.ToDictionary(s => s.Id, _ => true) };
        var text = MemberTools.BreakdownText(u, all, "en");
        Assert.Contains("Month by month", text);
        Assert.Contains("November 2026: <b>0R</b>", text);
        Assert.Contains("October 2026: <b>+2R</b>", text);
        Assert.Contains("2026/11", MemberTools.BreakdownText(u, all, "fa"));
    }

    [Fact]
    public void Whats_new_mentions_the_new_panels()
    {
        Assert.Contains("Open signals", MemberTools.WhatsNewEn);
        Assert.Contains("تحلیل معاملات من", MemberTools.WhatsNewFa);
    }
}
