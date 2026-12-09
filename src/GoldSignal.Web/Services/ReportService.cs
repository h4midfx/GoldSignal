using System.Globalization;
using System.Net;
using System.Text;
using GoldSignal.Core;

namespace GoldSignal.Web.Services;

/// <summary>Builds the Dari texts for the risk status, the daily report and the backtest summary.</summary>
public sealed class ReportService(SignalStore store, BotSettings settings, NewsService news, BacktestService backtest, ShadowService shadow, Microsoft.Extensions.Options.IOptions<AppOptions> options)
{
    public static readonly IReadOnlyDictionary<string, string> BlockDari = new Dictionary<string, string>
    {
        ["LOSS_STREAK"] = "باخت‌های پشت سر هم امروز به حد رسید — بقیهٔ روز استراحت کنید",
        ["DAILY_LIMIT"] = "یک معاملهٔ دیگر از حد ضرر روزانه بیشتر می‌شود",
        ["MAX_DRAWDOWN"] = "یک معاملهٔ دیگر از حد ضرر کل حساب بیشتر می‌شود",
    };

    public sealed record LiveScore(DateTime SinceUtc, int Trades, int Wins, int Losses, double WinRate, double TotalR, double AverageR,
        double? BacktestWinRate, double? BacktestAverageR);

    /// <summary>Real results of the signals since the current settings went live, next to the backtest.</summary>
    public LiveScore Score()
    {
        var since = options.Value.StrategySince.ToUniversalTime();
        var closed = store.GetAll().Where(s => !s.IsDemo && s.CreatedUtc >= since && s.Status == SignalStatus.Closed && s.ResultR is not null).ToList();
        var wins = closed.Count(s => s.ResultR > 0);
        var total = closed.Sum(s => s.ResultR!.Value);
        var b = backtest.Result;
        return new LiveScore(since, closed.Count, wins, closed.Count(s => s.ResultR < 0),
            closed.Count > 0 ? Math.Round(100.0 * wins / closed.Count, 1) : 0, Math.Round(total, 2),
            closed.Count > 0 ? Math.Round(total / closed.Count, 2) : 0, b?.WinRate, b?.AverageR);
    }

    public string ScoreText()
    {
        var s = Score();
        var sb = new StringBuilder($"📊 <b>نتیجهٔ واقعی از {settings.Date(s.SinceUtc)}</b> (تنظیمات فعلی)\n");
        sb.AppendLine($"معامله: {s.Trades} | ✅ برد: {s.Wins} | ❌ باخت: {s.Losses}");
        sb.AppendLine($"🎯 درصد برد: {N(s.WinRate)}٪" + (s.BacktestWinRate is { } bw ? $" (بک‌تست: {N(bw)}٪)" : ""));
        sb.AppendLine($"💵 مجموع: {s.TotalR.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R | میانگین: {s.AverageR.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R" +
            (s.BacktestAverageR is { } ba ? $" (بک‌تست: {ba.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R)" : ""));
        sb.Append(s.Trades < 20
            ? "⏳ هنوز معاملهٔ کافی نیست؛ بعد از حدود ۲۰ معامله می‌شود قضاوت کرد."
            : s.AverageR > 0 ? "✅ تا حالا مثبت است." : "⚠️ تا حالا منفی است — با حساب اصلی معامله نکنید.");
        return sb.ToString();
    }

    /// <summary>Running total in R of every real closed signal since the current settings went live (the bot's results, for the public page).</summary>
    public IReadOnlyList<(DateTime TimeUtc, double TotalR)> PublicCurve()
    {
        var since = options.Value.StrategySince.ToUniversalTime();
        var total = 0.0;
        return store.GetAll()
            .Where(s => !s.IsDemo && s.CreatedUtc >= since && s.Status == SignalStatus.Closed && s.ResultR is not null && s.ClosedUtc is not null)
            .OrderBy(s => s.ClosedUtc)
            .Select(s => (s.ClosedUtc!.Value, Math.Round(total += s.ResultR!.Value, 2)))
            .ToList();
    }

    /// <summary>Running total in R of the counted, closed signals since the current settings went live, oldest first.</summary>
    public IReadOnlyList<(DateTime TimeUtc, double TotalR)> EquityCurve()
    {
        var since = options.Value.StrategySince.ToUniversalTime();
        var total = 0.0;
        return store.GetAll()
            .Where(s => RiskRules.Counts(s) && s.CreatedUtc >= since && s.Status == SignalStatus.Closed && s.ResultR is not null && s.ClosedUtc is not null)
            .OrderBy(s => s.ClosedUtc)
            .Select(s => (s.ClosedUtc!.Value, total += s.ResultR!.Value))
            .ToList();
    }

    /// <summary>Results of the last 7 days (Monday to Friday of this week when sent on Friday), plus the live scoreboard.</summary>
    public string WeeklyReport(DateTime nowUtc)
    {
        var from = settings.DayStartUtc(nowUtc).AddDays(-6);
        var week = store.GetAll().Where(s => !s.IsDemo && s.CreatedUtc >= from).ToList();
        var closed = week.Where(s => s.IsDoneForTrader).ToList();
        var counted = closed.Where(RiskRules.Counts).ToList();
        var rSum = counted.Sum(s => s.TradeR!.Value);
        var money = counted.Sum(RiskRules.PnlMoney);

        var sb = new StringBuilder($"🗓 <b>گزارش هفته</b> — {settings.Date(from)} تا {settings.Date(nowUtc)}\n\n");
        if (week.Count == 0) sb.AppendLine("این هفته سیگنالی نبود.");
        else
        {
            sb.AppendLine($"📈 سیگنال: {week.Count} (گرفتم: {week.Count(s => s.Taken == true)}، نگرفتم: {week.Count(s => s.Taken == false)})");
            sb.AppendLine($"✅ برد: {closed.Count(s => s.TradeR > 0)} | ❌ باخت: {closed.Count(s => s.TradeR < 0)} | ➖ سربه‌سر: {closed.Count(s => s.TradeR == 0)} | ⏳ باز: {week.Count(s => s.IsOpen && !s.IsDoneForTrader)}");
            sb.AppendLine($"💵 نتیجهٔ هفته: <b>{rSum.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R</b> ({Signed(money)})");
            if (counted.Count > 0)
            {
                var best = counted.MaxBy(s => s.TradeR)!;
                var worst = counted.MinBy(s => s.TradeR)!;
                sb.AppendLine($"🏆 بهترین: #{best.Id} {best.TradeR!.Value.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R | 📉 بدترین: #{worst.Id} {worst.TradeR!.Value.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R");
            }
        }
        // Phase 158: each market on its own (gold, BTC…), this week and the last 30 days
        if (MarketLines(counted) is { Length: > 0 } weekMarkets) sb.Append("\n📊 <b>هر بازار — این هفته</b>\n").Append(weekMarkets);
        var month = store.GetAll().Where(s => !s.IsDemo && s.CreatedUtc >= nowUtc.AddDays(-30) && s.IsDoneForTrader && RiskRules.Counts(s)).ToList();
        if (MarketLines(month) is { Length: > 0 } monthMarkets) sb.Append("\n📆 <b>هر بازار — ۳۰ روز گذشته</b>\n").Append(monthMarkets);
        var r = Risk(nowUtc);
        sb.AppendLine($"\n💰 حساب: <b>{M(r.Equity)}</b> (کل: {Signed(r.TotalPnl)})\n");
        sb.Append(ScoreText());
        return sb.ToString();
    }

    /// <summary>
    /// Phase 158: one line per market — trades, win rate, total R, best and worst. Empty when there is only gold
    /// (the totals above already say it all).
    /// </summary>
    public static string MarketLines(IReadOnlyList<Signal> counted)
    {
        var groups = counted.GroupBy(SignalTexts.DisplayMarket).OrderBy(g => g.Key == "XAUUSD" ? 0 : 1).ThenBy(g => g.Key).ToList();
        if (groups.Count == 0 || groups.All(g => g.Key == "XAUUSD")) return "";
        var sb = new StringBuilder();
        foreach (var g in groups)
        {
            var list = g.ToList();
            var wins = list.Count(s => s.TradeR > 0);
            var sum = list.Sum(s => s.TradeR!.Value);
            sb.AppendLine($"{(g.Key == "XAUUSD" ? "🟡" : "🪙")} {g.Key}: {list.Count} معامله، برد {100 * wins / list.Count}٪، " +
                          $"<b>{R(sum)}</b> (بهترین {R(list.Max(s => s.TradeR!.Value))}، بدترین {R(list.Min(s => s.TradeR!.Value))})");
        }
        return sb.ToString();
    }

    private static string R(double r) => r.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture) + "R";

    /// <summary>Phase 34: the week's best finished winning signal (last 7 days), or null.</summary>
    public static Signal? BestOfWeek(IEnumerable<Signal> all, DateTime weekStartUtc) =>
        all.Where(s => !s.IsDemo && s.Status == SignalStatus.Closed && s.ResultR > 0 && s.ClosedUtc >= weekStartUtc)
           .OrderByDescending(s => s.ResultR).ThenBy(s => s.Id).FirstOrDefault();

    public Signal? BestOfWeek(DateTime nowUtc) => BestOfWeek(store.GetAll(), settings.DayStartUtc(nowUtc).AddDays(-6));

    /// <summary>Plain-text caption (photo captions are sent without HTML) for the best signal of the week.</summary>
    /// <summary>
    /// Phase 58: last calendar month (UTC) for the channel picture: the running total in R and a short caption.
    /// Null when no real signal closed that month.
    /// </summary>
    public static (IReadOnlyList<(DateTime TimeUtc, double TotalR)> Points, string Caption, DateTime StartUtc)? MonthReport(
        IEnumerable<Signal> all, DateTime nowUtc, string botLink)
    {
        var end = new DateTime(nowUtc.Year, nowUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var start = end.AddMonths(-1);
        var closed = all.Where(s => RiskRules.Counts(s) && s.Status == SignalStatus.Closed && s.ResultR is not null
                                    && s.ClosedUtc >= start && s.ClosedUtc < end).OrderBy(s => s.ClosedUtc).ToList();
        if (closed.Count == 0) return null;
        var total = 0.0;
        var points = closed.Select(s => (s.ClosedUtc!.Value, total += s.ResultR!.Value)).ToList();
        var wins = closed.Count(s => s.ResultR > 0.05);
        var losses = closed.Count(s => s.ResultR < -0.05);
        var month = start.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
        static string R(double v) => v.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture);
        var caption = $"📅 نتیجهٔ ماه {month}\n" +
                      $"{closed.Count} سیگنال بسته‌شده: {wins} برد ✅ | {losses} باخت ❌ | نرخ برد {(wins + losses > 0 ? 100.0 * wins / (wins + losses) : 0):0}٪\n" +
                      $"جمع: {R(total)}R (با ریسک ۱٪ ≈ {R(total)}٪ روی حساب) | بهترین: {R(closed.Max(s => s.ResultR!.Value))}R\n" +
                      "همهٔ سیگنال‌ها شمرده شده‌اند، برد و باخت." +
                      (botLink.Length > 0 ? $"\n\n💎 {botLink}" : "");
        return (points, caption, start);
    }

    /// <summary>Phase 61: SMC (live signals) next to the London-breakout shadow, month by month, plus the backtest.</summary>
    public string CompareText(DateTime nowUtc)
    {
        var c = Shadow();
        var since = options.Value.StrategySince.ToUniversalTime();
        var smc = store.GetAll().Where(s => RiskRules.Counts(s) && s.Status == SignalStatus.Closed && s.ResultR is not null && s.ClosedUtc >= since).ToList();
        var london = shadow.Live().Where(t => t.ResultR is not null).ToList();
        static string R(double v) => v.ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture);
        var sb = new StringBuilder("🧪 <b>SMC در برابر شکست لندن (سایه)</b>\nلندن فقط ثبت می‌شود، به کسی فرستاده نمی‌شود.\n\n<code>");
        sb.AppendLine("ماه      SMC (تعداد/R)   لندن (تعداد/R)");
        var first = new DateTime(nowUtc.Year, nowUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        for (var i = 5; i >= 0; i--)
        {
            var from = first.AddMonths(-i);
            var to = from.AddMonths(1);
            if (to <= since) continue;
            var a = smc.Where(s => s.ClosedUtc >= from && s.ClosedUtc < to).ToList();
            var b = london.Where(t => t.DayUtc >= from && t.DayUtc < to).ToList();
            sb.AppendLine($"{from:yyyy-MM}  {a.Count,3} / {R(a.Sum(s => s.ResultR!.Value)),6}   {b.Count,3} / {R(b.Sum(t => t.ResultR!.Value)),6}");
        }
        sb.AppendLine("</code>");
        sb.AppendLine($"زنده جمعاً: SMC {c.Main.Trades} معامله، {N(c.Main.WinRate)}٪ برد، {R(c.Main.TotalR)}R | لندن {c.Live.Trades} معامله، {N(c.Live.WinRate)}٪ برد، {R(c.Live.TotalR)}R");
        if (c.Backtest is { } bt && c.MainBacktest is { } m)
            sb.AppendLine($"بک‌تست: SMC میانگین {R(m.AverageR)}R در {m.Closed} معامله | لندن میانگین {R(bt.AverageR)}R در {bt.Trades} معامله");
        else sb.AppendLine("بک‌تست: یک بار «🧪 اجرای بک‌تست» را بزنید تا مقایسهٔ تاریخی هم بیاید.");
        var verdict = c.Live.Trades < 30 || c.Main.Trades < 10 ? "هنوز معامله کم است؛ نتیجه‌گیری نکنید."
            : c.Live.AverageR > c.Main.AverageR + 0.1 ? "⚠️ فعلاً لندن در هر معامله بهتر است؛ ارزش بررسی دارد."
            : "✅ فعلاً SMC بهتر یا برابر است.";
        sb.Append("\n" + verdict);
        return sb.ToString();
    }

    /// <summary>Phase 72: "🏅 last 30 days: 62% wins in 21 trades, +14.5R" for channel result posts (null with under 5 trades).</summary>
    public static string? Badge(IEnumerable<Signal> all, DateTime nowUtc)
    {
        var closed = all.Where(s => RiskRules.Counts(s) && s.Status == SignalStatus.Closed && s.ResultR is not null && s.ClosedUtc > nowUtc.AddDays(-30)).ToList();
        var decided = closed.Where(s => Math.Abs(s.ResultR!.Value) > 0.05).ToList();
        if (decided.Count < 5) return null;
        var wins = decided.Count(s => s.ResultR > 0);
        var total = closed.Sum(s => s.ResultR!.Value);
        return $"🏅 ۳۰ روز گذشته: <b>{100.0 * wins / decided.Count:0}٪ برد</b> در {decided.Count} معامله، جمع {total.ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture)}R (همه شمرده شده)";
    }

    public static string BestCaption(Signal s, string botLink)
    {
        static string P(double x) => x.ToString("0.##", CultureInfo.InvariantCulture);
        var tp = s.TpHit >= 3 ? "TP3" : s.TpHit == 2 ? "TP2" : s.TpHit == 1 ? "TP1" : "";
        return $"🏆 بهترین سیگنال این هفته — #{s.Id} {SignalTexts.DisplayMarket(s)} {(s.Side == Side.Buy ? "خرید" : "فروش")}\n" +
               $"ورود {P(s.Entry)} | حد ضرر {P(s.StopLoss)}{(tp.Length > 0 ? $" | {tp} رسید ✅" : "")}\n" +
               $"نتیجه: +{P(s.ResultR!.Value)}R (با ریسک ۱٪ ≈ +{P(s.ResultR.Value)}٪ روی حساب)\n" +
               "همهٔ سیگنال‌ها، برد و باخت، در گزارش هفته شمرده شده‌اند." +
               (botLink.Length > 0 ? $"\n\n💎 سیگنال‌های بعدی را زنده بگیرید: {botLink}" : "");
    }

    /// <summary>
    /// The weekly results post for the public channel: every real signal of the last 7 days with the bot's result
    /// (wins and losses), no account money. Null when there were no signals.
    /// </summary>
    public string? PublicWeekText(DateTime nowUtc, string botLink)
    {
        var from = settings.DayStartUtc(nowUtc).AddDays(-6);
        var week = store.GetAll().Where(s => !s.IsDemo && s.CreatedUtc >= from).OrderBy(s => s.Id).ToList();
        if (week.Count == 0) return null;
        var sb = new StringBuilder($"🗓 <b>نتیجهٔ سیگنال‌های این هفته</b> ({settings.Date(from)} تا {settings.Date(nowUtc)})\n\n");
        foreach (var s in week)
        {
            var side = s.Side == Side.Buy ? "خرید" : "فروش";
            var result = s.Status switch
            {
                SignalStatus.Closed when s.ResultR is { } r => (r > 0 ? "✅ " : r < 0 ? "❌ " : "➖ ") + r.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture) + "R",
                SignalStatus.Pending or SignalStatus.Active => "⏳ هنوز باز",
                _ => "⚪ فعال نشد",
            };
            sb.AppendLine($"#{s.Id} {SignalTexts.DisplayMarket(s)} {side} — {result}");
        }
        var closed = week.Where(s => s.Status == SignalStatus.Closed && s.ResultR is not null).ToList();
        if (closed.Count > 0)
            sb.AppendLine($"\n<b>جمع هفته: {closed.Sum(s => s.ResultR!.Value).ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R</b> " +
                          $"({closed.Count(s => s.ResultR > 0)} برد، {closed.Count(s => s.ResultR < 0)} باخت)");
        var score = Score();
        if (score.Trades > 0)
            sb.AppendLine($"📊 از {settings.Date(score.SinceUtc)}: {score.Trades} معامله، {score.WinRate.ToString("0.#", CultureInfo.InvariantCulture)}٪ برد، مجموع {score.TotalR.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R");
        sb.AppendLine("1R = فاصلهٔ ورود تا حد ضرر. همه سیگنال‌ها شمرده شده‌اند، برد و باخت.");
        if (botLink.Length > 0) sb.AppendLine($"\n💎 سیگنال‌ها: {botLink}");
        sb.Append("\n⚠️ مشورهٔ مالی نیست. نتیجهٔ گذشته تضمین آینده نیست.");
        return sb.ToString();
    }

    /// <summary>Saves your own close price for a signal. Returns the text to show and the saved signal (null on error).</summary>
    public (string Text, Signal? Signal) RecordClose(long id, double price, DateTime nowUtc)
    {
        if (store.Get(id) is not { } sig) return ($"❌ سیگنال #{id} پیدا نشد.", null);
        var error = SignalTracker.ManualClose(sig, price, nowUtc);
        if (error is not null)
            return (error == "FAR_PRICE"
                ? $"❌ قیمت {P(price)} از ورود #{id} ({P(sig.Entry)}) خیلی دور است. قیمت را دوباره چک کنید."
                : "❌ قیمت درست نیست. مثلاً بنویسید: <code>3745.20</code>", null);
        store.Update(sig);
        return (CloseText(sig), sig);
    }

    public string CloseText(Signal s)
    {
        var r = s.MyResultR ?? 0;
        var money = RiskRules.PnlMoney(s);
        var sb = new StringBuilder($"🔒 <b>ثبت شد: معاملهٔ #{s.Id} را بستید</b>\n");
        sb.AppendLine($"قیمت بستن: <code>{P(s.MyClosePrice ?? 0)}</code> (ورود {P(s.Entry)}، حد ضرر {P(s.StopLoss)})");
        sb.AppendLine($"{(r > 0 ? "✅" : r < 0 ? "❌" : "➖")} نتیجهٔ شما: <b>{r.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R</b>" +
            (s.RiskMoney is not null ? $" ({Signed(money)})" : ""));
        var parts = s.Status is SignalStatus.Active or SignalStatus.Closed ? Math.Min(s.TpHit, 2) : 0;
        if (parts > 0)
            sb.AppendLine($"ℹ️ {(parts == 1 ? "۵۰٪ در TP1" : "۵۰٪ در TP1 و ۳۰٪ در TP2")} بسته حساب شده (طبق سیگنال)، بقیه به قیمت شما.");
        if (s.IsOpen) sb.AppendLine("ربات خودش سیگنال را تا آخر دنبال می‌کند تا نتیجهٔ استراتژی هم معلوم شود.");
        sb.Append("حساب و حد ضرر روزانه با نتیجهٔ شما حساب می‌شود.");
        return sb.ToString();
    }

    public string UndoClose(long id)
    {
        if (store.Get(id) is not { } sig) return $"❌ سیگنال #{id} پیدا نشد.";
        SignalTracker.ClearManualClose(sig);
        store.Update(sig);
        return $"↩️ بستن دستی #{id} پاک شد. دوباره ثبت کنید: <code>/close {id} قیمت</code>";
    }

    /// <summary>Signals you may still want to close yourself: open in the bot and not closed by you.</summary>
    public List<Signal> Closable() => store.GetAll()
        .Where(s => !s.IsDemo && s.Taken != false && s.MyResultR is null && (s.IsOpen || s.ClosedUtc > DateTime.UtcNow.AddDays(-2)))
        .OrderByDescending(s => s.Id).Take(5).ToList();

    private static string P(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);

    private static readonly Dictionary<string, string> KeysDari = new()
    {
        ["london"] = "کیل‌زون لندن", ["newyork"] = "کیل‌زون نیویورک", ["other"] = "وقت‌های دیگر",
        ["Buy"] = "خرید", ["Sell"] = "فروش", ["Market"] = "مارکت", ["Limit"] = "لیمیت",
        ["Monday"] = "دوشنبه", ["Tuesday"] = "سه‌شنبه", ["Wednesday"] = "چهارشنبه", ["Thursday"] = "پنجشنبه",
        ["Friday"] = "جمعه", ["Sunday"] = "یکشنبه",
    };

    /// <summary>SMC strategy next to the shadow London breakout: live since the settings went live, and on the backtest history.</summary>
    public sealed record ShadowCompare(ShadowSummary Live, LiveScore Main, ShadowSummary? Backtest, BacktestResult? MainBacktest);

    public ShadowCompare Shadow() => new(ShadowSummary.From(shadow.Live()), Score(), shadow.Backtest(), backtest.Result);

    public string ShadowText()
    {
        var c = Shadow();
        string R(double v) => v.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture) + "R";
        var sb = new StringBuilder("\n🧪 <b>مقایسه با استراتژی سایه (شکست لندن)</b> — فقط ثبت می‌شود، فرستاده نمی‌شود\n");
        sb.AppendLine($"زنده از {settings.Date(c.Main.SinceUtc)}: SMC {c.Main.Trades} معامله، {N(c.Main.WinRate)}٪ برد، {R(c.Main.TotalR)} | " +
                      $"لندن {c.Live.Trades} معامله، {N(c.Live.WinRate)}٪ برد، {R(c.Live.TotalR)}");
        if (c.Backtest is { } b && c.MainBacktest is { } m)
            sb.AppendLine($"بک‌تست: SMC میانگین {R(m.AverageR)} در {m.Closed} معامله | لندن میانگین {R(b.AverageR)} در {b.Trades} معامله");
        sb.AppendLine("میانگین R در هر معامله را مقایسه کنید؛ اگر بعد از ۳۰+ معامله لندن بهتر بود، ارزش بررسی دارد.");
        return sb.ToString();
    }

    /// <summary>Where the strategy wins and loses: by session, side, score, order type and weekday.</summary>
    public string AnalysisText()
    {
        var a = Analytics.Build(store.GetAll());
        var sb = new StringBuilder("📈 <b>تحلیل نتایج سیگنال‌ها</b>\n");
        if (a.Trades == 0)
        {
            sb.AppendLine("هنوز هیچ سیگنال واقعی بسته نشده. بعد از چند معامله اینجا معلوم می‌شود کدام سشن، جهت و امتیاز بهتر کار می‌کند.");
        }
        else
        {
            sb.AppendLine($"{a.Trades} سیگنال بسته‌شده (نتیجه‌ای که ربات دنبال کرده)\n");
            void Block(string title, IReadOnlyList<GroupStat> rows)
            {
                if (rows.Count == 0) return;
                sb.AppendLine($"<b>{title}</b>");
                foreach (var g in rows)
                    sb.AppendLine($"{(g.TotalR > 0 ? "🟢" : g.TotalR < 0 ? "🔴" : "⚪")} {KeysDari.GetValueOrDefault(g.Key, g.Key)}: {g.Trades} معامله، برد {N(g.WinRate)}٪، " +
                                  $"{g.TotalR.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R");
                sb.AppendLine();
            }
            Block("🕐 سشن", a.BySession);
            Block("↕️ جهت", a.BySide);
            Block("⭐ امتیاز", a.ByScore);
            Block("📝 نوع سفارش", a.ByOrderType);
            Block("📅 روز هفته", a.ByWeekday);
        }
        if (a.MyTrades > 0)
            sb.AppendLine($"👤 معامله‌های شما: {a.MyTrades}، مجموع {a.MyTotalR.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R");
        if (a.ComparedTrades > 0)
            sb.AppendLine($"🔒 بستن دستی شما در {a.ComparedTrades} معامله نسبت به نقشهٔ ربات: <b>{a.MyMinusBotR.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R</b>" +
                          (a.MyMinusBotR < 0 ? " (بهتر بود به نقشه پایبند بمانید)" : a.MyMinusBotR > 0 ? " (بستن شما بهتر بود)" : ""));
        if (a.Trades is > 0 and < 30) sb.AppendLine("⚠️ تعداد معامله‌ها هنوز کم است؛ این اعداد بیشتر شانس است تا قاعده.");
        sb.Append(ShadowText());
        sb.Append("📤 همهٔ سیگنال‌ها در اکسل: /export");
        return sb.ToString();
    }

    public RiskStatus Risk(DateTime? nowUtc = null) =>
        RiskRules.Evaluate(store.GetAll(), settings.Risk, settings.DayStartUtc(nowUtc ?? DateTime.UtcNow));

    public string RiskText()
    {
        var rs = settings.Risk;
        var r = Risk();
        var sb = new StringBuilder("🛡 <b>مدیریت ریسک حساب پراپ</b>\n\n");
        sb.AppendLine($"💰 موجودی شروع: {M(rs.Balance)} | حساب الان: <b>{M(r.Equity)}</b> ({Signed(r.TotalPnl)})");
        sb.AppendLine($"🎯 ریسک هر معامله: {N(rs.RiskPercent)}٪ = <b>{M(r.NextRiskMoney)}</b>");
        sb.AppendLine();
        sb.AppendLine($"📅 حد ضرر امروز ({N(rs.DailyLossPercent)}٪): {M(r.DailyUsed)} از {M(r.DailyLimit)}");
        sb.AppendLine(Bar(r.DailyUsed, r.DailyLimit));
        sb.AppendLine($"📉 حد ضرر کل ({N(rs.MaxDrawdownPercent)}٪): {M(r.DrawdownUsed)} از {M(r.DrawdownLimit)}");
        sb.AppendLine(Bar(r.DrawdownUsed, r.DrawdownLimit));
        sb.AppendLine($"🔁 باخت پشت سر هم امروز: {r.LossesInRowToday} از {rs.MaxLossesInRow}");
        if (r.OpenRisk > 0) sb.AppendLine($"⏳ ریسک معاملهٔ باز: {M(r.OpenRisk)}");
        sb.AppendLine();
        sb.AppendLine(r.CanTrade
            ? "✅ وضعیت: سیگنال داده می‌شود"
            : $"⛔ وضعیت: سیگنال جدید داده نمی‌شود — {BlockDari.GetValueOrDefault(r.BlockReason!, r.BlockReason!)}");
        sb.AppendLine($"(روز جدید از ساعت 00:00 {settings.Label} شروع می‌شود)");
        sb.AppendLine();
        sb.AppendLine("✏️ <b>تغییر تنظیمات:</b>");
        sb.AppendLine("<code>/risk balance 10000</code> — موجودی شروع ($)");
        sb.AppendLine("<code>/risk percent 0.5</code> — ریسک هر معامله (٪)");
        sb.AppendLine("<code>/risk daily 5</code> — حد ضرر روزانه (٪)");
        sb.AppendLine("<code>/risk max 10</code> — حد ضرر کل (٪)");
        sb.AppendLine("<code>/risk streak 2</code> — باخت پشت سر هم");
        sb.Append("<code>/risk contract 100</code> — اونس در ۱ لات");
        return sb.ToString();
    }

    /// <summary>Applies "/risk name value". Returns the Dari answer.</summary>
    public string ChangeRisk(string name, string value)
    {
        if (!double.TryParse(value.Replace(',', '.').Replace("%", "").Replace("$", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
            return "❌ عدد درست نیست. مثال: <code>/risk percent 0.5</code>";
        var r = settings.Risk;
        switch (name.ToLowerInvariant())
        {
            case "balance": r.Balance = v; break;
            case "percent": case "risk": r.RiskPercent = v; break;
            case "daily": r.DailyLossPercent = v; break;
            case "max": case "drawdown": r.MaxDrawdownPercent = v; break;
            case "streak": r.MaxLossesInRow = (int)v; break;
            case "contract": r.ContractSize = v; break;
            default: return "❌ تنظیم ناشناخته. یکی از این‌ها: balance, percent, daily, max, streak, contract";
        }
        var error = settings.UpdateRisk(r);
        return error is null ? "✅ ذخیره شد.\n\n" + RiskText() : "❌ " + error;
    }

    public string DailyReport(DateTime nowUtc)
    {
        var dayStart = settings.DayStartUtc(nowUtc);
        var all = store.GetAll().Where(s => !s.IsDemo).ToList();
        var today = all.Where(s => s.CreatedUtc >= dayStart || s.TradeClosedUtc >= dayStart).ToList();
        var closedToday = today.Where(s => s.IsDoneForTrader && s.TradeClosedUtc >= dayStart).ToList();
        var counted = closedToday.Where(RiskRules.Counts).ToList();
        var r = Risk(nowUtc);

        var sb = new StringBuilder($"📋 <b>گزارش روز</b> — {settings.Day(nowUtc)} {settings.Date(nowUtc)}\n\n");
        if (today.Count == 0)
        {
            sb.AppendLine("امروز سیگنالی نبود. (ربات فقط ستاپ‌های خوب را می‌فرستد.)");
        }
        else
        {
            sb.AppendLine($"📈 سیگنال‌های امروز: {today.Count} (گرفتم: {today.Count(s => s.Taken == true)}، نگرفتم: {today.Count(s => s.Taken == false)})");
            sb.AppendLine($"✅ برد: {closedToday.Count(s => s.TradeR > 0)} | ❌ باخت: {closedToday.Count(s => s.TradeR < 0)} | ➖ سربه‌سر: {closedToday.Count(s => s.TradeR == 0)} | ⏳ باز: {today.Count(s => s.IsOpen && !s.IsDoneForTrader)}");
            var rSum = counted.Sum(s => s.TradeR!.Value);
            sb.AppendLine($"💵 نتیجهٔ امروز: <b>{rSum.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R</b> ({Signed(r.TodayPnl)})");
        }
        sb.AppendLine();
        sb.AppendLine($"🛡 حد ضرر امروز: {M(r.DailyUsed)} از {M(r.DailyLimit)}");
        sb.AppendLine($"💰 حساب: <b>{M(r.Equity)}</b> (کل: {Signed(r.TotalPnl)})");

        var tomorrowStart = dayStart.AddDays(1);
        var tomorrowNews = news.Events.Where(e => NewsFilter.IsHighImpactUsd(e) && e.TimeUtc >= tomorrowStart && e.TimeUtc < tomorrowStart.AddDays(1)).ToList();
        sb.AppendLine();
        if (tomorrowNews.Count == 0) sb.AppendLine("📰 فردا خبر مهم دالر نیست.");
        else
        {
            sb.AppendLine("📰 <b>خبرهای مهم فردا:</b>");
            foreach (var e in tomorrowNews) sb.AppendLine($"🔴 {settings.Time(e.TimeUtc)} — {WebUtility.HtmlEncode(e.Title)}");
        }
        sb.Append($"\n({settings.Label})\n\n");
        sb.Append(ScoreText());
        return sb.ToString();
    }

    public string BacktestText()
    {
        if (backtest.Running)
            return $"⏳ بک‌تست در حال اجرا… {(backtest.Stage == "download" ? "دانلود تاریخچهٔ قیمت" : $"{backtest.Progress:0}٪")}\nوقتی تمام شود، نتیجه را برایتان می‌فرستم.";
        var b = backtest.Result;
        if (b is null)
            return "🧪 هنوز بک‌تست اجرا نشده.\nبنویسید <code>/backtest run</code> تا استراتژی روی چند ماه تاریخچهٔ واقعی طلا امتحان شود (چند دقیقه طول می‌کشد).";

        var rs = settings.Risk;
        var riskMoney = rs.Balance * rs.RiskPercent / 100;
        var sb = new StringBuilder($"🧪 <b>نتیجهٔ بک‌تست</b>\n{settings.Date(b.FromUtc)} تا {settings.Date(b.ToUtc)} ({b.Candles:N0} کندل ۱۵ دقیقه)\n\n");
        sb.AppendLine($"📈 سیگنال: {b.Signals} | بسته: {b.Closed} | منقضی: {b.Expired} | لغو: {b.Cancelled}");
        sb.AppendLine($"✅ برد: {b.Wins} | ❌ باخت: {b.Losses} | ➖ سربه‌سر: {b.BreakEven}");
        sb.AppendLine($"🎯 درصد برد: <b>{N(b.WinRate)}٪</b>");
        sb.AppendLine($"💵 مجموع: <b>{b.TotalR.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R</b> | میانگین: {b.AverageR.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R | Profit factor: {N(b.ProfitFactor)}");
        sb.AppendLine($"📉 بیشترین افت: {N(b.MaxDrawdownR)}R | بیشترین باخت پشت سر هم: {b.LongestLosingStreak}");
        sb.AppendLine($"💰 با ریسک {N(rs.RiskPercent)}٪ ({M(riskMoney)}) ≈ {Signed(b.TotalR * riskMoney)} | بیشترین افت ≈ {M(b.MaxDrawdownR * riskMoney)}");
        if (b.Months.Count > 0)
        {
            sb.AppendLine("\n<b>ماه به ماه:</b>");
            foreach (var m in b.Months)
                sb.AppendLine($"{(m.R >= 0 ? "🟢" : "🔴")} {m.Month}: {m.Trades} معامله، {m.R.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R");
        }
        if (Health(b) is { Length: > 0 } health) sb.Append('\n').AppendLine(health);
        if (backtest.FinishedUtc is { } f) sb.AppendLine($"\nاجرا شده: {settings.Date(f)} {settings.Time(f)}");
        sb.AppendLine("💸 هزینهٔ اسپرد و کمیسیون کم شده است.");
        sb.AppendLine("⚠️ نتیجهٔ گذشته تضمین آینده نیست. توقف خبری در بک‌تست حساب نشده.");
        sb.Append("دوباره اجرا: <code>/backtest run</code>");
        return sb.ToString();
    }

    /// <summary>
    /// Phase 162: is the strategy still working? The last 3 months of the backtest next to the whole run.
    /// Empty when there are too few months.
    /// </summary>
    public static string Health(BacktestResult b, int recentMonths = 3)
    {
        if (b.Months.Count < recentMonths + 2 || b.Closed == 0) return "";
        var recent = b.Months.TakeLast(recentMonths).ToList();
        var trades = recent.Sum(m => m.Trades);
        var r = recent.Sum(m => m.R);
        var perMonth = b.TotalR / b.Months.Count;
        var inv = CultureInfo.InvariantCulture;
        var line = $"🩺 <b>سلامت استراتژی</b> (۳ ماه آخر): {trades} معامله، {r.ToString("+0.##;-0.##;0", inv)}R " +
                   $"(میانگین هر ماه در کل: {perMonth.ToString("+0.##;-0.##;0", inv)}R)\n";
        return line + (r < 0
            ? "⚠️ استراتژی در ماه‌های اخیر ضرر داده. با ریسک کمتر کار کنید و تنظیمات را بررسی کنید."
            : trades == 0
                ? "😐 در ۳ ماه آخر معامله‌ای نبوده؛ بازار با شرایط استراتژی جور نبوده."
                : r < perMonth * recentMonths / 2
                    ? "🟡 هنوز سود می‌دهد ولی ضعیف‌تر از همیشه."
                    : "✅ استراتژی هنوز خوب کار می‌کند.");
    }

    /// <summary>Phase 162: re-runs the backtest once a week so the health line stays fresh; the result is sent when done.</summary>
    public bool StartWeeklyBacktest() => backtest.Start();

    private static string Bar(double used, double limit)
    {
        var p = limit > 0 ? Math.Clamp(used / limit, 0, 1) : 0;
        var full = (int)Math.Round(p * 10);
        var color = p >= 0.7 ? "🟥" : p >= 0.4 ? "🟨" : "🟩";
        return string.Concat(Enumerable.Repeat(color, full)) + string.Concat(Enumerable.Repeat("⬜", 10 - full)) + $" {p * 100:0}٪";
    }

    public static string M(double v) => v.ToString("#,0.00", CultureInfo.InvariantCulture) + "$";
    private static string Signed(double v) => (v > 0 ? "+" : v < 0 ? "-" : "") + M(Math.Abs(v));
    private static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
}
