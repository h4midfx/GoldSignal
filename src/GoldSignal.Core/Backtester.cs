namespace GoldSignal.Core;

public sealed record EquityPoint(long Time, double R);
public sealed record MonthStat(string Month, int Trades, int Wins, int Losses, double R);

public sealed record BacktestResult(
    DateTime FromUtc,
    DateTime ToUtc,
    int Candles,
    int Signals,
    int Closed,
    int Wins,
    int Losses,
    int BreakEven,
    int Expired,
    int Cancelled,
    double WinRate,
    double TotalR,
    double AverageR,
    double ProfitFactor,
    double MaxDrawdownR,
    int LongestLosingStreak,
    IReadOnlyList<EquityPoint> Equity,
    IReadOnlyList<MonthStat> Months,
    IReadOnlyList<Signal> Trades);

/// <summary>
/// Replays history candle by candle exactly like live trading: at each closed candle the engine only sees
/// the past, and open signals are followed with the same tracker. The news filter is not applied
/// because past news dates are not available.
/// </summary>
public static class Backtester
{
    public static BacktestResult Run(
        IReadOnlyList<Candle> m15, SignalSettings settings, int window = 400,
        IProgress<double>? progress = null, CancellationToken ct = default, string? symbol = null)
    {
        var trades = new List<Signal>();
        var keys = new HashSet<string>();
        Signal? open = null;
        var list = m15 as List<Candle> ?? m15.ToList();

        for (var i = window; i < list.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (i % 250 == 0) progress?.Report((double)(i - window) / Math.Max(1, list.Count - window));

            var slice = list.GetRange(i - window, window + 1);
            if (open is not null)
            {
                SignalTracker.Update(open, slice);
                if (!open.IsOpen) open = null;
                else continue; // one trade at a time, like live
            }

            var now = slice[^1].TimeUtc.AddMinutes(15).AddSeconds(20);
            var result = SignalEngine.Evaluate(slice, now, settings, null, isDemo: false, symbol); // crypto: all week
            if (result.Signal is not { } s || !keys.Add(s.SetupKey)) continue;
            s.Id = trades.Count + 1;
            trades.Add(s);
            open = s;
        }
        progress?.Report(1);

        // Trading costs (spread + commission, in dollars per ounce) are paid once on every filled trade.
        if (settings.CostPerTrade > 0)
        {
            foreach (var t in trades.Where(t => t.ResultR is not null && t.FilledUtc is not null))
            {
                var risk = Math.Abs(t.Entry - t.StopLoss);
                if (risk > 0) t.ResultR = Math.Round(t.ResultR!.Value - settings.CostPerTrade / risk, 2);
            }
        }
        return Summarize(list, trades);
    }

    public static BacktestResult Summarize(IReadOnlyList<Candle> m15, IReadOnlyList<Signal> trades)
    {
        var closed = trades.Where(t => t.Status == SignalStatus.Closed && t.ResultR is not null)
                           .OrderBy(t => t.ClosedUtc).ToList();
        var wins = closed.Count(t => t.ResultR > 0);
        var losses = closed.Count(t => t.ResultR < 0);
        var grossWin = closed.Where(t => t.ResultR > 0).Sum(t => t.ResultR!.Value);
        var grossLoss = -closed.Where(t => t.ResultR < 0).Sum(t => t.ResultR!.Value);

        var equity = new List<EquityPoint>();
        double cum = 0, peak = 0, maxDd = 0;
        int streak = 0, longest = 0;
        foreach (var t in closed)
        {
            cum += t.ResultR!.Value;
            peak = Math.Max(peak, cum);
            maxDd = Math.Max(maxDd, peak - cum);
            streak = t.ResultR < 0 ? streak + 1 : 0;
            longest = Math.Max(longest, streak);
            equity.Add(new EquityPoint(new DateTimeOffset(t.ClosedUtc!.Value).ToUnixTimeSeconds(), Math.Round(cum, 2)));
        }

        var months = closed
            .GroupBy(t => t.ClosedUtc!.Value.ToString("yyyy-MM"))
            .Select(g => new MonthStat(g.Key, g.Count(), g.Count(t => t.ResultR > 0), g.Count(t => t.ResultR < 0),
                Math.Round(g.Sum(t => t.ResultR!.Value), 2)))
            .ToList();

        return new BacktestResult(
            m15.Count > 0 ? m15[0].TimeUtc : default,
            m15.Count > 0 ? m15[^1].TimeUtc : default,
            m15.Count,
            trades.Count,
            closed.Count,
            wins,
            losses,
            closed.Count - wins - losses,
            trades.Count(t => t.Status == SignalStatus.Expired),
            trades.Count(t => t.Status == SignalStatus.Cancelled),
            closed.Count > 0 ? Math.Round(100.0 * wins / closed.Count, 1) : 0,
            Math.Round(cum, 2),
            closed.Count > 0 ? Math.Round(cum / closed.Count, 2) : 0,
            grossLoss > 0 ? Math.Round(grossWin / grossLoss, 2) : 0,
            Math.Round(maxDd, 2),
            longest,
            equity,
            months,
            trades);
    }
}
