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
    public static string JournalText(Subscriber u, IReadOnlyList<Signal> all, string lang)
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
        if (taken.Count > 0)
        {
            sb.AppendLine(L(lang, "\n<b>آخرین معاملات شما:</b>", "\n<b>Your last trades:</b>"));
            foreach (var s in taken.Take(8))
            {
                var result = s.Status == SignalStatus.Closed && s.ResultR is { } r ? (r > 0.05 ? "✅ " : r < -0.05 ? "❌ " : "➖ ") + R(r)
                    : s.IsOpen ? L(lang, "📈 باز", "📈 open") : L(lang, "⚪ فعال نشد", "⚪ not filled");
                sb.AppendLine($"#{s.Id} {Market(s)} {(s.Side == Side.Buy ? "BUY" : "SELL")} — {result}");
            }
        }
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

    // ---------------------------------------------------------------- Phase 80: copy button

    /// <summary>The signal's numbers in one line, for pasting into MT5 or a notes app.</summary>
    public static string CopyText(Signal s)
    {
        string P(double v) => v.ToString(v >= 1000 ? "0.##" : "0.####", CultureInfo.InvariantCulture);
        var type = s.OrderType == OrderType.Market ? "" : " " + s.OrderType.ToString().ToUpperInvariant();
        return $"{Market(s)} {(s.Side == Side.Buy ? "BUY" : "SELL")}{type} {P(s.Entry)} SL {P(s.StopLoss)} TP1 {P(s.Tp1)} TP2 {P(s.Tp2)} TP3 {P(s.Tp3)}";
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
        if (u.NewsSkip && events.Any(e => NewsFilter.IsHighImpactUsd(e) && Math.Abs((e.TimeUtc - nowUtc).TotalMinutes) <= 60)) return "news";
        if (u.MaxPerDay > 0 && all.Count(s => !s.IsDemo && s.Id != signal.Id && s.SentTo.Contains(u.ChatId) && s.CreatedUtc >= dayStartUtc) >= u.MaxPerDay) return "max";
        return null;
    }

    public static string FilterSummary(Subscriber u, string lang) =>
        (u.MinScore > 0 ? L(lang, $"امتیاز ≥{u.MinScore}", $"score ≥{u.MinScore}") : L(lang, "همهٔ سیگنال‌ها", "all signals")) +
        (u.NewsSkip ? L(lang, "، بدون وقت خبر", ", not at news time") : "") +
        (u.MaxPerDay > 0 ? L(lang, $"، حداکثر {u.MaxPerDay} در روز", $", max {u.MaxPerDay} a day") : "");

    // ---------------------------------------------------------------- Phase 89: share a win

    /// <summary>A Telegram share link: the user's result + their own invite link (so friends who join count for them).</summary>
    public static string ShareUrl(Signal s, string inviteLink, string lang)
    {
        var r = (s.ResultR ?? 0).ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture);
        var text = L(lang, $"🟡 با سیگنال {Market(s)} #{s.Id} نتیجهٔ {r}R گرفتم. تو هم امتحان کن:", $"🟡 I made {r}R on the {Market(s)} signal #{s.Id}. Try it too:");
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
    public static string? WeekText(Subscriber u, IReadOnlyList<Signal> all, IEnumerable<Subscriber> everyone, DateTime fromUtc, string lang)
    {
        var mine = all.Where(s => !s.IsDemo && s.Status == SignalStatus.Closed && s.ResultR is not null && s.ClosedUtc >= fromUtc
                                  && u.Journal.TryGetValue(s.Id, out var took) && took).ToList();
        if (mine.Count == 0) return null;
        var wins = mine.Count(s => s.ResultR > 0.05);
        var losses = mine.Count(s => s.ResultR < -0.05);
        var total = mine.Sum(s => s.ResultR!.Value);
        var rank = Ranking(everyone, all, fromUtc);
        var place = rank.FindIndex(x => x.User.ChatId == u.ChatId) + 1;
        var sb = new StringBuilder(L(lang, "📅 <b>هفتهٔ شما</b>\n\n", "📅 <b>Your week</b>\n\n"));
        sb.AppendLine(L(lang, $"معامله‌های بسته‌شده: <b>{mine.Count}</b> ({wins} برد، {losses} باخت)", $"Closed trades: <b>{mine.Count}</b> ({wins} won, {losses} lost)"));
        sb.AppendLine(L(lang, $"نتیجه: <b>{R(total)}</b>", $"Result: <b>{R(total)}</b>"));
        if (u.AccountSize is { } size)
        {
            var money = (total * u.RiskPercent / 100 * size).ToString("+0;-0;0", CultureInfo.InvariantCulture);
            sb.AppendLine(L(lang, $"💵 با ریسک {u.RiskPercent:0.##}٪ ≈ <b>{money} دالر</b>", $"💵 At {u.RiskPercent:0.##}% risk ≈ <b>${money}</b>"));
        }
        if (place > 0) sb.AppendLine(L(lang, $"🏆 رتبهٔ شما در جدول هفته: <b>{place}</b> از {rank.Count}", $"🏆 Your place on the weekly board: <b>{place}</b> of {rank.Count}"));
        sb.Append(total >= 0 ? L(lang, "\nآفرین! با همین نظم ادامه دهید.", "\nWell done! Keep the same discipline.")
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

    public static string LeaderboardText(IEnumerable<Subscriber> users, IEnumerable<Signal> all, DateTime fromUtc, long viewer, string lang)
    {
        var rank = Ranking(users, all, fromUtc);
        var sb = new StringBuilder(L(lang, "🏆 <b>جدول ۷ روز گذشته</b>\n", "🏆 <b>Last 7 days leaderboard</b>\n"));
        sb.AppendLine(L(lang, "<i>فقط معامله‌هایی که با «✅ گرفتم» ثبت شده‌اند؛ نام‌ها نیمه‌پنهان.</i>\n",
                              "<i>Only trades marked «✅ I took it»; names are partly hidden.</i>\n"));
        if (rank.Count == 0)
        {
            sb.AppendLine(L(lang, "هنوز کسی این هفته معامله‌ای ثبت نکرده. زیر سیگنال‌ها «✅ گرفتم» را بزنید تا در جدول باشید.",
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
        else if (mine < 0) sb.AppendLine(L(lang, "\nشما این هفته معامله‌ای ثبت نکرده‌اید.", "\nYou have no marked trades this week."));
        return sb.ToString();
    }

    // ---------------------------------------------------------------- Phase 71: breakeven / trailing reminders

    /// <summary>
    /// "tp1" when an open trade is 70% of the way to TP1 (get ready to close half and move the stop to entry),
    /// "tp3" when it is 70% of the way from TP2 to TP3 (trail the stop). Each only once per signal.
    /// </summary>
    public static string? ProgressNote(Signal s, double price)
    {
        if (s.Status != SignalStatus.Active || s.IsDemo) return null;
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
        var head = $"⏳ #{s.Id} {Market(s)} {(s.Side == Side.Buy ? "BUY" : "SELL")}";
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
