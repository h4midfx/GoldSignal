using System.Text.Json;
using GoldSignal.Core;
using Xunit.Abstractions;

namespace GoldSignal.Tests;

/// <summary>Compares simple and protected structure on saved history (only runs when GS_HISTORY is set).</summary>
public class StructureCompareRun(ITestOutputHelper output)
{
    [Fact]
    public void Compare()
    {
        var path = Environment.GetEnvironmentVariable("GS_HISTORY");
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        var all = JsonSerializer.Deserialize<List<Candle>>(File.ReadAllText(path))!;

        var configs = from prot in new[] { false, true }
                      from strength in new[] { 2, 3 }
                      from kz in new[] { true, false }
                      from score in new[] { 70, 80 }
                      select new SignalSettings { ProtectedStructure = prot, SwingStrength = strength, KillzoneOnly = kz, MinScore = score };
        var results = configs.AsParallel().Select(s => (s, r: Backtester.Run(all, s))).ToList();
        output.WriteLine("prot str kz score | trades win%  totalR maxDD PF  streak | R by quarter");
        foreach (var (s, r) in results.OrderByDescending(x => x.s.ProtectedStructure).ThenBy(x => x.s.SwingStrength))
        {
            var q = r.Trades.Where(t => t.ResultR is not null && t.Status == SignalStatus.Closed)
                .GroupBy(t => $"{t.CreatedUtc.Year}Q{(t.CreatedUtc.Month - 1) / 3 + 1}").OrderBy(g => g.Key)
                .Select(g => $"{g.Key}:{g.Sum(t => t.ResultR!.Value):0.#}");
            output.WriteLine($"{(s.ProtectedStructure ? "Y" : "-"),4} {s.SwingStrength,3} {(s.KillzoneOnly ? "Y" : "-"),2} {s.MinScore,5} | {r.Closed,6} {r.WinRate,5} {r.TotalR,7} {r.MaxDrawdownR,5} {r.ProfitFactor,4} {r.LongestLosingStreak,6} | {string.Join(" ", q)}");
        }
    }
}
