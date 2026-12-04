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

    private static string Kb(string lang)
    {
        var i = lang == "en" ? 1 : 0;
        return JsonSerializer.Serialize(new
        {
            keyboard = new[]
            {
                new[] { new { text = BtnBuy[i] }, new { text = BtnMe[i] } },
                new[] { new { text = BtnLast[i] }, new { text = BtnNext[i] } },
                new[] { new { text = BtnHistory[i] }, new { text = BtnRecord[i] } },
                new[] { new { text = BtnInvite[i] }, new { text = BtnLot[i] } },
                new[] { new { text = PropBot.Button[i] }, new { text = AutoTradeBot.Button[i] } },
                new[] { new { text = BtnSettings[i] }, new { text = BtnHelp[i] }, new { text = SupportDesk.Button[i] } },
            },
            resize_keyboard = true,
            is_persistent = true,
        });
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

        if (msg.TryGetProperty("successful_payment", out var paid))
        {
            await OnStarsPaidAsync(chatId, paid, ct);
            return;
        }
        var text = Str(msg, "text").Trim();
        if (isNew)
        {
            var inviter = await LinkReferralAsync(chatId, sub, text, ct);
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
        string? reply;
        if (command == "/start") reply = Welcome(sub, isNew);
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
        else await tg.SendToAsync(chatId, reply, ct, Kb(sub.Lang));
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
        bool hasGroup = false, string community = "")
    {
        var lang = u.Lang;
        string On(bool on) => on ? L(lang, "روشن ✅", "on ✅") : L(lang, "خاموش ⛔", "off ⛔");
        var crypto = liveCrypto?.Replace("/", "");
        var sb = new StringBuilder(L(lang, "⚙️ <b>تنظیمات شما</b>\n\n", "⚙️ <b>Your settings</b>\n\n"));
        sb.AppendLine(L(lang, "🌐 زبان: دری", "🌐 Language: English"));
        sb.AppendLine(crypto is null
            ? L(lang, "🪙 سیگنال کریپتو: فعلاً بازار کریپتویی فعال نیست", "🪙 Crypto signals: no crypto market is active right now")
            : L(lang, $"🪙 سیگنال {crypto}: {On(!u.CryptoOff)}", $"🪙 {crypto} signals: {On(!u.CryptoOff)}"));
        if (dailyCloseOn) sb.AppendLine(L(lang, $"🌙 جمع‌بندی شب: {On(!u.DailyCloseOff)}", $"🌙 Evening report: {On(!u.DailyCloseOff)}"));
        if (morningOn) sb.AppendLine(L(lang, $"☀️ خلاصهٔ صبح (VIP): {On(!u.MorningOff)}", $"☀️ Morning summary (VIP): {On(!u.MorningOff)}"));
        sb.AppendLine(L(lang, $"🎁 پیشنهادها و تخفیف‌ها: {On(!u.PromosOff)}", $"🎁 Offers and discounts: {On(!u.PromosOff)}"));
        sb.Append(L(lang, "\nروی هر دکمه بزنید تا عوض شود.", "\nTap a button to change it."));
        var rows = new List<object[]>
        {
            new object[] { new { text = L(lang, "🌐 English", "🌐 دری"), callback_data = "us:lang" } },
        };
        if (crypto is not null) rows.Add([new { text = (u.CryptoOff ? "✅ " : "⛔ ") + L(lang, $"سیگنال {crypto}", $"{crypto} signals"), callback_data = "us:crypto" }]);
        var row = new List<object>();
        if (dailyCloseOn) row.Add(new { text = (u.DailyCloseOff ? "✅ " : "⛔ ") + L(lang, "جمع‌بندی شب", "Evening report"), callback_data = "us:close" });
        if (morningOn) row.Add(new { text = (u.MorningOff ? "✅ " : "⛔ ") + L(lang, "خلاصهٔ صبح", "Morning summary"), callback_data = "us:morning" });
        if (row.Count > 0) rows.Add([.. row]);
        rows.Add([new { text = (u.PromosOff ? "✅ " : "⛔ ") + L(lang, "پیشنهادها", "Offers"), callback_data = "us:promos" }]);
        if (hasGroup) rows.Add([new { text = L(lang, "👥 گروه اعضا", "👥 Members group"), callback_data = "us:group" }]);
        if (community.Length > 0) rows.Add([new { text = L(lang, "💬 گروه گفتگو", "💬 Community chat"), url = community }]);
        rows.Add([new { text = L(lang, $"🔔 هشدار قیمت ({u.Alerts.Count}/{MaxAlerts})", $"🔔 Price alerts ({u.Alerts.Count}/{MaxAlerts})"), callback_data = "us:alerts" }]);
        rows.Add([new { text = L(lang, "📘 استراتژی ما", "📘 Our strategy"), callback_data = "us:strategy" }, new { text = L(lang, "⏰ سیگنال بعدی", "⏰ Next signal"), callback_data = "us:next" }]);
        return (sb.ToString(), JsonSerializer.Serialize(new { inline_keyboard = rows }));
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
        await tg.SendToAsync(sub.ChatId, sb.ToString(), ct, JsonSerializer.Serialize(new { inline_keyboard = rows }));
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
                await tg.SendToAsync(u.ChatId, L(u.Lang,
                    $"🔔 <b>طلا به {a.Price.ToString("F2", CultureInfo.InvariantCulture)} رسید</b> (الان {last.Close.ToString("F2", CultureInfo.InvariantCulture)}).\nاین فقط هشدار قیمت است، نه سیگنال.",
                    $"🔔 <b>Gold reached {a.Price.ToString("F2", CultureInfo.InvariantCulture)}</b> (now {last.Close.ToString("F2", CultureInfo.InvariantCulture)}).\nThis is only a price alert, not a signal."), ct, Kb(u.Lang));
                await Task.Delay(50, ct);
            }
        }
    }

    private async Task SendSettingsAsync(Subscriber sub, CancellationToken ct)
    {
        var sales = subs.Sales;
        var (text, markup) = SettingsPanel(sub, settings.LiveCrypto, sales.DailyClose, sales.VipDaily, sales.GroupChatId is not null, sales.CommunityLink);
        await tg.SendToAsync(sub.ChatId, text, ct, markup);
    }

    private async Task<string> SettingsCallbackAsync(long chatId, string what, CancellationToken ct)
    {
        if (subs.Get(chatId) is not { } before) return "";
        if (what == "strategy")
        {
            await tg.SendToAsync(chatId, SubscriberInfo.StrategyText(before.Lang, options.Value.Signals, settings.LiveCrypto), ct, Kb(before.Lang));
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
            await tg.SendToAsync(chatId, NextSignal(before), ct, Kb(before.Lang));
            return "";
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
        $"👤 <b>حساب شما</b>\n{AccessLine(s)}\n📈 سیگنال‌های گرفته‌شده: {s.SignalsReceived}\n🗓 عضو از: {settings.Date(s.JoinedUtc)}\n{LotLine(s)}",
        $"👤 <b>Your account</b>\n{AccessLine(s)}\n📈 Signals received: {s.SignalsReceived}\n🗓 Member since: {settings.Date(s.JoinedUtc)}\n{LotLine(s)}") +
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
    public static bool IsCrypto(Signal s) => s.Symbol.StartsWith("BTC", StringComparison.OrdinalIgnoreCase) || s.Symbol.StartsWith("ETH", StringComparison.OrdinalIgnoreCase);

    /// <summary>The user's own lot size and money at risk for a signal, or nulls when no account size is set.</summary>
    public static (double? Lots, double? Risk) PersonalLots(Subscriber s, Signal signal, double? riskPct = null)
    {
        if (s.AccountSize is not { } size || size <= 0) return (null, null);
        var risk = Math.Round(size * (riskPct ?? s.RiskPercent) / 100, 2);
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
        new[] { BtnBuy, BtnMe, BtnLast, BtnRecord, BtnHelp, BtnInvite, BtnHistory, BtnLang, BtnLot, BtnNext, BtnSettings, AutoTradeBot.Button, PropBot.Button, SupportDesk.Button }.Any(b => b.Contains(text));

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
        if (lang != "en") return reports.ScoreText() + "\n\n" + Disclaimer("fa");
        var s = reports.Score();
        var sb = new StringBuilder($"📊 <b>Real results since {settings.Date(s.SinceUtc)}</b> (current settings)\n");
        sb.AppendLine($"Trades: {s.Trades} | ✅ wins: {s.Wins} | ❌ losses: {s.Losses}");
        sb.AppendLine($"🎯 Win rate: {s.WinRate.ToString("0.#", CultureInfo.InvariantCulture)}%" +
                      (s.BacktestWinRate is { } bw ? $" (backtest: {bw.ToString("0.#", CultureInfo.InvariantCulture)}%)" : ""));
        sb.AppendLine($"💵 Total: {s.TotalR.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R | average: {s.AverageR.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R" +
                      (s.BacktestAverageR is { } ba ? $" (backtest: {ba.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R)" : ""));
        sb.AppendLine(s.Trades < 20 ? "⏳ Not enough trades yet to judge; about 20 are needed." : s.AverageR > 0 ? "✅ Positive so far." : "⚠️ Negative so far.");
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
            "دوستان شما هم سیگنال‌های آزمایشی رایگان می‌گیرند.\n\n" +
            $"لینک شما:\n{link}\n\n👥 دعوت‌شده‌ها: {s.Referrals} | 🎁 سیگنال جایزه تا حالا: {s.ReferralSignalsEarned}",
            "🎁 <b>Invite your friends</b>\n\n" +
            (bonus > 0 ? $"For every friend who joins with your link and makes a <b>first purchase</b>, you get <b>{bonus} free signals</b>.\n" : "") +
            "Your friends get free test signals too.\n\n" +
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
    public string History(string lang = "fa", int count = 15)
    {
        var real = signals.GetAll().Where(s => !s.IsDemo).ToList();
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
            sb.AppendLine($"{icon} #{s.Id} {Market(s)} {settings.Date(s.CreatedUtc)} {(s.Side == Side.Buy ? L(lang, "خرید", "buy") : L(lang, "فروش", "sell"))} " +
                          $"{s.Entry.ToString("F" + s.PriceDigits, CultureInfo.InvariantCulture)} — {StatusText(s, lang)}");
        }
        if (closed.Count > 0)
        {
            var total = closed.Sum(s => s.ResultR!.Value).ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture);
            var wins = closed.Count(s => s.ResultR > 0);
            var losses = closed.Count(s => s.ResultR < 0);
            sb.AppendLine(L(lang, $"\n<b>همه:</b> {closed.Count} بسته، {wins} برد، {losses} باخت، مجموع <b>{total}R</b>",
                                  $"\n<b>All:</b> {closed.Count} closed, {wins} won, {losses} lost, total <b>{total}R</b>"));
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
            if (until > nowUtc && until - nowUtc <= TimeSpan.FromDays(3) && u.VipSoonNoticeFor != until)
            {
                subs.Change(u.ChatId, s => s.VipSoonNoticeFor = until);
                var days = Math.Max(1, (int)Math.Ceiling((until - nowUtc).TotalDays));
                await tg.SendToAsync(u.ChatId, L(u.Lang,
                    $"⏰ <b>VIP شما {days} روز دیگر تمام می‌شود</b> ({settings.Date(until)}).\nبرای ادامه بدون وقفه: /buy",
                    $"⏰ <b>Your VIP ends in {days} day(s)</b> ({settings.Date(until)}).\nRenew without a break: /buy"), ct, RenewButtons(u.Lang));
            }
            else if (until <= nowUtc && nowUtc - until < TimeSpan.FromDays(7) && u.VipEndedNoticeFor != until)
            {
                subs.Change(u.ChatId, s => s.VipEndedNoticeFor = until);
                await tg.SendToAsync(u.ChatId, L(u.Lang, "👑 <b>VIP شما تمام شد.</b>\n", "👑 <b>Your VIP has ended.</b>\n") + AccessLine(subs.Get(u.ChatId)!) +
                                               L(u.Lang, "\nتمدید: /buy", "\nRenew: /buy"), ct, RenewButtons(u.Lang));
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

    private async Task SendDiscountsAsync(List<Subscriber> users, SalesSettings sales, DateTime nowUtc, DateTime local, CancellationToken ct)
    {
        if (local.Hour is < 10 or >= 21) return; // not at night
        var given = new List<string>();
        foreach (var u in users.Where(u => !u.PromosOff && DiscountDue(u, sales, nowUtc)))
        {
            var until = nowUtc.AddHours(Math.Clamp(sales.WinBackDiscountHours, 1, 24 * 14));
            subs.Change(u.ChatId, s => { s.DiscountPct = Math.Clamp(sales.WinBackDiscountPct, 1, 90); s.DiscountUntilUtc = until; s.LastDiscountUtc = nowUtc; });
            var pct = Math.Clamp(sales.WinBackDiscountPct, 1, 90);
            var when = $"{settings.Date(until)} {settings.Time(until)}";
            if (await tg.SendToAsync(u.ChatId, L(u.Lang,
                    $"🎁 <b>هدیهٔ مخصوص شما: {pct}٪ تخفیف</b> روی همهٔ بسته‌ها، فقط تا {when}.\nدکمهٔ «💎 خرید سیگنال» را بزنید؛ قیمت‌ها خودکار کم شده‌اند.",
                    $"🎁 <b>A gift for you: {pct}% off</b> all packages, only until {when}.\nTap «💎 Buy signals»; the prices are already lower."), ct, Kb(u.Lang)))
                given.Add(Html(u.Display));
            else subs.Change(u.ChatId, s => s.Gone = true);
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
            sb.AppendLine($"#{s.Id} {Market(s)} {side} — {result}");
        }
        var closed = today.Where(s => s.Status == SignalStatus.Closed && s.ResultR is not null && s.ClosedUtc >= dayStart).ToList();
        if (closed.Count > 0)
            sb.AppendLine(L(lang, $"\n<b>نتیجهٔ امروز: {closed.Sum(s => s.ResultR!.Value).ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R</b> (با ریسک ۱٪ ≈ همین‌قدر ٪ روی حساب)",
                                  $"\n<b>Today: {closed.Sum(s => s.ResultR!.Value).ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R</b> (at 1% risk ≈ the same in % of the account)"));
        var open = all.Where(s => !s.IsDemo && s.IsOpen && !today.Contains(s)).ToList();
        foreach (var s in open)
            sb.AppendLine(L(lang, $"📌 هنوز باز از قبل: #{s.Id} {Market(s)}", $"📌 Still open from before: #{s.Id} {Market(s)}"));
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

    private async Task SendDailyCloseAsync(List<Subscriber> users, SalesSettings sales, IReadOnlyList<NewsEvent> events, DateTime nowUtc, DateTime local, CancellationToken ct)
    {
        if (!sales.DailyClose || local.Hour < settings.ReportHour || local.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) return;
        var today = local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var due = users.Where(u => !u.DailyCloseOff && u.LastCloseFor != today && u.HasAccess(nowUtc)).ToList();
        if (due.Count == 0) return;
        var all = signals.GetAll();
        var texts = new Dictionary<string, string>();
        foreach (var u in due)
        {
            subs.Change(u.ChatId, s => s.LastCloseFor = today);
            if (!texts.TryGetValue(u.Lang, out var text)) texts[u.Lang] = text = DailyCloseText(u.Lang, all, events, settings, nowUtc);
            await tg.SendToAsync(u.ChatId, text, ct, JsonSerializer.Serialize(new
            {
                inline_keyboard = new[] { new[] { new { text = L(u.Lang, "🔕 گزارش شب نمی‌خواهم", "🔕 No evening report"), callback_data = "dc:off" } } },
            }));
            await Task.Delay(50, ct);
        }
    }

    /// <summary>Win-back messages and, on weekday mornings (08:00 bot time or later), the VIP summary. Each at most once.</summary>
    public async Task SendDailyMessagesAsync(DateTime nowUtc, IReadOnlyList<NewsEvent> events, CancellationToken ct)
    {
        await PayLeaderboardAsync(nowUtc, ct);
        var sales = subs.Sales;
        if (!sales.Enabled) return;
        var users = subs.All().Where(u => u.ChatId != AdminId && !u.Blocked && !u.Gone).ToList();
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
                await tg.SendToAsync(u.ChatId, text, ct, Kb(u.Lang));
                await Task.Delay(50, ct);
            }
        }
        var local = settings.ToLocal(nowUtc);
        await SendDiscountsAsync(users, sales, nowUtc, local, ct);
        await SendDailyCloseAsync(users, sales, events, nowUtc, local, ct);
        if (!sales.VipDaily || local.Hour < 8 || local.Hour >= 12 || local.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || market.Result is null) return;
        var today = local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var texts = new Dictionary<string, string>();
        foreach (var u in users.Where(u => u.IsVip(nowUtc) && !u.MorningOff && u.LastDailyFor != today))
        {
            subs.Change(u.ChatId, s => s.LastDailyFor = today);
            if (!texts.TryGetValue(u.Lang, out var text)) texts[u.Lang] = text = VipDailyText(u.Lang, events, nowUtc);
            await tg.SendToAsync(u.ChatId, text, ct, Kb(u.Lang));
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
            await tg.SendToAsync(chatId, L(lang, "🎁 فعلاً همهٔ سیگنال‌ها رایگان است؛ خرید لازم نیست.", "🎁 All signals are free for now; no need to buy."), ct, Kb(lang));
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
        sb.AppendLine(L(lang, "\n⭐ Stars را مستقیم در تلگرام می‌خرید (کارت بانکی، Apple Pay، Google Pay).", "\n⭐ Stars are bought inside Telegram (card, Apple Pay, Google Pay)."));
        if (sales.CryptoWallet.Length > 0)
            sb.AppendLine(L(lang, $"💲 کریپتو: {Html(sales.CryptoNetwork)}، بعد از تأیید مدیر فعال می‌شود.", $"💲 Crypto: {Html(sales.CryptoNetwork)}, active after the admin checks it."));
        sb.AppendLine();
        sb.Append(Disclaimer(lang));
        await tg.SendToAsync(chatId, sb.ToString(), ct, JsonSerializer.Serialize(new { inline_keyboard = rows }));
    }

    private static string PackageWhat(SalesPackage p, string lang = "fa") => p.Days > 0
        ? L(lang, $"{p.Days} روز سیگنال نامحدود", $"{p.Days} days of unlimited signals") + (p.Signals > 0 ? L(lang, $" + {p.Signals} سیگنال", $" + {p.Signals} signals") : "")
        : L(lang, $"{p.Signals} سیگنال", $"{p.Signals} signals");

    /// <summary>Taps on buy and admin buttons. Returns the short note for answerCallbackQuery, or null if not ours.</summary>
    public async Task<string?> HandleCallbackAsync(long fromId, string data, CancellationToken ct)
    {
        var parts = data.Split(':');
        var lang = Lang(fromId);
        if (parts.Length == 3 && parts[0] == "buy")
        {
            var pkg = subs.Sales.Packages.FirstOrDefault(p => p.Id == parts[2]);
            if (pkg is null) return L(lang, "این بسته دیگر نیست", "This package no longer exists");
            if (parts[1] == "stars") return await SendInvoiceAsync(fromId, pkg, lang, ct) ? "" : L(lang, "خطا، دوباره امتحان کنید", "Error, please try again");
            if (parts[1] == "crypto") { await StartCryptoAsync(fromId, pkg, lang, ct); return ""; }
        }
        if (parts.Length == 2 && parts[0] == "us") return await SettingsCallbackAsync(fromId, parts[1], ct);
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

    private async Task<bool> SendInvoiceAsync(long chatId, SalesPackage p, string lang, CancellationToken ct)
    {
        var title = p.Title.Length > 32 ? p.Title[..32] : p.Title;
        var result = await tg.CallAsync("sendInvoice", new Dictionary<string, object?>
        {
            ["chat_id"] = chatId,
            ["title"] = title,
            ["description"] = L(lang, $"سیگنال طلا XAUUSD — {PackageWhat(p, lang)}. مشورهٔ مالی نیست.", $"Gold XAUUSD signals — {PackageWhat(p, lang)}. Not financial advice."),
            ["payload"] = $"pkg:{p.Id}",
            ["currency"] = "XTR",
            ["prices"] = new[] { new { label = title, amount = p.StarsWith(subs.Get(chatId)?.DiscountNow(DateTime.UtcNow) ?? 0) } },
        }, ct);
        return result is not null;
    }

    /// <summary>Telegram asks before taking the Stars: say yes only if the package still exists at that price.</summary>
    public async Task HandlePreCheckoutAsync(JsonElement q, CancellationToken ct)
    {
        var payload = Str(q, "invoice_payload");
        var amount = q.TryGetProperty("total_amount", out var a) ? a.GetInt32() : 0;
        var pkg = payload.StartsWith("pkg:") ? subs.Sales.Packages.FirstOrDefault(p => p.Id == payload[4..]) : null;
        var payer = q.TryGetProperty("from", out var from) && from.TryGetProperty("id", out var id) ? subs.Get(id.GetInt64()) : null;
        // The discounted price is still accepted for 1 hour after the discount ended (the invoice was sent before).
        var discounted = payer is { DiscountPct: > 0 } && payer.DiscountUntilUtc > DateTime.UtcNow.AddHours(-1) && pkg?.StarsWith(payer.DiscountPct) == amount;
        var ok = pkg is not null && (pkg.Stars == amount || discounted) && Str(q, "currency") == "XTR";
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
        var expires = signal.ExpiresUtc is { } exp ? $"{settings.Time(exp)} ({settings.Label})" : null;
        foreach (var user in subs.All().Where(u => u.ChatId != AdminId && !u.Blocked && !u.Gone && !(u.CryptoOff && IsCrypto(signal))))
        {
            var now = DateTime.UtcNow;
            var lang = user.Lang;
            var free = !sales.Enabled || user.IsVip(now);
            if (!free && user.Credits <= 0)
            {
                if (user.LastNoCreditNoticeUtc is null || now - user.LastNoCreditNoticeUtc > TimeSpan.FromHours(12))
                {
                    subs.Change(user.ChatId, s => s.LastNoCreditNoticeUtc = now);
                    await tg.SendToAsync(user.ChatId, L(lang,
                        $"🔔 <b>سیگنال جدید {Market(signal)} ({(signal.Side == Side.Buy ? "خرید" : "فروش")}) همین حالا برای اعضا فرستاده شد.</b>\nسیگنال شما تمام شده. برای گرفتن سیگنال‌های بعدی: /buy",
                        $"🔔 <b>A new {Market(signal)} signal ({(signal.Side == Side.Buy ? "buy" : "sell")}) was just sent to members.</b>\nYou have no signals left. To get the next ones: /buy"), ct, Kb(lang));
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
            if (png.Length > 0) await tg.SendPhotoToChatAsync(user.ChatId, png, $"{Market(signal)} {(signal.Side == Side.Buy ? "BUY" : "SELL")} #{signal.Id}", ct);
            var note = free ? "" : after.Credits switch
            {
                0 => L(lang, "\n\n📭 این آخرین سیگنال شما بود. برای ادامه: /buy", "\n\n📭 This was your last signal. To continue: /buy"),
                <= 2 => L(lang, $"\n\n📦 {after.Credits} سیگنال دیگر دارید. /buy", $"\n\n📦 You have {after.Credits} signals left. /buy"),
                _ => "",
            };
            // Prop mode: lower risk, or "skip this one" when it could break the daily / max loss limit.
            var prop = user.Prop is { } rules
                ? PropGuard.Check(rules, user.RiskPercent, all.Where(s => s.Id != signal.Id && s.SentTo.Contains(user.ChatId)), now)
                : null;
            var (lots, risk) = PersonalLots(user, signal, prop?.RiskPct);
            var propNote = prop is null ? ""
                : prop.Ok ? L(lang, $"\n🏦 پراپ ({Html(user.Prop!.Firm)}): ریسک {prop.RiskPct:0.##}٪", $"\n🏦 Prop ({Html(user.Prop!.Firm)}): risk {prop.RiskPct:0.##}%")
                : "\n\n⛔ 🏦 <b>" + PropBot.Reason(prop.Reason, lang) + "</b>";
            if (await tg.SendToAsync(user.ChatId, NewSignal(signal, lang, lots, risk, expires) + propNote + note, ct, Kb(lang)))
            {
                sent.Add(user.ChatId);
                if (!free) signal.PaidBy.Add(user.ChatId); // given back if the limit order never fills
            }
            else
            {
                subs.Change(user.ChatId, s => { if (!free) s.Credits++; s.SignalsReceived--; s.Gone = true; });
                log.LogInformation("Could not deliver signal to {Chat}; marked as gone", user.ChatId);
            }
            await Task.Delay(50, ct); // stay far below Telegram's 30 messages a second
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
        if (signal.RefundDue && subs.Sales.RefundUntriggered)
        {
            refunded = [.. subs.RefundCredits(signal.PaidBy)];
            signal.CreditsRefunded = true;
            log.LogInformation("Signal #{Id} never filled: {Count} paid signals given back", signal.Id, refunded.Count);
        }
        foreach (var chatId in signal.SentTo.Distinct())
        {
            var lang = Lang(chatId);
            if (Change(oldStatus, oldTpHit, signal, lang) is not { } text) continue;
            var note = refunded.Contains(chatId)
                ? L(lang, $"\n\n🎁 این سیگنال باز نشد، پس <b>۱ سیگنال به حساب شما برگشت</b> (حالا {subs.Get(chatId)?.Credits} سیگنال دارید).",
                          $"\n\n🎁 This signal never opened, so <b>1 signal was given back</b> to you (you now have {subs.Get(chatId)?.Credits}).")
                : "";
            await tg.SendToAsync(chatId, Update(signal, text, lang) + note, ct);
            await Task.Delay(50, ct);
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
            case "/broadcast": return parts.Length >= 2 ? await BroadcastTextAsync(t[(t.IndexOf(' ') + 1)..], ct) : "بنویسید: <code>/broadcast متن پیام</code>";
            case "/sales": return SalesCommand(parts);
            case "/promo": return PromoAdmin(parts);
            case "/leaders": return LeadersAdmin(DateTime.UtcNow);
            default: return null;
        }
    }

    /// <summary>👑 → «📈 فعالیت کاربران»: summary and users who may leave, with gift buttons.</summary>
    /// <summary>Phase 47: the weekly sales report text.</summary>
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

    private async Task<string> BroadcastTextAsync(string message, CancellationToken ct)
    {
        var n = 0;
        foreach (var u in subs.All().Where(u => u.ChatId != AdminId && !u.Blocked && !u.Gone))
        {
            if (await tg.SendToAsync(u.ChatId, "📢 " + Html(message), ct, Kb(u.Lang))) n++;
            else subs.Change(u.ChatId, s => s.Gone = true);
            await Task.Delay(50, ct);
        }
        return $"✅ برای {n} کاربر فرستاده شد.";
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
                case "winback" when parts.Length == 3: s.WinBack = Switch(parts[2], s.WinBack); break;
                case "daily" when parts.Length == 3: s.VipDaily = Switch(parts[2], s.VipDaily); break;
                case "leaderboard" when parts.Length == 3: s.Leaderboard = Switch(parts[2], s.Leaderboard); break;
                case "prizes" when parts.Length >= 3:
                    var prizes = parts.Skip(2).Select(p => int.TryParse(p, out var n) ? n : -1).ToList();
                    if (prizes.Any(p => p is < 0 or > 1000) || prizes.Count > 10) { error = "جایزه‌ها: تا ۱۰ عدد بین ۰ و ۱۰۰۰، مثلاً prizes 10 5 3"; break; }
                    s.LeaderboardPrizes = prizes;
                    break;
                case "referral" when parts.Length == 3 && int.TryParse(parts[2], out var bonus): s.ReferralBonus = bonus; break;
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
        sb.AppendLine($"کانال عمومی: <b>{(s.ChannelTeaser ? "فقط خبر سیگنال + نتیجه" : "سیگنال کامل")}</b> (<code>/sales teaser on</code> · <code>off</code>)");
        sb.AppendLine($"برگشت سیگنال وقتی لیمیت باز نشد: <b>{OnOff(s.RefundUntriggered)}</b>");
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
