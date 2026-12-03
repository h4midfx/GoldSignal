using GoldSignal.Core;

namespace GoldSignal.Tests;

public class Phase13Tests
{
    private static readonly DateTime Day = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Asian range 2000–2010 (00:00–07:00), then the given candles from 07:00 on, every 15 minutes.</summary>
    private static List<Candle> Build(params (double O, double H, double L, double C)[] after)
    {
        var list = new List<Candle>();
        for (var i = 0; i < 28; i++) list.Add(new Candle(Day.AddMinutes(15 * i), 2005, 2010, 2000, 2005));
        for (var i = 0; i < after.Length; i++)
            list.Add(new Candle(Day.AddHours(7).AddMinutes(15 * i), after[i].O, after[i].H, after[i].L, after[i].C));
        return list;
    }

    [Fact]
    public void Breakout_up_hits_2R_target()
    {
        // Close 2011 above the range: stop at the middle (2005), risk 6, target 2023.
        var t = Assert.Single(LondonBreakout.Run(Build((2008, 2011.5, 2007, 2011), (2011, 2016, 2010, 2015), (2015, 2024, 2014, 2023))));
        Assert.Equal(Side.Buy, t.Side);
        Assert.Equal(2005, t.StopLoss);
        Assert.Equal(2023, t.Target);
        Assert.Equal("tp", t.Outcome);
        Assert.Equal(2, t.ResultR);
    }

    [Fact]
    public void Breakout_down_stopped_out_and_cost_taken_off()
    {
        // Close 1999 below: stop 2005 (risk 6). Next candle goes back up to 2006.
        var t = Assert.Single(LondonBreakout.Run(Build((2001, 2002, 1998, 1999), (1999, 2006, 1998, 2004)), costPerTrade: 0.6));
        Assert.Equal(Side.Sell, t.Side);
        Assert.Equal("sl", t.Outcome);
        Assert.Equal(-1.1, t.ResultR);
    }

    [Fact]
    public void No_breakout_before_10_utc_means_no_trade()
    {
        var quiet = Enumerable.Repeat((2005.0, 2009.0, 2001.0, 2005.0), 12).ToArray(); // 07:00–09:45 inside the range
        Assert.Empty(LondonBreakout.Run(Build(quiet)));
    }

    [Fact]
    public void Unfinished_day_stays_open_and_summary_skips_it()
    {
        var t = Assert.Single(LondonBreakout.Run(Build((2008, 2011.5, 2007, 2011))));
        Assert.Equal("open", t.Outcome);
        Assert.Equal(0, ShadowSummary.From([t]).Trades);
    }
}
