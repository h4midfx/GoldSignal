using System.Globalization;
using System.Text.Json;
using GoldSignal.Core;

namespace GoldSignal.Web.Services;

/// <summary>
/// Crypto prices from Bybit's public market data (no key, no account): the USDT perpetual futures BTCUSDT / ETHUSDT,
/// the market crypto signals are traded on. Only BTC/USD and ETH/USD are served (as BTCUSDT / ETHUSDT);
/// <see cref="OffsetCandleProvider"/> uses the normal price source when Bybit fails.
/// </summary>
public sealed class BybitProvider(HttpClient http) : ICandleProvider
{
    private const int MaxPerRequest = 1000; // Bybit's limit for one kline request

    public string Name => "Bybit";
    public bool IsDemo => false;

    /// <summary>BTC/USD → BTCUSDT, ETH/USD → ETHUSDT, anything else → null (not served by Bybit).</summary>
    public static string? TickerFor(string symbol) => symbol.ToUpperInvariant().Replace("/", "") switch
    {
        "BTCUSD" or "BTCUSDT" => "BTCUSDT",
        "ETHUSD" or "ETHUSDT" => "ETHUSDT",
        _ => null,
    };

    public Task<IReadOnlyList<Candle>> GetM15Async(int count, CancellationToken ct) =>
        throw new NotSupportedException("Bybit only serves crypto");

    public async Task<IReadOnlyList<Candle>> GetM15Async(string symbol, int count, CancellationToken ct)
    {
        var ticker = TickerFor(symbol) ?? throw new NotSupportedException($"Bybit has no {symbol}");
        var all = new List<Candle>();
        long? end = null;
        while (all.Count < count)
        {
            var limit = Math.Min(MaxPerRequest, count - all.Count + 1); // +1: the forming candle is dropped
            var url = $"https://api.bybit.com/v5/market/kline?category=linear&symbol={ticker}&interval=15&limit={limit}" +
                      (end is { } e ? $"&end={e}" : "");
            using var res = await http.GetAsync(url, ct);
            res.EnsureSuccessStatusCode();
            var page = Parse(await res.Content.ReadAsStringAsync(ct), DateTime.UtcNow, 15);
            if (page.Count == 0) break;
            var oldest = all.Count == 0 ? DateTime.MaxValue : all[0].TimeUtc;
            all.InsertRange(0, page.Where(c => c.TimeUtc < oldest).ToList());
            end = new DateTimeOffset(page[0].TimeUtc).ToUnixTimeMilliseconds() - 1;
            if (page.Count < limit - 1) break; // no older candles
        }
        return all.Skip(Math.Max(0, all.Count - count)).ToList();
    }

    public Task<IReadOnlyList<Candle>> GetCandlesAsync(string interval, int count, CancellationToken ct) =>
        throw new NotSupportedException("Bybit only serves crypto M15 candles here");

    public Task<IReadOnlyList<Candle>> GetHistoryAsync(int requests, CancellationToken ct) =>
        throw new NotSupportedException("Bybit has no backtest history here");

    /// <summary>Bybit kline JSON (newest first: [startMs, open, high, low, close, volume, turnover]) → candles, oldest first.
    /// The candle that is still forming is dropped.</summary>
    public static List<Candle> Parse(string json, DateTime nowUtc, int minutes)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.GetProperty("retCode").GetInt32() != 0)
            throw new InvalidOperationException("Bybit: " + root.GetProperty("retMsg").GetString());
        double D(JsonElement e) => double.Parse(e.GetString()!, CultureInfo.InvariantCulture);
        var list = new List<Candle>();
        foreach (var k in root.GetProperty("result").GetProperty("list").EnumerateArray())
        {
            var time = DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(k[0].GetString()!, CultureInfo.InvariantCulture)).UtcDateTime;
            if (time.AddMinutes(minutes) > nowUtc) continue;
            list.Add(new Candle(time, D(k[1]), D(k[2]), D(k[3]), D(k[4])));
        }
        list.Sort((a, b) => a.TimeUtc.CompareTo(b.TimeUtc));
        return list;
    }
}
