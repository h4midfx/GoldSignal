using System.Globalization;
using System.Net;
using System.Text;

namespace GoldSignal.Web.Services;

/// <summary>
/// Phase 47: the admin's weekly business report (Monday morning, and 👑 → «📊 گزارش فروش هفته»): money in, new users,
/// how many new users bought, first-time buyers, best package, discount and invite results, and who may leave.
/// "Week" = the last 7 days, compared with the 7 days before.
/// </summary>
public static class SalesReport
{
    public sealed record Numbers(int Stars, double Usd, int Payments, int NewUsers, int NewUsersWhoPaid, int FirstBuyers, int Renewals,
        int WithDiscount, int FromInvites, string? BestPackage);

    public static Numbers Count(IReadOnlyList<Payment> payments, IReadOnlyList<Subscriber> users, DateTime fromUtc, DateTime toUtc)
    {
        var paid = payments.Where(p => p.Status == "paid" && p.Method != "gift" && p.CreatedUtc >= fromUtc && p.CreatedUtc < toUtc).ToList();
        var firstPaid = payments.Where(p => p.Status == "paid" && p.Method != "gift").GroupBy(p => p.ChatId).ToDictionary(g => g.Key, g => g.Min(p => p.CreatedUtc));
        var byId = users.ToDictionary(u => u.ChatId);
        var newUsers = users.Where(u => u.JoinedUtc >= fromUtc && u.JoinedUtc < toUtc).ToList();
        var firstBuyers = paid.Select(p => p.ChatId).Distinct().Count(id => firstPaid[id] >= fromUtc);
        var buyers = paid.Select(p => p.ChatId).Distinct().ToList();
        var discount = paid.Count(p => byId.TryGetValue(p.ChatId, out var u) && u.LastDiscountUtc is { } d && p.CreatedUtc >= d && p.CreatedUtc - d <= TimeSpan.FromDays(3));
        var invited = buyers.Count(id => byId.TryGetValue(id, out var u) && u.ReferredBy is not null && firstPaid[id] >= fromUtc);
        var best = paid.GroupBy(p => p.PackageId).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
        return new Numbers(paid.Sum(p => p.Stars), Math.Round(paid.Sum(p => p.Usd), 2), paid.Count, newUsers.Count,
            newUsers.Count(u => firstPaid.TryGetValue(u.ChatId, out var f) && f < toUtc), firstBuyers, buyers.Count - firstBuyers, discount, invited, best);
    }

    public static string Text(IReadOnlyList<Payment> payments, IReadOnlyList<Subscriber> users, IReadOnlyList<SalesPackage> packages, DateTime nowUtc, int atRisk)
    {
        var week = Count(payments, users, nowUtc.AddDays(-7), nowUtc);
        var before = Count(payments, users, nowUtc.AddDays(-14), nowUtc.AddDays(-7));
        static string Diff(double now, double old) => old == 0 ? (now > 0 ? " (🆕)" : "") : $" ({(now >= old ? "▲" : "▼")} {Math.Abs((now - old) / old * 100):0}٪)";
        var usd = week.Usd + week.Stars * 0.013; // what the admin receives for a Star is about 1.3 cents
        var usdBefore = before.Usd + before.Stars * 0.013;
        var sb = new StringBuilder("📊 <b>گزارش فروش هفته</b> (۷ روز گذشته)\n\n");
        sb.AppendLine($"💰 درآمد: ⭐ {week.Stars} Stars + {week.Usd.ToString("0.##", CultureInfo.InvariantCulture)} USDT ≈ <b>{usd.ToString("0", CultureInfo.InvariantCulture)}$</b>{Diff(usd, usdBefore)}");
        sb.AppendLine($"🧾 پرداخت‌ها: {week.Payments}{Diff(week.Payments, before.Payments)} — خریدار اول: {week.FirstBuyers} | تمدید: {week.Renewals}");
        sb.AppendLine($"👋 کاربر جدید: {week.NewUsers}{Diff(week.NewUsers, before.NewUsers)} — از آن‌ها خرید کردند: {week.NewUsersWhoPaid}" +
                      (week.NewUsers > 0 ? $" ({100.0 * week.NewUsersWhoPaid / week.NewUsers:0}٪)" : ""));
        if (week.BestPackage is { } best)
            sb.AppendLine($"🏆 پرفروش‌ترین بسته: {WebUtility.HtmlEncode(packages.FirstOrDefault(p => p.Id == best)?.Title ?? best)}");
        sb.AppendLine($"🎁 خرید با تخفیف برگشت: {week.WithDiscount} | 🤝 خریدار اولِ دعوت‌شده: {week.FromInvites}");
        sb.AppendLine($"⚠️ کاربران پرداخت‌کرده‌ای که ممکن است بروند: {atRisk} (👑 → «📈 فعالیت»)");
        sb.Append("<i>Stars تقریبی به دلار (حدود ۱٫۳ سنت برای هر Star بعد از کارمزد).</i>");
        return sb.ToString();
    }
}
