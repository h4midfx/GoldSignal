using GoldSignal.Core;
using GoldSignal.Web.Services;

namespace GoldSignal.Tests;

/// <summary>Phases 131–136: pay only on TP, BTC safety, update note.</summary>
public class Phase131Tests
{
    [Fact]
    public void Paid_signal_goes_back_when_it_ends_without_tp1()
    {
        var filled = DateTime.UtcNow;
        var sl = new Signal { Status = SignalStatus.Closed, FilledUtc = filled, TpHit = 0, ResultR = -1, PaidBy = [5] };
        Assert.True(sl.NoTpRefundDue);
        Assert.False(sl.RefundDue);

        var win = new Signal { Status = SignalStatus.Closed, FilledUtc = filled, TpHit = 1, ResultR = 0.5, PaidBy = [5] };
        Assert.False(win.NoTpRefundDue);

        var open = new Signal { Status = SignalStatus.Active, FilledUtc = filled, PaidBy = [5] };
        Assert.False(open.NoTpRefundDue);

        var neverFilled = new Signal { Status = SignalStatus.Expired, PaidBy = [5] };
        Assert.False(neverFilled.NoTpRefundDue);
        Assert.True(neverFilled.RefundDue);

        sl.CreditsRefunded = true;
        Assert.False(sl.NoTpRefundDue);
        Assert.True(new SalesSettings().PayOnlyOnTp);
    }

    [Fact]
    public void Btc_uses_half_risk_and_gold_does_not()
    {
        var u = new Subscriber { AccountSize = 10000, RiskPercent = 1 };
        var btc = new Signal { Symbol = "BTC/USD", Side = Side.Buy, Entry = 90000, StopLoss = 89000 };
        var gold = new Signal { Symbol = "XAU/USD", Side = Side.Buy, Entry = 2600, StopLoss = 2590 };
        Assert.Equal(50, SubscriberBot.PersonalLots(u, btc).Risk);
        Assert.Equal(100, SubscriberBot.PersonalLots(u, gold).Risk);
        Assert.Equal(100, SubscriberBot.PersonalLots(u, btc, 1).Risk); // an explicit (prop) risk is kept
        Assert.Contains("Bitcoin is new", MemberTools.NewMarketNote("en"));
    }

    [Fact]
    public void Btc_guard_after_a_bad_start()
    {
        Signal B(long id, double r) => new() { Id = id, Symbol = "BTC/USD", Status = SignalStatus.Closed, ResultR = r };
        var four = Enumerable.Range(1, 4).Select(i => B(i, -1)).ToList();
        Assert.False(MemberTools.CryptoGuardTrips(four, out _, out _));
        four.Add(B(5, -1));
        Assert.True(MemberTools.CryptoGuardTrips(four, out var n, out var r));
        Assert.Equal(5, n);
        Assert.Equal(-5, r);
        four.Add(B(6, 3));
        Assert.False(MemberTools.CryptoGuardTrips(four, out _, out _));
        // gold losses do not count
        var gold = Enumerable.Range(1, 6).Select(i => new Signal { Id = i, Symbol = "XAU/USD", Status = SignalStatus.Closed, ResultR = -1 });
        Assert.False(MemberTools.CryptoGuardTrips(gold, out _, out _));
    }

    [Fact]
    public void Score_lines_per_market()
    {
        var all = new[]
        {
            new Signal { Id = 1, Symbol = "XAU/USD", Status = SignalStatus.Closed, ResultR = 2 },
            new Signal { Id = 2, Symbol = "XAU/USD", Status = SignalStatus.Closed, ResultR = -1 },
        };
        Assert.Contains("Gold: <b>+1R</b> (2 trades, 50% won)", MemberTools.MarketScoreLine(all, false, "en"));
        Assert.Contains("Bitcoin: no closed trades yet", MemberTools.MarketScoreLine(all, true, "en"));
    }

    [Fact]
    public void Update_note_has_both_languages()
    {
        Assert.Contains("TP1", MemberTools.UpdateNoteEn);
        Assert.Contains("TP1", MemberTools.UpdateNoteFa);
        Assert.False(string.IsNullOrWhiteSpace(MemberTools.UpdateVersion));
    }
}
