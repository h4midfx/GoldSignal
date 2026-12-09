using GoldSignal.Core;
using GoldSignal.Web.Services;
using Xunit;

public class LotLadderTests
{
    [Fact]
    public void Ladder_scales_lots_with_risk_percent()
    {
        // 10,000$ account, gold stop 5$ away, 100 oz per lot: 1 lot loses 500$ = 5%.
        var rows = RiskRules.LotLadder(10000, 2000, 1995, 100);
        Assert.Equal([0.25, 0.5, 1, 1.5, 2], rows.Select(r => r.Percent));
        Assert.Equal([0.05, 0.10, 0.20, 0.30, 0.40], rows.Select(r => r.Lots));
        Assert.Equal(100, rows.Single(r => r.Percent == 1).Money);
    }

    [Fact]
    public void Ladder_leaves_out_steps_below_smallest_lot()
    {
        var rows = RiskRules.LotLadder(100, 2000, 1990, 100); // 0.25% = 0.25$ -> 0 lots
        Assert.DoesNotContain(rows, r => r.Lots <= 0);
    }

    [Fact]
    public void Table_text_lists_each_step_and_is_empty_for_old_signals()
    {
        var s = new Signal { Entry = 2000, StopLoss = 1995, Equity = 10000, ContractSize = 100 };
        var text = TelegramNotifier.LotTable(s);
        Assert.Contains("0.20</code> لات = 1٪", text);
        Assert.Contains("10,000$", text);
        Assert.Equal("", TelegramNotifier.LotTable(new Signal { Entry = 2000, StopLoss = 1995 }));
    }
}

public class SmallLotTests
{
    private static Signal Gold() => new() { Symbol = "XAU/USD", Entry = 3745.91, StopLoss = 3719.10, Equity = 5051.5, ContractSize = 100 };

    [Fact]
    public void Too_small_account_says_smallest_lot_not_zero()
    {
        var line = TelegramNotifier.LotLine(0, 25.26, Gold());
        Assert.Contains("0.01 لات", line);
        Assert.DoesNotContain("0.00 لات", line);
        Assert.Contains("26.81$", line); // what 0.01 lot really risks
    }

    [Fact]
    public void Table_explains_missing_small_steps()
    {
        var t = TelegramNotifier.LotTable(Gold());
        Assert.Contains("کمترین حجم", t);
        Assert.DoesNotContain("0.00</code>", t);
    }

    [Fact]
    public void Members_get_the_same_warning_in_both_languages()
    {
        Assert.Contains("0.01 lots", SignalTexts.SmallAccountLine(Gold(), 25, "en"));
        Assert.Contains("26.81", SignalTexts.SmallAccountLine(Gold(), 25, "fa"));
    }

    [Fact]
    public void Normal_size_is_unchanged() =>
        Assert.Contains("0.05 لات", TelegramNotifier.LotLine(0.05, 25, Gold()));
}
