using System.Globalization;
using System.Net;
using System.Text;
using GoldSignal.Core;
using Microsoft.Extensions.Options;

namespace GoldSignal.Web.Services;

/// <summary>
/// Sends signals and trade updates to your Telegram chat, written in Dari. When TelegramChannelId is set, a copy of
/// every signal, chart and trade update also goes to that public channel so other people can follow.
/// </summary>
public sealed class TelegramNotifier(HttpClient http, IOptions<AppOptions> options, BotSettings settings, SubscriberStore subs, ILogger<TelegramNotifier> log)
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

    /// <summary>True when a public channel is set that also gets signals and trade updates.</summary>
    public bool HasChannel => IsConfigured && !string.IsNullOrWhiteSpace(options.Value.TelegramChannelId);

    /// <summary>
    /// True when signals are sold and the channel should only get teasers: "new signal for members" with a link to
    /// the bot, and the full levels once the trade is over (so the channel shows every result, wins and losses).
    /// </summary>
    public bool ChannelTeaser => HasChannel && subs.Sales is { Enabled: true, ChannelTeaser: true };

    public async Task SendNewSignalAsync(Signal s, CancellationToken ct)
    {
        await SendAsync(NewSignalText(s, forChannel: false), ct, JournalButtons(s.Id));
        if (GroupChat is { } group && !s.IsDemo) await SendAsync(NewSignalText(s, forChannel: true), ct, chatId: group); // Phase 51: paying members see it all
        if (!HasChannel || s.IsDemo && ChannelTeaser) return;
        await SendAsync((ChannelTeaser ? TeaserText(s, await BotUsernameAsync(ct), subs.Sales.TrialSignals) : NewSignalText(s, forChannel: true))
                        + ProofLine(s, options.Value.PublicUrl), ct, chatId: options.Value.TelegramChannelId);
    }

    /// <summary>Phase 37: the fingerprint under each channel signal, and where to check it.</summary>
    public static string ProofLine(Signal s, string? publicUrl)
    {
        var url = string.IsNullOrWhiteSpace(publicUrl) ? "" : publicUrl.TrimEnd('/') + "/track";
        return $"\n\n🔏 اثر انگشت سیگنال #{s.Id}: <code>{SignalProof.Short(s)}</code>" +
               (url.Length > 0 ? $"\nبعداً همه می‌توانند ببینند که هیچ سطحی عوض نشده: {url}" : "\n(بعد از بسته شدن، سطح‌ها با همین اثر انگشت قابل بررسی است.)");
    }

    private string? _botUsername;

    /// <summary>The bot's @username, asked from Telegram once.</summary>
    public async Task<string?> BotUsernameAsync(CancellationToken ct)
    {
        if (_botUsername is not null) return _botUsername;
        if (await CallAsync("getMe", new { }, ct) is { } me && me.TryGetProperty("username", out var u)) _botUsername = u.GetString();
        return _botUsername;
    }

    /// <summary>Link to the bot, or "" when the username is unknown.</summary>
    public static string BotLink(string? botUsername) => string.IsNullOrEmpty(botUsername) ? "" : $"https://t.me/{botUsername}";

    /// <summary>The channel post for a new signal in teaser mode: side and score, no levels.</summary>
    public static string TeaserText(Signal s, string? botUsername, int trialSignals)
    {
        var buy = s.Side == Side.Buy;
        var link = BotLink(botUsername);
        return $"🔔 <b>سیگنال جدید {(buy ? "خرید 🟢" : "فروش 🔴")} {SignalTexts.DisplayMarket(s)}</b> همین حالا برای اعضا فرستاده شد (امتیاز {s.Score}/100).\n" +
               "ورود، حد ضرر و حد سودها در ربات است" + (link.Length > 0 ? $": {link}" : ".") + "\n" +
               (trialSignals > 0 ? $"🎁 اعضای جدید {trialSignals} سیگنال آزمایشی رایگان می‌گیرند.\n" : "") +
               "نتیجهٔ این سیگنال (برد یا باخت) بعد از بسته شدن همین‌جا گذاشته می‌شود.\n\n" +
               $"🔔 New {(buy ? "BUY" : "SELL")} {SignalTexts.DisplayMarket(s)} signal sent to members." + (link.Length > 0 ? $" Get it: {link}" : "");
    }

    /// <summary>
    /// The channel post for a trade update in teaser mode. TP hits are shown; when the trade is over, the full
    /// levels are shown too, so anyone can check the result on a chart.
    /// </summary>
    public static string TeaserUpdate(Signal s, string text, string? botUsername)
    {
        var sb = new StringBuilder(UpdateMessage(s, text));
        if (!s.IsOpen)
        {
            var d = s.PriceDigits;
            string F(double v) => v.ToString("F" + d, CultureInfo.InvariantCulture);
            sb.Append($"\n\n📋 سطح‌های این سیگنال: ورود {F(s.Entry)} | حد ضرر {F(s.StopLoss)} | TP1 {F(s.Tp1)} | TP2 {F(s.Tp2)} | TP3 {F(s.Tp3)}");
            sb.Append($"\n🔏 <code>{System.Net.WebUtility.HtmlEncode(SignalProof.Canonical(s))}</code> → SHA-256 = <code>{SignalProof.Short(s)}</code>…");
        }
        var link = BotLink(botUsername);
        if (link.Length > 0) sb.Append($"\n\n💎 سیگنال‌های بعدی را زودتر بگیرید: {link}");
        return sb.ToString();
    }

    /// <summary>Sends to the public channel only (weekly results), if one is set.</summary>
    public async Task SendChannelAsync(string html, CancellationToken ct)
    {
        if (HasChannel) await SendAsync(html, ct, chatId: options.Value.TelegramChannelId);
    }

    /// <summary>
    /// The new-signal message. The channel copy leaves out the lot size (it is worked out from your own account and
    /// risk) and the journal buttons (only you keep a journal).
    /// </summary>
    private string NewSignalText(Signal s, bool forChannel)
    {
        var buy = s.Side == Side.Buy;
        var sb = new StringBuilder();
        if (s.IsDemo) sb.AppendLine("🧪 <b>دمو — قیمت‌ها واقعی نیستند، معامله نکنید</b>");
        sb.AppendLine($"{(buy ? "🟢" : "🔴")} <b>سیگنال {(buy ? "خرید" : "فروش")} {(s.PriceDigits == 3 ? "نقره" : "طلا")} {SignalTexts.DisplayMarket(s)}</b> — {(s.OrderType == OrderType.Market ? "مارکت" : "لیمیت")}");
        sb.AppendLine();
        var d = s.PriceDigits;
        sb.AppendLine($"ورود: <code>{P(s.Entry, d)}</code>");
        sb.AppendLine($"حد ضرر: <code>{P(s.StopLoss, d)}</code>");
        sb.AppendLine($"حد سود ۱: <code>{P(s.Tp1, d)}</code> (بستن ۵۰٪)");
        sb.AppendLine($"حد سود ۲: <code>{P(s.Tp2, d)}</code> (بستن ۳۰٪)");
        sb.AppendLine($"حد سود ۳: <code>{P(s.Tp3, d)}</code> (بستن ۲۰٪)");
        if (!forChannel && s.Lots is { } lots && s.RiskMoney is { } money)
            sb.AppendLine(LotLine(lots, money, s));
        if (!forChannel && LotTable(s) is { Length: > 0 } table) sb.Append(table);
        sb.AppendLine($"امتیاز: {s.Score}/100");
        sb.AppendLine();
        sb.AppendLine("دلایل:");
        foreach (var r in s.Reasons) sb.AppendLine("• " + (ReasonsDari.TryGetValue(r, out var t) ? t : r));
        if (s.ExpiresUtc is { } exp) sb.AppendLine($"\n⏳ اعتبار سفارش لیمیت تا {settings.Time(exp)} ({settings.Label})");
        if (!forChannel) sb.AppendLine("\nاین معامله را گرفتید؟ دکمهٔ پایین را بزنید تا در ژورنال ثبت شود.");
        else sb.AppendLine("\n📦 حجم لات را خودتان بر اساس حساب و ریسک خود حساب کنید.");
        sb.AppendLine("⚠️ این مشورهٔ مالی نیست. همیشه ریسک را مدیریت کنید.");
        return sb.ToString();
    }

    /// <summary>
    /// Phase 161: lots for each risk step from the account size in the settings, e.g. "0.50 لات = ۰.۵٪ (50$)".
    /// Empty for old signals without the account size.
    /// </summary>
    public static string LotTable(Signal s)
    {
        if (s.Equity is not { } equity || s.ContractSize is not { } contract) return "";
        return LotTable(equity, s.Entry, s.StopLoss, contract);
    }

    /// <summary>Phase 161: the lot / risk table for any entry and stop.</summary>
    public static string LotTable(double equity, double entry, double stopLoss, double contract)
    {
        if (equity <= 0) return "";
        var rows = RiskRules.LotLadder(equity, entry, stopLoss, contract);
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine($"📊 لات و ریسک (حساب {equity.ToString("#,0", inv)}$):");
        foreach (var (pct, lots, money) in rows)
            sb.AppendLine($"• <code>{lots.ToString("0.00", inv)}</code> لات = {pct.ToString("0.##", inv)}٪ ریسک ({money.ToString("0.##", inv)}$)");
        // Phase 165: say why the small steps are missing (even 0.01 lot risks more).
        if (rows.Count < RiskRules.LadderPercents.Length)
        {
            var minRisk = Math.Round(Math.Abs(entry - stopLoss) * contract * 0.01, 2);
            sb.AppendLine($"• کمترین حجم <code>0.01</code> لات = {(minRisk / equity * 100).ToString("0.##", inv)}٪ ریسک ({minRisk.ToString("0.##", inv)}$)");
        }
        return sb.ToString();
    }

    /// <summary>
    /// The suggested lot line. Phase 165: when even 0.01 lot risks more than the set money it used to say "0.00 lots";
    /// now it says 0.01 is the smallest and what it really risks.
    /// </summary>
    public static string LotLine(double lots, double money, Signal s)
    {
        var inv = CultureInfo.InvariantCulture;
        if (lots >= 0.01)
            return $"📦 حجم پیشنهادی: <b>{lots.ToString("0.00", inv)} لات</b> (ریسک {money.ToString("0.00", inv)}$)";
        var minRisk = MinLotRisk(s);
        var pct = s.Equity is > 0 ? $" = {(minRisk / s.Equity.Value * 100).ToString("0.##", inv)}٪ حساب" : "";
        return $"📦 حجم پیشنهادی: <b>0.01 لات</b> (کمترین حجم)\n⚠️ حتی 0.01 لات {minRisk.ToString("0.00", inv)}$ ریسک دارد{pct}، " +
               $"بیشتر از {money.ToString("0.00", inv)}$ تنظیم‌شده. با احتیاط یا این را رد کنید.";
    }

    /// <summary>Phase 165: money lost at the stop with the smallest lot (0.01).</summary>
    public static double MinLotRisk(Signal s) => Math.Round(Math.Abs(s.Entry - s.StopLoss) * (s.ContractSize ?? 100) * 0.01, 2);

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
            new[] { new { text = CloseLabel, callback_data = $"close:{id}" } },
        },
    });

    public const string CloseLabel = "🔒 بستم — قیمت را ثبت کن";

    /// <summary>Only the "I closed it" button, under trade updates in your own chat.</summary>
    public static string CloseButton(long id) => System.Text.Json.JsonSerializer.Serialize(new
    {
        inline_keyboard = new[] { new[] { new { text = CloseLabel, callback_data = $"close:{id}" } } },
    });

    /// <summary>Shown after your close is saved: change the price, or remove it.</summary>
    public static string ClosedButtons(long id) => System.Text.Json.JsonSerializer.Serialize(new
    {
        inline_keyboard = new[]
        {
            new[]
            {
                new { text = "✏️ قیمت دیگر", callback_data = $"close:{id}" },
                new { text = "↩️ پاک کن", callback_data = $"unclose:{id}" },
            },
        },
    });

    /// <summary>One button showing the saved answer; tapping it lets the trader change it.</summary>
    public static string JournalDoneButton(long id, bool taken) => System.Text.Json.JsonSerializer.Serialize(new
    {
        inline_keyboard = new[]
        {
            new[] { new { text = taken ? "✅ گرفتم — ثبت شد (تغییر)" : "❌ نگرفتم — ثبت شد (تغییر)", callback_data = $"undo:{id}" } },
            new[] { new { text = CloseLabel, callback_data = $"close:{id}" } },
        }.Take(taken ? 2 : 1),
    });

    public Task SendTestAsync(CancellationToken ct) => SendAsync(
        "✅ <b>ربات سیگنال طلا وصل شد</b>\n" +
        "از این به بعد سیگنال‌های XAUUSD (تایم ۱۵ دقیقه، SMC) و آپدیت‌های معامله (حد سود، حد ضرر) اینجا فرستاده می‌شود.\n\n" +
        "⚠️ این مشورهٔ مالی نیست. اول روی حساب دمو امتحان کنید.", ct);

    /// <summary>The text of a trade update (TP hit, SL, cancelled…), the same for you, the channel and subscribers.</summary>
    public static string UpdateMessage(Signal s, string text)
    {
        var side = s.Side == Side.Buy ? "خرید" : "فروش";
        var demo = s.IsDemo ? "🧪 دمو — " : "";
        var result = s.ResultR is { } r ? $"\nنتیجه: {r.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R" : "";
        return $"{demo}سیگنال #{s.Id}{(s.PriceDigits == 3 ? " " + SignalTexts.DisplayMarket(s) : "")} ({side} از {P(s.Entry, s.PriceDigits)})\n{text}{result}";
    }

    /// <param name="channelBadge">Phase 72: the 30-day win-rate line, added to channel posts of finished signals.</param>
    public async Task SendUpdateAsync(Signal s, string text, CancellationToken ct, string? channelBadge = null)
    {
        var message = UpdateMessage(s, text);
        // In your own chat: a button to save your own close price, until you have.
        await SendAsync(message, ct, s.Taken != false && s.MyResultR is null && !s.IsDemo && s.Status is SignalStatus.Active or SignalStatus.Closed
            ? CloseButton(s.Id) : null);
        if (GroupChat is { } group && !s.IsDemo) await SendAsync(message, ct, chatId: group);
        if (!HasChannel) return;
        var badge = channelBadge is { Length: > 0 } && !s.IsOpen ? "\n\n" + channelBadge : "";
        if (!ChannelTeaser) await SendAsync(message + badge, ct, chatId: options.Value.TelegramChannelId);
        else if (!s.IsDemo) await SendAsync(TeaserUpdate(s, text, await BotUsernameAsync(ct)) + badge, ct, chatId: options.Value.TelegramChannelId);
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

    /// <summary>Sends a PNG picture (the signal chart) with a short caption.</summary>
    public async Task SendPhotoAsync(byte[] png, string caption, CancellationToken ct)
    {
        if (!IsConfigured || png.Length == 0) return;
        await SendPhotoToAsync(options.Value.TelegramChatId, png, caption, ct);
        if (GroupChat is { } group) await SendPhotoToAsync(group, png, caption, ct);
        // The chart shows the entry zone, so in teaser mode it stays with members.
        if (HasChannel && !ChannelTeaser) await SendPhotoToAsync(options.Value.TelegramChannelId, png, caption, ct);
    }

    /// <summary>Phase 51: the members group's chat id when it should get signals, else null.</summary>
    private string? GroupChat => IsConfigured && subs.Sales is { GroupChatId: { } g, GroupSignals: true } ? g.ToString(CultureInfo.InvariantCulture) : null;

    /// <summary>Phase 34: true when the weekly best-signal post should go to the public channel.</summary>
    public bool WeeklyBestOn => HasChannel && subs.Sales.WeeklyBest;

    /// <summary>A picture for the public channel only (the weekly best signal).</summary>
    public async Task SendChannelPhotoAsync(byte[] png, string caption, CancellationToken ct)
    {
        if (HasChannel && png.Length > 0) await SendPhotoToAsync(options.Value.TelegramChannelId, png, caption, ct);
    }

    /// <summary>Sends a picture to your own chat only (reports with account results), never to the channel.</summary>
    public async Task SendPrivatePhotoAsync(byte[] png, string caption, CancellationToken ct)
    {
        if (!IsConfigured || png.Length == 0) return;
        await SendPhotoToAsync(options.Value.TelegramChatId, png, caption, ct);
    }

    /// <summary>Sends a file (the CSV export) to your own chat only.</summary>
    public async Task SendPrivateDocumentAsync(byte[] content, string fileName, string caption, CancellationToken ct)
    {
        if (!IsConfigured) return;
        var o = options.Value;
        try
        {
            using var form = new MultipartFormDataContent
            {
                { new StringContent(o.TelegramChatId), "chat_id" },
                { new StringContent(caption), "caption" },
            };
            form.Add(new ByteArrayContent(content), "document", fileName);
            using var response = await http.PostAsync($"https://api.telegram.org/bot{o.TelegramBotToken}/sendDocument", form, ct);
            if (!response.IsSuccessStatusCode)
                log.LogWarning("Telegram sendDocument returned {Status}: {Body}", response.StatusCode, await response.Content.ReadAsStringAsync(ct));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Could not send the file");
        }
    }

    private async Task SendPhotoToAsync(string chatId, byte[] png, string caption, CancellationToken ct, bool silent = false)
    {
        var o = options.Value;
        try
        {
            using var form = new MultipartFormDataContent
            {
                { new StringContent(chatId), "chat_id" },
                { new StringContent(caption), "caption" },
            };
            if (silent) form.Add(new StringContent("true"), "disable_notification");
            var file = new ByteArrayContent(png);
            file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
            form.Add(file, "photo", "signal.png");
            using var response = await http.PostAsync($"https://api.telegram.org/bot{o.TelegramBotToken}/sendPhoto", form, ct);
            if (!response.IsSuccessStatusCode)
                log.LogWarning("Telegram sendPhoto returned {Status}: {Body}", response.StatusCode, await response.Content.ReadAsStringAsync(ct));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Could not send the chart picture to {Chat}", chatId);
        }
    }

    private async Task SendAsync(string html, CancellationToken ct, string? replyMarkupJson = null, string? chatId = null)
    {
        if (!IsConfigured) return;
        var o = options.Value;
        try
        {
            var form = new Dictionary<string, string>
            {
                ["chat_id"] = chatId ?? o.TelegramChatId,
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

    private static string P(double price, int digits = 2) => WebUtility.HtmlEncode(price.ToString("F" + digits, CultureInfo.InvariantCulture));

    /// <summary>The signal text without lot size or journal buttons (for the channel and for subscribers).</summary>
    public string PublicSignalText(Signal s) => NewSignalText(s, forChannel: true);

    /// <summary>Sends a message to any chat. Returns false when Telegram refused it (for example the user blocked the bot).</summary>
    /// <param name="silent">Phase 55: no sound or vibration (everything except signals, trade updates and alerts the user asked for).</param>
    /// <summary>Phase 77: set at start-up; true while the user is in their quiet hours (messages then arrive without sound).</summary>
    public Func<long, bool>? IsQuiet { get; set; }

    public async Task<bool> SendToAsync(long chatId, string html, CancellationToken ct, string? replyMarkupJson = null, bool silent = false)
    {
        silent |= IsQuiet?.Invoke(chatId) == true;
        var body = new Dictionary<string, object?> { ["chat_id"] = chatId, ["text"] = html, ["parse_mode"] = "HTML" };
        if (silent) body["disable_notification"] = true;
        // Telegram refuses "reply_markup": null ("object expected as reply markup"), so leave it out when there is none.
        if (replyMarkupJson is not null) body["reply_markup"] = System.Text.Json.JsonDocument.Parse(replyMarkupJson).RootElement;
        var result = await CallAsync("sendMessage", body, ct);
        return result is not null;
    }

    /// <summary>Phase 69: downloads a file a user sent (getFile), at most 8 MB. Null on any failure.</summary>
    public async Task<byte[]?> DownloadFileAsync(string fileId, CancellationToken ct)
    {
        if (await CallAsync("getFile", new { file_id = fileId }, ct) is not { } f || !f.TryGetProperty("file_path", out var path)) return null;
        if (f.TryGetProperty("file_size", out var size) && size.GetInt64() > 8_000_000) return null;
        try
        {
            return await http.GetByteArrayAsync($"https://api.telegram.org/file/bot{options.Value.TelegramBotToken}/{path.GetString()}", ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            log.LogWarning("Could not download a Telegram file: {Message}", ex.Message);
            return null;
        }
    }

    public Task SendPhotoToChatAsync(long chatId, byte[] png, string caption, CancellationToken ct, bool silent = false) =>
        png.Length == 0 ? Task.CompletedTask : SendPhotoToAsync(chatId.ToString(CultureInfo.InvariantCulture), png, caption, ct, silent || IsQuiet?.Invoke(chatId) == true);

    /// <summary>
    /// Calls any Telegram Bot API method with a JSON body. Returns the "result" element, or null on failure.
    /// Used for payments (sendInvoice, answerPreCheckoutQuery, refundStarPayment).
    /// </summary>
    /// <summary>Phase 147: how a message to one member ended.</summary>
    public enum SendResult { Ok, Gone, Failed }

    /// <summary>Telegram's answer that the member blocked the bot or the chat no longer exists (not a network problem).</summary>
    public static bool IsGoneAnswer(int status, string body) =>
        status == 403 || (status == 400 && (body.Contains("chat not found", StringComparison.OrdinalIgnoreCase) ||
                                            body.Contains("user is deactivated", StringComparison.OrdinalIgnoreCase)));

    /// <summary>Like <see cref="SendToAsync"/>, but tells a blocked member apart from a dropped connection.</summary>
    public async Task<SendResult> SendToCheckedAsync(long chatId, string html, CancellationToken ct, string? replyMarkupJson = null, bool silent = false)
    {
        silent |= IsQuiet?.Invoke(chatId) == true;
        var body = new Dictionary<string, object?> { ["chat_id"] = chatId, ["text"] = html, ["parse_mode"] = "HTML" };
        if (silent) body["disable_notification"] = true;
        if (replyMarkupJson is not null) body["reply_markup"] = System.Text.Json.JsonDocument.Parse(replyMarkupJson).RootElement;
        var (result, gone) = await CallCheckedAsync("sendMessage", body, ct);
        return result is not null ? SendResult.Ok : gone ? SendResult.Gone : SendResult.Failed;
    }

    public async Task<System.Text.Json.JsonElement?> CallAsync(string method, object body, CancellationToken ct) =>
        (await CallCheckedAsync(method, body, ct)).Result;

    private async Task<(System.Text.Json.JsonElement? Result, bool Gone)> CallCheckedAsync(string method, object body, CancellationToken ct)
    {
        if (!IsConfigured) return (null, false);
        try
        {
            var json = System.Text.Json.JsonSerializer.Serialize(body, new System.Text.Json.JsonSerializerOptions
            {
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            });
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var response = await http.PostAsync($"https://api.telegram.org/bot{options.Value.TelegramBotToken}/{method}", content, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                log.LogWarning("Telegram {Method} returned {Status}: {Body}", method, response.StatusCode, text);
                return (null, IsGoneAnswer((int)response.StatusCode, text));
            }
            using var doc = System.Text.Json.JsonDocument.Parse(text);
            return (doc.RootElement.GetProperty("result").Clone(), false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Telegram {Method} failed", method);
            return (null, false);
        }
    }

}
