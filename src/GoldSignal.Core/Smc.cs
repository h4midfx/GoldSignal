namespace GoldSignal.Core;

public enum Direction { Bullish = 1, Bearish = -1 }
public enum BreakKind { BOS, CHoCH }

public sealed record SwingPoint(int Index, DateTime TimeUtc, double Price, bool IsHigh);

/// <summary>A candle closed beyond a confirmed swing point. BOS continues the trend, CHoCH flips it.</summary>
public sealed record StructureBreak(int Index, DateTime TimeUtc, Direction Direction, BreakKind Kind, double Level, int SwingIndex, DateTime SwingTimeUtc);

public sealed record StructureResult(IReadOnlyList<SwingPoint> Swings, IReadOnlyList<StructureBreak> Breaks, Direction? Trend);

/// <summary>Three-candle imbalance. <see cref="Index"/> is the middle (displacement) candle.</summary>
public sealed record FairValueGap(int Index, DateTime TimeUtc, Direction Direction, double Top, double Bottom, bool Mitigated, bool Filled)
{
    public double Mid => (Top + Bottom) / 2;
}

public sealed record OrderBlock(int Index, DateTime TimeUtc, Direction Direction, double Top, double Bottom, bool Mitigated, bool Broken);

/// <summary>A wick took out a swing high/low but the candle closed back inside: stops were taken.</summary>
public sealed record LiquiditySweep(int Index, DateTime TimeUtc, Direction Direction, double Level);

/// <summary>Smart Money Concepts building blocks. All methods are pure and work on closed candles.</summary>
public static class Smc
{
    public static List<SwingPoint> FindSwings(IReadOnlyList<Candle> c, int strength = 2)
    {
        var swings = new List<SwingPoint>();
        for (var i = strength; i < c.Count - strength; i++)
        {
            bool isHigh = true, isLow = true;
            for (var k = 1; k <= strength; k++)
            {
                if (!(c[i].High > c[i - k].High && c[i].High >= c[i + k].High)) isHigh = false;
                if (!(c[i].Low < c[i - k].Low && c[i].Low <= c[i + k].Low)) isLow = false;
            }
            if (isHigh) swings.Add(new SwingPoint(i, c[i].TimeUtc, c[i].High, true));
            if (isLow) swings.Add(new SwingPoint(i, c[i].TimeUtc, c[i].Low, false));
        }
        return swings;
    }

    /// <summary>
    /// Walks the candles in order. A swing is only known once <paramref name="strength"/> candles
    /// after it have closed, so no future data is used.
    /// </summary>
    public static StructureResult Structure(IReadOnlyList<Candle> c, int strength = 2, bool protectedMode = false) =>
        protectedMode ? ProtectedStructure(c, strength) : SimpleStructure(c, strength);

    /// <summary>
    /// Classic SMC structure. In an uptrend, a close above the last swing high is a BOS, and the low the
    /// move started from becomes the "protected low". Only a close below that protected low is a CHoCH;
    /// smaller swing lows inside the trend are ignored (the same the other way round in a downtrend).
    /// </summary>
    public static StructureResult ProtectedStructure(IReadOnlyList<Candle> c, int strength = 2)
    {
        var swings = FindSwings(c, strength);
        var breaks = new List<StructureBreak>();
        Direction? trend = null;
        SwingPoint? lastHigh = null, lastLow = null;
        bool highBroken = false, lowBroken = false;
        var protIdx = -1; // index of the protected low (uptrend) or protected high (downtrend)
        var si = 0;

        int Extreme(int from, int to, bool lowest)
        {
            var best = from;
            for (var k = from; k <= to; k++)
                if (lowest ? c[k].Low < c[best].Low : c[k].High > c[best].High) best = k;
            return best;
        }

        void Add(int i, Direction d, BreakKind kind, double level, int swingIdx) =>
            breaks.Add(new StructureBreak(i, c[i].TimeUtc, d, kind, level, swingIdx, c[swingIdx].TimeUtc));

        for (var i = 0; i < c.Count; i++)
        {
            while (si < swings.Count && swings[si].Index + strength <= i)
            {
                var s = swings[si++];
                if (s.IsHigh) { lastHigh = s; highBroken = false; }
                else { lastLow = s; lowBroken = false; }
            }

            var close = c[i].Close;
            if (trend == Direction.Bullish && protIdx >= 0 && close < c[protIdx].Low)
            {
                Add(i, Direction.Bearish, BreakKind.CHoCH, c[protIdx].Low, protIdx);
                protIdx = Extreme(protIdx, i, lowest: false); // the top of the move becomes the protected high
                trend = Direction.Bearish;
                lowBroken = true;
            }
            else if (trend == Direction.Bearish && protIdx >= 0 && close > c[protIdx].High)
            {
                Add(i, Direction.Bullish, BreakKind.CHoCH, c[protIdx].High, protIdx);
                protIdx = Extreme(protIdx, i, lowest: true);
                trend = Direction.Bullish;
                highBroken = true;
            }
            else if (trend != Direction.Bearish && lastHigh is not null && !highBroken && close > lastHigh.Price)
            {
                Add(i, Direction.Bullish, BreakKind.BOS, lastHigh.Price, lastHigh.Index);
                protIdx = Extreme(lastHigh.Index, i, lowest: true);
                trend = Direction.Bullish;
                highBroken = true;
            }
            else if (trend != Direction.Bullish && lastLow is not null && !lowBroken && close < lastLow.Price)
            {
                Add(i, Direction.Bearish, BreakKind.BOS, lastLow.Price, lastLow.Index);
                protIdx = Extreme(lastLow.Index, i, lowest: false);
                trend = Direction.Bearish;
                lowBroken = true;
            }
        }
        return new StructureResult(swings, breaks, trend);
    }

    /// <summary>Every confirmed swing counts (more breaks, more noise). The original version.</summary>
    public static StructureResult SimpleStructure(IReadOnlyList<Candle> c, int strength = 2)
    {
        var swings = FindSwings(c, strength);
        var breaks = new List<StructureBreak>();
        Direction? trend = null;
        SwingPoint? lastHigh = null, lastLow = null;
        bool highBroken = false, lowBroken = false;
        var si = 0;

        for (var i = 0; i < c.Count; i++)
        {
            while (si < swings.Count && swings[si].Index + strength <= i)
            {
                var s = swings[si++];
                if (s.IsHigh) { lastHigh = s; highBroken = false; }
                else { lastLow = s; lowBroken = false; }
            }

            if (lastHigh is not null && !highBroken && c[i].Close > lastHigh.Price)
            {
                var kind = trend == Direction.Bearish ? BreakKind.CHoCH : BreakKind.BOS;
                breaks.Add(new StructureBreak(i, c[i].TimeUtc, Direction.Bullish, kind, lastHigh.Price, lastHigh.Index, lastHigh.TimeUtc));
                trend = Direction.Bullish;
                highBroken = true;
            }
            else if (lastLow is not null && !lowBroken && c[i].Close < lastLow.Price)
            {
                var kind = trend == Direction.Bullish ? BreakKind.CHoCH : BreakKind.BOS;
                breaks.Add(new StructureBreak(i, c[i].TimeUtc, Direction.Bearish, kind, lastLow.Price, lastLow.Index, lastLow.TimeUtc));
                trend = Direction.Bearish;
                lowBroken = true;
            }
        }
        return new StructureResult(swings, breaks, trend);
    }

    public static List<FairValueGap> FindFvgs(IReadOnlyList<Candle> c, double[] atr, double minAtrFraction = 0.15)
    {
        var list = new List<FairValueGap>();
        for (var i = 2; i < c.Count; i++)
        {
            var minSize = atr[i] * minAtrFraction;
            if (c[i].Low > c[i - 2].High && c[i - 1].IsBullish && c[i].Low - c[i - 2].High >= minSize)
            {
                double top = c[i].Low, bottom = c[i - 2].High;
                bool mitigated = false, filled = false;
                for (var j = i + 1; j < c.Count && !filled; j++)
                {
                    if (c[j].Low <= top) mitigated = true;
                    if (c[j].Low < bottom) filled = true;
                }
                list.Add(new FairValueGap(i - 1, c[i - 1].TimeUtc, Direction.Bullish, top, bottom, mitigated, filled));
            }
            else if (c[i].High < c[i - 2].Low && c[i - 1].IsBearish && c[i - 2].Low - c[i].High >= minSize)
            {
                double top = c[i - 2].Low, bottom = c[i].High;
                bool mitigated = false, filled = false;
                for (var j = i + 1; j < c.Count && !filled; j++)
                {
                    if (c[j].High >= bottom) mitigated = true;
                    if (c[j].High > top) filled = true;
                }
                list.Add(new FairValueGap(i - 1, c[i - 1].TimeUtc, Direction.Bearish, top, bottom, mitigated, filled));
            }
        }
        return list;
    }

    /// <summary>Index of the lowest low between the broken swing and the break (the start of the move).</summary>
    public static int LegExtremeIndex(IReadOnlyList<Candle> c, StructureBreak b)
    {
        var best = b.SwingIndex;
        for (var i = b.SwingIndex; i <= b.Index; i++)
        {
            if (b.Direction == Direction.Bullish ? c[i].Low < c[best].Low : c[i].High > c[best].High) best = i;
        }
        return best;
    }

    /// <summary>The last opposite-colour candle before the move that broke structure.</summary>
    public static OrderBlock? FindOrderBlock(IReadOnlyList<Candle> c, StructureBreak b)
    {
        var leg = LegExtremeIndex(c, b);
        var bullish = b.Direction == Direction.Bullish;
        var obIndex = -1;
        for (var i = leg; i >= Math.Max(b.SwingIndex, leg - 5); i--)
        {
            if (bullish ? c[i].IsBearish : c[i].IsBullish) { obIndex = i; break; }
        }
        if (obIndex < 0) obIndex = leg;

        double top = c[obIndex].High, bottom = c[obIndex].Low;
        bool mitigated = false, broken = false;
        for (var j = b.Index + 1; j < c.Count && !broken; j++)
        {
            if (bullish)
            {
                if (c[j].Low <= top) mitigated = true;
                if (c[j].Close < bottom) broken = true;
            }
            else
            {
                if (c[j].High >= bottom) mitigated = true;
                if (c[j].Close > top) broken = true;
            }
        }
        return new OrderBlock(obIndex, c[obIndex].TimeUtc, b.Direction, top, bottom, mitigated, broken);
    }

    /// <summary>Finds wicks through confirmed swing points that closed back inside.</summary>
    public static List<LiquiditySweep> FindSweeps(IReadOnlyList<Candle> c, IReadOnlyList<SwingPoint> swings, int strength = 2)
    {
        var sweeps = new List<LiquiditySweep>();
        var activeHighs = new List<SwingPoint>();
        var activeLows = new List<SwingPoint>();
        var si = 0;
        for (var i = 0; i < c.Count; i++)
        {
            while (si < swings.Count && swings[si].Index + strength < i)
            {
                var s = swings[si++];
                (s.IsHigh ? activeHighs : activeLows).Add(s);
            }

            for (var k = activeLows.Count - 1; k >= 0; k--)
            {
                var s = activeLows[k];
                if (c[i].Low >= s.Price) continue;
                if (c[i].Close > s.Price) sweeps.Add(new LiquiditySweep(i, c[i].TimeUtc, Direction.Bullish, s.Price));
                activeLows.RemoveAt(k);
            }
            for (var k = activeHighs.Count - 1; k >= 0; k--)
            {
                var s = activeHighs[k];
                if (c[i].High <= s.Price) continue;
                if (c[i].Close < s.Price) sweeps.Add(new LiquiditySweep(i, c[i].TimeUtc, Direction.Bearish, s.Price));
                activeHighs.RemoveAt(k);
            }
        }
        return sweeps;
    }
}
