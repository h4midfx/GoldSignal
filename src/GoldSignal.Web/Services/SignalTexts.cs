using System.Globalization;
using System.Net;
using System.Text;
using GoldSignal.Core;

namespace GoldSignal.Web.Services;

/// <summary>
/// Signal and trade-update texts for subscribers, in Dari ("fa") or English ("en"), with an optional personal lot size.
/// </summary>
public static class SignalTexts
{
    public static readonly IReadOnlyDictionary<string, string> ReasonsEn = new Dictionary<string, string>
    {
        ["HTF_H1"] = "1-hour trend agrees",
        ["HTF_H4"] = "4-hour trend agrees",
        ["CHOCH"] = "Change of character (CHoCH) on M15",
        ["BOS"] = "Break of structure (BOS) on M15",
        ["SWEEP_SWING"] = "Liquidity above/below the last swing was taken (sweep)",
        ["SWEEP_ASIA"] = "Asian session liquidity was taken",
        ["FVG"] = "Entry in a fair value gap (FVG)",
        ["OB"] = "Fresh order block (OB)",
        ["DISCOUNT"] = "Entry in the discount zone",
        ["PREMIUM"] = "Entry in the premium zone",
        ["KILLZONE_LONDON"] = "London killzone",
        ["KILLZONE_NY"] = "New York killzone",
    };

    public static string L(string lang, string fa, string en) => lang == "en" ? en : fa;

    public static string Disclaimer(string lang) => L(lang,
        "⚠️ سیگنال‌ها مشورهٔ مالی نیستند. معامله با طلا ریسک بالا دارد و ممکن است پول از دست بدهید. نتیجهٔ گذشته تضمین آینده نیست. اول روی حساب دمو امتحان کنید.",
        "⚠️ Signals are not financial advice. Trading is high risk and you can lose money. Past results do not guarantee future results. Try on a demo account first.");

    private static string P(double v, int digits = 2) => WebUtility.HtmlEncode(v.ToString("F" + digits, CultureInfo.InvariantCulture));

    public static bool IsCrypto(Signal s) => s.Symbol.StartsWith("BTC", StringComparison.OrdinalIgnoreCase) || s.Symbol.StartsWith("ETH", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Crypto (USDT) size for a risk in USDT: how many coins, and the position value in USDT. Stop distance in
    /// percent tells the leverage needed (position ÷ margin). Null when the stop is at the entry.
    /// </summary>
    public static (double Coins, double PositionUsdt, double StopPct)? CryptoSize(double riskUsdt, double entry, double stopLoss)
    {
        var dist = Math.Abs(entry - stopLoss);
        if (dist <= 0 || entry <= 0 || riskUsdt <= 0) return null;
        var coins = riskUsdt / dist;
        return (coins, coins * entry, dist / entry * 100);
    }

    /// <summary>Phase 66: for BTC/ETH the size is said in USDT risk and USDT position (futures style), not in lots.</summary>
    public static string CryptoSizeLine(Signal s, double? riskUsdt, string lang)
    {
        var example = riskUsdt is null;
        var risk = riskUsdt ?? 10;
        if (CryptoSize(risk, s.Entry, s.StopLoss) is not { } c) return "";
        var coin = Market(s).Replace("USDT", "").Replace("USD", "");
        string N(double v, string f) => v.ToString(f, CultureInfo.InvariantCulture);
        var line = L(lang,
            $"💵 {(example ? "مثال: " : "")}ریسک <b>{N(risk, "0.##")} USDT</b> ← اندازهٔ پوزیشن <b>{N(c.PositionUsdt, "0")} USDT</b> ({N(c.Coins, "0.#####")} {coin})، فاصلهٔ حد ضرر {N(c.StopPct, "0.##")}٪",
            $"💵 {(example ? "Example: " : "")}risk <b>{N(risk, "0.##")} USDT</b> → position <b>{N(c.PositionUsdt, "0")} USDT</b> ({N(c.Coins, "0.#####")} {coin}), stop {N(c.StopPct, "0.##")}% away");
        if (example) line += L(lang, "\n(ریسک خودتان را با «📦 حجم لات من» بدهید؛ مثلاً حساب 100 و ریسک 2 یعنی 2 USDT)", "\n(Set your own risk with «📦 My lot size», e.g. account 100 and risk 2 = 2 USDT)");
        return line;
    }

    public static string Market(Signal s) => string.IsNullOrEmpty(s.Symbol) ? "XAUUSD" : s.Symbol.Replace("/", "");

    /// <summary>The name members see: crypto as the Bybit USDT perpetual it is priced from (BTCUSDT), others as <see cref="Market"/>.
    /// (The MT5 feed keeps <see cref="Market"/>: brokers call it BTCUSD.)</summary>
    public static string DisplayMarket(Signal s) =>
        IsCrypto(s) && BybitProvider.TickerFor(s.Symbol) is { } t ? t : Market(s);

    /// <summary>The new-signal message for a subscriber. lots/riskMoney: from the user's own account size, if set.</summary>
    /// <summary>
    /// Phase 165: the account is too small for this stop at the chosen risk — it used to say "0.00 lots".
    /// Now: 0.01 is the smallest size, and what it really risks.
    /// </summary>
    public static string SmallAccountLine(Signal s, double riskMoney, string lang)
    {
        var inv = CultureInfo.InvariantCulture;
        var min = Math.Round(Math.Abs(s.Entry - s.StopLoss) * SubscriberBot.ContractSize(s) * 0.01, 2).ToString("0.00", inv);
        var set = riskMoney.ToString("0.00", inv);
        return lang == "en"
            ? $"📦 Your size: <b>0.01 lots</b> (the smallest)\n⚠️ Even 0.01 lots risks ${min} here, more than your ${set}. Trade it with care or skip it."
            : $"📦 حجم شما: <b>0.01 لات</b> (کمترین حجم)\n⚠️ حتی 0.01 لات اینجا {min}$ ریسک دارد، بیشتر از {set}$ شما. با احتیاط یا رد کنید.";
    }

    public static string NewSignal(Signal s, string lang, double? lots = null, double? riskMoney = null, string? expiresLocal = null)
    {
        var buy = s.Side == Side.Buy;
        var d = s.PriceDigits;
        var sb = new StringBuilder();
        var market = DisplayMarket(s);
        if (lang == "en")
        {
            sb.AppendLine($"{(buy ? "🟢" : "🔴")} <b>{(buy ? "BUY" : "SELL")} {market}</b> — {(s.OrderType == OrderType.Market ? "market" : "limit")}");
            sb.AppendLine();
            sb.AppendLine($"Entry: <code>{P(s.Entry, d)}</code>");
            sb.AppendLine($"Stop loss: <code>{P(s.StopLoss, d)}</code>");
            sb.AppendLine($"TP1: <code>{P(s.Tp1, d)}</code> (close 50%)");
            sb.AppendLine($"TP2: <code>{P(s.Tp2, d)}</code> (close 30%)");
            sb.AppendLine($"TP3: <code>{P(s.Tp3, d)}</code> (close 20%)");
            if (IsCrypto(s)) sb.AppendLine(CryptoSizeLine(s, riskMoney, lang));
            else if (lots is { } l && riskMoney is { } m) sb.AppendLine(l >= 0.01
                ? $"📦 Your size: <b>{l.ToString("0.00", CultureInfo.InvariantCulture)} lots</b> (risk ${m.ToString("0.00", CultureInfo.InvariantCulture)})"
                : SmallAccountLine(s, m, lang));
            else sb.AppendLine("📦 Set your account size for your own lot size: /lot");
            sb.AppendLine($"Score: {s.Score}/100\n\nWhy:");
            foreach (var r in s.Reasons) sb.AppendLine("• " + ReasonsEn.GetValueOrDefault(r, r));
            if (expiresLocal is not null) sb.AppendLine($"\n⏳ Limit order valid until {expiresLocal}");
        }
        else
        {
            sb.AppendLine($"{(buy ? "🟢" : "🔴")} <b>سیگنال {(buy ? "خرید" : "فروش")} {market}</b> — {(s.OrderType == OrderType.Market ? "مارکت" : "لیمیت")}");
            sb.AppendLine();
            sb.AppendLine($"ورود: <code>{P(s.Entry, d)}</code>");
            sb.AppendLine($"حد ضرر: <code>{P(s.StopLoss, d)}</code>");
            sb.AppendLine($"حد سود ۱: <code>{P(s.Tp1, d)}</code> (بستن ۵۰٪)");
            sb.AppendLine($"حد سود ۲: <code>{P(s.Tp2, d)}</code> (بستن ۳۰٪)");
            sb.AppendLine($"حد سود ۳: <code>{P(s.Tp3, d)}</code> (بستن ۲۰٪)");
            if (IsCrypto(s)) sb.AppendLine(CryptoSizeLine(s, riskMoney, lang));
            else if (lots is { } l && riskMoney is { } m) sb.AppendLine(l >= 0.01
                ? $"📦 حجم شما: <b>{l.ToString("0.00", CultureInfo.InvariantCulture)} لات</b> (ریسک {m.ToString("0.00", CultureInfo.InvariantCulture)}$)"
                : SmallAccountLine(s, m, lang));
            else sb.AppendLine("📦 برای حجم لات مخصوص خودتان، اندازهٔ حساب را بدهید: /lot");
            sb.AppendLine($"امتیاز: {s.Score}/100\n\nدلایل:");
            foreach (var r in s.Reasons) sb.AppendLine("• " + TelegramNotifier.ReasonsDari.GetValueOrDefault(r, r));
            if (expiresLocal is not null) sb.AppendLine($"\n⏳ اعتبار سفارش لیمیت تا {expiresLocal}");
        }
        sb.AppendLine();
        sb.Append(Disclaimer(lang));
        return sb.ToString();
    }

    /// <summary>What changed in a signal (TP hit, SL, cancelled…) with what to do now, or null when nothing to say.</summary>
    public static string? Change(SignalStatus oldStatus, int oldTpHit, Signal s, string lang)
    {
        if (lang != "en") return TelegramNotifier.DescribeChange(oldStatus, oldTpHit, s);
        if (s.Status == SignalStatus.Closed)
            return s.CloseReason switch
            {
                "tp3" => "🏆 TP3 hit — trade fully closed",
                "sl" => "❌ Stop loss hit",
                _ => s.TpHit >= 2 ? "🔒 Rest of the trade closed at TP1" : "🔒 Rest of the trade closed at entry (break-even)",
            };
        if (s.Status == SignalStatus.Expired) return "⌛ Limit order was not filled and is cancelled";
        if (s.Status == SignalStatus.Cancelled)
            return s.CloseReason == "news" ? "📰 Limit order cancelled because of high-impact news" : "↩️ Price reached TP1 without filling the limit; order cancelled";
        var lines = new List<string>();
        if (oldStatus == SignalStatus.Pending && s.Status == SignalStatus.Active) lines.Add("✅ Limit order filled");
        if (oldTpHit < 1 && s.TpHit >= 1) lines.Add("🎯 TP1 hit — close 50% and move your stop loss to entry");
        if (oldTpHit < 2 && s.TpHit >= 2) lines.Add("🎯 TP2 hit — close another 30% and move your stop loss to TP1");
        return lines.Count > 0 ? string.Join("\n", lines) : null;
    }

    public static string Update(Signal s, string text, string lang)
    {
        if (lang != "en") return TelegramNotifier.UpdateMessage(s, text);
        var result = s.ResultR is { } r ? $"\nResult: {r.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R" : "";
        return $"Signal #{s.Id} {DisplayMarket(s)} ({(s.Side == Side.Buy ? "buy" : "sell")} from {P(s.Entry, s.PriceDigits)})\n{text}{result}";
    }

    /// <summary>"High-impact news soon" warning for someone holding an open trade.</summary>
    public static string NewsWarning(Signal s, string title, int minutes, string lang) => L(lang,
        $"⏰ <b>خبر مهم دالر تا {minutes} دقیقه دیگر</b> ({WebUtility.HtmlEncode(title)})\n⚠️ معاملهٔ #{s.Id} {DisplayMarket(s)} باز است؛ قیمت ممکن است تند حرکت کند. حد ضرر را چک کنید یا بخشی از سود را ببندید.",
        $"⏰ <b>High-impact USD news in {minutes} minutes</b> ({WebUtility.HtmlEncode(title)})\n⚠️ Signal #{s.Id} {DisplayMarket(s)} is still open; price can move fast. Check your stop loss or take some profit.");
}
