namespace GoldSignal.Core;

public sealed record SmcOverview(
    IReadOnlyList<StructureBreak> Breaks,
    IReadOnlyList<FairValueGap> Fvgs,
    IReadOnlyList<OrderBlock> OrderBlocks,
    IReadOnlyList<LiquiditySweep> Sweeps,
    AsianRange? Asia)
{
    /// <summary>The recent SMC elements on the chart, for drawing. Only still-open zones are kept.</summary>
    public static SmcOverview Build(IReadOnlyList<Candle> m15, DateTime nowUtc, int strength = 2, bool protectedMode = false)
    {
        if (m15.Count < 20) return new([], [], [], [], null);
        var structure = Smc.Structure(m15, strength, protectedMode);
        var atr = CandleMath.Atr(m15);
        var from = m15.Count - 150;

        var breaks = structure.Breaks.Where(b => b.Index >= from).TakeLast(12).ToList();
        var fvgs = Smc.FindFvgs(m15, atr).Where(f => f.Index >= from && !f.Filled).TakeLast(8).ToList();
        var obs = structure.Breaks.TakeLast(6)
            .Select(b => Smc.FindOrderBlock(m15, b))
            .OfType<OrderBlock>()
            .Where(o => !o.Broken && o.Index >= from)
            .DistinctBy(o => o.Index)
            .ToList();
        var sweeps = Smc.FindSweeps(m15, structure.Swings, strength).Where(s => s.Index >= from).TakeLast(8).ToList();
        return new SmcOverview(breaks, fvgs, obs, sweeps, MarketClock.LastAsianRange(m15, nowUtc));
    }
}
