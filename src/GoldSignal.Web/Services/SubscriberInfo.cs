using System.Globalization;
using System.Net;
using System.Text;
using GoldSignal.Core;

namespace GoldSignal.Web.Services;

/// <summary>
/// Texts for subscribers: «⏰ when is the next signal?» (what the bot is waiting for right now, per market) and
/// «📘 our strategy» (how a signal is found, in plain words, with the current settings). Dari and English.
/// </summary>
public static class SubscriberInfo
{
    private static string L(string lang, string fa, string en) => lang == "en" ? en : fa;

    private static readonly Dictionary<string, (string Fa, string En)> Why = new()
    {
        ["OK"] = ("✅ ستاپ آماده است", "✅ setup ready"),
        ["NOT_ENOUGH_DATA"] = ("دیتای کافی نیست", "not enough data"),
        ["MARKET_CLOSED"] = ("بازار بسته است", "market closed"),
        ["NEWS"] = ("توقف به‌خاطر خبر مهم", "paused for big news"),
        ["H1_NOT_ALIGNED"] = ("روند ۱ ساعته هم‌جهت نیست", "1-hour trend not in line"),
        ["H4_AGAINST"] = ("روند ۴ ساعته مخالف است", "4-hour trend against it"),
        ["H4_NOT_ALIGNED"] = ("روند ۴ ساعته هم‌جهت نیست", "4-hour trend not in line"),
        ["M15_NOT_ALIGNED"] = ("ساختار ۱۵ دقیقه هم‌جهت نیست", "15-min structure not in line"),
        ["NO_FRESH_BREAK"] = ("منتظر شکست ساختار تازه", "waiting for a fresh break of structure"),
        ["NO_ENTRY_ZONE"] = ("ناحیهٔ ورود پیدا نشد", "no entry zone yet"),
        ["INVALIDATED"] = ("ستاپ باطل شد", "setup cancelled"),
        ["SL_TOO_WIDE"] = ("حد ضرر خیلی بزرگ می‌شد", "stop would be too wide"),
        ["PRICE_AWAY"] = ("قیمت از ناحیهٔ ورود دور است", "price is far from the entry zone"),
        ["LOW_SCORE"] = ("امتیاز ستاپ کم است", "setup score too low"),
        ["NO_SWEEP"] = ("منتظر جمع شدن نقدینگی (Sweep)", "waiting for a liquidity sweep"),
        ["NOT_KILLZONE"] = ("خارج از ساعت‌های اصلی", "outside the main hours"),
    };

    private static readonly Dictionary<string, (string Fa, string En)> Killzones = new()
    {
        ["kz_london"] = ("ساعت‌های اصلی لندن", "London main hours"),
        ["kz_newyork"] = ("ساعت‌های اصلی نیویورک", "New York main hours"),
        ["kz_asia"] = ("ساعت‌های آسیا", "Asia hours"),
    };

    public static string Reason(string? code, string lang) =>
        code is null ? "—" : Why.TryGetValue(code, out var w) ? L(lang, w.Fa, w.En) : code;

    private static string Trend(Direction? d, string lang) => d switch
    {
        Direction.Bullish => L(lang, "صعودی ▲", "up ▲"),
        Direction.Bearish => L(lang, "نزولی ▼", "down ▼"),
        _ => L(lang, "خنثی", "flat"),
    };

    public static string In(TimeSpan t, string lang)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        var h = (int)t.TotalHours;
        var m = t.Minutes;
        return lang == "en"
            ? (h > 0 ? $"in {h}h {m:00}m" : $"in {m} min")
            : (h > 0 ? $"{h} ساعت و {m} دقیقه دیگر" : $"{m} دقیقه دیگر");
    }

    /// <summary>«⏰ Next signal»: market hours, next check, main hours, news pause, and per market what is missing.</summary>
    public static string NextText(string lang, DateTime nowUtc, BotSettings settings, IReadOnlyList<NewsEvent> events,
        IReadOnlyList<Signal> open, EngineResult? gold, IReadOnlyDictionary<string, EngineResult> others, SignalSettings s, string? crypto)
    {
        var sb = new StringBuilder(L(lang, "⏰ <b>سیگنال بعدی کی می‌آید؟</b>\n", "⏰ <b>When is the next signal?</b>\n"));
        sb.AppendLine(L(lang,
            "هیچ‌کس وقت دقیق را نمی‌داند: ربات هر ۱۵ دقیقه بازار را چک می‌کند و فقط وقتی همهٔ شرط‌ها درست باشد سیگنال می‌دهد. کم ولی تمیز.\n",
            "Nobody knows the exact time: the bot checks the market every 15 minutes and only signals when every rule is met. Few but clean.\n"));

        if (!MarketClock.IsMarketOpen(nowUtc))
        {
            var opens = nowUtc;
            for (var i = 0; i < 4 * 24 * 4 && !MarketClock.IsMarketOpen(opens); i++)
                opens = opens.AddMinutes(15 - opens.Minute % 15).AddSeconds(-opens.Second);
            sb.AppendLine(L(lang, $"⛔ بازار بسته است. باز می‌شود: {settings.Date(opens)} {settings.Time(opens)} ({In(opens - nowUtc, lang)})",
                                  $"⛔ The market is closed. It opens {settings.Date(opens)} {settings.Time(opens)} ({In(opens - nowUtc, lang)})"));
            sb.Append(L(lang, $"(زمان‌ها به {settings.Label})", $"(times in {settings.Label})"));
            return sb.ToString();
        }

        var nextCheck = new DateTime(nowUtc.Ticks - nowUtc.Ticks % TimeSpan.FromMinutes(15).Ticks, DateTimeKind.Utc).AddMinutes(15).AddSeconds(20);
        sb.AppendLine(L(lang, $"🔄 بررسی بعدی: <b>{settings.Time(nextCheck)}</b> ({In(nextCheck - nowUtc, lang)})",
                              $"🔄 Next check: <b>{settings.Time(nextCheck)}</b> ({In(nextCheck - nowUtc, lang)})"));

        var zones = MarketClock.Snapshot(nowUtc).Sessions.Where(w => w.IsKillzone && w.Key != "kz_asia").OrderBy(w => w.StartUtc).ToList();
        string Zone(string key) => Killzones.TryGetValue(key, out var z) ? L(lang, z.Fa, z.En) : key;
        if (zones.FirstOrDefault(w => w.IsOpen) is { } now)
            sb.AppendLine(L(lang, $"🎯 الان {Zone(now.Key)} است (بهترین وقت) تا {settings.Time(now.EndUtc)}",
                                  $"🎯 Now: {Zone(now.Key)} (the best time) until {settings.Time(now.EndUtc)}"));
        if (zones.FirstOrDefault(w => w.StartUtc > nowUtc) is { } next)
            sb.AppendLine(L(lang, $"🎯 بعدی: {Zone(next.Key)} {settings.Time(next.StartUtc)}–{settings.Time(next.EndUtc)} ({In(next.StartUtc - nowUtc, lang)})",
                                  $"🎯 Next: {Zone(next.Key)} {settings.Time(next.StartUtc)}–{settings.Time(next.EndUtc)} ({In(next.StartUtc - nowUtc, lang)})"));
        if (!s.KillzoneOnly) sb.AppendLine(L(lang, "(سیگنال بیرون از این ساعت‌ها هم ممکن است.)", "(Signals can also come outside these hours.)"));

        var news = events.Where(NewsFilter.IsHighImpactUsd)
            .FirstOrDefault(e => e.TimeUtc.AddMinutes(s.NewsBlackoutAfterMinutes) > nowUtc && e.TimeUtc < nowUtc.AddHours(24));
        if (news is not null)
            sb.AppendLine(L(lang, $"📰 توقف به‌خاطر خبر: {settings.Time(news.TimeUtc.AddMinutes(-s.NewsBlackoutBeforeMinutes))}–{settings.Time(news.TimeUtc.AddMinutes(s.NewsBlackoutAfterMinutes))} ({WebUtility.HtmlEncode(news.Title)})",
                                  $"📰 News pause: {settings.Time(news.TimeUtc.AddMinutes(-s.NewsBlackoutBeforeMinutes))}–{settings.Time(news.TimeUtc.AddMinutes(s.NewsBlackoutAfterMinutes))} ({WebUtility.HtmlEncode(news.Title)})"));

        void Market(string name, string symbol, EngineResult? r)
        {
            sb.AppendLine($"\n<b>{name}</b>");
            if (open.FirstOrDefault(x => !x.IsDemo && x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase)) is { } o)
            {
                sb.AppendLine(L(lang, $"📌 سیگنال #{o.Id} هنوز باز است؛ تا بسته شدن آن سیگنال جدیدی برای این بازار نمی‌آید.",
                                      $"📌 Signal #{o.Id} is still open; no new signal for this market until it closes."));
                return;
            }
            if (r is null) { sb.AppendLine(L(lang, "هنوز بررسی نشده.", "Not checked yet.")); return; }
            sb.AppendLine($"H4: {Trend(r.H4Trend, lang)} | H1: {Trend(r.H1Trend, lang)} | M15: {Trend(r.M15Trend, lang)}");
            if (r.BlockedReason is { } b) sb.AppendLine("⏸ " + Reason(b, lang));
            else
            {
                sb.AppendLine(L(lang, "🟢 خرید: ", "🟢 Buy: ") + Reason(r.BuyReason, lang));
                sb.AppendLine(L(lang, "🔴 فروش: ", "🔴 Sell: ") + Reason(r.SellReason, lang));
            }
        }
        Market(L(lang, "🥇 طلا (XAUUSD)", "🥇 Gold (XAUUSD)"), "XAU/USD", gold);
        if (crypto is not null)
            Market($"🪙 {crypto.Replace("/", "")}", crypto, others.TryGetValue(crypto, out var cr) ? cr : null);

        sb.Append(L(lang, $"\n(زمان‌ها به {settings.Label})", $"\n(times in {settings.Label})"));
        return sb.ToString();
    }

    /// <summary>«📘 Our strategy»: the rules in plain words, with the numbers that are set right now.</summary>
    public static string StrategyText(string lang, SignalSettings s, string? crypto)
    {
        var tp1 = s.Tp1R.ToString("0.#", CultureInfo.InvariantCulture);
        var markets = crypto is null ? L(lang, "طلا (XAUUSD)", "gold (XAUUSD)") : L(lang, $"طلا (XAUUSD) و {crypto.Replace("/", "")}", $"gold (XAUUSD) and {crypto.Replace("/", "")}");
        return L(lang,
            "📘 <b>استراتژی ما: Smart Money (SMC)</b>\n\n" +
            $"بازارها: {markets}. ربات هر ۱۵ دقیقه چک می‌کند.\n\n" +
            "<b>یک سیگنال فقط وقتی می‌آید که:</b>\n" +
            "1️⃣ روند بزرگ (۱ ساعته" + (s.RequireH4 ? " و ۴ ساعته" : "") + ") هم‌جهت باشد — همراه بازار، نه خلاف آن.\n" +
            (s.RequireSweep ? "2️⃣ اول نقدینگی جمع شود (Sweep): قیمت سقف/کف قبلی را بزند و برگردد.\n" : "2️⃣ نقدینگی جمع شده باشد (Sweep) — امتیاز بیشتر، ولی شرط اجباری نیست.\n") +
            "3️⃣ در ۱۵ دقیقه ساختار تازه بشکند (BOS/CHoCH).\n" +
            "4️⃣ ورود در ناحیه‌ای باشد که این شکست جا گذاشت (FVG یا اوردر بلاک)، معمولاً با سفارش لیمیت.\n" +
            $"5️⃣ امتیاز ستاپ حداقل <b>{s.MinScore}/100</b> باشد.\n" +
            (s.KillzoneOnly ? "6️⃣ فقط در ساعت‌های اصلی لندن و نیویورک (بیشترین حرکت).\n" : "6️⃣ ساعت‌های لندن و نیویورک امتیاز بیشتر دارند.\n") +
            $"7️⃣ از {s.NewsBlackoutBeforeMinutes} دقیقه قبل تا {s.NewsBlackoutAfterMinutes} دقیقه بعد از خبر مهم دالر سیگنالی نمی‌آید.\n\n" +
            "<b>مدیریت معامله:</b>\n" +
            "• حد ضرر پشت سقف/کف جمع‌شده.\n" +
            $"• سه حد سود: TP1 = {tp1}R، TP2 = نقدینگی بعدی، TP3 = حدود 4R. در TP1 قسمتی ببندید و حد ضرر را به نقطهٔ ورود ببرید.\n" +
            $"• اگر لیمیت در {s.LimitExpiryCandles * 15} دقیقه فعال نشد، لغو می‌شود (و اگر برایش سیگنال پرداخته‌اید، برمی‌گردد).\n" +
            "• هر بازار در هر لحظه فقط یک سیگنال باز دارد.\n\n" +
            "1R = فاصلهٔ ورود تا حد ضرر. همهٔ نتیجه‌ها، برد و باخت، در «📊 نتیجهٔ واقعی ربات» است. این مشورهٔ مالی نیست؛ هیچ استراتژی‌ای همیشه نمی‌برد.",
            "📘 <b>Our strategy: Smart Money (SMC)</b>\n\n" +
            $"Markets: {markets}. The bot checks every 15 minutes.\n\n" +
            "<b>A signal only comes when:</b>\n" +
            "1️⃣ The bigger trend (1-hour" + (s.RequireH4 ? " and 4-hour" : "") + ") points the same way — with the market, not against it.\n" +
            (s.RequireSweep ? "2️⃣ Liquidity is taken first (sweep): price runs a previous high/low and turns back.\n" : "2️⃣ A liquidity sweep adds points but is not required.\n") +
            "3️⃣ The 15-minute structure breaks (BOS/CHoCH).\n" +
            "4️⃣ Entry is in the zone that break left behind (fair value gap or order block), usually as a limit order.\n" +
            $"5️⃣ The setup scores at least <b>{s.MinScore}/100</b>.\n" +
            (s.KillzoneOnly ? "6️⃣ Only in the London and New York main hours (when price moves most).\n" : "6️⃣ London and New York hours score higher.\n") +
            $"7️⃣ No signals from {s.NewsBlackoutBeforeMinutes} min before to {s.NewsBlackoutAfterMinutes} min after big USD news.\n\n" +
            "<b>Trade management:</b>\n" +
            "• Stop beyond the swept high/low.\n" +
            $"• Three targets: TP1 = {tp1}R, TP2 = next liquidity, TP3 ≈ 4R. At TP1 close part and move the stop to entry.\n" +
            $"• A limit order not filled within {s.LimitExpiryCandles * 15} minutes is cancelled (and a paid signal is given back).\n" +
            "• Only one open signal per market at a time.\n\n" +
            "1R = the distance from entry to stop. Every result, wins and losses, is in «📊 Real results». Not financial advice; no strategy wins every time.");
    }
}
