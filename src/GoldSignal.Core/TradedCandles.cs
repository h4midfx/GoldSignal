namespace GoldSignal.Core;

/// <summary>
/// Phase 159: the gold price feed keeps sending tiny "dead" candles while the market is closed (weekend, the daily
/// break, holidays like Thanksgiving). They draw long flat lines in charts and pull ATR and structure down.
/// This keeps only candles from real trading.
/// </summary>
public static class TradedCandles
{
    /// <summary>A run of at least this many candles that hardly move counts as a closed market (holiday).</summary>
    public const int DeadRun = 8;

    /// <summary>"Hardly moves": range below this share of the usual (median) range.</summary>
    public const double DeadShare = 0.12;

    public static List<Candle> Only(IReadOnlyList<Candle> candles, int minutes)
    {
        if (minutes >= 1440 || candles.Count == 0) return candles as List<Candle> ?? candles.ToList(); // daily and up: as they come
        var span = TimeSpan.FromMinutes(minutes);
        var open = candles.Where(c => MarketClock.IsMarketOpen(c.TimeUtc) || MarketClock.IsMarketOpen(c.TimeUtc + span - TimeSpan.FromMinutes(1)))
                          .ToList();
        if (open.Count < DeadRun * 3) return open;

        var ranges = open.Select(c => c.High - c.Low).Order().ToList();
        var dead = ranges[ranges.Count / 2] * DeadShare;
        if (dead <= 0) return open;
        var keep = new List<Candle>(open.Count);
        var run = new List<Candle>();
        foreach (var c in open)
        {
            if (c.High - c.Low <= dead) { run.Add(c); continue; }
            if (run.Count < DeadRun) keep.AddRange(run); // a few quiet candles are normal
            run.Clear();
            keep.Add(c);
        }
        if (run.Count < DeadRun) keep.AddRange(run);
        return keep;
    }

    /// <summary>Minutes of a Twelve Data interval name ("15min", "1h", "4h", "1day"); 0 when unknown.</summary>
    public static int Minutes(string interval) => interval switch
    {
        "1min" => 1, "5min" => 5, "15min" => 15, "30min" => 30, "45min" => 45,
        "1h" => 60, "2h" => 120, "4h" => 240, "8h" => 480, "1day" => 1440, "1week" => 10080, "1month" => 43200,
        _ => 0,
    };
}
