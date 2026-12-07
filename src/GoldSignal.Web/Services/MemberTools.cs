using System.Globalization;
using System.Text;
using GoldSignal.Core;
using static GoldSignal.Web.Services.SignalTexts;

namespace GoldSignal.Web.Services;

/// <summary>
/// Small rules for subscribers (kept static so they are easy to test):
/// Phase 54 the personal trade journal, Phase 56 who a broadcast goes to, Phase 59 how many lots to close at TP1/TP2,
/// Phase 60 the daily loss stop.
/// </summary>
public static class MemberTools
{
    // ---------------------------------------------------------------- Phase 54: personal journal

    /// <summary>Phase 54 journal buttons; Phase 67 adds «🧠 Why this signal?» when the AI is on.</summary>
    public static string JournalButtons(long signalId, string lang, bool ai = false, string? copy = null)
    {
        var rows = new List<object[]>
        {
            new object[]
            {
                new { text = L(lang, "✅ گرفتم", "✅ I took it"), callback_data = $"uj:t:{signalId}" },
                new { text = L(lang, "❌ نگرفتم", "❌ Skipped"), callback_data = $"uj:s:{signalId}" },
            },
        };
        if (copy is not null) rows.Add([new { text = L(lang, "📋 کپی ورود / SL / TP", "📋 Copy entry / SL / TP"), copy_text = new { text = copy } }]);
        if (ai) rows.Add([new { text = L(lang, "🧠 چرا این سیگنال؟ (AI)", "🧠 Why this signal? (AI)"), callback_data = $"ai:why:{signalId}" }]);
        return System.Text.Json.JsonSerializer.Serialize(new { inline_keyboard = rows });
    }

    private static string R(double v) => v.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture) + "R";

    /// <summary>The user's own results: only the signals they marked «✅ I took it» count.</summary>
    public static string JournalText(Subscriber u, IReadOnlyList<Signal> all, string lang, DateTime? nowUtc = null)
    {
        var mine = all.Where(s => !s.IsDemo && (u.Journal.ContainsKey(s.Id) || s.SentTo.Contains(u.ChatId))).ToList();
        var taken = mine.Where(s => u.Journal.TryGetValue(s.Id, out var t) && t).OrderByDescending(s => s.Id).ToList();
        var skipped = mine.Where(s => u.Journal.TryGetValue(s.Id, out var t) && !t).ToList();
        var unmarked = mine.Count(s => !u.Journal.ContainsKey(s.Id) && s.SentTo.Contains(u.ChatId));
        var closed = taken.Where(s => s.Status == SignalStatus.Closed && s.ResultR is not null).ToList();
        var wins = closed.Count(s => s.ResultR > 0.05);
        var losses = closed.Count(s => s.ResultR < -0.05);
        var total = closed.Sum(s => s.ResultR!.Value);
        var sb = new StringBuilder(L(lang, "📒 <b>معاملات من</b>\n\n", "📒 <b>My trades</b>\n\n"));
        if (taken.Count == 0 && skipped.Count == 0)
        {
            sb.AppendLine(L(lang, "هنوز چیزی ثبت نکرده‌اید. زیر هر سیگنال «✅ گرفتم» یا «❌ نگرفتم» را بزنید.",
                                  "Nothing marked yet. Under each signal tap «✅ I took it» or «❌ Skipped»."));
            if (unmarked > 0) sb.AppendLine(L(lang, $"سیگنال‌های گرفته‌شده بدون علامت: {unmarked}", $"Signals received but not marked: {unmarked}"));
            return sb.ToString();
        }
        sb.AppendLine(L(lang, $"✅ گرفتم: <b>{taken.Count}</b> (بسته‌شده {closed.Count}: {wins} برد، {losses} باخت)",
                              $"✅ Taken: <b>{taken.Count}</b> (closed {closed.Count}: {wins} won, {losses} lost)"));
        if (closed.Count > 0)
        {
            sb.AppendLine(L(lang, $"📊 نتیجهٔ شما: <b>{R(total)}</b>", $"📊 Your result: <b>{R(total)}</b>"));
            if (u.AccountSize is { } size)
            {
                var money = total * u.RiskPercent / 100 * size;
                sb.AppendLine(L(lang, $"💵 با ریسک {u.RiskPercent:0.##}٪ روی {size:0} دالر ≈ <b>{money.ToString("+0;-0;0", CultureInfo.InvariantCulture)} دالر</b>",
                                      $"💵 At {u.RiskPercent:0.##}% risk on ${size:0} ≈ <b>${money.ToString("+0;-0;0", CultureInfo.InvariantCulture)}</b>"));
            }
        }
        var skippedClosed = skipped.Where(s => s.Status == SignalStatus.Closed && s.ResultR is not null).ToList();
        if (skipped.Count > 0)
            sb.AppendLine(L(lang, $"❌ نگرفتم: {skipped.Count}" + (skippedClosed.Count > 0 ? $" (اگر می‌گرفتید: {R(skippedClosed.Sum(s => s.ResultR!.Value))})" : ""),
                                  $"❌ Skipped: {skipped.Count}" + (skippedClosed.Count > 0 ? $" (had you taken them: {R(skippedClosed.Sum(s => s.ResultR!.Value))})" : "")));
        if (unmarked > 0) sb.AppendLine(L(lang, $"❔ بدون علامت: {unmarked}", $"❔ Not marked: {unmarked}"));
        if (Streaks(closed) is var (cur, curWin, best) && best >= 2)
            sb.AppendLine(cur >= 2
                ? L(lang, curWin ? $"🔥 {cur} برد پشت سر هم (بهترین: {best})" : $"🧊 {cur} باخت پشت سر هم — آرام بمانید، ریسک را کم نکنید و زیاد هم نکنید (بهترین برد پیاپی: {best})",
                          curWin ? $"🔥 {cur} wins in a row (best: {best})" : $"🧊 {cur} losses in a row — stay calm, keep your risk the same (best win streak: {best})")
                : L(lang, $"🔥 بهترین برد پیاپی: {best}", $"🔥 Best win streak: {best}"));
        var now = nowUtc ?? DateTime.UtcNow;
        var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        if (GoalLine(u, all, monthStart, monthStart.AddMonths(1), lang) is { } goal) sb.AppendLine(goal);
        var received = mine.Count(s => s.SentTo.Contains(u.ChatId));
        if (received > 0)
        {
            var rate = 100 * (received - unmarked) / received; // Phase 107: how much of the journal is filled in
            sb.AppendLine(L(lang, $"📝 ثبت‌شده: {rate}٪ از سیگنال‌هایتان" + (rate < 80 ? " — هر چه کامل‌تر، نتیجه دقیق‌تر" : " 👍"),
                                  $"📝 Marked: {rate}% of your signals" + (rate < 80 ? " — the more you mark, the truer the result" : " 👍")));
        }
        if (taken.Count > 0)
        {
            sb.AppendLine(L(lang, "\n<b>آخرین معاملات شما:</b>", "\n<b>Your last trades:</b>"));
            foreach (var s in taken.Take(8))
            {
                var result = s.Status == SignalStatus.Closed && s.ResultR is { } r ? (r > 0.05 ? "✅ " : r < -0.05 ? "❌ " : "➖ ") + R(r)
                    : s.IsOpen ? L(lang, "📈 باز", "📈 open") : L(lang, "⚪ فعال نشد", "⚪ not filled");
                sb.AppendLine($"#{s.Id} {DisplayMarket(s)} {(s.Side == Side.Buy ? "BUY" : "SELL")} — {result}");
            }
        }
        return sb.ToString();
    }

    // ---------------------------------------------------------------- Phases 148–149: signal delivery when the internet drops

    public static readonly TimeSpan[] SignalRetryWaits = [TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(60)];

    /// <summary>Phase 154: how long a lost update or alert is still worth sending.</summary>
    public static readonly TimeSpan OutboxKeep = TimeSpan.FromHours(2);

    /// <summary>Phase 152: the admin's message after a Telegram outage.</summary>
    public static string OutageNote(string from, string to, string length, int waiting) =>
        $"📶 <b>تلگرام از این کامپیوتر در دسترس نبود</b>: {from} تا {to} ({length}).\n" +
        "در این مدت دکمه‌ها جواب نمی‌دادند و پیام‌ها نمی‌رسید." +
        (waiting > 0 ? $"\n📨 {waiting} پیام جامانده دوباره فرستاده می‌شود." : "") +
        "\nاگر زیاد تکرار شد: اینترنت/VPN را چک کنید یا ربات را روی سرور ببرید.";

    public static string UndeliveredNote(long signalId, int count) =>
        $"⚠️ <b>سیگنال #{signalId} به {count} عضو نرسید</b> (اینترنت/تلگرام قطع بود، ۳ بار دوباره امتحان شد).\n" +
        "سیگنال از حسابشان کم نشد. اینترنت این کامپیوتر را چک کنید: «بیشتر» → «🌐 چک اینترنت ربات».";

    // ---------------------------------------------------------------- Phase 139: time in trade

    /// <summary>"⏱ Time in trade: 3h 20m" for a closed signal that filled, else "".</summary>
    public static string DurationLine(Signal s, string lang)
    {
        if (s.Status != SignalStatus.Closed || s.FilledUtc is not { } from || s.ClosedUtc is not { } to || to <= from) return "";
        var d = to - from;
        var text = d.TotalDays >= 1 ? $"{(int)d.TotalDays}" + L(lang, " روز ", "d ") + $"{d.Hours}" + L(lang, " ساعت", "h")
                 : d.TotalHours >= 1 ? $"{(int)d.TotalHours}" + L(lang, " ساعت ", "h ") + $"{d.Minutes}" + L(lang, " دقیقه", "m")
                 : $"{Math.Max(1, d.Minutes)}" + L(lang, " دقیقه", "m");
        return L(lang, $"\n⏱ مدت معامله: {text}", $"\n⏱ Time in trade: {text}");
    }

    // ---------------------------------------------------------------- Phases 132–134: BTC safety

    /// <summary>Phase 132: the share of the member's usual risk used for BTC signals.</summary>
    public const double CryptoRiskFactor = 0.5;

    /// <summary>Phase 133: shown under every BTC signal.</summary>
    public static string NewMarketNote(string lang) => L(lang,
        "\n\n🆕 <b>بیت‌کوین در ربات تازه است.</b> حجم بالا با نصف ریسک همیشگی شما حساب شده؛ تا وقتی سابقهٔ BTC ساخته شود، کم‌ریسک بمانید.",
        "\n\n🆕 <b>Bitcoin is new in the bot.</b> The size above uses half your usual risk; stay small until BTC has a track record.");

    /// <summary>Phase 134: BTC goes back to test mode after a bad start: at least 5 closed BTC signals and -4R or worse.</summary>
    public static bool CryptoGuardTrips(IEnumerable<Signal> all, out int trades, out double r)
    {
        var closed = all.Where(s => !s.IsDemo && IsCrypto(s) && s.Status == SignalStatus.Closed && s.ResultR is not null)
            .OrderByDescending(s => s.Id).Take(10).ToList();
        trades = closed.Count;
        r = closed.Sum(s => s.ResultR!.Value);
        return trades >= 5 && r <= -4;
    }

    /// <summary>Phase 135: the bot's results for one kind of market (gold / BTC).</summary>
    public static string MarketScoreLine(IEnumerable<Signal> all, bool crypto, string lang)
    {
        var closed = all.Where(s => !s.IsDemo && IsCrypto(s) == crypto && s.Status == SignalStatus.Closed && s.ResultR is not null).ToList();
        var name = crypto ? L(lang, "₿ بیت‌کوین", "₿ Bitcoin") : L(lang, "🟡 طلا", "🟡 Gold");
        if (closed.Count == 0) return L(lang, $"{name}: هنوز معاملهٔ بسته‌شده ندارد", $"{name}: no closed trades yet");
        var wins = closed.Count(s => s.ResultR > 0.05);
        var decided = closed.Count(s => Math.Abs(s.ResultR!.Value) > 0.05);
        return L(lang, $"{name}: <b>{R(closed.Sum(s => s.ResultR!.Value))}</b> ({closed.Count} معامله، {(decided > 0 ? 100 * wins / decided : 0)}٪ برد)",
                       $"{name}: <b>{R(closed.Sum(s => s.ResultR!.Value))}</b> ({closed.Count} trades, {(decided > 0 ? 100 * wins / decided : 0)}% won)");
    }

    // ---------------------------------------------------------------- Phase 127: mark old signals

    /// <summary>The newest signals this member received but did not mark yet.</summary>
    public static List<Signal> Unmarked(Subscriber u, IReadOnlyList<Signal> all, int max = 6) =>
        all.Where(s => !s.IsDemo && s.SentTo.Contains(u.ChatId) && !u.Journal.ContainsKey(s.Id)).OrderByDescending(s => s.Id).Take(max).ToList();

    public static (string Text, string Markup) UnmarkedPanel(Subscriber u, IReadOnlyList<Signal> all, string lang)
    {
        var list = Unmarked(u, all);
        var sb = new StringBuilder(L(lang, "📝 <b>سیگنال‌های بدون علامت</b>\n\n", "📝 <b>Signals not marked yet</b>\n\n"));
        var rows = new List<object[]>();
        if (list.Count == 0) sb.Append(L(lang, "همه را علامت زده‌اید 👍", "You have marked them all 👍"));
        else
        {
            sb.AppendLine(L(lang, "برای هر سیگنال بزنید: گرفتید یا نه؟ نتیجهٔ «معاملات من» دقیق‌تر می‌شود.",
                                  "For each signal tap: did you take it? It makes «My trades» more exact."));
            foreach (var s in list)
            {
                var result = s.Status == SignalStatus.Closed && s.ResultR is { } r ? R(r) : s.IsOpen ? L(lang, "باز", "open") : L(lang, "فعال نشد", "not filled");
                sb.AppendLine($"#{s.Id} {DisplayMarket(s)} {(s.Side == Side.Buy ? "BUY" : "SELL")} — {result}");
                rows.Add([
                    new { text = $"#{s.Id} " + L(lang, "✅ گرفتم", "✅ Took"), callback_data = $"uj:t:{s.Id}" },
                    new { text = $"#{s.Id} " + L(lang, "❌ نگرفتم", "❌ Skipped"), callback_data = $"uj:s:{s.Id}" },
                ]);
            }
            rows.Add([new { text = L(lang, "🔄 بعدی‌ها", "🔄 Show the next ones"), callback_data = "m:unmarked" }]);
        }
        return (sb.ToString(), System.Text.Json.JsonSerializer.Serialize(new { inline_keyboard = rows }));
    }

    // ---------------------------------------------------------------- Phase 111: streaks

    /// <summary>Current streak (length, is it a win streak) and the best win streak, oldest to newest by close time. Breakeven trades are ignored.</summary>
    public static (int Current, bool CurrentWin, int BestWin) Streaks(IEnumerable<Signal> closed)
    {
        int cur = 0, best = 0, run = 0;
        bool curWin = false;
        foreach (var s in closed.Where(s => s.ResultR is { } r && Math.Abs(r) > 0.05).OrderBy(s => s.TradeClosedUtc ?? s.CreatedUtc).ThenBy(s => s.Id))
        {
            var win = s.ResultR > 0;
            if (cur > 0 && win == curWin) cur++; else { cur = 1; curWin = win; }
            run = win ? run + 1 : 0;
            best = Math.Max(best, run);
        }
        return (cur, curWin, best);
    }

    // ---------------------------------------------------------------- Phase 117: open signals now

    /// <summary>The bot's open signals this member received (the admin sees all), with where price is now.</summary>
    public static string OpenSignalsText(IEnumerable<Signal> open, double? price, long chatId, bool admin, string lang, Subscriber? u = null, DateTime? nowUtc = null)
    {
        var nowTime = nowUtc ?? DateTime.UtcNow;
        static string P(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        var all = open.Where(s => !s.IsDemo && s.IsOpen).OrderBy(s => s.Id).ToList();
        var mine = all.Where(s => admin || s.SentTo.Contains(chatId)).ToList();
        var sb = new StringBuilder(L(lang, "📌 <b>سیگنال‌های باز</b>\n", "📌 <b>Open signals</b>\n"));
        if (price is { } now) sb.AppendLine(L(lang, $"💰 قیمت الان: <b>{now.ToString("F2", CultureInfo.InvariantCulture)}</b>", $"💰 Price now: <b>{now.ToString("F2", CultureInfo.InvariantCulture)}</b>"));
        if (mine.Count == 0)
        {
            sb.Append(all.Count == 0
                ? L(lang, "\nالان سیگنال بازی نیست. سیگنال بعدی خودش برایتان می‌آید.", "\nNo open signals right now. The next one will come to you by itself.")
                : L(lang, $"\nربات {all.Count} سیگنال باز دارد، ولی برای شما فرستاده نشده. با 💎 VIP همهٔ سیگنال‌ها را می‌گیرید.",
                          $"\nThe bot has {all.Count} open signal(s), but they were not sent to you. With 💎 VIP you get every signal."));
            return sb.ToString();
        }
        foreach (var s in mine)
        {
            var dir = s.Side == Side.Buy ? 1 : -1;
            var risk = Math.Abs(s.Entry - s.StopLoss);
            sb.AppendLine($"\n<b>#{s.Id} {DisplayMarket(s)} {(s.Side == Side.Buy ? "🟢 BUY" : "🔴 SELL")}{(s.OrderType == OrderType.Limit ? " LIMIT" : "")}</b>");
            sb.AppendLine($"Entry {P(s.Entry)} · SL {P(s.StopLoss)} · TP1 {P(s.Tp1)}");
            if (u is not null && s.Status == SignalStatus.Pending && SubscriberBot.PersonalLots(u, s) is { Lots: { } lots, Risk: { } money })   // Phase 123
                sb.AppendLine(L(lang, $"📦 حجم شما: <b>{lots.ToString("0.##", CultureInfo.InvariantCulture)} لات</b> (ریسک {money.ToString("0.##", CultureInfo.InvariantCulture)}$)",
                                      $"📦 Your size: <b>{lots.ToString("0.##", CultureInfo.InvariantCulture)} lots</b> (risk ${money.ToString("0.##", CultureInfo.InvariantCulture)})"));
            if (s.Status == SignalStatus.Pending && s.ExpiresUtc is { } exp && exp > nowTime)   // Phase 124
            {
                var left = exp - nowTime;
                var t = left.TotalHours >= 1 ? $"{(int)left.TotalHours}" + L(lang, " ساعت ", "h ") + $"{left.Minutes}" + L(lang, " دقیقه", "m") : $"{Math.Max(1, left.Minutes)}" + L(lang, " دقیقه", "m");
                sb.AppendLine(L(lang, $"⌛ اگر فعال نشود، {t} دیگر لغو می‌شود", $"⌛ Cancelled in {t} if not filled"));
            }
            if (price is not { } p) continue;
            if (s.Status == SignalStatus.Pending)
                sb.AppendLine(L(lang, $"⏳ منتظر ورود — {P(Math.Abs(p - s.Entry))} فاصله تا ورود", $"⏳ Waiting for entry — {P(Math.Abs(p - s.Entry))} away"));
            else
            {
                var r = risk > 0 ? (p - s.Entry) * dir / risk : 0;
                var next = s.TpHit switch { 0 => s.Tp1, 1 => s.Tp2, _ => s.Tp3 };
                var hit = s.TpHit > 0 ? L(lang, $" · ✅ TP{s.TpHit} خورده", $" · ✅ TP{s.TpHit} hit") : "";
                sb.AppendLine(L(lang, $"{(r >= 0 ? "🟢" : "🔴")} الان {R(Math.Round(r, 1))} · تا TP{Math.Min(s.TpHit + 1, 3)}: {P(Math.Abs(next - p))}{hit}",
                                      $"{(r >= 0 ? "🟢" : "🔴")} now {R(Math.Round(r, 1))} · to TP{Math.Min(s.TpHit + 1, 3)}: {P(Math.Abs(next - p))}{hit}"));
            }
        }
        sb.Append(L(lang, "\n<i>قیمت از منبع ربات است و ممکن است با بروکر شما کمی فرق کند.</i>", "\n<i>Price is from the bot's feed and can differ a little from your broker.</i>"));
        return sb.ToString();
    }

    // ---------------------------------------------------------------- Phases 112–115: my breakdown

    /// <summary>Phase 112: the session a signal was sent in (by UTC hour).</summary>
    public static string SessionOf(DateTime utc, string lang) => utc.Hour switch
    {
        >= 22 or < 7 => L(lang, "🌏 آسیا", "🌏 Asia"),
        < 12 => L(lang, "🇬🇧 لندن", "🇬🇧 London"),
        < 16 => L(lang, "🔥 لندن + نیویورک", "🔥 London + New York"),
        _ => L(lang, "🇺🇸 نیویورک", "🇺🇸 New York"),
    };

    private static string Group(string name, IReadOnlyList<Signal> list, string lang)
    {
        var wins = list.Count(s => s.ResultR > 0.05);
        var decided = list.Count(s => Math.Abs(s.ResultR!.Value) > 0.05);
        var rate = decided > 0 ? 100 * wins / decided : 0;
        return L(lang, $"{name}: <b>{R(list.Sum(s => s.ResultR!.Value))}</b> ({list.Count} معامله، {rate}٪ برد)",
                       $"{name}: <b>{R(list.Sum(s => s.ResultR!.Value))}</b> ({list.Count} trades, {rate}% won)");
    }

    /// <summary>Phases 112–115: the member's closed taken trades split by session, side, order type, weekday and score. Null when there are fewer than 3.</summary>
    public static string BreakdownText(Subscriber u, IReadOnlyList<Signal> all, string lang)
    {
        var closed = all.Where(s => !s.IsDemo && u.Journal.TryGetValue(s.Id, out var t) && t && s.Status == SignalStatus.Closed && s.ResultR is not null).ToList();
        var sb = new StringBuilder(L(lang, "📊 <b>تحلیل معاملات من</b>\n", "📊 <b>My breakdown</b>\n"));
        if (closed.Count < 3)
            return sb.Append(L(lang, "\nبرای این بخش دست‌کم ۳ معاملهٔ بسته‌شده با «✅ گرفتم» لازم است.",
                                     "\nThis needs at least 3 closed trades marked «✅ I took it».")).ToString();

        // 112 by session
        sb.AppendLine(L(lang, "\n<b>🕐 بر اساس سشن</b>", "\n<b>🕐 By session</b>"));
        var sessions = closed.GroupBy(s => SessionOf(s.CreatedUtc, lang)).OrderByDescending(g => g.Sum(s => s.ResultR!.Value)).ToList();
        foreach (var g in sessions) sb.AppendLine(Group(g.Key, g.ToList(), lang));

        // 113 by side and order type
        sb.AppendLine(L(lang, "\n<b>↕️ خرید / فروش</b>", "\n<b>↕️ Buy / sell</b>"));
        foreach (var g in closed.GroupBy(s => s.Side).OrderBy(g => g.Key))
            sb.AppendLine(Group(g.Key == Side.Buy ? L(lang, "🟢 خرید", "🟢 Buy") : L(lang, "🔴 فروش", "🔴 Sell"), g.ToList(), lang));
        if (closed.Any(IsCrypto))   // Phase 140
        {
            sb.AppendLine(L(lang, "\n<b>🌐 بازار</b>", "\n<b>🌐 Market</b>"));
            foreach (var g in closed.GroupBy(IsCrypto).OrderBy(g => g.Key))
                sb.AppendLine(Group(g.Key ? L(lang, "₿ بیت‌کوین", "₿ Bitcoin") : L(lang, "🟡 طلا", "🟡 Gold"), g.ToList(), lang));
        }
        sb.AppendLine(L(lang, "\n<b>📋 نوع سفارش</b>", "\n<b>📋 Order type</b>"));
        foreach (var g in closed.GroupBy(s => s.OrderType).OrderBy(g => g.Key))
            sb.AppendLine(Group(g.Key == OrderType.Market ? L(lang, "⚡ مارکت", "⚡ Market") : L(lang, "⏳ لیمیت", "⏳ Limit"), g.ToList(), lang));

        // 114 hold time and weekday
        var held = closed.Where(s => s.TradeClosedUtc is { } c && c > s.CreatedUtc).Select(s => (s.TradeClosedUtc!.Value - s.CreatedUtc).TotalHours).ToList();
        sb.AppendLine(L(lang, "\n<b>📅 زمان</b>", "\n<b>📅 Timing</b>"));
        if (held.Count > 0)
        {
            var avg = held.Average();
            var text = avg < 1 ? $"{avg * 60:0}" + L(lang, " دقیقه", " min") : $"{avg:0.#}" + L(lang, " ساعت", " h");
            sb.AppendLine(L(lang, $"⏱ میانگین مدت معامله: {text}", $"⏱ Average time in a trade: {text}"));
        }
        var days = closed.GroupBy(s => s.CreatedUtc.DayOfWeek).Select(g => (Day: g.Key, R: g.Sum(s => s.ResultR!.Value))).OrderByDescending(x => x.R).ToList();
        if (days.Count >= 2)
        {
            var fa = CultureInfo.GetCultureInfo("fa-IR").DateTimeFormat;
            string Day(DayOfWeek d) => L(lang, fa.GetDayName(d), d.ToString());
            sb.AppendLine(L(lang, $"👍 بهترین روز: {Day(days[0].Day)} ({R(days[0].R)})", $"👍 Best day: {Day(days[0].Day)} ({R(days[0].R)})"));
            sb.AppendLine(L(lang, $"👎 ضعیف‌ترین روز: {Day(days[^1].Day)} ({R(days[^1].R)})", $"👎 Weakest day: {Day(days[^1].Day)} ({R(days[^1].R)})"));
        }

        // 119 last three months
        var months = closed.GroupBy(s => { var d = s.TradeClosedUtc ?? s.CreatedUtc; return new DateTime(d.Year, d.Month, 1); })
            .OrderByDescending(g => g.Key).Take(3).ToList();
        if (months.Count >= 2)
        {
            sb.AppendLine(L(lang, "\n<b>🗓 ماه به ماه</b>", "\n<b>🗓 Month by month</b>"));
            foreach (var g in months)
                sb.AppendLine(Group(L(lang, g.Key.ToString("yyyy/MM", CultureInfo.InvariantCulture), g.Key.ToString("MMMM yyyy", CultureInfo.InvariantCulture)), g.ToList(), lang));
        }

        // 115 by score, with a hint for the filter
        var strong = closed.Where(s => s.Score >= 85).ToList();
        var normal = closed.Where(s => s.Score < 85).ToList();
        if (strong.Count > 0 && normal.Count > 0)
        {
            sb.AppendLine(L(lang, "\n<b>💪 قدرت سیگنال</b>", "\n<b>💪 Signal strength</b>"));
            sb.AppendLine(Group(L(lang, "۸۵ و بالاتر", "85 and above"), strong, lang));
            sb.AppendLine(Group(L(lang, "زیر ۸۵", "below 85"), normal, lang));
            if (normal.Count >= 3 && normal.Sum(s => s.ResultR!.Value) < 0 && strong.Sum(s => s.ResultR!.Value) > 0 && u.MinScore < 85)
                sb.AppendLine(L(lang, "💡 سیگنال‌های قوی برای شما بهتر بوده‌اند. در «🎯 فیلتر سیگنال» می‌توانید فقط ۸۵+ را بگیرید.",
                                      "💡 Strong signals worked better for you. In «🎯 Signal filter» you can get only 85+."));
        }
        sb.Append(L(lang, "\n<i>فقط معاملاتی که «✅ گرفتم» زده‌اید حساب می‌شوند. این گذشته است، نه پیش‌بینی.</i>",
                          "\n<i>Only trades you marked «✅ I took it» count. This is the past, not a forecast.</i>"));
        return sb.ToString();
    }

    // ---------------------------------------------------------------- Phase 90: market now

    /// <summary>Which big trading sessions are open (UTC hours; gold trades Sunday 22:00 to Friday 21:00 UTC).</summary>
    public static IReadOnlyList<string> Sessions(DateTime nowUtc, string lang)
    {
        var h = nowUtc.Hour;
        var closed = nowUtc.DayOfWeek == DayOfWeek.Saturday || (nowUtc.DayOfWeek == DayOfWeek.Friday && h >= 21) || (nowUtc.DayOfWeek == DayOfWeek.Sunday && h < 22);
        if (closed) return [L(lang, "⛔ بازار بسته است (آخر هفته)", "⛔ Market closed (weekend)")];
        var list = new List<string>();
        if (h >= 22 || h < 7) list.Add(L(lang, "🌏 آسیا (سیدنی/توکیو)", "🌏 Asia (Sydney/Tokyo)"));
        if (h >= 7 && h < 16) list.Add(L(lang, "🇬🇧 لندن", "🇬🇧 London"));
        if (h >= 12 && h < 21) list.Add(L(lang, "🇺🇸 نیویورک", "🇺🇸 New York"));
        if (h >= 12 && h < 16) list.Add(L(lang, "🔥 هم‌پوشانی لندن و نیویورک: پرتحرک‌ترین وقت", "🔥 London–New York overlap: the busiest time"));
        if (list.Count == 0) list.Add(L(lang, "😴 بین سشن‌ها (کم‌تحرک)", "😴 Between sessions (quiet)"));
        return list;
    }

    /// <summary>Phase 145: when gold opens again (Sunday 22:00 UTC), or null when it is open now.</summary>
    public static DateTime? NextOpenUtc(DateTime nowUtc)
    {
        var h = nowUtc.Hour;
        var closed = nowUtc.DayOfWeek == DayOfWeek.Saturday || (nowUtc.DayOfWeek == DayOfWeek.Friday && h >= 21) || (nowUtc.DayOfWeek == DayOfWeek.Sunday && h < 22);
        if (!closed) return null;
        var days = ((int)DayOfWeek.Sunday - (int)nowUtc.DayOfWeek + 7) % 7;
        return nowUtc.Date.AddDays(days).AddHours(22);
    }

    /// <summary>"1d 11h" / "3h 20m" until a time.</summary>
    public static string Until(DateTime fromUtc, DateTime toUtc, string lang)
    {
        var d = toUtc - fromUtc;
        return d.TotalDays >= 1 ? $"{(int)d.TotalDays}" + L(lang, " روز ", "d ") + $"{d.Hours}" + L(lang, " ساعت", "h")
             : $"{(int)d.TotalHours}" + L(lang, " ساعت ", "h ") + $"{d.Minutes}" + L(lang, " دقیقه", "m");
    }

    /// <summary>The day's open, high, low and last price from the candles since <paramref name="dayStartUtc"/>.</summary>
    public static (double Open, double High, double Low, double Last)? DayRange(IReadOnlyList<Candle> candles, DateTime dayStartUtc)
    {
        var today = candles.Where(c => c.TimeUtc >= dayStartUtc).ToList();
        if (today.Count == 0) return null;
        return (today[0].Open, today.Max(c => c.High), today.Min(c => c.Low), today[^1].Close);
    }

    // ---------------------------------------------------------------- Phase 94: AI quick questions

    public static readonly (string Fa, string En)[] QuickQuestions =
    [
        ("📈 امروز طلا چطور است؟", "📈 How is gold doing today?"),
        ("🧭 SMC چیست؟ ساده بگو", "🧭 What is SMC, in simple words?"),
        ("🛡 ریسک هر معامله چقدر باشد؟", "🛡 How much should I risk per trade?"),
        ("📰 خبرهای این هفته چه اثری دارند؟", "📰 How could this week's news move gold?"),
    ];

    // ---------------------------------------------------------------- Phase 92: lot size by buttons

    public static readonly double[] AccountChoices = [100, 500, 1000, 5000, 10000, 50000];
    public static readonly double[] RiskChoices = [0.5, 1, 2];

    // ---------------------------------------------------------------- Phase 108: reset settings

    /// <summary>Switches, filters and quiet hours back to the defaults (language, zone, lots, alerts and journal stay).</summary>
    public static void ResetSettings(Subscriber s)
    {
        s.CryptoOff = s.DailyCloseOff = s.MorningOff = s.PromosOff = s.LossStopOff = s.LessonsOff = s.AiNewsOff = false;
        s.ProgressOff = s.PhotoOff = s.WeeklyOff = s.SessionPing = s.NewsSkip = false;
        s.QuietFrom = s.QuietTo = null;
        s.MinScore = s.MaxPerDay = 0;
        s.OnlySide = s.OnlyOrder = null;
        s.MonthlyGoalR = 0;
    }

    // ---------------------------------------------------------------- Phases 121–122: monthly goal

    public static readonly int[] GoalChoices = [0, 5, 10, 20];

    /// <summary>The next choice when the goal button is tapped (0 → 5 → 10 → 20 → 0).</summary>
    public static int NextGoal(int goal) => GoalChoices[(Array.IndexOf(GoalChoices, goal) + 1) % GoalChoices.Length];

    /// <summary>R of the member's taken trades closed in [from, to).</summary>
    public static double TakenR(Subscriber u, IReadOnlyList<Signal> all, DateTime fromUtc, DateTime toUtc) =>
        all.Where(s => !s.IsDemo && u.Journal.TryGetValue(s.Id, out var t) && t && s.Status == SignalStatus.Closed && s.ResultR is not null
                       && (s.TradeClosedUtc ?? s.CreatedUtc) >= fromUtc && (s.TradeClosedUtc ?? s.CreatedUtc) < toUtc).Sum(s => s.ResultR!.Value);

    /// <summary>Phase 126: the month key ("yyyy-MM") when this month's goal is reached and not yet celebrated, else null.</summary>
    public static string? GoalJustReached(Subscriber u, IReadOnlyList<Signal> all, DateTime nowUtc)
    {
        if (u.MonthlyGoalR <= 0) return null;
        var key = nowUtc.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        if (u.LastGoalFor == key) return null;
        var start = new DateTime(nowUtc.Year, nowUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        return TakenR(u, all, start, start.AddMonths(1)) >= u.MonthlyGoalR ? key : null;
    }

    /// <summary>A 10-cell bar: ▰▰▰▱▱▱▱▱▱▱.</summary>
    public static string Bar(double part)
    {
        var full = (int)Math.Round(Math.Clamp(part, 0, 1) * 10);
        return new string('▰', full) + new string('▱', 10 - full);
    }

    /// <summary>Taken trades closed in [from, to) against the goal, or null when no goal is set.</summary>
    public static string? GoalLine(Subscriber u, IReadOnlyList<Signal> all, DateTime fromUtc, DateTime toUtc, string lang)
    {
        if (u.MonthlyGoalR <= 0) return null;
        var r = TakenR(u, all, fromUtc, toUtc);
        var pct = (int)Math.Round(100 * Math.Max(r, 0) / u.MonthlyGoalR);
        var done = r >= u.MonthlyGoalR;
        return L(lang, $"🎯 هدف ماه: {R(r)} از +{u.MonthlyGoalR}R {Bar(r / u.MonthlyGoalR)} {pct}٪" + (done ? " ✅ رسیدید!" : ""),
                       $"🎯 Monthly goal: {R(r)} of +{u.MonthlyGoalR}R {Bar(r / u.MonthlyGoalR)} {pct}%" + (done ? " ✅ reached!" : ""));
    }

    // ---------------------------------------------------------------- Phase 98: FAQ

    public static readonly (string QFa, string QEn, string AFa, string AEn)[] Faq =
    [
        ("سیگنال‌ها چطور می‌آیند؟", "How do signals arrive?",
         "ربات هر ۱۵ دقیقه بازار را بررسی می‌کند. وقتی ستاپ خوب پیدا شود، سیگنال با ورود، حد ضرر (SL) و ۳ حد سود (TP) خودکار برایتان می‌آید؛ بعد هر تغییر (TP خورد، SL، لغو) هم خبر داده می‌شود.",
         "The bot checks the market every 15 minutes. When it finds a good setup, the signal with entry, stop loss (SL) and 3 take-profits (TP) comes to you automatically; every change after that (TP hit, SL, cancel) is sent too."),
        ("با TP1، TP2 و TP3 چه کنم؟", "What do I do at TP1, TP2 and TP3?",
         "در TP1 نیمی از حجم را ببندید و SL را به نقطهٔ ورود ببرید (بی‌خطر). در TP2 حدود ۳۰٪ دیگر را ببندید و SL را به TP1 ببرید. باقی را تا TP3 نگه دارید. ربات با لات شما دقیق می‌گوید چند لات ببندید.",
         "At TP1 close half and move the SL to entry (risk-free). At TP2 close about 30% more and move the SL to TP1. Keep the rest for TP3. The bot tells you exactly how many lots to close with your lot size."),
        ("لیمیت و مارکت یعنی چه؟", "What are limit and market orders?",
         "مارکت: همین حالا با قیمت فعلی وارد شوید. لیمیت (BUY LIMIT / SELL LIMIT): سفارش را روی قیمت ورود بگذارید تا وقتی قیمت به آن رسید پر شود.",
         "Market: enter now at the current price. Limit (BUY LIMIT / SELL LIMIT): place the order at the entry price; it fills when price gets there."),
        ("اگر لیمیت پر نشود؟", "What if a limit order never fills?",
         "بعد از مدتی منقضی می‌شود و پیام «منقضی شد» می‌آید. اگر برایش اعتبار داده بودید، ۱ سیگنال به حسابتان برمی‌گردد.",
         "It expires after a while and you get an «expired» message. If you paid a signal for it, 1 signal is given back to you."),
        ("چطور پرداخت کنم؟", "How do I pay?",
         "از «💎 خرید سیگنال»: با Telegram Stars (کارت بانکی، Apple Pay، Google Pay) فوراً فعال می‌شود، یا با USDT که بعد از تأیید مدیر فعال می‌شود. می‌توانید برای دوستتان هم هدیه بخرید.",
         "From «💎 Buy signals»: Telegram Stars (card, Apple Pay, Google Pay) activate at once, or USDT, active after the admin checks it. You can also buy a gift for a friend."),
        ("سود تضمینی است؟", "Is profit guaranteed?",
         "نه. هیچ سیگنالی تضمینی نیست؛ باخت هم بخشی از ترید است. ریسک هر معامله را کم نگه دارید (۰٫۵ تا ۱٪ حساب) و نتیجهٔ واقعی ربات را در «📊 نتیجهٔ واقعی» ببینید.",
         "No. No signal is guaranteed; losses are part of trading. Keep the risk per trade small (0.5–1% of the account) and see the bot's real record in «📊 Real results»."),
        ("حجم لات من چطور حساب می‌شود؟", "How is my lot size worked out?",
         "در «📦 حجم لات من» اندازهٔ حساب و درصد ریسک را بزنید. ربات برای هر سیگنال از فاصلهٔ ورود تا SL حساب می‌کند چند لات بگیرید تا فقط همان درصد را ریسک کنید.",
         "In «📦 My lot size» pick your account size and risk %. For every signal the bot uses the distance from entry to SL to work out how many lots risk exactly that %."),
    ];

    // ---------------------------------------------------------------- Phase 99: what's new

    public const string WhatsNewFa =
        "🆕 <b>تازه‌های ربات</b>\n\n" +
        "📊 «بازار الان» و 📅 «تقویم خبر» در منو\n" +
        "🎯 فیلتر سیگنال: فقط سیگنال‌های قوی، بدون وقت خبر، حداکثر روزانه\n" +
        "🌙 ساعت آرام: پیام‌ها شب بی‌صدا می‌آیند\n" +
        "📋 کپی ورود / SL / TP با یک دکمه\n" +
        "🧠 «چرا این سیگنال؟»، تحلیل عکس چارت، نظر AI دربارهٔ معاملات شما\n" +
        "🏆 جدول هفته و 📅 گزارش هفتگی شما\n" +
        "🎁 خرید سیگنال هدیه برای دوستان\n" +
        "👍👎 نظر دادن به سیگنال‌ها\n" +
        "📌 «سیگنال‌های باز»: هر سیگنال باز الان چند R است\n" +
        "📊 «تحلیل معاملات من»: بهترین سشن، روز و ماه شما\n" +
        "🔥 برد و باخت پشت سر هم در «معاملات من»\n" +
        "💎 سیگنال فقط وقتی به TP1 برسد حساب می‌شود\n" +
        "₿ سیگنال بیت‌کوین با نصف ریسک\n" +
        "🎯 هدف ماهانه (در ⚙️ تنظیمات) با نوار پیشرفت و پیام تبریک\n" +
        "📝 علامت زدن سیگنال‌های قبلی و 🗓 جدول ۳۰ روز";

    public const string WhatsNewEn =
        "🆕 <b>What's new</b>\n\n" +
        "📊 «Market now» and 📅 «News calendar» in the menu\n" +
        "🎯 Signal filter: only strong signals, not at news time, daily maximum\n" +
        "🌙 Quiet hours: messages arrive without sound at night\n" +
        "📋 Copy entry / SL / TP with one tap\n" +
        "🧠 «Why this signal?», chart screenshot analysis, AI review of your trades\n" +
        "🏆 Weekly leaderboard and 📅 your weekly report\n" +
        "🎁 Buy signals as a gift for friends\n" +
        "👍👎 Rate the signals\n" +
        "📌 «Open signals»: how many R each open signal is right now\n" +
        "📊 «My breakdown»: your best session, day and month\n" +
        "🔥 Win and loss streaks in «My trades»\n" +
        "💎 A signal only counts when it reaches TP1\n" +
        "₿ Bitcoin signals at half risk\n" +
        "🎯 A monthly goal (in ⚙️ Settings) with a progress bar and a well-done note\n" +
        "📝 Mark earlier signals and the 🗓 30-day leaderboard";

    // ---------------------------------------------------------------- Phase 136: update note

    /// <summary>Change this (and the texts) with each update: every member gets the note once.</summary>
    public const string UpdateVersion = "2026-12-05";

    public const string UpdateNoteFa =
        "🆕 <b>ربات به‌روز شد! تازه‌ها:</b>\n\n" +
        "📶 اگر اینترنت لحظه‌ای قطع شود، سیگنال دوباره برایتان فرستاده می‌شود؛ اگر هرگز نرسد، از حسابتان کم نمی‌شود.\n" +
        "🔓 «📊 بازار الان» در آخر هفته می‌گوید طلا کی دوباره باز می‌شود.\n\n" +
        "<b>یادآوری از قبل:</b>\n" +
        "💎 <b>سیگنال فقط با سود حساب می‌شود:</b> اگر سیگنالی به TP1 نرسد، به حساب شما برمی‌گردد.\n" +
        "₿ <b>سیگنال بیت‌کوین (BTC/USD)</b> اضافه شد؛ با نصف ریسک همیشگی (خاموش کردن: ⚙️).\n" +
        "📌 «سیگنال‌های باز»: هر سیگنال باز الان چند R است و حجم شما\n" +
        "📊 «تحلیل معاملات من»: بهترین سشن، روز و ماه شما\n" +
        "🎯 هدف ماهانه با نوار پیشرفت (⚙️ تنظیمات)\n" +
        "📝 علامت زدن سیگنال‌های قبلی و 🗓 جدول ۳۰ روز\n" +
        "🔥 برد و باخت پشت سر هم در «معاملات من»\n" +
        "⚡ دکمه‌ها با اینترنت ضعیف هم بهتر کار می‌کنند.";

    public const string UpdateNoteEn =
        "🆕 <b>The bot was updated! What's new:</b>\n\n" +
        "📶 If the internet drops for a moment, the signal is sent to you again; if it never arrives, it is not taken from your balance.\n" +
        "🔓 «📊 Market now» says when gold opens again at the weekend.\n\n" +
        "<b>Reminder:</b>\n" +
        "💎 <b>A signal only counts when it wins:</b> if it does not reach TP1, you get it back.\n" +
        "₿ <b>Bitcoin signals (BTC/USD)</b> are here, at half your usual risk (turn off: ⚙️).\n" +
        "📌 «Open signals»: how many R each open signal is now, and your size\n" +
        "📊 «My breakdown»: your best session, day and month\n" +
        "🎯 A monthly goal with a progress bar (⚙️ Settings)\n" +
        "📝 Mark earlier signals and the 🗓 30-day leaderboard\n" +
        "🔥 Win and loss streaks in «My trades»\n" +
        "⚡ Buttons work better on a weak connection.";

    // ---------------------------------------------------------------- Phase 96: loyalty

    public static readonly int[] LoyaltyMilestones = [30, 100, 365];

    /// <summary>The milestone (days with the bot) to thank the user for now, or null. Only within 3 days of it, so old users are not all thanked at once.</summary>
    public static int? LoyaltyDue(Subscriber u, DateTime nowUtc)
    {
        var days = (nowUtc - u.JoinedUtc).TotalDays;
        foreach (var m in LoyaltyMilestones)
            if (days >= m && days < m + 3 && u.LoyaltyDays < m) return m;
        return null;
    }

    // ---------------------------------------------------------------- Phase 80: copy button

    /// <summary>The signal's numbers in one line, for pasting into MT5 or a notes app.</summary>
    public static string CopyText(Signal s)
    {
        string P(double v) => v.ToString(v >= 1000 ? "0.##" : "0.####", CultureInfo.InvariantCulture);
        var type = s.OrderType == OrderType.Market ? "" : " " + s.OrderType.ToString().ToUpperInvariant();
        return $"{DisplayMarket(s)} {(s.Side == Side.Buy ? "BUY" : "SELL")}{type} {P(s.Entry)} SL {P(s.StopLoss)} TP1 {P(s.Tp1)} TP2 {P(s.Tp2)} TP3 {P(s.Tp3)}";
    }

    // ---------------------------------------------------------------- Phase 77: quiet hours

    /// <summary>Is <paramref name="hour"/> (the user's local hour) inside the quiet hours? Works across midnight.</summary>
    public static bool InQuiet(int? from, int? to, int hour)
    {
        if (from is not { } f || to is not { } t || f == t) return false;
        return f < t ? hour >= f && hour < t : hour >= f || hour < t;
    }

    public static readonly (int From, int To)[] QuietChoices = [(22, 7), (23, 8), (0, 8), (21, 6)];

    public static string QuietName(int? from, int? to, string lang) =>
        from is { } f && to is { } t ? $"{f:00}:00–{t:00}:00" : L(lang, "خاموش", "off");

    // ---------------------------------------------------------------- Phases 84–86: personal signal filters

    public static readonly int[] ScoreChoices = [0, 80, 85];
    public static readonly int[] MaxChoices = [0, 1, 2, 3];

    /// <summary>Why the user's own filters hold this signal back ("score", "news", "max"), or null when it goes out.</summary>
    public static string? FilteredOut(Subscriber u, Signal signal, IEnumerable<Signal> all, IEnumerable<NewsEvent> events, DateTime nowUtc, DateTime dayStartUtc)
    {
        if (u.MinScore > 0 && signal.Score < u.MinScore) return "score";
        if (u.OnlySide == "buy" && signal.Side != Side.Buy || u.OnlySide == "sell" && signal.Side != Side.Sell) return "side";
        if (u.OnlyOrder == "market" && signal.OrderType != OrderType.Market || u.OnlyOrder == "limit" && signal.OrderType != OrderType.Limit) return "order";
        if (u.NewsSkip && events.Any(e => NewsFilter.IsHighImpactUsd(e) && Math.Abs((e.TimeUtc - nowUtc).TotalMinutes) <= 60)) return "news";
        if (u.MaxPerDay > 0 && all.Count(s => !s.IsDemo && s.Id != signal.Id && s.SentTo.Contains(u.ChatId) && s.CreatedUtc >= dayStartUtc) >= u.MaxPerDay) return "max";
        return null;
    }

    public static string FilterSummary(Subscriber u, string lang) =>
        (u.MinScore > 0 ? L(lang, $"امتیاز ≥{u.MinScore}", $"score ≥{u.MinScore}") : L(lang, "همهٔ سیگنال‌ها", "all signals")) +
        (u.OnlySide == "buy" ? L(lang, "، فقط خرید", ", buy only") : u.OnlySide == "sell" ? L(lang, "، فقط فروش", ", sell only") : "") +
        (u.OnlyOrder == "market" ? L(lang, "، فقط مارکت", ", market only") : u.OnlyOrder == "limit" ? L(lang, "، فقط لیمیت", ", limit only") : "") +
        (u.NewsSkip ? L(lang, "، بدون وقت خبر", ", not at news time") : "") +
        (u.MaxPerDay > 0 ? L(lang, $"، حداکثر {u.MaxPerDay} در روز", $", max {u.MaxPerDay} a day") : "");

    // ---------------------------------------------------------------- Phase 89: share a win

    /// <summary>A Telegram share link: the user's result + their own invite link (so friends who join count for them).</summary>
    public static string ShareUrl(Signal s, string inviteLink, string lang)
    {
        var r = (s.ResultR ?? 0).ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture);
        var text = L(lang, $"🟡 با سیگنال {DisplayMarket(s)} #{s.Id} نتیجهٔ {r}R گرفتم. تو هم امتحان کن:", $"🟡 I made {r}R on the {DisplayMarket(s)} signal #{s.Id}. Try it too:");
        return $"https://t.me/share/url?url={Uri.EscapeDataString(inviteLink)}&text={Uri.EscapeDataString(text)}";
    }

    // ---------------------------------------------------------------- Phase 81: rate a signal

    public static bool Skipped(Subscriber u, long signalId) => u.Journal.TryGetValue(signalId, out var took) && !took;

    public static string RateButtons(long signalId, string lang, string? shareUrl = null)
    {
        var rows = new List<object[]>
        {
            new object[]
            {
                new { text = L(lang, "👍 سیگنال خوبی بود", "👍 Good signal"), callback_data = $"rt:u:{signalId}" },
                new { text = L(lang, "👎 خوب نبود", "👎 Not good"), callback_data = $"rt:d:{signalId}" },
            },
        };
        if (shareUrl is not null) rows.Add([new { text = L(lang, "📤 نتیجه را با دوستان شریک کنید", "📤 Share your win with friends"), url = shareUrl }]);
        return System.Text.Json.JsonSerializer.Serialize(new { inline_keyboard = rows });
    }

    /// <summary>👍 and 👎 of signals that closed since <paramref name="fromUtc"/>.</summary>
    public static (int Up, int Down) Ratings(IEnumerable<Signal> all, DateTime fromUtc)
    {
        var votes = all.Where(s => s.ClosedUtc >= fromUtc).SelectMany(s => s.Ratings.Values).ToList();
        return (votes.Count(v => v), votes.Count(v => !v));
    }

    // ---------------------------------------------------------------- Phase 83: "your week"

    /// <summary>The Sunday summary of the trades the user marked «✅ I took it». Null when there were none.</summary>
    public static string? WeekText(Subscriber u, IReadOnlyList<Signal> all, IEnumerable<Subscriber> everyone, DateTime fromUtc, string lang, bool month = false)
    {
        var mine = all.Where(s => !s.IsDemo && s.Status == SignalStatus.Closed && s.ResultR is not null && s.ClosedUtc >= fromUtc
                                  && u.Journal.TryGetValue(s.Id, out var took) && took).ToList();
        if (mine.Count == 0) return null;
        var wins = mine.Count(s => s.ResultR > 0.05);
        var losses = mine.Count(s => s.ResultR < -0.05);
        var total = mine.Sum(s => s.ResultR!.Value);
        var rank = Ranking(everyone, all, fromUtc);
        var place = rank.FindIndex(x => x.User.ChatId == u.ChatId) + 1;
        var sb = new StringBuilder(month ? L(lang, "🗓 <b>ماه شما</b>\n\n", "🗓 <b>Your month</b>\n\n") : L(lang, "📅 <b>هفتهٔ شما</b>\n\n", "📅 <b>Your week</b>\n\n"));
        sb.AppendLine(L(lang, $"معامله‌های بسته‌شده: <b>{mine.Count}</b> ({wins} برد، {losses} باخت)", $"Closed trades: <b>{mine.Count}</b> ({wins} won, {losses} lost)"));
        sb.AppendLine(L(lang, $"نتیجه: <b>{R(total)}</b>", $"Result: <b>{R(total)}</b>"));
        if (u.AccountSize is { } size)
        {
            var money = (total * u.RiskPercent / 100 * size).ToString("+0;-0;0", CultureInfo.InvariantCulture);
            sb.AppendLine(L(lang, $"💵 با ریسک {u.RiskPercent:0.##}٪ ≈ <b>{money} دالر</b>", $"💵 At {u.RiskPercent:0.##}% risk ≈ <b>${money}</b>"));
        }
        if (place > 0 && !month) sb.AppendLine(L(lang, $"🏆 رتبهٔ شما در جدول هفته: <b>{place}</b> از {rank.Count}", $"🏆 Your place on the weekly board: <b>{place}</b> of {rank.Count}"));
        if (month && GoalLine(u, all, fromUtc, fromUtc.AddMonths(1), lang) is { } goalLine) sb.AppendLine(goalLine);
        if (month && place > 0) sb.AppendLine(L(lang, $"🏆 رتبهٔ شما در این ماه: <b>{place}</b> از {rank.Count}", $"🏆 Your place this month: <b>{place}</b> of {rank.Count}"));
        sb.Append(total >= 0 ? L(lang, "\nآفرین! با همین نظم ادامه دهید.", "\nWell done! Keep the same discipline.")
                             : month ? L(lang, "\nماه سختی بود؛ ریسک را کوچک نگه دارید، ماه بعد فرصت تازه است.", "\nA hard month; keep the risk small, next month is a new chance.")
                                     : L(lang, "\nهفتهٔ سختی بود؛ ریسک را کوچک نگه دارید، هفتهٔ بعد فرصت تازه است.", "\nA hard week; keep the risk small, next week is a new chance."));
        return sb.ToString();
    }

    // ---------------------------------------------------------------- Phase 70: weekly leaderboard

    /// <summary>A name that is not fully shown: first letter + *** + the last 2 digits of the chat ID.</summary>
    public static string Mask(Subscriber u)
    {
        var n = u.Name.Trim();
        var first = n.Length == 0 || char.IsSurrogate(n[0]) || !char.IsLetterOrDigit(n[0]) ? "★" : n[..1];
        return first + "***" + (Math.Abs(u.ChatId) % 100).ToString("00", CultureInfo.InvariantCulture);
    }

    /// <summary>Members ranked by the R of the trades they marked «✅ I took it» that closed since <paramref name="fromUtc"/>.</summary>
    public static List<(Subscriber User, double R, int Trades)> Ranking(IEnumerable<Subscriber> users, IEnumerable<Signal> all, DateTime fromUtc)
    {
        var closed = all.Where(s => !s.IsDemo && s.Status == SignalStatus.Closed && s.ResultR is not null && s.ClosedUtc >= fromUtc)
            .ToDictionary(s => s.Id, s => s.ResultR!.Value);
        return users
            .Select(u => (User: u, List: u.Journal.Where(j => j.Value && closed.ContainsKey(j.Key)).Select(j => closed[j.Key]).ToList()))
            .Where(x => x.List.Count > 0)
            .Select(x => (x.User, R: Math.Round(x.List.Sum(), 2), Trades: x.List.Count))
            .OrderByDescending(x => x.R).ThenByDescending(x => x.Trades).ToList();
    }

    public static string LeaderboardText(IEnumerable<Subscriber> users, IEnumerable<Signal> all, DateTime fromUtc, long viewer, string lang, bool month = false)
    {
        var rank = Ranking(users, all, fromUtc);
        var sb = new StringBuilder(month ? L(lang, "🗓 <b>جدول ۳۰ روز گذشته</b>\n", "🗓 <b>Last 30 days leaderboard</b>\n")
                                         : L(lang, "🏆 <b>جدول ۷ روز گذشته</b>\n", "🏆 <b>Last 7 days leaderboard</b>\n"));
        sb.AppendLine(L(lang, "<i>فقط معامله‌هایی که با «✅ گرفتم» ثبت شده‌اند؛ نام‌ها نیمه‌پنهان.</i>\n",
                              "<i>Only trades marked «✅ I took it»; names are partly hidden.</i>\n"));
        if (rank.Count == 0)
        {
            sb.AppendLine(month ? L(lang, "هنوز کسی در ۳۰ روز گذشته معامله‌ای ثبت نکرده. زیر سیگنال‌ها «✅ گرفتم» را بزنید تا در جدول باشید.",
                                          "Nobody has marked a closed trade in the last 30 days. Tap «✅ I took it» under signals to be on the board.")
                                : L(lang, "هنوز کسی این هفته معامله‌ای ثبت نکرده. زیر سیگنال‌ها «✅ گرفتم» را بزنید تا در جدول باشید.",
                                          "Nobody has marked a closed trade this week yet. Tap «✅ I took it» under signals to be on the board."));
            return sb.ToString();
        }
        string[] medals = ["🥇", "🥈", "🥉"];
        for (var i = 0; i < Math.Min(10, rank.Count); i++)
        {
            var (u, r, n) = rank[i];
            var me = u.ChatId == viewer ? L(lang, " ← شما", " ← you") : "";
            sb.AppendLine($"{(i < 3 ? medals[i] : $"{i + 1}.")} {Mask(u)} — <b>{R(r)}</b> ({n}){me}");
        }
        var mine = rank.FindIndex(x => x.User.ChatId == viewer);
        if (mine >= 10) sb.AppendLine($"…\n{mine + 1}. {Mask(rank[mine].User)} — <b>{R(rank[mine].R)}</b> ({rank[mine].Trades})" + L(lang, " ← شما", " ← you"));
        else if (mine < 0) sb.AppendLine(month ? L(lang, "\nشما در ۳۰ روز گذشته معامله‌ای ثبت نکرده‌اید.", "\nYou have no marked trades in the last 30 days.")
                                               : L(lang, "\nشما این هفته معامله‌ای ثبت نکرده‌اید.", "\nYou have no marked trades this week."));
        return sb.ToString();
    }

    // ---------------------------------------------------------------- Phase 71: breakeven / trailing reminders

    /// <summary>
    /// "tp1" when an open trade is 70% of the way to TP1 (get ready to close half and move the stop to entry),
    /// "tp3" when it is 70% of the way from TP2 to TP3 (trail the stop). Each only once per signal.
    /// </summary>
    public static string? ProgressNote(Signal s, double price)
    {
        if (s.IsDemo) return null;
        if (s.Status == SignalStatus.Pending)
        {
            // Phase 101: a limit order: price within a quarter of the stop distance from the entry.
            var risk = Math.Abs(s.Entry - s.StopLoss);
            return !s.NearEntryNoted && risk > 0 && Math.Abs(price - s.Entry) <= 0.25 * risk ? "entry" : null;
        }
        if (s.Status != SignalStatus.Active) return null;
        double from, to;
        string key;
        if (s.TpHit == 0 && !s.NearTp1Noted) { from = s.Entry; to = s.Tp1; key = "tp1"; }
        else if (s.TpHit == 2 && !s.NearTp3Noted) { from = s.Tp2; to = s.Tp3; key = "tp3"; }
        else return null;
        var span = to - from; // negative for a sell, so the ratio works for both sides
        if (Math.Abs(span) < 1e-9) return null;
        var progress = (price - from) / span;
        return progress >= 0.7 && progress < 1 ? key : null;
    }

    public static string ProgressText(Signal s, string note, string lang)
    {
        var head = $"⏳ #{s.Id} {DisplayMarket(s)} {(s.Side == Side.Buy ? "BUY" : "SELL")}";
        if (note == "entry")
            return L(lang, $"{head} LIMIT — <b>قیمت نزدیک ورود است</b> ({s.Entry.ToString("0.##", CultureInfo.InvariantCulture)}).\nاگر سفارش لیمیت را هنوز نگذاشته‌اید، همین حالا بگذارید (با SL {s.StopLoss.ToString("0.##", CultureInfo.InvariantCulture)}).",
                           $"{head} LIMIT — <b>price is close to the entry</b> ({s.Entry.ToString("0.##", CultureInfo.InvariantCulture)}).\nIf you haven't placed the limit order yet, do it now (SL {s.StopLoss.ToString("0.##", CultureInfo.InvariantCulture)}).");
        return note == "tp1"
            ? L(lang, $"{head} — <b>نزدیک TP1</b> ({s.Tp1.ToString("0.##", CultureInfo.InvariantCulture)}).\nآماده باشید: وقتی TP1 خورد، نیمی را ببندید و حد ضرر را به نقطهٔ ورود ببرید (بریک‌ایون) تا معامله بی‌خطر شود.",
                      $"{head} — <b>close to TP1</b> ({s.Tp1.ToString("0.##", CultureInfo.InvariantCulture)}).\nGet ready: when TP1 hits, close half and move your stop to entry (breakeven) so the trade can't lose.")
            : L(lang, $"{head} — <b>نزدیک TP3</b> ({s.Tp3.ToString("0.##", CultureInfo.InvariantCulture)}).\nحد ضرر را پشت قیمت بکشید (تریلینگ)، مثلاً به TP2، تا بیشتر سود قفل شود.",
                      $"{head} — <b>close to TP3</b> ({s.Tp3.ToString("0.##", CultureInfo.InvariantCulture)}).\nTrail your stop behind price, e.g. to TP2, to lock in more profit.");
    }

    // ---------------------------------------------------------------- Phase 56: targeted broadcast

    public static readonly string[] Audiences = ["all", "vip", "trial", "paying", "inactive"];

    public static string AudienceName(string group) => group switch
    {
        "vip" => "فقط VIP",
        "trial" => "فقط آزمایشی (هرگز نخریده)",
        "paying" => "همهٔ خریداران",
        "inactive" => "غیرفعال ۱۴ روز",
        _ => "همه",
    };

    public static bool InAudience(Subscriber u, string group, DateTime nowUtc) => group switch
    {
        "vip" => u.IsVip(nowUtc),
        "trial" => !u.IsVip(nowUtc) && u.StarsPaid == 0 && u.UsdPaid == 0,
        "paying" => u.StarsPaid > 0 || u.UsdPaid > 0,
        "inactive" => (u.LastSeenUtc ?? u.JoinedUtc) < nowUtc.AddDays(-14),
        _ => true,
    };

    // ---------------------------------------------------------------- Phase 59: close-half advice

    private static double Lot(double v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);

    /// <summary>
    /// How many lots to close at TP1 (50%) or TP2 (30% of the start), and how many stay open, for a position of
    /// <paramref name="lots"/>. Returns null when there is nothing to say.
    /// </summary>
    public static (double Close, double Keep)? ClosePlan(double lots, int tp)
    {
        lots = Lot(lots);
        if (lots < 0.01) return null;
        var first = lots < 0.02 ? lots : Math.Max(0.01, Lot(lots * 0.5));
        if (tp == 1) return (first, Lot(lots - first));
        var left = Lot(lots - first);
        if (left < 0.01) return null; // everything was closed at TP1
        var second = Math.Max(0.01, Lot(lots * 0.3));
        if (second >= left || left - second < 0.01) second = left;
        return (second, Lot(left - second));
    }

    public static string? CloseAdvice(double lots, int tp, string lang)
    {
        if (ClosePlan(lots, tp) is not { } p) return null;
        var c = p.Close.ToString("0.00", CultureInfo.InvariantCulture);
        var k = p.Keep.ToString("0.00", CultureInfo.InvariantCulture);
        if (p.Keep < 0.01)
            return L(lang, $"\n\n📦 با لات شما ({lots:0.00}): <b>همهٔ {c} لات</b> را ببندید (لات کوچک‌تر از این تقسیم نمی‌شود).",
                           $"\n\n📦 With your lot ({lots:0.00}): close <b>all {c} lots</b> (it cannot be split smaller).");
        return tp == 1
            ? L(lang, $"\n\n📦 با لات شما ({lots:0.00}): <b>{c} لات ببندید</b>، {k} لات باز بماند و SL را به نقطهٔ ورود ببرید.",
                      $"\n\n📦 With your lot ({lots:0.00}): <b>close {c} lots</b>, keep {k} open and move your SL to entry.")
            : L(lang, $"\n\n📦 <b>{c} لات دیگر ببندید</b>، {k} لات تا TP3 بماند و SL را به TP1 ببرید.",
                      $"\n\n📦 <b>Close {c} more lots</b>, keep {k} for TP3 and move your SL to TP1.");
    }

    /// <summary>Phase 66: crypto partial close in USDT (50% of the position at TP1, 30% at TP2).</summary>
    public static string CryptoCloseAdvice(Signal s, double? riskUsdt, int tp, string lang)
    {
        if (riskUsdt is not { } risk || CryptoSize(risk, s.Entry, s.StopLoss) is not { } c) return "";
        var part = c.PositionUsdt * (tp == 1 ? 0.5 : 0.3);
        var keep = c.PositionUsdt * (tp == 1 ? 0.5 : 0.2);
        string N(double v) => v.ToString("0", CultureInfo.InvariantCulture);
        return tp == 1
            ? L(lang, $"\n\n💵 از پوزیشن {N(c.PositionUsdt)} USDT شما: <b>{N(part)} USDT ببندید</b>، {N(keep)} USDT بماند و حد ضرر را به ورود ببرید.",
                      $"\n\n💵 Of your {N(c.PositionUsdt)} USDT position: <b>close {N(part)} USDT</b>, keep {N(keep)} USDT and move the stop to entry.")
            : L(lang, $"\n\n💵 <b>{N(part)} USDT دیگر ببندید</b>، {N(keep)} USDT تا TP3 بماند و حد ضرر را به TP1 ببرید.",
                      $"\n\n💵 <b>Close {N(part)} USDT more</b>, keep {N(keep)} USDT for TP3 and move the stop to TP1.");
    }

    // ---------------------------------------------------------------- Phase 60: daily loss stop

    /// <summary>Losing signals this user got that closed since <paramref name="dayStartUtc"/> (skipped ones don't count).</summary>
    public static int LossesToday(IEnumerable<Signal> all, Subscriber u, DateTime dayStartUtc) =>
        all.Count(s => !s.IsDemo && s.SentTo.Contains(u.ChatId) && s.Status == SignalStatus.Closed && s.ResultR < -0.05
                       && s.ClosedUtc >= dayStartUtc && !(u.Journal.TryGetValue(s.Id, out var took) && !took));

    public const int LossStopAfter = 2;

    public static bool StoppedToday(IEnumerable<Signal> all, Subscriber u, DateTime dayStartUtc) =>
        !u.LossStopOff && LossesToday(all, u, dayStartUtc) >= LossStopAfter;
}
