using System.Globalization;
using System.Text.Json.Nodes;
using GoldSignal.Core;
using Microsoft.Extensions.Options;
using static GoldSignal.Web.Services.SignalTexts;

namespace GoldSignal.Web.Services;

/// <summary>
/// Places every new signal on the connected MT5 accounts (MetaApi) and follows it: moves the stop like the bot,
/// cancels limit orders the bot cancels, closes what is left when the bot closes. Subscribers only auto-trade
/// signals they received (so their balance and VIP rules apply); the admin trades every real signal.
/// </summary>
public sealed class AutoTrader(
    AutoTradeStore accounts,
    MetaApiClient api,
    TelegramNotifier tg,
    SubscriberStore subs,
    IOptions<AppOptions> options,
    ILogger<AutoTrader> log)
{
    private long AdminId => long.TryParse(options.Value.TelegramChatId, out var id) ? id : 0;
    public bool IsAdmin(long chatId) => chatId == AdminId;
    public string Lang(long chatId) => subs.Get(chatId)?.Lang ?? "fa";

    /// <summary>May this chat use auto trading? The admin always; subscribers as set in the sales settings.</summary>
    public bool Allowed(long chatId) => IsAdmin(chatId) || subs.Sales.AutoTrade switch
    {
        "all" => true,
        "vip" => subs.Get(chatId) is { } u && (u.IsVip(DateTime.UtcNow) || u.Unlimited),
        _ => false,
    };

    public static string Tag(long signalId, int part) => $"GS{signalId}p{part}";
    private static bool IsTagOf(string comment, long signalId) => comment.StartsWith($"GS{signalId}p", StringComparison.Ordinal);

    public async Task OnNewSignalAsync(Signal s, CancellationToken ct)
    {
        if (!api.IsConfigured || s.IsDemo) return;
        foreach (var a in accounts.All().Where(a => a.CanTrade))
        {
            if (!IsAdmin(a.ChatId) && (!s.SentTo.Contains(a.ChatId) || !Allowed(a.ChatId))) continue;
            string text;
            try { text = await PlaceAsync(a, s, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "Auto trade failed for {Chat}", a.ChatId);
                text = L(Lang(a.ChatId), $"🤖 ترید خودکار #{s.Id}: خطا — {ex.Message}", $"🤖 Auto trade #{s.Id}: error — {ex.Message}");
            }
            await tg.SendToAsync(a.ChatId, text, ct);
        }
    }

    private async Task<string> PlaceAsync(AutoAccount a, Signal s, CancellationToken ct)
    {
        var lang = Lang(a.ChatId);
        var symbol = a.SymbolFor(Market(s));
        var info = await api.AccountInfoAsync(a.MetaApiId, ct);
        if (info is null) return L(lang, "🤖 ترید خودکار: حساب MT5 جواب نداد؛ این سیگنال باز نشد.", "🤖 Auto trade: your MT5 account did not answer; this signal was not opened.");
        if (info.IsReal && !a.RealConfirmed) return L(lang, "🤖 حساب واقعی است و تأیید نشده؛ باز نشد.", "🤖 This is a real account and was not confirmed; not opened.");
        var spec = await api.SpecAsync(a.MetaApiId, symbol, ct);
        var price = await api.PriceAsync(a.MetaApiId, symbol, ct);
        if (spec is null || price is null)
            return L(lang, $"🤖 نماد <code>{symbol}</code> در بروکر شما پیدا نشد. در «🤖 ترید خودکار» نام نماد را درست کنید.",
                           $"🤖 Symbol <code>{symbol}</code> was not found at your broker. Fix the symbol name in «🤖 Auto trade».");

        var riskPct = a.RiskPercent;
        if (PropOf(a) is { } rules)
        {
            // Prop challenge: lower risk, and no trade when its loss could come close to the daily or max limit.
            riskPct = PropGuard.SafeRisk(rules, a.RiskPercent);
            var (initial, dayStart) = PropBalances(a, info, DateTime.UtcNow);
            var check = PropGuard.CheckMoney(rules, initial, dayStart, info.Equity, initial * riskPct / 100);
            if (!check.Ok)
                return L(lang, $"🤖🏦 #{s.Id} باز نشد: ", $"🤖🏦 #{s.Id} not opened: ") + PropBot.Reason(check.Reason, lang) +
                       L(lang, $"\n(امروز {check.TodayPct:+0.##;-0.##;0}٪، از شروع {check.TotalPct:+0.##;-0.##;0}٪)",
                               $"\n(today {check.TodayPct:+0.##;-0.##;0}%, since start {check.TotalPct:+0.##;-0.##;0}%)");
        }
        var risk = info.Equity * riskPct / 100;
        var parts = AutoTradeMath.Split(risk, s.Entry, s.StopLoss, spec, price.LossTickValue);
        if (parts.Count == 0)
            return L(lang, $"🤖 #{s.Id} باز نشد: کوچک‌ترین لات بیشتر از {riskPct}٪ ریسک دارد.", $"🤖 #{s.Id} not opened: the smallest lot risks more than {riskPct}%.");

        var buy = s.Side == Side.Buy;
        var now = buy ? price.Ask : price.Bid;
        var r = Math.Abs(s.Entry - s.StopLoss);
        // A limit order is only valid on the right side of the price; if price is already through it, enter at
        // market when still close to the entry, else skip (too late).
        var useLimit = s.OrderType == OrderType.Limit && s.Status == SignalStatus.Pending && (buy ? now > s.Entry : now < s.Entry);
        if (!useLimit && r > 0 && Math.Abs(now - s.Entry) / r > 0.3)
            return L(lang, $"🤖 #{s.Id} باز نشد: قیمت از ورود دور شده.", $"🤖 #{s.Id} not opened: price has moved away from the entry.");

        string F(double v) => Math.Round(v, spec.Digits).ToString(CultureInfo.InvariantCulture);
        double[] tps = [s.Tp1, s.Tp2, s.Tp3];
        var record = new AutoTradeRecord { SignalId = s.Id, Symbol = symbol, TimeUtc = DateTime.UtcNow };
        var errors = new List<string>();
        foreach (var (volume, tp) in parts)
        {
            var trade = new JsonObject
            {
                ["actionType"] = useLimit ? (buy ? "ORDER_TYPE_BUY_LIMIT" : "ORDER_TYPE_SELL_LIMIT") : (buy ? "ORDER_TYPE_BUY" : "ORDER_TYPE_SELL"),
                ["symbol"] = symbol,
                ["volume"] = volume,
                ["stopLoss"] = double.Parse(F(s.StopLoss), CultureInfo.InvariantCulture),
                ["takeProfit"] = double.Parse(F(tps[tp]), CultureInfo.InvariantCulture),
                ["comment"] = Tag(s.Id, tp + 1),
            };
            if (useLimit)
            {
                trade["openPrice"] = double.Parse(F(s.Entry), CultureInfo.InvariantCulture);
                trade["expiration"] = new JsonObject { ["type"] = "ORDER_TIME_GTC" };
            }
            var res = await api.TradeAsync(a.MetaApiId, trade, ct);
            if (res.Ok)
            {
                record.Volume += volume;
                if (res.OrderId is not null) record.OrderIds.Add(res.OrderId);
            }
            else errors.Add($"{res.Code} {res.Message}".Trim());
        }
        record.Result = errors.Count == 0 ? "ok" : string.Join("; ", errors);
        accounts.Change(a.ChatId, x => x.Trades.Add(record));
        log.LogInformation("Auto trade #{Id} for {Chat}: {Volume} lots, {Errors} errors", s.Id, a.ChatId, record.Volume, errors.Count);

        var kind = useLimit ? L(lang, "لیمیت", "limit") : L(lang, "مارکت", "market");
        var head = record.Volume > 0
            ? L(lang, $"🤖 <b>ترید خودکار #{s.Id}</b>: {record.Volume.ToString("0.##", CultureInfo.InvariantCulture)} لات {symbol} ({kind}، {parts.Count - errors.Count}/{parts.Count} بخش)، ریسک حدود {risk:0.##} {info.Currency}",
                          $"🤖 <b>Auto trade #{s.Id}</b>: {record.Volume.ToString("0.##", CultureInfo.InvariantCulture)} lots {symbol} ({kind}, {parts.Count - errors.Count}/{parts.Count} parts), risk about {risk:0.##} {info.Currency}")
            : L(lang, $"🤖 ترید خودکار #{s.Id} باز نشد.", $"🤖 Auto trade #{s.Id} was not opened.");
        return errors.Count == 0 ? head : head + "\n⚠️ " + System.Net.WebUtility.HtmlEncode(string.Join("\n", errors));
    }

    private PropRules? PropOf(AutoAccount a) => subs.Get(a.ChatId)?.Prop ?? a.Prop;

    /// <summary>
    /// The challenge's starting balance (taken when prop mode is first used on this account) and the balance at the
    /// start of the prop day (the higher of balance and equity, read once after midnight Central European time).
    /// </summary>
    private (double Initial, double DayStart) PropBalances(AutoAccount a, MetaApiAccountInfo info, DateTime nowUtc)
    {
        var day = PropGuard.PropDay(nowUtc);
        if (a.PropInitialBalance > 0 && a.PropDay == day) return (a.PropInitialBalance, a.PropDayStartBalance);
        var after = accounts.Change(a.ChatId, x =>
        {
            if (x.PropInitialBalance <= 0) x.PropInitialBalance = info.Balance;
            if (x.PropDay != day) { x.PropDay = day; x.PropDayStartBalance = Math.Max(info.Balance, info.Equity); }
        })!;
        return (after.PropInitialBalance, after.PropDayStartBalance);
    }

    /// <summary>Once a day, right after midnight in Europe: remember each prop account's balance for the daily limit.</summary>
    public async Task RefreshPropDayAsync(DateTime nowUtc, CancellationToken ct)
    {
        if (!api.IsConfigured) return;
        var day = PropGuard.PropDay(nowUtc);
        foreach (var a in accounts.All().Where(a => a.State == "ready" && a.PropDay != day && PropOf(a) is not null))
            if (await api.AccountInfoAsync(a.MetaApiId, ct) is { } info) PropBalances(a, info, nowUtc);
    }

    /// <summary>
    /// Every run while the market is open: is each connected account still online at its broker? After 2 bad checks
    /// in a row (30 minutes) the owner is told once, with what to do; when it comes back they are told too.
    /// An account MetaApi has undeployed is deployed again.
    /// </summary>
    public async Task CheckConnectionsAsync(DateTime nowUtc, CancellationToken ct)
    {
        if (!api.IsConfigured || !MarketClock.IsMarketOpen(nowUtc)) return; // brokers are often offline at the weekend
        foreach (var a in accounts.All().Where(a => a.State == "ready" && a.Enabled))
        {
            var (state, connection) = await api.GetAccountAsync(a.MetaApiId, ct);
            if (state is null) continue; // MetaApi itself did not answer: try again next run
            if (state == "UNDEPLOYED") await api.DeployAsync(a.MetaApiId, ct);
            var lang = Lang(a.ChatId);
            var alert = ConnectionStep(a, state == "DEPLOYED" && connection == "CONNECTED");
            accounts.Change(a.ChatId, x => { x.BadChecks = a.BadChecks; x.ConnectionAlerted = a.ConnectionAlerted; });
            if (alert is null) continue;
            await tg.SendToAsync(a.ChatId, alert switch
            {
                "down" => L(lang,
                    $"🔌⚠️ <b>حساب MT5 شما ({a.Login}) به بروکر وصل نیست.</b>\nتا وصل نشود، ترید خودکار سیگنال‌ها را باز نمی‌کند و حد ضرر را جابه‌جا نمی‌کند.\n" +
                    (connection == "DISCONNECTED_FROM_BROKER" ? "شاید رمز MT5 عوض شده یا سرور بروکر مشکل دارد. اگر رمز را عوض کرده‌اید: «🤖 ترید خودکار» → «🔌 قطع اتصال» و دوباره وصل کنید." : "دوباره امتحان می‌شود؛ اگر ادامه داشت، «🔌 قطع اتصال» و اتصال دوباره.") +
                    "\n\n❗ پوزیشن‌های باز را خودتان در MT5 چک کنید.",
                    $"🔌⚠️ <b>Your MT5 account ({a.Login}) is not connected to the broker.</b>\nUntil it is, auto trade will not open signals or move stops.\n" +
                    (connection == "DISCONNECTED_FROM_BROKER" ? "Maybe the MT5 password changed or the broker's server has a problem. If you changed the password: «🤖 Auto trade» → «🔌 Disconnect» and connect again." : "It is retried; if it goes on, «🔌 Disconnect» and connect again.") +
                    "\n\n❗ Check your open positions yourself in MT5."),
                _ => L(lang, $"✅🔌 حساب MT5 شما ({a.Login}) دوباره وصل است. ترید خودکار ادامه دارد.", $"✅🔌 Your MT5 account ({a.Login}) is connected again. Auto trade goes on."),
            }, ct);
        }
    }

    /// <summary>Updates the bad-check count; returns "down" or "up" when the owner must be told, else null.</summary>
    public static string? ConnectionStep(AutoAccount a, bool connected)
    {
        if (connected)
        {
            var wasDown = a.ConnectionAlerted;
            a.BadChecks = 0;
            a.ConnectionAlerted = false;
            return wasDown ? "up" : null;
        }
        a.BadChecks++;
        if (a.BadChecks < 2 || a.ConnectionAlerted) return null;
        a.ConnectionAlerted = true;
        return "down";
    }

    /// <summary>Follows a signal's change on every account that traded it.</summary>
    public async Task OnUpdateAsync(Signal s, CancellationToken ct)
    {
        if (!api.IsConfigured) return;
        foreach (var a in accounts.All().Where(a => a.State == "ready" && a.Trades.Any(t => t.SignalId == s.Id && t.Volume > 0)))
        {
            try { await FollowAsync(a, s, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Auto trade follow-up failed for {Chat}", a.ChatId); }
        }
    }

    /// <summary>
    /// Phase 46, the pure rule: before news, a position that is in profit by at least a quarter of the signal's risk
    /// gets its stop moved to its own entry price (never loosened). Returns the new stop, or null to leave it.
    /// </summary>
    public static double? NewsStop(MetaApiPosition p, double signalRisk)
    {
        if (p.OpenPrice <= 0 || p.CurrentPrice <= 0 || signalRisk <= 0) return null;
        var profit = p.Buy ? p.CurrentPrice - p.OpenPrice : p.OpenPrice - p.CurrentPrice;
        if (profit < signalRisk * 0.25) return null;
        var already = p.StopLoss > 0 && (p.Buy ? p.StopLoss >= p.OpenPrice - 1e-6 : p.StopLoss <= p.OpenPrice + 1e-6);
        return already ? null : p.OpenPrice;
    }

    /// <summary>Phase 46: called ~15 minutes before big USD news for the open signals; tells the owner what was done.</summary>
    public async Task ProtectBeforeNewsAsync(IEnumerable<Signal> open, string newsTitle, CancellationToken ct)
    {
        if (!api.IsConfigured) return;
        var active = open.Where(s => s.Status == SignalStatus.Active && !s.IsDemo).ToList();
        if (active.Count == 0) return;
        foreach (var a in accounts.All().Where(a => a.State == "ready" && a.NewsProtect))
        {
            try
            {
                var mine = active.Where(s => a.Trades.Any(t => t.SignalId == s.Id && t.Volume > 0)).ToList();
                if (mine.Count == 0) continue;
                var moved = 0;
                var positions = await api.PositionsAsync(a.MetaApiId, ct);
                foreach (var s in mine)
                    foreach (var p in positions.Where(p => IsTagOf(p.Comment, s.Id)))
                    {
                        if (NewsStop(p, Math.Abs(s.Entry - s.StopLoss)) is not { } stop) continue;
                        var res = await api.TradeAsync(a.MetaApiId, new JsonObject
                        {
                            ["actionType"] = "POSITION_MODIFY", ["positionId"] = p.Id, ["stopLoss"] = stop, ["takeProfit"] = p.TakeProfit,
                        }, ct);
                        if (res.Ok) moved++;
                        else log.LogWarning("News protection: could not move the stop of {Position} for {Chat}: {Code}", p.Id, a.ChatId, res.Code);
                    }
                if (moved > 0)
                    await tg.SendToAsync(a.ChatId, L(Lang(a.ChatId),
                        $"🛡 قبل از خبر «{System.Net.WebUtility.HtmlEncode(newsTitle)}»: حد ضرر {moved} پوزیشن در سود به نقطهٔ ورود برده شد (دیگر ضرر نمی‌کند).",
                        $"🛡 Before the news «{System.Net.WebUtility.HtmlEncode(newsTitle)}»: the stop of {moved} position(s) in profit was moved to entry (no loss possible now)."), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "News protection failed for {Chat}", a.ChatId); }
        }
    }

    private async Task FollowAsync(AutoAccount a, Signal s, CancellationToken ct)
    {
        var lang = Lang(a.ChatId);
        var record = a.Trades.Last(t => t.SignalId == s.Id);
        if (s.Status is SignalStatus.Expired or SignalStatus.Cancelled or SignalStatus.Closed)
        {
            var cancelled = 0;
            var orders = await api.OrdersAsync(a.MetaApiId, ct);
            foreach (var id in orders.Where(o => IsTagOf(o.Comment, s.Id)).Select(o => o.Id).Union(record.OrderIds).Distinct())
                if ((await api.TradeAsync(a.MetaApiId, new JsonObject { ["actionType"] = "ORDER_CANCEL", ["orderId"] = id }, ct)).Ok) cancelled++;
            var closed = 0;
            if (s.Status == SignalStatus.Closed)
                foreach (var p in (await api.PositionsAsync(a.MetaApiId, ct)).Where(p => IsTagOf(p.Comment, s.Id)))
                    if ((await api.TradeAsync(a.MetaApiId, new JsonObject { ["actionType"] = "POSITION_CLOSE_ID", ["positionId"] = p.Id }, ct)).Ok) closed++;
            if (closed > 0 || cancelled > 0)
                await tg.SendToAsync(a.ChatId, L(lang,
                    $"🤖 #{s.Id}: {(closed > 0 ? $"{closed} پوزیشن بسته شد" : "")}{(closed > 0 && cancelled > 0 ? "، " : "")}{(cancelled > 0 ? $"{cancelled} سفارش لغو شد" : "")} (مثل ربات).",
                    $"🤖 #{s.Id}: {(closed > 0 ? $"{closed} position(s) closed" : "")}{(closed > 0 && cancelled > 0 ? ", " : "")}{(cancelled > 0 ? $"{cancelled} order(s) cancelled" : "")} (like the bot)."), ct);
            return;
        }
        if (s.Status == SignalStatus.Active && s.TpHit > 0 && s.CurrentStop > 0)
        {
            var buy = s.Side == Side.Buy;
            foreach (var p in (await api.PositionsAsync(a.MetaApiId, ct)).Where(p => IsTagOf(p.Comment, s.Id)))
            {
                var better = buy ? (p.StopLoss == 0 || s.CurrentStop > p.StopLoss + 1e-6) : (p.StopLoss == 0 || s.CurrentStop < p.StopLoss - 1e-6);
                if (!better) continue;
                var res = await api.TradeAsync(a.MetaApiId, new JsonObject
                {
                    ["actionType"] = "POSITION_MODIFY", ["positionId"] = p.Id, ["stopLoss"] = s.CurrentStop, ["takeProfit"] = p.TakeProfit,
                }, ct);
                if (!res.Ok) log.LogWarning("Auto trade: could not move stop of #{Id} for {Chat}: {Code}", s.Id, a.ChatId, res.Code);
            }
        }
    }
}
