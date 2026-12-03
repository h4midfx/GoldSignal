using GoldSignal.Core;
using GoldSignal.Web.Services;

namespace GoldSignal.Tests;

public class Phase11Tests
{
    private static Signal Gold() => new()
    {
        Id = 7, Side = Side.Buy, OrderType = OrderType.Limit, Entry = 3650, StopLoss = 3640, Tp1 = 3660, Tp2 = 3670, Tp3 = 3690,
        Score = 80, Reasons = ["CHOCH", "FVG"], Status = SignalStatus.Pending,
    };

    [Fact]
    public void Personal_lot_size_from_account_and_risk()
    {
        var user = new Subscriber { ChatId = 1, AccountSize = 5000, RiskPercent = 1 };
        var (lots, risk) = SubscriberBot.PersonalLots(user, Gold());
        Assert.Equal(50, risk);
        Assert.Equal(0.05, lots!.Value, 3); // $50 / ($10 stop × 100 oz)
    }

    [Fact]
    public void No_lot_size_without_account()
    {
        var (lots, risk) = SubscriberBot.PersonalLots(new Subscriber { ChatId = 1 }, Gold());
        Assert.Null(lots);
        Assert.Null(risk);
    }

    [Fact]
    public void Silver_uses_5000_ounce_contract_and_3_decimals()
    {
        var s = new Signal { Symbol = "XAG/USD", Side = Side.Sell, Entry = 31.5, StopLoss = 31.7, Tp1 = 31.3, Tp2 = 31.1, Tp3 = 30.7 };
        Assert.Equal(5000, SubscriberBot.ContractSize(s));
        Assert.Equal(3, s.PriceDigits);
        var (lots, _) = SubscriberBot.PersonalLots(new Subscriber { AccountSize = 10000, RiskPercent = 1 }, s);
        Assert.Equal(0.1, lots!.Value, 3); // $100 / (0.2 × 5000)
        Assert.Contains("31.500", SignalTexts.NewSignal(s, "en"));
        Assert.Contains("XAGUSD", SignalTexts.NewSignal(s, "en"));
    }

    [Fact]
    public void English_and_Dari_signal_texts()
    {
        var en = SignalTexts.NewSignal(Gold(), "en", 0.05, 50);
        Assert.Contains("BUY XAUUSD", en);
        Assert.Contains("0.05 lots", en);
        Assert.Contains("fair value gap", en);
        var fa = SignalTexts.NewSignal(Gold(), "fa");
        Assert.Contains("سیگنال خرید", fa);
        Assert.Contains("/lot", fa);
    }

    [Fact]
    public void English_change_texts()
    {
        var s = Gold();
        s.Status = SignalStatus.Active;
        s.TpHit = 1;
        Assert.Equal("✅ Limit order filled\n🎯 TP1 hit — close 50% and move your stop loss to entry", SignalTexts.Change(SignalStatus.Pending, 0, s, "en"));
        Assert.Null(SignalTexts.Change(SignalStatus.Active, 1, s, "en"));
        s.Status = SignalStatus.Closed;
        s.CloseReason = "sl";
        Assert.Equal("❌ Stop loss hit", SignalTexts.Change(SignalStatus.Active, 1, s, "en"));
    }
}
