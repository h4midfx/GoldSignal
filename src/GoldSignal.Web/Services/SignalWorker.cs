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
    /// <summary>The last check of the other live markets (BTC…), for «⏰ next signal».</summary>
    public Dictionary<string, EngineResult> OtherResults { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Phase 155: the last price of the other live markets (BTC…), for «📊 status».</summary>
    public Dictionary<string, Candle> OtherLast { get; } = new(StringComparer.OrdinalIgnoreCase);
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
    UptimeService uptime,
    SubscriberBot subscribers,
    ShadowService shadow,
    MarketShadowService marketShadow,
    AutoTrader autoTrader,
    WalkForwardService walkForward,
    AiAssistant ai,
    IServiceProvider services,
    IOptions<AppOptions> options,
    ILogger<SignalWorker> log) : BackgroundService
{
    private readonly SemaphoreSlim _runGate = new(1, 1);
    // Warnings already sent today (key = day + kind), so each goes out once a day.
    private readonly HashSet<string> _sentToday = [];
    private readonly HashSet<string> _newsReminded = [];
    private readonly HashSet<string> _aiNewsDone = [];
    // Price-feed health: runs in a row with no fresh prices while the market is open, and whether you were told.
    private int _badRuns;
    private bool _healthAlerted;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await RunOnceAsync(ct); }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
            {
                // an HttpClient timeout is an OperationCanceledException too; it must not stop the whole app
                log.LogWarning("Signal run timed out ({Message}); trying again next run", ex.Message);
            }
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
        var dailyDone = false; // Phase 142
        try
        {
            var settings = options.Value.Signals;
            var now = DateTime.UtcNow;
            if (uptime.StartupMessage(now) is { } offline) await telegram.SendTextAsync(offline, ct);
            uptime.Beat(now);
            if (uptime.WatchdogNotice(now) is { } watchdog) await telegram.SendTextAsync(watchdog, ct); // Phase 157
            if (uptime.DailyBackup(now) is { } backupDir && options.Value.BackupToTelegram)
            {
                try { await uptime.SendAsync(telegram, UptimeService.Zip(backupDir), now, ct); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.LogWarning(ex, "Could not zip the backup"); }
            }
            await subscribers.SendRemindersAsync(now, ct);
            try { await services.GetRequiredService<MembersGroup>().CleanupAsync(now, ct); } // Phase 51: access ended → out of the group
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Members group cleanup failed"); }
            var events = await news.GetEventsAsync(ct);
            IReadOnlyList<Candle> candles;
            try { candles = await provider.GetM15Async(1500, ct); }
            finally { await SendPriceNoticesAsync(ct); }
            await CheckHealthAsync(now, IsStale(candles, now) ? "STALE" : null, ct);
            shadow.Record(candles); // the shadow strategy is only recorded, never sent
            services.GetService<QuickSignalService>()?.Step(candles); // Phase 160: follow open quick signals
            try { await subscribers.CheckPriceAlertsAsync(candles, now, ct); } // Phase 48
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Price alerts failed"); }
            var blackout = NewsFilter.ActiveBlackout(events, now, settings.NewsBlackoutBeforeMinutes, settings.NewsBlackoutAfterMinutes);

            // Other markets (silver…): their own prices; a failure there never stops gold.
            var markets = new Dictionary<string, IReadOnlyList<Candle>>(StringComparer.OrdinalIgnoreCase) { [MainSymbol] = candles };
            foreach (var symbol in LiveExtra)
            {
                try { markets[symbol] = await provider.GetM15Async(symbol, 1500, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Could not load prices for {Symbol}", symbol); }
            }
            lock (state.OtherResults)
                foreach (var (symbol, c) in markets)
                    if (!symbol.Equals(MainSymbol, StringComparison.OrdinalIgnoreCase) && c.Count > 0) state.OtherLast[symbol] = c[^1];
            if (provider is OffsetCandleProvider offset) // Phase 156: Bybit down / back
                foreach (var notice in offset.TakeNotices()) await telegram.SendTextAsync(notice, ct);

            foreach (var sig in store.GetOpen())
            {
                // Each signal is followed on its own market's prices (old signals are gold).
                if (!markets.TryGetValue(MarketOf(sig), out var marketCandles)) continue;
                var (oldStatus, oldTp) = (sig.Status, sig.TpHit);
                var changed = SignalTracker.Update(sig, marketCandles);
                if (blackout is not null) changed |= SignalTracker.CancelPending(sig, now, "news");
                // Phase 71: "almost at TP1" / "trail the stop" notes (once each) to the members who got the signal.
                if (!changed && (sig.Status == SignalStatus.Active || (sig.Status == SignalStatus.Pending && now - sig.CreatedUtc > TimeSpan.FromMinutes(20))) && marketCandles.Count > 0
                    && MemberTools.ProgressNote(sig, marketCandles[^1].Close) is { } note)
                {
                    if (note == "entry") sig.NearEntryNoted = true;
                    else if (note == "tp1") sig.NearTp1Noted = true;
                    else sig.NearTp3Noted = true;
                    store.Update(sig);
                    await subscribers.SendProgressNoteAsync(sig, note, ct);
                }
                if (!changed) continue;
                store.Update(sig);
                if (TelegramNotifier.DescribeChange(oldStatus, oldTp, sig) is { } text)
                {
                    await telegram.SendUpdateAsync(sig, text, ct, sig.IsOpen ? null : ReportService.Badge(store.GetAll(), now));
                    if (await subscribers.BroadcastUpdateAsync(sig, oldStatus, oldTp, ct)) store.Update(sig); // refund recorded
                    await AutoTradeAsync(() => autoTrader.OnUpdateAsync(sig, ct));
                }
            }

            // Phase 65: about 30 minutes before high-impact USD news, the AI analysis (in the background: web search takes a while).
            if (ai.Enabled && !provider.IsDemo)
                foreach (var e in events.Where(e => NewsFilter.IsHighImpactUsd(e) && e.TimeUtc > now.AddMinutes(16) && e.TimeUtc <= now.AddMinutes(46)))
                {
                    if (!_aiNewsDone.Add($"{e.TimeUtc:O}|{e.Title}")) continue;
                    var ev = e;
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            if (await ai.AnalyzeNewsAsync(ev, ct) is { } analysis) await subscribers.SendAiNewsAsync(analysis, ct);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "AI news analysis failed"); }
                    }, ct);
                    break; // one event at a time (events at the same minute get one analysis)
                }

            // Reminder before high-impact USD news (the check runs every 15 minutes, so the window is 16).
            foreach (var e in events.Where(e => NewsFilter.IsHighImpactUsd(e) && e.TimeUtc > now && e.TimeUtc <= now.AddMinutes(16)))
            {
                if (!_newsReminded.Add($"{e.TimeUtc:O}|{e.Title}")) continue;
                var open = store.GetOpen().Count > 0;
                await telegram.SendTextAsync(
                    $"⏰ <b>خبر مهم دالر تا {(int)Math.Ceiling((e.TimeUtc - now).TotalMinutes)} دقیقه دیگر</b>\n" +
                    $"📰 {System.Net.WebUtility.HtmlEncode(e.Title)} — {botSettings.Time(e.TimeUtc)} ({botSettings.Label})\n" +
                    (e.Forecast is not null ? $"پیش‌بینی: {System.Net.WebUtility.HtmlEncode(e.Forecast)} | قبلی: {System.Net.WebUtility.HtmlEncode(e.Previous ?? "—")}\n" : "") +
                    $"از {botSettings.Time(e.TimeUtc.AddMinutes(-settings.NewsBlackoutBeforeMinutes))} تا {botSettings.Time(e.TimeUtc.AddMinutes(settings.NewsBlackoutAfterMinutes))} سیگنال جدید داده نمی‌شود." +
                    (open ? "\n⚠️ یک معاملهٔ باز دارید — قیمت ممکن است تند حرکت کند. حد ضرر را چک کنید." : ""), ct);
                await subscribers.WarnOpenTradesAsync(store.GetOpen(), e.Title, (int)Math.Ceiling((e.TimeUtc - now).TotalMinutes), ct);
                await AutoTradeAsync(() => autoTrader.ProtectBeforeNewsAsync(store.GetOpen(), e.Title, ct)); // Phase 46
            }
            _newsReminded.RemoveWhere(k => DateTime.Parse(k.Split('|')[0], null, System.Globalization.DateTimeStyles.RoundtripKind) < now.AddHours(-2));

            var risk = reports.Risk(now);
            var day = botSettings.Date(now);
            // Phase 166: news scenarios an hour before an important USD release, and gold's reaction 15 minutes after.
            foreach (var release in NewsScenario.Releases(events))
            {
                var until = (release.Key - now).TotalMinutes;
                var key = day + ":news:" + release.Key.ToString("O");
                if (until is > 0 and <= 60 && _sentToday.Add(key + ":before"))
                    await telegram.SendTextAsync(NewsScenario.BeforeText(release, candles, settings, botSettings.Time), ct);
                else if (until is <= -15 and > -60 && _sentToday.Add(key + ":after") && NewsScenario.AfterText(release, candles, botSettings.Time) is { } after)
                    await telegram.SendTextAsync(after, ct);
            }
            if (risk.DailyWarning && risk.CanTrade && _sentToday.Add(day + ":warn"))
                await telegram.SendTextAsync(
                    $"⚠️ <b>هشدار ریسک</b>\n{ReportService.M(risk.DailyUsed)} از حد ضرر روزانهٔ {ReportService.M(risk.DailyLimit)} استفاده شده. امروز محتاط باشید.", ct);

            var result = SignalEngine.Evaluate(candles, now, settings, blackout, provider.IsDemo);
            await TrySendSignalAsync(MainSymbol, result.Signal, candles, risk, day, now, ct);
            foreach (var (symbol, other) in markets.Where(m => !m.Key.Equals(MainSymbol, StringComparison.OrdinalIgnoreCase)))
            {
                if (IsStale(other, now, MarketClock.IsAlwaysOpen(symbol))) continue;
                var otherResult = SignalEngine.Evaluate(other, now, settings, blackout, provider.IsDemo, symbol);
                lock (state.OtherResults) state.OtherResults[symbol] = otherResult;
                await TrySendSignalAsync(symbol, otherResult.Signal, other, reports.Risk(now), day, now, ct);
            }

            await marketShadow.RunAsync(now, blackout, ct); // BTC…: recorded only, never sent
            await AutoTradeAsync(() => autoTrader.RefreshPropDayAsync(now, ct)); // prop daily-loss start balance
            await AutoTradeAsync(() => autoTrader.CheckConnectionsAsync(now, ct)); // tell users when MT5 is offline

            if (botSettings.TryClaimDailyReport(now))
            {
                await telegram.SendTextAsync(reports.DailyReport(now) + subscribers.AdminDigest(now, ai.UsageToday()), ct);
                if (botSettings.ToLocal(now).DayOfWeek == DayOfWeek.Friday) await SendWeeklyReportAsync(now, ct, markets);
            }
            _sentToday.RemoveWhere(k => !k.StartsWith(day));

            state.Candles = candles;
            state.Overview = SmcOverview.Build(candles, now, settings.SwingStrength, settings.ProtectedStructure);
            state.Result = result;
            state.Blackout = blackout;
            state.LastRunUtc = now;
            state.LastError = null;
            state.Risk = reports.Risk(now);
            await PingHealthAsync(ct); // Phase 49: "I am alive" for the outside monitor

            // After the state is fresh: win-back messages and the VIP morning summary (never stop the loop).
            // Phase 47: Monday morning, the weekly sales report for the admin.
            if (!provider.IsDemo && botSettings.TryClaimSalesReport(now)) await telegram.SendTextAsync(subscribers.SalesWeekText(now), ct);

            // Once a month (first run of a new month, on weekends too): the walk-forward check of the minimum score.
            if (!provider.IsDemo && botSettings.TryClaimWalkForward(now)) walkForward.Start();

            // Phase 58: on the 1st of the month, last month's results picture in the public channel.
            if (!provider.IsDemo && telegram.HasChannel && subscribers.SalesEnabledMonthly && botSettings.TryClaimMonthlyPost(now))
            {
                try
                {
                    if (ReportService.MonthReport(store.GetAll(), now, TelegramNotifier.BotLink(await telegram.BotUsernameAsync(ct))) is { } month)
                        await telegram.SendChannelPhotoAsync(ChartImage.RenderEquity(month.Points, null, month.StartUtc), month.Caption, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Could not post the monthly picture"); }
            }

            // Phase 68: Sunday evening, the AI's outlook for the week ahead goes to VIP members.
            if (ai.Enabled && !provider.IsDemo && botSettings.TryClaimWeeklyOutlook(now))
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        if (await ai.WeeklyOutlookAsync(ct) is { } outlook) await subscribers.SendWeeklyOutlookAsync(outlook, ct);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "AI weekly outlook failed"); }
                }, ct);
            }

            dailyDone = true;
            try { await subscribers.SendDailyMessagesAsync(now, events, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Daily user messages failed"); }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Analysis run failed");
            state.LastError = ex.Message;
            try { await CheckHealthAsync(DateTime.UtcNow, ex.Message, ct); }
            catch (Exception inner) when (inner is not OperationCanceledException) { log.LogWarning(inner, "Health alert failed"); }
            // Phase 142: no prices must not stop reports, goal notes and update notes for members.
            if (!dailyDone)
            {
                try { await subscribers.SendDailyMessagesAsync(DateTime.UtcNow, news.Events, ct); }
                catch (Exception inner) when (inner is not OperationCanceledException) { log.LogWarning(inner, "Daily user messages failed"); }
            }
        }
        finally
        {
            _runGate.Release();
        }
    }

    private string MainSymbol => options.Value.Symbol;

    /// <summary>The market a signal belongs to: its own symbol, or gold for anything that is not another configured market.</summary>
    private string MarketOf(Signal s) =>
        LiveExtra.FirstOrDefault(x => x.Equals(s.Symbol, StringComparison.OrdinalIgnoreCase)) ?? MainSymbol;

    /// <summary>Other live markets: ExtraSymbols from the settings plus the ones turned live in Telegram.</summary>
    private List<string> LiveExtra => options.Value.ExtraSymbols.Concat(botSettings.LiveMarkets)
        .Where(s => !s.Equals(MainSymbol, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Units per lot: gold from the risk settings (usually 100 oz), silver 5000 oz, BTC 1 coin.</summary>
    private double ContractSize(Signal s) =>
        s.Symbol.StartsWith("XAG", StringComparison.OrdinalIgnoreCase) || SubscriberBot.IsCrypto(s)
            ? SubscriberBot.ContractSize(s) : botSettings.Risk.ContractSize;

    /// <summary>
    /// Sends a new setup of one market, unless that market already has MaxOpenPerMarket open signals
    /// or the prop rules say stop. The risk rules count open trades of all markets together.
    /// </summary>
    private async Task TrySendSignalAsync(string symbol, Signal? signal, IReadOnlyList<Candle> candles, RiskStatus risk, string day,
        DateTime now, CancellationToken ct)
    {
        if (signal is null) return;
        // Phase 163: up to MaxOpenPerMarket open signals per market (was one), never two in the same direction from one setup.
        var openHere = store.GetOpen().Where(s => MarketOf(s).Equals(symbol, StringComparison.OrdinalIgnoreCase)).ToList();
        if (openHere.Count >= Math.Max(1, options.Value.Signals.MaxOpenPerMarket) ||
            openHere.Any(s => s.SetupKey.EndsWith(signal.SetupKey, StringComparison.Ordinal))) return;
        if (botSettings.SignalsPaused)
        {
            // Phase 100: paused by the admin — tell the admin once a day that a setup was skipped.
            if (_sentToday.Add(day + ":paused:" + symbol))
                await telegram.SendTextAsync($"⏸ ستاپ {SignalTexts.DisplayMarket(signal)} پیدا شد ولی فرستاده نشد: سیگنال‌ها متوقف است. ادامه: 📊 → «⏸ توقف / ادامهٔ سیگنال‌ها».", ct);
            return;
        }
        signal.Symbol = symbol;
        if (!symbol.Equals(MainSymbol, StringComparison.OrdinalIgnoreCase))
            signal.SetupKey = symbol + ":" + signal.SetupKey; // gold keys stay as they were
        if (botSettings.BlockedGroups is { Count: > 0 } blockedGroups && WeakSetups.IsBlocked(signal, blockedGroups))
        {
            // Phase 39: the admin blocked this session / weekday after the weak-setup check.
            if (_sentToday.Add(day + ":weak:" + signal.SetupKey))
                await telegram.SendTextAsync($"🧹 ستاپ {SignalTexts.DisplayMarket(signal)} پیدا شد ولی فرستاده نشد: گروه بسته‌شده ({string.Join("، ", WeakSetups.Keys(signal).Where(blockedGroups.Contains).Select(WeakSetups.Label))}). باز کردن: 📊 → «🧹 ستاپ‌های ضعیف».", ct);
            return;
        }
        if (!risk.CanTrade)
        {
            // Setup found but the prop rules say stop: tell the trader once a day.
            if (_sentToday.Add(day + ":block:" + risk.BlockReason))
                await telegram.SendTextAsync(
                    "⛔ <b>سیگنال داده نشد</b>\n" + ReportService.BlockDari.GetValueOrDefault(risk.BlockReason!, risk.BlockReason!) +
                    "\nبرای جزئیات: /risk", ct);
            return;
        }
        signal.RiskMoney = risk.NextRiskMoney;
        signal.Lots = RiskRules.Lots(risk.NextRiskMoney, signal.Entry, signal.StopLoss, ContractSize(signal));
        signal.Equity = risk.Equity;
        signal.ContractSize = ContractSize(signal);
        if (!store.TryInsert(signal)) return;
        log.LogInformation("New {Symbol} {Side} {Type} signal #{Id} at {Entry} (score {Score})",
            symbol, signal.Side, signal.OrderType, signal.Entry, signal.Score, signal.Id);
        var settings = options.Value.Signals;
        byte[] png = [];
        try
        {
            var overview = SmcOverview.Build(candles, now, settings.SwingStrength, settings.ProtectedStructure);
            png = ChartImage.Render(candles, signal, overview);
            await telegram.SendPhotoAsync(png, $"{SignalTexts.DisplayMarket(signal)} {(signal.Side == Side.Buy ? "BUY" : "SELL")} #{signal.Id}", ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Could not draw the signal chart");
        }
        await telegram.SendNewSignalAsync(signal, ct);
        signal.SentTo = await subscribers.BroadcastSignalAsync(signal, png, ct);
        if (signal.SentTo.Count > 0) store.Update(signal);
        await AutoTradeAsync(() => autoTrader.OnNewSignalAsync(signal, ct));
    }

    /// <summary>Auto trading (MetaApi) must never stop the signal loop.</summary>
    private async Task AutoTradeAsync(Func<Task> work)
    {
        try { await work(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Auto trade step failed"); }
    }

    /// <summary>Phase 49: opens HealthPingUrl (https only). A failure is only logged.</summary>
    private async Task PingHealthAsync(CancellationToken ct)
    {
        var url = options.Value.HealthPingUrl;
        if (string.IsNullOrWhiteSpace(url) || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            using var http = services.GetRequiredService<IHttpClientFactory>().CreateClient("telegram");
            using var res = await http.GetAsync(url, ct);
            if (!res.IsSuccessStatusCode) log.LogWarning("Health ping answered {Status}", (int)res.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { log.LogInformation("Health ping failed: {Message}", ex.Message); }
    }

    /// <summary>Phase 36: tells the admin when prices switch to the backup source and back.</summary>
    private async Task SendPriceNoticesAsync(CancellationToken ct)
    {
        if (services.GetService<FallbackCandleProvider>() is not { } fallback) return;
        foreach (var notice in fallback.TakeNotices()) await telegram.SendTextAsync(notice, ct);
    }

    /// <summary>Weekly text report plus the live equity picture, to your own chat only.</summary>
    public async Task SendWeeklyReportAsync(DateTime nowUtc, CancellationToken ct, IReadOnlyDictionary<string, IReadOnlyList<Candle>>? markets = null)
    {
        await telegram.SendTextAsync(reports.WeeklyReport(nowUtc), ct);
        // Phase 162: fresh backtest each week; its result (with the 🩺 health line) is sent when it finishes.
        reports.StartWeeklyBacktest();
        if (telegram.HasChannel && reports.PublicWeekText(nowUtc, TelegramNotifier.BotLink(await telegram.BotUsernameAsync(ct))) is { } post)
            await telegram.SendChannelAsync(post, ct);
        // Phase 34: the week's best signal with its chart, for the channel (only when it won; never invented).
        if (telegram.WeeklyBestOn && reports.BestOfWeek(nowUtc) is { } best)
        {
            try
            {
                var symbol = string.IsNullOrEmpty(best.Symbol) ? MainSymbol : best.Symbol;
                var history = markets is not null && markets.TryGetValue(symbol, out var m) ? m : symbol == MainSymbol ? state.Candles : null;
                if (history is { Count: > 0 })
                {
                    var upTo = (best.ClosedUtc ?? nowUtc).AddHours(2);
                    var slice = history.Where(c => c.TimeUtc <= upTo).ToList();
                    var settings = options.Value.Signals;
                    var png = ChartImage.Render(slice, best, SmcOverview.Build(slice, upTo, settings.SwingStrength, settings.ProtectedStructure));
                    await telegram.SendChannelPhotoAsync(png, ReportService.BestCaption(best, TelegramNotifier.BotLink(await telegram.BotUsernameAsync(ct))), ct);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Could not post the best signal of the week"); }
        }
        try
        {
            var score = reports.Score();
            var png = ChartImage.RenderEquity(reports.EquityCurve(), score.BacktestAverageR, score.SinceUtc);
            await telegram.SendPrivatePhotoAsync(png, "XAUUSD live equity (R)", ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Could not draw the equity picture");
        }
    }

    /// <summary>
    /// True when the newest candle is more than an hour old although the market has been open for the last
    /// hour (the provider stopped sending prices, the API key ran out, …).
    /// </summary>
    public static bool IsStale(IReadOnlyList<Candle> candles, DateTime nowUtc, bool allWeek = false) =>
        (allWeek || (MarketClock.IsMarketOpen(nowUtc) && MarketClock.IsMarketOpen(nowUtc.AddHours(-1)))) &&
        (candles.Count == 0 || nowUtc - candles[^1].TimeUtc > TimeSpan.FromMinutes(60));

    /// <summary>
    /// Tells you on Telegram when prices fail 3 runs in a row (45 minutes) while the market is open, and again
    /// when they come back, so a silent bot is never mistaken for "no setups". problem = null means the run was fine.
    /// </summary>
    private async Task CheckHealthAsync(DateTime nowUtc, string? problem, CancellationToken ct)
    {
        if (problem is null || !MarketClock.IsMarketOpen(nowUtc))
        {
            if (problem is null && _healthAlerted)
            {
                _healthAlerted = false;
                await telegram.SendTextAsync("✅ <b>قیمت‌ها دوباره می‌رسند.</b> ربات دوباره کار می‌کند.", ct);
            }
            _badRuns = 0;
            return;
        }
        _badRuns++;
        log.LogWarning("No fresh prices ({Problem}), run {Count} in a row", problem, _badRuns);
        if (_badRuns < 3 || _healthAlerted) return;
        _healthAlerted = true;
        var reason = problem == "STALE" ? "قیمت تازه از سرویس قیمت نیامده" : System.Net.WebUtility.HtmlEncode(problem.Length > 200 ? problem[..200] : problem);
        await telegram.SendTextAsync(
            "🚨 <b>ربات قیمت تازه نمی‌گیرد</b>\n" +
            $"از حدود ۴۵ دقیقه پیش: {reason}\n" +
            "تا وقتی این درست نشود، سیگنال جدید و دنبال کردن TP/SL کار نمی‌کند. کلید Twelve Data و اینترنت سرور را چک کنید.", ct);
    }
}
