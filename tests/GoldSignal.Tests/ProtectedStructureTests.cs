using GoldSignal.Core;

namespace GoldSignal.Tests;

public class ProtectedStructureTests
{
    private static readonly DateTime Start = new(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc);

    private static List<Candle> FromCloses(double[] closes) =>
        closes.Select((c, i) =>
        {
            var o = i == 0 ? c : closes[i - 1];
            return new Candle(Start.AddMinutes(15 * i), o, Math.Max(o, c) + 0.2, Math.Min(o, c) - 0.2, c);
        }).ToList();

    [Fact]
    public void Small_pullback_in_uptrend_is_not_a_choch()
    {
        // Up, swing high ~110, dip, break above 110 (BOS). Then a small pullback below a minor low
        // that stays above the protected low: simple structure calls it CHoCH, protected structure does not.
        double[] closes = [100, 102, 104, 106, 108, 110, 108, 106, 105, 107, 109, 111, 113, 112, 110.5, 111.5, 112.5, 111, 109.8, 109.5, 110];
        var c = FromCloses(closes);

        var simple = Smc.SimpleStructure(c, 2);
        var prot = Smc.ProtectedStructure(c, 2);

        Assert.Contains(prot.Breaks, b => b.Direction == Direction.Bullish && b.Kind == BreakKind.BOS);
        Assert.DoesNotContain(prot.Breaks, b => b.Kind == BreakKind.CHoCH);
        Assert.Equal(Direction.Bullish, prot.Trend);
        Assert.True(simple.Breaks.Count >= prot.Breaks.Count);
    }

    [Fact]
    public void Break_of_protected_low_is_a_choch()
    {
        // Uptrend with a BOS above 110, then a fall below the low the move started from (~104.8).
        double[] closes = [100, 102, 104, 106, 108, 110, 108, 106, 105, 107, 109, 111, 113, 111, 109, 107, 105, 104, 103, 102];
        var c = FromCloses(closes);

        var prot = Smc.ProtectedStructure(c, 2);
        var choch = Assert.Single(prot.Breaks, b => b.Kind == BreakKind.CHoCH);
        Assert.Equal(Direction.Bearish, choch.Direction);
        Assert.Equal(Direction.Bearish, prot.Trend);
        // The CHoCH level is the protected low: the lowest low between the broken high and the BOS.
        var bos = prot.Breaks.First(b => b.Kind == BreakKind.BOS);
        var protectedLow = c.Skip(bos.SwingIndex).Take(bos.Index - bos.SwingIndex + 1).Min(x => x.Low);
        Assert.Equal(protectedLow, choch.Level);
    }
}
