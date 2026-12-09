using GoldSignal.Core;
using GoldSignal.Web.Services;

namespace GoldSignal.Tests;

/// <summary>Phases 101–104: near-entry note for limit orders, direction and order-type filters.</summary>
public class Phase101Tests
{
    [Fact]
    public void Limit_signal_note_when_price_is_near_the_entry()
    {
        var s = new Signal { Id = 4, Side = Side.Buy, OrderType = OrderType.Limit, Status = SignalStatus.Pending, Entry = 2600, StopLoss = 2590, Tp1 = 2615 };
        Assert.Null(MemberTools.ProgressNote(s, 2605));
        Assert.Equal("entry", MemberTools.ProgressNote(s, 2602));
        s.NearEntryNoted = true;
        Assert.Null(MemberTools.ProgressNote(s, 2601));
        Assert.Contains("close to the entry", MemberTools.ProgressText(s, "entry", "en"));
    }

    [Fact]
    public void Direction_and_order_filters()
    {
        var now = DateTime.UtcNow;
        var buyLimit = new Signal { Id = 1, Side = Side.Buy, OrderType = OrderType.Limit, Score = 90 };
        Assert.Equal("side", MemberTools.FilteredOut(new Subscriber { OnlySide = "sell" }, buyLimit, [], [], now, now.Date));
        Assert.Null(MemberTools.FilteredOut(new Subscriber { OnlySide = "buy" }, buyLimit, [], [], now, now.Date));
        Assert.Equal("order", MemberTools.FilteredOut(new Subscriber { OnlyOrder = "market" }, buyLimit, [], [], now, now.Date));
        Assert.Null(MemberTools.FilteredOut(new Subscriber { OnlyOrder = "limit" }, buyLimit, [], [], now, now.Date));
        Assert.Equal("all signals, sell only, limit only", MemberTools.FilterSummary(new Subscriber { OnlySide = "sell", OnlyOrder = "limit" }, "en"));
    }
}
