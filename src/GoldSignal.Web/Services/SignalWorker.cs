using GoldSignal.Core;
using Microsoft.Extensions.Options;

namespace GoldSignal.Web.Services;

/// <summary>What the web page shows: the result of the latest analysis run.</summary>
public sealed class MarketState
{
    public IReadOnlyList<Candle> Candles { get; set; } = [];
    public SmcOverview? Overview { get; set; }
    public EngineResult? Result { get; set; }
    public NewsEvent? Blackout { get; set; }
    public DateTime? LastRunUtc { get; set; }
    public string? LastError { get; set; }
    public RiskStatus? Risk { get; set; }
}

/// <summary>
/// Runs a few seconds after every 15-minute candle closes: downloads prices, follows open signals,
/// and looks for a new setup. Only one signal is open at a time, to protect a prop account.
/// </summary>
public sealed class SignalWorker(
    ICandleProvider provider,
    NewsService news,
    SignalStore store,
    TelegramNotifier telegram,
    MarketState state,
    ReportService reports,
    BotSettings botSettings,
    IOptions<AppOptions> options,
    ILogger<SignalWorker> log) : BackgroundService
{
    private readonly SemaphoreSlim _runGate = new(1, 1);
    // Warnings already sent today (key = day + kind), so each goes out once a day.
    private readonly HashSet<string> _sentToday = [];

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await RunOnceAsync(ct);
            var now = DateTime.UtcNow;
            var next = new DateTime(now.Ticks - now.Ticks % TimeSpan.FromMinutes(15).Ticks, DateTimeKind.Utc)
                .AddMinutes(15).AddSeconds(20);
            try { await Task.Delay(next - now, ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    public async Task RunOnceAsync(CancellationToken ct)
    {
        await _runGate.WaitAsync(ct);
        try
        {
            var settings = options.Value.Signals;
            var now = DateTime.UtcNow;
            var events = await news.GetEventsAsync(ct);
            var candles = await provider.GetM15Async(1500, ct);
            var blackout = NewsFilter.ActiveBlackout(events, now, settings.NewsBlackoutBeforeMinutes, settings.NewsBlackoutAfterMinutes);

            foreach (var sig in store.GetOpen())
            {
                var (oldStatus, oldTp) = (sig.Status, sig.TpHit);
                var changed = SignalTracker.Update(sig, candles);
                if (blackout is not null) changed |= SignalTracker.CancelPending(sig, now, "news");
                if (!changed) continue;
                store.Update(sig);
                if (TelegramNotifier.DescribeChange(oldStatus, oldTp, sig) is { } text)
                    await telegram.SendUpdateAsync(sig, text, ct);
            }

            var risk = reports.Risk(now);
            var day = botSettings.Date(now);
            if (risk.DailyWarning && risk.CanTrade && _sentToday.Add(day + ":warn"))
                await telegram.SendTextAsync(
                    $"⚠️ <b>هشدار ریسک</b>\n{ReportService.M(risk.DailyUsed)} از حد ضرر روزانهٔ {ReportService.M(risk.DailyLimit)} استفاده شده. امروز محتاط باشید.", ct);

            var result = SignalEngine.Evaluate(candles, now, settings, blackout, provider.IsDemo);
            if (result.Signal is { } signal && store.GetOpen().Count == 0)
            {
                if (!risk.CanTrade)
                {
                    // Setup found but the prop rules say stop: tell the trader once a day.
                    if (_sentToday.Add(day + ":block:" + risk.BlockReason))
                        await telegram.SendTextAsync(
                            "⛔ <b>سیگنال داده نشد</b>\n" + ReportService.BlockDari.GetValueOrDefault(risk.BlockReason!, risk.BlockReason!) +
                            "\nبرای جزئیات: /risk", ct);
                }
                else
                {
                    var rs = botSettings.Risk;
                    signal.RiskMoney = risk.NextRiskMoney;
                    signal.Lots = RiskRules.Lots(risk.NextRiskMoney, signal.Entry, signal.StopLoss, rs.ContractSize);
                    if (store.TryInsert(signal))
                    {
                        log.LogInformation("New {Side} {Type} signal #{Id} at {Entry} (score {Score})",
                            signal.Side, signal.OrderType, signal.Entry, signal.Score, signal.Id);
                        await telegram.SendNewSignalAsync(signal, ct);
                    }
                }
            }

            if (botSettings.TryClaimDailyReport(now))
                await telegram.SendTextAsync(reports.DailyReport(now), ct);
            _sentToday.RemoveWhere(k => !k.StartsWith(day));

            state.Candles = candles;
            state.Overview = SmcOverview.Build(candles, now, settings.SwingStrength);
            state.Result = result;
            state.Blackout = blackout;
            state.LastRunUtc = now;
            state.LastError = null;
            state.Risk = reports.Risk(now);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Analysis run failed");
            state.LastError = ex.Message;
        }
        finally
        {
            _runGate.Release();
        }
    }
}
