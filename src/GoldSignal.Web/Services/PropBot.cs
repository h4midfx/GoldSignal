using System.Globalization;
using System.Text;
using System.Text.Json;
using GoldSignal.Core;
using Microsoft.Extensions.Options;
using static GoldSignal.Web.Services.SignalTexts;

namespace GoldSignal.Web.Services;

/// <summary>
/// «🏦 Prop firm» in Telegram, buttons only: pick FTMO / FundedNext / The5%ers or your own limits, start a new
/// challenge, or turn it off. The rules then cap the risk in the personal lot size and in auto trade, and say when to
/// skip a signal because its loss could break a limit. Subscribers keep the rules on their profile; the admin (not a
/// subscriber) keeps them on their auto-trade account.
/// </summary>
public sealed class PropBot(SubscriberStore subs, AutoTradeStore accounts, SignalStore signals, TelegramNotifier tg,
    IOptions<AppOptions> options, ILogger<PropBot> log)
{
    public static readonly string[] Button = ["🏦 پراپ فرم", "🏦 Prop firm"];
    private readonly HashSet<long> _askingCustom = [];
    private readonly object _lock = new();

    private long AdminId => long.TryParse(options.Value.TelegramChatId, out var id) ? id : 0;
    private string Lang(long chatId) => subs.Get(chatId)?.Lang ?? "fa";

    /// <summary>The rules of this chat (subscriber profile first, else the auto-trade account), or null.</summary>
    public PropRules? Get(long chatId) => subs.Get(chatId)?.Prop ?? accounts.Get(chatId)?.Prop;

    private bool Set(long chatId, PropRules? rules)
    {
        if (subs.Get(chatId) is not null)
        {
            subs.Change(chatId, s => s.Prop = rules);
            accounts.Change(chatId, a => a.PropInitialBalance = 0); // re-read the balance on the next trade
            return true;
        }
        if (accounts.Get(chatId) is not null)
        {
            accounts.Change(chatId, a => { a.Prop = rules; a.PropInitialBalance = 0; });
            return true;
        }
        return false;
    }

    public async Task<bool> HandleTextAsync(long chatId, string text, CancellationToken ct)
    {
        bool asked;
        lock (_lock) asked = _askingCustom.Remove(chatId);
        if (!asked) return false;
        text = text.Trim();
        if (text.StartsWith('/') || Button.Contains(text)) return false;
        var lang = Lang(chatId);
        var parts = text.Replace('٫', '.').Replace(',', '.').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 2 && double.TryParse(parts[0].TrimEnd('%', '٪'), NumberStyles.Float, CultureInfo.InvariantCulture, out var daily) &&
            double.TryParse(parts[1].TrimEnd('%', '٪'), NumberStyles.Float, CultureInfo.InvariantCulture, out var max) &&
            daily is >= 1 and <= 20 && max >= daily && max <= 50)
        {
            Set(chatId, new PropRules { Firm = L(lang, "دلخواه", "Custom"), DailyLossPct = daily, MaxLossPct = max, StartUtc = DateTime.UtcNow });
            await ShowPanelAsync(chatId, ct, "✅");
        }
        else
        {
            await ShowPanelAsync(chatId, ct, L(lang, "❌ دو عدد بفرستید: ضرر روزانه و ضرر کل به درصد، مثلاً <code>5 10</code>.",
                                                     "❌ Send two numbers: daily loss and max loss in %, e.g. <code>5 10</code>."));
        }
        return true;
    }

    /// <summary>"pf:…" buttons. Returns the short answerCallbackQuery note, or null when not ours.</summary>
    public async Task<string?> HandleCallbackAsync(long chatId, string data, CancellationToken ct)
    {
        if (!data.StartsWith("pf:")) return null;
        var lang = Lang(chatId);
        var p = data.Split(':');
        switch (p[1])
        {
            case "set" when p.Length == 3 && PropGuard.Presets.ContainsKey(p[2]):
                if (!Set(chatId, PropGuard.Preset(p[2], DateTime.UtcNow))) return Missing(lang);
                await ShowPanelAsync(chatId, ct, "✅ " + p[2]);
                return p[2];
            case "custom":
                lock (_lock) _askingCustom.Add(chatId);
                await tg.SendToAsync(chatId, L(lang,
                    "✏️ ضرر روزانه و ضرر کل مجاز را به درصد بفرستید، مثلاً <code>5 10</code> (۵٪ روزانه، ۱۰٪ کل):",
                    "✏️ Send the allowed daily loss and max loss in %, e.g. <code>5 10</code> (5% daily, 10% total):"), ct,
                    JsonSerializer.Serialize(new { force_reply = true, input_field_placeholder = "5 10" }));
                return "";
            case "reset" when Get(chatId) is { } rules:
                rules.StartUtc = DateTime.UtcNow;
                Set(chatId, rules);
                await ShowPanelAsync(chatId, ct, L(lang, "🔄 چالش جدید از همین حالا حساب می‌شود.", "🔄 A new challenge counts from now."));
                return "";
            case "off":
                Set(chatId, null);
                await ShowPanelAsync(chatId, ct, L(lang, "⛔ حالت پراپ خاموش شد.", "⛔ Prop mode is off."));
                return "";
            default:
                await ShowPanelAsync(chatId, ct);
                return "";
        }
    }

    private static string Html(string text) => System.Net.WebUtility.HtmlEncode(text);

    private static string Missing(string lang) => L(lang, "اول /start را بزنید", "Tap /start first");

    public async Task ShowPanelAsync(long chatId, CancellationToken ct, string? note = null)
    {
        var lang = Lang(chatId);
        var rules = Get(chatId);
        var sub = subs.Get(chatId);
        var sb = new StringBuilder(note is null ? "" : note + "\n\n");
        sb.AppendLine(L(lang, "🏦 <b>حالت پراپ فرم</b>", "🏦 <b>Prop firm mode</b>"));
        if (rules is null)
        {
            sb.AppendLine(L(lang,
                "خاموش است. اگر چالش پراپ (FTMO، FundedNext…) دارید روشنش کنید: ریسک هر معامله طوری کم می‌شود که یک روز بد حد ضرر روزانه را نشکند، و وقتی یک سیگنال می‌تواند به حد ضرر روزانه یا کل نزدیک شود، ربات می‌گوید «این یکی را رد کنید».",
                "Off. Turn it on if you trade a prop challenge (FTMO, FundedNext…): the risk per trade is lowered so one bad day cannot break the daily limit, and the bot tells you to skip a signal when it could bring you close to the daily or max loss limit."));
        }
        else
        {
            sb.AppendLine(L(lang, $"فرم: <b>{Html(rules.Firm)}</b> | ضرر روزانه {rules.DailyLossPct:0.#}٪ | ضرر کل {rules.MaxLossPct:0.#}٪",
                                  $"Firm: <b>{Html(rules.Firm)}</b> | daily loss {rules.DailyLossPct:0.#}% | max loss {rules.MaxLossPct:0.#}%"));
            sb.AppendLine(L(lang, $"شروع چالش: {rules.StartUtc:dd.MM.yyyy}", $"Challenge start: {rules.StartUtc:dd.MM.yyyy}"));
            var wanted = sub?.RiskPercent ?? accounts.Get(chatId)?.RiskPercent ?? 1;
            var check = PropGuard.Check(rules, wanted, signals.GetAll().Where(s => s.SentTo.Contains(chatId) || chatId == AdminId), DateTime.UtcNow);
            sb.AppendLine(L(lang, $"ریسک هر معامله: <b>{check.RiskPct:0.##}٪</b>{(check.RiskPct < wanted ? $" (به‌جای {wanted:0.##}٪)" : "")}",
                                  $"Risk per trade: <b>{check.RiskPct:0.##}%</b>{(check.RiskPct < wanted ? $" (instead of {wanted:0.##}%)" : "")}"));
            sb.AppendLine(L(lang, $"تخمین از سیگنال‌ها — امروز: {check.TodayPct:+0.##;-0.##;0}٪ | از شروع: {check.TotalPct:+0.##;-0.##;0}٪",
                                  $"Estimate from the signals — today: {check.TodayPct:+0.##;-0.##;0}% | since start: {check.TotalPct:+0.##;-0.##;0}%"));
            sb.AppendLine(check.Ok ? L(lang, "✅ سیگنال بعدی مجاز است.", "✅ The next signal is allowed.")
                                   : "⛔ " + Reason(check.Reason, lang));
            if (sub?.AccountSize is null && accounts.Get(chatId) is null)
                sb.AppendLine(L(lang, "\n📦 برای حجم لات دقیق، «📦 حجم لات من» را هم تنظیم کنید.", "\n📦 For an exact lot size, also set «📦 My lot size»."));
            sb.AppendLine(L(lang, "\nقوانین فرم‌ها عوض می‌شود؛ قوانین چالش خودتان را چک کنید. ربات ۲۰٪ فاصلهٔ امن از هر حد نگه می‌دارد.",
                                  "\nFirms change their rules; check your own challenge's rules. The bot keeps a 20% safety margin from every limit."));
        }
        object B(string text, string d) => new { text, callback_data = d };
        var rows = new List<object[]>
        {
            PropGuard.Presets.Keys.Select(f => B((rules?.Firm == f ? "✅ " : "") + f, "pf:set:" + f)).ToArray(),
            new[] { B(L(lang, "✏️ حد دلخواه", "✏️ Custom limits"), "pf:custom"), B(L(lang, "🔄 چالش جدید", "🔄 New challenge"), "pf:reset") },
        };
        if (rules is not null) rows.Add([B(L(lang, "⛔ خاموش", "⛔ Turn off"), "pf:off")]);
        await tg.SendToAsync(chatId, sb.ToString(), ct, JsonSerializer.Serialize(new { inline_keyboard = rows }));
    }

    public static string Reason(string? code, string lang) => code switch
    {
        "MAX" => L(lang, "به حد ضرر کل چالش نزدیک هستید؛ سیگنال‌ها را رد کنید تا حساب نسوزد.", "You are close to the challenge's max loss; skip signals so the account is not lost."),
        "DAILY" => L(lang, "امروز به حد ضرر روزانه نزدیک هستید؛ این سیگنال را رد کنید. فردا (نیمه‌شب اروپا) دوباره مجاز است.", "You are close to today's loss limit; skip this signal. Allowed again tomorrow (midnight in Europe)."),
        _ => "",
    };
}
