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

    public static string JournalButtons(long signalId, string lang) => System.Text.Json.JsonSerializer.Serialize(new
    {
        inline_keyboard = new[]
        {
            new[]
            {
                new { text = L(lang, "✅ گرفتم", "✅ I took it"), callback_data = $"uj:t:{signalId}" },
                new { text = L(lang, "❌ نگرفتم", "❌ Skipped"), callback_data = $"uj:s:{signalId}" },
            },
        },
    });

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
