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

    public async Task<IReadOnlyList<Candle>> GetM15Async(int count, CancellationToken ct) =>
        Shift(await inner.GetM15Async(count, ct));

    // The broker offset is for gold only; other markets come as they are.
    // BTC/ETH: from the crypto exchange (Bybit BTCUSDT / ETHUSDT) when set; the normal source if it fails.
    public async Task<IReadOnlyList<Candle>> GetM15Async(string symbol, int count, CancellationToken ct)
    {
        if (crypto is not null && !inner.IsDemo && BybitProvider.TickerFor(symbol) is not null)
        {
            try
            {
                var candles = await crypto.GetM15Async(symbol, count, ct);
                if (candles.Count > 0) return candles;
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException or FormatException
                                           || (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                log?.LogWarning("{Source} prices for {Symbol} failed ({Message}); using {Fallback}", crypto.Name, symbol, ex.Message, inner.Name);
            }
        }
        return await inner.GetM15Async(symbol, count, ct);
    }

    public async Task<IReadOnlyList<Candle>> GetCandlesAsync(string interval, int count, CancellationToken ct) =>
        Shift(await inner.GetCandlesAsync(interval, count, ct));

    // The backtest only needs price moves, not the exact level, so history is not shifted.
    public Task<IReadOnlyList<Candle>> GetHistoryAsync(int requests, CancellationToken ct) =>
        inner.GetHistoryAsync(requests, ct);

    private IReadOnlyList<Candle> Shift(IReadOnlyList<Candle> candles)
    {
        var d = settings.PriceOffset;
        if (d == 0) return candles;
        return candles.Select(c => new Candle(c.TimeUtc, c.Open + d, c.High + d, c.Low + d, c.Close + d)).ToList();
    }
}
