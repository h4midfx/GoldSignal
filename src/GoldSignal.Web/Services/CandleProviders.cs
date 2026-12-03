using System.Globalization;
using System.Text.Json;
using GoldSignal.Core;
using Microsoft.Extensions.Options;

namespace GoldSignal.Web.Services;

public interface ICandleProvider
{
    string Name { get; }
    bool IsDemo { get; }
    /// <summary>The latest closed 15-minute candles, oldest first.</summary>
    Task<IReadOnlyList<Candle>> GetM15Async(int count, CancellationToken ct);
    /// <summary>The latest closed 15-minute candles of another market (for example "XAG/USD" silver), oldest first.</summary>
    Task<IReadOnlyList<Candle>> GetM15Async(string symbol, int count, CancellationToken ct);
    /// <summary>As many closed 15-minute candles as the source allows in <paramref name="requests"/> requests.</summary>
    Task<IReadOnlyList<Candle>> GetHistoryAsync(int requests, CancellationToken ct);
    /// <summary>Closed candles of any timeframe for the chart ("5min", "15min", "1h", "4h", "1day").</summary>
    Task<IReadOnlyList<Candle>> GetCandlesAsync(string interval, int count, CancellationToken ct);
}

/// <summary>Real XAU/USD prices from twelvedata.com (free plan: 800 requests a day; we use about 100).</summary>
public sealed class TwelveDataProvider(HttpClient http, IOptions<AppOptions> options) : ICandleProvider
{
    public string Name => "Twelve Data";
    public bool IsDemo => false;

    public async Task<IReadOnlyList<Candle>> GetM15Async(int count, CancellationToken ct) =>
        await FetchAsync(count, null, ct);

    public async Task<IReadOnlyList<Candle>> GetM15Async(string symbol, int count, CancellationToken ct) =>
        await FetchAsync(count, null, ct, symbol: symbol);

    public async Task<IReadOnlyList<Candle>> GetCandlesAsync(string interval, int count, CancellationToken ct) =>
        await FetchAsync(count, null, ct, interval);

    /// <summary>Walks back in time, 5000 candles per request (Twelve Data's maximum).</summary>
    public async Task<IReadOnlyList<Candle>> GetHistoryAsync(int requests, CancellationToken ct)
    {
        var all = new List<Candle>();
        DateTime? end = null;
        for (var i = 0; i < requests; i++)
        {
            if (i > 0) await Task.Delay(TimeSpan.FromSeconds(8), ct); // free plan: 8 requests a minute
            var part = await FetchAsync(5000, end, ct);
            if (part.Count == 0) break;
            var oldest = all.Count > 0 ? all[0].TimeUtc : DateTime.MaxValue;
            all.InsertRange(0, part.Where(c => c.TimeUtc < oldest).ToList());
            end = part[0].TimeUtc.AddMinutes(-1);
            if (part.Count < 4900) break; // a short page means there is no older data (one forming candle may be missing)
        }
        return all;
    }

    private async Task<List<Candle>> FetchAsync(int count, DateTime? endUtc, CancellationToken ct, string interval = "15min", string? symbol = null)
    {
        var minutes = interval switch { "5min" => 5, "1h" => 60, "4h" => 240, "1day" => 1440, _ => 15 };
        var o = options.Value;
        var url = "https://api.twelvedata.com/time_series" +
                  $"?symbol={Uri.EscapeDataString(symbol ?? o.Symbol)}&interval={interval}&outputsize={count}" +
                  $"&timezone=UTC&order=asc&apikey={Uri.EscapeDataString(o.TwelveDataApiKey)}";
        if (endUtc is { } e) url += "&end_date=" + Uri.EscapeDataString(e.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        using var response = await http.GetAsync(url, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var root = doc.RootElement;
        if (root.TryGetProperty("status", out var status) && status.GetString() == "error")
            throw new InvalidOperationException("Twelve Data: " + root.GetProperty("message").GetString());

        var now = DateTime.UtcNow;
        var list = new List<Candle>();
        foreach (var v in root.GetProperty("values").EnumerateArray())
        {
            var time = DateTime.SpecifyKind(
                DateTime.ParseExact(v.GetProperty("datetime").GetString()!, ["yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.None),
                DateTimeKind.Utc);
            if (time.AddMinutes(minutes) > now) continue; // still forming
            list.Add(new Candle(time, Num(v, "open"), Num(v, "high"), Num(v, "low"), Num(v, "close")));
        }
        list.Sort((a, b) => a.TimeUtc.CompareTo(b.TimeUtc));
        return list;
    }

    private static double Num(JsonElement e, string name) =>
        double.Parse(e.GetProperty(name).GetString()!, CultureInfo.InvariantCulture);
}

/// <summary>
/// Made-up prices (a random walk with trends) so the app can be tried without an API key.
/// Signals from it are marked DEMO and must never be traded.
/// </summary>
public sealed class DemoCandleProvider(int seed = 42, double startPrice = 4000) : ICandleProvider
{
    private readonly List<Candle> _candles = [];
    private readonly Random _rng = new(seed);
    private readonly Dictionary<string, DemoCandleProvider> _others = [];
    private readonly double _scale = startPrice / 4000;
    private readonly Lock _lock = new();
    private double _drift;
    private int _regimeLeft;

    public string Name => "Demo";
    public bool IsDemo => true;

    public Task<IReadOnlyList<Candle>> GetM15Async(int count, CancellationToken ct)
    {
        lock (_lock)
        {
            var lastClosed = Floor(DateTime.UtcNow).AddMinutes(-15);
            if (_candles.Count == 0)
            {
                var t = lastClosed.AddDays(-180);
                var price = startPrice;
                for (; t <= lastClosed; t = t.AddMinutes(15)) price = AddCandle(t, price);
            }
            else
            {
                var price = _candles[^1].Close;
                for (var t = _candles[^1].TimeUtc.AddMinutes(15); t <= lastClosed; t = t.AddMinutes(15)) price = AddCandle(t, price);
            }
            IReadOnlyList<Candle> result = _candles.Skip(Math.Max(0, _candles.Count - count)).ToList();
            return Task.FromResult(result);
        }
    }

    /// <summary>Other markets get their own made-up prices (silver around 31).</summary>
    public Task<IReadOnlyList<Candle>> GetM15Async(string symbol, int count, CancellationToken ct)
    {
        DemoCandleProvider other;
        lock (_lock)
        {
            if (!_others.TryGetValue(symbol, out other!))
                _others[symbol] = other = new DemoCandleProvider(symbol.Sum(c => c), symbol.StartsWith("XAG", StringComparison.OrdinalIgnoreCase) ? 31 : 100);
        }
        return other.GetM15Async(count, ct);
    }

    public async Task<IReadOnlyList<Candle>> GetHistoryAsync(int requests, CancellationToken ct) =>
        await GetM15Async(int.MaxValue, ct);

    /// <summary>Demo only has 15-minute data, so higher timeframes are built from it (5min shows 15min).</summary>
    public async Task<IReadOnlyList<Candle>> GetCandlesAsync(string interval, int count, CancellationToken ct)
    {
        var m15 = await GetM15Async(int.MaxValue, ct);
        IReadOnlyList<Candle> c = interval switch
        {
            "1h" => CandleMath.Aggregate(m15, Timeframe.H1),
            "4h" => CandleMath.Aggregate(m15, Timeframe.H4),
            "1day" => CandleMath.Aggregate(m15, (Timeframe)1440),
            _ => m15,
        };
        return c.Skip(Math.Max(0, c.Count - count)).ToList();
    }

    private double AddCandle(DateTime t, double open)
    {
        if (!MarketClock.IsMarketOpen(t)) return open;
        if (_regimeLeft-- <= 0)
        {
            _drift = (_rng.NextDouble() - 0.5) * 1.2 * _scale;
            _regimeLeft = _rng.Next(20, 120);
        }
        var vol = 3.0 * _scale;
        var close = open + _drift + Gauss() * vol;
        var high = Math.Max(open, close) + Math.Abs(Gauss()) * vol * 0.6;
        var low = Math.Min(open, close) - Math.Abs(Gauss()) * vol * 0.6;
        _candles.Add(new Candle(t, R(open), R(high), R(low), R(close)));
        return R(close);
    }

    private double Gauss() =>
        Math.Sqrt(-2 * Math.Log(1 - _rng.NextDouble())) * Math.Cos(2 * Math.PI * _rng.NextDouble());

    private double R(double v) => Math.Round(v, _scale < 0.1 ? 3 : 2);

    private static DateTime Floor(DateTime t) =>
        new(t.Ticks - t.Ticks % TimeSpan.FromMinutes(15).Ticks, DateTimeKind.Utc);
}
