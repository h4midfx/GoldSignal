namespace GoldSignal.Core;

public enum Timeframe { M15 = 15, H1 = 60, H4 = 240 }

/// <summary>One price bar. <see cref="TimeUtc"/> is the bar's open time.</summary>
public readonly record struct Candle(DateTime TimeUtc, double Open, double High, double Low, double Close)
{
    public bool IsBullish => Close > Open;
    public bool IsBearish => Close < Open;

    /// <summary>The same bar flipped upside down (prices negated), used to run buy logic for sells.</summary>
    public Candle Mirror() => new(TimeUtc, -Open, -Low, -High, -Close);
}

public static class CandleMath
{
    /// <summary>Builds higher-timeframe bars (H1, H4) from 15-minute bars, aligned to UTC.</summary>
    public static List<Candle> Aggregate(IReadOnlyList<Candle> source, Timeframe tf)
    {
        var minutes = (int)tf;
        var result = new List<Candle>();
        foreach (var c in source)
        {
            var bucket = new DateTime(c.TimeUtc.Ticks - c.TimeUtc.Ticks % TimeSpan.FromMinutes(minutes).Ticks, DateTimeKind.Utc);
            if (result.Count > 0 && result[^1].TimeUtc == bucket)
            {
                var last = result[^1];
                result[^1] = last with
                {
                    High = Math.Max(last.High, c.High),
                    Low = Math.Min(last.Low, c.Low),
                    Close = c.Close,
                };
            }
            else
            {
                result.Add(new Candle(bucket, c.Open, c.High, c.Low, c.Close));
            }
        }
        return result;
    }

    /// <summary>Average True Range (Wilder). Values before the first full period use the running average.</summary>
    public static double[] Atr(IReadOnlyList<Candle> c, int period = 14)
    {
        var atr = new double[c.Count];
        double sum = 0;
        for (var i = 0; i < c.Count; i++)
        {
            var tr = i == 0
                ? c[i].High - c[i].Low
                : Math.Max(c[i].High - c[i].Low, Math.Max(Math.Abs(c[i].High - c[i - 1].Close), Math.Abs(c[i].Low - c[i - 1].Close)));
            if (i < period)
            {
                sum += tr;
                atr[i] = sum / (i + 1);
            }
            else
            {
                atr[i] = (atr[i - 1] * (period - 1) + tr) / period;
            }
        }
        return atr;
    }

    public static List<Candle> Mirror(IReadOnlyList<Candle> c) => c.Select(x => x.Mirror()).ToList();
}
