using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace GoldSignal.Web.Services;

/// <summary>One user's activity line for the admin.</summary>
public sealed record ActivityRow(Subscriber User, bool Paying, string? Risk, int DaysSinceSeen);

/// <summary>Counts for the admin's activity summary.</summary>
public sealed record ActivitySummary(int Users, int Active7, int Active30, int Paying, int Vip, int AutoTrade, int AtRisk, int Gone);

/// <summary>
/// Who is active, who pays, and who is about to stop: paying users whose VIP ends within 7 days, whose signals are
/// almost gone, or who have not opened the bot for 14 days. The admin gets a ready "🎁 +2 signals" button for each.
/// </summary>
public static class UserActivity
{
    public static bool IsPaying(Subscriber u) => u.StarsPaid > 0 || u.UsdPaid > 0;

    /// <summary>Why this paying user may stop (Dari, short), or null when there is no sign.</summary>
    public static string? Risk(Subscriber u, DateTime nowUtc)
    {
        if (!IsPaying(u) || u.Blocked || u.Gone || u.Unlimited) return null;
        if (u.VipUntilUtc is { } vip && vip > nowUtc && vip - nowUtc <= TimeSpan.FromDays(7))
            return $"VIP {Math.Max(1, (int)Math.Ceiling((vip - nowUtc).TotalDays))} روز دیگر تمام می‌شود";
        if (u.VipUntilUtc is { } ended && ended <= nowUtc && nowUtc - ended <= TimeSpan.FromDays(14) && u.Credits == 0)
            return "VIP تمام شد و تمدید نکرد";
        if (!u.IsVip(nowUtc) && u.Credits <= 1) return u.Credits == 0 ? "سیگنال‌هایش تمام شد" : "۱ سیگنال مانده";
        if (u.LastSeenUtc is { } seen && nowUtc - seen > TimeSpan.FromDays(14)) return $"{(int)(nowUtc - seen).TotalDays} روز سر نزده";
        return null;
    }

    public static List<ActivityRow> Rows(IEnumerable<Subscriber> all, DateTime nowUtc) =>
        all.Select(u => new ActivityRow(u, IsPaying(u), Risk(u, nowUtc),
                u.LastSeenUtc is { } s ? (int)(nowUtc - s).TotalDays : (int)(nowUtc - u.JoinedUtc).TotalDays))
           .OrderBy(r => r.Risk is null).ThenByDescending(r => r.Paying).ThenBy(r => r.DaysSinceSeen)
           .ToList();

    public static ActivitySummary Summary(IReadOnlyList<ActivityRow> rows, IEnumerable<long> autoTradeChats, DateTime nowUtc)
    {
        bool Seen(ActivityRow r, int days) => r.DaysSinceSeen < days;
        var auto = autoTradeChats.ToHashSet();
        return new ActivitySummary(rows.Count, rows.Count(r => Seen(r, 7)), rows.Count(r => Seen(r, 30)), rows.Count(r => r.Paying),
            rows.Count(r => r.User.IsVip(nowUtc)), rows.Count(r => auto.Contains(r.User.ChatId)), rows.Count(r => r.Risk is not null),
            rows.Count(r => r.User.Gone));
    }

    /// <summary>The Telegram view: the summary and the users at risk, each with a one-tap gift button.</summary>
    public static (string Text, string Markup) Telegram(IReadOnlyList<ActivityRow> rows, ActivitySummary s, string? pageUrl)
    {
        var sb = new StringBuilder("📈 <b>فعالیت کاربران</b>\n");
        sb.AppendLine($"👥 {s.Users} کاربر | فعال ۷ روز: {s.Active7} | ۳۰ روز: {s.Active30}");
        sb.AppendLine($"💳 پرداخت‌کرده: {s.Paying} | 👑 VIP الان: {s.Vip} | 🤖 ترید خودکار: {s.AutoTrade} | 🚫 ربات را بستند: {s.Gone}");
        var risky = rows.Where(r => r.Risk is not null).Take(15).ToList();
        sb.AppendLine($"\n⚠️ <b>ممکن است بروند ({s.AtRisk})</b>{(risky.Count == 0 ? " — کسی نیست 👍" : "")}");
        foreach (var r in risky)
            sb.AppendLine($"• {WebUtility.HtmlEncode(r.User.Display)} — {r.Risk} (پرداخت: {Paid(r.User)})");
        if (risky.Count > 0) sb.AppendLine("\n🎁 با دکمه‌ها ۲ سیگنال هدیه بدهید؛ کاربر پیام می‌گیرد.");
        if (pageUrl is not null) sb.AppendLine($"\n🌐 جدول کامل: {pageUrl}");
        var buttons = risky.Take(10).Select(r => new object[]
        {
            new { text = $"🎁 {Short(r.User.Display)} +2", callback_data = $"cmd:/give {r.User.ChatId} 2" },
        }).ToList();
        return (sb.ToString(), JsonSerializer.Serialize(new { inline_keyboard = buttons }));
    }

    public static string Paid(Subscriber u) =>
        string.Join(" + ", new[] { u.StarsPaid > 0 ? $"{u.StarsPaid}⭐" : null, u.UsdPaid > 0 ? $"{u.UsdPaid.ToString("0.##", CultureInfo.InvariantCulture)}$" : null }
            .Where(x => x is not null)) is { Length: > 0 } p ? p : "—";

    private static string Short(string name) => name.Length > 18 ? name[..18] + "…" : name;

    /// <summary>The admin web table (/admin/users, behind the web password).</summary>
    public static string Html(IReadOnlyList<ActivityRow> rows, ActivitySummary s, BotSettings settings, DateTime nowUtc)
    {
        static string H(string x) => WebUtility.HtmlEncode(x);
        var sb = new StringBuilder("<!DOCTYPE html><html lang=\"fa\" dir=\"rtl\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">")
            .Append("<title>کاربران — GoldSignal</title><style>body{font-family:system-ui,Tahoma,sans-serif;background:#0f1115;color:#e6e6e6;margin:0;padding:16px}")
            .Append("h1{font-size:20px;color:#f5c542}.k{display:inline-block;background:#181b22;border-radius:8px;padding:8px 12px;margin:4px}")
            .Append("table{width:100%;border-collapse:collapse;font-size:13px;margin-top:12px}td,th{padding:6px 4px;border-bottom:1px solid #262a33;text-align:start}")
            .Append("tr.risk td{background:#2a1d1d}.m{color:#9aa0a6}a{color:#f5c542}</style></head><body>")
            .Append("<h1>📈 فعالیت کاربران</h1><p><a href=\"/\">← صفحهٔ اصلی</a></p>")
            .Append($"<span class=\"k\">👥 {s.Users}</span><span class=\"k\">فعال ۷ روز: {s.Active7}</span><span class=\"k\">فعال ۳۰ روز: {s.Active30}</span>")
            .Append($"<span class=\"k\">💳 {s.Paying}</span><span class=\"k\">👑 {s.Vip}</span><span class=\"k\">🤖 {s.AutoTrade}</span><span class=\"k\">⚠️ {s.AtRisk}</span><span class=\"k\">🚫 {s.Gone}</span>")
            .Append("<table><tr><th>کاربر</th><th>عضو از</th><th>آخرین بار</th><th>دسترسی</th><th>سیگنال گرفته</th><th>پرداخت</th><th>دعوت</th><th>هشدار</th></tr>");
        foreach (var r in rows)
        {
            var u = r.User;
            var access = u.Blocked ? "⛔ بلاک" : u.Unlimited ? "♾ همیشگی" : u.IsVip(nowUtc) ? $"👑 تا {settings.Date(u.VipUntilUtc!.Value)}" : $"{u.Credits} سیگنال";
            sb.Append($"<tr{(r.Risk is not null ? " class=\"risk\"" : "")}><td>{H(u.Display)}<br><span class=\"m\">{u.ChatId}{(u.Gone ? " · ربات را بست" : "")}</span></td>")
              .Append($"<td>{settings.Date(u.JoinedUtc)}</td><td>{(u.LastSeenUtc is { } seen ? settings.Date(seen) : "—")} <span class=\"m\">({r.DaysSinceSeen} روز)</span></td>")
              .Append($"<td>{access}</td><td>{u.SignalsReceived}</td><td>{H(Paid(u))}</td><td>{u.Referrals}</td><td>{H(r.Risk ?? "")}</td></tr>");
        }
        sb.Append($"</table><p class=\"m\">{settings.Date(nowUtc)} {settings.Time(nowUtc)}</p></body></html>");
        return sb.ToString();
    }
}
