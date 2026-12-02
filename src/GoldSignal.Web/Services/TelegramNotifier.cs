using System.Globalization;
using System.Net;
using System.Text;
using GoldSignal.Core;
using Microsoft.Extensions.Options;

namespace GoldSignal.Web.Services;

/// <summary>Sends signals and trade updates to a Telegram chat, written in Dari.</summary>
public sealed class TelegramNotifier(HttpClient http, IOptions<AppOptions> options, BotSettings settings, ILogger<TelegramNotifier> log)
{
    public static readonly IReadOnlyDictionary<string, string> ReasonsDari = new Dictionary<string, string>
    {
        ["HTF_H1"] = "روند تایم ۱ ساعته هم‌جهت است",
        ["HTF_H4"] = "روند تایم ۴ ساعته هم‌جهت است",
        ["CHOCH"] = "تغییر کرکتر بازار (CHoCH) در ۱۵ دقیقه",
        ["BOS"] = "شکست ساختار (BOS) در ۱۵ دقیقه",
        ["SWEEP_SWING"] = "نقدینگی سقف/کف قبلی جمع شد (Sweep)",
        ["SWEEP_ASIA"] = "نقدینگی سشن آسیا جمع شد",
        ["FVG"] = "ورود در شکاف قیمت (FVG)",
        ["OB"] = "اوردر بلاک تازه (OB)",
        ["DISCOUNT"] = "ورود در ناحیهٔ ارزان (Discount)",
        ["PREMIUM"] = "ورود در ناحیهٔ گران (Premium)",
        ["KILLZONE_LONDON"] = "در کیل‌زون لندن",
        ["KILLZONE_NY"] = "در کیل‌زون نیویورک",
    };

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(options.Value.TelegramBotToken) && !string.IsNullOrWhiteSpace(options.Value.TelegramChatId);

    public Task SendNewSignalAsync(Signal s, CancellationToken ct)
    {
        var buy = s.Side == Side.Buy;
        var sb = new StringBuilder();
        if (s.IsDemo) sb.AppendLine("🧪 <b>دمو — قیمت‌ها واقعی نیستند، معامله نکنید</b>");
        sb.AppendLine($"{(buy ? "🟢" : "🔴")} <b>سیگنال {(buy ? "خرید" : "فروش")} طلا XAUUSD</b> — {(s.OrderType == OrderType.Market ? "مارکت" : "لیمیت")}");
        sb.AppendLine();
        sb.AppendLine($"ورود: <code>{P(s.Entry)}</code>");
        sb.AppendLine($"حد ضرر: <code>{P(s.StopLoss)}</code>");
        sb.AppendLine($"حد سود ۱: <code>{P(s.Tp1)}</code> (بستن ۵۰٪)");
        sb.AppendLine($"حد سود ۲: <code>{P(s.Tp2)}</code> (بستن ۳۰٪)");
        sb.AppendLine($"حد سود ۳: <code>{P(s.Tp3)}</code> (بستن ۲۰٪)");
        if (s.Lots is { } lots && s.RiskMoney is { } money)
            sb.AppendLine($"📦 حجم پیشنهادی: <b>{lots.ToString("0.00", CultureInfo.InvariantCulture)} لات</b> (ریسک {money.ToString("0.00", CultureInfo.InvariantCulture)}$)");
        sb.AppendLine($"امتیاز: {s.Score}/100");
        sb.AppendLine();
        sb.AppendLine("دلایل:");
        foreach (var r in s.Reasons) sb.AppendLine("• " + (ReasonsDari.TryGetValue(r, out var t) ? t : r));
        if (s.ExpiresUtc is { } exp) sb.AppendLine($"\n⏳ اعتبار سفارش لیمیت تا {settings.Time(exp)} ({settings.Label})");
        sb.AppendLine("\nاین معامله را گرفتید؟ دکمهٔ پایین را بزنید تا در ژورنال ثبت شود.");
        sb.AppendLine("⚠️ این مشورهٔ مالی نیست. همیشه ریسک را مدیریت کنید.");
        return SendAsync(sb.ToString(), ct, JournalButtons(s.Id));
    }

    /// <summary>"I took it" / "I skipped it" buttons under a signal.</summary>
    public static string JournalButtons(long id) => System.Text.Json.JsonSerializer.Serialize(new
    {
        inline_keyboard = new[]
        {
            new[]
            {
                new { text = "✅ گرفتم", callback_data = $"take:{id}" },
                new { text = "❌ نگرفتم", callback_data = $"skip:{id}" },
            },
        },
    });

    /// <summary>One button showing the saved answer; tapping it lets the trader change it.</summary>
    public static string JournalDoneButton(long id, bool taken) => System.Text.Json.JsonSerializer.Serialize(new
    {
        inline_keyboard = new[]
        {
            new[] { new { text = taken ? "✅ گرفتم — ثبت شد (تغییر)" : "❌ نگرفتم — ثبت شد (تغییر)", callback_data = $"undo:{id}" } },
        },
    });

    public Task SendTestAsync(CancellationToken ct) => SendAsync(
        "✅ <b>ربات سیگنال طلا وصل شد</b>\n" +
        "از این به بعد سیگنال‌های XAUUSD (تایم ۱۵ دقیقه، SMC) و آپدیت‌های معامله (حد سود، حد ضرر) اینجا فرستاده می‌شود.\n\n" +
        "⚠️ این مشورهٔ مالی نیست. اول روی حساب دمو امتحان کنید.", ct);

    public Task SendUpdateAsync(Signal s, string text, CancellationToken ct)
    {
        var side = s.Side == Side.Buy ? "خرید" : "فروش";
        var demo = s.IsDemo ? "🧪 دمو — " : "";
        var result = s.ResultR is { } r ? $"\nنتیجه: {r.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R" : "";
        return SendAsync($"{demo}سیگنال #{s.Id} ({side} از {P(s.Entry)})\n{text}{result}", ct);
    }

    /// <summary>The Dari message for a change in a signal's state, or null when there is nothing to say.</summary>
    public static string? DescribeChange(SignalStatus oldStatus, int oldTpHit, Signal s)
    {
        if (s.Status == SignalStatus.Closed)
        {
            return s.CloseReason switch
            {
                "tp3" => "🏆 حد سود ۳ رسید — معامله کامل بسته شد",
                "sl" => "❌ حد ضرر خورد",
                _ => s.TpHit >= 2
                    ? "🔒 باقی معامله در حد سود ۱ بسته شد"
                    : "🔒 باقی معامله در نقطهٔ ورود (سربه‌سر) بسته شد",
            };
        }
        if (s.Status == SignalStatus.Expired) return "⌛ سفارش لیمیت فعال نشد و لغو شد";
        if (s.Status == SignalStatus.Cancelled)
        {
            return s.CloseReason == "news"
                ? "📰 به‌خاطر خبر مهم، سفارش لیمیت لغو شد"
                : "↩️ قیمت بدون ورود به حد سود ۱ رسید؛ سفارش لیمیت لغو شد";
        }

        var lines = new List<string>();
        if (oldStatus == SignalStatus.Pending && s.Status == SignalStatus.Active) lines.Add("✅ سفارش لیمیت فعال شد");
        if (oldTpHit < 1 && s.TpHit >= 1) lines.Add("🎯 حد سود ۱ رسید — ۵۰٪ را ببندید و حد ضرر را به نقطهٔ ورود ببرید");
        if (oldTpHit < 2 && s.TpHit >= 2) lines.Add("🎯 حد سود ۲ رسید — ۳۰٪ دیگر را ببندید و حد ضرر را به حد سود ۱ ببرید");
        return lines.Count > 0 ? string.Join("\n", lines) : null;
    }

    public Task SendTextAsync(string html, CancellationToken ct, string? replyMarkupJson = null) => SendAsync(html, ct, replyMarkupJson);

    private async Task SendAsync(string html, CancellationToken ct, string? replyMarkupJson = null)
    {
        if (!IsConfigured) return;
        var o = options.Value;
        try
        {
            var form = new Dictionary<string, string>
            {
                ["chat_id"] = o.TelegramChatId,
                ["text"] = html,
                ["parse_mode"] = "HTML",
            };
            if (replyMarkupJson is not null) form["reply_markup"] = replyMarkupJson;
            using var content = new FormUrlEncodedContent(form);
            using var response = await http.PostAsync($"https://api.telegram.org/bot{o.TelegramBotToken}/sendMessage", content, ct);
            if (!response.IsSuccessStatusCode)
                log.LogWarning("Telegram returned {Status}: {Body}", response.StatusCode, await response.Content.ReadAsStringAsync(ct));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Could not send the Telegram message");
        }
    }

    private static string P(double price) => WebUtility.HtmlEncode(price.ToString("0.00", CultureInfo.InvariantCulture));

}
