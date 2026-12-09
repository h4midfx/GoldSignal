using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using GoldSignal.Core;
using Microsoft.Extensions.Options;
using static GoldSignal.Web.Services.SignalTexts;

namespace GoldSignal.Web.Services;

/// <summary>
/// The public side of the bot: anyone can /start it, gets some free test signals, and can buy more with
/// Telegram Stars or USDT. The admin (TelegramChatId) sets the prices, gives free access, approves crypto
/// payments and can refund Stars. Signals and their TP/SL updates go to every user who has access.
/// Users choose Dari or English and set their account size for a personal lot size with buttons.
/// </summary>
public sealed class SubscriberBot(
    SubscriberStore subs,
    SignalStore signals,
    TelegramNotifier tg,
    ReportService reports,
    BotSettings settings,
    MarketState market,
    AutoTradeBot autoBot,
    PropBot propBot,
    MyPage myPage,
    AutoTradeStore autoAccounts,
    TronVerifier tron,
    SupportDesk support,
    NewsService news,
    MembersGroup membersGroup,
    AiAssistant ai,
    IOptions<AppOptions> options,
    ILogger<SubscriberBot> log)
{
    // Reply-keyboard buttons, in both languages (a tap sends the button text).
    private static readonly string[] BtnBuy = ["💎 خرید سیگنال", "💎 Buy signals"];
    private static readonly string[] BtnMe = ["👤 حساب من", "👤 My account"];
    private static readonly string[] BtnLast = ["📈 آخرین سیگنال", "📈 Last signal"];
    private static readonly string[] BtnRecord = ["📊 نتیجهٔ واقعی ربات", "📊 Real results"];
    private static readonly string[] BtnHelp = ["❓ راهنما", "❓ Help"];
    private static readonly string[] BtnInvite = ["🎁 دعوت دوستان", "🎁 Invite friends"];
    private static readonly string[] BtnHistory = ["📜 تاریخچهٔ سیگنال‌ها", "📜 Signal history"];
    private static readonly string[] BtnLang = ["🌐 English", "🌐 دری"];
    private static readonly string[] BtnLot = ["📦 حجم لات من", "📦 My lot size"];
    private static readonly string[] BtnNext = ["⏰ سیگنال بعدی کی؟", "⏰ Next signal?"];
    private static readonly string[] BtnSettings = ["⚙️ تنظیمات", "⚙️ Settings"];
    private static readonly string[] BtnMenu = ["🏠 منو", "🏠 Menu"];

    /// <summary>
    /// The keyboard under the text field: only «🏠 Menu» (Phase 64). Everything else is inline buttons with «🔙 Back».
    /// The old reply buttons still work for users whose Telegram shows the old keyboard.
    /// </summary>
    private static string Kb(string lang)
    {
        var i = lang == "en" ? 1 : 0;
        return JsonSerializer.Serialize(new
        {
            keyboard = new[] { new[] { new { text = BtnMenu[i] }, new { text = BtnBuy[i] } } },
            resize_keyboard = true,
            is_persistent = true,
        });
    }

    // ---------------------------------------------------------------- Phase 64: inline main menu with Back buttons

    /// <summary>The main menu as inline buttons (m:…).</summary>
    public static string MainMenu(string lang, bool ai = false)
    {
        object B(string fa, string en, string key) => new { text = L(lang, fa, en), callback_data = "m:" + key };
        return JsonSerializer.Serialize(new
        {
            inline_keyboard = new[]
            {
                new[] { B("💎 خرید سیگنال", "💎 Buy signals", "buy"), B("👤 حساب من", "👤 My account", "me") },
                new[] { B("📈 آخرین سیگنال", "📈 Last signal", "last"), B("📌 سیگنال‌های باز", "📌 Open signals", "open"), B("⏰ سیگنال بعدی کی؟", "⏰ Next signal?", "next") },
                new[] { B("📊 بازار الان", "📊 Market now", "market"), B("📅 تقویم خبر", "📅 News calendar", "calendar") },
                new[] { B("📜 تاریخچه", "📜 History", "history"), B("📊 نتیجهٔ واقعی", "📊 Real results", "record") },
                new[] { B("📒 معاملات من", "📒 My trades", "journal"), B("📦 حجم لات من", "📦 My lot size", "lot") },
                new[] { B("🎁 دعوت دوستان", "🎁 Invite friends", "invite"), B("🏦 پراپ", "🏦 Prop firm", "prop") },
                new[] { B("🤖 ترید خودکار", "🤖 Auto trade", "auto"), B("⚙️ تنظیمات", "⚙️ Settings", "settings") },
                new[] { B("❓ راهنما", "❓ Help", "help"), B("💬 پشتیبانی", "💬 Support", "support"), B("🌐 English", "🌐 دری", "lang") },
            }.Prepend(ai ? new[] { B("🧠 دستیار هوش مصنوعی (AI)", "🧠 AI assistant", "ai") } : []).Where(r => r.Length > 0).ToArray(),
        });
    }

    /// <summary>Adds a «🔙» row to an inline keyboard (or makes one): back to the main menu or to another panel.</summary>
    public static string WithBack(string? markup, string lang, string back = "m:home")
    {
        var rows = new List<JsonElement>();
        if (markup is not null)
        {
            using var doc = JsonDocument.Parse(markup);
            if (doc.RootElement.TryGetProperty("inline_keyboard", out var kb))
                rows.AddRange(kb.EnumerateArray().Select(r => r.Clone()));
        }
        var label = back == "m:home" ? L(lang, "🔙 منوی اصلی", "🔙 Main menu") : L(lang, "🔙 برگشت", "🔙 Back");
        var backRow = JsonSerializer.SerializeToElement(new[] { new { text = label, callback_data = back } });
        rows.Add(backRow);
        return JsonSerializer.Serialize(new { inline_keyboard = rows });
    }

    private static string HomeButton(string lang) => WithBack(null, lang);

    private string MenuText(Subscriber s) =>
        L(s.Lang, "🏠 <b>منوی اصلی</b>\n", "🏠 <b>Main menu</b>\n") + AccessLine(s) + L(s.Lang, "\nیک دکمه را بزنید:", "\nTap a button:");

    /// <summary>When set (an inline-button tap), the next panel replaces that message instead of sending a new one.</summary>
    private sealed class EditTarget { public long ChatId; public long MessageId; }
    private readonly AsyncLocal<EditTarget?> _edit = new();

    /// <summary>Shows a panel: edits the tapped message when possible (in-place navigation), else sends a new message.</summary>
    private async Task ShowAsync(long chatId, string text, string markup, CancellationToken ct)
    {
        if (_edit.Value is { } t && t.ChatId == chatId && t.MessageId > 0)
        {
            var messageId = t.MessageId;
            t.MessageId = 0; // only the first panel of a tap replaces the message
            var edited = await tg.CallAsync("editMessageText", new Dictionary<string, object?>
            {
                ["chat_id"] = chatId, ["message_id"] = messageId, ["text"] = text, ["parse_mode"] = "HTML",
                ["reply_markup"] = JsonDocument.Parse(markup).RootElement, ["disable_web_page_preview"] = true,
            }, ct);
            if (edited is not null) return;
        }
        await tg.SendToAsync(chatId, text, ct, markup);
    }

    private string Kb(long chatId) => Kb(Lang(chatId));
    private string Lang(long chatId) => subs.Get(chatId)?.Lang ?? "fa";

    // Crypto: the payment whose transaction ID the user's next message gives.
    private readonly Dictionary<long, string> _awaitingTx = [];
    // Tapped «📦 My lot size»: the next message is the account size and risk.
    private readonly HashSet<long> _awaitingLot = [];
    private readonly HashSet<long> _awaitingAlert = [];
    public const int MaxAlerts = 3;
    private readonly object _lock = new();

    private long AdminId => long.TryParse(options.Value.TelegramChatId, out var id) ? id : 0;

    // ---------------------------------------------------------------- users

    /// <summary>A message from someone other than the admin (private chats only).</summary>
    public async Task HandleUserMessageAsync(JsonElement msg, CancellationToken ct)
    {
        var chat = msg.GetProperty("chat");
        if (chat.TryGetProperty("type", out var type) && type.GetString() != "private") return;
        var chatId = chat.GetProperty("id").GetInt64();
        var from = msg.TryGetProperty("from", out var f) ? f : chat;
        var name = string.Join(' ', new[] { Str(from, "first_name"), Str(from, "last_name") }.Where(x => x.Length > 0));
        var (sub, isNew) = subs.Register(chatId, name, Str(from, "username") is { Length: > 0 } u ? u : null, DateTime.UtcNow);
        if (isNew && Str(from, "language_code") is { Length: > 0 } code && !code.StartsWith("fa") && !code.StartsWith("ps"))
            sub = subs.Change(chatId, s => s.Lang = "en") ?? sub; // Telegram app not in Dari/Pashto/Farsi: start in English
        using var zoneScope = settings.UseZone(sub.TimeZone); // Phase 52: every time shown in the user's own zone

        if (msg.TryGetProperty("successful_payment", out var paid))
        {
            await OnStarsPaidAsync(chatId, paid, ct);
            return;
        }
        var text = Str(msg, "text").Trim();
        if (isNew)
        {
            var inviter = await LinkReferralAsync(chatId, sub, text, ct);
            sub = subs.Get(chatId) ?? sub; // the invite may have added free VIP days
            await tg.SendToAsync(AdminId, $"👋 کاربر جدید: {Html(sub.Display)} (<code>{chatId}</code>) — {sub.Credits} سیگنال آزمایشی گرفت." +
                                          (inviter is null ? "" : $"\nدعوت‌شده توسط {Html(inviter.Display)}"), ct);
        }

        string? waiting;
        lock (_lock) _awaitingTx.Remove(chatId, out waiting);
        if (waiting is not null && !text.StartsWith('/') && text.Length >= 10)
        {
            await OnCryptoTxAsync(chatId, waiting, text, ct);
            return;
        }

        // Phase 69: a chart screenshot in the AI chat → the AI comments on it.
        if (msg.TryGetProperty("photo", out var photos) && photos.ValueKind == JsonValueKind.Array && photos.GetArrayLength() > 0 && ai.Enabled)
        {
            if (ai.IsChatting(chatId))
                await AiPhotoAsync(sub, photos[photos.GetArrayLength() - 1].GetProperty("file_id").GetString() ?? "", Str(msg, "caption").Trim(), ct);
            else
                await tg.SendToAsync(chatId, L(sub.Lang, "🧠 می‌خواهید AI این چارت را تحلیل کند؟ اول «💬 سوال بپرسید» را بزنید، بعد عکس را بفرستید.",
                    "🧠 Want the AI to look at this chart? Tap «💬 Ask a question» first, then send the picture."), ct,
                    JsonSerializer.Serialize(new { inline_keyboard = new[] { new[] { new { text = L(sub.Lang, "💬 سوال بپرسید", "💬 Ask a question"), callback_data = "ai:chat" } } } }));
            return;
        }

        var messageId = msg.TryGetProperty("message_id", out var mid) ? mid.GetInt64() : 0;
        if (await autoBot.HandleTextAsync(chatId, messageId, text, ct)) return;
        if (await propBot.HandleTextAsync(chatId, text, ct)) return;

        var command = text.Split(' ', '@')[0].ToLowerInvariant();
        bool Is(string[] button) => button.Contains(text);
        bool alertAnswer;
        lock (_lock) alertAnswer = _awaitingAlert.Remove(chatId);
        if (alertAnswer && !text.StartsWith('/') && !IsButton(text))
        {
            var current = market.Candles.Count > 0 ? market.Candles[^1].Close : 0;
            var error = AddAlert(sub, text, current, DateTime.UtcNow, out var alert);
            if (alert is not null) sub = subs.Change(chatId, s => s.Alerts.Add(alert)) ?? sub;
            await tg.SendToAsync(chatId, error switch
            {
                null => L(sub.Lang, $"✅ هشدار ذخیره شد: {(alert!.Above ? "⬆️" : "⬇️")} {alert.Price.ToString("F2", CultureInfo.InvariantCulture)}",
                                    $"✅ Alert saved: {(alert!.Above ? "⬆️" : "⬇️")} {alert.Price.ToString("F2", CultureInfo.InvariantCulture)}"),
                "FAR" => L(sub.Lang, "❌ این قیمت خیلی دور از قیمت فعلی است (بیش از ۲۰٪). دوباره امتحان کنید.", "❌ That price is very far from the current price (over 20%). Try again."),
                "MAX" => L(sub.Lang, $"❌ حداکثر {MaxAlerts} هشدار.", $"❌ At most {MaxAlerts} alerts."),
                _ => L(sub.Lang, "❌ یک عدد بفرستید، مثلاً 3700", "❌ Send a number, e.g. 3700"),
            }, ct, Kb(sub.Lang));
            return;
        }
        bool lotAnswer;
        lock (_lock) lotAnswer = _awaitingLot.Remove(chatId);
        if (lotAnswer && !text.StartsWith('/') && !IsButton(text))
        {
            await tg.SendToAsync(chatId, LotCommand(chatId, "/lot " + text, sub), ct, Kb(sub.Lang));
            return;
        }
        if (ai.IsChatting(chatId))
        {
            if (text.StartsWith('/') || IsButton(text) || text.Length == 0) ai.StopChat(chatId); // leaving the AI chat
            else
            {
                await AiAnswerAsync(sub, text, ct);
                return;
            }
        }
        if (BtnSettings.Contains(text))
        {
            await SendSettingsAsync(sub, ct);
            return;
        }
        if (SupportDesk.Button.Contains(text))
        {
            support.StartWriting(chatId);
            await tg.SendToAsync(chatId, L(sub.Lang, "💬 سوال یا مشکل خود را بنویسید (یک پیام). مدیر همین‌جا جواب می‌دهد.",
                "💬 Write your question or problem (one message). The admin answers right here."), ct,
                JsonSerializer.Serialize(new { force_reply = true, input_field_placeholder = sub.Lang == "en" ? "Your message" : "پیام شما" }));
            return;
        }
        if (support.TakeWriting(chatId, out var ticketId))
        {
            if (!text.StartsWith('/') && !IsButton(text))
            {
                await OnSupportMessageAsync(sub, text, ticketId, ct);
                return;
            }
        }
        if (AutoTradeBot.Button.Contains(text))
        {
            await autoBot.ShowPanelAsync(chatId, ct);
            return;
        }
        if (PropBot.Button.Contains(text))
        {
            await propBot.ShowPanelAsync(chatId, ct);
            return;
        }
        if (Is(BtnMenu) || command == "/menu")
        {
            await tg.SendToAsync(chatId, MenuText(sub), ct, MainMenu(sub.Lang, ai.Enabled));
            return;
        }
        string? reply;
        // Phase 73: /start gift_CODE from a gift link → the code is used right away.
        string? giftNote = null;
        if (command == "/start" && text.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [_, var startArg] && startArg.StartsWith("gift_"))
        {
            giftNote = Promo(chatId, "/promo " + startArg[5..], sub.Lang);
            sub = subs.Get(chatId) ?? sub;
            if (giftNote.StartsWith("✅")) await ThankGiftBuyerAsync(startArg[5..].ToUpperInvariant(), sub, ct);
        }
        if (command == "/start") reply = (giftNote is null ? "" : "🎁 " + giftNote + "\n\n") + Welcome(sub, isNew);
        else if (command == "/buy" || Is(BtnBuy)) reply = null;
        else if (command == "/me" || Is(BtnMe)) reply = Me(sub);
        else if (command == "/signal" || Is(BtnLast)) reply = LastSignal(sub);
        else if (Is(BtnNext)) reply = NextSignal(sub);
        else if (command == "/score" || Is(BtnRecord)) reply = Score(sub.Lang);
        else if (command == "/paysupport") reply = PaySupport(sub.Lang);
        else if (command == "/tx") reply = TxCommand(chatId, text, sub.Lang);
        else if (command == "/invite" || Is(BtnInvite)) reply = await InviteAsync(sub, ct);
        else if (command == "/history" || Is(BtnHistory)) reply = History(sub.Lang);
        else if (command == "/promo") reply = Promo(chatId, text, sub.Lang);
        else if (command == "/lot" || Is(BtnLot))
        {
            reply = LotCommand(chatId, Is(BtnLot) ? "/lot" : text, sub);
            if (reply.Contains("5000 1")) lock (_lock) _awaitingLot.Add(chatId); // asked for the size: wait for the answer
        }
        else if (command == "/lang" || Is(BtnLang))
        {
            sub = subs.Change(chatId, s => s.Lang = s.Lang == "en" ? "fa" : "en") ?? sub;
            reply = L(sub.Lang, "✅ زبان: دری", "✅ Language: English") + "\n\n" + Help(sub.Lang);
        }
        else reply = Help(sub.Lang);

        if (reply is null) await SendShopAsync(chatId, ct);
        else if (command == "/start")
        {
            await tg.SendToAsync(chatId, reply, ct, Kb(sub.Lang)); // sets the «🏠 Menu» keyboard
            await tg.SendToAsync(chatId, MenuText(sub), ct, MainMenu(sub.Lang, ai.Enabled));
        }
        else await tg.SendToAsync(chatId, reply, ct, command == "/lang" || Is(BtnLang) ? Kb(sub.Lang) : HomeButton(sub.Lang));
        // Phase 40: with an https address, "My account" also offers the page as an app inside Telegram.
        if ((command == "/me" || Is(BtnMe)) && myPage.LinkFor(chatId) is { } meLink && meLink.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            && new Uri(meLink).GetLeftPart(UriPartial.Authority) is var pub)
            await tg.SendToAsync(chatId, L(sub.Lang, "📱 صفحهٔ شما داخل تلگرام:", "📱 Your page inside Telegram:"), ct, JsonSerializer.Serialize(new
            {
                inline_keyboard = new[] { new[] { new { text = L(sub.Lang, "📱 باز کردن", "📱 Open"), web_app = new { url = pub.TrimEnd('/') + "/app" } } } },
            }));
    }

    // ---------------------------------------------------------------- next signal, strategy, settings

    private string NextSignal(Subscriber sub)
    {
        Dictionary<string, EngineResult> others;
        lock (market.OtherResults) others = new(market.OtherResults, StringComparer.OrdinalIgnoreCase);
        var crypto = sub.CryptoOff ? null : settings.LiveCrypto;
        return SubscriberInfo.NextText(sub.Lang, DateTime.UtcNow, settings, news.Events, signals.GetOpen(), market.Result, others, options.Value.Signals, crypto);
    }

    /// <summary>The user's ⚙️ panel: language, crypto signals, evening report, morning summary, offers, strategy.</summary>
    public static (string Text, string Markup) SettingsPanel(Subscriber u, string? liveCrypto, bool dailyCloseOn, bool morningOn,
        bool hasGroup = false, string community = "", string? botZoneId = null, bool lessonsOn = false, bool aiOn = false)
    {
        var zone = BotSettings.Zones.FirstOrDefault(z => z.Id == u.TimeZone) ?? BotSettings.Zones.FirstOrDefault(z => z.Id == botZoneId) ?? BotSettings.Zones[0];
        var lessonsLeft = lessonsOn && u.LessonsSent < Lessons.Count;
        var lang = u.Lang;
        string On(bool on) => on ? L(lang, "روشن ✅", "on ✅") : L(lang, "خاموش ⛔", "off ⛔");
        var crypto = liveCrypto?.Replace("/", "");
        var sb = new StringBuilder(L(lang, "⚙️ <b>تنظیمات شما</b>\n\n", "⚙️ <b>Your settings</b>\n\n"));
        sb.AppendLine(L(lang, "🌐 زبان: دری", "🌐 Language: English"));
        sb.AppendLine(L(lang, $"🕐 منطقهٔ زمانی: {BotSettings.ZoneName(zone, lang)}", $"🕐 Time zone: {BotSettings.ZoneName(zone, lang)}"));
        sb.AppendLine(crypto is null
            ? L(lang, "🪙 سیگنال کریپتو: فعلاً بازار کریپتویی فعال نیست", "🪙 Crypto signals: no crypto market is active right now")
            : L(lang, $"🪙 سیگنال {crypto}: {On(!u.CryptoOff)}", $"🪙 {crypto} signals: {On(!u.CryptoOff)}"));
        if (dailyCloseOn) sb.AppendLine(L(lang, $"🌙 جمع‌بندی شب: {On(!u.DailyCloseOff)}", $"🌙 Evening report: {On(!u.DailyCloseOff)}"));
        if (morningOn) sb.AppendLine(L(lang, $"☀️ خلاصهٔ صبح (VIP): {On(!u.MorningOff)}", $"☀️ Morning summary (VIP): {On(!u.MorningOff)}"));
        sb.AppendLine(L(lang, $"🎁 پیشنهادها و تخفیف‌ها: {On(!u.PromosOff)}", $"🎁 Offers and discounts: {On(!u.PromosOff)}"));
        sb.AppendLine(L(lang, $"🛑 توقف بعد از ۲ باخت در روز: {On(!u.LossStopOff)}", $"🛑 Stop after 2 losses a day: {On(!u.LossStopOff)}"));
        if (aiOn) sb.AppendLine(L(lang, $"🧠 خبر تحلیل AI قبل از خبرهای مهم: {On(!u.AiNewsOff)}", $"🧠 AI pre-news analysis note: {On(!u.AiNewsOff)}"));
        sb.AppendLine(L(lang, $"🎯 فیلتر سیگنال: {MemberTools.FilterSummary(u, lang)}", $"🎯 Signal filter: {MemberTools.FilterSummary(u, lang)}"));
        sb.AppendLine(L(lang, $"🌙 ساعت آرام (بی‌صدا): {MemberTools.QuietName(u.QuietFrom, u.QuietTo, lang)}", $"🌙 Quiet hours (no sound): {MemberTools.QuietName(u.QuietFrom, u.QuietTo, lang)}"));
        sb.AppendLine(L(lang, $"⏳ یادآوری نزدیک TP: {On(!u.ProgressOff)}", $"⏳ Close-to-TP reminders: {On(!u.ProgressOff)}"));
        sb.AppendLine(L(lang, $"🖼 عکس چارت با سیگنال: {On(!u.PhotoOff)}", $"🖼 Chart picture with signals: {On(!u.PhotoOff)}"));
        sb.AppendLine(L(lang, $"📅 گزارش هفتگی و ماهانهٔ من: {On(!u.WeeklyOff)}", $"📅 My weekly and monthly report: {On(!u.WeeklyOff)}"));
        sb.AppendLine(L(lang, $"🇬🇧 خبر ۱۵ دقیقه قبل از باز شدن لندن: {On(u.SessionPing)}", $"🇬🇧 Note 15 min before London opens: {On(u.SessionPing)}"));
        if (lessonsLeft) sb.AppendLine(L(lang, $"📚 درس روزانه ({u.LessonsSent}/{Lessons.Count}): {On(!u.LessonsOff)}", $"📚 Daily lessons ({u.LessonsSent}/{Lessons.Count}): {On(!u.LessonsOff)}"));
        sb.Append(L(lang, "\nروی هر دکمه بزنید تا عوض شود.", "\nTap a button to change it."));
        var rows = new List<object[]>
        {
            new object[] { new { text = L(lang, "🌐 English", "🌐 دری"), callback_data = "us:lang" }, new { text = L(lang, "🕐 منطقهٔ زمانی", "🕐 Time zone"), callback_data = "us:tz" } },
            new object[] { new { text = L(lang, "📒 معاملات من", "📒 My trades"), callback_data = "us:journal" } },
        };
        if (crypto is not null) rows.Add([new { text = (u.CryptoOff ? "✅ " : "⛔ ") + L(lang, $"سیگنال {crypto}", $"{crypto} signals"), callback_data = "us:crypto" }]);
        var row = new List<object>();
        if (dailyCloseOn) row.Add(new { text = (u.DailyCloseOff ? "✅ " : "⛔ ") + L(lang, "جمع‌بندی شب", "Evening report"), callback_data = "us:close" });
        if (morningOn) row.Add(new { text = (u.MorningOff ? "✅ " : "⛔ ") + L(lang, "خلاصهٔ صبح", "Morning summary"), callback_data = "us:morning" });
        if (row.Count > 0) rows.Add([.. row]);
        var row2 = new List<object>
        {
            new { text = (u.PromosOff ? "✅ " : "⛔ ") + L(lang, "پیشنهادها", "Offers"), callback_data = "us:promos" },
            new { text = (u.LossStopOff ? "✅ " : "⛔ ") + L(lang, "توقف ۲ باخت", "2-loss stop"), callback_data = "us:loss" },
        };
        if (aiOn) row2.Add(new { text = (u.AiNewsOff ? "✅ " : "⛔ ") + L(lang, "تحلیل AI خبر", "AI news note"), callback_data = "us:ainews" });
        if (lessonsLeft) row2.Add(new { text = (u.LessonsOff ? "✅ " : "⛔ ") + L(lang, "درس‌ها", "Lessons"), callback_data = "us:lessons" });
        rows.Add([.. row2]);
        rows.Add([new { text = L(lang, "🎯 فیلتر سیگنال", "🎯 Signal filter"), callback_data = "us:filter" }]);
        rows.Add([new { text = L(lang, $"🌙 ساعت آرام: {MemberTools.QuietName(u.QuietFrom, u.QuietTo, lang)}", $"🌙 Quiet hours: {MemberTools.QuietName(u.QuietFrom, u.QuietTo, lang)}"), callback_data = "us:quiet" }]);
        rows.Add(
        [
            new { text = (u.ProgressOff ? "✅ " : "⛔ ") + L(lang, "یادآوری TP", "TP reminders"), callback_data = "us:progress" },
            new { text = (u.PhotoOff ? "✅ " : "⛔ ") + L(lang, "عکس چارت", "Chart picture"), callback_data = "us:photo" },
            new { text = (u.WeeklyOff ? "✅ " : "⛔ ") + L(lang, "گزارش هفتگی", "Weekly report"), callback_data = "us:weekly" },
        ]);
        rows.Add([new { text = (u.SessionPing ? "⛔ " : "✅ ") + L(lang, "🇬🇧 خبر باز شدن لندن", "🇬🇧 London-open note"), callback_data = "us:session" }]);
        rows.Add([new { text = u.MonthlyGoalR > 0 ? L(lang, $"🎯 هدف ماه: +{u.MonthlyGoalR}R (بزنید تا عوض شود)", $"🎯 Monthly goal: +{u.MonthlyGoalR}R (tap to change)")
                                                   : L(lang, "🎯 هدف ماه: خاموش (بزنید)", "🎯 Monthly goal: off (tap)"), callback_data = "us:goal" }]);
        if (hasGroup) rows.Add([new { text = L(lang, "👥 گروه اعضا", "👥 Members group"), callback_data = "us:group" }]);
        if (community.Length > 0) rows.Add([new { text = L(lang, "💬 گروه گفتگو", "💬 Community chat"), url = community }]);
        rows.Add([new { text = L(lang, $"🔔 هشدار قیمت ({u.Alerts.Count}/{MaxAlerts})", $"🔔 Price alerts ({u.Alerts.Count}/{MaxAlerts})"), callback_data = "us:alerts" }]);
        rows.Add([new { text = L(lang, "📘 استراتژی ما", "📘 Our strategy"), callback_data = "us:strategy" }, new { text = L(lang, "⏰ سیگنال بعدی", "⏰ Next signal"), callback_data = "us:next" }]);
        rows.Add([new { text = L(lang, "♻️ برگرداندن تنظیمات پیش‌فرض", "♻️ Reset to default settings"), callback_data = "us:reset" }]);
        return (sb.ToString(), JsonSerializer.Serialize(new { inline_keyboard = rows }));
    }

    // ---------------------------------------------------------------- Phase 65: 🧠 AI assistant

    private int AiLimit(Subscriber u) => u.IsVip(DateTime.UtcNow) ? subs.Sales.AiDailyVip : subs.Sales.AiDailyFree;

    private static string AiButtons(string lang, bool chatting) => WithBack(JsonSerializer.Serialize(new
    {
        inline_keyboard = new[]
        {
            new[] { chatting
                ? new { text = L(lang, "🚪 پایان چت AI", "🚪 End AI chat"), callback_data = "ai:stop" }
                : new { text = L(lang, "💬 سوال بپرسید", "💬 Ask a question"), callback_data = "ai:chat" } },
            new[] { new { text = L(lang, "📰 تحلیل AI خبر مهم", "📰 AI news analysis"), callback_data = "ai:news" } },
            new[] { new { text = L(lang, "🗓 دید هفتگی AI (VIP)", "🗓 AI weekly outlook (VIP)"), callback_data = "ai:outlook" } },
        }.Concat(MemberTools.QuickQuestions.Select((q, i) => new[] { new { text = L(lang, q.Fa, q.En), callback_data = $"ai:q:{i}" } })).ToArray(),
    }), lang);

    private async Task SendAiPanelAsync(Subscriber sub, CancellationToken ct)
    {
        var lang = sub.Lang;
        if (!ai.Enabled) { await ShowAsync(sub.ChatId, L(lang, "🧠 دستیار AI فعلاً خاموش است.", "🧠 The AI assistant is off for now."), HomeButton(lang), ct); return; }
        var left = ai.Left(sub.ChatId, AiLimit(sub));
        await ShowAsync(sub.ChatId, L(lang,
            "🧠 <b>دستیار هوش مصنوعی</b>\n\nهر سوالی دربارهٔ طلا، ترید، مدیریت ریسک یا سیگنال‌های ربات دارید بپرسید؛ جواب‌ها با قیمت و روند زندهٔ بازار است.\n" +
            "📰 ۳۰ دقیقه قبل از هر خبر مهم دالر، AI بازار و خبر را تحلیل می‌کند و می‌گوید هنگام خبر چه ممکن است شود.\n\n" +
            $"سوال باقی‌مانده امروز: <b>{left}</b>\n<i>این سیگنال یا مشورهٔ مالی نیست؛ AI هم اشتباه می‌کند.</i>",
            "🧠 <b>AI assistant</b>\n\nAsk anything about gold, trading, risk management or the bot's signals; answers use the live price and trend.\n" +
            "📰 30 minutes before every big USD news release, the AI analyses the market and the news and says what could happen at news time.\n\n" +
            $"Questions left today: <b>{left}</b>\n<i>This is not a signal or financial advice; the AI can be wrong.</i>"), AiButtons(lang, ai.IsChatting(sub.ChatId)), ct);
    }

    private async Task<string> AiTapAsync(long chatId, string what, CancellationToken ct)
    {
        if (subs.Get(chatId) is not { } sub) return "";
        var lang = sub.Lang;
        if (!ai.Enabled) return L(lang, "AI خاموش است", "The AI is off");
        switch (what)
        {
            case "chat":
                if (ai.Left(chatId, AiLimit(sub)) <= 0) return L(lang, "سوال‌های امروز تمام شد (VIP بیشتر دارد)", "No questions left today (VIP gets more)");
                ai.StartChat(chatId);
                await tg.SendToAsync(chatId, L(lang, "💬 سوال خود را بنویسید. تا وقتی دکمهٔ دیگری نزنید، پیام‌هایتان به AI می‌رود.",
                    "💬 Write your question. Until you tap another button, your messages go to the AI."), ct,
                    JsonSerializer.Serialize(new { force_reply = true, input_field_placeholder = lang == "en" ? "e.g. Why did gold fall today?" : "مثلاً چرا امروز طلا پایین آمد؟" }));
                return "";
            case "stop":
                ai.StopChat(chatId);
                await SendAiPanelAsync(sub, ct);
                return L(lang, "چت AI تمام شد", "AI chat ended");
            case "news":
                var a = ai.LastAnalysis;
                var upcoming = news.Events.FirstOrDefault(e => NewsFilter.IsHighImpactUsd(e) && e.TimeUtc > DateTime.UtcNow);
                string text;
                if (a is not null && a.EventUtc > DateTime.UtcNow.AddHours(-3))
                    text = L(lang, $"📰 <b>تحلیل AI: {Html(a.Title)}</b> — {settings.Time(a.EventUtc)}\n\n{a.Fa}", $"📰 <b>AI analysis: {Html(a.Title)}</b> — {settings.Time(a.EventUtc)}\n\n{a.En}")
                           + L(lang, "\n\n<i>تحلیل است، نه سیگنال.</i>", "\n\n<i>Analysis, not a signal.</i>");
                else if (upcoming is not null)
                    text = L(lang, $"📰 هنوز تحلیلی نیست. خبر مهم بعدی: <b>{Html(upcoming.Title)}</b> — {settings.Day(upcoming.TimeUtc)} {settings.Time(upcoming.TimeUtc)}.\nتحلیل AI حدود ۳۰ دقیقه قبل از آن اینجا می‌آید.",
                                 $"📰 No analysis yet. Next big news: <b>{Html(upcoming.Title)}</b> — {settings.Date(upcoming.TimeUtc)} {settings.Time(upcoming.TimeUtc)}.\nThe AI analysis appears here about 30 minutes before it.");
                else text = L(lang, "📰 فعلاً خبر مهم دالر در تقویم نیست.", "📰 No big USD news in the calendar right now.");
                await ShowAsync(chatId, text, WithBack(null, lang, "m:ai"), ct);
                return "";
            case "review":
                if (ai.Left(chatId, AiLimit(sub)) <= 0) return L(lang, "سوال‌های امروز تمام شد (VIP بیشتر دارد)", "No questions left today (VIP gets more)");
                var journal = System.Text.RegularExpressions.Regex.Replace(MemberTools.JournalText(sub, signals.GetAll(), "en"), "<[^>]+>", "");
                if (!sub.Journal.ContainsValue(true))
                    return L(lang, "اول زیر چند سیگنال «✅ گرفتم» را بزنید", "First tap «✅ I took it» under a few signals");
                _edit.Value = null;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await tg.CallAsync("sendChatAction", new { chat_id = chatId, action = "typing" }, ct);
                        var answer = await ai.AskAsync(chatId, lang,
                            "Here is my own trade journal from this bot (only trades I marked as taken):\n" + journal +
                            "\nReview it like a trading coach: 3 to 5 short, practical points about my results, discipline and risk " +
                            "(for example skipping signals, risk per trade, losing streaks). Be honest and kind. Do not predict prices.", ct);
                        await tg.SendToAsync(chatId, L(lang, "🧠 <b>نظر AI دربارهٔ معاملات شما</b>\n\n", "🧠 <b>AI review of your trades</b>\n\n") + answer, ct, WithBack(null, lang, "m:journal"));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "AI trade review failed"); }
                }, ct);
                return L(lang, "🧠 در حال بررسی…", "🧠 Reviewing…");
            case "outlook":
                if (!sub.IsVip(DateTime.UtcNow) && chatId != AdminId)
                {
                    await ShowAsync(chatId, L(lang, "🗓 <b>دید هفتگی AI</b> مخصوص اعضای VIP است: هر یکشنبه شب، AI روند طلا، سطح‌های مهم و خبرهای هفتهٔ آینده را جمع‌بندی می‌کند.",
                        "🗓 The <b>AI weekly outlook</b> is for VIP members: every Sunday evening the AI sums up gold's trend, key levels and next week's news."),
                        WithBack(JsonSerializer.Serialize(new { inline_keyboard = new[] { new[] { new { text = L(lang, "💎 خرید VIP", "💎 Get VIP"), callback_data = "m:buy" } } } }), lang, "m:ai"), ct);
                    return "";
                }
                var o = ai.LastOutlook;
                var outlookText = o is not null && o.MadeUtc > DateTime.UtcNow.AddDays(-8)
                    ? L(lang, $"🗓 <b>دید هفتگی AI</b> — {settings.Date(o.MadeUtc)}\n\n{o.Fa}", $"🗓 <b>AI weekly outlook</b> — {settings.Date(o.MadeUtc)}\n\n{o.En}") + L(lang, "\n\n<i>تحلیل است، نه سیگنال.</i>", "\n\n<i>Analysis, not a signal.</i>")
                    : L(lang, "🗓 دید این هفته هنوز آماده نیست. هر یکشنبه شب برایتان فرستاده می‌شود.", "🗓 This week's outlook is not ready yet. It is sent every Sunday evening.");
                await ShowAsync(chatId, outlookText, WithBack(null, lang, "m:ai"), ct);
                return "";
        }
        return "";
    }

    /// <summary>Phase 67: «🧠 Why this signal?» — the AI explains the setup as a new message under the signal.</summary>
    private string AiWhy(long chatId, long signalId, CancellationToken ct)
    {
        if (subs.Get(chatId) is not { } sub) return "";
        var lang = sub.Lang;
        if (!ai.Enabled) return L(lang, "AI خاموش است", "The AI is off");
        if (signals.Get(signalId) is not { IsDemo: false } sig || !(sig.SentTo.Contains(chatId) || chatId == AdminId))
            return L(lang, "این سیگنال پیدا نشد", "Signal not found");
        _edit.Value = null; // the signal message stays; the answer is a new message
        _ = Task.Run(async () =>
        {
            try
            {
                await tg.CallAsync("sendChatAction", new { chat_id = chatId, action = "typing" }, ct);
                var text = await ai.ExplainSignalAsync(sig, lang, ct);
                await tg.SendToAsync(chatId, text is null
                    ? L(lang, "🧠 AI الان جواب نداد؛ کمی بعد دوباره امتحان کنید.", "🧠 The AI did not answer; please try again in a moment.")
                    : L(lang, $"🧠 <b>چرا سیگنال #{sig.Id}؟</b>\n\n", $"🧠 <b>Why signal #{sig.Id}?</b>\n\n") + text +
                      L(lang, "\n\n<i>توضیح AI است؛ ممکن است اشتباه کند.</i>", "\n\n<i>An AI explanation; it can be wrong.</i>"), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "AI signal explanation failed"); }
        }, ct);
        return L(lang, "🧠 در حال فکر…", "🧠 Thinking…");
    }

    /// <summary>Phase 69: a screenshot sent in the AI chat.</summary>
    private async Task AiPhotoAsync(Subscriber sub, string fileId, string caption, CancellationToken ct)
    {
        var image = fileId.Length > 0 ? await tg.DownloadFileAsync(fileId, ct) : null;
        if (image is null)
        {
            await tg.SendToAsync(sub.ChatId, L(sub.Lang, "❌ عکس دریافت نشد (حداکثر ۸ مگابایت). دوباره بفرستید.", "❌ Could not get the picture (max 8 MB). Please send it again."), ct, AiButtons(sub.Lang, true));
            return;
        }
        var question = caption.Length > 0 ? caption
            : "Look at this chart screenshot: what is the trend, the important levels and structure (SMC: break of structure, order blocks, liquidity), and what are the risks? This is not a signal request.";
        await AiAnswerAsync(sub, question, ct, image);
    }

    /// <summary>Phase 68: Sunday evening, the AI's outlook for the week goes quietly to VIP members (and the admin).</summary>
    public async Task SendWeeklyOutlookAsync(AiAssistant.Outlook o, CancellationToken ct)
    {
        await tg.SendToAsync(AdminId, "🗓 <b>دید هفتگی AI (برای VIP فرستاده شد)</b>\n\n" + o.Fa, ct, silent: true);
        var now = DateTime.UtcNow;
        foreach (var u in subs.All().Where(u => u.ChatId != AdminId && !u.Blocked && !u.Gone && u.IsVip(now)))
        {
            await tg.SendToAsync(u.ChatId, L(u.Lang, "🗓 <b>دید هفتهٔ آینده (AI، مخصوص VIP)</b>\n\n" + o.Fa, "🗓 <b>Next week's outlook (AI, VIP only)</b>\n\n" + o.En)
                + L(u.Lang, "\n\n<i>تحلیل است، نه سیگنال.</i>", "\n\n<i>Analysis, not a signal.</i>"), ct, HomeButton(u.Lang), silent: true);
            await Task.Delay(50, ct);
        }
    }

    /// <summary>Phase 92: account size and risk by buttons (typing still works).</summary>
    private static string LotButtons(Subscriber u)
    {
        var lang = u.Lang;
        string Mark(bool on) => on ? "✅ " : "";
        string N(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
        var rows = new List<object[]>();
        rows.AddRange(MemberTools.AccountChoices.Chunk(3).Select(c => c.Select(a => (object)new { text = Mark(u.AccountSize == a) + "$" + a.ToString("N0", CultureInfo.InvariantCulture), callback_data = $"us:acct:{N(a)}" }).ToArray()));
        rows.Add(MemberTools.RiskChoices.Select(r => (object)new { text = Mark(u.RiskPercent == r) + L(lang, $"ریسک {N(r)}٪", $"Risk {N(r)}%"), callback_data = $"us:risk:{N(r)}" }).ToArray());
        if (u.AccountSize is not null) rows.Add([new { text = L(lang, "⛔ خاموش کردن لات شخصی", "⛔ Turn personal lot off"), callback_data = "us:acct:0" }]);
        return JsonSerializer.Serialize(new { inline_keyboard = rows });
    }

    /// <summary>Phase 90: price, today's range, open sessions and the next big news.</summary>
    private string MarketNowText(string lang)
    {
        var now = DateTime.UtcNow;
        var sb = new StringBuilder(L(lang, "📊 <b>بازار طلا (XAUUSD) الان</b>\n\n", "📊 <b>Gold (XAUUSD) right now</b>\n\n"));
        string P(double v) => v.ToString("F2", CultureInfo.InvariantCulture);
        if (MemberTools.DayRange(market.Candles, settings.DayStartUtc(now)) is { } d)
        {
            var change = d.Last - d.Open;
            var pct = d.Open > 0 ? change / d.Open * 100 : 0;
            sb.AppendLine(L(lang, $"💰 قیمت: <b>{P(d.Last)}</b> ({(change >= 0 ? "🟢 +" : "🔴 ")}{P(change)}، {pct.ToString("+0.00;-0.00", CultureInfo.InvariantCulture)}٪ امروز)",
                                  $"💰 Price: <b>{P(d.Last)}</b> ({(change >= 0 ? "🟢 +" : "🔴 ")}{P(change)}, {pct.ToString("+0.00;-0.00", CultureInfo.InvariantCulture)}% today)"));
            sb.AppendLine(L(lang, $"📏 امروز: بالاترین {P(d.High)} · پایین‌ترین {P(d.Low)} · دامنه {P(d.High - d.Low)}",
                                  $"📏 Today: high {P(d.High)} · low {P(d.Low)} · range {P(d.High - d.Low)}"));
        }
        else if (market.Candles.Count > 0) sb.AppendLine(L(lang, $"💰 قیمت: <b>{P(market.Candles[^1].Close)}</b>", $"💰 Price: <b>{P(market.Candles[^1].Close)}</b>"));
        else sb.AppendLine(L(lang, "💰 قیمت هنوز آماده نیست.", "💰 No price yet."));
        if (market.Candles.Count > 0)
            sb.AppendLine(L(lang, $"<i>آخرین کندل: {settings.Time(market.Candles[^1].TimeUtc)}</i>", $"<i>Last candle: {settings.Time(market.Candles[^1].TimeUtc)}</i>"));
        sb.AppendLine(L(lang, "\n🕐 <b>سشن‌های باز:</b>", "\n🕐 <b>Open sessions:</b>"));
        foreach (var s in MemberTools.Sessions(now, lang)) sb.AppendLine(s);
        if (MemberTools.NextOpenUtc(now) is { } opens) // Phase 145
            sb.AppendLine(L(lang, $"🔓 طلا دوباره باز می‌شود: {settings.Date(opens)} {settings.Time(opens)} (تا {MemberTools.Until(now, opens, lang)} دیگر). بیت‌کوین ۲۴/۷ باز است.",
                                  $"🔓 Gold opens again: {settings.Date(opens)} {settings.Time(opens)} (in {MemberTools.Until(now, opens, lang)}). Bitcoin trades 24/7."));
        var open = signals.GetOpen().Count(s => !s.IsDemo);
        sb.AppendLine(L(lang, $"\n📈 سیگنال باز ربات: {open}", $"\n📈 The bot's open signals: {open}"));
        if (news.Events.Where(e => NewsFilter.IsHighImpactUsd(e) && e.TimeUtc > now).OrderBy(e => e.TimeUtc).FirstOrDefault() is { } next)
            sb.AppendLine(L(lang, $"📰 خبر مهم بعدی: <b>{Html(next.Title)}</b> — {settings.Date(next.TimeUtc)} {settings.Time(next.TimeUtc)}",
                                  $"📰 Next big news: <b>{Html(next.Title)}</b> — {settings.Date(next.TimeUtc)} {settings.Time(next.TimeUtc)}"));
        sb.Append(L(lang, $"\n<i>وقت‌ها: {settings.Label}</i>", $"\n<i>Times: {settings.Label}</i>"));
        return sb.ToString();
    }

    /// <summary>Phase 91: the next 7 days of USD news that moves gold, in the user's own time.</summary>
    private string CalendarText(string lang)
    {
        var now = DateTime.UtcNow;
        var events = news.Events.Where(e => e.Currency == "USD" && e.Impact is "High" or "Medium" && e.TimeUtc > now.AddHours(-1) && e.TimeUtc < now.AddDays(7))
            .OrderBy(e => e.TimeUtc).Take(25).ToList();
        var sb = new StringBuilder(L(lang, "📅 <b>خبرهای دالر در ۷ روز آینده</b>\n🔴 خیلی مهم · 🟠 متوسط\n", "📅 <b>USD news in the next 7 days</b>\n🔴 high impact · 🟠 medium\n"));
        if (events.Count == 0) return sb.Append(L(lang, "\nفعلاً خبری در تقویم نیست.", "\nNothing in the calendar right now.")).ToString();
        string? lastDay = null;
        foreach (var e in events)
        {
            var day = settings.Date(e.TimeUtc);
            if (day != lastDay) { sb.AppendLine($"\n<b>{day}</b>"); lastDay = day; }
            var extra = (e.Forecast is { Length: > 0 } f ? L(lang, $" · پیش‌بینی {Html(f)}", $" · forecast {Html(f)}") : "") +
                        (e.Previous is { Length: > 0 } p ? L(lang, $" · قبلی {Html(p)}", $" · previous {Html(p)}") : "");
            sb.AppendLine($"{(e.Impact == "High" ? "🔴" : "🟠")} {settings.Time(e.TimeUtc)} {Html(e.Title)}{extra}");
        }
        sb.Append(L(lang, $"\n<i>وقت‌ها: {settings.Label}. هنگام خبرهای 🔴 ربات سیگنال تازه نمی‌دهد.</i>", $"\n<i>Times: {settings.Label}. Around 🔴 news the bot sends no new signals.</i>"));
        return sb.ToString();
    }

    private static string FilterPanelText(Subscriber u) => L(u.Lang,
        "🎯 <b>فیلتر سیگنال</b>\n\nفقط سیگنال‌هایی را بگیرید که می‌خواهید. سیگنالی که فیلتر شود برایتان نمی‌آید و <b>از اعتبارتان هم کم نمی‌شود</b>.\n\n" +
        "💪 <b>قدرت</b>: هر سیگنال امتیاز ستاپ دارد (حداقل ۷۰)؛ با ۸۰ یا ۸۵ فقط ستاپ‌های قوی‌تر می‌آیند، ولی کمتر.\n" +
        "↕️ <b>جهت</b>: فقط خرید، فقط فروش یا هر دو.\n" +
        "📋 <b>نوع سفارش</b>: فقط مارکت (ورود فوری) یا فقط لیمیت.\n" +
        "📰 <b>وقت خبر</b>: یک ساعت قبل و بعد از خبر مهم دالر سیگنال جدید نمی‌آید.\n" +
        "🔢 <b>حداکثر روزانه</b>: بیشتر از این تعداد سیگنال در روز نمی‌گیرید.\n\n" +
        $"حالا: <b>{MemberTools.FilterSummary(u, "fa")}</b>",
        "🎯 <b>Signal filter</b>\n\nGet only the signals you want. A filtered signal is not sent to you and <b>nothing is taken from your balance</b>.\n\n" +
        "💪 <b>Strength</b>: every signal has a setup score (at least 70); with 80 or 85 only stronger setups come, but fewer.\n" +
        "↕️ <b>Direction</b>: buy only, sell only or both.\n" +
        "📋 <b>Order type</b>: market only (enter now) or limit only.\n" +
        "📰 <b>News time</b>: no new signals in the hour before and after big USD news.\n" +
        "🔢 <b>Daily maximum</b>: you get no more than this many signals a day.\n\n" +
        $"Now: <b>{MemberTools.FilterSummary(u, "en")}</b>");

    private static string FilterButtons(Subscriber u)
    {
        var lang = u.Lang;
        string Mark(bool on) => on ? "✅ " : "";
        var rows = new List<object[]>
        {
            MemberTools.ScoreChoices.Select(sc => (object)new { text = Mark(u.MinScore == sc) + (sc == 0 ? L(lang, "💪 همه", "💪 All") : $"💪 ≥{sc}"), callback_data = $"us:f:score:{sc}" }).ToArray(),
            new object[]
            {
                new { text = Mark(u.OnlySide is null) + L(lang, "↕️ هر دو", "↕️ Both"), callback_data = "us:f:side:all" },
                new { text = Mark(u.OnlySide == "buy") + L(lang, "🟢 فقط خرید", "🟢 Buy only"), callback_data = "us:f:side:buy" },
                new { text = Mark(u.OnlySide == "sell") + L(lang, "🔴 فقط فروش", "🔴 Sell only"), callback_data = "us:f:side:sell" },
            },
            new object[]
            {
                new { text = Mark(u.OnlyOrder is null) + L(lang, "📋 هر نوع", "📋 Any order"), callback_data = "us:f:order:all" },
                new { text = Mark(u.OnlyOrder == "market") + L(lang, "⚡ فقط مارکت", "⚡ Market only"), callback_data = "us:f:order:market" },
                new { text = Mark(u.OnlyOrder == "limit") + L(lang, "⏳ فقط لیمیت", "⏳ Limit only"), callback_data = "us:f:order:limit" },
            },
            new object[] { new { text = (u.NewsSkip ? "✅ " : "⛔ ") + L(lang, "📰 بدون سیگنال وقت خبر", "📰 No signals at news time"), callback_data = "us:f:news" } },
            MemberTools.MaxChoices.Select(mx => (object)new { text = Mark(u.MaxPerDay == mx) + (mx == 0 ? "🔢 ∞" : $"🔢 {mx}"), callback_data = $"us:f:max:{mx}" }).ToArray(),
        };
        return JsonSerializer.Serialize(new { inline_keyboard = rows });
    }

    /// <summary>Phase 106: on the 1st of the month (from 10:00, user's time), last month's own results. Uses the weekly-report switch.</summary>
    private async Task SendMonthlyReportsAsync(List<Subscriber> users, DateTime nowUtc, CancellationToken ct)
    {
        IReadOnlyList<Signal>? all = null;
        foreach (var u in users.Where(u => !u.WeeklyOff && u.Journal.Count > 0))
        {
            using var zoneScope = settings.UseZone(u.TimeZone);
            var local = settings.ToLocal(nowUtc);
            if (local.Day != 1 || local.Hour < 10) continue;
            var last = local.AddMonths(-1);
            var key = last.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            if (u.LastMonthlyFor == key) continue;
            subs.Change(u.ChatId, s => s.LastMonthlyFor = key);
            all ??= signals.GetAll();
            var start = settings.DayStartUtc(nowUtc).AddDays(-DateTime.DaysInMonth(last.Year, last.Month));
            var mine = all.Where(s => s.ClosedUtc < settings.DayStartUtc(nowUtc)).ToList();
            if (MemberTools.WeekText(u, mine, users, start, u.Lang, month: true) is not { } text) continue;
            await tg.SendToAsync(u.ChatId, text, ct, WithBack(JsonSerializer.Serialize(new
            {
                inline_keyboard = new[]
                {
                    new[] { new { text = L(u.Lang, "📒 معاملات من", "📒 My trades"), callback_data = "m:journal" } },
                    new[] { new { text = L(u.Lang, "🔕 گزارش هفتگی و ماهانه را نمی‌خواهم", "🔕 No weekly or monthly reports"), callback_data = "us:weekly" } },
                },
            }), u.Lang), silent: true);
            await Task.Delay(50, ct);
        }
    }

    private readonly Outbox outbox = new();

    /// <summary>Phase 154: messages lost to a dropped connection, tried again.</summary>
    private async Task FlushOutboxAsync(DateTime nowUtc, CancellationToken ct)
    {
        var (due, dropped) = outbox.Take(nowUtc);
        if (dropped > 0) log.LogWarning("Outbox: {Count} old messages dropped (internet down too long)", dropped);
        var late = 0;
        foreach (var item in due)
        {
            var r = await tg.SendToCheckedAsync(item.ChatId, item.Text, ct, item.Markup);
            if (r == TelegramNotifier.SendResult.Ok) late++;
            if (r == TelegramNotifier.SendResult.Failed) outbox.Add(item.ChatId, item.Text, item.Markup, item.UntilUtc);
            else if (r == TelegramNotifier.SendResult.Gone) subs.Change(item.ChatId, s => s.Gone = true);
            await Task.Delay(50, ct);
        }
        if (due.Count > 0) log.LogInformation("Outbox: {Sent} of {Count} messages delivered late", late, due.Count);
    }

    /// <summary>Phase 152: after Telegram was unreachable for 5+ minutes, the admin hears when and how long.</summary>
    private async Task SendOutageNoteAsync(CancellationToken ct)
    {
        if (ConnectRetryHandler.TakeOutage() is not { } o) return;
        if (!await tg.SendToAsync(AdminId, MemberTools.OutageNote(settings.Date(o.Start) + " " + settings.Time(o.Start), settings.Time(o.End),
                                                                     MemberTools.Until(o.Start, o.End, "fa"), outbox.Count), ct))
            ConnectRetryHandler.PutBackOutage(o);
    }

    /// <summary>Phase 134: BTC back to test mode after a bad start; the admin is told.</summary>
    private async Task CryptoGuardAsync(CancellationToken ct)
    {
        var live = settings.LiveMarkets.Where(m => BotSettings.CryptoChoices.Contains(m, StringComparer.OrdinalIgnoreCase)).ToList();
        if (live.Count == 0 || !MemberTools.CryptoGuardTrips(signals.GetRecent(200), out var trades, out var r)) return;
        foreach (var m in live) settings.SetLive(m, false);
        log.LogWarning("Crypto guard: {Markets} back to test mode after {Trades} trades, {R}R", string.Join(",", live), trades, r);
        await tg.SendToAsync(AdminId, $"🛡 <b>{string.Join(", ", live)} خودکار به حالت آزمایشی برگشت</b>\nآخرین {trades} سیگنال بسته‌شده: {r.ToString("+0.#;-0.#", CultureInfo.InvariantCulture)}R. " +
            "دیگر سیگنال BTC برای اعضا فرستاده نمی‌شود. برای روشن کردن دوباره: «بیشتر» → «🌑 BTC و بازار سایه‌ای».", ct);
    }

    /// <summary>Phase 136: once per bot update, tell every member what is new (silent).</summary>
    private async Task SendUpdateNoteAsync(DateTime nowUtc, CancellationToken ct)
    {
        var users = subs.All().Where(u => !u.Blocked && !u.Gone && u.LastUpdateNote != MemberTools.UpdateVersion).ToList();
        if (users.Count == 0) return;
        var sentCount = 0;
        foreach (var u in users)
        {
            var ok = await tg.SendToAsync(u.ChatId, L(u.Lang, MemberTools.UpdateNoteFa, MemberTools.UpdateNoteEn), ct, WithBack(JsonSerializer.Serialize(new
            {
                inline_keyboard = new[]
                {
                    new[] { new { text = L(u.Lang, "📌 سیگنال‌های باز", "📌 Open signals"), callback_data = "m:open" },
                            new { text = L(u.Lang, "📒 معاملات من", "📒 My trades"), callback_data = "m:journal" } },
                },
            }), u.Lang), silent: true);
            if (ok) { subs.Change(u.ChatId, s => s.LastUpdateNote = MemberTools.UpdateVersion); sentCount++; } // not sent → tried again next run
            await Task.Delay(60, ct);
        }
        log.LogInformation("Update note {Version}: {Sent} of {Count} members", MemberTools.UpdateVersion, sentCount, users.Count);
    }

    /// <summary>Phase 126: once a month, when a member's own monthly goal is reached.</summary>
    private async Task SendGoalNotesAsync(List<Subscriber> users, DateTime nowUtc, CancellationToken ct)
    {
        var withGoal = users.Where(u => u.MonthlyGoalR > 0).ToList();
        if (withGoal.Count == 0) return;
        var all = signals.GetAll();
        foreach (var u in withGoal)
        {
            if (MemberTools.GoalJustReached(u, all, nowUtc) is not { } key) continue;
            subs.Change(u.ChatId, s => s.LastGoalFor = key);
            await tg.SendToAsync(u.ChatId, L(u.Lang,
                    $"🎯🎉 <b>به هدف این ماه رسیدید: +{u.MonthlyGoalR}R!</b>\nآفرین. حالا مهم‌ترین کار حفظ سود است: ریسک را بالا نبرید و با همان نظم ادامه دهید.",
                    $"🎯🎉 <b>You reached this month's goal: +{u.MonthlyGoalR}R!</b>\nWell done. Now the main job is keeping it: don't raise your risk, keep the same discipline."), ct,
                WithBack(JsonSerializer.Serialize(new { inline_keyboard = new[] { new[] { new { text = L(u.Lang, "📒 معاملات من", "📒 My trades"), callback_data = "m:journal" } } } }), u.Lang),
                silent: true);
            await Task.Delay(50, ct);
        }
    }

    /// <summary>Phase 110: 15 minutes before London opens (07:00 UTC, weekdays), for members who turned it on.</summary>
    private async Task SendSessionPingsAsync(List<Subscriber> users, DateTime nowUtc, CancellationToken ct)
    {
        if (nowUtc.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) return;
        var open = nowUtc.Date.AddHours(7);
        if (nowUtc < open.AddMinutes(-16) || nowUtc >= open) return;
        var day = nowUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        foreach (var u in users.Where(u => u.SessionPing && u.LastSessionPingFor != day && u.HasAccess(nowUtc)))
        {
            subs.Change(u.ChatId, s => s.LastSessionPingFor = day);
            using var zoneScope = settings.UseZone(u.TimeZone);
            await tg.SendToAsync(u.ChatId, L(u.Lang,
                    $"🇬🇧 <b>لندن تا ۱۵ دقیقهٔ دیگر باز می‌شود</b> ({settings.Time(open)}).\nپرتحرک‌ترین ساعت‌های طلا شروع می‌شود؛ بیشتر سیگنال‌ها در لندن و نیویورک می‌آیند. آماده باشید.",
                    $"🇬🇧 <b>London opens in 15 minutes</b> ({settings.Time(open)}).\nGold's busiest hours start now; most signals come in London and New York. Be ready."), ct,
                WithBack(JsonSerializer.Serialize(new { inline_keyboard = new[] { new[] { new { text = L(u.Lang, "📊 بازار الان", "📊 Market now"), callback_data = "m:market" } } } }), u.Lang));
            await Task.Delay(50, ct);
        }
    }

    /// <summary>Phase 96: 30 / 100 / 365 days with the bot → thank you + 1 free signal (or 1 VIP day for VIP members).</summary>
    private async Task SendLoyaltyAsync(List<Subscriber> users, DateTime nowUtc, CancellationToken ct)
    {
        foreach (var u in users)
        {
            if (MemberTools.LoyaltyDue(u, nowUtc) is not { } days) continue;
            var vip = u.IsVip(nowUtc) || u.Unlimited;
            subs.Change(u.ChatId, s =>
            {
                s.LoyaltyDays = days;
                if (s.Unlimited) return;
                if (vip) s.VipUntilUtc = s.VipUntilUtc!.Value.AddDays(1);
                else s.Credits++;
            });
            var gift = u.Unlimited ? "" : vip ? L(u.Lang, "\n🎁 هدیهٔ ما: <b>۱ روز VIP اضافه</b>.", "\n🎁 Our gift: <b>1 extra VIP day</b>.")
                                              : L(u.Lang, "\n🎁 هدیهٔ ما: <b>۱ سیگنال رایگان</b> به حسابتان اضافه شد.", "\n🎁 Our gift: <b>1 free signal</b> was added to your account.");
            await tg.SendToAsync(u.ChatId, L(u.Lang, $"💛 <b>{days} روز است که با ما هستید. ممنون!</b>", $"💛 <b>You have been with us for {days} days. Thank you!</b>") + gift, ct, HomeButton(u.Lang), silent: true);
            await Task.Delay(50, ct);
        }
    }

    /// <summary>Phase 93: members, money and support for the admin's daily report.</summary>
    public string AdminDigest(DateTime nowUtc, (int Calls, long TokensIn, long TokensOut) aiUsage)
    {
        var since = nowUtc.AddDays(-1);
        var users = subs.All().Where(u => u.ChatId != AdminId).ToList();
        var paid = subs.Payments().Where(p => p.Status == "paid" && p.CreatedUtc >= since).ToList();
        var sb = new StringBuilder("\n\n👥 <b>اعضا و فروش (۲۴ ساعت)</b>\n");
        sb.AppendLine($"کاربر جدید: {users.Count(u => u.JoinedUtc >= since)} · فعال: {users.Count(u => u.LastSeenUtc >= since)} · VIP: {users.Count(u => u.IsVip(nowUtc))}");
        sb.AppendLine($"فروش: {paid.Count} پرداخت — ⭐ {paid.Sum(p => p.Stars)} + {paid.Sum(p => p.Usd).ToString("0.##", CultureInfo.InvariantCulture)}$" +
                      (paid.Any(p => p.PackageId.StartsWith("gift:")) ? $" (هدیه: {paid.Count(p => p.PackageId.StartsWith("gift:"))})" : ""));
        var pending = subs.Payments().Count(p => p.Status == "pending");
        var tickets = support.OpenTickets().Count;
        if (pending > 0 || tickets > 0) sb.AppendLine($"⚠️ منتظر شما: {pending} پرداخت کریپتو · {tickets} پیام پشتیبانی");
        if (ai.Enabled) sb.AppendLine($"🧠 AI امروز: {aiUsage.Calls} درخواست، {(aiUsage.TokensIn + aiUsage.TokensOut).ToString("N0", CultureInfo.InvariantCulture)} توکن");
        var (up, down) = MemberTools.Ratings(signals.GetRecent(50), since);
        if (up + down > 0) sb.AppendLine($"👍 {up} · 👎 {down} (نظر اعضا دربارهٔ سیگنال‌ها)");
        var refundedToday = signals.GetRecent(100).Where(x => x.CreditsRefunded && (x.ClosedUtc ?? x.CreatedUtc) >= since).ToList(); // Phase 138
        if (refundedToday.Count > 0)
            sb.AppendLine($"🎁 سیگنال برگشتی (بدون TP یا باز نشد): {refundedToday.Sum(x => x.PaidBy.Count)} سیگنال از {refundedToday.Count} سیگنال");
        var goals = users.Where(u => u.MonthlyGoalR > 0).ToList(); // Phase 129
        if (goals.Count > 0)
            sb.AppendLine($"🎯 هدف ماهانه: {goals.Count} عضو · رسیده در این ماه: {goals.Count(u => u.LastGoalFor == nowUtc.ToString("yyyy-MM", CultureInfo.InvariantCulture))}");
        var (retries, gaveUp) = ConnectRetryHandler.TakeStats(); // Phase 118
        if (retries + gaveUp > 0)
            sb.AppendLine($"🌐 اتصال تلگرام: {retries} بار قطع و دوباره وصل" + (gaveUp > 0 ? $"، {gaveUp} بار ناموفق ⚠️ (اینترنت/VPN را چک کنید)" : " ✅"));
        return sb.ToString().TrimEnd();
    }

    /// <summary>Phase 77: is this user in their quiet hours right now (their own time zone)?</summary>
    public bool IsQuietNow(long chatId)
    {
        if (subs.Get(chatId) is not { QuietFrom: not null } u) return false;
        using var zoneScope = settings.UseZone(u.TimeZone);
        return MemberTools.InQuiet(u.QuietFrom, u.QuietTo, settings.ToLocal(DateTime.UtcNow).Hour);
    }

    /// <summary>Phase 83: Sunday evening (user's time), a summary of the user's own marked trades of the week.</summary>
    private async Task SendWeeklyReportsAsync(List<Subscriber> users, DateTime nowUtc, CancellationToken ct)
    {
        IReadOnlyList<Signal>? all = null;
        foreach (var u in users.Where(u => !u.WeeklyOff && u.Journal.Count > 0))
        {
            using var zoneScope = settings.UseZone(u.TimeZone);
            var local = settings.ToLocal(nowUtc);
            if (local.DayOfWeek != DayOfWeek.Sunday || local.Hour < 19) continue;
            var week = local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (u.LastWeeklyFor == week) continue;
            subs.Change(u.ChatId, s => s.LastWeeklyFor = week);
            all ??= signals.GetAll();
            if (MemberTools.WeekText(u, all, users, nowUtc.AddDays(-7), u.Lang) is not { } text) continue;
            await tg.SendToAsync(u.ChatId, text, ct, WithBack(JsonSerializer.Serialize(new
            {
                inline_keyboard = new[]
                {
                    new[] { new { text = L(u.Lang, "🏆 جدول هفته", "🏆 Weekly leaderboard"), callback_data = "m:leaders" },
                            new { text = L(u.Lang, "📒 معاملات من", "📒 My trades"), callback_data = "m:journal" } },
                    new[] { new { text = L(u.Lang, "🔕 این گزارش را نمی‌خواهم", "🔕 Don't send this"), callback_data = "us:weekly" } },
                },
            }), u.Lang), silent: true);
            await Task.Delay(50, ct);
        }
    }

    /// <summary>Phase 71: "almost at TP1 / TP3" note to the members who got the signal (not to those who skipped it).</summary>
    public async Task SendProgressNoteAsync(Signal s, string note, CancellationToken ct)
    {
        foreach (var chatId in s.SentTo.Distinct())
        {
            if (subs.Get(chatId) is not { } u || u.ProgressOff || MemberTools.Skipped(u, s.Id)) continue;
            await tg.SendToAsync(chatId, MemberTools.ProgressText(s, note, u.Lang), ct);
            await Task.Delay(50, ct);
        }
    }

    private async Task AiAnswerAsync(Subscriber sub, string question, CancellationToken ct, byte[]? image = null)
    {
        var lang = sub.Lang;
        if (ai.Left(sub.ChatId, AiLimit(sub)) <= 0)
        {
            ai.StopChat(sub.ChatId);
            await tg.SendToAsync(sub.ChatId, L(lang, "🧠 سوال‌های امروز شما تمام شد. فردا دوباره، یا با VIP سوال بیشتر: 💎",
                "🧠 You have used today's questions. Come back tomorrow, or get more with VIP: 💎"), ct, HomeButton(lang));
            return;
        }
        if (question.Length > 1500) question = question[..1500];
        await tg.CallAsync("sendChatAction", new { chat_id = sub.ChatId, action = "typing" }, ct);
        var answer = await ai.AskAsync(sub.ChatId, lang, question, ct, image);
        var left = ai.Left(sub.ChatId, AiLimit(sub));
        await tg.SendToAsync(sub.ChatId, "🧠 " + answer + L(lang, $"\n\n<i>سوال باقی‌مانده امروز: {left}</i>", $"\n\n<i>Questions left today: {left}</i>"), ct, AiButtons(lang, true));
    }

    /// <summary>Phase 65: the pre-news analysis is ready — a silent note with a button for members who want it.</summary>
    public async Task SendAiNewsAsync(AiAssistant.NewsAnalysis a, CancellationToken ct)
    {
        await tg.SendToAsync(AdminId, $"🧠 <b>تحلیل AI قبل از خبر: {Html(a.Title)}</b>\n\n{a.Fa}", ct, silent: true);
        if (!subs.Sales.AiNews) return;
        var now = DateTime.UtcNow;
        foreach (var u in subs.All().Where(u => u.ChatId != AdminId && !u.Blocked && !u.Gone && !u.AiNewsOff && u.HasAccess(now)))
        {
            using var zoneScope = settings.UseZone(u.TimeZone);
            await tg.SendToAsync(u.ChatId, L(u.Lang,
                    $"🧠 تحلیل AI برای خبر <b>{Html(a.Title)}</b> ({settings.Time(a.EventUtc)}) آماده است: چه ممکن است هنگام خبر برای طلا شود.",
                    $"🧠 The AI analysis for <b>{Html(a.Title)}</b> ({settings.Time(a.EventUtc)}) is ready: what could happen to gold at news time."), ct,
                JsonSerializer.Serialize(new
                {
                    inline_keyboard = new[]
                    {
                        new[] { new { text = L(u.Lang, "📰 خواندن تحلیل", "📰 Read the analysis"), callback_data = "ai:news" } },
                        new[] { new { text = L(u.Lang, "🔕 این پیام را نمی‌خواهم", "🔕 Don't send this"), callback_data = "us:ainews" } },
                    },
                }), silent: true);
            await Task.Delay(50, ct);
        }
    }

    /// <summary>Phase 64: a tap in the inline main menu. The answer replaces the menu message, with «🔙 Main menu».</summary>
    private async Task<string> MenuTapAsync(long chatId, string item, CancellationToken ct)
    {
        if (subs.Get(chatId) is not { } sub) return "";
        var lang = sub.Lang;
        switch (item)
        {
            case "buy": await SendShopAsync(chatId, ct); return "";
            case "ai": await SendAiPanelAsync(sub, ct); return "";
            case "settings": await SendSettingsAsync(sub, ct); return "";
            case "prop": await propBot.ShowPanelAsync(chatId, ct); return "";
            case "auto": await autoBot.ShowPanelAsync(chatId, ct); return "";
            case "support":
                support.StartWriting(chatId);
                await tg.SendToAsync(chatId, L(lang, "💬 سوال یا مشکل خود را بنویسید (یک پیام). مدیر همین‌جا جواب می‌دهد.",
                    "💬 Write your question or problem (one message). The admin answers right here."), ct,
                    JsonSerializer.Serialize(new { force_reply = true, input_field_placeholder = lang == "en" ? "Your message" : "پیام شما" }));
                return "";
            case "lot":
                var lotText = LotCommand(chatId, "/lot", sub);
                if (lotText.Contains("5000 1")) lock (_lock) _awaitingLot.Add(chatId);
                await ShowAsync(chatId, lotText, WithBack(LotButtons(sub), lang), ct);
                return "";
            case "lang":
                sub = subs.Change(chatId, s => s.Lang = s.Lang == "en" ? "fa" : "en") ?? sub;
                await tg.SendToAsync(chatId, L(sub.Lang, "✅ زبان: دری", "✅ Language: English"), ct, Kb(sub.Lang));
                await ShowAsync(chatId, MenuText(sub), MainMenu(sub.Lang, ai.Enabled), ct);
                return "";
        }
        string? markup = null;
        var text = item switch
        {
            "home" => MenuText(sub),
            "me" => Me(sub),
            "last" => LastSignal(sub),
            "next" => NextSignal(sub),
            "history" => History(lang),
            "record" => Score(lang),
            "journal" => MemberTools.JournalText(sub, signals.GetAll(), lang),
            "breakdown" => MemberTools.BreakdownText(sub, signals.GetAll(), lang),
            "unmarked" => MemberTools.UnmarkedPanel(sub, signals.GetAll(), lang).Text,
            "leadersm" => MemberTools.LeaderboardText(subs.All().Where(u => u.ChatId != AdminId), signals.GetAll(), DateTime.UtcNow.AddDays(-30), chatId, lang, month: true),
            "market" => MarketNowText(lang),
            "open" => MemberTools.OpenSignalsText(signals.GetOpen(), market.Candles.Count > 0 ? market.Candles[^1].Close : null, chatId, chatId == AdminId, lang, sub),
            "calendar" => CalendarText(lang),
            "leaders" => MemberTools.LeaderboardText(subs.All().Where(u => u.ChatId != AdminId), signals.GetAll(), DateTime.UtcNow.AddDays(-7), chatId, lang),
            "invite" => await InviteAsync(sub, ct),
            "help" => Help(lang),
            "history7" => History(lang, 30, 7),
            "history30" => History(lang, 40, 30),
            "faq" => L(lang, "❓ <b>سوال‌های رایج</b>\n\nیک سوال را بزنید:", "❓ <b>Common questions</b>\n\nTap a question:"),
            "new" => L(lang, MemberTools.WhatsNewFa, MemberTools.WhatsNewEn),
            _ when item.StartsWith("faq") && int.TryParse(item[3..], out var fi) && fi >= 0 && fi < MemberTools.Faq.Length
                => L(lang, $"❓ <b>{MemberTools.Faq[fi].QFa}</b>\n\n{MemberTools.Faq[fi].AFa}", $"❓ <b>{MemberTools.Faq[fi].QEn}</b>\n\n{MemberTools.Faq[fi].AEn}"),
            _ => null,
        };
        if (text is null) return "";
        if (item == "home") markup = MainMenu(lang, ai.Enabled);
        else if (item == "journal") markup = WithBack(LeadersButton(lang, ai.Enabled), lang);
        else if (item is "leaders" or "leadersm") markup = WithBack(JsonSerializer.Serialize(new
        {
            inline_keyboard = new[] { new[] { item == "leaders"
                ? new { text = L(lang, "🗓 جدول ۳۰ روز", "🗓 30-day board"), callback_data = "m:leadersm" }
                : new { text = L(lang, "🏆 جدول ۷ روز", "🏆 7-day board"), callback_data = "m:leaders" } } },
        }), lang, "m:journal");
        else if (item == "unmarked") markup = WithBack(MemberTools.UnmarkedPanel(sub, signals.GetAll(), lang).Markup, lang, "m:journal");
        else if (item == "open") markup = WithBack(JsonSerializer.Serialize(new
        {
            inline_keyboard = new[] { new[] { new { text = L(lang, "🔄 تازه کردن", "🔄 Refresh"), callback_data = "m:open" } } },
        }), lang, "m:market");
        else if (item == "breakdown") markup = WithBack(JsonSerializer.Serialize(new
        {
            inline_keyboard = new[] { new[] { new { text = L(lang, "🎯 فیلتر سیگنال", "🎯 Signal filter"), callback_data = "us:filter" } } },
        }), lang, "m:journal");
        else if (item is "history" or "history7" or "history30")
            markup = WithBack(JsonSerializer.Serialize(new
            {
                inline_keyboard = new[]
                {
                    new[]
                    {
                        new { text = (item == "history7" ? "✅ " : "") + L(lang, "۷ روز", "7 days"), callback_data = "m:history7" },
                        new { text = (item == "history30" ? "✅ " : "") + L(lang, "۳۰ روز", "30 days"), callback_data = "m:history30" },
                        new { text = (item == "history" ? "✅ " : "") + L(lang, "همه", "All"), callback_data = "m:history" },
                    },
                },
            }), lang);
        else if (item == "help")
            markup = WithBack(JsonSerializer.Serialize(new
            {
                inline_keyboard = new[]
                {
                    new[] { new { text = L(lang, "❓ سوال‌های رایج", "❓ Common questions"), callback_data = "m:faq" }, new { text = L(lang, "🆕 تازه‌ها", "🆕 What's new"), callback_data = "m:new" } },
                },
            }), lang);
        else if (item == "faq")
            markup = WithBack(JsonSerializer.Serialize(new
            {
                inline_keyboard = MemberTools.Faq.Select((f, i) => new[] { new { text = L(lang, f.QFa, f.QEn), callback_data = $"m:faq{i}" } }).ToArray(),
            }), lang, "m:help");
        else if (item.StartsWith("faq")) markup = WithBack(null, lang, "m:faq");
        else if (item == "new") markup = WithBack(null, lang, "m:help");
        else if (item is "market" or "calendar")
            markup = WithBack(JsonSerializer.Serialize(new
            {
                inline_keyboard = new[] { new[] { new { text = L(lang, "🔄 تازه کردن", "🔄 Refresh"), callback_data = "m:" + item },
                                                  new { text = L(lang, "🔔 هشدار قیمت", "🔔 Price alert"), callback_data = "us:alerts" } },
                                         new[] { new { text = L(lang, "📌 سیگنال‌های باز", "📌 Open signals"), callback_data = "m:open" } } }
                    .Concat(ai.Enabled ? [new[] { new { text = L(lang, "🧠 تحلیل AI خبر مهم", "🧠 AI news analysis"), callback_data = "ai:news" } }] : []).ToArray(),
            }), lang);
        else if (item == "me" && myPage.LinkFor(chatId) is { } meLink && meLink.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            markup = WithBack(JsonSerializer.Serialize(new
            {
                inline_keyboard = new[] { new[] { new { text = L(lang, "📱 صفحهٔ من داخل تلگرام", "📱 My page in Telegram"), web_app = new { url = new Uri(meLink).GetLeftPart(UriPartial.Authority) + "/app" } } } },
            }), lang);
        await ShowAsync(chatId, text, markup ?? HomeButton(lang), ct);
        return "";
    }

    private static string LeadersButton(string lang, bool ai = false) => JsonSerializer.Serialize(new
    {
        inline_keyboard = new[] { new[] { new { text = L(lang, "🏆 جدول هفته", "🏆 Weekly leaderboard"), callback_data = "m:leaders" },
                                          new { text = L(lang, "📊 تحلیل معاملات من", "📊 My breakdown"), callback_data = "m:breakdown" } },
                                  new[] { new { text = L(lang, "📝 علامت زدن سیگنال‌های قبلی", "📝 Mark earlier signals"), callback_data = "m:unmarked" } } }
            .Concat(ai ? [new[] { new { text = L(lang, "🧠 نظر AI دربارهٔ معاملات من", "🧠 AI review of my trades"), callback_data = "ai:review" } }] : []).ToArray(),
    });

    /// <summary>Phase 54: «✅ I took it» / «❌ Skipped» under a signal; tapping again changes the answer.</summary>
    private string JournalTap(long chatId, long signalId, bool took, string lang)
    {
        if (signals.Get(signalId) is not { IsDemo: false }) return L(lang, "این سیگنال پیدا نشد", "Signal not found");
        subs.Change(chatId, s =>
        {
            s.Journal[signalId] = took;
            while (s.Journal.Count > 500) s.Journal.Remove(s.Journal.Keys.Min()); // keep the file small
        });
        return took ? L(lang, "✅ ثبت شد: گرفتم — نتیجه در ⚙️ → 📒 معاملات من", "✅ Saved: taken — see ⚙️ → 📒 My trades")
                    : L(lang, "❌ ثبت شد: نگرفتم", "❌ Saved: skipped");
    }

    /// <summary>Phase 52: one button per time zone.</summary>
    public static string ZonePicker(string lang)
    {
        var buttons = BotSettings.Zones.Select((z, i) => new { text = BotSettings.ZoneName(z, lang), callback_data = $"us:tz:{i}" }).ToList();
        return JsonSerializer.Serialize(new { inline_keyboard = buttons.Chunk(2).ToList() });
    }

    private async Task SendAlertsAsync(Subscriber sub, CancellationToken ct)
    {
        var lang = sub.Lang;
        var sb = new StringBuilder(L(lang, "🔔 <b>هشدارهای قیمت طلا</b>\n", "🔔 <b>Gold price alerts</b>\n"));
        if (sub.Alerts.Count == 0) sb.AppendLine(L(lang, "هیچ هشداری ندارید.", "You have no alerts."));
        foreach (var a in sub.Alerts)
            sb.AppendLine($"{(a.Above ? "⬆️" : "⬇️")} {a.Price.ToString("F2", CultureInfo.InvariantCulture)}");
        sb.Append(L(lang, $"\nهر هشدار یک بار فرستاده می‌شود و بعد از ۳۰ روز پاک می‌شود (حداکثر {MaxAlerts}). این سیگنال نیست.",
                          $"\nEach alert is sent once and removed after 30 days (at most {MaxAlerts}). This is not a signal."));
        var rows = new List<object[]>();
        if (sub.Alerts.Count < MaxAlerts) rows.Add([new { text = L(lang, "➕ هشدار جدید", "➕ New alert"), callback_data = "us:alertadd" }]);
        if (sub.Alerts.Count > 0) rows.Add([new { text = L(lang, "🗑 پاک کردن همه", "🗑 Remove all"), callback_data = "us:alertclear" }]);
        await ShowAsync(sub.ChatId, sb.ToString(), WithBack(JsonSerializer.Serialize(new { inline_keyboard = rows }), lang, "us:open"), ct);
    }

    /// <summary>Phase 48: the user's answer with a price. Above or below is decided from the current price.</summary>
    public static string? AddAlert(Subscriber s, string text, double current, DateTime nowUtc, out PriceAlert? alert)
    {
        alert = null;
        if (!TelegramBot.TryPrice(text, out var price) || price <= 0) return "PRICE";
        if (current > 0 && Math.Abs(price - current) / current > 0.2) return "FAR"; // a typo, most likely
        if (s.Alerts.Count >= MaxAlerts) return "MAX";
        alert = new PriceAlert { Price = Math.Round(price, 2), Above = price > current, CreatedUtc = nowUtc };
        return null;
    }

    /// <summary>Phase 48, every run: alerts reached by the last closed candle are sent once and removed; old ones expire.</summary>
    public async Task CheckPriceAlertsAsync(IReadOnlyList<Candle> candles, DateTime nowUtc, CancellationToken ct)
    {
        if (candles.Count == 0) return;
        var last = candles[^1];
        foreach (var u in subs.All().Where(u => u.Alerts.Count > 0 && !u.Blocked && !u.Gone))
        {
            var hit = u.Alerts.Where(a => a.CreatedUtc < last.TimeUtc.AddMinutes(15) && a.HitBy(last)).ToList();
            var old = u.Alerts.Where(a => nowUtc - a.CreatedUtc > TimeSpan.FromDays(30)).ToList();
            if (hit.Count == 0 && old.Count == 0) continue;
            subs.Change(u.ChatId, s => s.Alerts.RemoveAll(a => hit.Any(h => h.Price == a.Price && h.CreatedUtc == a.CreatedUtc) || nowUtc - a.CreatedUtc > TimeSpan.FromDays(30)));
            foreach (var a in hit)
            {
                var alertText = L(u.Lang,
                    $"🔔 <b>طلا به {a.Price.ToString("F2", CultureInfo.InvariantCulture)} رسید</b> (الان {last.Close.ToString("F2", CultureInfo.InvariantCulture)}).\nاین فقط هشدار قیمت است، نه سیگنال.",
                    $"🔔 <b>Gold reached {a.Price.ToString("F2", CultureInfo.InvariantCulture)}</b> (now {last.Close.ToString("F2", CultureInfo.InvariantCulture)}).\nThis is only a price alert, not a signal.");
                if (await tg.SendToCheckedAsync(u.ChatId, alertText, ct, Kb(u.Lang)) == TelegramNotifier.SendResult.Failed)
                    outbox.Add(u.ChatId, alertText, Kb(u.Lang), nowUtc + MemberTools.OutboxKeep); // Phase 154
                await Task.Delay(50, ct);
            }
        }
    }

    private async Task SendSettingsAsync(Subscriber sub, CancellationToken ct)
    {
        var sales = subs.Sales;
        var (text, markup) = SettingsPanel(sub, settings.LiveCrypto, sales.DailyClose, sales.VipDaily, sales.GroupChatId is not null, sales.CommunityLink,
            settings.BotZone.Id, sales.Lessons, ai.Enabled && sales.AiNews);
        await ShowAsync(sub.ChatId, text, WithBack(markup, sub.Lang), ct);
    }

    private async Task<string> SettingsCallbackAsync(long chatId, string what, CancellationToken ct)
    {
        if (subs.Get(chatId) is not { } before) return "";
        if (what == "open") { await SendSettingsAsync(before, ct); return ""; }
        if (what == "strategy")
        {
            await ShowAsync(chatId, SubscriberInfo.StrategyText(before.Lang, options.Value.Signals, settings.LiveCrypto), WithBack(null, before.Lang, "us:open"), ct);
            return "";
        }
        if (what == "alerts") { await SendAlertsAsync(before, ct); return ""; }
        if (what == "buy") { await SendShopAsync(chatId, ct); return ""; }
        if (what == "group") { await tg.SendToAsync(chatId, await membersGroup.InviteAsync(before, ct), ct, Kb(before.Lang)); return ""; }
        if (what == "alertadd")
        {
            if (before.Alerts.Count >= MaxAlerts) return L(before.Lang, $"حداکثر {MaxAlerts} هشدار", $"At most {MaxAlerts} alerts");
            lock (_lock) _awaitingAlert.Add(chatId);
            var price = market.Candles.Count > 0 ? market.Candles[^1].Close.ToString("F2", CultureInfo.InvariantCulture) : "?";
            await tg.SendToAsync(chatId, L(before.Lang, $"🔔 قیمت طلا را بفرستید (الان حدود {price})؛ وقتی قیمت به آن رسید خبر می‌دهم:",
                $"🔔 Send a gold price (now about {price}); I tell you when price reaches it:"), ct, JsonSerializer.Serialize(new { force_reply = true, input_field_placeholder = price }));
            return "";
        }
        if (what == "alertclear")
        {
            subs.Change(chatId, s => s.Alerts.Clear());
            await SendAlertsAsync(subs.Get(chatId)!, ct);
            return L(before.Lang, "پاک شد", "Cleared");
        }
        if (what == "next")
        {
            await ShowAsync(chatId, NextSignal(before), WithBack(null, before.Lang, "us:open"), ct);
            return "";
        }
        if (what == "journal")
        {
            await ShowAsync(chatId, MemberTools.JournalText(before, signals.GetAll(), before.Lang), WithBack(LeadersButton(before.Lang, ai.Enabled), before.Lang, "us:open"), ct);
            return "";
        }
        if ((what.StartsWith("acct:") || what.StartsWith("risk:")) && double.TryParse(what[5..], NumberStyles.Float, CultureInfo.InvariantCulture, out var lotValue))
        {
            Subscriber? lotUser = null;
            if (what.StartsWith("acct:") && lotValue == 0) lotUser = subs.Change(chatId, s => s.AccountSize = null);
            else if (what.StartsWith("acct:") && MemberTools.AccountChoices.Contains(lotValue)) lotUser = subs.Change(chatId, s => s.AccountSize = lotValue);
            else if (what.StartsWith("risk:") && MemberTools.RiskChoices.Contains(lotValue)) lotUser = subs.Change(chatId, s => s.RiskPercent = lotValue);
            lotUser ??= before;
            await ShowAsync(chatId, LotLine(lotUser) + L(lotUser.Lang, "\n\nبا دکمه‌ها انتخاب کنید (یا عدد بفرستید، مثلاً <code>2500 1</code>).", "\n\nPick with the buttons (or send numbers, e.g. <code>2500 1</code>)."),
                WithBack(LotButtons(lotUser), lotUser.Lang), ct);
            return L(lotUser.Lang, "ذخیره شد", "Saved");
        }
        if (what == "filter" || what.StartsWith("f:"))
        {
            var f = what.Split(':');
            var filtered = f switch
            {
                [_, "score", var v] when int.TryParse(v, out var sc) && MemberTools.ScoreChoices.Contains(sc) => subs.Change(chatId, s => s.MinScore = sc),
                [_, "max", var v] when int.TryParse(v, out var mx) && MemberTools.MaxChoices.Contains(mx) => subs.Change(chatId, s => s.MaxPerDay = mx),
                [_, "news"] => subs.Change(chatId, s => s.NewsSkip = !s.NewsSkip),
                [_, "side", var v] when v is "all" or "buy" or "sell" => subs.Change(chatId, s => s.OnlySide = v == "all" ? null : v),
                [_, "order", var v] when v is "all" or "market" or "limit" => subs.Change(chatId, s => s.OnlyOrder = v == "all" ? null : v),
                _ => before,
            } ?? before;
            await ShowAsync(chatId, FilterPanelText(filtered), WithBack(FilterButtons(filtered), filtered.Lang, "us:open"), ct);
            return what == "filter" ? "" : L(filtered.Lang, "ذخیره شد", "Saved");
        }
        if (what == "reset")
        {
            await ShowAsync(chatId, L(before.Lang,
                    "♻️ همهٔ سوئیچ‌ها، فیلتر سیگنال و ساعت آرام به حالت اول برمی‌گردند.\n<i>زبان، منطقهٔ زمانی، حجم لات، هشدارهای قیمت و معاملات ثبت‌شده‌تان عوض نمی‌شوند.</i>",
                    "♻️ All switches, the signal filter and quiet hours go back to the start.\n<i>Your language, time zone, lot size, price alerts and journal stay as they are.</i>"),
                WithBack(JsonSerializer.Serialize(new { inline_keyboard = new[] { new[] { new { text = L(before.Lang, "✅ بله، برگردان", "✅ Yes, reset"), callback_data = "us:resetyes" } } } }), before.Lang, "us:open"), ct);
            return "";
        }
        if (what == "quiet")
        {
            var choices = MemberTools.QuietChoices.Select((q, i) => new { text = MemberTools.QuietName(q.From, q.To, before.Lang), callback_data = $"us:quiet:{i}" })
                .Chunk(2).Select(c => c.Cast<object>().ToArray()).ToList();
            choices.Add([new { text = L(before.Lang, "⛔ خاموش", "⛔ Off"), callback_data = "us:quiet:off" }]);
            await ShowAsync(chatId, L(before.Lang, "🌙 <b>ساعت آرام</b>\n\nدر این ساعت‌ها (به وقت شما) همهٔ پیام‌ها، حتی سیگنال، <b>بی‌صدا</b> می‌آیند؛ چیزی از دست نمی‌رود.",
                    "🌙 <b>Quiet hours</b>\n\nDuring these hours (your time) every message, even signals, arrives <b>without sound</b>; you miss nothing."),
                WithBack(JsonSerializer.Serialize(new { inline_keyboard = choices }), before.Lang, "us:open"), ct);
            return "";
        }
        if (what.StartsWith("quiet:"))
        {
            var pick = int.TryParse(what[6..], out var qi) && qi >= 0 && qi < MemberTools.QuietChoices.Length ? MemberTools.QuietChoices[qi] : ((int From, int To)?)null;
            var changedQuiet = subs.Change(chatId, s => { s.QuietFrom = pick?.From; s.QuietTo = pick?.To; }) ?? before;
            await SendSettingsAsync(changedQuiet, ct);
            return L(changedQuiet.Lang, "ذخیره شد", "Saved");
        }
        if (what == "tz")
        {
            await ShowAsync(chatId, L(before.Lang, "🕐 همهٔ ساعت‌ها (سیگنال، خبر، گزارش‌ها) با کدام وقت نشان داده شود؟", "🕐 Which time should all times (signals, news, reports) use?"),
                WithBack(ZonePicker(before.Lang), before.Lang, "us:open"), ct);
            return "";
        }
        if (what.StartsWith("tz:") && int.TryParse(what[3..], out var zi) && zi >= 0 && zi < BotSettings.Zones.Count)
        {
            var z = BotSettings.Zones[zi];
            var changed = subs.Change(chatId, s => s.TimeZone = z.Id) ?? before;
            await SendSettingsAsync(changed, ct);
            using (settings.UseZone(z.Id))
                return L(changed.Lang, $"✅ {BotSettings.ZoneName(z, "fa")} — ساعت الان {settings.Time(DateTime.UtcNow)}",
                    $"✅ {BotSettings.ZoneName(z, "en")} — now {settings.Time(DateTime.UtcNow)}");
        }
        var sub = subs.Change(chatId, s =>
        {
            switch (what)
            {
                case "lang": s.Lang = s.Lang == "en" ? "fa" : "en"; break;
                case "crypto": s.CryptoOff = !s.CryptoOff; break;
                case "close": s.DailyCloseOff = !s.DailyCloseOff; break;
                case "morning": s.MorningOff = !s.MorningOff; break;
                case "promos": s.PromosOff = !s.PromosOff; break;
                case "loss": s.LossStopOff = !s.LossStopOff; break;
                case "lessons": s.LessonsOff = !s.LessonsOff; break;
                case "ainews": s.AiNewsOff = !s.AiNewsOff; break;
                case "progress": s.ProgressOff = !s.ProgressOff; break;
                case "photo": s.PhotoOff = !s.PhotoOff; break;
                case "weekly": s.WeeklyOff = !s.WeeklyOff; break;
                case "session": s.SessionPing = !s.SessionPing; break;
                case "goal": s.MonthlyGoalR = MemberTools.NextGoal(s.MonthlyGoalR); break;
                case "resetyes": MemberTools.ResetSettings(s); break;
            }
        });
        if (sub is null) return "";
        // A new keyboard when the language changed, then the panel again.
        if (what == "lang") await tg.SendToAsync(chatId, L(sub.Lang, "✅ زبان: دری", "✅ Language: English"), ct, Kb(sub.Lang));
        await SendSettingsAsync(sub, ct);
        return L(sub.Lang, "ذخیره شد", "Saved");
    }

    // ---------------------------------------------------------------- support (Phase 38)

    private async Task OnSupportMessageAsync(Subscriber sub, string text, int ticketId, CancellationToken ct)
    {
        var (ticket, refused) = support.AddFromUser(sub.ChatId, sub.Display, text, ticketId, DateTime.UtcNow);
        if (ticket is null)
        {
            await tg.SendToAsync(sub.ChatId, refused == "TOO_MANY"
                ? L(sub.Lang, "⏳ پیام‌های زیادی فرستادید؛ لطفاً کمی صبر کنید تا مدیر جواب دهد.", "⏳ You sent many messages; please wait for the admin's answer.")
                : L(sub.Lang, "پیام خالی بود.", "The message was empty."), ct, Kb(sub.Lang));
            return;
        }
        await tg.SendToAsync(sub.ChatId, L(sub.Lang, $"✅ پیام شما رسید (شمارهٔ #{ticket.Id}). جواب همین‌جا می‌آید.",
            $"✅ Your message arrived (ticket #{ticket.Id}). The answer comes right here."), ct, Kb(sub.Lang));
        var (adminText, markup) = SupportDesk.AdminView(ticket);
        await tg.SendToAsync(AdminId, adminText, ct, markup);
    }

    /// <summary>The admin's answer to a ticket goes to the user, with a button to write back.</summary>
    public async Task<string> SupportAnswerAsync(int ticketId, string text, CancellationToken ct)
    {
        var ticket = support.AddFromAdmin(ticketId, text, DateTime.UtcNow);
        if (ticket is null) return "❌ این پیام پشتیبانی پیدا نشد.";
        var lang = Lang(ticket.ChatId);
        var ok = await tg.SendToAsync(ticket.ChatId, L(lang, $"💬 <b>جواب پشتیبانی (#{ticket.Id})</b>\n\n", $"💬 <b>Support answer (#{ticket.Id})</b>\n\n") + Html(text.Trim()), ct,
            JsonSerializer.Serialize(new { inline_keyboard = new[] { new[] { new { text = L(lang, "💬 جواب دادن", "💬 Reply"), callback_data = $"sp:u:{ticket.Id}" } } } }));
        return ok ? $"✅ جواب #{ticket.Id} فرستاده شد." : "❌ نرسید (شاید کاربر ربات را بسته).";
    }

    /// <summary>Phase 75: sp:ai:{id} makes an AI reply draft for the admin; sp:as:{id} sends that draft to the user.</summary>
    public async Task<string> SupportAiAsync(int ticketId, bool send, CancellationToken ct)
    {
        if (support.Get(ticketId) is not { } t) return "پیدا نشد";
        if (send)
        {
            if (ai.Draft(ticketId) is not { } draft) return "اول پیش‌نویس بسازید";
            await tg.SendToAsync(AdminId, await SupportAnswerAsync(ticketId, draft, ct), ct);
            return "فرستاده شد";
        }
        if (!ai.Enabled) return "AI خاموش است (کلید Anthropic در appsettings.Local.json)";
        _ = Task.Run(async () =>
        {
            try
            {
                var draft = await ai.DraftSupportAsync(t, Lang(t.ChatId), ShopFacts(), ct);
                await tg.SendToAsync(AdminId, draft is null ? $"🧠 AI برای #{ticketId} پیش‌نویسی نساخت." : $"🧠 <b>پیش‌نویس AI برای #{ticketId}</b>\n\n{Html(draft)}", ct,
                    draft is null ? null : JsonSerializer.Serialize(new
                    {
                        inline_keyboard = new[] { new[]
                        {
                            new { text = "✅ همین را بفرست", callback_data = $"sp:as:{ticketId}" },
                            new { text = "✍️ خودم می‌نویسم", callback_data = $"sp:r:{ticketId}" },
                        } },
                    }));
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "AI support draft failed"); }
        }, ct);
        return "🧠 در حال نوشتن…";
    }

    /// <summary>What the AI may say about the shop (packages and prices).</summary>
    private string ShopFacts()
    {
        var s = subs.Sales;
        var sb = new StringBuilder();
        foreach (var p in s.Packages)
            sb.AppendLine($"- {p.Title}: {PackageWhat(p, "en")}, {p.Stars} Telegram Stars" +
                          (p.CryptoUsd > 0 && s.CryptoWallet.Length > 0 ? $" or {p.CryptoUsd.ToString("0.##", CultureInfo.InvariantCulture)} USDT ({s.CryptoNetwork})" : ""));
        sb.AppendLine("Stars payments activate at once; crypto payments are activated after the admin checks the transaction.");
        sb.AppendLine("A package can also be bought as a gift for a friend (Buy → Gift). Signals are not financial advice.");
        return sb.ToString();
    }

    /// <summary>sp:u:{id} from a user (write back); sp:r / sp:c from the admin are handled by the admin bot.</summary>
    private async Task<string> SupportCallbackAsync(long fromId, string[] parts, string lang, CancellationToken ct)
    {
        if (parts[1] == "u" && int.TryParse(parts[2], out var id) && support.Get(id) is { } t && t.ChatId == fromId)
        {
            support.StartWriting(fromId, id);
            await tg.SendToAsync(fromId, L(lang, "💬 پیام خود را بنویسید:", "💬 Write your message:"), ct,
                JsonSerializer.Serialize(new { force_reply = true }));
            return "";
        }
        return L(lang, "پیدا نشد", "Not found");
    }

    private string Welcome(Subscriber s, bool isNew)
    {
        var sales = subs.Sales;
        var lang = s.Lang;
        var sb = new StringBuilder(L(lang, "🟡 <b>به ربات سیگنال طلا (XAUUSD) خوش آمدید</b>\n\n", "🟡 <b>Welcome to the gold (XAUUSD) signal bot</b>\n\n"));
        sb.AppendLine(L(lang,
            "ربات هر ۱۵ دقیقه بازار را با روش SMC بررسی می‌کند و وقتی ستاپ خوب پیدا شود، سیگنال با ورود، حد ضرر و ۳ حد سود می‌فرستد. آپدیت‌های هر سیگنال (حد سود، حد ضرر) هم برایتان می‌آید.\n",
            "The bot checks the market every 15 minutes with Smart Money Concepts. When it finds a good setup it sends a signal with entry, stop loss and 3 take-profits, and then every update (TP hit, SL…).\n"));
        if (!sales.Enabled) sb.AppendLine(L(lang, "🎁 فعلاً همهٔ سیگنال‌ها رایگان است.", "🎁 All signals are free for now."));
        else if (isNew && s.Credits > 0) sb.AppendLine(L(lang, $"🎁 <b>{s.Credits} سیگنال آزمایشی رایگان</b> برای شما فعال شد.", $"🎁 You got <b>{s.Credits} free test signals</b>."));
        else sb.AppendLine(AccessLine(s));
        sb.AppendLine(L(lang,
            "\n💎 خرید سیگنال بیشتر: /buy\n📊 نتیجهٔ واقعی ربات تا امروز: /score\n📜 همهٔ سیگنال‌های قبلی: /history\n📦 حجم لات مخصوص شما: دکمهٔ «📦 حجم لات من»\n🤖 ترید خودکار روی MT5: دکمهٔ «🤖 ترید خودکار»",
            "\n💎 Buy more signals: /buy\n📊 The bot's real results: /score\n📜 Every past signal: /history\n📦 Your own lot size: the «📦 My lot size» button\n🤖 Auto trade on MT5: the «🤖 Auto trade» button"));
        if (sales.ReferralBonus > 0)
            sb.AppendLine(L(lang, $"🎁 دوستان را دعوت کنید و برای هر خرید آن‌ها {sales.ReferralBonus} سیگنال رایگان بگیرید: /invite",
                                  $"🎁 Invite friends and get {sales.ReferralBonus} free signals for each one who buys: /invite"));
        sb.AppendLine(L(lang, "🌐 English: دکمهٔ «🌐 English»", "🌐 دری: the «🌐 دری» button"));
        sb.AppendLine();
        sb.Append(Disclaimer(lang));
        return sb.ToString();
    }

    private static string Help(string lang) => L(lang,
        "🤖 <b>راهنما</b>\n\n" +
        "💎 /buy — خرید سیگنال (Telegram Stars یا کریپتو)\n" +
        "👤 /me — سیگنال‌های باقی‌مانده و اشتراک شما\n" +
        "📈 /signal — آخرین سیگنالی که گرفتید\n" +
        "📊 /score — نتیجهٔ واقعی ربات\n" +
        "📜 /history — همهٔ سیگنال‌ها و نتیجه‌شان (برد و باخت)\n" +
        "📦 «حجم لات من» — حجم لات شما در هر سیگنال\n" +
        "🤖 «ترید خودکار» — وصل کردن حساب MT5 و ترید خودکار\n" +
        "🎁 /invite — دعوت دوستان و سیگنال رایگان\n" +
        "🏷 /promo کد — استفاده از کد تخفیف\n" +
        "⏰ «سیگنال بعدی کی؟» — ربات الان منتظر چیست\n" +
        "⚙️ «تنظیمات» — زبان، سیگنال کریپتو، گزارش شب، استراتژی ما\n" +
        "💬 «پشتیبانی» — سوال از مدیر\n" +
        "🆘 /paysupport — کمک برای پرداخت\n\n" +
        "سیگنال‌ها خودکار برایتان فرستاده می‌شوند.\n\n" + Disclaimer("fa"),
        "🤖 <b>Help</b>\n\n" +
        "💎 /buy — buy signals (Telegram Stars or crypto)\n" +
        "👤 /me — signals left and your subscription\n" +
        "📈 /signal — the last signal you got\n" +
        "📊 /score — the bot's real results\n" +
        "📜 /history — every signal and its result (wins and losses)\n" +
        "📦 «My lot size» — your own lot size on every signal\n" +
        "🤖 «Auto trade» — connect your MT5 account and trade automatically\n" +
        "🎁 /invite — invite friends, get free signals\n" +
        "🏷 /promo CODE — use a promo code\n" +
        "⏰ «Next signal?» — what the bot is waiting for now\n" +
        "⚙️ «Settings» — language, crypto signals, evening report, our strategy\n" +
        "💬 «Support» — ask the admin\n" +
        "🆘 /paysupport — help with payments\n\n" +
        "Signals are sent to you automatically.\n\n" + Disclaimer("en"));

    private string AccessLine(Subscriber s)
    {
        var now = DateTime.UtcNow;
        var lang = s.Lang;
        if (s.Blocked) return L(lang, "⛔ دسترسی شما بسته شده. برای سوال: /paysupport", "⛔ Your access is blocked. Questions: /paysupport");
        if (!subs.Sales.Enabled) return L(lang, "🎁 فعلاً همهٔ سیگنال‌ها رایگان است.", "🎁 All signals are free for now.");
        if (s.Unlimited) return L(lang, "♾ دسترسی شما نامحدود است.", "♾ You have unlimited access.");
        if (s.VipUntilUtc > now)
            return L(lang, $"👑 VIP تا {settings.Date(s.VipUntilUtc.Value)} (نامحدود)" + (s.Credits > 0 ? $"، بعد از آن {s.Credits} سیگنال" : ""),
                           $"👑 VIP until {settings.Date(s.VipUntilUtc.Value)} (unlimited)" + (s.Credits > 0 ? $", then {s.Credits} signals" : ""));
        return s.Credits > 0
            ? L(lang, $"📦 سیگنال باقی‌مانده: <b>{s.Credits}</b>", $"📦 Signals left: <b>{s.Credits}</b>")
            : L(lang, "📭 سیگنالی باقی نمانده. برای خرید: /buy", "📭 No signals left. Buy more: /buy");
    }

    private string Me(Subscriber s) => L(s.Lang,
        $"👤 <b>حساب شما</b>\n{AccessLine(s)}\n📈 سیگنال‌های گرفته‌شده: {s.SignalsReceived}" + (s.SignalsRefunded > 0 ? $"\n🎁 سیگنال‌های برگشتی (بدون TP یا باز نشد): {s.SignalsRefunded}" : "") + $"\n🗓 عضو از: {settings.Date(s.JoinedUtc)}\n{LotLine(s)}",
        $"👤 <b>Your account</b>\n{AccessLine(s)}\n📈 Signals received: {s.SignalsReceived}" + (s.SignalsRefunded > 0 ? $"\n🎁 Signals given back (no TP or not filled): {s.SignalsRefunded}" : "") + $"\n🗓 Member since: {settings.Date(s.JoinedUtc)}\n{LotLine(s)}") +
        (myPage.LinkFor(s.ChatId) is { } link
            ? L(s.Lang, $"\n\n🌐 <a href=\"{link}\">صفحهٔ شخصی من</a> (همهٔ سیگنال‌ها، نمودار، پراپ و ترید خودکار؛ لینک را به کسی ندهید)",
                        $"\n\n🌐 <a href=\"{link}\">My private page</a> (all signals, chart, prop and auto trade; do not share the link)")
            : "");

    private static string LotLine(Subscriber s) => s.AccountSize is { } size
        ? L(s.Lang, $"📦 حساب {size:0}$، ریسک {s.RiskPercent.ToString("0.##", CultureInfo.InvariantCulture)}٪ در هر معامله",
                    $"📦 Account ${size:0}, risk {s.RiskPercent.ToString("0.##", CultureInfo.InvariantCulture)}% per trade")
        : L(s.Lang, "📦 حجم لات شخصی خاموش است: /lot", "📦 Personal lot size is off: /lot");

    /// <summary>Ounces in one lot: 100 for gold, 5000 for silver (standard at most brokers).</summary>
    public static double ContractSize(Signal s) =>
        s.Symbol.StartsWith("XAG", StringComparison.OrdinalIgnoreCase) ? 5000 : IsCrypto(s) ? 1 : 100;

    /// <summary>BTC/ETH…: 1 coin per lot at most brokers.</summary>
    public static bool IsCrypto(Signal s) => SignalTexts.IsCrypto(s);

    /// <summary>The user's own lot size and money at risk for a signal, or nulls when no account size is set.</summary>
    public static (double? Lots, double? Risk) PersonalLots(Subscriber s, Signal signal, double? riskPct = null)
    {
        if (s.AccountSize is not { } size || size <= 0) return (null, null);
        // Phase 132: BTC is new in the bot: half the member's usual risk until it has a track record.
        var risk = Math.Round(size * (riskPct ?? s.RiskPercent * (IsCrypto(signal) ? MemberTools.CryptoRiskFactor : 1)) / 100, 2);
        return (RiskRules.Lots(risk, signal.Entry, signal.StopLoss, ContractSize(signal)), risk);
    }

    /// <summary>/lot → shows the setting; /lot 5000 → account size; /lot 5000 0.5 → and risk %; /lot off.</summary>
    private string LotCommand(long chatId, string text, Subscriber s)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var lang = s.Lang;
        if (parts.Length >= 2 && parts[1].Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            subs.Change(chatId, x => x.AccountSize = null);
            return L(lang, "✅ حجم لات شخصی خاموش شد.", "✅ Personal lot size is off.");
        }
        if (parts.Length >= 2 && TelegramBot.TryPrice(parts[1].TrimStart('$'), out var size) && size is >= 10 and <= 100_000_000)
        {
            var risk = s.RiskPercent;
            if (parts.Length >= 3 && TelegramBot.TryPrice(parts[2].TrimEnd('%', '٪'), out var r))
            {
                if (r is <= 0 or > 10) return L(lang, "❌ ریسک باید بین ۰٫۱ و ۱۰ درصد باشد (معمولاً ۰٫۵ تا ۱).", "❌ Risk must be between 0.1 and 10% (usually 0.5–1).");
                risk = r;
            }
            var after = subs.Change(chatId, x => { x.AccountSize = size; x.RiskPercent = risk; })!;
            return L(lang, "✅ ذخیره شد. از سیگنال بعدی، حجم لات مخصوص شما نوشته می‌شود.\n", "✅ Saved. From the next signal on, your own lot size is shown.\n") + LotLine(after);
        }
        return LotLine(s) + "\n\n" + L(lang,
            "اندازهٔ حساب و ریسک هر معامله را همین حالا بفرستید، مثلاً:\n<code>5000 1</code> (حساب ۵۰۰۰ دالر، ریسک ۱٪)\nخاموش: <code>off</code>",
            "Now send your account size and risk per trade, for example:\n<code>5000 1</code> ($5000 account, 1% risk)\nTurn off: <code>off</code>");
    }

    private static bool IsButton(string text) =>
        new[] { BtnBuy, BtnMe, BtnLast, BtnRecord, BtnHelp, BtnInvite, BtnHistory, BtnLang, BtnLot, BtnNext, BtnSettings, BtnMenu, AutoTradeBot.Button, PropBot.Button, SupportDesk.Button }.Any(b => b.Contains(text));

    private string LastSignal(Subscriber sub)
    {
        var last = signals.GetRecent(20).FirstOrDefault(s => s.SentTo.Contains(sub.ChatId));
        if (last is null) return L(sub.Lang, "📭 هنوز سیگنالی برای شما فرستاده نشده. سیگنال‌ها خودکار می‌آیند.", "📭 No signal was sent to you yet. Signals arrive automatically.");
        var (lots, risk) = PersonalLots(sub, last);
        return NewSignal(last, sub.Lang, lots, risk) + L(sub.Lang, $"\n\n📌 وضعیت: {StatusText(last, "fa")}", $"\n\n📌 Status: {StatusText(last, "en")}");
    }

    private static string StatusText(Signal s, string lang) => s.Status switch
    {
        SignalStatus.Pending => L(lang, "سفارش لیمیت هنوز پر نشده", "limit order not filled yet"),
        SignalStatus.Active => s.TpHit > 0 ? L(lang, $"باز — TP{s.TpHit} خورده", $"open — TP{s.TpHit} hit") : L(lang, "باز", "open"),
        SignalStatus.Closed => L(lang, "بسته شد", "closed") + $" ({(s.ResultR ?? 0).ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R)",
        SignalStatus.Expired => L(lang, "منقضی شد", "expired"),
        _ => L(lang, "لغو شد", "cancelled"),
    };

    private string Score(string lang)
    {
        var all135 = signals.GetRecent(500);
        var byMarket = MemberTools.MarketScoreLine(all135, false, lang) + "\n" + MemberTools.MarketScoreLine(all135, true, lang); // Phase 135
        if (lang != "en") return reports.ScoreText() + "\n\n" + byMarket + "\n\n" + Disclaimer("fa");
        var s = reports.Score();
        var sb = new StringBuilder($"📊 <b>Real results since {settings.Date(s.SinceUtc)}</b> (current settings)\n");
        sb.AppendLine($"Trades: {s.Trades} | ✅ wins: {s.Wins} | ❌ losses: {s.Losses}");
        sb.AppendLine($"🎯 Win rate: {s.WinRate.ToString("0.#", CultureInfo.InvariantCulture)}%" +
                      (s.BacktestWinRate is { } bw ? $" (backtest: {bw.ToString("0.#", CultureInfo.InvariantCulture)}%)" : ""));
        sb.AppendLine($"💵 Total: {s.TotalR.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R | average: {s.AverageR.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R" +
                      (s.BacktestAverageR is { } ba ? $" (backtest: {ba.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R)" : ""));
        sb.AppendLine(s.Trades < 20 ? "⏳ Not enough trades yet to judge; about 20 are needed." : s.AverageR > 0 ? "✅ Positive so far." : "⚠️ Negative so far.");
        sb.AppendLine("\n" + byMarket);
        sb.Append("\n" + Disclaimer("en"));
        return sb.ToString();
    }

    private string PaySupport(string lang)
    {
        var c = subs.Sales.SupportContact;
        return L(lang,
            "🆘 <b>کمک برای پرداخت</b>\n" + (c.Length > 0 ? $"برای هر سوال یا بازپرداخت به {Html(c)} پیام بدهید." : "برای هر سوال یا بازپرداخت همین‌جا بنویسید؛ مدیر جواب می‌دهد.") +
            "\nپرداخت با Stars در صورت مشکل قابل بازپرداخت است.",
            "🆘 <b>Help with payments</b>\n" + (c.Length > 0 ? $"For any question or a refund, message {Html(c)}." : "For any question or a refund, write here; the admin will answer.") +
            "\nStars payments can be refunded if there is a problem.");
    }

    // ---------------------------------------------------------------- growth: invites, promo codes, history, reminders

    private string? _botUsername;

    /// <summary>The bot's @username (asked from Telegram once), for invite links.</summary>
    private async Task<string?> BotUsernameAsync(CancellationToken ct)
    {
        if (_botUsername is not null) return _botUsername;
        var me = await tg.CallAsync("getMe", new { }, ct);
        if (me is { } m && m.TryGetProperty("username", out var u)) _botUsername = u.GetString();
        return _botUsername;
    }

    public static string InviteLink(string botUsername, long chatId) => $"https://t.me/{botUsername}?start=ref_{chatId}";

    /// <summary>Reads the inviter from "/start ref_123" for a brand-new user. Returns the inviter, or null.</summary>
    private async Task<Subscriber?> LinkReferralAsync(long chatId, Subscriber sub, string text, CancellationToken ct)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !parts[0].StartsWith("/start") || !parts[1].StartsWith("ref_")
            || !long.TryParse(parts[1][4..], out var inviterId) || inviterId == chatId) return null;
        if (subs.Change(inviterId, s => s.Referrals++) is not { } inviter) return null;
        subs.Change(chatId, s => s.ReferredBy = inviterId);
        // Phase 57: the invited friend gets a free VIP week (when selling is on; 0 days = off).
        if (subs.Sales is { Enabled: true, InviteeVipDays: > 0 } sales)
        {
            var until = DateTime.UtcNow.AddDays(sales.InviteeVipDays);
            subs.Change(chatId, s => s.VipUntilUtc = s.VipUntilUtc > until ? s.VipUntilUtc : until);
            await tg.SendToAsync(chatId, L(sub.Lang,
                $"🎁 <b>چون با دعوت دوستتان آمدید: {sales.InviteeVipDays} روز VIP رایگان!</b>\nهمهٔ سیگنال‌ها تا {settings.Date(until)}، بدون کم شدن از اعتبار.",
                $"🎁 <b>You came with a friend's invite: {sales.InviteeVipDays} days of free VIP!</b>\nEvery signal until {settings.Date(until)}, nothing taken from your balance."), ct);
        }
        var bonus = subs.Sales.ReferralBonus;
        await tg.SendToAsync(inviterId, L(inviter.Lang,
            $"🎉 {Html(sub.Display)} با لینک شما عضو شد." + (bonus > 0 ? $" وقتی اولین خریدش را انجام دهد، {bonus} سیگنال رایگان می‌گیرید." : ""),
            $"🎉 {Html(sub.Display)} joined with your link." + (bonus > 0 ? $" When they make their first purchase, you get {bonus} free signals." : "")), ct, Kb(inviter.Lang));
        return inviter;
    }

    private async Task<string> InviteAsync(Subscriber s, CancellationToken ct)
    {
        var bonus = subs.Sales.ReferralBonus;
        var name = await BotUsernameAsync(ct);
        if (name is null) return L(s.Lang, "❌ لینک دعوت ساخته نشد؛ کمی بعد دوباره امتحان کنید.", "❌ Could not make the invite link; try again later.");
        var link = InviteLink(name, s.ChatId);
        return L(s.Lang,
            "🎁 <b>دوستان را دعوت کنید</b>\n\n" +
            (bonus > 0 ? $"برای هر دوستی که با لینک شما عضو شود و <b>اولین خرید</b> را انجام دهد، <b>{bonus} سیگنال رایگان</b> می‌گیرید.\n" : "") +
            (subs.Sales.InviteeVipDays > 0 ? $"دوستان شما هم <b>{subs.Sales.InviteeVipDays} روز VIP رایگان</b> می‌گیرند.\n\n" : "دوستان شما هم سیگنال‌های آزمایشی رایگان می‌گیرند.\n\n") +
            $"لینک شما:\n{link}\n\n👥 دعوت‌شده‌ها: {s.Referrals} | 🎁 سیگنال جایزه تا حالا: {s.ReferralSignalsEarned}",
            "🎁 <b>Invite your friends</b>\n\n" +
            (bonus > 0 ? $"For every friend who joins with your link and makes a <b>first purchase</b>, you get <b>{bonus} free signals</b>.\n" : "") +
            (subs.Sales.InviteeVipDays > 0 ? $"Your friends get <b>{subs.Sales.InviteeVipDays} days of free VIP</b>.\n\n" : "Your friends get free test signals too.\n\n") +
            $"Your link:\n{link}\n\n👥 Invited: {s.Referrals} | 🎁 Reward signals so far: {s.ReferralSignalsEarned}") + LeaderboardText(s, DateTime.UtcNow);
    }

    /// <summary>This month's invite race for the 🎁 Invite screen: top 5 (masked names) and the user's own place.</summary>
    public string LeaderboardText(Subscriber me, DateTime nowUtc)
    {
        var sales = subs.Sales;
        if (!sales.Leaderboard || sales.LeaderboardPrizes.Count == 0) return "";
        var ranked = Leaderboard.Rank(subs.All(), nowUtc.Year, nowUtc.Month);
        var lang = me.Lang;
        var prizes = string.Join(" / ", sales.LeaderboardPrizes);
        var sb = new StringBuilder(L(lang,
            $"\n\n🏆 <b>مسابقهٔ دعوت این ماه</b>\nنفرات اول تا {sales.LeaderboardPrizes.Count} (بر اساس دوستانی که خرید کردند) روز اول ماه بعد {prizes} سیگنال رایگان می‌گیرند.\n",
            $"\n\n🏆 <b>This month's invite race</b>\nPlaces 1–{sales.LeaderboardPrizes.Count} (by friends who bought) get {prizes} free signals on the 1st of next month.\n"));
        if (ranked.Count == 0) sb.Append(L(lang, "هنوز کسی نیست — اولین نفر باشید!", "Nobody yet — be the first!"));
        string[] medals = ["🥇", "🥈", "🥉", "4.", "5."];
        for (var i = 0; i < Math.Min(5, ranked.Count); i++)
        {
            var r = ranked[i];
            var who = r.ChatId == me.ChatId ? L(lang, "شما", "you") : Html(Leaderboard.Mask(r.Name));
            sb.Append($"{medals[i]} {who} — {L(lang, $"{r.Paid} خرید، {r.Joined} عضو", $"{r.Paid} bought, {r.Joined} joined")}\n");
        }
        var mine = ranked.FindIndex(r => r.ChatId == me.ChatId);
        if (mine >= 5) sb.Append(L(lang, $"…\nجای شما: {mine + 1}", $"…\nYour place: {mine + 1}"));
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// On the first run of a new month: gives last month's prizes, tells the winners and the admin.
    /// The first time ever it only remembers the month, so nothing is paid for the time before the race existed.
    /// </summary>
    public async Task PayLeaderboardAsync(DateTime nowUtc, CancellationToken ct)
    {
        var sales = subs.Sales;
        var last = nowUtc.AddMonths(-1);
        var key = last.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        if (sales.LeaderboardPaidMonth == key) return;
        var firstTime = sales.LeaderboardPaidMonth is null;
        sales.LeaderboardPaidMonth = key;
        subs.UpdateSales(sales);
        if (firstTime || !sales.Leaderboard || !sales.Enabled) return;

        var winners = Leaderboard.Winners(Leaderboard.Rank(subs.All(), last.Year, last.Month), sales.LeaderboardPrizes);
        var report = new StringBuilder($"🏆 <b>مسابقهٔ دعوت {key}</b>\n");
        if (winners.Count == 0) report.Append("برنده‌ای نبود (هیچ دوست دعوت‌شده‌ای خرید نکرد).");
        for (var i = 0; i < winners.Count; i++)
        {
            var (row, prize) = winners[i];
            if (subs.Change(row.ChatId, s => { s.Credits += prize; s.ReferralSignalsEarned += prize; }) is not { } u) continue;
            report.Append($"{i + 1}. {Html(u.Display)} — {row.Paid} خرید → {prize} سیگنال\n");
            await tg.SendToAsync(u.ChatId, L(u.Lang,
                $"🏆 <b>تبریک! نفر {i + 1} مسابقهٔ دعوت ماه گذشته شدید</b> ({row.Paid} دوست خرید کردند).\n🎁 <b>{prize} سیگنال رایگان</b> به حساب شما اضافه شد.\n",
                $"🏆 <b>Congratulations! You were #{i + 1} in last month's invite race</b> ({row.Paid} friends bought).\n🎁 <b>{prize} free signals</b> were added to your account.\n") + AccessLine(u), ct, Kb(u.Lang));
        }
        await tg.SendToAsync(AdminId, report.ToString(), ct);
        log.LogInformation("Leaderboard {Month}: {Count} winners", key, winners.Count);
    }

    /// <summary>After a user's first payment, gives their inviter the bonus and tells both sides.</summary>
    private async Task RewardReferralAsync(long buyerChatId, CancellationToken ct)
    {
        if (subs.RewardReferral(buyerChatId) is not { } r) return;
        await tg.SendToAsync(r.Inviter.ChatId, L(r.Inviter.Lang,
            $"🎁 <b>{r.Bonus} سیگنال رایگان گرفتید!</b> یکی از دوستانی که دعوت کردید خرید کرد. ممنون!\n",
            $"🎁 <b>You got {r.Bonus} free signals!</b> A friend you invited made a purchase. Thank you!\n") + AccessLine(r.Inviter), ct, Kb(r.Inviter.Lang));
        await tg.SendToAsync(AdminId, $"🎁 جایزهٔ دعوت: {Html(r.Inviter.Display)} {r.Bonus} سیگنال گرفت.", ct);
    }

    private string Promo(long chatId, string text, string lang)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return L(lang, "🏷 کد را بعد از دستور بنویسید، مثلاً: <code>/promo GOLD5</code>", "🏷 Write the code after the command, for example: <code>/promo GOLD5</code>");
        var (error, promo) = subs.UsePromo(chatId, parts[1], DateTime.UtcNow);
        if (error is not null)
            return error switch
            {
                "EXPIRED" => L(lang, "⌛ این کد منقضی شده.", "⌛ This code has expired."),
                "USED_UP" => L(lang, "😕 ظرفیت این کد تمام شده.", "😕 This code has been used up."),
                "ALREADY" => L(lang, "ℹ️ شما این کد را قبلاً استفاده کرده‌اید.", "ℹ️ You already used this code."),
                _ => L(lang, "❌ این کد وجود ندارد.", "❌ This code does not exist."),
            };
        log.LogInformation("Promo {Code} used by {Chat}", promo!.Code, chatId);
        var what = promo.Days > 0
            ? L(lang, $"{promo.Days} روز VIP", $"{promo.Days} VIP days") + (promo.Signals > 0 ? L(lang, $" + {promo.Signals} سیگنال", $" + {promo.Signals} signals") : "")
            : L(lang, $"{promo.Signals} سیگنال", $"{promo.Signals} signals");
        return L(lang, $"✅ <b>کد فعال شد: {what}</b>\n", $"✅ <b>Code applied: {what}</b>\n") + AccessLine(subs.Get(chatId)!);
    }

    /// <summary>
    /// Every real signal with its result — wins and losses — so buyers can judge the bot honestly.
    /// Results are the bot's own (the plan: 50% at TP1, 30% at TP2, 20% at TP3).
    /// </summary>
    public string History(string lang = "fa", int count = 15, int? days = null)
    {
        var real = signals.GetAll().Where(s => !s.IsDemo && (days is null || s.CreatedUtc >= DateTime.UtcNow.AddDays(-days.Value))).ToList();
        if (real.Count == 0 && days is not null) return L(lang, $"📜 در {days} روز گذشته سیگنالی نبود.", $"📜 No signals in the last {days} days.");
        if (real.Count == 0) return L(lang, "📜 هنوز سیگنال واقعی فرستاده نشده.", "📜 No real signal has been sent yet.");
        var closed = real.Where(s => s.Status == SignalStatus.Closed && s.ResultR is not null).ToList();
        var sb = new StringBuilder(L(lang, "📜 <b>تاریخچهٔ سیگنال‌ها</b> (همه، با برد و باخت)\n\n", "📜 <b>Signal history</b> (all of them, wins and losses)\n\n"));
        foreach (var s in real.OrderByDescending(s => s.Id).Take(count))
        {
            var icon = s.Status switch
            {
                SignalStatus.Closed when s.ResultR > 0 => "✅",
                SignalStatus.Closed when s.ResultR < 0 => "❌",
                SignalStatus.Closed => "➖",
                SignalStatus.Pending or SignalStatus.Active => "⏳",
                _ => "⚪",
            };
            sb.AppendLine($"{icon} #{s.Id} {DisplayMarket(s)} {settings.Date(s.CreatedUtc)} {(s.Side == Side.Buy ? L(lang, "خرید", "buy") : L(lang, "فروش", "sell"))} " +
                          $"{s.Entry.ToString("F" + s.PriceDigits, CultureInfo.InvariantCulture)} — {StatusText(s, lang)}");
        }
        if (closed.Count > 0)
        {
            var total = closed.Sum(s => s.ResultR!.Value).ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture);
            var wins = closed.Count(s => s.ResultR > 0);
            var losses = closed.Count(s => s.ResultR < 0);
            sb.AppendLine(L(lang, $"\n<b>{(days is null ? "همه" : $"{days} روز")}:</b> {closed.Count} بسته، {wins} برد، {losses} باخت، مجموع <b>{total}R</b>",
                                  $"\n<b>{(days is null ? "All" : $"{days} days")}:</b> {closed.Count} closed, {wins} won, {losses} lost, total <b>{total}R</b>"));
        }
        sb.Append(L(lang, "⚪ = لیمیت پر نشد یا لغو شد (بدون سود و ضرر)\n1R = فاصلهٔ ورود تا حد ضرر.\n\n", "⚪ = limit not filled or cancelled (no profit, no loss)\n1R = the distance from entry to stop loss.\n\n") + Disclaimer(lang));
        return sb.ToString();
    }

    /// <summary>Called every 15 minutes: "VIP ends in 3 days" and "VIP has ended" messages, each once per VIP period.</summary>
    public async Task SendRemindersAsync(DateTime nowUtc, CancellationToken ct)
    {
        foreach (var u in subs.All().Where(u => u.ChatId != AdminId && !u.Blocked && !u.Gone && !u.Unlimited && u.VipUntilUtc is not null))
        {
            var until = u.VipUntilUtc!.Value;
            using var zoneScope = settings.UseZone(u.TimeZone);
            if (until > nowUtc && until - nowUtc <= TimeSpan.FromDays(3) && u.VipSoonNoticeFor != until)
            {
                subs.Change(u.ChatId, s => s.VipSoonNoticeFor = until);
                var days = Math.Max(1, (int)Math.Ceiling((until - nowUtc).TotalDays));
                await tg.SendToAsync(u.ChatId, L(u.Lang,
                    $"⏰ <b>VIP شما {days} روز دیگر تمام می‌شود</b> ({settings.Date(until)}).\nبرای ادامه بدون وقفه: /buy",
                    $"⏰ <b>Your VIP ends in {days} day(s)</b> ({settings.Date(until)}).\nRenew without a break: /buy"), ct, RenewButtons(u.Lang), silent: true);
            }
            else if (until <= nowUtc && nowUtc - until < TimeSpan.FromDays(7) && u.VipEndedNoticeFor != until)
            {
                subs.Change(u.ChatId, s => s.VipEndedNoticeFor = until);
                await tg.SendToAsync(u.ChatId, L(u.Lang, "👑 <b>VIP شما تمام شد.</b>\n", "👑 <b>Your VIP has ended.</b>\n") + AccessLine(subs.Get(u.ChatId)!) +
                                               L(u.Lang, "\nتمدید: /buy", "\nRenew: /buy"), ct, RenewButtons(u.Lang), silent: true);
            }
        }
    }

    /// <summary>Phase 50: one tap to renew — straight to the invoice of the shortest VIP package, or the shop.</summary>
    public string RenewButtons(string lang)
    {
        var vip = subs.Sales.Packages.Where(p => p.Days > 0 && p.Stars > 0).OrderBy(p => p.Days).FirstOrDefault();
        var row = new List<object>();
        if (vip is not null) row.Add(new { text = L(lang, $"👑 تمدید {vip.Days} روز — ⭐ {vip.Stars}", $"👑 Renew {vip.Days} days — ⭐ {vip.Stars}"), callback_data = $"buy:stars:{vip.Id}" });
        row.Add(new { text = L(lang, "💎 همهٔ بسته‌ها", "💎 All packages"), callback_data = "us:buy" });
        return JsonSerializer.Serialize(new { inline_keyboard = new[] { row.ToArray() } });
    }

    private static bool Switch(string word, bool current) => word.ToLowerInvariant() switch
    {
        "on" => true,
        "off" => false,
        _ => !current, // "toggle" (the buttons)
    };

    private static string OnOff(bool on) => on ? "روشن ✅" : "خاموش ⛔";

    /// <summary>
    /// Win-back: 3 days after a user's balance reached 0, tell them once what the bot's signals did since then.
    /// Sent only when there were at least 2 finished signals and the total is positive (no hard selling on losses).
    /// </summary>
    public static string? WinBackText(Subscriber u, IEnumerable<Signal> all, DateTime nowUtc)
    {
        if (u.OutOfCreditsUtc is not { } since || u.WinBackSentFor == since || u.Credits > 0 || u.IsVip(nowUtc)) return null;
        if (nowUtc - since < TimeSpan.FromDays(3)) return null;
        var done = all.Where(s => !s.IsDemo && s.CreatedUtc > since && s.Status == SignalStatus.Closed && s.ResultR is not null).ToList();
        var total = done.Sum(s => s.ResultR!.Value);
        if (done.Count < 2 || total <= 0) return null;
        var wins = done.Count(s => s.ResultR > 0.05);
        var losses = done.Count(s => s.ResultR < -0.05);
        var r = total.ToString("+0.#", CultureInfo.InvariantCulture);
        return L(u.Lang,
            $"📊 <b>از وقتی سیگنال‌های شما تمام شد</b>\nربات {done.Count} سیگنال داد: {wins} برد، {losses} باخت، جمعاً <b>{r}R</b>.\n(با ریسک ۱٪ یعنی حدود {total:0.#}٪ روی حساب.)\n\n💎 برای سیگنال‌های بعدی، دکمهٔ «💎 خرید سیگنال» را بزنید.",
            $"📊 <b>Since your signals ran out</b>\nthe bot sent {done.Count} signals: {wins} wins, {losses} losses, <b>{r}R</b> in total.\n(At 1% risk that is about {total:0.#}% on the account.)\n\n💎 For the next signals, tap «💎 Buy signals».");
    }

    /// <summary>The VIP morning summary: price, trend, today's big USD news, open signal and the bot's last 7 days.</summary>
    public string VipDailyText(string lang, IReadOnlyList<NewsEvent> events, DateTime nowUtc)
    {
        var sb = new StringBuilder(L(lang, "☀️ <b>خلاصهٔ صبح طلا (VIP)</b>\n", "☀️ <b>Gold morning summary (VIP)</b>\n"));
        if (market.Candles.Count > 0)
            sb.AppendLine(L(lang, "قیمت: ", "Price: ") + $"<code>{market.Candles[^1].Close.ToString("F2", CultureInfo.InvariantCulture)}</code>");
        if (market.Result is { } r)
            sb.AppendLine($"H4: {Trend(r.H4Trend, lang)} | H1: {Trend(r.H1Trend, lang)}");
        var localDay = settings.ToLocal(nowUtc).Date;
        var news = events.Where(e => NewsFilter.IsHighImpactUsd(e) && settings.ToLocal(e.TimeUtc).Date == localDay).ToList();
        sb.AppendLine();
        if (news.Count == 0) sb.AppendLine(L(lang, "📰 امروز خبر مهم دالر نیست.", "📰 No big USD news today."));
        else
        {
            sb.AppendLine(L(lang, "📰 <b>خبرهای مهم امروز</b> (نزدیک خبر سیگنال داده نمی‌شود):", "📰 <b>Big news today</b> (no signals near the news):"));
            foreach (var e in news) sb.AppendLine($"• {settings.Time(e.TimeUtc)} — {Html(e.Title)}");
        }
        if (signals.GetOpen().FirstOrDefault(s => !s.IsDemo) is { } open)
            sb.AppendLine(L(lang, $"\n📈 سیگنال باز: #{open.Id} {Market(open)} — {StatusText(open, "fa")}", $"\n📈 Open signal: #{open.Id} {Market(open)} — {StatusText(open, "en")}"));
        var week = signals.GetRecent(50).Where(s => !s.IsDemo && s.Status == SignalStatus.Closed && s.ClosedUtc > nowUtc.AddDays(-7) && s.ResultR is not null).ToList();
        if (week.Count > 0)
            sb.AppendLine(L(lang, $"🗓 ۷ روز گذشته: {week.Count} سیگنال، جمعاً {week.Sum(s => s.ResultR!.Value).ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture)}R",
                                  $"🗓 Last 7 days: {week.Count} signals, {week.Sum(s => s.ResultR!.Value).ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture)}R in total"));
        sb.Append(L(lang, "\n⏰ ساعات اصلی سیگنال: سشن لندن و نیویورک. موفق باشید!", "\n⏰ Main signal hours: the London and New York sessions. Good luck!"));
        return sb.ToString();
    }

    private static string Trend(Direction? d, string lang) => d switch
    {
        Direction.Bullish => L(lang, "صعودی ▲", "up ▲"),
        Direction.Bearish => L(lang, "نزولی ▼", "down ▼"),
        _ => L(lang, "خنثی", "flat"),
    };

    /// <summary>
    /// Phase 33: who gets the automatic win-back discount: users about to leave (<see cref="UserActivity.Risk"/>) and
    /// trial users whose free signals ran out 3+ days ago. At most once per 30 days per user.
    /// </summary>
    public static bool DiscountDue(Subscriber u, SalesSettings sales, DateTime nowUtc)
    {
        if (sales.WinBackDiscountPct <= 0 || u.Blocked || u.Gone || u.Unlimited || u.DiscountNow(nowUtc) > 0) return false;
        if (u.LastDiscountUtc is { } last && nowUtc - last < TimeSpan.FromDays(30)) return false;
        if (UserActivity.Risk(u, nowUtc) is not null) return true;
        return u.OutOfCreditsUtc is { } o && nowUtc - o >= TimeSpan.FromDays(3) && u.Credits == 0 && !u.IsVip(nowUtc);
    }

    private async Task SendDiscountsAsync(List<Subscriber> users, SalesSettings sales, DateTime nowUtc, CancellationToken ct)
    {
        var given = new List<string>();
        foreach (var u in users.Where(u => !u.PromosOff && DiscountDue(u, sales, nowUtc)))
        {
            using var zoneScope = settings.UseZone(u.TimeZone);
            if (settings.ToLocal(nowUtc).Hour is < 10 or >= 21) continue; // not at night (the user's night)
            var until = nowUtc.AddHours(Math.Clamp(sales.WinBackDiscountHours, 1, 24 * 14));
            subs.Change(u.ChatId, s => { s.DiscountPct = Math.Clamp(sales.WinBackDiscountPct, 1, 90); s.DiscountUntilUtc = until; s.LastDiscountUtc = nowUtc; });
            var pct = Math.Clamp(sales.WinBackDiscountPct, 1, 90);
            var when = $"{settings.Date(until)} {settings.Time(until)}";
            var giftResult = await tg.SendToCheckedAsync(u.ChatId, L(u.Lang,
                    $"🎁 <b>هدیهٔ مخصوص شما: {pct}٪ تخفیف</b> روی همهٔ بسته‌ها، فقط تا {when}.\nدکمهٔ «💎 خرید سیگنال» را بزنید؛ قیمت‌ها خودکار کم شده‌اند.",
                    $"🎁 <b>A gift for you: {pct}% off</b> all packages, only until {when}.\nTap «💎 Buy signals»; the prices are already lower."), ct, Kb(u.Lang), silent: true);
            if (giftResult == TelegramNotifier.SendResult.Ok) given.Add(Html(u.Display));
            else if (giftResult == TelegramNotifier.SendResult.Gone) subs.Change(u.ChatId, s => s.Gone = true);
            await Task.Delay(50, ct);
        }
        if (given.Count > 0)
            await tg.SendToAsync(AdminId, $"🎁 تخفیف خودکار {sales.WinBackDiscountPct}٪ برای {given.Count} کاربر: {string.Join("، ", given.Take(15))}", ct);
    }

    /// <summary>
    /// Phase 35, the Tagesabschluss: today's signals with their result, what is still open, and tomorrow's big USD news.
    /// "Today" is the bot's local day; a signal counts when it was sent or finished today.
    /// </summary>
    public static string DailyCloseText(string lang, IReadOnlyList<Signal> all, IReadOnlyList<NewsEvent> events, BotSettings settings, DateTime nowUtc)
    {
        var dayStart = settings.DayStartUtc(nowUtc);
        var today = all.Where(s => !s.IsDemo && (s.CreatedUtc >= dayStart || s.ClosedUtc >= dayStart)).OrderBy(s => s.Id).ToList();
        var sb = new StringBuilder(L(lang, $"🌙 <b>جمع‌بندی امروز</b> — {settings.Date(nowUtc)}\n", $"🌙 <b>Daily close</b> — {settings.Date(nowUtc)}\n"));
        if (today.Count == 0)
            sb.AppendLine(L(lang, "امروز سیگنالی نبود — ربات فقط ستاپ‌های تمیز را می‌دهد.", "No signal today — the bot only sends clean setups."));
        foreach (var s in today)
        {
            var side = s.Side == Side.Buy ? L(lang, "خرید", "BUY") : L(lang, "فروش", "SELL");
            var result = s.Status switch
            {
                SignalStatus.Closed when s.ResultR is { } r => (r > 0.05 ? "✅ " : r < -0.05 ? "❌ " : "➖ ") + r.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture) + "R",
                SignalStatus.Pending => L(lang, "⏳ منتظر ورود", "⏳ waiting for entry"),
                SignalStatus.Active => L(lang, "📈 باز", "📈 open") + (s.TpHit > 0 ? $" (TP{s.TpHit} ✅)" : ""),
                _ => L(lang, "⚪ فعال نشد", "⚪ not filled"),
            };
            sb.AppendLine($"#{s.Id} {DisplayMarket(s)} {side} — {result}");
        }
        var closed = today.Where(s => s.Status == SignalStatus.Closed && s.ResultR is not null && s.ClosedUtc >= dayStart).ToList();
        if (closed.Count > 0)
            sb.AppendLine(L(lang, $"\n<b>نتیجهٔ امروز: {closed.Sum(s => s.ResultR!.Value).ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R</b> (با ریسک ۱٪ ≈ همین‌قدر ٪ روی حساب)",
                                  $"\n<b>Today: {closed.Sum(s => s.ResultR!.Value).ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R</b> (at 1% risk ≈ the same in % of the account)"));
        var open = all.Where(s => !s.IsDemo && s.IsOpen && !today.Contains(s)).ToList();
        foreach (var s in open)
            sb.AppendLine(L(lang, $"📌 هنوز باز از قبل: #{s.Id} {DisplayMarket(s)}", $"📌 Still open from before: #{s.Id} {DisplayMarket(s)}"));
        var tomorrow = settings.ToLocal(nowUtc).Date.AddDays(1);
        if (tomorrow.DayOfWeek == DayOfWeek.Saturday) tomorrow = tomorrow.AddDays(2);
        var news = events.Where(e => NewsFilter.IsHighImpactUsd(e) && settings.ToLocal(e.TimeUtc).Date == tomorrow).ToList();
        sb.AppendLine();
        if (news.Count == 0) sb.AppendLine(L(lang, "📰 فردا خبر مهم دالر نیست.", "📰 No big USD news next trading day."));
        else
        {
            sb.AppendLine(L(lang, "📰 <b>خبرهای مهم روز معاملاتی بعد</b> (نزدیک آن سیگنال نمی‌آید):", "📰 <b>Big news next trading day</b> (no signals near it):"));
            foreach (var e in news) sb.AppendLine($"• {settings.Time(e.TimeUtc)} — {Html(e.Title)}");
        }
        sb.Append(L(lang, "شب خوش 🌙", "Good night 🌙"));
        return sb.ToString();
    }

    private async Task SendDailyCloseAsync(List<Subscriber> users, SalesSettings sales, IReadOnlyList<NewsEvent> events, DateTime nowUtc, CancellationToken ct)
    {
        if (!sales.DailyClose) return;
        List<Signal>? all = null;
        var texts = new Dictionary<string, string>();
        foreach (var u in users.Where(u => !u.DailyCloseOff && u.HasAccess(nowUtc)))
        {
            using var zoneScope = settings.UseZone(u.TimeZone); // Phase 52: the evening of the user's own day
            var local = settings.ToLocal(nowUtc);
            if (local.Hour < settings.ReportHour || local.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            var today = local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (u.LastCloseFor == today) continue;
            subs.Change(u.ChatId, s => s.LastCloseFor = today);
            all ??= signals.GetAll();
            var key = u.Lang + "|" + settings.Current.Id;
            if (!texts.TryGetValue(key, out var text)) texts[key] = text = DailyCloseText(u.Lang, all, events, settings, nowUtc);
            await tg.SendToAsync(u.ChatId, text, ct, JsonSerializer.Serialize(new
            {
                inline_keyboard = new[] { new[] { new { text = L(u.Lang, "🔕 گزارش شب نمی‌خواهم", "🔕 No evening report"), callback_data = "dc:off" } } },
            }), silent: true);
            await Task.Delay(50, ct);
        }
    }

    /// <summary>Phase 53: the next short lesson for users who joined at least a day ago (daytime in their zone).</summary>
    private async Task SendLessonsAsync(List<Subscriber> users, SalesSettings sales, DateTime nowUtc, CancellationToken ct)
    {
        if (!sales.Lessons) return;
        foreach (var u in users)
        {
            using var zoneScope = settings.UseZone(u.TimeZone);
            if (!Lessons.Due(u, nowUtc, settings.ToLocal(nowUtc))) continue;
            var index = u.LessonsSent;
            subs.Change(u.ChatId, s => { s.LessonsSent = index + 1; s.LastLessonUtc = nowUtc; });
            var markup = index + 1 < Lessons.Count
                ? JsonSerializer.Serialize(new { inline_keyboard = new[] { new[] { new { text = L(u.Lang, "🔕 درس‌های بعدی را نمی‌خواهم", "🔕 No more lessons"), callback_data = "us:lessons" } } } })
                : Kb(u.Lang);
            if (await tg.SendToCheckedAsync(u.ChatId, Lessons.Text(index, u.Lang), ct, markup, silent: true) == TelegramNotifier.SendResult.Gone) subs.Change(u.ChatId, s => s.Gone = true);
            await Task.Delay(50, ct);
        }
    }

    /// <summary>Win-back messages and, on weekday mornings (08:00 bot time or later), the VIP summary. Each at most once.</summary>
    public async Task SendDailyMessagesAsync(DateTime nowUtc, IReadOnlyList<NewsEvent> events, CancellationToken ct)
    {
        await PayLeaderboardAsync(nowUtc, ct);
        var sales = subs.Sales;
        var users = subs.All().Where(u => u.ChatId != AdminId && !u.Blocked && !u.Gone).ToList();
        await SendLessonsAsync(users, sales, nowUtc, ct); // also when everything is free
        await SendWeeklyReportsAsync(users, nowUtc, ct);
        await SendMonthlyReportsAsync(users, nowUtc, ct);
        await SendSessionPingsAsync(users, nowUtc, ct);
        await FlushOutboxAsync(nowUtc, ct);
        await SendOutageNoteAsync(ct);
        await SendGoalNotesAsync(users, nowUtc, ct);
        await CryptoGuardAsync(ct);
        await SendUpdateNoteAsync(nowUtc, ct);
        if (subs.Sales.Loyalty) await SendLoyaltyAsync(users, nowUtc, ct);
        if (!sales.Enabled) return;
        if (sales.WinBack)
        {
            List<Signal>? all = null;
            foreach (var u in users.Where(u => !u.PromosOff && u.OutOfCreditsUtc is not null && u.WinBackSentFor != u.OutOfCreditsUtc))
            {
                all ??= signals.GetAll();
                var text = WinBackText(u, all, nowUtc);
                if (text is null)
                {
                    if (nowUtc - u.OutOfCreditsUtc > TimeSpan.FromDays(3)) subs.Change(u.ChatId, s => s.WinBackSentFor = s.OutOfCreditsUtc); // checked once, nothing good to show
                    continue;
                }
                subs.Change(u.ChatId, s => s.WinBackSentFor = s.OutOfCreditsUtc);
                await tg.SendToAsync(u.ChatId, text, ct, Kb(u.Lang), silent: true);
                await Task.Delay(50, ct);
            }
        }
        await SendDiscountsAsync(users, sales, nowUtc, ct);
        await SendDailyCloseAsync(users, sales, events, nowUtc, ct);
        if (!sales.VipDaily || market.Result is null) return;
        var texts = new Dictionary<string, string>();
        foreach (var u in users.Where(u => u.IsVip(nowUtc) && !u.MorningOff))
        {
            using var zoneScope = settings.UseZone(u.TimeZone); // the morning of the user's own day
            var local = settings.ToLocal(nowUtc);
            if (local.Hour < 8 || local.Hour >= 12 || local.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            var today = local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (u.LastDailyFor == today) continue;
            subs.Change(u.ChatId, s => s.LastDailyFor = today);
            var key = u.Lang + "|" + settings.Current.Id;
            if (!texts.TryGetValue(key, out var text)) texts[key] = text = VipDailyText(u.Lang, events, nowUtc);
            await tg.SendToAsync(u.ChatId, text, ct, Kb(u.Lang), silent: true);
            await Task.Delay(50, ct);
        }
    }

    // ---------------------------------------------------------------- shop

    private async Task SendShopAsync(long chatId, CancellationToken ct)
    {
        var sales = subs.Sales;
        var sub = subs.Get(chatId);
        var lang = sub?.Lang ?? "fa";
        if (!sales.Enabled)
        {
            await ShowAsync(chatId, L(lang, "🎁 فعلاً همهٔ سیگنال‌ها رایگان است؛ خرید لازم نیست.", "🎁 All signals are free for now; no need to buy."), HomeButton(lang), ct);
            return;
        }
        var now = DateTime.UtcNow;
        var pct = sub?.DiscountNow(now) ?? 0;
        var sb = new StringBuilder(L(lang, "💎 <b>خرید سیگنال</b>\n", "💎 <b>Buy signals</b>\n"));
        if (sub is not null) sb.AppendLine(AccessLine(sub));
        if (pct > 0)
            sb.AppendLine(L(lang, $"🎁 <b>{pct}٪ تخفیف شما</b> تا {settings.Date(sub!.DiscountUntilUtc!.Value)} {settings.Time(sub.DiscountUntilUtc.Value)} — قیمت‌های پایین کم شده‌اند.",
                                  $"🎁 <b>Your {pct}% discount</b> until {settings.Date(sub!.DiscountUntilUtc!.Value)} {settings.Time(sub.DiscountUntilUtc.Value)} — the prices below are already lower."));
        sb.AppendLine();
        var rows = new List<object[]>();
        foreach (var p in sales.Packages)
        {
            sb.AppendLine($"• <b>{Html(p.Title)}</b> — {PackageWhat(p, lang)}");
            var row = new List<object>();
            if (p.Stars > 0) row.Add(new { text = $"⭐ {p.StarsWith(pct)} Stars{(pct > 0 ? $" (-{pct}%)" : "")}", callback_data = $"buy:stars:{p.Id}" });
            if (p.CryptoUsd > 0 && sales.CryptoWallet.Length > 0)
                row.Add(new { text = $"💲 {p.UsdWith(pct).ToString("0.##", CultureInfo.InvariantCulture)} USDT", callback_data = $"buy:crypto:{p.Id}" });
            if (row.Count > 0) rows.Add(row.ToArray());
        }
        if (sales.Packages.Any(p => p.Stars > 0))
            rows.Add([new { text = L(lang, "🎁 خرید هدیه برای دوست", "🎁 Buy as a gift for a friend"), callback_data = "buy:giftmenu:x" }]);
        sb.AppendLine(L(lang, "\n⭐ Stars را مستقیم در تلگرام می‌خرید (کارت بانکی، Apple Pay، Google Pay).", "\n⭐ Stars are bought inside Telegram (card, Apple Pay, Google Pay)."));
        if (sales.CryptoWallet.Length > 0)
            sb.AppendLine(L(lang, $"💲 کریپتو: {Html(sales.CryptoNetwork)}، بعد از تأیید مدیر فعال می‌شود.", $"💲 Crypto: {Html(sales.CryptoNetwork)}, active after the admin checks it."));
        sb.AppendLine();
        sb.Append(Disclaimer(lang));
        await ShowAsync(chatId, sb.ToString(), WithBack(JsonSerializer.Serialize(new { inline_keyboard = rows }), lang), ct);
    }

    /// <summary>Phase 73: pay for someone else — after paying, the buyer gets a one-time link for the friend.</summary>
    private async Task SendGiftShopAsync(long chatId, CancellationToken ct)
    {
        var lang = Lang(chatId);
        var rows = subs.Sales.Packages.Where(p => p.Stars > 0)
            .Select(p => new object[] { new { text = $"🎁 {p.Title} — ⭐ {p.Stars}", callback_data = $"buy:gift:{p.Id}" } }).ToList();
        await ShowAsync(chatId, L(lang,
            "🎁 <b>هدیه به دوست</b>\n\nیک بسته را انتخاب کنید و با Stars بپردازید. بعد یک <b>لینک یک‌بار مصرف</b> می‌گیرید که برای دوستتان می‌فرستید؛ با باز کردن آن، بسته برای او فعال می‌شود (۹۰ روز اعتبار).",
            "🎁 <b>Gift for a friend</b>\n\nPick a package and pay with Stars. You then get a <b>one-time link</b> to send to your friend; opening it activates the package for them (valid 90 days)."),
            WithBack(JsonSerializer.Serialize(new { inline_keyboard = rows }), lang, "m:buy"), ct);
    }

    private async Task OnGiftPaidAsync(long chatId, string payload, int stars, string charge, CancellationToken ct)
    {
        var pkg = subs.Sales.Packages.FirstOrDefault(p => p.Id == payload[5..]);
        var (signalsAdd, days) = pkg is not null ? (pkg.Signals, pkg.Days) : (Math.Max(1, stars / 25), 0);
        var now = DateTime.UtcNow;
        var code = "GIFT" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(4));
        var sales = subs.Sales;
        sales.Promos.Add(new PromoCode { Code = code, Signals = signalsAdd, Days = days, MaxUses = 1, ExpiresUtc = now.AddDays(90) });
        if (subs.UpdateSales(sales) is { } error) log.LogWarning("Could not save the gift code: {Error}", error);
        var sub = subs.Change(chatId, s => s.StarsPaid += stars);
        subs.AddPayment(new Payment
        {
            ChatId = chatId, Method = "stars", PackageId = "gift:" + (pkg?.Id ?? "?"), Stars = stars, Reference = charge, Status = "paid", CreatedUtc = now, Note = "gift " + code,
        });
        log.LogInformation("Gift bought: {Stars} Stars from {Chat}, code {Code}", stars, chatId, code);
        var lang = sub?.Lang ?? "fa";
        var what = days > 0 ? L(lang, $"{days} روز VIP", $"{days} VIP days") + (signalsAdd > 0 ? L(lang, $" + {signalsAdd} سیگنال", $" + {signalsAdd} signals") : "")
                            : L(lang, $"{signalsAdd} سیگنال", $"{signalsAdd} signals");
        var bot = await BotUsernameAsync(ct);
        var link = bot is null ? null : $"https://t.me/{bot}?start=gift_{code}";
        await tg.SendToAsync(chatId, L(lang, $"🎁 <b>هدیهٔ شما آماده است: {what}</b>\n\nاین لینک را برای دوستتان بفرستید (یک‌بار مصرف، ۹۰ روز اعتبار):\n",
                                             $"🎁 <b>Your gift is ready: {what}</b>\n\nSend this link to your friend (one use, valid 90 days):\n")
            + (link ?? "") + L(lang, $"\n\nیا دوستتان در ربات بنویسد: <code>/promo {code}</code>", $"\n\nOr your friend types in the bot: <code>/promo {code}</code>"), ct,
            link is null ? HomeButton(lang) : WithBack(JsonSerializer.Serialize(new
            {
                inline_keyboard = new[] { new[] { new { text = L(lang, "📤 فرستادن برای دوست", "📤 Send to a friend"),
                    url = $"https://t.me/share/url?url={Uri.EscapeDataString(link)}&text={Uri.EscapeDataString(L(lang, "🎁 هدیهٔ سیگنال طلا برای تو", "🎁 A gold signals gift for you"))}" } } },
            }), lang));
        await tg.SendToAsync(AdminId, $"🎁 فروش هدیه با Stars: {Html(sub?.Display ?? chatId.ToString(CultureInfo.InvariantCulture))} — {Html(pkg?.Title ?? payload)} — ⭐ {stars}\n" +
                                      $"کد: <code>{code}</code>\nبازپرداخت: <code>/refund {Html(charge)}</code>", ct);
        await RewardReferralAsync(chatId, ct);
    }

    /// <summary>The friend opened the gift link: tell the buyer.</summary>
    private async Task ThankGiftBuyerAsync(string code, Subscriber friend, CancellationToken ct)
    {
        var pay = subs.Payments().FirstOrDefault(p => p.Note == "gift " + code);
        if (pay is null || pay.ChatId == friend.ChatId) return;
        await tg.SendToAsync(pay.ChatId, L(Lang(pay.ChatId), $"🎁 هدیهٔ شما فعال شد ({Html(friend.Name.Length > 0 ? friend.Name : "دوست شما")}). ممنون!",
            $"🎁 Your gift was activated ({Html(friend.Name.Length > 0 ? friend.Name : "your friend")}). Thank you!"), ct);
    }

    private static string PackageWhat(SalesPackage p, string lang = "fa") => p.Days > 0
        ? L(lang, $"{p.Days} روز سیگنال نامحدود", $"{p.Days} days of unlimited signals") + (p.Signals > 0 ? L(lang, $" + {p.Signals} سیگنال", $" + {p.Signals} signals") : "")
        : L(lang, $"{p.Signals} سیگنال", $"{p.Signals} signals");

    /// <summary>Taps on buy and admin buttons. Returns the short note for answerCallbackQuery, or null if not ours.</summary>
    public async Task<string?> HandleCallbackAsync(long fromId, string data, CancellationToken ct, long messageId = 0)
    {
        var parts = data.Split(':');
        var lang = Lang(fromId);
        using var zoneScope = settings.UseZone(subs.Get(fromId)?.TimeZone);
        _edit.Value = messageId > 0 ? new EditTarget { ChatId = fromId, MessageId = messageId } : null;
        if (parts.Length == 2 && parts[0] == "m") return await MenuTapAsync(fromId, parts[1], ct);
        if (parts.Length == 2 && parts[0] == "ai") return await AiTapAsync(fromId, parts[1], ct);
        if (parts.Length == 3 && parts[0] == "rt" && long.TryParse(parts[2], out var rateId))
        {
            if (signals.Get(rateId) is not { Status: SignalStatus.Closed } rated || !rated.SentTo.Contains(fromId)) return L(lang, "این سیگنال پیدا نشد", "Signal not found");
            rated.Ratings[fromId] = parts[1] == "u";
            signals.Update(rated);
            return parts[1] == "u" ? L(lang, "👍 ممنون از نظرتان!", "👍 Thanks for your vote!") : L(lang, "👎 ممنون؛ نظر شما به مدیر می‌رسد.", "👎 Thanks; your vote reaches the admin.");
        }
        if (parts.Length == 3 && parts[0] == "ai" && parts[1] == "q" && int.TryParse(parts[2], out var qi) && qi >= 0 && qi < MemberTools.QuickQuestions.Length
            && subs.Get(fromId) is { } asker)
        {
            if (!ai.Enabled) return L(lang, "AI خاموش است", "The AI is off");
            if (ai.Left(fromId, AiLimit(asker)) <= 0) return L(lang, "سوال‌های امروز تمام شد (VIP بیشتر دارد)", "No questions left today (VIP gets more)");
            _edit.Value = null;
            var question = L(lang, MemberTools.QuickQuestions[qi].Fa, MemberTools.QuickQuestions[qi].En);
            await tg.SendToAsync(fromId, "❓ " + Html(question), ct);
            _ = Task.Run(async () =>
            {
                try { await AiAnswerAsync(asker, question, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "AI quick question failed"); }
            }, ct);
            return L(lang, "🧠 در حال فکر…", "🧠 Thinking…");
        }
        if (parts.Length == 3 && parts[0] == "ai" && parts[1] == "why" && long.TryParse(parts[2], out var whyId)) return AiWhy(fromId, whyId, ct);
        if (parts.Length == 3 && parts[0] == "buy" && parts[1] == "giftmenu") { await SendGiftShopAsync(fromId, ct); return ""; }
        if (parts.Length == 3 && parts[0] == "uj" && long.TryParse(parts[2], out var journalId)) return JournalTap(fromId, journalId, parts[1] == "t", lang);
        if (parts.Length == 3 && parts[0] == "buy")
        {
            var pkg = subs.Sales.Packages.FirstOrDefault(p => p.Id == parts[2]);
            if (pkg is null) return L(lang, "این بسته دیگر نیست", "This package no longer exists");
            if (parts[1] == "stars") return await SendInvoiceAsync(fromId, pkg, lang, ct) ? "" : L(lang, "خطا، دوباره امتحان کنید", "Error, please try again");
            if (parts[1] == "gift") return await SendInvoiceAsync(fromId, pkg, lang, ct, gift: true) ? "" : L(lang, "خطا، دوباره امتحان کنید", "Error, please try again");
            if (parts[1] == "crypto") { await StartCryptoAsync(fromId, pkg, lang, ct); return ""; }
        }
        if (parts.Length >= 2 && parts[0] == "us") return await SettingsCallbackAsync(fromId, string.Join(':', parts[1..]), ct);
        if (parts.Length == 3 && parts[0] == "sp" && parts[1] == "u") return await SupportCallbackAsync(fromId, parts, lang, ct);
        if (parts.Length == 2 && parts[0] == "dc")
        {
            var off = parts[1] == "off";
            subs.Change(fromId, s => s.DailyCloseOff = off);
            await tg.SendToAsync(fromId, off
                ? L(lang, "🔕 گزارش شب خاموش شد.", "🔕 The evening report is off.")
                : L(lang, "🔔 گزارش شب روشن شد.", "🔔 The evening report is on."), ct,
                JsonSerializer.Serialize(new { inline_keyboard = new[] { new[] { new { text = off ? L(lang, "🔔 دوباره روشن", "🔔 Turn on again") : L(lang, "🔕 خاموش", "🔕 Turn off"), callback_data = off ? "dc:on" : "dc:off" } } } }));
            return "";
        }
        if (parts.Length == 3 && parts[0] == "pay" && fromId == AdminId)
            return await DecideCryptoAsync(parts[2], parts[1] == "ok", ct);
        return null;
    }

    private async Task<bool> SendInvoiceAsync(long chatId, SalesPackage p, string lang, CancellationToken ct, bool gift = false)
    {
        var title = (gift ? "🎁 " : "") + p.Title;
        if (title.Length > 32) title = title[..32];
        var result = await tg.CallAsync("sendInvoice", new Dictionary<string, object?>
        {
            ["chat_id"] = chatId,
            ["title"] = title,
            ["description"] = gift
                ? L(lang, $"هدیه: سیگنال طلا XAUUSD — {PackageWhat(p, lang)}. بعد از پرداخت یک لینک برای دوستتان می‌گیرید.", $"Gift: gold XAUUSD signals — {PackageWhat(p, lang)}. After paying you get a link for your friend.")
                : L(lang, $"سیگنال طلا XAUUSD — {PackageWhat(p, lang)}. مشورهٔ مالی نیست.", $"Gold XAUUSD signals — {PackageWhat(p, lang)}. Not financial advice."),
            ["payload"] = (gift ? "gift:" : "pkg:") + p.Id,
            ["currency"] = "XTR",
            ["prices"] = new[] { new { label = title, amount = gift ? p.Stars : p.StarsWith(subs.Get(chatId)?.DiscountNow(DateTime.UtcNow) ?? 0) } },
        }, ct);
        return result is not null;
    }

    /// <summary>Telegram asks before taking the Stars: say yes only if the package still exists at that price.</summary>
    public async Task HandlePreCheckoutAsync(JsonElement q, CancellationToken ct)
    {
        var payload = Str(q, "invoice_payload");
        var amount = q.TryGetProperty("total_amount", out var a) ? a.GetInt32() : 0;
        var gift = payload.StartsWith("gift:"); // Phase 73: full price, no discount
        var pkg = payload.StartsWith("pkg:") ? subs.Sales.Packages.FirstOrDefault(p => p.Id == payload[4..])
                : gift ? subs.Sales.Packages.FirstOrDefault(p => p.Id == payload[5..]) : null;
        var payer = q.TryGetProperty("from", out var from) && from.TryGetProperty("id", out var id) ? subs.Get(id.GetInt64()) : null;
        // The discounted price is still accepted for 1 hour after the discount ended (the invoice was sent before).
        var discounted = payer is { DiscountPct: > 0 } && payer.DiscountUntilUtc > DateTime.UtcNow.AddHours(-1) && pkg?.StarsWith(payer.DiscountPct) == amount;
        var ok = pkg is not null && (pkg.Stars == amount || (!gift && discounted)) && Str(q, "currency") == "XTR";
        var lang = payer?.Lang ?? "fa";
        await tg.CallAsync("answerPreCheckoutQuery", new Dictionary<string, object?>
        {
            ["pre_checkout_query_id"] = Str(q, "id"),
            ["ok"] = ok,
            ["error_message"] = ok ? null : L(lang, "این بسته تغییر کرده. لطفاً دوباره /buy را بزنید.", "This package has changed. Please use /buy again."),
        }, ct);
    }

    private async Task OnStarsPaidAsync(long chatId, JsonElement paid, CancellationToken ct)
    {
        var payload = Str(paid, "invoice_payload");
        var stars = paid.TryGetProperty("total_amount", out var a) ? a.GetInt32() : 0;
        var charge = Str(paid, "telegram_payment_charge_id");
        if (payload.StartsWith("gift:")) { await OnGiftPaidAsync(chatId, payload, stars, charge, ct); return; }
        var pkg = payload.StartsWith("pkg:") ? subs.Sales.Packages.FirstOrDefault(p => p.Id == payload[4..]) : null;
        // The package could in theory be deleted between paying and here: still give what was paid for, as 1 signal per 25 Stars.
        var (signalsAdd, days) = pkg is not null ? (pkg.Signals, pkg.Days) : (Math.Max(1, stars / 25), 0);
        var now = DateTime.UtcNow;
        var sub = subs.Change(chatId, s =>
        {
            SubscriberStore.Apply(s, signalsAdd, days, now);
            s.StarsPaid += stars;
            if (pkg is not null && stars < pkg.Stars) { s.DiscountPct = 0; s.DiscountUntilUtc = null; } // the discount is used once
        });
        subs.AddPayment(new Payment
        {
            ChatId = chatId, Method = "stars", PackageId = pkg?.Id ?? payload, Stars = stars, Reference = charge, Status = "paid", CreatedUtc = now,
        });
        log.LogInformation("Stars payment: {Stars} from {Chat} for {Package}", stars, chatId, pkg?.Id);
        var lang = sub?.Lang ?? "fa";
        await tg.SendToAsync(chatId, L(lang, "✅ <b>پرداخت موفق بود. ممنون!</b>\n", "✅ <b>Payment received. Thank you!</b>\n") + (sub is null ? "" : AccessLine(sub)), ct, Kb(lang));
        await tg.SendToAsync(AdminId, $"💰 فروش با Stars: {Html(sub?.Display ?? chatId.ToString(CultureInfo.InvariantCulture))} — {Html(pkg?.Title ?? payload)} — ⭐ {stars}\n" +
                                      $"بازپرداخت: <code>/refund {Html(charge)}</code>", ct);
        await RewardReferralAsync(chatId, ct);
    }

    private async Task StartCryptoAsync(long chatId, SalesPackage p, string lang, CancellationToken ct)
    {
        var sales = subs.Sales;
        if (sales.CryptoWallet.Length == 0) return;
        var pay = subs.AddPayment(new Payment
        {
            ChatId = chatId, Method = "crypto", PackageId = p.Id, Usd = p.UsdWith(subs.Get(chatId)?.DiscountNow(DateTime.UtcNow) ?? 0),
            Status = "waiting_tx", CreatedUtc = DateTime.UtcNow,
        });
        lock (_lock) _awaitingTx[chatId] = pay.Id;
        var amount = pay.Usd.ToString("0.##", CultureInfo.InvariantCulture);
        await tg.SendToAsync(chatId, L(lang,
            $"💲 <b>پرداخت با کریپتو — {Html(p.Title)}</b>\n\nمبلغ: <b>{amount} USDT</b>\nشبکه: <b>{Html(sales.CryptoNetwork)}</b>\nآدرس:\n<code>{Html(sales.CryptoWallet)}</code>\n\n" +
            "⚠️ فقط روی همین شبکه بفرستید؛ شبکهٔ اشتباه = پول گم می‌شود.\n" +
            "بعد از فرستادن، <b>شناسهٔ تراکنش (TX hash)</b> را همین‌جا بفرستید. بعد از تأیید مدیر فعال می‌شود.\n" +
            $"(اگر بعداً فرستادید: <code>/tx {pay.Id} شناسه</code>)",
            $"💲 <b>Pay with crypto — {Html(p.Title)}</b>\n\nAmount: <b>{amount} USDT</b>\nNetwork: <b>{Html(sales.CryptoNetwork)}</b>\nAddress:\n<code>{Html(sales.CryptoWallet)}</code>\n\n" +
            "⚠️ Send only on this network; the wrong network = lost money.\n" +
            "After sending, send the <b>transaction ID (TX hash)</b> here. It becomes active after the admin checks it.\n" +
            $"(If you send it later: <code>/tx {pay.Id} TXHASH</code>)"), ct,
            JsonSerializer.Serialize(new { force_reply = true, input_field_placeholder = "TX hash" }));
    }

    private string TxCommand(long chatId, string text, string lang)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3) return L(lang, "بنویسید: <code>/tx شمارهٔ_پرداخت شناسهٔ_تراکنش</code>", "Write: <code>/tx PAYMENT_ID TX_HASH</code>");
        _ = OnCryptoTxAsync(chatId, parts[1], parts[2], CancellationToken.None);
        return L(lang, "⏳ دریافت شد؛ بعد از بررسی مدیر خبر می‌دهیم.", "⏳ Received; we will tell you after the admin checks it.");
    }

    private async Task OnCryptoTxAsync(long chatId, string paymentId, string tx, CancellationToken ct)
    {
        tx = tx.Trim();
        var lang = Lang(chatId);
        if (subs.Payments().Any(p => p.Reference == tx && p.Status is "pending" or "paid"))
        {
            await tg.SendToAsync(chatId, L(lang, "❌ این شناسهٔ تراکنش قبلاً ثبت شده.", "❌ This transaction ID was already used."), ct, Kb(lang));
            return;
        }
        var pay = subs.ChangePayment(paymentId, p =>
        {
            if (p.ChatId != chatId || p.Status != "waiting_tx") return;
            p.Reference = tx.Length > 120 ? tx[..120] : tx;
            p.Status = "pending";
        });
        if (pay is null || pay.Status != "pending" || pay.ChatId != chatId)
        {
            await tg.SendToAsync(chatId, L(lang, "❌ این پرداخت پیدا نشد. دوباره /buy را بزنید.", "❌ Payment not found. Please use /buy again."), ct, Kb(lang));
            return;
        }
        var sales = subs.Sales;
        if (sales.CryptoAutoCheck && TronVerifier.IsTron(sales.CryptoNetwork) && TronVerifier.LooksLikeTxId(pay.Reference ?? ""))
        {
            await tg.SendToAsync(chatId, L(lang, "🔎 <b>شناسهٔ تراکنش دریافت شد.</b> ربات آن را روی بلاکچین چک می‌کند (تا چند دقیقه)...",
                                                 "🔎 <b>Transaction ID received.</b> The bot is checking it on the blockchain (up to a few minutes)..."), ct, Kb(lang));
            _ = Task.Run(() => AutoCheckCryptoAsync(pay, sales.CryptoWallet, CancellationToken.None));
            return;
        }
        await tg.SendToAsync(chatId, L(lang, "⏳ <b>شناسهٔ تراکنش دریافت شد.</b> مدیر آن را بررسی می‌کند و بعد از تأیید، بسته فعال می‌شود.",
                                             "⏳ <b>Transaction ID received.</b> The admin will check it and then activate your package."), ct, Kb(lang));
        await NotifyAdminPendingAsync(pay, ct);
    }

    /// <summary>
    /// Phase 31: looks the TX up on TronGrid now and again after 1, 3 and 6 minutes (a fresh transfer needs ~1 minute to be
    /// confirmed). A correct transfer is approved at once; anything else goes to the admin with the reason.
    /// </summary>
    private async Task AutoCheckCryptoAsync(Payment pay, string wallet, CancellationToken ct)
    {
        var result = TronResult.Unavailable;
        try
        {
            foreach (var wait in new[] { 0, 60, 120, 180 })
            {
                if (wait > 0) await Task.Delay(TimeSpan.FromSeconds(wait), ct);
                result = await tron.CheckAsync(pay.Reference!, wallet, pay.Usd, pay.CreatedUtc, ct);
                if (result is TronResult.Ok or TronResult.WrongWallet or TronResult.TooLittle or TronResult.TooOld) break;
            }
            if (result == TronResult.Ok)
            {
                await DecideCryptoAsync(pay.Id, true, ct);
                var sub = subs.Get(pay.ChatId);
                await tg.SendToAsync(AdminId, $"🤖💲 پرداخت کریپتو خودکار تأیید شد: {Html(sub?.Display ?? pay.ChatId.ToString(CultureInfo.InvariantCulture))} — " +
                                              $"{pay.Usd.ToString("0.##", CultureInfo.InvariantCulture)} USDT\nTX: <code>{Html(pay.Reference ?? "")}</code>", ct);
                return;
            }
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Automatic crypto check failed for {Payment}", pay.Id);
        }
        var why = result switch
        {
            TronResult.WrongWallet => "به کیف پول دیگری رفته",
            TronResult.TooLittle => "مبلغ کمتر از قیمت بسته است",
            TronResult.TooOld => "تراکنش قدیمی‌تر از این خرید است",
            TronResult.NotFound => "روی بلاکچین پیدا نشد (هنوز تأیید نشده یا شناسه اشتباه)",
            _ => "TronGrid در دسترس نبود",
        };
        subs.ChangePayment(pay.Id, p => p.Note = "auto: " + why);
        var lang = Lang(pay.ChatId);
        await tg.SendToAsync(pay.ChatId, L(lang, "⏳ چک خودکار کامل نشد؛ مدیر خودش بررسی می‌کند و بعد از تأیید، بسته فعال می‌شود.",
                                                 "⏳ The automatic check could not finish; the admin will check it and then activate your package."), ct, Kb(lang));
        await NotifyAdminPendingAsync(pay, ct, why);
    }

    private async Task NotifyAdminPendingAsync(Payment pay, CancellationToken ct, string? autoNote = null)
    {
        var sub = subs.Get(pay.ChatId);
        var pkg = subs.Sales.Packages.FirstOrDefault(p => p.Id == pay.PackageId);
        await tg.SendToAsync(AdminId,
            $"💲 <b>پرداخت کریپتو برای بررسی</b>\nاز: {Html(sub?.Display ?? "?")} (<code>{pay.ChatId}</code>)\n" +
            $"بسته: {Html(pkg?.Title ?? pay.PackageId)} — {pay.Usd.ToString("0.##", CultureInfo.InvariantCulture)} USDT\n" +
            $"TX: <code>{Html(pay.Reference ?? "")}</code>\n\n" +
            (autoNote is null ? "" : $"🤖 چک خودکار: {Html(autoNote)}\n") +
            "در کیف پول یا در Tronscan / Etherscan چک کنید که مبلغ درست رسیده، بعد تأیید کنید.", ct,
            JsonSerializer.Serialize(new
            {
                inline_keyboard = new[]
                {
                    new[]
                    {
                        new { text = "✅ تأیید", callback_data = $"pay:ok:{pay.Id}" },
                        new { text = "❌ رد", callback_data = $"pay:no:{pay.Id}" },
                    },
                },
            }));
    }

    /// <summary>The admin approves or rejects a crypto payment (Telegram button or web page).</summary>
    public async Task<string> DecideCryptoAsync(string paymentId, bool approve, CancellationToken ct)
    {
        var before = subs.Payments().FirstOrDefault(p => p.Id == paymentId);
        if (before is null) return "پرداخت پیدا نشد";
        if (before.Status != "pending") return "قبلاً بررسی شده: " + before.Status;
        var pay = subs.ChangePayment(paymentId, p => p.Status = approve ? "paid" : "rejected")!;
        var pkg = subs.Sales.Packages.FirstOrDefault(p => p.Id == pay.PackageId);
        var lang = Lang(pay.ChatId);
        if (approve)
        {
            var now = DateTime.UtcNow;
            var sub = subs.Change(pay.ChatId, s =>
            {
                SubscriberStore.Apply(s, pkg?.Signals ?? 0, pkg?.Days ?? 0, now);
                s.UsdPaid += pay.Usd;
                if (pkg is not null && pay.Usd < pkg.CryptoUsd) { s.DiscountPct = 0; s.DiscountUntilUtc = null; }
            });
            await tg.SendToAsync(pay.ChatId, L(lang, "✅ <b>پرداخت شما تأیید شد. ممنون!</b>\n", "✅ <b>Your payment is confirmed. Thank you!</b>\n") + (sub is null ? "" : AccessLine(sub)), ct, Kb(lang));
            await RewardReferralAsync(pay.ChatId, ct);
            return "✅ تأیید شد";
        }
        await tg.SendToAsync(pay.ChatId, L(lang, "❌ پرداخت کریپتوی شما تأیید نشد (مبلغ یا تراکنش پیدا نشد). برای سوال: /paysupport",
                                                 "❌ Your crypto payment was not confirmed (amount or transaction not found). Questions: /paysupport"), ct, Kb(lang));
        return "❌ رد شد";
    }

    // ---------------------------------------------------------------- sending signals

    /// <summary>
    /// Sends a new signal to every user with access, in their language and with their own lot size, and takes one
    /// signal from their balance (VIP and unlimited users pay nothing). Users without signals left get a short notice,
    /// at most every 12 hours. Returns the chat IDs that received it. Demo signals are never sent to users.
    /// </summary>
    public async Task<List<long>> BroadcastSignalAsync(Signal signal, byte[] png, CancellationToken ct)
    {
        var sent = new List<long>();
        if (signal.IsDemo) return sent;
        var all = signals.GetAll(); // for the prop-firm checks
        var sales = subs.Sales;
        var retry = new List<(long ChatId, string Text, string Buttons, bool Free)>(); // Phase 148
        foreach (var user in subs.All().Where(u => u.ChatId != AdminId && !u.Blocked && !u.Gone && !(u.CryptoOff && IsCrypto(signal))))
        {
            var now = DateTime.UtcNow;
            var lang = user.Lang;
            using var zoneScope = settings.UseZone(user.TimeZone);
            var expires = signal.ExpiresUtc is { } exp ? $"{settings.Time(exp)} ({settings.Label})" : null;
            // Phase 60: 2 losses today → no more signals today (nothing taken from the balance).
            if (MemberTools.StoppedToday(all, user, settings.DayStartUtc(now)))
            {
                var day = settings.ToLocal(now).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (user.LossStopNoticeFor != day)
                {
                    subs.Change(user.ChatId, s => s.LossStopNoticeFor = day);
                    await tg.SendToAsync(user.ChatId, L(lang,
                        $"🛑 سیگنال جدید {DisplayMarket(signal)} آمد، ولی امروز {MemberTools.LossStopAfter} باخت داشتید و «توقف روزانه» روشن است؛ امروز سیگنال دیگری نمی‌گیرید و از اعتبارتان چیزی کم نمی‌شود. فردا ادامه می‌دهیم. (خاموش کردن: ⚙️)",
                        $"🛑 A new {DisplayMarket(signal)} signal came, but you had {MemberTools.LossStopAfter} losses today and the daily stop is on; no more signals today and nothing is taken from your balance. We continue tomorrow. (Turn off: ⚙️)"),
                        ct, Kb(lang), silent: true);
                }
                continue;
            }
            // Phases 84–86: the user's own filters (strength, news time, daily maximum). Nothing is taken from the balance.
            if (MemberTools.FilteredOut(user, signal, all, news.Events, now, settings.DayStartUtc(now)) is not null) continue;
            var free = !sales.Enabled || user.IsVip(now);
            if (!free && user.Credits <= 0)
            {
                if (user.LastNoCreditNoticeUtc is null || now - user.LastNoCreditNoticeUtc > TimeSpan.FromHours(12))
                {
                    subs.Change(user.ChatId, s => s.LastNoCreditNoticeUtc = now);
                    await tg.SendToAsync(user.ChatId, L(lang,
                        $"🔔 <b>سیگنال جدید {DisplayMarket(signal)} ({(signal.Side == Side.Buy ? "خرید" : "فروش")}) همین حالا برای اعضا فرستاده شد.</b>\nسیگنال شما تمام شده. برای گرفتن سیگنال‌های بعدی: /buy",
                        $"🔔 <b>A new {DisplayMarket(signal)} signal ({(signal.Side == Side.Buy ? "buy" : "sell")}) was just sent to members.</b>\nYou have no signals left. To get the next ones: /buy"), ct, Kb(lang));
                }
                continue;
            }
            // Take the signal first, give it back if Telegram cannot deliver.
            var after = subs.Change(user.ChatId, s =>
            {
                if (!free) s.Credits--;
                if (!free && s.Credits == 0) s.OutOfCreditsUtc = now; // for the win-back message
                s.SignalsReceived++;
            })!;
            if (png.Length > 0 && !user.PhotoOff) await tg.SendPhotoToChatAsync(user.ChatId, png, $"{DisplayMarket(signal)} {(signal.Side == Side.Buy ? "BUY" : "SELL")} #{signal.Id}", ct, silent: true);
            var note = (free || !sales.PayOnlyOnTp ? "" : L(lang, "\n\n💡 این سیگنال فقط وقتی حساب می‌شود که به TP1 برسد؛ وگرنه به حسابتان برمی‌گردد.",
                                                                 "\n\n💡 This signal only counts if it reaches TP1; otherwise you get it back.")) + (free ? "" : after.Credits switch
            {
                0 => L(lang, "\n\n📭 این آخرین سیگنال شما بود. برای ادامه: /buy", "\n\n📭 This was your last signal. To continue: /buy"),
                <= 2 => L(lang, $"\n\n📦 {after.Credits} سیگنال دیگر دارید. /buy", $"\n\n📦 You have {after.Credits} signals left. /buy"),
                _ => "",
            });
            // Prop mode: lower risk, or "skip this one" when it could break the daily / max loss limit.
            var prop = user.Prop is { } rules
                ? PropGuard.Check(rules, user.RiskPercent, all.Where(s => s.Id != signal.Id && s.SentTo.Contains(user.ChatId)), now)
                : null;
            var (lots, risk) = PersonalLots(user, signal, prop?.RiskPct);
            var propNote = prop is null ? ""
                : prop.Ok ? L(lang, $"\n🏦 پراپ ({Html(user.Prop!.Firm)}): ریسک {prop.RiskPct:0.##}٪", $"\n🏦 Prop ({Html(user.Prop!.Firm)}): risk {prop.RiskPct:0.##}%")
                : "\n\n⛔ 🏦 <b>" + PropBot.Reason(prop.Reason, lang) + "</b>";
            var signalText = NewSignal(signal, lang, lots, risk, expires) + (IsCrypto(signal) ? MemberTools.NewMarketNote(lang) : "") + propNote + note;
            var signalButtons = MemberTools.JournalButtons(signal.Id, lang, ai.Enabled, MemberTools.CopyText(signal));
            var delivery = await tg.SendToCheckedAsync(user.ChatId, signalText, ct, signalButtons);
            if (delivery == TelegramNotifier.SendResult.Ok)
            {
                sent.Add(user.ChatId);
                if (!free) signal.PaidBy.Add(user.ChatId); // given back if the limit order never fills
            }
            else if (delivery == TelegramNotifier.SendResult.Gone)
            {
                subs.Change(user.ChatId, s => { if (!free) s.Credits++; s.SignalsReceived--; s.Gone = true; });
                log.LogInformation("Signal not delivered to {Chat}: the member blocked the bot", user.ChatId);
            }
            else retry.Add((user.ChatId, signalText, signalButtons, free)); // Phase 148: the internet dropped; try again below
            await Task.Delay(50, ct); // stay far below Telegram's 30 messages a second
        }
        // Phase 148: a dropped connection is tried again after 20 s and 60 s; the signal is given back only if it never arrives.
        foreach (var wait in MemberTools.SignalRetryWaits)
        {
            if (retry.Count == 0) break;
            await Task.Delay(wait, ct);
            var still = new List<(long ChatId, string Text, string Buttons, bool Free)>();
            foreach (var r in retry)
            {
                if (await tg.SendToCheckedAsync(r.ChatId, r.Text, ct, r.Buttons) == TelegramNotifier.SendResult.Ok)
                {
                    sent.Add(r.ChatId);
                    if (!r.Free) signal.PaidBy.Add(r.ChatId);
                }
                else still.Add(r);
                await Task.Delay(50, ct);
            }
            retry = still;
        }
        foreach (var r in retry) subs.Change(r.ChatId, s => { if (!r.Free) s.Credits++; s.SignalsReceived--; });
        if (retry.Count > 0) // Phase 149
        {
            log.LogWarning("Signal #{Id} could not reach {Count} members (internet)", signal.Id, retry.Count);
            await tg.SendToAsync(AdminId, MemberTools.UndeliveredNote(signal.Id, retry.Count), ct);
        }
        return sent;
    }

    /// <summary>
    /// TP/SL/cancel updates (with what to do now) go to everyone who received the signal, in their language.
    /// When a limit signal expires or is cancelled before it fills, the users who paid for it get the signal back.
    /// Returns true when the signal changed (refund recorded) and must be saved.
    /// </summary>
    public async Task<bool> BroadcastUpdateAsync(Signal signal, SignalStatus oldStatus, int oldTpHit, CancellationToken ct)
    {
        HashSet<long> refunded = [];
        var failedUpdates = new List<(long ChatId, string Text, string? Markup)>();
        if (signal.RefundDue && subs.Sales.RefundUntriggered)
        {
            refunded = [.. subs.RefundCredits(signal.PaidBy)];
            signal.CreditsRefunded = true;
            log.LogInformation("Signal #{Id} never filled: {Count} paid signals given back", signal.Id, refunded.Count);
        }
        else if (signal.NoTpRefundDue && subs.Sales.PayOnlyOnTp)
        {
            refunded = [.. subs.RefundCredits(signal.PaidBy)];
            signal.CreditsRefunded = true;
            log.LogInformation("Signal #{Id} ended without TP1: {Count} paid signals given back", signal.Id, refunded.Count);
        }
        List<Signal>? others = null;
        var botName = signal.Status == SignalStatus.Closed && signal.ResultR > 0.5 ? await BotUsernameAsync(ct) : null;
        foreach (var chatId in signal.SentTo.Distinct())
        {
            var lang = Lang(chatId);
            if (Change(oldStatus, oldTpHit, signal, lang) is not { } text) continue;
            var extra = "";
            if (subs.Get(chatId) is { } member)
            {
                using var zoneScope = settings.UseZone(member.TimeZone);
                var skipped = member.Journal.TryGetValue(signal.Id, out var took) && !took;
                // Phase 59: how many of the user's own lots to close at TP1 / TP2.
                if (!skipped && signal.Status != SignalStatus.Closed && IsCrypto(signal))
                {
                    if (oldTpHit < 1 && signal.TpHit >= 1) extra += MemberTools.CryptoCloseAdvice(signal, PersonalLots(member, signal).Risk, 1, lang);
                    if (oldTpHit < 2 && signal.TpHit >= 2) extra += MemberTools.CryptoCloseAdvice(signal, PersonalLots(member, signal).Risk, 2, lang);
                }
                else if (!skipped && signal.Status != SignalStatus.Closed && PersonalLots(member, signal).Lots is { } lots)
                {
                    if (oldTpHit < 1 && signal.TpHit >= 1) extra += MemberTools.CloseAdvice(lots, 1, lang);
                    if (oldTpHit < 2 && signal.TpHit >= 2) extra += MemberTools.CloseAdvice(lots, 2, lang);
                }
                // Phase 60: this loss is the user's 2nd today → stop for today.
                if (!skipped && !member.LossStopOff && oldStatus != SignalStatus.Closed && signal.Status == SignalStatus.Closed && signal.ResultR < -0.05)
                {
                    others ??= signals.GetAll().Where(s => s.Id != signal.Id).ToList();
                    if (MemberTools.LossesToday(others, member, settings.DayStartUtc(DateTime.UtcNow)) + 1 == MemberTools.LossStopAfter)
                        extra += L(lang, "\n\n🛑 <b>امروز ۲ باخت داشتید — برای امروز بس است.</b> تا فردا سیگنال جدید برایتان فرستاده نمی‌شود (از اعتبارتان هم کم نمی‌شود). استراحت بخشی از ترید است. (خاموش کردن: ⚙️)",
                                         "\n\n🛑 <b>2 losses today — that's enough for today.</b> No new signals until tomorrow (nothing taken from your balance). Rest is part of trading. (Turn off: ⚙️)");
                }
            }
            var note = !refunded.Contains(chatId) ? ""
                : signal.FilledUtc is null
                    ? L(lang, $"\n\n🎁 این سیگنال باز نشد، پس <b>۱ سیگنال به حساب شما برگشت</b> (حالا {subs.Get(chatId)?.Credits} سیگنال دارید).",
                              $"\n\n🎁 This signal never opened, so <b>1 signal was given back</b> to you (you now have {subs.Get(chatId)?.Credits}).")
                    : L(lang, $"\n\n🎁 این سیگنال به TP نرسید، پس حساب نمی‌شود: <b>۱ سیگنال به حساب شما برگشت</b> (حالا {subs.Get(chatId)?.Credits} سیگنال دارید).",
                              $"\n\n🎁 This signal did not reach TP, so it does not count: <b>1 signal was given back</b> to you (you now have {subs.Get(chatId)?.Credits}).");
            // Phase 81: when the signal closed, members who took it can rate it.
            var share = signal.ResultR > 0.5 && botName is not null ? MemberTools.ShareUrl(signal, InviteLink(botName, chatId), lang) : null; // Phase 89
            var rate = signal.Status == SignalStatus.Closed && oldStatus != SignalStatus.Closed && signal.ResultR is not null
                       && subs.Get(chatId) is { } rater && !MemberTools.Skipped(rater, signal.Id) ? MemberTools.RateButtons(signal.Id, lang, share) : null;
            var updateText = Update(signal, text, lang) + MemberTools.DurationLine(signal, lang) + extra + note;
            if (await tg.SendToCheckedAsync(chatId, updateText, ct, rate) == TelegramNotifier.SendResult.Failed)
                failedUpdates.Add((chatId, updateText, rate)); // Phase 151
            await Task.Delay(50, ct);
        }
        // Phase 151: an update lost to a dropped connection: once more after 20 s, then the outbox (about every 15 min, for 2 hours).
        if (failedUpdates.Count > 0)
        {
            await Task.Delay(MemberTools.SignalRetryWaits[0], ct);
            foreach (var f in failedUpdates)
            {
                if (await tg.SendToCheckedAsync(f.ChatId, f.Text, ct, f.Markup) == TelegramNotifier.SendResult.Failed)
                    outbox.Add(f.ChatId, f.Text, f.Markup, DateTime.UtcNow + MemberTools.OutboxKeep);
                await Task.Delay(50, ct);
            }
        }
        return signal.CreditsRefunded && refunded.Count > 0;
    }

    /// <summary>High-impact news is coming: warn everyone who holds one of the open signals.</summary>
    public async Task WarnOpenTradesAsync(IEnumerable<Signal> open, string newsTitle, int minutes, CancellationToken ct)
    {
        foreach (var s in open.Where(s => s.Status == SignalStatus.Active))
            foreach (var chatId in s.SentTo.Distinct())
            {
                await tg.SendToAsync(chatId, NewsWarning(s, newsTitle, minutes, Lang(chatId)), ct);
                await Task.Delay(50, ct);
            }
    }


    // ---------------------------------------------------------------- admin

    public const string AdminHelp =
        "👑 <b>مدیریت فروش</b>\n" +
        "/admin — خلاصهٔ کاربران و فروش\n" +
        "/users — لیست کاربران\n" +
        "/give کاربر 10 — ۱۰ سیگنال رایگان\n" +
        "/give کاربر 30d — ۳۰ روز VIP رایگان\n" +
        "/give کاربر unlimited — همیشه رایگان\n" +
        "/take کاربر 5 | all | vip | unlimited — پس گرفتن\n" +
        "/block کاربر · /unblock کاربر\n" +
        "/payments — پرداخت‌های کریپتو منتظر تأیید\n" +
        "/refund شناسه — برگرداندن Stars\n" +
        "/broadcast متن — پیام به همهٔ کاربران\n" +
        "/sales — تنظیمات فروش (قیمت‌ها، آزمایشی، کیف پول)\n" +
        "/sales referral 3 — جایزهٔ دعوت (سیگنال)\n" +
        "/sales teaser on|off — کانال فقط خبر سیگنال و نتیجه بگیرد، یا سیگنال کامل\n" +
        "/promo add GOLD5 5 100 — کد ۵ سیگنال برای ۱۰۰ نفر (یا 7d = روز VIP)\n" +
        "/promo list · /promo del GOLD5\n" +
        "(کاربر = @username یا شمارهٔ چت)";

    /// <summary>Admin commands for sales. Returns null if the text is not one of them.</summary>
    public async Task<string?> AdminCommandAsync(string text, CancellationToken ct)
    {
        var t = text.Trim();
        var parts = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        switch (parts[0].Split('@')[0].ToLowerInvariant())
        {
            case "/admin": return AdminSummary() + "\n\n" + AdminHelp;
            case "/users": return UsersList();
            case "/give": return parts.Length >= 3 ? await GiveAsync(parts[1], parts[2], ct) : "بنویسید: <code>/give @user 10</code> یا <code>30d</code> یا <code>unlimited</code>";
            case "/take": return parts.Length >= 3 ? Take(parts[1], parts[2]) : "بنویسید: <code>/take @user 5</code> یا <code>all</code> / <code>vip</code> / <code>unlimited</code>";
            case "/block": return parts.Length >= 2 ? SetBlocked(parts[1], true) : "بنویسید: <code>/block @user</code>";
            case "/unblock": return parts.Length >= 2 ? SetBlocked(parts[1], false) : "بنویسید: <code>/unblock @user</code>";
            case "/payments": await SendPendingAsync(ct); return null;
            case "/refund": return parts.Length >= 2 ? await RefundAsync(parts[1], ct) : "بنویسید: <code>/refund شناسهٔ_پرداخت</code>";
            case "/broadcast":
                if (parts.Length >= 3 && MemberTools.Audiences.Contains(parts[1]))
                    return await BroadcastTextAsync(string.Join(' ', parts.Skip(2)), parts[1], ct);
                return parts.Length >= 2 ? await BroadcastTextAsync(t[(t.IndexOf(' ') + 1)..], "all", ct) : "بنویسید: <code>/broadcast متن پیام</code> یا <code>/broadcast vip متن</code>";
            case "/sales": return SalesCommand(parts);
            case "/promo": return PromoAdmin(parts);
            case "/pause":
                settings.SignalsPaused = !settings.SignalsPaused;
                return settings.SignalsPaused
                    ? "⏸ <b>سیگنال‌های جدید متوقف شد.</b> سیگنال‌های باز هنوز دنبال می‌شوند. ادامه: همین دکمه دوباره."
                    : "▶️ <b>سیگنال‌ها دوباره فعال شد.</b>";
            case "/leaders": return LeadersAdmin(DateTime.UtcNow);
            case "/net": return await NetCheck.RunAsync(ct);
            default: return null;
        }
    }

    /// <summary>👑 → «📈 فعالیت کاربران»: summary and users who may leave, with gift buttons.</summary>
    /// <summary>Phase 47: the weekly sales report text.</summary>
    public bool SalesEnabledMonthly => subs.Sales.MonthlyPicture;

    public string SalesWeekText(DateTime nowUtc)
    {
        var users = subs.All().Where(u => u.ChatId != AdminId).ToList();
        return SalesReport.Text(subs.Payments(), users, subs.Sales.Packages, nowUtc, users.Count(u => UserActivity.Risk(u, nowUtc) is not null));
    }

    public (string Text, string Markup) ActivityView()
    {
        var now = DateTime.UtcNow;
        var rows = UserActivity.Rows(subs.All().Where(u => u.ChatId != AdminId), now);
        var summary = UserActivity.Summary(rows, autoAccounts.All().Select(a => a.ChatId), now);
        var publicUrl = options.Value.PublicUrl.TrimEnd('/');
        return UserActivity.Telegram(rows, summary, publicUrl.Length > 0 ? publicUrl + "/admin/users" : "http://localhost:5190/admin/users");
    }

    /// <summary>The admin's view of this month's race, with full names.</summary>
    private string LeadersAdmin(DateTime nowUtc)
    {
        var ranked = Leaderboard.Rank(subs.All(), nowUtc.Year, nowUtc.Month);
        var sb = new StringBuilder($"🏆 <b>مسابقهٔ دعوت {nowUtc:yyyy-MM}</b> (جایزه‌ها: {string.Join(" / ", subs.Sales.LeaderboardPrizes)})\n");
        if (ranked.Count == 0) sb.Append("هنوز کسی دعوت نکرده.");
        foreach (var (r, i) in ranked.Take(20).Select((r, i) => (r, i)))
            sb.Append($"{i + 1}. {Html(r.Name)} (<code>{r.ChatId}</code>) — {r.Paid} خرید، {r.Joined} عضو\n");
        return sb.ToString();
    }

    public string AdminSummary()
    {
        var now = DateTime.UtcNow;
        var all = subs.All();
        var pays = subs.Payments();
        var sales = subs.Sales;
        var paid = pays.Where(p => p.Status == "paid").ToList();
        return "👑 <b>خلاصهٔ فروش</b>\n" +
               $"فروش: {(sales.Enabled ? "روشن" : "خاموش (همه رایگان)")} | آزمایشی: {sales.TrialSignals} سیگنال\n" +
               $"👥 کاربران: {all.Count} (فعال: {all.Count(u => !u.Gone && !u.Blocked)}، VIP: {all.Count(u => u.IsVip(now))}، با سیگنال: {all.Count(u => u.Credits > 0)})\n" +
               $"🆕 هفتهٔ اخیر: {all.Count(u => u.JoinedUtc > now.AddDays(-7))}\n" +
               $"💰 درآمد: ⭐ {paid.Sum(p => p.Stars)} Stars + {paid.Sum(p => p.Usd).ToString("0.##", CultureInfo.InvariantCulture)} USDT ({paid.Count} پرداخت)\n" +
               $"⏳ کریپتوی منتظر تأیید: {pays.Count(p => p.Status == "pending")}" +
               (options.Value.TelegramChannelId.Length > 0 ? "\n⚠️ کانال عمومی هم سیگنال می‌گیرد؛ اگر می‌فروشید، TelegramChannelId را خالی کنید." : "");
    }

    private string UsersList()
    {
        var now = DateTime.UtcNow;
        var all = subs.All().OrderByDescending(u => u.LastSeenUtc).Take(40).ToList();
        if (all.Count == 0) return "هنوز کاربری نیست. لینک ربات را به دیگران بدهید تا /start بزنند.";
        var sb = new StringBuilder($"👥 <b>کاربران</b> ({subs.All().Count})\n");
        foreach (var u in all)
            sb.AppendLine($"{(u.Blocked ? "⛔" : u.Gone ? "💤" : u.IsVip(now) ? "👑" : u.Credits > 0 ? "🟢" : "⚪")} {Html(u.Display)} <code>{u.ChatId}</code> — " +
                          (u.Unlimited ? "نامحدود" : u.VipUntilUtc > now ? $"VIP تا {settings.Date(u.VipUntilUtc.Value)}" : $"{u.Credits} سیگنال") +
                          (u.StarsPaid > 0 || u.UsdPaid > 0 ? $" · 💰{u.StarsPaid}⭐ {u.UsdPaid.ToString("0.##", CultureInfo.InvariantCulture)}$" : ""));
        sb.Append("⚪ بدون سیگنال · 🟢 دارد · 👑 VIP · 💤 ربات را بسته · ⛔ مسدود");
        return sb.ToString();
    }

    /// <summary>Free signals, VIP days ("30d") or unlimited access from the admin.</summary>
    public async Task<string> GiveAsync(string who, string what, CancellationToken ct)
    {
        if (subs.Find(who) is not { } user) return $"❌ کاربر {Html(who)} پیدا نشد. اول باید ربات را /start کند.";
        var now = DateTime.UtcNow;
        string gift;
        Subscriber? after;
        if (what.Equals("unlimited", StringComparison.OrdinalIgnoreCase) || what == "نامحدود")
        {
            after = subs.Change(user.ChatId, s => s.Unlimited = true);
            gift = "دسترسی نامحدود";
        }
        else if (what.EndsWith('d') && int.TryParse(what[..^1], out var days) && days is > 0 and <= 3650)
        {
            after = subs.Change(user.ChatId, s => SubscriberStore.Apply(s, 0, days, now));
            gift = $"{days} روز VIP";
        }
        else if (int.TryParse(what, out var n) && n is > 0 and <= 10000)
        {
            after = subs.Change(user.ChatId, s => SubscriberStore.Apply(s, n, 0, now));
            gift = $"{n} سیگنال";
        }
        else return "❌ مقدار درست نیست: عدد (سیگنال)، مثلاً 30d (روز) یا unlimited";
        subs.AddPayment(new Payment { ChatId = user.ChatId, Method = "gift", PackageId = what, Status = "paid", CreatedUtc = now });
        await tg.SendToAsync(user.ChatId, $"🎁 <b>هدیه از مدیر: {gift}</b>\n{AccessLine(after!)}", ct, Kb(user.Lang));
        return $"✅ به {Html(user.Display)} داده شد: {gift}\n{AccessLine(after!)}";
    }

    public string Take(string who, string what)
    {
        if (subs.Find(who) is not { } user) return $"❌ کاربر {Html(who)} پیدا نشد.";
        Subscriber? after = what.ToLowerInvariant() switch
        {
            "all" => subs.Change(user.ChatId, s => { s.Credits = 0; s.VipUntilUtc = null; s.Unlimited = false; }),
            "vip" => subs.Change(user.ChatId, s => s.VipUntilUtc = null),
            "unlimited" => subs.Change(user.ChatId, s => s.Unlimited = false),
            _ when int.TryParse(what, out var n) && n > 0 => subs.Change(user.ChatId, s => s.Credits = Math.Max(0, s.Credits - n)),
            _ => null,
        };
        return after is null ? "❌ مقدار درست نیست: عدد، all، vip یا unlimited" : $"✅ {Html(user.Display)}: {AccessLine(after)}";
    }

    public string SetBlocked(string who, bool blocked)
    {
        if (subs.Find(who) is not { } user) return $"❌ کاربر {Html(who)} پیدا نشد.";
        subs.Change(user.ChatId, s => s.Blocked = blocked);
        return blocked ? $"⛔ {Html(user.Display)} مسدود شد." : $"✅ {Html(user.Display)} آزاد شد.";
    }

    private async Task SendPendingAsync(CancellationToken ct)
    {
        var pending = subs.Payments().Where(p => p.Status == "pending").ToList();
        if (pending.Count == 0) { await tg.SendToAsync(AdminId, "✅ پرداخت منتظر تأیید نیست.", ct); return; }
        foreach (var p in pending) await NotifyAdminPendingAsync(p, ct);
    }

    /// <summary>Gives the Stars back (by our payment ID or Telegram's charge ID) and removes what was bought.</summary>
    public async Task<string> RefundAsync(string id, CancellationToken ct)
    {
        var pay = subs.Payments().FirstOrDefault(p => p.Method == "stars" && p.Status == "paid" && (p.Id == id || p.Reference == id));
        if (pay is null) return "❌ پرداخت Stars با این شناسه پیدا نشد.";
        var ok = await tg.CallAsync("refundStarPayment", new Dictionary<string, object?>
        {
            ["user_id"] = pay.ChatId, ["telegram_payment_charge_id"] = pay.Reference,
        }, ct);
        if (ok is null) return "❌ تلگرام بازپرداخت را قبول نکرد (لاگ را ببینید).";
        var pkg = subs.Sales.Packages.FirstOrDefault(p => p.Id == pay.PackageId);
        subs.ChangePayment(pay.Id, p => p.Status = "refunded");
        subs.Change(pay.ChatId, s =>
        {
            s.StarsPaid -= pay.Stars;
            if (pkg is null) return;
            s.Credits = Math.Max(0, s.Credits - pkg.Signals);
            if (pkg.Days > 0 && s.VipUntilUtc is { } v) s.VipUntilUtc = v.AddDays(-pkg.Days);
        });
        await tg.SendToAsync(pay.ChatId, $"↩️ {pay.Stars} Stars به شما برگردانده شد.", ct, Kb(Lang(pay.ChatId)));
        return $"✅ {pay.Stars} Stars برگردانده شد.";
    }

    /// <summary>Phase 56: a message to everyone or one group (vip, trial, paying, inactive). Sent without sound.</summary>
    private async Task<string> BroadcastTextAsync(string message, string audience, CancellationToken ct)
    {
        var n = 0;
        var now = DateTime.UtcNow;
        foreach (var u in subs.All().Where(u => u.ChatId != AdminId && !u.Blocked && !u.Gone && MemberTools.InAudience(u, audience, now)))
        {
            // Phase 95: members without VIP get a «💎 Buy» button under the message.
            var markup = subs.Sales.Enabled && !u.IsVip(now) && !u.Unlimited
                ? JsonSerializer.Serialize(new { inline_keyboard = new[] { new[] { new { text = L(u.Lang, "💎 خرید سیگنال", "💎 Buy signals"), callback_data = "m:buy" } } } })
                : HomeButton(u.Lang);
            var castResult = await tg.SendToCheckedAsync(u.ChatId, "📢 " + Html(message), ct, markup, silent: true);
            if (castResult == TelegramNotifier.SendResult.Ok) n++;
            else if (castResult == TelegramNotifier.SendResult.Gone) subs.Change(u.ChatId, s => s.Gone = true);
            await Task.Delay(50, ct);
        }
        return $"✅ برای {n} کاربر ({MemberTools.AudienceName(audience)}) فرستاده شد.";
    }

    /// <summary>/sales shows the settings; /sales trial 5, on, off, wallet, network, support, pack, delpack change them.</summary>
    private string SalesCommand(string[] parts)
    {
        var s = subs.Sales;
        string? error = null;
        if (parts.Length >= 2)
        {
            var rest = string.Join(' ', parts.Skip(2));
            switch (parts[1].ToLowerInvariant())
            {
                case "on": s.Enabled = true; break;
                case "off": s.Enabled = false; break;
                case "trial" when parts.Length == 3 && int.TryParse(parts[2], out var trial): s.TrialSignals = trial; break;
                case "wallet": s.CryptoWallet = rest.Trim(); break;
                case "network": s.CryptoNetwork = rest.Trim(); break;
                case "support": s.SupportContact = rest.Trim(); break;
                case "teaser" when parts.Length == 3: s.ChannelTeaser = Switch(parts[2], s.ChannelTeaser); break;
                case "autocrypto" when parts.Length == 3: s.CryptoAutoCheck = Switch(parts[2], s.CryptoAutoCheck); break;
                case "discount" when parts.Length == 3 && int.TryParse(parts[2], out var disc) && disc is >= 0 and <= 90: s.WinBackDiscountPct = disc; break;
                case "discounthours" when parts.Length == 3 && int.TryParse(parts[2], out var dh) && dh is >= 1 and <= 336: s.WinBackDiscountHours = dh; break;
                case "weeklybest" when parts.Length == 3: s.WeeklyBest = Switch(parts[2], s.WeeklyBest); break;
                case "dailyclose" when parts.Length == 3: s.DailyClose = Switch(parts[2], s.DailyClose); break;
                case "refund" when parts.Length == 3: s.RefundUntriggered = Switch(parts[2], s.RefundUntriggered); break;
                case "paytp" when parts.Length == 3: s.PayOnlyOnTp = Switch(parts[2], s.PayOnlyOnTp); break;
                case "winback" when parts.Length == 3: s.WinBack = Switch(parts[2], s.WinBack); break;
                case "daily" when parts.Length == 3: s.VipDaily = Switch(parts[2], s.VipDaily); break;
                case "leaderboard" when parts.Length == 3: s.Leaderboard = Switch(parts[2], s.Leaderboard); break;
                case "prizes" when parts.Length >= 3:
                    var prizes = parts.Skip(2).Select(p => int.TryParse(p, out var n) ? n : -1).ToList();
                    if (prizes.Any(p => p is < 0 or > 1000) || prizes.Count > 10) { error = "جایزه‌ها: تا ۱۰ عدد بین ۰ و ۱۰۰۰، مثلاً prizes 10 5 3"; break; }
                    s.LeaderboardPrizes = prizes;
                    break;
                case "referral" when parts.Length == 3 && int.TryParse(parts[2], out var bonus): s.ReferralBonus = bonus; break;
                case "invitevip" when parts.Length == 3 && int.TryParse(parts[2], out var ivd) && ivd is >= 0 and <= 30: s.InviteeVipDays = ivd; break;
                case "monthly" when parts.Length == 3: s.MonthlyPicture = Switch(parts[2], s.MonthlyPicture); break;
                case "lessons" when parts.Length == 3: s.Lessons = Switch(parts[2], s.Lessons); break;
                case "aifree" when parts.Length == 3 && int.TryParse(parts[2], out var aif) && aif is >= 0 and <= 100: s.AiDailyFree = aif; break;
                case "aivip" when parts.Length == 3 && int.TryParse(parts[2], out var aiv) && aiv is >= 0 and <= 200: s.AiDailyVip = aiv; break;
                case "ainews" when parts.Length == 3: s.AiNews = Switch(parts[2], s.AiNews); break;
                case "delpack" when parts.Length == 3: s.Packages.RemoveAll(p => p.Id == parts[2]); break;
                case "pack" when parts.Length >= 6:
                {
                    // /sales pack id 10|30d stars usd title...
                    var id = parts[2];
                    var amount = parts[3];
                    if (!int.TryParse(parts[4], out var stars) || !double.TryParse(parts[5], NumberStyles.Float, CultureInfo.InvariantCulture, out var usd))
                    { error = "Stars و USDT باید عدد باشند"; break; }
                    var days = amount.EndsWith('d') && int.TryParse(amount[..^1], out var d) ? d : 0;
                    var count = days == 0 && int.TryParse(amount, out var c) ? c : 0;
                    var pkg = s.Packages.FirstOrDefault(p => p.Id == id) ?? new SalesPackage { Id = id };
                    pkg.Signals = count; pkg.Days = days; pkg.Stars = stars; pkg.CryptoUsd = usd;
                    pkg.Title = parts.Length > 6 ? string.Join(' ', parts.Skip(6)) : days > 0 ? $"VIP {days} روز" : $"{count} سیگنال";
                    if (!s.Packages.Contains(pkg)) s.Packages.Add(pkg);
                    break;
                }
                default: error = "دستور ناشناخته"; break;
            }
            error ??= subs.UpdateSales(s);
            s = subs.Sales;
        }
        var sb = new StringBuilder(error is null ? (parts.Length >= 2 ? "✅ ذخیره شد.\n\n" : "") : "❌ " + error + "\n\n");
        sb.AppendLine("⚙️ <b>تنظیمات فروش</b>");
        sb.AppendLine($"فروش: <b>{(s.Enabled ? "روشن" : "خاموش — همه رایگان")}</b> (<code>/sales on</code> · <code>/sales off</code>)");
        sb.AppendLine($"سیگنال آزمایشی برای کاربر جدید: <b>{s.TrialSignals}</b> (<code>/sales trial 5</code>)");
        sb.AppendLine($"کیف پول: <code>{Html(s.CryptoWallet.Length > 0 ? s.CryptoWallet : "— (کریپتو خاموش)")}</code> (<code>/sales wallet آدرس</code>)");
        sb.AppendLine($"شبکه: {Html(s.CryptoNetwork)} (<code>/sales network USDT TRC20 (Tron)</code>)");
        sb.AppendLine($"🤖 چک خودکار تراکنش TRC20: <b>{OnOff(s.CryptoAutoCheck)}</b>");
        sb.AppendLine($"پشتیبانی: {Html(s.SupportContact.Length > 0 ? s.SupportContact : "—")} (<code>/sales support @name</code>)");
        sb.AppendLine($"جایزهٔ دعوت: <b>{s.ReferralBonus}</b> سیگنال برای هر دوستی که خرید کند (<code>/sales referral 3</code>)");
        sb.AppendLine($"🎁 VIP رایگان برای دوستِ دعوت‌شده: <b>{(s.InviteeVipDays > 0 ? $"{s.InviteeVipDays} روز" : "خاموش")}</b> (<code>/sales invitevip 7</code> · ۰ = خاموش)");
        sb.AppendLine($"🖼 تصویر نتیجهٔ ماه در کانال (اول هر ماه): <b>{OnOff(s.MonthlyPicture)}</b>");
        sb.AppendLine($"🧠 دستیار AI: {(ai.Enabled ? "روشن" : "خاموش (AnthropicApiKey در appsettings.Local.json نیست)")} — سوال در روز: عادی {s.AiDailyFree} · VIP {s.AiDailyVip} (<code>/sales aifree 3</code> · <code>/sales aivip 20</code>) · تحلیل خبر برای اعضا: <b>{OnOff(s.AiNews)}</b> (<code>/sales ainews off</code>)");
        sb.AppendLine($"📚 ۷ درس کوتاه ترید (روزی یکی بعد از عضویت): <b>{OnOff(s.Lessons)}</b>");
        sb.AppendLine($"کانال عمومی: <b>{(s.ChannelTeaser ? "فقط خبر سیگنال + نتیجه" : "سیگنال کامل")}</b> (<code>/sales teaser on</code> · <code>off</code>)");
        sb.AppendLine($"برگشت سیگنال وقتی لیمیت باز نشد: <b>{OnOff(s.RefundUntriggered)}</b>");
        sb.AppendLine($"سیگنال فقط با رسیدن به TP1 حساب شود (وگرنه برمی‌گردد): <b>{OnOff(s.PayOnlyOnTp)}</b> (<code>/sales paytp off</code>)");
        sb.AppendLine($"پیام «از وقتی سیگنال‌هایت تمام شد ربات چه کرد»: <b>{OnOff(s.WinBack)}</b>");
        sb.AppendLine($"خلاصهٔ صبح برای VIP: <b>{OnOff(s.VipDaily)}</b>");
        sb.AppendLine($"🌙 جمع‌بندی شب برای اعضا: <b>{OnOff(s.DailyClose)}</b> (ساعت گزارش روزانه)");
        sb.AppendLine($"🎁 تخفیف خودکار برای کاربرانی که دارند می‌روند: <b>{(s.WinBackDiscountPct > 0 ? $"{s.WinBackDiscountPct}٪ برای {s.WinBackDiscountHours} ساعت" : "خاموش")}</b> (<code>/sales discount 20</code> · <code>/sales discounthours 48</code> · ۰ = خاموش)");
        sb.AppendLine($"🏆 بهترین سیگنال هفته در کانال (جمعه): <b>{OnOff(s.WeeklyBest)}</b>");
        sb.AppendLine($"🏆 مسابقهٔ دعوت ماهانه: <b>{OnOff(s.Leaderboard)}</b> — جایزه‌ها: {string.Join(" / ", s.LeaderboardPrizes)} سیگنال (<code>/sales prizes 10 5 3</code>)");
        sb.AppendLine("\n<b>بسته‌ها:</b>");
        foreach (var p in s.Packages)
            sb.AppendLine($"• <code>{Html(p.Id)}</code> {Html(p.Title)}: {PackageWhat(p)} — ⭐{p.Stars} · {p.CryptoUsd.ToString("0.##", CultureInfo.InvariantCulture)} USDT");
        sb.AppendLine("\nبسته را تغییر/اضافه: <code>/sales pack s10 10 250 10 ۱۰ سیگنال</code>");
        sb.AppendLine("(شناسه، تعداد یا 30d، Stars، USDT، نام) · حذف: <code>/sales delpack s10</code>");
        sb.Append("۱ Star ≈ ۰٫۰۲ دلار برای خریدار. صفر = آن روش پرداخت خاموش.");
        return sb.ToString();
    }

    /// <summary>/promo add CODE 5|7d [maxUses] [days-valid], /promo list, /promo del CODE.</summary>
    private string PromoAdmin(string[] parts)
    {
        var s = subs.Sales;
        var action = parts.Length >= 2 ? parts[1].ToLowerInvariant() : "list";
        string? error = null;
        if (action == "add" && parts.Length >= 4)
        {
            var code = parts[2].ToUpperInvariant();
            var amount = parts[3];
            var days = amount.EndsWith('d') && int.TryParse(amount[..^1], out var d) ? d : 0;
            var count = days == 0 && int.TryParse(amount, out var c) ? c : 0;
            var max = parts.Length >= 5 && int.TryParse(parts[4], out var m) ? m : 0;
            DateTime? expires = parts.Length >= 6 && int.TryParse(parts[5], out var valid) && valid > 0 ? DateTime.UtcNow.AddDays(valid) : null;
            s.Promos.RemoveAll(p => p.Code.Equals(code, StringComparison.OrdinalIgnoreCase));
            s.Promos.Add(new PromoCode { Code = code, Signals = count, Days = days, MaxUses = max, ExpiresUtc = expires });
            error = subs.UpdateSales(s);
            if (error is null)
                return $"✅ کد <code>{Html(code)}</code> ساخته شد: {(days > 0 ? $"{days} روز VIP" : $"{count} سیگنال")}" +
                       (max > 0 ? $"، برای {max} نفر" : "، بدون محدودیت") + (expires is { } e ? $"، تا {settings.Date(e)}" : "") +
                       $"\nکاربران می‌نویسند: <code>/promo {Html(code)}</code>";
        }
        else if (action == "add") error = "بنویسید: <code>/promo add GOLD5 5 100</code> (کد، سیگنال یا 7d، تعداد نفر، روز اعتبار)";
        else if (action == "del" && parts.Length >= 3)
        {
            s.Promos.RemoveAll(p => p.Code.Equals(parts[2], StringComparison.OrdinalIgnoreCase));
            error = subs.UpdateSales(s);
            if (error is null) return $"🗑 کد {Html(parts[2])} حذف شد.";
        }
        if (error is not null) return "❌ " + error;
        if (s.Promos.Count == 0) return "🏷 هنوز کدی نیست. بسازید: <code>/promo add GOLD5 5 100</code>";
        var sb = new StringBuilder("🏷 <b>کدهای تخفیف</b>\n");
        foreach (var p in s.Promos)
            sb.AppendLine($"<code>{Html(p.Code)}</code>: {(p.Days > 0 ? $"{p.Days} روز VIP" : $"{p.Signals} سیگنال")} — استفاده {p.Uses}" +
                          (p.MaxUses > 0 ? $"/{p.MaxUses}" : "") + (p.ExpiresUtc is { } e ? $" — تا {settings.Date(e)}" : ""));
        return sb.ToString();
    }

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static string Html(string s) => WebUtility.HtmlEncode(s);
}
