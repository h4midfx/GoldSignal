using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using GoldSignal.Core;
using Microsoft.Extensions.Options;
using static GoldSignal.Web.Services.SignalTexts;

namespace GoldSignal.Web.Services;

/// <summary>
/// A private web page for each subscriber at /me/{key}: their access, every signal they received with its result,
/// a results chart, their prop status and their auto trades. The key is a long random secret sent only to them in
/// Telegram; the page needs no password. It only works from outside when PublicUrl points at this bot.
/// </summary>
public sealed class MyPage(SubscriberStore subs, SignalStore signals, AutoTradeStore accounts, BotSettings settings, IOptionsMonitor<AppOptions> options)
{
    /// <summary>The user's page link, or null when PublicUrl is not set (the bot is not reachable from outside).</summary>
    public string? LinkFor(long chatId)
    {
        var baseUrl = options.CurrentValue.PublicUrl.TrimEnd('/'); // read live: the tunnel script can change it
        if (baseUrl.Length == 0 || subs.Get(chatId) is null) return null;
        var key = subs.Get(chatId)!.WebKey;
        if (string.IsNullOrEmpty(key))
        {
            key = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            subs.Change(chatId, s => s.WebKey ??= key);
            key = subs.Get(chatId)!.WebKey!;
        }
        return $"{baseUrl}/me/{key}";
    }

    /// <summary>A new key: the old link stops working.</summary>
    public void NewKey(long chatId) => subs.Change(chatId, s => s.WebKey = null);

    public string? Render(string key, DateTime nowUtc)
    {
        if (key.Length < 32) return null;
        var u = subs.All().FirstOrDefault(s => s.WebKey is { Length: >= 32 } k &&
            CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(k), Encoding.ASCII.GetBytes(key)));
        if (u is null || u.Blocked) return null;
        var fa = u.Lang != "en";
        string T(string dari, string en) => fa ? dari : en;
        static string H(string s) => WebUtility.HtmlEncode(s);
        static string R(double v) => v.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture) + "R";

        var mine = signals.GetAll().Where(s => s.SentTo.Contains(u.ChatId) && !s.IsDemo).OrderByDescending(s => s.Id).ToList();
        var closed = mine.Where(s => s.Status == SignalStatus.Closed && s.ResultR is not null).OrderBy(s => s.ClosedUtc).ToList();
        var total = closed.Sum(s => s.ResultR!.Value);
        var wins = closed.Count(s => s.ResultR > 0.05);

        var sb = new StringBuilder();
        sb.Append($"<!DOCTYPE html><html lang=\"{(fa ? "fa" : "en")}\" dir=\"{(fa ? "rtl" : "ltr")}\"><head><meta charset=\"utf-8\">")
          .Append("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><meta name=\"robots\" content=\"noindex\">")
          .Append($"<title>{T("صفحهٔ من", "My page")} — GoldSignal</title><style>")
          .Append("body{font-family:system-ui,Tahoma,sans-serif;background:#0f1115;color:#e6e6e6;margin:0;padding:16px;max-width:760px;margin-inline:auto}")
          .Append("h1{font-size:20px;color:#f5c542}h2{font-size:16px;margin-top:24px;color:#f5c542}.card{background:#181b22;border-radius:10px;padding:12px 14px;margin:10px 0}")
          .Append("table{width:100%;border-collapse:collapse;font-size:13px}td,th{padding:6px 4px;border-bottom:1px solid #262a33;text-align:start}")
          .Append(".g{color:#4cd07d}.r{color:#ff6b6b}.m{color:#9aa0a6;font-size:12px}.k{display:inline-block;margin-inline-end:18px}")
          .Append("</style></head><body>");
        sb.Append($"<h1>🟡 {T("صفحهٔ من", "My page")} — {H(u.Name.Length > 0 ? u.Name : u.Display)}</h1>");

        var access = u.Unlimited ? T("دسترسی همیشگی", "Unlimited access")
                   : u.IsVip(nowUtc) ? T($"VIP تا {settings.Date(u.VipUntilUtc!.Value)}", $"VIP until {settings.Date(u.VipUntilUtc!.Value)}")
                   : T($"{u.Credits} سیگنال باقی‌مانده", $"{u.Credits} signals left");
        sb.Append("<div class=\"card\">")
          .Append($"<span class=\"k\">👤 {H(access)}</span><span class=\"k\">📈 {T("سیگنال‌ها", "Signals")}: {mine.Count}</span>")
          .Append($"<span class=\"k\">🏁 {T("بسته‌شده", "Closed")}: {closed.Count} ({wins} {T("برد", "wins")})</span>")
          .Append($"<span class=\"k {(total >= 0 ? "g" : "r")}\">Σ {R(total)}</span>");
        if (u.AccountSize is { } size)
            sb.Append($"<br><span class=\"m\">📦 {T("حساب", "Account")} ${size:0} · {T("ریسک", "risk")} {u.RiskPercent.ToString("0.##", CultureInfo.InvariantCulture)}% · " +
                      $"{T("با این ریسک تقریباً", "at this risk about")} {(total * u.RiskPercent).ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture)}%</span>");
        sb.Append("</div>");

        // Results chart: total R after each closed signal.
        if (closed.Count >= 2)
        {
            double sum = 0;
            var points = closed.Select(s => sum += s.ResultR!.Value).ToList();
            var min = Math.Min(0, points.Min());
            var max = Math.Max(0, points.Max());
            var span = Math.Max(1e-9, max - min);
            string P(int i, double v) => $"{(i * 700.0 / (points.Count - 1)).ToString("0.#", CultureInfo.InvariantCulture)},{(10 + (max - v) / span * 180).ToString("0.#", CultureInfo.InvariantCulture)}";
            var zeroY = (10 + max / span * 180).ToString("0.#", CultureInfo.InvariantCulture);
            sb.Append($"<h2>📊 {T("نمودار نتیجه (R)", "Results chart (R)")}</h2><div class=\"card\"><svg viewBox=\"0 0 700 200\" width=\"100%\" style=\"direction:ltr\">")
              .Append($"<line x1=\"0\" x2=\"700\" y1=\"{zeroY}\" y2=\"{zeroY}\" stroke=\"#444\" stroke-dasharray=\"4\"/>")
              .Append($"<polyline fill=\"none\" stroke=\"#f5c542\" stroke-width=\"2.5\" points=\"{string.Join(' ', points.Select((v, i) => P(i, v)))}\"/></svg></div>");
        }

        if (u.Prop is { } prop)
        {
            var check = PropGuard.Check(prop, u.RiskPercent, mine, nowUtc);
            sb.Append($"<h2>🏦 {T("پراپ", "Prop")} — {H(prop.Firm)}</h2><div class=\"card\">")
              .Append($"<span class=\"k\">{T("امروز", "Today")}: {check.TodayPct.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}%</span>")
              .Append($"<span class=\"k\">{T("از شروع", "Since start")}: {check.TotalPct.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}%</span>")
              .Append($"<span class=\"k\">{T("حد روزانه", "Daily limit")} {prop.DailyLossPct:0.#}% · {T("کل", "max")} {prop.MaxLossPct:0.#}%</span>")
              .Append($"<br><span class=\"{(check.Ok ? "g" : "r")}\">{(check.Ok ? T("✅ سیگنال بعدی مجاز است", "✅ The next signal is allowed") : "⛔ " + H(PropBot.Reason(check.Reason, u.Lang)))}</span></div>");
        }

        sb.Append($"<h2>📜 {T("سیگنال‌های من", "My signals")}</h2><div class=\"card\"><table><tr><th>#</th><th>{T("تاریخ", "Date")}</th><th>{T("بازار", "Market")}</th><th>{T("جهت", "Side")}</th><th>{T("ورود", "Entry")}</th><th>{T("نتیجه", "Result")}</th></tr>");
        foreach (var s in mine.Take(200))
        {
            var result = s.Status switch
            {
                SignalStatus.Closed => $"<span class=\"{(s.ResultR >= 0 ? "g" : "r")}\">{R(s.ResultR ?? 0)}</span>",
                SignalStatus.Pending => T("⏳ لیمیت", "⏳ limit"),
                SignalStatus.Active => T("🟢 باز", "🟢 open"),
                SignalStatus.Expired => T("⌛ باز نشد", "⌛ never opened"),
                _ => T("لغو شد", "cancelled"),
            };
            sb.Append($"<tr><td>{s.Id}</td><td>{settings.Date(s.CreatedUtc)}</td><td>{H(DisplayMarket(s))}</td><td>{(s.Side == Side.Buy ? T("خرید", "Buy") : T("فروش", "Sell"))}</td>")
              .Append($"<td>{s.Entry.ToString("F" + s.PriceDigits, CultureInfo.InvariantCulture)}</td><td>{result}</td></tr>");
        }
        if (mine.Count == 0) sb.Append($"<tr><td colspan=\"6\" class=\"m\">{T("هنوز سیگنالی نگرفته‌اید.", "No signals yet.")}</td></tr>");
        sb.Append("</table></div>");

        if (accounts.Get(u.ChatId) is { } a)
        {
            sb.Append($"<h2>🤖 {T("ترید خودکار", "Auto trade")}</h2><div class=\"card\"><span class=\"m\">MT5 {H(a.Login)} @ {H(a.Server)} — {(a.CanTrade ? T("روشن", "on") : T("خاموش", "off"))}</span><table>");
            foreach (var t in a.Trades.AsEnumerable().Reverse().Take(50))
                sb.Append($"<tr><td>#{t.SignalId}</td><td>{settings.Date(t.TimeUtc)}</td><td>{H(t.Symbol)}</td><td>{t.Volume.ToString("0.##", CultureInfo.InvariantCulture)} lot</td><td class=\"m\">{H(t.Result)}</td></tr>");
            sb.Append($"</table><span class=\"m\">{T("سود و زیان پولی: در تلگرام «🤖» → «📊 نتیجهٔ معامله‌ها».", "Money results: in Telegram «🤖» → «📊 Trade results».")}</span></div>");
        }

        sb.Append($"<p class=\"m\">{T("این لینک فقط مال شماست؛ آن را به کسی ندهید. نتیجه‌ها نتیجهٔ ربات است؛ معاملهٔ شما ممکن است فرق کند. هیچ سودی تضمین نیست.", "This link is only yours; do not share it. Results are the bot's; your own trades may differ. No profit is guaranteed.")}</p>")
          .Append($"<p class=\"m\">{T("به‌روز", "Updated")}: {settings.Date(nowUtc)} {settings.Time(nowUtc)} ({H(settings.Label)})</p></body></html>");
        return sb.ToString();
    }
}
