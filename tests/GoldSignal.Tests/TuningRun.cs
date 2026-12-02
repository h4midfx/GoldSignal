using System.Collections.Concurrent;
using System.Text.Json;
using GoldSignal.Core;
using Xunit.Abstractions;

namespace GoldSignal.Tests;

/// <summary>
/// Strategy tuning with a walk-forward check. Only runs when GS_HISTORY points at a saved
/// history file (data/history-m15.json); otherwise it does nothing, so normal test runs stay fast.
///
/// Each settings combination is backtested once over the whole history (with trading costs), and its
/// trades are split into 5 periods. Walk-forward: for period k, pick the combination that did best on
/// periods 0..k-1 and record how it did on period k. Adding those up gives an honest estimate of what
/// "tune on the past, trade the future" would really have earned.
/// </summary>
public class TuningRun(ITestOutputHelper output)
{
    private const int Folds = 5;

    [Fact]
    public void WalkForward()
    {
        var path = Environment.GetEnvironmentVariable("GS_HISTORY");
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;

        var all = JsonSerializer.Deserialize<List<Candle>>(File.ReadAllText(path))!;
        var start = all[400].TimeUtc;
        var span = (all[^1].TimeUtc - start).Ticks / Folds;
        DateTime FoldStart(int k) => start.AddTicks(span * k);
        int FoldOf(DateTime t) => Math.Clamp((int)((t - start).Ticks / span), 0, Folds - 1);

        var grid = (from minScore in new[] { 70, 80, 90 }
                    from sweep in new[] { false, true }
                    from kz in new[] { false, true }
                    from tp1 in new[] { 1.0, 1.5, 2.0 }
                    from h4 in new[] { false, true }
                    from entry in new[] { "Mid", "Edge" }
                    select new SignalSettings
                    {
                        MinScore = minScore, RequireSweep = sweep, KillzoneOnly = kz, Tp1R = tp1,
                        RequireH4 = h4, EntryMode = entry,
                    }).ToList();

        var rows = new ConcurrentBag<Row>();
        Parallel.ForEach(grid, s =>
        {
            var r = Backtester.Run(all, s);
            var closed = r.Trades.Where(t => t.ResultR is not null && t.Status == SignalStatus.Closed).ToList();
            var foldR = new double[Folds];
            var foldN = new int[Folds];
            foreach (var t in closed)
            {
                var k = FoldOf(t.CreatedUtc);
                foldR[k] += t.ResultR!.Value;
                foldN[k]++;
            }
            rows.Add(new Row(s, r, foldR.Select(x => Math.Round(x, 2)).ToArray(), foldN));
        });
        var list = rows.ToList();

        output.WriteLine($"history {all[0].TimeUtc:yyyy-MM-dd} → {all[^1].TimeUtc:yyyy-MM-dd}, {all.Count} candles, cost {grid[0].CostPerTrade}$/oz");
        for (var k = 0; k < Folds; k++) output.WriteLine($"  period {k}: from {FoldStart(k):yyyy-MM-dd}");

        // Walk-forward estimate.
        double oos = 0;
        var oosN = 0;
        for (var k = 1; k < Folds; k++)
        {
            var pick = list
                .Where(r => r.FoldN.Take(k).Sum() >= 8 * k) // enough trades to judge
                .OrderByDescending(r => r.FoldR.Take(k).Sum())
                .First();
            oos += pick.FoldR[k];
            oosN += pick.FoldN[k];
            output.WriteLine($"  WF period {k}: picked {Name(pick.S)} (past {pick.FoldR.Take(k).Sum():0.##}R) → next period {pick.FoldR[k]}R in {pick.FoldN[k]} trades");
        }
        output.WriteLine($"WALK-FORWARD TOTAL (periods 1-4, never seen when chosen): {oos:0.##}R in {oosN} trades");

        output.WriteLine("");
        output.WriteLine("Most stable (positive periods, then total R / max drawdown):");
        output.WriteLine("settings                                   | n   win%  totalR  maxDD  PF   | R per period");
        foreach (var r in list
                     .Where(r => r.Result.Closed >= 40)
                     .OrderByDescending(r => r.FoldR.Count(x => x > 0))
                     .ThenByDescending(r => r.Result.TotalR / Math.Max(1, r.Result.MaxDrawdownR))
                     .Take(20))
        {
            output.WriteLine($"{Name(r.S),-42} | {r.Result.Closed,3} {r.Result.WinRate,5} {r.Result.TotalR,7} {r.Result.MaxDrawdownR,6} {r.Result.ProfitFactor,4} | {string.Join(" ", r.FoldR)}");
        }
        var cur = list.First(r => r.S.MinScore == 80 && r.S.RequireSweep && !r.S.KillzoneOnly && r.S.Tp1R == 1.0 && !r.S.RequireH4 && r.S.EntryMode == "Mid");
        output.WriteLine($"CURRENT: {Name(cur.S)} | {cur.Result.Closed} {cur.Result.WinRate} {cur.Result.TotalR} {cur.Result.MaxDrawdownR} {cur.Result.ProfitFactor} | {string.Join(" ", cur.FoldR)}");
    }

    private static string Name(SignalSettings s) =>
        $"score{s.MinScore} {(s.RequireSweep ? "sweep" : "-")} {(s.KillzoneOnly ? "kz" : "-")} tp1={s.Tp1R} {(s.RequireH4 ? "h4" : "-")} {s.EntryMode}";

    private sealed record Row(SignalSettings S, BacktestResult Result, double[] FoldR, int[] FoldN);
}
