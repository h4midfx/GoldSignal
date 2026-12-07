using System.Globalization;
using System.Text;
using System.Text.Json;
using GoldSignal.Core;

namespace GoldSignal.Web.Services;

/// <summary>
/// The admin's panels for 📊 → «⚙️ تنظیمات استراتژی» (each rule with one-tap buttons; saved in data/bot-settings.json,
/// used from the next check) and «🪙 کریپتو» (exactly one crypto market sends signals, or none).
/// </summary>
public static class StrategyAdmin
{
    private static readonly Dictionary<string, string> Names = new()
    {
        ["MinScore"] = "حداقل امتیاز ستاپ",
        ["KillzoneOnly"] = "فقط ساعت‌های اصلی (کیل‌زون)",
        ["RequireH4"] = "روند ۴ ساعته هم لازم",
        ["RequireSweep"] = "Sweep (جمع شدن نقدینگی) اجباری",
        ["NewsBefore"] = "توقف قبل از خبر (دقیقه)",
        ["NewsAfter"] = "توقف بعد از خبر (دقیقه)",
        ["LimitExpiryCandles"] = "اعتبار لیمیت (کندل ۱۵ دقیقه)",
        ["Tp1R"] = "حد سود ۱ (R)",
        ["MaxRiskAtr"] = "بیشترین حد ضرر (× ATR)",
    };

    private static readonly Dictionary<string, double[]> Steps = new()
    {
        ["NewsBefore"] = [15, 30, 45, 60],
        ["NewsAfter"] = [15, 30, 45, 60],
        ["LimitExpiryCandles"] = [4, 8, 12, 16],
        ["Tp1R"] = [1, 1.5, 2],
        ["MaxRiskAtr"] = [2, 3, 4],
    };

    private static bool IsSwitch(string key) => key is "KillzoneOnly" or "RequireH4" or "RequireSweep";

    private static string Show(string key, double v) =>
        IsSwitch(key) ? (v >= 0.5 ? "روشن ✅" : "خاموش ⛔") : v.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>The next value a button sets: the next step in the list (wrapping), or on/off for switches.</summary>
    public static double Next(string key, double current)
    {
        if (IsSwitch(key)) return current >= 0.5 ? 0 : 1;
        var steps = Steps[key];
        return steps.FirstOrDefault(x => x > current + 1e-9, steps[0]);
    }

    public static (string Text, string Markup) Panel(BotSettings settings, SignalSettings s, string? note = null)
    {
        var sb = new StringBuilder(note is null ? "" : note + "\n\n");
        sb.AppendLine("⚙️ <b>تنظیمات استراتژی</b> (از بررسی بعدی اعمال می‌شود)\n");
        foreach (var key in BotSettings.StrategyKeys.Keys)
        {
            var v = BotSettings.Read(s, key);
            var d = settings.StrategyDefault(key);
            sb.AppendLine($"• {Names[key]}: <b>{Show(key, v)}</b>{(v != d ? $" <i>(اصلی: {Show(key, d)})</i>" : "")}");
        }
        sb.AppendLine("\nسخت‌گیرتر (امتیاز بیشتر، H4، Sweep) = سیگنال کمتر ولی معمولاً تمیزتر. قبل از تغییر بزرگ، «🧪 بک‌تست» یا «🔬 چک ماهانه» را بزنید.");
        var rows = new List<object[]>
        {
            new object[]
            {
                new { text = $"امتیاز −5 ({s.MinScore - 5})", callback_data = $"cmd:/strategy set MinScore {s.MinScore - 5}" },
                new { text = $"امتیاز +5 ({s.MinScore + 5})", callback_data = $"cmd:/strategy set MinScore {s.MinScore + 5}" },
            },
        };
        foreach (var pair in new[] { ("KillzoneOnly", "RequireH4"), ("RequireSweep", "Tp1R"), ("NewsBefore", "NewsAfter"), ("LimitExpiryCandles", "MaxRiskAtr") })
            rows.Add([Button(pair.Item1, s), Button(pair.Item2, s)]);
        rows.Add([new { text = "↩️ همه به حالت اصلی", callback_data = "cmd:/strategy reset" }]);
        return (sb.ToString(), JsonSerializer.Serialize(new { inline_keyboard = rows }));
    }

    private static object Button(string key, SignalSettings s)
    {
        var next = Next(key, BotSettings.Read(s, key));
        var label = IsSwitch(key) ? $"{(next >= 0.5 ? "✅" : "⛔")} {Names[key]}" : $"{Names[key]} → {Show(key, next)}";
        return new { text = label, callback_data = $"cmd:/strategy set {key} {next.ToString(CultureInfo.InvariantCulture)}" };
    }

    /// <summary>/strategy · /strategy set Key Value · /strategy reset.</summary>
    public static (string Text, string Markup) Command(string text, BotSettings settings, SignalSettings s)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 2 && parts[1] == "reset")
        {
            settings.ResetStrategy();
            return Panel(settings, s, "↩️ همهٔ تنظیمات استراتژی به حالت اصلی برگشت.");
        }
        if (parts.Length == 4 && parts[1] == "set" && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            var error = settings.SetStrategy(parts[2], value);
            return Panel(settings, s, error is null ? $"✅ {Names.GetValueOrDefault(parts[2], parts[2])}: {Show(parts[2], value)}" : "❌ " + error);
        }
        return Panel(settings, s);
    }

    /// <summary>/crypto · /crypto BTC/USD · /crypto off — only one crypto market at a time.</summary>
    public static (string Text, string Markup) Crypto(string text, BotSettings settings, MarketShadowService shadow)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string? note = null;
        if (parts.Length == 2)
        {
            if (parts[1] == "off") { settings.SetCrypto(null); note = "⛔ سیگنال کریپتو خاموش شد (فقط طلا)."; }
            else if (BotSettings.CryptoChoices.Contains(parts[1], StringComparer.OrdinalIgnoreCase))
            {
                settings.SetCrypto(parts[1]);
                note = $"🚀 <b>{parts[1].ToUpperInvariant().Replace("/", "")} روشن شد.</b> از بررسی بعدی، سیگنال‌هایش برای شما و مشترکین فرستاده می‌شود.";
            }
        }
        var live = settings.LiveCrypto;
        var sb = new StringBuilder(note is null ? "" : note + "\n\n");
        sb.AppendLine("🪙 <b>سیگنال کریپتو</b> — همیشه فقط <b>یک</b> ارز\n");
        sb.AppendLine($"الان: <b>{(live is null ? "خاموش (فقط طلا)" : live.Replace("/", "") + "T")}</b>");
        sb.AppendLine("• همان استراتژی طلا، ولی هر روز هفته (کریپتو آخر هفته هم باز است). قیمت از Bybit. حجم لات: ۱ لات = ۱ کوین.");
        sb.AppendLine("• هر سیگنال کریپتو مثل طلا یک سیگنال از اعتبار کاربر کم می‌کند (VIP رایگان).");
        sb.AppendLine("• هر کاربر در ⚙️ تنظیمات می‌تواند سیگنال کریپتو را برای خودش خاموش کند.");
        sb.AppendLine("• ترید خودکار از نماد BTC در 🤖 → «₿ BTC» استفاده می‌کند (پیش‌فرض BTCUSD).");
        if (shadow.Signals("BTC/USD") is { Count: > 0 } rec)
        {
            var closed = rec.Where(x => x.Status == SignalStatus.Closed && x.ResultR is not null).ToList();
            sb.AppendLine($"\n🌑 آزمایش سایه‌ای BTC تا حالا: {rec.Count} سیگنال، بسته {closed.Count}، جمع {closed.Sum(x => x.ResultR!.Value).ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture)}R");
        }
        var rows = BotSettings.CryptoChoices.Select(c => new object[]
        {
            new { text = (c.Equals(live, StringComparison.OrdinalIgnoreCase) ? "✅ " : "🪙 ") + c.Replace("/", "") + "T", callback_data = $"cmd:/crypto {c}" },
        }).Append([new { text = live is null ? "✅ خاموش" : "⛔ خاموش (فقط طلا)", callback_data = "cmd:/crypto off" }]).ToList();
        return (sb.ToString(), JsonSerializer.Serialize(new { inline_keyboard = rows }));
    }
}
