using GoldSignal.Core;
using GoldSignal.Web.Services;

namespace GoldSignal.Tests;

/// <summary>Phases 137–141: given-back count, time in trade, gold vs BTC breakdown.</summary>
public class Phase137Tests
{
    [Fact]
    public void Time_in_trade_only_for_filled_closed_signals()
    {
        var t = new DateTime(2026, 12, 4, 8, 0, 0, DateTimeKind.Utc);
        var s = new Signal { Status = SignalStatus.Closed, FilledUtc = t, ClosedUtc = t.AddHours(3).AddMinutes(20) };
        Assert.Equal("\n⏱ Time in trade: 3h 20m", MemberTools.DurationLine(s, "en"));
        s.ClosedUtc = t.AddMinutes(12);
        Assert.Contains("12m", MemberTools.DurationLine(s, "en"));
        s.ClosedUtc = t.AddDays(1).AddHours(2);
        Assert.Contains("1d 2h", MemberTools.DurationLine(s, "en"));
        Assert.Contains("مدت معامله", MemberTools.DurationLine(s, "fa"));
        Assert.Equal("", MemberTools.DurationLine(new Signal { Status = SignalStatus.Closed, ClosedUtc = t }, "en"));
        Assert.Equal("", MemberTools.DurationLine(new Signal { Status = SignalStatus.Active, FilledUtc = t }, "en"));
    }

    [Fact]
    public void Breakdown_splits_gold_and_bitcoin()
    {
        var d = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);
        Signal C(long id, string sym, double r) => new() { Id = id, Symbol = sym, Status = SignalStatus.Closed, ResultR = r, CreatedUtc = d, ClosedUtc = d.AddHours(1) };
        var all = new[] { C(1, "XAU/USD", 2), C(2, "XAU/USD", -1), C(3, "BTC/USD", 1.5) };
        var u = new Subscriber { ChatId = 5, Journal = all.ToDictionary(s => s.Id, _ => true) };
        var text = MemberTools.BreakdownText(u, all, "en");
        Assert.Contains("₿ Bitcoin: <b>+1.5R</b>", text);
        Assert.Contains("🟡 Gold: <b>+1R</b>", text);
        var goldOnly = all.Take(2).Append(C(4, "XAU/USD", 1)).ToArray();
        u.Journal = goldOnly.ToDictionary(s => s.Id, _ => true);
        Assert.DoesNotContain("₿ Bitcoin", MemberTools.BreakdownText(u, goldOnly, "en"));
    }

    [Fact]
    public void Refund_counts_given_back_signals()
    {
        var path = Path.Combine(Path.GetTempPath(), $"gs-p137-{Guid.NewGuid():N}.json");
        try
        {
            var store = new SubscriberStore(path);
            store.Register(1, "a", null, DateTime.UtcNow);
            var before = store.Get(1)!.Credits;
            Assert.Equal([1L], store.RefundCredits([1, 1, 99]));
            Assert.Equal(before + 1, store.Get(1)!.Credits);
            Assert.Equal(1, store.Get(1)!.SignalsRefunded);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
        Assert.Contains("got back", MemberTools.UpdateNoteEn);
        Assert.EndsWith("b", MemberTools.UpdateVersion);
    }
}
