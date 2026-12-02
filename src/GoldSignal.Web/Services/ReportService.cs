using System.Globalization;
using System.Net;
using System.Text;
using GoldSignal.Core;

namespace GoldSignal.Web.Services;

/// <summary>Builds the Dari texts for the risk status, the daily report and the backtest summary.</summary>
public sealed class ReportService(SignalStore store, BotSettings settings, NewsService news, BacktestService backtest)
{
    public static readonly IReadOnlyDictionary<string, string> BlockDari = new Dictionary<string, string>
    {
        ["LOSS_STREAK"] = "باخت‌های پشت سر هم امروز به حد رسید — بقیهٔ روز استراحت کنید",
        ["DAILY_LIMIT"] = "یک معاملهٔ دیگر از حد ضرر روزانه بیشتر می‌شود",
        ["MAX_DRAWDOWN"] = "یک معاملهٔ دیگر از حد ضرر کل حساب بیشتر می‌شود",
    };

    public RiskStatus Risk(DateTime? nowUtc = null) =>
        RiskRules.Evaluate(store.GetAll(), settings.Risk, settings.DayStartUtc(nowUtc ?? DateTime.UtcNow));

    public string RiskText()
    {
        var rs = settings.Risk;
        var r = Risk();
        var sb = new StringBuilder("🛡 <b>مدیریت ریسک حساب پراپ</b>\n\n");
        sb.AppendLine($"💰 موجودی شروع: {M(rs.Balance)} | حساب الان: <b>{M(r.Equity)}</b> ({Signed(r.TotalPnl)})");
        sb.AppendLine($"🎯 ریسک هر معامله: {N(rs.RiskPercent)}٪ = <b>{M(r.NextRiskMoney)}</b>");
        sb.AppendLine();
        sb.AppendLine($"📅 حد ضرر امروز ({N(rs.DailyLossPercent)}٪): {M(r.DailyUsed)} از {M(r.DailyLimit)}");
        sb.AppendLine(Bar(r.DailyUsed, r.DailyLimit));
        sb.AppendLine($"📉 حد ضرر کل ({N(rs.MaxDrawdownPercent)}٪): {M(r.DrawdownUsed)} از {M(r.DrawdownLimit)}");
        sb.AppendLine(Bar(r.DrawdownUsed, r.DrawdownLimit));
        sb.AppendLine($"🔁 باخت پشت سر هم امروز: {r.LossesInRowToday} از {rs.MaxLossesInRow}");
        if (r.OpenRisk > 0) sb.AppendLine($"⏳ ریسک معاملهٔ باز: {M(r.OpenRisk)}");
        sb.AppendLine();
        sb.AppendLine(r.CanTrade
            ? "✅ وضعیت: سیگنال داده می‌شود"
            : $"⛔ وضعیت: سیگنال جدید داده نمی‌شود — {BlockDari.GetValueOrDefault(r.BlockReason!, r.BlockReason!)}");
        sb.AppendLine($"(روز جدید از ساعت 00:00 {settings.Label} شروع می‌شود)");
        sb.AppendLine();
        sb.AppendLine("✏️ <b>تغییر تنظیمات:</b>");
        sb.AppendLine("<code>/risk balance 10000</code> — موجودی شروع ($)");
        sb.AppendLine("<code>/risk percent 0.5</code> — ریسک هر معامله (٪)");
        sb.AppendLine("<code>/risk daily 5</code> — حد ضرر روزانه (٪)");
        sb.AppendLine("<code>/risk max 10</code> — حد ضرر کل (٪)");
        sb.AppendLine("<code>/risk streak 2</code> — باخت پشت سر هم");
        sb.Append("<code>/risk contract 100</code> — اونس در ۱ لات");
        return sb.ToString();
    }

    /// <summary>Applies "/risk name value". Returns the Dari answer.</summary>
    public string ChangeRisk(string name, string value)
    {
        if (!double.TryParse(value.Replace(',', '.').Replace("%", "").Replace("$", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
            return "❌ عدد درست نیست. مثال: <code>/risk percent 0.5</code>";
        var r = settings.Risk;
        switch (name.ToLowerInvariant())
        {
            case "balance": r.Balance = v; break;
            case "percent": case "risk": r.RiskPercent = v; break;
            case "daily": r.DailyLossPercent = v; break;
            case "max": case "drawdown": r.MaxDrawdownPercent = v; break;
            case "streak": r.MaxLossesInRow = (int)v; break;
            case "contract": r.ContractSize = v; break;
            default: return "❌ تنظیم ناشناخته. یکی از این‌ها: balance, percent, daily, max, streak, contract";
        }
        var error = settings.UpdateRisk(r);
        return error is null ? "✅ ذخیره شد.\n\n" + RiskText() : "❌ " + error;
    }

    public string DailyReport(DateTime nowUtc)
    {
        var dayStart = settings.DayStartUtc(nowUtc);
        var all = store.GetAll().Where(s => !s.IsDemo).ToList();
        var today = all.Where(s => s.CreatedUtc >= dayStart || s.ClosedUtc >= dayStart).ToList();
        var closedToday = today.Where(s => s.Status == SignalStatus.Closed && s.ClosedUtc >= dayStart && s.ResultR is not null).ToList();
        var counted = closedToday.Where(RiskRules.Counts).ToList();
        var r = Risk(nowUtc);

        var sb = new StringBuilder($"📋 <b>گزارش روز</b> — {settings.Day(nowUtc)} {settings.Date(nowUtc)}\n\n");
        if (today.Count == 0)
        {
            sb.AppendLine("امروز سیگنالی نبود. (ربات فقط ستاپ‌های خوب را می‌فرستد.)");
        }
        else
        {
            sb.AppendLine($"📈 سیگنال‌های امروز: {today.Count} (گرفتم: {today.Count(s => s.Taken == true)}، نگرفتم: {today.Count(s => s.Taken == false)})");
            sb.AppendLine($"✅ برد: {closedToday.Count(s => s.ResultR > 0)} | ❌ باخت: {closedToday.Count(s => s.ResultR < 0)} | ➖ سربه‌سر: {closedToday.Count(s => s.ResultR == 0)} | ⏳ باز: {today.Count(s => s.IsOpen)}");
            var rSum = counted.Sum(s => s.ResultR!.Value);
            sb.AppendLine($"💵 نتیجهٔ امروز: <b>{rSum.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R</b> ({Signed(r.TodayPnl)})");
        }
        sb.AppendLine();
        sb.AppendLine($"🛡 حد ضرر امروز: {M(r.DailyUsed)} از {M(r.DailyLimit)}");
        sb.AppendLine($"💰 حساب: <b>{M(r.Equity)}</b> (کل: {Signed(r.TotalPnl)})");

        var tomorrowStart = dayStart.AddDays(1);
        var tomorrowNews = news.Events.Where(e => NewsFilter.IsHighImpactUsd(e) && e.TimeUtc >= tomorrowStart && e.TimeUtc < tomorrowStart.AddDays(1)).ToList();
        sb.AppendLine();
        if (tomorrowNews.Count == 0) sb.AppendLine("📰 فردا خبر مهم دالر نیست.");
        else
        {
            sb.AppendLine("📰 <b>خبرهای مهم فردا:</b>");
            foreach (var e in tomorrowNews) sb.AppendLine($"🔴 {settings.Time(e.TimeUtc)} — {WebUtility.HtmlEncode(e.Title)}");
        }
        sb.Append($"\n({settings.Label})");
        return sb.ToString();
    }

    public string BacktestText()
    {
        if (backtest.Running)
            return $"⏳ بک‌تست در حال اجرا… {(backtest.Stage == "download" ? "دانلود تاریخچهٔ قیمت" : $"{backtest.Progress:0}٪")}\nوقتی تمام شود، نتیجه را برایتان می‌فرستم.";
        var b = backtest.Result;
        if (b is null)
            return "🧪 هنوز بک‌تست اجرا نشده.\nبنویسید <code>/backtest run</code> تا استراتژی روی چند ماه تاریخچهٔ واقعی طلا امتحان شود (چند دقیقه طول می‌کشد).";

        var rs = settings.Risk;
        var riskMoney = rs.Balance * rs.RiskPercent / 100;
        var sb = new StringBuilder($"🧪 <b>نتیجهٔ بک‌تست</b>\n{settings.Date(b.FromUtc)} تا {settings.Date(b.ToUtc)} ({b.Candles:N0} کندل ۱۵ دقیقه)\n\n");
        sb.AppendLine($"📈 سیگنال: {b.Signals} | بسته: {b.Closed} | منقضی: {b.Expired} | لغو: {b.Cancelled}");
        sb.AppendLine($"✅ برد: {b.Wins} | ❌ باخت: {b.Losses} | ➖ سربه‌سر: {b.BreakEven}");
        sb.AppendLine($"🎯 درصد برد: <b>{N(b.WinRate)}٪</b>");
        sb.AppendLine($"💵 مجموع: <b>{b.TotalR.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R</b> | میانگین: {b.AverageR.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R | Profit factor: {N(b.ProfitFactor)}");
        sb.AppendLine($"📉 بیشترین افت: {N(b.MaxDrawdownR)}R | بیشترین باخت پشت سر هم: {b.LongestLosingStreak}");
        sb.AppendLine($"💰 با ریسک {N(rs.RiskPercent)}٪ ({M(riskMoney)}) ≈ {Signed(b.TotalR * riskMoney)} | بیشترین افت ≈ {M(b.MaxDrawdownR * riskMoney)}");
        if (b.Months.Count > 0)
        {
            sb.AppendLine("\n<b>ماه به ماه:</b>");
            foreach (var m in b.Months)
                sb.AppendLine($"{(m.R >= 0 ? "🟢" : "🔴")} {m.Month}: {m.Trades} معامله، {m.R.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R");
        }
        if (backtest.FinishedUtc is { } f) sb.AppendLine($"\nاجرا شده: {settings.Date(f)} {settings.Time(f)}");
        sb.AppendLine("💸 هزینهٔ اسپرد و کمیسیون کم شده است.");
        sb.AppendLine("⚠️ نتیجهٔ گذشته تضمین آینده نیست. توقف خبری در بک‌تست حساب نشده.");
        sb.Append("دوباره اجرا: <code>/backtest run</code>");
        return sb.ToString();
    }

    private static string Bar(double used, double limit)
    {
        var p = limit > 0 ? Math.Clamp(used / limit, 0, 1) : 0;
        var full = (int)Math.Round(p * 10);
        var color = p >= 0.7 ? "🟥" : p >= 0.4 ? "🟨" : "🟩";
        return string.Concat(Enumerable.Repeat(color, full)) + string.Concat(Enumerable.Repeat("⬜", 10 - full)) + $" {p * 100:0}٪";
    }

    public static string M(double v) => v.ToString("#,0.00", CultureInfo.InvariantCulture) + "$";
    private static string Signed(double v) => (v > 0 ? "+" : v < 0 ? "-" : "") + M(Math.Abs(v));
    private static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
}
