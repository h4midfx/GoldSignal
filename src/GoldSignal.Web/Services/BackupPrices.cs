using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using GoldSignal.Core;

namespace GoldSignal.Web.Services;

/// <summary>
/// Free backup prices from Yahoo Finance's public chart data (no key, no account): gold as the COMEX gold future GC=F
/// (it moves with XAU/USD; the few dollars of difference are learned, see <see cref="FallbackCandleProvider"/>),
/// BTC and ETH as BTC-USD / ETH-USD. Gold candles outside the gold market's hours are dropped.
/// </summary>
public sealed class YahooProvider(HttpClient http) : ICandleProvider
{
    public string Name => "Yahoo (backup)";
    public bool IsDemo => false;

    public static string? TickerFor(string symbol) => symbol.ToUpperInvariant().Replace("/", "") switch
    {
        "XAUUSD" => "GC=F",
        "BTCUSD" => "BTC-USD",
        "ETHUSD" => "ETH-USD",
        _ => null,
    };

    public static bool IsGold(string symbol) => symbol.StartsWith("XAU", StringComparison.OrdinalIgnoreCase);

    public Task<IReadOnlyList<Candle>> GetM15Async(int count, CancellationToken ct) => GetM15Async("XAU/USD", count, ct);

    public Task<IReadOnlyList<Candle>> GetM15Async(string symbol, int count, CancellationToken ct) => FetchAsync(symbol, "15m", count, ct);

    public async Task<IReadOnlyList<Candle>> GetCandlesAsync(string interval, int count, CancellationToken ct)
    {
        if (interval != "4h") return await FetchAsync("XAU/USD", interval switch { "5min" => "5m", "1h" => "60m", "1day" => "1d", _ => "15m" }, count, ct);
        var h1 = await FetchAsync("XAU/USD", "60m", count * 4 + 8, ct); // Yahoo has no 4-hour candles
        var h4 = CandleMath.Aggregate(h1, Timeframe.H4);
        return h4.Skip(Math.Max(0, h4.Count - count)).ToList();
    }

    /// <summary>History for backtests is only taken from the main source.</summary>
    public Task<IReadOnlyList<Candle>> GetHistoryAsync(int requests, CancellationToken ct) =>
        throw new NotSupportedException("The backup source has no backtest history");

    private async Task<IReadOnlyList<Candle>> FetchAsync(string symbol, string interval, int count, CancellationToken ct)
    {
        var ticker = TickerFor(symbol) ?? throw new NotSupportedException($"No backup prices for {symbol}");
        var minutes = MinutesOf(interval);
        // Yahoo gives intraday data for at most 60 days; ask for enough calendar days (markets close at weekends).
        var days = interval == "1d" ? Math.Max(5, count * 2) : Math.Clamp((int)Math.Ceiling(count * minutes / 1440.0 * 1.6) + 2, 2, interval == "5m" ? 59 : 59);
        var url = $"https://query1.finance.yahoo.com/v8/finance/chart/{Uri.EscapeDataString(ticker)}?interval={interval}&range={days}d";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (compatible; GoldSignal/1.0)");
        using var res = await http.SendAsync(req, ct);
        res.EnsureSuccessStatusCode();
        var list = Parse(await res.Content.ReadAsStringAsync(ct), DateTime.UtcNow, minutes);
        IEnumerable<Candle> result = list;
        if (IsGold(symbol) && minutes < 1440) result = result.Where(c => MarketClock.IsMarketOpen(c.TimeUtc));
        var all = result.ToList();
        return all.Skip(Math.Max(0, all.Count - count)).ToList();
    }

    private static int MinutesOf(string interval) => interval switch { "5m" => 5, "60m" => 60, "1d" => 1440, _ => 15 };

    /// <summary>Yahoo chart JSON: timestamps in seconds and open/high/low/close arrays (gaps are null). Forming candles are dropped.</summary>
    public static List<Candle> Parse(string json, DateTime nowUtc, int minutes)
    {
        var list = new List<Candle>();
        using var doc = JsonDocument.Parse(json);
        var chart = doc.RootElement.GetProperty("chart");
        if (chart.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object)
            throw new InvalidOperationException("Yahoo: " + (err.TryGetProperty("description", out var d) ? d.GetString() : "error"));
        var r = chart.GetProperty("result")[0];
        if (!r.TryGetProperty("timestamp", out var ts)) return list;
        var q = r.GetProperty("indicators").GetProperty("quote")[0];
        var o = q.GetProperty("open"); var h = q.GetProperty("high"); var l = q.GetProperty("low"); var c = q.GetProperty("close");
        var i = 0;
        foreach (var t in ts.EnumerateArray())
        {
            var time = DateTimeOffset.FromUnixTimeSeconds(t.GetInt64()).UtcDateTime;
            if (o[i].ValueKind == JsonValueKind.Number && h[i].ValueKind == JsonValueKind.Number && l[i].ValueKind == JsonValueKind.Number
                && c[i].ValueKind == JsonValueKind.Number && time.AddMinutes(minutes) <= nowUtc)
                list.Add(new Candle(time, Math.Round(o[i].GetDouble(), 2), Math.Round(h[i].GetDouble(), 2), Math.Round(l[i].GetDouble(), 2), Math.Round(c[i].GetDouble(), 2)));
            i++;
        }
        list.Sort((a, b) => a.TimeUtc.CompareTo(b.TimeUtc));
        return list;
    }
}

/// <summary>
/// Phase 36: uses the main price source (Twelve Data) and, when it fails, the backup (Yahoo) so signals do not stop.
/// While both work, the price difference between them is learned for gold (the gold future is usually a few dollars away from
/// XAU/USD) and added to backup prices, so the levels stay right. After a failure the main source is skipped for
/// 5 minutes (no 30-second waits on every chart). The admin gets one message on each switch (<see cref="TakeNotices"/>).
/// </summary>
public sealed class FallbackCandleProvider(ICandleProvider main, ICandleProvider backup, string dataFolder, ILogger<FallbackCandleProvider> log) : ICandleProvider
{
    private readonly ConcurrentQueue<string> _notices = new();
    private readonly Lock _lock = new();
    private DateTime _skipMainUntil;
    private DateTime _lastLearnUtc;
    private double? _goldOffset = LoadOffset(dataFolder);

    public string Name => UsingBackup ? $"{backup.Name} ← {main.Name}" : main.Name;
    public bool IsDemo => main.IsDemo;
    public bool UsingBackup { get; private set; }
    public double? GoldOffset { get { lock (_lock) return _goldOffset; } }

    /// <summary>Messages for the admin since the last call (switched to backup / back to main).</summary>
    public List<string> TakeNotices()
    {
        var list = new List<string>();
        while (_notices.TryDequeue(out var n)) list.Add(n);
        return list;
    }

    public async Task<IReadOnlyList<Candle>> GetM15Async(int count, CancellationToken ct)
    {
        var candles = await TryAsync("XAU/USD", m => m.GetM15Async(count, ct), b => b.GetM15Async(count, ct));
        if (!UsingBackup && DateTime.UtcNow - _lastLearnUtc > TimeSpan.FromHours(6)) await LearnAsync(candles, ct);
        return candles;
    }

    public Task<IReadOnlyList<Candle>> GetM15Async(string symbol, int count, CancellationToken ct) =>
        TryAsync(symbol, m => m.GetM15Async(symbol, count, ct), b => b.GetM15Async(symbol, count, ct));

    public Task<IReadOnlyList<Candle>> GetCandlesAsync(string interval, int count, CancellationToken ct) =>
        TryAsync("XAU/USD", m => m.GetCandlesAsync(interval, count, ct), b => b.GetCandlesAsync(interval, count, ct));

    public Task<IReadOnlyList<Candle>> GetHistoryAsync(int requests, CancellationToken ct) => main.GetHistoryAsync(requests, ct);

    private async Task<IReadOnlyList<Candle>> TryAsync(string symbol, Func<ICandleProvider, Task<IReadOnlyList<Candle>>> fromMain,
        Func<ICandleProvider, Task<IReadOnlyList<Candle>>> fromBackup)
    {
        Exception? mainError = null;
        if (DateTime.UtcNow >= _skipMainUntil)
        {
            try
            {
                var c = await fromMain(main);
                if (UsingBackup)
                {
                    UsingBackup = false;
                    _notices.Enqueue($"✅ قیمت‌ها دوباره از {main.Name} می‌آیند.");
                }
                return c;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException)
            {
                mainError = ex;
                _skipMainUntil = DateTime.UtcNow.AddMinutes(5);
            }
        }
        if (YahooProvider.TickerFor(symbol) is null)
            throw mainError ?? new HttpRequestException($"{main.Name} is paused after an error and there is no backup for {symbol}");
        IReadOnlyList<Candle> b;
        try { b = await fromBackup(backup); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException)
        {
            log.LogWarning("Backup prices failed too: {Message}", ex.Message);
            throw mainError ?? ex;
        }
        if (!UsingBackup)
        {
            UsingBackup = true;
            var off = GoldOffset;
            _notices.Enqueue($"⚠️ <b>{main.Name} جواب نمی‌دهد</b> — قیمت‌ها حالا از منبع پشتیبان ({backup.Name}) می‌آیند تا سیگنال‌ها قطع نشوند." +
                             (off is { } o ? $"\nطلا = GC=F {(o >= 0 ? "+" : "")}{o.ToString("0.##", CultureInfo.InvariantCulture)}$ (اختلاف یادگرفته‌شده)." : "\nاختلاف GC=F با طلا هنوز یاد گرفته نشده؛ سطح‌ها ممکن است چند دلار فرق کنند.") +
                             "\nوقتی منبع اصلی برگشت، خبر می‌دهم.");
            log.LogWarning("Main prices failed ({Message}); using {Backup}", mainError?.Message, backup.Name);
        }
        return YahooProvider.IsGold(symbol) && GoldOffset is { } d ? Shift(b, d) : b;
    }

    private async Task LearnAsync(IReadOnlyList<Candle> mainCandles, CancellationToken ct)
    {
        _lastLearnUtc = DateTime.UtcNow;
        try
        {
            var b = await backup.GetM15Async(100, ct);
            if (Offset(mainCandles, b) is not { } d) return;
            lock (_lock) _goldOffset = d;
            SaveOffset(dataFolder, d);
            log.LogInformation("Learned gold backup offset: {Offset}", d);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException)
        {
            log.LogInformation("Backup prices not reachable for learning: {Message}", ex.Message);
        }
    }

    /// <summary>The median close difference (main − backup) over candles with the same time; null with fewer than 20.</summary>
    public static double? Offset(IReadOnlyList<Candle> main, IReadOnlyList<Candle> backup)
    {
        var b = backup.ToDictionary(c => c.TimeUtc, c => c.Close);
        var diffs = main.Where(c => b.ContainsKey(c.TimeUtc)).Select(c => c.Close - b[c.TimeUtc]).Order().ToList();
        if (diffs.Count < 20) return null;
        return Math.Round(diffs[diffs.Count / 2], 2);
    }

    public static IReadOnlyList<Candle> Shift(IReadOnlyList<Candle> candles, double d) =>
        candles.Select(c => new Candle(c.TimeUtc, c.Open + d, c.High + d, c.Low + d, c.Close + d)).ToList();

    private static string OffsetPath(string folder) => Path.Combine(folder, "backup-price-offset.txt");

    private static double? LoadOffset(string folder)
    {
        try
        {
            return File.Exists(OffsetPath(folder)) && double.TryParse(File.ReadAllText(OffsetPath(folder)), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
        }
        catch (IOException) { return null; }
    }

    private static void SaveOffset(string folder, double d)
    {
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(OffsetPath(folder), d.ToString(CultureInfo.InvariantCulture));
        }
        catch (IOException) { }
    }
}
