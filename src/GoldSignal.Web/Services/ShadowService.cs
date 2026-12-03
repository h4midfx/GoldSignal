using System.Text.Json;
using GoldSignal.Core;
using Microsoft.Extensions.Options;

namespace GoldSignal.Web.Services;

/// <summary>
/// Records the shadow strategy (<see cref="LondonBreakout"/>) on live prices in data/shadow-london.json and runs it on the
/// backtest history, so /analysis can compare it with the SMC strategy. Nothing here is ever sent to anyone.
/// </summary>
public sealed class ShadowService(ICandleProvider provider, IOptions<AppOptions> options, ILogger<ShadowService> log)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly object _lock = new();
    private List<ShadowTrade>? _live;
    private (DateTime FileTime, ShadowSummary Summary)? _backtest;

    private string LivePath => Path.Combine(options.Value.DataFolder, provider.IsDemo ? "shadow-london-demo.json" : "shadow-london.json");
    private string HistoryPath => Path.Combine(options.Value.DataFolder, provider.IsDemo ? "history-demo.json" : "history-m15.json");
    private DateTime Since => options.Value.StrategySince.ToUniversalTime();

    /// <summary>Live shadow trades since the current settings went live, oldest first.</summary>
    public List<ShadowTrade> Live()
    {
        lock (_lock)
        {
            _live ??= Load();
            return [.. _live];
        }
    }

    /// <summary>Called on every run with the latest candles: saves finished days (an open day is checked again next run).</summary>
    public void Record(IReadOnlyList<Candle> m15)
    {
        var finished = LondonBreakout.Run(m15, options.Value.Signals.CostPerTrade)
            .Where(t => t.Outcome != "open" && t.DayUtc >= Since.Date).ToList();
        lock (_lock)
        {
            _live ??= Load();
            var added = finished.Where(t => _live.All(x => x.DayUtc != t.DayUtc)).ToList();
            if (added.Count == 0) return;
            _live.AddRange(added);
            _live.Sort((a, b) => a.DayUtc.CompareTo(b.DayUtc));
            try
            {
                Directory.CreateDirectory(options.Value.DataFolder);
                File.WriteAllText(LivePath, JsonSerializer.Serialize(_live, Json));
            }
            catch (IOException ex) { log.LogWarning(ex, "Could not save the shadow trades"); }
        }
    }

    /// <summary>The shadow strategy on the backtest's price history (null until a backtest has downloaded it).</summary>
    public ShadowSummary? Backtest()
    {
        if (!File.Exists(HistoryPath)) return null;
        var time = File.GetLastWriteTimeUtc(HistoryPath);
        lock (_lock)
        {
            if (_backtest is { } b && b.FileTime == time) return b.Summary;
        }
        try
        {
            var history = JsonSerializer.Deserialize<List<Candle>>(File.ReadAllText(HistoryPath)) ?? [];
            var summary = ShadowSummary.From(LondonBreakout.Run(history, options.Value.Signals.CostPerTrade));
            lock (_lock) _backtest = (time, summary);
            return summary;
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            log.LogWarning(ex, "Could not run the shadow strategy on the history");
            return null;
        }
    }

    private List<ShadowTrade> Load()
    {
        try
        {
            return File.Exists(LivePath) ? JsonSerializer.Deserialize<List<ShadowTrade>>(File.ReadAllText(LivePath)) ?? [] : [];
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            log.LogWarning(ex, "Could not read the shadow trades");
            return [];
        }
    }
}
