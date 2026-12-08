using GoldSignal.Core;

namespace GoldSignal.Web.Services;

/// <summary>
/// Shifts all prices by the difference between the data source and the trader's broker
/// (for example FTMO or FundedNext), so signal levels match the prices on their own chart.
/// Set it with /offset in the bot or on the Risk page.
/// </summary>
public sealed class OffsetCandleProvider(ICandleProvider inner, BotSettings settings, ICandleProvider? crypto = null,
    ILogger<OffsetCandleProvider>? log = null) : ICandleProvider
{
    public string Name => inner.Name;
    public bool IsDemo => inner.IsDemo;

    private readonly object _lock = new();
    private readonly Dictionary<string, int> _cryptoFails = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _cryptoDown = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _source = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _notices = [];

    /// <summary>After this many failed reads in a row the crypto exchange counts as down (one slow answer is not enough).</summary>
    internal const int FailsUntilDown = 2;

    /// <summary>Where the last prices of this market came from ("Bybit", or the normal source), null before the first read.</summary>
    public string? SourceOf(string symbol) { lock (_lock) return _source.GetValueOrDefault(symbol); }

    /// <summary>Phase 156: one admin message when crypto prices switch away from Bybit and one when Bybit is back.</summary>
    public List<string> TakeNotices()
    {
        lock (_lock)
        {
            var list = _notices.ToList();
            _notices.Clear();
            return list;
        }
    }

    private void CryptoWorked(string symbol)
    {
        lock (_lock)
        {
            _cryptoFails.Remove(symbol);
            _source[symbol] = crypto!.Name;
            if (_cryptoDown.Remove(symbol))
                _notices.Add($"✅ <b>{crypto.Name} دوباره در دسترس است</b> — قیمت {Ticker(symbol)} باز از {crypto.Name} می‌آید.");
        }
    }

    private void CryptoFailed(string symbol, string why)
    {
        lock (_lock)
        {
            _source[symbol] = inner.Name;
            var fails = _cryptoFails[symbol] = _cryptoFails.GetValueOrDefault(symbol) + 1;
            if (fails >= FailsUntilDown && _cryptoDown.Add(symbol))
                _notices.Add($"⚠️ <b>{crypto!.Name} در دسترس نیست</b> ({System.Net.WebUtility.HtmlEncode(why)})\n" +
                             $"قیمت {Ticker(symbol)} فعلاً از {inner.Name} می‌آید؛ سیگنال‌ها ادامه دارند. " +
                             "اگر اینترنت یا VPN را عوض کرده‌اید، شاید این شبکه صرافی‌ها را می‌بندد. وقتی برگردد خبر می‌دهم.");
        }
    }

    private static string Ticker(string symbol) => BybitProvider.TickerFor(symbol) ?? symbol;

    // Phase 159: gold (and silver) without the dead candles the feed sends while the market is closed.
    public async Task<IReadOnlyList<Candle>> GetM15Async(int count, CancellationToken ct) =>
        Shift(Traded(await inner.GetM15Async(count, ct), 15));

    private IReadOnlyList<Candle> Traded(IReadOnlyList<Candle> candles, int minutes) =>
        inner.IsDemo || minutes <= 0 ? candles : TradedCandles.Only(candles, minutes);

    // The broker offset is for gold only; other markets come as they are.
    // BTC/ETH: from the crypto exchange (Bybit BTCUSDT / ETHUSDT) when set; the normal source if it fails.
    public async Task<IReadOnlyList<Candle>> GetM15Async(string symbol, int count, CancellationToken ct)
    {
        if (crypto is not null && !inner.IsDemo && BybitProvider.TickerFor(symbol) is not null)
        {
            try
            {
                var candles = await crypto.GetM15Async(symbol, count, ct);
                if (candles.Count > 0)
                {
                    CryptoWorked(symbol);
                    return candles;
                }
                CryptoFailed(symbol, "no prices");
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException or FormatException
                                           || (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                log?.LogWarning("{Source} prices for {Symbol} failed ({Message}); using {Fallback}", crypto.Name, symbol, ex.Message, inner.Name);
                CryptoFailed(symbol, ex is OperationCanceledException ? "timeout" : ex is HttpRequestException h && h.StatusCode is { } code ? $"HTTP {(int)code}" : "no connection");
            }
        }
        else lock (_lock) _source[symbol] = inner.Name;
        var normal = await inner.GetM15Async(symbol, count, ct);
        return MarketClock.IsAlwaysOpen(symbol) ? normal : Traded(normal, 15);
    }

    public async Task<IReadOnlyList<Candle>> GetCandlesAsync(string interval, int count, CancellationToken ct) =>
        Shift(Traded(await inner.GetCandlesAsync(interval, count, ct), TradedCandles.Minutes(interval)));

    // The backtest only needs price moves, not the exact level, so history is not shifted.
    // Phase 165: but it gets the same candle filter as live (no weekend / holiday candles), else backtest and live disagree.
    public async Task<IReadOnlyList<Candle>> GetHistoryAsync(int requests, CancellationToken ct) =>
        Traded(await inner.GetHistoryAsync(requests, ct), 15);

    private IReadOnlyList<Candle> Shift(IReadOnlyList<Candle> candles)
    {
        var d = settings.PriceOffset;
        if (d == 0) return candles;
        return candles.Select(c => new Candle(c.TimeUtc, c.Open + d, c.High + d, c.Low + d, c.Close + d)).ToList();
    }
}
