using System.Globalization;
using System.Net;
using System.Text;
using GoldSignal.Core;

namespace GoldSignal.Web.Services;

/// <summary>
/// Phase 166: before an important USD release, what each outcome usually means for gold; after it, how gold
/// really reacted. Nobody can know the number in advance, so this gives scenarios, not a guess.
/// </summary>
public static class NewsScenario
{
    /// <summary>
    /// What a number HIGHER than the forecast usually does to gold: -1 down, +1 up, 0 no number (speeches,
    /// statements: it depends on the tone).
    /// </summary>
    public static int GoldIfHigher(string title)
    {
        var t = title.ToLowerInvariant();
        if (t.Contains("unemployment") || t.Contains("jobless") || t.Contains("claims")) return +1; // more jobless → weaker USD
        string[] strongerUsd =
        [
            "cpi", "ppi", "pce", "inflation", "price index", "earnings", "non-farm", "nonfarm", "employment change",
            "retail sales", "gdp", "ism", "pmi", "jolts", "job openings", "confidence", "sentiment", "durable",
            "funds rate", "interest rate", "housing", "home sales", "industrial production", "adp",
        ];
        return strongerUsd.Any(t.Contains) ? -1 : 0;
    }

    /// <summary>High-impact USD events grouped by release time (several numbers often come out together).</summary>
    public static IEnumerable<IGrouping<DateTime, NewsEvent>> Releases(IEnumerable<NewsEvent> events) =>
        events.Where(NewsFilter.IsHighImpactUsd).GroupBy(e => e.TimeUtc).OrderBy(g => g.Key);

    /// <summary>The message about an hour before the release.</summary>
    public static string BeforeText(IGrouping<DateTime, NewsEvent> release, IReadOnlyList<Candle> m15, SignalSettings s,
        Func<DateTime, string> time)
    {
        var sb = new StringBuilder($"📰 <b>خبر مهم ساعت {time(release.Key)}</b> — سناریوها برای طلا\n");
        foreach (var e in release)
        {
            sb.Append("\n• <b>").Append(WebUtility.HtmlEncode(e.Title)).Append("</b>");
            if (!string.IsNullOrEmpty(e.Forecast) || !string.IsNullOrEmpty(e.Previous))
                sb.Append($" (پیش‌بینی: {Show(e.Forecast)}، قبلی: {Show(e.Previous)})");
            sb.AppendLine();
            switch (GoldIfHigher(e.Title))
            {
                case -1:
                    sb.AppendLine($"  🔺 بیشتر از {Show(e.Forecast)} → دلار قوی‌تر → طلا معمولاً <b>پایین</b> 🔴");
                    sb.AppendLine($"  🔻 کمتر از {Show(e.Forecast)} → دلار ضعیف‌تر → طلا معمولاً <b>بالا</b> 🟢");
                    break;
                case +1:
                    sb.AppendLine($"  🔺 بیشتر از {Show(e.Forecast)} → اقتصاد ضعیف‌تر → طلا معمولاً <b>بالا</b> 🟢");
                    sb.AppendLine($"  🔻 کمتر از {Show(e.Forecast)} → اقتصاد قوی‌تر → طلا معمولاً <b>پایین</b> 🔴");
                    break;
                default:
                    sb.AppendLine("  🦅 لحن سخت‌گیرانه (نرخ بالا می‌ماند) → طلا معمولاً <b>پایین</b> 🔴");
                    sb.AppendLine("  🕊 لحن نرم (کاهش نرخ) → طلا معمولاً <b>بالا</b> 🟢");
                    break;
            }
            sb.AppendLine("  ➖ نزدیک پیش‌بینی → حرکت کوچک، معمولاً در جهت روند");
        }

        if (m15.Count > 50)
        {
            var h1 = Smc.Structure(CandleMath.Aggregate(m15, Timeframe.H1), s.SwingStrength, s.ProtectedStructure).Trend;
            var h4 = Smc.Structure(CandleMath.Aggregate(m15, Timeframe.H4), s.SwingStrength, s.ProtectedStructure).Trend;
            sb.AppendLine($"\n📈 روند الان: H1 {Trend(h1)} | H4 {Trend(h4)}");
            sb.AppendLine($"📏 حرکت عادی ۱۵ دقیقه: حدود {Usd(NormalMove(m15))} — خبر اغلب چند برابر آن حرکت می‌دهد.");
        }
        sb.AppendLine($"⏸ ربات از {s.NewsBlackoutBeforeMinutes} دقیقه قبل تا {s.NewsBlackoutAfterMinutes} دقیقه بعد سیگنال نمی‌دهد.");
        sb.Append("⚠️ عدد خبر را کسی از قبل نمی‌داند؛ این سناریوست، نه پیش‌بینی. قبل از خبر حجم را کم کنید یا صبر کنید.");
        return sb.ToString();
    }

    /// <summary>How gold moved from just before the release until now, and which scenario that points to. Null without data.</summary>
    public static string? AfterText(IGrouping<DateTime, NewsEvent> release, IReadOnlyList<Candle> m15, Func<DateTime, string> time)
    {
        var before = m15.LastOrDefault(c => c.TimeUtc.AddMinutes(15) <= release.Key);
        if (before == default || m15[^1].TimeUtc < release.Key) return null;
        var move = m15[^1].Close - before.Close;
        var normal = NormalMove(m15.Where(c => c.TimeUtc <= before.TimeUtc).ToList());
        var times = normal > 0 ? Math.Abs(move) / normal : 0;
        var up = move > 0;

        var sb = new StringBuilder($"📰 <b>واکنش طلا به خبر {time(release.Key)}</b>\n");
        sb.AppendLine($"{(up ? "🟢 بالا" : "🔴 پایین")} {Usd(Math.Abs(move))} (از {P(before.Close)} تا {P(m15[^1].Close)})" +
                      (times >= 0.5 ? $" — حدود {times.ToString("0.#", CultureInfo.InvariantCulture)} برابر حرکت عادی" : ""));
        if (times < 1)
            sb.AppendLine("➖ واکنش کوچک: احتمالاً عدد نزدیک پیش‌بینی بود.");
        else
        {
            sb.AppendLine(up ? "بازار خبر را «دلار ضعیف» خواند." : "بازار خبر را «دلار قوی» خواند.");
            foreach (var e in release.Where(e => GoldIfHigher(e.Title) != 0))
            {
                var higher = (GoldIfHigher(e.Title) > 0) == up;
                sb.AppendLine($"• {WebUtility.HtmlEncode(e.Title)}: احتمالاً {(higher ? "بیشتر" : "کمتر")} از پیش‌بینی ({Show(e.Forecast)})");
            }
        }
        sb.Append("ربات بعد از پایان توقف خبری دوباره ستاپ‌ها را بررسی می‌کند. دنبال قیمت ندوید.");
        return sb.ToString();
    }

    /// <summary>Average 15-minute range of the last 14 candles (the ATR).</summary>
    public static double NormalMove(IReadOnlyList<Candle> m15)
    {
        if (m15.Count < 20) return 0;
        var atr = CandleMath.Atr(m15);
        return atr[^1];
    }

    private static string Show(string? v) => string.IsNullOrWhiteSpace(v) ? "—" : WebUtility.HtmlEncode(v);
    private static string Usd(double v) => v.ToString("0.00", CultureInfo.InvariantCulture) + "$";
    private static string P(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);
    private static string Trend(Direction? d) => d switch { Direction.Bullish => "صعودی ▲", Direction.Bearish => "نزولی ▼", _ => "خنثی" };
}
