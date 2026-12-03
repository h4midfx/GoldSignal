namespace GoldSignal.Core;

/// <summary>One day's trade of the shadow strategy. Outcome: "tp", "sl", "eod" (closed at the end of the day) or "open".</summary>
public sealed record ShadowTrade(DateTime DayUtc, Side Side, DateTime EntryUtc, double Entry, double StopLoss, double Target,
    DateTime? ExitUtc, double? ResultR, string Outcome);

public sealed record ShadowSummary(int Trades, int Wins, int Losses, double WinRate, double TotalR, double AverageR)
{
    public static ShadowSummary From(IEnumerable<ShadowTrade> trades)
    {
        var done = trades.Where(t => t.ResultR is not null).ToList();
        var total = done.Sum(t => t.ResultR!.Value);
        var wins = done.Count(t => t.ResultR > 0);
        return new ShadowSummary(done.Count, wins, done.Count(t => t.ResultR < 0),
            done.Count > 0 ? Math.Round(100.0 * wins / done.Count, 1) : 0, Math.Round(total, 2),
            done.Count > 0 ? Math.Round(total / done.Count, 2) : 0);
    }
}

/// <summary>
/// A second, much simpler strategy that is only recorded ("shadow"), never sent, so the SMC strategy can be compared
/// with a plain alternative on the same prices:
/// the Asian range is the high and low of 00:00–07:00 UTC; the first 15-minute candle that closes outside it between
/// 07:00 and 10:00 UTC is the entry (at that close). Stop loss: the middle of the range. Target: 2R.
/// Not hit by 16:00 UTC → closed at that candle's close. When one candle touches both stop and target, the stop counts.
/// Times are fixed UTC hours to keep it simple (London opens 07:00 UTC in summer, 08:00 UTC in winter).
/// </summary>
public static class LondonBreakout
{
    public const int RangeEndHour = 7;
    public const int EntryEndHour = 10;
    public const int ExitHour = 16;
    public const double TargetR = 2.0;

    /// <param name="costPerTrade">Spread + commission in price units, taken off every trade (as in the backtest).</param>
    public static List<ShadowTrade> Run(IReadOnlyList<Candle> m15, double costPerTrade = 0)
    {
        var trades = new List<ShadowTrade>();
        foreach (var day in m15.GroupBy(c => c.TimeUtc.Date))
        {
            var candles = day.OrderBy(c => c.TimeUtc).ToList();
            var range = candles.Where(c => c.TimeUtc.Hour < RangeEndHour).ToList();
            if (range.Count < 20) continue; // not a full Asian session (holiday, Monday gap, missing data)
            var high = range.Max(c => c.High);
            var low = range.Min(c => c.Low);
            var mid = (high + low) / 2;
            if (high - low <= 0) continue;

            var after = candles.Where(c => c.TimeUtc.Hour >= RangeEndHour).ToList();
            var entryIndex = after.FindIndex(c => c.TimeUtc.Hour < EntryEndHour && (c.Close > high || c.Close < low));
            if (entryIndex < 0) continue;
            var e = after[entryIndex];
            var side = e.Close > high ? Side.Buy : Side.Sell;
            var risk = Math.Abs(e.Close - mid);
            if (risk <= 0) continue;
            var target = side == Side.Buy ? e.Close + TargetR * risk : e.Close - TargetR * risk;
            var cost = costPerTrade / risk;

            ShadowTrade? trade = null;
            foreach (var c in after.Skip(entryIndex + 1))
            {
                var hitSl = side == Side.Buy ? c.Low <= mid : c.High >= mid;
                var hitTp = side == Side.Buy ? c.High >= target : c.Low <= target;
                if (hitSl) { trade = Done(c.TimeUtc.AddMinutes(15), -1 - cost, "sl"); break; }
                if (hitTp) { trade = Done(c.TimeUtc.AddMinutes(15), TargetR - cost, "tp"); break; }
                if (c.TimeUtc.Hour >= ExitHour)
                {
                    var r = (side == Side.Buy ? c.Close - e.Close : e.Close - c.Close) / risk;
                    trade = Done(c.TimeUtc.AddMinutes(15), r - cost, "eod");
                    break;
                }
            }
            trades.Add(trade ?? new ShadowTrade(day.Key, side, e.TimeUtc, e.Close, mid, target, null, null, "open"));

            ShadowTrade Done(DateTime exit, double r, string outcome) =>
                new(day.Key, side, e.TimeUtc, e.Close, mid, target, exit, Math.Round(r, 2), outcome);
        }
        return trades;
    }
}
