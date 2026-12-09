using System.Globalization;
using System.Net;
using System.Text;
using GoldSignal.Core;

namespace GoldSignal.Web.Services;

/// <summary>
/// Phase 62: one page for the admin in the browser (/admin, behind the web password when online): is the bot alive,
/// price and price source, open signals, live result, SMC vs London, users, this week's sales, pending payments and
/// support tickets, the strategy settings. Refreshes itself every minute. Read-only.
/// </summary>
public static class AdminDashboard
{
    public sealed record Data(
        DateTime NowUtc,
        DateTime? LastRunUtc,
        string? LastError,
        double? Price,
        IReadOnlyList<Signal> Open,
        IReadOnlyList<Signal> Recent,
        ReportService.LiveScore Score,
        ShadowSummary London,
        IReadOnlyList<Subscriber> Users,
        SalesReport.Numbers Week,
        int PendingPayments,
        int OpenTickets,
        IReadOnlyList<(string Name, string Value)> Strategy,
        string? LiveCrypto,
        string Zone,
        int AiCalls = 0,
        long AiTokens = 0,
        bool AiOn = false,
        int ThumbsUp = 0,
        int ThumbsDown = 0);

    private static string H(string s) => WebUtility.HtmlEncode(s);
    private static string R(double v) => v.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture);
    private static string P(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Card(string title, string value, string? sub = null, string tone = "") =>
        $"<div class=\"card {tone}\"><div class=\"t\">{H(title)}</div><div class=\"v\">{value}</div>{(sub is null ? "" : $"<div class=\"s\">{sub}</div>")}</div>";

    public static string Html(Data d)
    {
        var age = d.LastRunUtc is { } run ? d.NowUtc - run : (TimeSpan?)null;
        var alive = age is { } a && a < TimeSpan.FromMinutes(35);
        var users = d.Users;
        var vip = users.Count(u => u.IsVip(d.NowUtc));
        var paying = users.Count(u => u.StarsPaid > 0 || u.UsdPaid > 0);
        var active7 = users.Count(u => (u.LastSeenUtc ?? u.JoinedUtc) > d.NowUtc.AddDays(-7));
        var gone = users.Count(u => u.Gone);
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"fa\" dir=\"rtl\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">");
        sb.Append("<meta http-equiv=\"refresh\" content=\"60\"><title>GoldSignal — داشبورد مدیر</title><style>");
        sb.Append("body{font-family:Vazirmatn,Tahoma,sans-serif;background:#0f1115;color:#e8e8e8;margin:0;padding:16px}");
        sb.Append("h1{font-size:20px;margin:0 0 12px}h2{font-size:16px;margin:22px 0 8px;color:#f5c542}");
        sb.Append(".grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(170px,1fr));gap:10px}");
        sb.Append(".card{background:#1a1d24;border-radius:10px;padding:12px;border:1px solid #262a33}.card .t{font-size:12px;color:#9aa}");
        sb.Append(".card .v{font-size:22px;font-weight:bold;margin-top:4px}.card .s{font-size:12px;color:#9aa;margin-top:4px}");
        sb.Append(".ok{border-color:#2e7d32}.bad{border-color:#c62828}.warn{border-color:#f9a825}");
        sb.Append("table{width:100%;border-collapse:collapse;background:#1a1d24;border-radius:10px;overflow:hidden;font-size:13px}");
        sb.Append("td,th{padding:7px 9px;border-bottom:1px solid #262a33;text-align:right}th{color:#9aa;font-weight:normal}");
        sb.Append(".pos{color:#66bb6a}.neg{color:#ef5350}a{color:#f5c542}nav a{margin-left:14px}</style></head><body>");
        sb.Append("<h1>👑 داشبورد مدیر GoldSignal</h1>");
        sb.Append("<nav><a href=\"/\">چارت</a><a href=\"/admin/users\">کاربران</a><a href=\"/status.html\">وضعیت عمومی</a><a href=\"/track\">ثبت سیگنال‌ها</a><a href=\"/admin/users.csv\">⬇️ کاربران CSV</a><a href=\"/admin/payments.csv\">⬇️ پرداخت‌ها CSV</a><a href=\"/admin/signals.csv\">⬇️ سیگنال‌ها CSV</a></nav>");

        sb.Append("<h2>ربات</h2><div class=\"grid\">");
        sb.Append(Card("وضعیت", alive ? "✅ زنده" : "⛔ بررسی کنید",
            age is { } x ? $"آخرین بررسی {x.TotalMinutes:0} دقیقه پیش" : "هنوز اجرا نشده", alive ? "ok" : "bad"));
        sb.Append(Card("قیمت طلا", d.Price is { } p ? P(p) : "—", d.LastError is { Length: > 0 } e ? "⚠️ " + H(e.Length > 80 ? e[..80] : e) : null, d.LastError is { Length: > 0 } ? "warn" : ""));
        sb.Append(Card("سیگنال باز", d.Open.Count.ToString(CultureInfo.InvariantCulture), string.Join("، ", d.Open.Select(s => $"#{s.Id} {SignalTexts.DisplayMarket(s)}"))));
        sb.Append(Card("کریپتو", H(d.LiveCrypto?.Replace("/", "") ?? "خاموش")));
        sb.Append(Card("منطقهٔ زمانی ربات", H(d.Zone)));
        sb.Append("</div>");

        sb.Append("<h2>نتیجهٔ زنده</h2><div class=\"grid\">");
        sb.Append(Card("SMC", R(d.Score.TotalR) + "R", $"{d.Score.Trades} معامله · {d.Score.WinRate:0}٪ برد · میانگین {R(d.Score.AverageR)}R", d.Score.TotalR >= 0 ? "ok" : "bad"));
        sb.Append(Card("لندن (سایه)", R(d.London.TotalR) + "R", $"{d.London.Trades} معامله · {d.London.WinRate:0}٪ برد · میانگین {R(d.London.AverageR)}R"));
        sb.Append("</div>");

        sb.Append("<h2>کاربران و فروش</h2><div class=\"grid\">");
        sb.Append(Card("کاربران", users.Count.ToString(CultureInfo.InvariantCulture), $"فعال ۷ روز: {active7} · رفته: {gone}"));
        sb.Append(Card("VIP", vip.ToString(CultureInfo.InvariantCulture), $"خریدار تا حالا: {paying}"));
        sb.Append(Card("فروش ۷ روز", $"⭐ {d.Week.Stars} + {d.Week.Usd.ToString("0.##", CultureInfo.InvariantCulture)}$",
            $"{d.Week.Payments} پرداخت · خریدار اول {d.Week.FirstBuyers} · کاربر جدید {d.Week.NewUsers}"));
        sb.Append(Card("پرداخت منتظر", d.PendingPayments.ToString(CultureInfo.InvariantCulture), "در تلگرام تأیید کنید", d.PendingPayments > 0 ? "warn" : ""));
        sb.Append(Card("پشتیبانی باز", d.OpenTickets.ToString(CultureInfo.InvariantCulture), "👑 → 💬", d.OpenTickets > 0 ? "warn" : ""));
        sb.Append(Card("🧠 AI امروز", d.AiOn ? d.AiCalls.ToString(CultureInfo.InvariantCulture) : "خاموش",
            d.AiOn ? $"{d.AiTokens.ToString("N0", CultureInfo.InvariantCulture)} توکن (از روشن شدن ربات)" : "کلید Anthropic تنظیم نشده"));
        var votes = d.ThumbsUp + d.ThumbsDown;
        sb.Append(Card("👍 نظر اعضا ۳۰ روز", votes == 0 ? "—" : $"{100.0 * d.ThumbsUp / votes:0}٪", $"👍 {d.ThumbsUp} · 👎 {d.ThumbsDown}", votes > 0 && d.ThumbsDown > d.ThumbsUp ? "warn" : ""));
        sb.Append("</div>");

        sb.Append("<h2>آخرین سیگنال‌ها</h2><table><tr><th>#</th><th>بازار</th><th>جهت</th><th>ورود</th><th>SL</th><th>وضعیت</th><th>نتیجه</th><th>کاربران</th><th>گرفتند / نگرفتند</th><th>👍 / 👎</th></tr>");
        foreach (var s in d.Recent)
        {
            var result = s.ResultR is { } r ? $"<span class=\"{(r >= 0 ? "pos" : "neg")}\">{R(r)}R</span>" : "—";
            sb.Append($"<tr><td>{s.Id}</td><td>{H(SignalTexts.DisplayMarket(s))}</td><td>{(s.Side == Side.Buy ? "خرید" : "فروش")}</td><td>{P(s.Entry)}</td><td>{P(s.StopLoss)}</td>" +
                      $"<td>{H(s.Status.ToString())}{(s.TpHit > 0 ? $" TP{s.TpHit}" : "")}</td><td>{result}</td><td>{s.SentTo.Count}</td>" +
                      $"<td>{d.Users.Count(u => u.Journal.TryGetValue(s.Id, out var t) && t)} / {d.Users.Count(u => u.Journal.TryGetValue(s.Id, out var t) && !t)}</td>" +
                      $"<td>{s.Ratings.Values.Count(v => v)} / {s.Ratings.Values.Count(v => !v)}</td></tr>");
        }
        sb.Append("</table>");

        sb.Append("<h2>تنظیمات استراتژی</h2><table>");
        foreach (var (name, value) in d.Strategy) sb.Append($"<tr><td>{H(name)}</td><td>{H(value)}</td></tr>");
        sb.Append("</table><p style=\"color:#9aa;font-size:12px\">تغییرات از تلگرام: 📊 → ⚙️ تنظیمات استراتژی. این صفحه هر دقیقه تازه می‌شود.</p></body></html>");
        return sb.ToString();
    }

    // ---------------------------------------------------------------- Phase 74: CSV exports

    /// <summary>One CSV cell: quoted when needed; a leading = + - @ is made harmless for Excel.</summary>
    public static string Cell(object? value)
    {
        var s = value switch
        {
            null => "",
            DateTime d => d.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
            _ => value.ToString() ?? "",
        };
        if (s.Length > 0 && "=+-@\t\r".Contains(s[0]) && value is string) s = "'" + s;
        return s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    private static string Csv(IEnumerable<object?[]> rows) =>
        string.Join("\r\n", rows.Select(r => string.Join(",", r.Select(Cell)))) + "\r\n";

    public static string UsersCsv(IEnumerable<Subscriber> users, DateTime nowUtc) => Csv(
        new[] { new object?[] { "chat_id", "name", "username", "lang", "joined_utc", "last_seen_utc", "credits", "vip_until_utc", "vip_now", "stars_paid", "usd_paid", "signals_received", "referred_by", "blocked", "gone" } }
        .Concat(users.OrderBy(u => u.JoinedUtc).Select(u => new object?[]
        {
            u.ChatId, u.Name, u.Username, u.Lang, u.JoinedUtc, u.LastSeenUtc, u.Credits, u.VipUntilUtc, u.IsVip(nowUtc) ? "yes" : "no",
            u.StarsPaid, u.UsdPaid, u.SignalsReceived, u.ReferredBy, u.Blocked ? "yes" : "no", u.Gone ? "yes" : "no",
        })));

    /// <summary>Phase 109: every real signal with its levels and result.</summary>
    public static string SignalsCsv(IEnumerable<Signal> signals, IReadOnlyList<Subscriber> users) => Csv(
        new[] { new object?[] { "id", "created_utc", "market", "side", "order", "entry", "stop_loss", "tp1", "tp2", "tp3", "score", "status", "tp_hit", "result_r", "closed_utc", "close_reason", "sent_to", "took", "skipped", "thumbs_up", "thumbs_down" } }
        .Concat(signals.Where(s => !s.IsDemo).OrderBy(s => s.Id).Select(s => new object?[]
        {
            s.Id, s.CreatedUtc, SignalTexts.DisplayMarket(s), s.Side.ToString(), s.OrderType.ToString(), s.Entry, s.StopLoss, s.Tp1, s.Tp2, s.Tp3, s.Score,
            s.Status.ToString(), s.TpHit, s.ResultR, s.ClosedUtc, s.CloseReason, s.SentTo.Count,
            users.Count(u => u.Journal.TryGetValue(s.Id, out var t) && t), users.Count(u => u.Journal.TryGetValue(s.Id, out var t) && !t),
            s.Ratings.Values.Count(v => v), s.Ratings.Values.Count(v => !v),
        })));

    public static string PaymentsCsv(IEnumerable<Payment> payments, IEnumerable<Subscriber> users)
    {
        var names = users.ToDictionary(u => u.ChatId, u => u.Display);
        return Csv(new[] { new object?[] { "id", "created_utc", "chat_id", "user", "method", "package", "stars", "usd", "status", "reference", "note" } }
            .Concat(payments.OrderBy(p => p.CreatedUtc).Select(p => new object?[]
            {
                p.Id, p.CreatedUtc, p.ChatId, names.GetValueOrDefault(p.ChatId), p.Method, p.PackageId, p.Stars, p.Usd, p.Status, p.Reference, p.Note,
            })));
    }
}
