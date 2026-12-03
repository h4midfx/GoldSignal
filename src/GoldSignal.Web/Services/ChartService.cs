using GoldSignal.Core;

namespace GoldSignal.Web.Services;

/// <summary>
/// Candles for the chart in M5, M15, H1, H4 or D1, with the SMC drawings for that timeframe.
/// M15 reuses the worker's data; other timeframes are downloaded and kept until their next candle closes.
/// </summary>
public sealed class ChartService(ICandleProvider provider, MarketState state, Microsoft.Extensions.Options.IOptions<AppOptions> options, ILogger<ChartService> log)
{
    public static readonly IReadOnlyDictionary<string, (string Interval, int Minutes)> Timeframes =
        new Dictionary<string, (string, int)>
        {
            ["M5"] = ("5min", 5),
            ["M15"] = ("15min", 15),
            ["H1"] = ("1h", 60),
            ["H4"] = ("4h", 240),
            ["D1"] = ("1day", 1440),
        };

    private readonly Dictionary<string, (DateTime Until, IReadOnlyList<Candle> Candles)> _cache = [];
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<(IReadOnlyList<Candle> Candles, SmcOverview Overview)> GetAsync(string tf, int count, CancellationToken ct)
    {
        if (!Timeframes.TryGetValue(tf, out var t)) t = Timeframes[tf = "M15"];
        IReadOnlyList<Candle> candles;
        if (tf == "M15")
        {
            candles = state.Candles;
        }
        else
        {
            await _gate.WaitAsync(ct);
            try
            {
                var now = DateTime.UtcNow;
                if (_cache.TryGetValue(tf, out var hit) && now < hit.Until)
                {
                    candles = hit.Candles;
                }
                else
                {
                    candles = await provider.GetCandlesAsync(t.Interval, 400, ct);
                    var step = TimeSpan.FromMinutes(t.Minutes).Ticks;
                    var nextClose = new DateTime(now.Ticks - now.Ticks % step + step, DateTimeKind.Utc).AddSeconds(30);
                    _cache[tf] = (nextClose, candles);
                    log.LogInformation("Chart: loaded {Count} {Tf} candles", candles.Count, tf);
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        var shown = candles.Skip(Math.Max(0, candles.Count - count)).ToList();
        var s = options.Value.Signals;
        var overview = SmcOverview.Build(candles, DateTime.UtcNow, s.SwingStrength, s.ProtectedStructure);
        if (t.Minutes >= 240) overview = overview with { Asia = null }; // the Asian range only makes sense below H4
        return (shown, overview);
    }
}
