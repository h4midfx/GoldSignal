using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using GoldSignal.Core;
using Microsoft.Extensions.Options;

namespace GoldSignal.Web.Services;

/// <summary>
/// Answers commands sent to the bot (/status, /signal, /news, /sessions), in Dari.
/// Only the chat set in TelegramChatId gets answers; messages from anyone else are ignored.
/// </summary>
public sealed class TelegramBot(
    IHttpClientFactory httpFactory,
    TelegramNotifier notifier,
    MarketState state,
    SignalStore store,
    NewsService news,
    IOptions<AppOptions> options,
    BotSettings settings,
    ReportService reports,
    BacktestService backtest,
    SubscriberBot subscribers,
    JournalAdmin journalAdmin,
    MarketShadowService marketShadow,
    WalkForwardService walkForward,
    SupportDesk support,
    MembersGroup membersGroup,
    AutoTradeBot autoBot,
    PropBot propBot,
    UptimeService uptime,
    ICandleProvider prices,
    QuickSignalService quick,
    ILogger<TelegramBot> log) : BackgroundService
{
    private static readonly Dictionary<string, string> WhyDari = new()
    {
        ["OK"] = "✅ ستاپ آماده است",
        ["NOT_ENOUGH_DATA"] = "دیتای کافی نیست",
        ["MARKET_CLOSED"] = "بازار بسته است",
        ["NEWS"] = "به‌خاطر خبر مهم متوقف است",
        ["H1_NOT_ALIGNED"] = "روند ۱ ساعته هم‌جهت نیست",
        ["H4_AGAINST"] = "روند ۴ ساعته مخالف است",
        ["M15_NOT_ALIGNED"] = "ساختار ۱۵ دقیقه هم‌جهت نیست",
        ["NO_FRESH_BREAK"] = "شکست ساختار تازه‌ای نیست",
        ["NO_ENTRY_ZONE"] = "ناحیهٔ ورود (FVG/OB) پیدا نشد",
        ["INVALIDATED"] = "ستاپ باطل شد",
        ["SL_TOO_WIDE"] = "حد ضرر خیلی بزرگ است",
        ["PRICE_AWAY"] = "قیمت از ناحیهٔ ورود خیلی دور شده",
        ["LOW_SCORE"] = "امتیاز کم است",
        ["NO_SWEEP"] = "نقدینگی جمع نشده (Sweep نیست)",
        ["NOT_KILLZONE"] = "خارج از کیل‌زون",
        ["H4_NOT_ALIGNED"] = "روند ۴ ساعته هم‌جهت نیست",
    };

    private static readonly Dictionary<string, string> SessionsDari = new()
    {
        ["sydney"] = "سیدنی", ["tokyo"] = "توکیو", ["london"] = "لندن", ["newyork"] = "نیویورک",
        ["kz_asia"] = "🎯 کیل‌زون آسیا", ["kz_london"] = "🎯 کیل‌زون لندن", ["kz_newyork"] = "🎯 کیل‌زون نیویورک",
    };

    internal const string Help =
        "🤖 <b>منو</b> — از دکمه‌های پایین استفاده کنید یا بنویسید:\n\n" +
        "⚡ /quick — سیگنال سریع همین حالا (فقط برای شما)\n" +
        "📊 /status — تحلیل فعلی بازار\n" +
        "📈 /signal — آخرین سیگنال و وضعیت آن\n" +
        "⏰ /next — زمان بررسی بعدی و بهترین وقت سیگنال\n" +
        "📰 /news — خبرهای مهم دالر (۲۴ ساعت آینده)\n" +
        "🕐 /sessions — سشن‌های بازار\n" +
        "🛡 /risk — مدیریت ریسک حساب پراپ\n" +
        "📋 /report — گزارش امروز\n" +
        "🧪 /backtest — امتحان استراتژی روی تاریخچه\n" +
        "💱 /offset — یکی کردن قیمت با بروکر (FTMO، FundedNext)\n" +
        "📊 /score — نتیجهٔ واقعی از شروع تنظیمات فعلی\n" +
        "🗓 /week — گزارش هفته\n" +
        "🔒 /close — معامله را بستم (ثبت قیمت بستن)\n" +
        "📈 /analysis — نتیجه به تفکیک سشن، جهت و امتیاز\n" +
        "📓 /journal — پاک کردن ژورنال یا حذف سیگنال‌ها\n" +
        "📤 /export — فایل اکسل (CSV) همهٔ سیگنال‌ها\n" +
        "👑 /admin — فروش سیگنال، کاربران، هدیه دادن\n" +
        "⚙️ /settings — تنظیمات (انتخاب وقت: آلمان، کابل، ...)\n\n" +
        "سیگنال‌های جدید خودکار برای شما فرستاده می‌شوند؛ لازم نیست چیزی بنویسید.";

    // Buttons under the text box. Their text is matched in Answer().
    private const string BtnStatus = "📊 وضعیت بازار";
    private const string BtnSignal = "📈 آخرین سیگنال";
    private const string BtnNext = "⏰ سیگنال بعدی";
    private const string BtnNews = "📰 اخبار";
    private const string BtnSessions = "🕐 سشن‌ها";
    private const string BtnHelp = "❓ راهنما";
    private const string BtnSettings = "⚙️ تنظیمات";
    private const string BtnRisk = "🛡 ریسک";
    private const string BtnReport = "📋 گزارش روز";
    private const string BtnBacktest = "🧪 بک‌تست";
    private const string BtnClose = "🔒 معامله را بستم";
    private const string BtnAnalysis = "📈 تحلیل نتایج";
    private const string BtnQuick = "⚡ سیگنال سریع";

    internal static readonly string Keyboard = JsonSerializer.Serialize(new
    {
        keyboard = new[]
        {
            new[] { new { text = BtnQuick } },
            new[] { new { text = BtnStatus }, new { text = BtnSignal } },
            new[] { new { text = BtnNext }, new { text = BtnNews } },
            new[] { new { text = BtnClose }, new { text = BtnAnalysis } },
            new[] { new { text = BtnRisk }, new { text = BtnReport } },
            new[] { new { text = BtnBacktest }, new { text = BtnSessions } },
            new[] { new { text = BtnJournal }, new { text = AutoTradeBot.Button[0] } },
            new[] { new { text = BtnSales }, new { text = BtnMore } },
            new[] { new { text = BtnSettings }, new { text = BtnHelp } },
        },
        resize_keyboard = true,
        is_persistent = true,
    });

    private const string Description =
        "🟡 ربات سیگنال طلا (XAUUSD) — تایم ۱۵ دقیقه، روش SMC\n\n" +
        "ربات هر ۱۵ دقیقه بازار را بررسی می‌کند و وقتی ستاپ خوب پیدا شود، سیگنال خرید یا فروش (مارکت یا لیمیت) با حد ضرر و ۳ حد سود می‌فرستد.\n\n" +
        "🎁 بعد از Start چند سیگنال آزمایشی رایگان می‌گیرید.\n" +
        "💎 سیگنال بیشتر: با Telegram Stars یا کریپتو (/buy)\n" +
        "📊 نتیجهٔ واقعی ربات همیشه قابل دیدن است (/score)\n\n" +
        "⚠️ مشورهٔ مالی نیست. معامله با طلا ریسک بالا دارد.";

    private const string ShortDescription = "سیگنال طلا XAUUSD — تایم ۱۵ دقیقه، روش SMC، با حد ضرر و حد سود. /help";

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var o = options.Value;
        if (!notifier.IsConfigured) return;

        var http = httpFactory.CreateClient("telegram-poll");
        var baseUrl = $"https://api.telegram.org/bot{o.TelegramBotToken}/";
        var started = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long offset = 0;

        try { await RegisterCommandsAsync(http, baseUrl, ct); }
        catch (OperationCanceledException) { return; } // app is shutting down
        backtest.Completed += () => _ = notifier.SendTextAsync(
            backtest.Error is { } err ? "❌ بک‌تست ناموفق بود: " + WebUtility.HtmlEncode(err) : reports.BacktestText(), CancellationToken.None, Keyboard);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var doc = JsonDocument.Parse(await http.GetStringAsync($"{baseUrl}getUpdates?timeout=50&offset={offset}", ct));
                foreach (var update in doc.RootElement.GetProperty("result").EnumerateArray())
                {
                    offset = update.GetProperty("update_id").GetInt64() + 1;
                    if (update.TryGetProperty("callback_query", out var cb))
                    {
                        await HandleButtonAsync(http, baseUrl, cb, ct);
                        continue;
                    }
                    if (update.TryGetProperty("my_chat_member", out var member))
                    {
                        await membersGroup.OnMyChatMemberAsync(member, ct); // Phase 51: bot added to a group
                        continue;
                    }
                    if (update.TryGetProperty("pre_checkout_query", out var checkout))
                    {
                        await subscribers.HandlePreCheckoutAsync(checkout, ct);
                        continue;
                    }
                    if (!update.TryGetProperty("message", out var msg)) continue;
                    var isPayment = msg.TryGetProperty("successful_payment", out _);
                    // Old messages are skipped after a restart, but a payment must never be lost.
                    if (!isPayment && msg.GetProperty("date").GetInt64() < started) continue;
                    var chatId = msg.GetProperty("chat").GetProperty("id").GetInt64().ToString(CultureInfo.InvariantCulture);
                    if (chatId != o.TelegramChatId || isPayment)
                    {
                        // Everyone else (and payments, also the admin's own test payments): the public subscriber bot.
                        await subscribers.HandleUserMessageAsync(msg, ct);
                        continue;
                    }
                    var text = msg.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
                    var messageId = msg.TryGetProperty("message_id", out var mid) ? mid.GetInt64() : 0;
                    await AdminTextAsync(text, messageId, ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Telegram polling failed; retrying");
                try { await Task.Delay(TimeSpan.FromSeconds(10), ct); } catch (OperationCanceledException) { break; }
            }
        }
    }

    /// <summary>Sets the command menu and the bot's description ("What can this bot do?") in Telegram.</summary>
    private async Task RegisterCommandsAsync(HttpClient http, string baseUrl, CancellationToken ct)
    {
        await PostAsync(http, baseUrl + "setMyCommands", new
        {
            commands = new[]
            {
                new { command = "status", description = "📊 تحلیل فعلی بازار" },
                new { command = "signal", description = "📈 آخرین سیگنال" },
                new { command = "next", description = "⏰ زمان بررسی و سیگنال بعدی" },
                new { command = "news", description = "📰 خبرهای مهم دالر" },
                new { command = "sessions", description = "🕐 سشن‌های بازار" },
                new { command = "risk", description = "🛡 مدیریت ریسک پراپ" },
                new { command = "report", description = "📋 گزارش روز" },
                new { command = "backtest", description = "🧪 بک‌تست استراتژی" },
                new { command = "offset", description = "💱 قیمت بروکر (FTMO، FundedNext)" },
                new { command = "score", description = "📊 نتیجهٔ واقعی سیگنال‌ها" },
                new { command = "week", description = "🗓 گزارش هفته" },
                new { command = "close", description = "🔒 معامله را بستم (ثبت قیمت)" },
                new { command = "analysis", description = "📈 نتیجه به تفکیک سشن و امتیاز" },
                new { command = "export", description = "📤 فایل CSV سیگنال‌ها" },
                new { command = "admin", description = "👑 فروش و کاربران" },
                new { command = "settings", description = "⚙️ تنظیمات (وقت)" },
                new { command = "help", description = "❓ راهنما و منو" },
            },
            // The full menu only in your own chat; everyone else sees the public menu below.
            scope = new { type = "chat", chat_id = long.Parse(options.Value.TelegramChatId, CultureInfo.InvariantCulture) },
        }, ct);
        await PostAsync(http, baseUrl + "setMyCommands", new
        {
            commands = new[]
            {
                new { command = "start", description = "🟡 شروع و سیگنال آزمایشی رایگان" },
                new { command = "buy", description = "💎 خرید سیگنال (Stars یا کریپتو)" },
                new { command = "me", description = "👤 سیگنال‌های باقی‌مانده" },
                new { command = "signal", description = "📈 آخرین سیگنال من" },
                new { command = "score", description = "📊 نتیجهٔ واقعی ربات" },
                new { command = "history", description = "📜 همهٔ سیگنال‌ها با برد و باخت" },
                new { command = "invite", description = "🎁 دعوت دوستان، سیگنال رایگان" },
                new { command = "promo", description = "🏷 کد تخفیف" },
                new { command = "paysupport", description = "🆘 کمک برای پرداخت" },
                new { command = "help", description = "❓ راهنما" },
            },
        }, ct);
        // Users whose Telegram app is in English see the same menu in English.
        await PostAsync(http, baseUrl + "setMyCommands", new
        {
            commands = new[]
            {
                new { command = "start", description = "🟡 Start and free test signals" },
                new { command = "buy", description = "💎 Buy signals (Stars or crypto)" },
                new { command = "me", description = "👤 Signals left" },
                new { command = "signal", description = "📈 My last signal" },
                new { command = "score", description = "📊 The bot's real results" },
                new { command = "history", description = "📜 Every signal, wins and losses" },
                new { command = "invite", description = "🎁 Invite friends, free signals" },
                new { command = "promo", description = "🏷 Promo code" },
                new { command = "paysupport", description = "🆘 Help with payments" },
                new { command = "help", description = "❓ Help" },
            },
            language_code = "en",
        }, ct);
        await PostAsync(http, baseUrl + "setMyDescription", new { description = Description }, ct);
        await PostAsync(http, baseUrl + "setMyShortDescription", new { short_description = ShortDescription }, ct);
    }

    /// <summary>Posts to Telegram, trying up to 3 times on network errors (short connection drops happen).</summary>
    private async Task PostAsync(HttpClient http, string url, object body, CancellationToken ct)
    {
        var name = url[(url.LastIndexOf('/') + 1)..];
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                using var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
                using var response = await http.PostAsync(url, content, ct);
                if (!response.IsSuccessStatusCode)
                    log.LogWarning("Telegram {Name} returned {Status}: {Body}", name, response.StatusCode, await response.Content.ReadAsStringAsync(ct));
                return;
            }
            catch (HttpRequestException ex) when (attempt < 3)
            {
                log.LogInformation("Telegram {Name} failed ({Message}); trying again", name, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(5 * attempt), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "Telegram {Name} failed", name);
                return;
            }
        }
    }

    internal string Answer(string text) => ReplyTo(text).Text;

    /// <summary>The CSV export as UTF-8 with a byte-order mark, so Excel opens it correctly.</summary>
    internal static byte[] ExportCsv(IEnumerable<Signal> signals) =>
        [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(Analytics.Csv(signals))];

    // After "I closed it" was tapped: the signal whose close price the next message gives.
    private long? _awaitingCloseId;

    /// <summary>Like Reply, but first takes a close price when the bot just asked for one.</summary>
    // Admin buttons that open panels of inline buttons (everything works without typing commands).
    private const string BtnJournal = "📓 ژورنال";
    private const string BtnSales = "👑 فروش و کاربران";
    private const string BtnMore = "📊 گزارش‌ها و فایل";

    /// <summary>A command the next admin message completes, after a «reply» question (e.g. "/give" → "/give @ali 10").</summary>
    private string? _askPrefix;

    private static readonly Dictionary<string, (string Question, string Example)> Asks = new()
    {
        ["/give"] = ("🎁 به چه کسی و چه چیزی؟ <code>@username 10</code> (سیگنال)، <code>@username 30d</code> (روز VIP) یا <code>@username unlimited</code>", "@username 10"),
        ["/take"] = ("➖ از چه کسی چند سیگنال گرفته شود؟ <code>@username 5</code>", "@username 5"),
        ["/block"] = ("⛔ چه کسی بلاک شود؟ <code>@username</code> یا شمارهٔ چت", "@username"),
        ["/unblock"] = ("✅ چه کسی آزاد شود؟ <code>@username</code> یا شمارهٔ چت", "@username"),
        ["/broadcast"] = ("📢 متن پیام برای همهٔ کاربران را بنویسید:", "پیام…"),
        ["/broadcast vip"] = ("👑 متن پیام فقط برای VIPها:", "پیام…"),
        ["/broadcast trial"] = ("🎟 متن پیام فقط برای کاربران آزمایشی (هرگز نخریده):", "پیام…"),
        ["/broadcast paying"] = ("💳 متن پیام برای همهٔ خریداران:", "پیام…"),
        ["/broadcast inactive"] = ("😴 متن پیام برای کاربران غیرفعال (۱۴ روز):", "پیام…"),
        ["/refund"] = ("↩️ شناسهٔ پرداخت Stars برای برگرداندن؟", "charge id"),
        ["/promo add"] = ("🏷 کد جدید: <code>GOLD5 5 100</code> (کد، سیگنال یا 7d، تعداد نفر)", "GOLD5 5 100"),
        ["/promo del"] = ("🗑 کدام کد پاک شود؟", "GOLD5"),
        ["/group community"] = ("💬 لینک گروه گفتگوی عمومی (https://t.me/…):", "https://t.me/your_group"),
        ["/sales prizes"] = ("🏆 جایزهٔ نفر اول، دوم، سوم… (سیگنال رایگان) را بفرستید، مثلاً <code>10 5 3</code>:", "10 5 3"),
        ["/sales"] = ("✏️ چه چیزی تغییر کند؟ مثلاً <code>trial 5</code>، <code>on</code>، <code>off</code>، <code>wallet آدرس</code>، <code>support @name</code>، <code>referral 3</code>، <code>teaser on</code>", "trial 5"),
        ["/offset broker"] = ("💱 قیمت فعلی طلا روی چارت بروکر شما؟ (مثلاً 3667.20)", "3667.20"),
    };

    /// <summary>Every message from the admin: answers to questions, the keyboard buttons, then commands.</summary>
    private async Task AdminTextAsync(string text, long messageId, CancellationToken ct)
    {
        var adminId = long.Parse(options.Value.TelegramChatId, CultureInfo.InvariantCulture);
        if (await autoBot.HandleTextAsync(adminId, messageId, text, ct)) return;
        if (await propBot.HandleTextAsync(adminId, text, ct)) return;
        if (support.TakeAdminReply() is { } replyTo)
        {
            if (!text.TrimStart().StartsWith('/') && !IsKeyboardButton(text.Trim()))
            {
                await notifier.SendTextAsync(await subscribers.SupportAnswerAsync(replyTo, text, ct), ct, Keyboard);
                return;
            }
        }
        var trimmed = text.Trim();
        if (_askPrefix is { } prefix)
        {
            _askPrefix = null;
            if (!trimmed.StartsWith('/') && !IsKeyboardButton(trimmed)) text = trimmed = prefix + " " + trimmed;
        }
        switch (trimmed)
        {
            case BtnJournal:
                var (jt, jm) = journalAdmin.Panel();
                await notifier.SendTextAsync(jt, ct, jm);
                return;
            case BtnSales:
                await notifier.SendTextAsync(await subscribers.AdminCommandAsync("/admin", ct) ?? "", ct, SalesMenu());
                return;
            case BtnMore:
                await notifier.SendTextAsync("📊 <b>گزارش‌ها و فایل</b>", ct, MoreMenu());
                return;
            case BtnQuick or "/quick":
                await QuickAsync(ct);
                return;
        }
        if (AutoTradeBot.Button.Contains(trimmed))
        {
            await autoBot.ShowPanelAsync(adminId, ct);
            return;
        }
        if (await subscribers.AdminCommandAsync(text, ct) is { } adminReply)
        {
            await notifier.SendTextAsync(adminReply, ct, Keyboard);
            return;
        }
        if (trimmed.StartsWith("/payments", StringComparison.OrdinalIgnoreCase)) return;
        var (reply, markup) = ReplyTo(text);
        await notifier.SendTextAsync(reply, ct, markup);
        if (trimmed.StartsWith("/export", StringComparison.OrdinalIgnoreCase))
            await notifier.SendPrivateDocumentAsync(ExportCsv(store.GetAll()),
                $"goldsignal-{DateTime.UtcNow:yyyy-MM-dd}.csv", "📤 همهٔ سیگنال‌ها (وقت‌ها به UTC)", ct);
        if (trimmed.StartsWith("/backup", StringComparison.OrdinalIgnoreCase))
            await uptime.SendAsync(notifier, uptime.ZipNow(), DateTime.UtcNow, ct);
    }

    private static bool IsKeyboardButton(string text) =>
        text is BtnQuick or BtnStatus or BtnSignal or BtnNext or BtnNews or BtnSessions or BtnHelp or BtnSettings or BtnRisk or BtnReport
            or BtnBacktest or BtnClose or BtnAnalysis or BtnJournal or BtnSales or BtnMore || AutoTradeBot.Button.Contains(text);

    private static object B(string text, string data) => new { text, callback_data = data };

    private static string SalesMenu() => JsonSerializer.Serialize(new
    {
        inline_keyboard = new[]
        {
            new[] { B("👥 کاربران", "cmd:/users"), B("📈 فعالیت و در خطر رفتن", "cmd:/activity"), B("💳 پرداخت‌ها", "cmd:/payments") },
            new[] { B("💬 پیام‌های پشتیبانی", "cmd:/tickets"), B("📊 گزارش فروش هفته", "cmd:/salesweek") },
            new[] { B("👥 گروه تلگرام", "cmd:/group") },
            new[] { B("⚙️ تنظیمات فروش", "cmd:/sales"), B("✏️ تغییر تنظیمات", "ask:/sales") },
            new[] { B("🎁 هدیه / دسترسی رایگان", "ask:/give"), B("➖ کم کردن سیگنال", "ask:/take") },
            new[] { B("⛔ بلاک", "ask:/block"), B("✅ آزاد کردن", "ask:/unblock") },
            new[] { B("🏷 کدهای تخفیف", "cmd:/promo list"), B("➕ کد جدید", "ask:/promo add"), B("🗑 حذف کد", "ask:/promo del") },
            new[] { B("📢 پیام به همه", "ask:/broadcast"), B("↩️ برگرداندن Stars", "ask:/refund") },
            new[] { B("👑 پیام VIP", "ask:/broadcast vip"), B("🎟 پیام آزمایشی", "ask:/broadcast trial") },
            new[] { B("💳 پیام خریداران", "ask:/broadcast paying"), B("😴 پیام غیرفعال‌ها", "ask:/broadcast inactive") },
            new[] { B("🔁 برگشت سیگنال باز‌نشده", "cmd:/sales refund toggle"), B("📊 پیام برگشت مشتری", "cmd:/sales winback toggle") },
            new[] { B("☀️ خلاصهٔ صبح VIP", "cmd:/sales daily toggle"), B("📣 کانال: خبر / کامل", "cmd:/sales teaser toggle") },
            new[] { B("🏆 جدول دعوت این ماه", "cmd:/leaders"), B("🏆 روشن / خاموش", "cmd:/sales leaderboard toggle"), B("✏️ جایزه‌ها", "ask:/sales prizes") },
            new[] { B("🌙 جمع‌بندی شب", "cmd:/sales dailyclose toggle"), B("🏆 بهترین هفته در کانال", "cmd:/sales weeklybest toggle") },
            new[] { B("🎁 تخفیف خودکار ۲۰٪", "cmd:/sales discount 20"), B("🎁 تخفیف خاموش", "cmd:/sales discount 0"), B("🤖 چک کریپتو", "cmd:/sales autocrypto toggle") },
        },
    });

    private static string MoreMenu() => JsonSerializer.Serialize(new
    {
        inline_keyboard = new[]
        {
            new[] { B("📊 نتیجهٔ واقعی", "cmd:/score"), B("🗓 گزارش هفته", "cmd:/week") },
            new[] { B("📤 فایل CSV همهٔ سیگنال‌ها", "cmd:/export"), B("💾 پشتیبان همین حالا", "cmd:/backup") },
            new[] { B("💱 قیمت بروکر", "cmd:/offset"), B("💱 تنظیم با قیمت بروکر", "ask:/offset broker") },
            new[] { B("🧪 اجرای بک‌تست", "cmd:/backtest run"), B("🌑 BTC و بازار سایه‌ای", "cmd:/markets") },
            new[] { B("⚙️ تنظیمات استراتژی", "cmd:/strategy"), B("🪙 سیگنال کریپتو", "cmd:/crypto") },
            new[] { B("🧪 SMC در برابر لندن", "cmd:/compare"), B("⏸ توقف / ادامهٔ سیگنال‌ها", "cmd:/pause") },
            new[] { B("🔬 چک ماهانهٔ استراتژی (همین حالا)", "cmd:/walkforward"), B("🧹 ستاپ‌های ضعیف", "cmd:/weak") },
            new[] { B("🌐 چک اینترنت ربات", "cmd:/net") },
        },
    });

    internal (string Text, string Markup) ReplyTo(string text)
    {
        if (_awaitingCloseId is { } id)
        {
            _awaitingCloseId = null;
            if (TryPrice(text.Trim(), out var price))
            {
                var (msg, sig) = reports.RecordClose(id, price, DateTime.UtcNow);
                return (msg, sig is null ? Keyboard : TelegramNotifier.ClosedButtons(id));
            }
        }
        return Reply(text);
    }

    /// <summary>Reads a price typed as 3745.20, 3745,20 or with Dari/Arabic digits.</summary>
    public static bool TryPrice(string text, out double price)
    {
        var sb = new StringBuilder();
        foreach (var ch in text.Trim())
        {
            if (ch is >= '۰' and <= '۹') sb.Append((char)('0' + (ch - '۰')));
            else if (ch is >= '٠' and <= '٩') sb.Append((char)('0' + (ch - '٠')));
            else if (ch is ',' or '٫' or '.') sb.Append('.');
            else sb.Append(ch);
        }
        return double.TryParse(sb.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out price) && price > 0;
    }

    /// <summary>
    /// /close → which trades can be closed, with buttons. /close 2 3745.20 → saves it.
    /// /close 3745.20 → for the newest open trade. /close 2 undo → removes your close.
    /// </summary>
    private (string, string) CloseCommand(string t)
    {
        var parts = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var list = reports.Closable();
        if (parts.Length == 3 && long.TryParse(parts[1].TrimStart('#'), out var id3))
        {
            if (parts[2] is "undo" or "پاک") return (reports.UndoClose(id3), Keyboard);
            if (TryPrice(parts[2], out var p3)) return Saved(reports.RecordClose(id3, p3, DateTime.UtcNow));
        }
        if (parts.Length == 2 && TryPrice(parts[1], out var p2))
        {
            if (list.Count == 0) return ("📭 معاملهٔ بازی برای بستن نیست.", Keyboard);
            return Saved(reports.RecordClose(list[0].Id, p2, DateTime.UtcNow));
        }
        if (list.Count == 0) return ("📭 معاملهٔ بازی برای بستن نیست.\nبعداً: <code>/close شماره قیمت</code> مثلاً <code>/close 3 3745.20</code>", Keyboard);
        var sb = new StringBuilder("🔒 <b>کدام معامله را بستید؟</b>\nدکمه را بزنید، بعد قیمت بستن را بفرستید.\nیا بنویسید: <code>/close شماره قیمت</code>\n\n");
        foreach (var s in list)
            sb.AppendLine($"#{s.Id} {(s.Side == Side.Buy ? "خرید" : "فروش")} از {P(s.Entry)} — {StatusDari(s)}");
        var markup = JsonSerializer.Serialize(new
        {
            inline_keyboard = list.Select(s => new[] { new { text = $"🔒 #{s.Id} {(s.Side == Side.Buy ? "خرید" : "فروش")} {P(s.Entry)}", callback_data = $"close:{s.Id}" } }),
        });
        return (sb.ToString(), markup);

        (string, string) Saved((string Text, Signal? Sig) r) => (r.Text, r.Sig is null ? Keyboard : TelegramNotifier.ClosedButtons(r.Sig.Id));
    }

    private static string StatusDari(Signal s) => s.Status switch
    {
        SignalStatus.Pending => "لیمیت پر نشده",
        SignalStatus.Active => s.TpHit > 0 ? $"باز، TP{s.TpHit} خورده" : "باز",
        SignalStatus.Closed => $"ربات بست ({(s.ResultR ?? 0).ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R)",
        _ => "تمام شده",
    };

    /// <summary>The answer to a message, and the buttons to show with it.</summary>
    internal (string Text, string Markup) Reply(string text)
    {
        var t = text.Trim();
        var command = t.Split(' ', '@')[0].ToLowerInvariant();
        return (command, t) switch
        {
            ("/status", _) or (_, BtnStatus) => (Status(), Keyboard),
            ("/signal", _) or (_, BtnSignal) => (LastSignal(), Keyboard),
            ("/next", _) or (_, BtnNext) => (Next(), Keyboard),
            ("/news", _) or (_, BtnNews) => (News(), Keyboard),
            ("/sessions", _) or (_, BtnSessions) => (Sessions(), Keyboard),
            ("/settings", _) or (_, BtnSettings) => (SettingsText(), ZonePicker()),
            ("/risk", _) or (_, BtnRisk) => (RiskCommand(t), Keyboard),
            ("/offset", _) => (OffsetCommand(t), Keyboard),
            ("/score", _) => (reports.ScoreText(), Keyboard),
            ("/markets", _) => marketShadow.Command(text),
            ("/walkforward", _) => (walkForward.Command(t), Keyboard),
            ("/weak", _) => walkForward.WeakCommand(t),
            ("/strategy", _) => StrategyAdmin.Command(t, settings, options.Value.Signals),
            ("/crypto", _) => StrategyAdmin.Crypto(t, settings, marketShadow),
            ("/week", _) => (reports.WeeklyReport(DateTime.UtcNow), Keyboard),
            ("/close", _) => CloseCommand(t),
            (_, BtnClose) => CloseCommand("/close"),
            ("/analysis", _) or (_, BtnAnalysis) => (reports.AnalysisText(), Keyboard),
            ("/compare", _) => (reports.CompareText(DateTime.UtcNow), Keyboard),
            ("/export", _) => ("📤 فایل CSV همهٔ سیگنال‌ها را می‌فرستم…", Keyboard),
            ("/backup", _) => ("💾 پشتیبان کامل را می‌سازم و می‌فرستم…", Keyboard),
            ("/activity", _) => subscribers.ActivityView(),
            ("/tickets", _) => support.Inbox(settings),
            ("/group", _) => membersGroup.Command(t),
            ("/salesweek", _) => (subscribers.SalesWeekText(DateTime.UtcNow), Keyboard),
            ("/journal", _) => JournalCommand(t),
            ("/report", _) or (_, BtnReport) => (reports.DailyReport(DateTime.UtcNow), Keyboard),
            ("/backtest", _) or (_, BtnBacktest) => (BacktestCommand(t), Keyboard),
            _ => (Help, Keyboard),
        };
    }

    private (string, string) JournalCommand(string t)
    {
        var (text, markup) = journalAdmin.Command(t);
        return (text, markup ?? Keyboard);
    }

    private string RiskCommand(string text)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 3 && parts[0].StartsWith("/risk", StringComparison.OrdinalIgnoreCase)
            ? reports.ChangeRisk(parts[1], parts[2])
            : reports.RiskText();
    }

    /// <summary>
    /// "/offset" shows the broker price difference; "/offset 2.5" sets it; "/offset broker 3667.20"
    /// works it out from the price on the trader's broker chart right now.
    /// </summary>
    private string OffsetCommand(string text)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        double? appPrice = state.Candles.Count > 0 ? state.Candles[^1].Close : null;
        static bool Num(string v, out double d) =>
            double.TryParse(v.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out d);

        string? error = null;
        if (parts.Length >= 3 && parts[1].Equals("broker", StringComparison.OrdinalIgnoreCase) && Num(parts[2], out var broker))
        {
            if (appPrice is null) return "⏳ هنوز قیمتی نیست. چند دقیقه بعد دوباره امتحان کنید.";
            error = settings.SetPriceOffset(settings.PriceOffset + broker - appPrice.Value);
        }
        else if (parts.Length >= 2 && Num(parts[1], out var value))
        {
            error = settings.SetPriceOffset(value);
        }
        else if (parts.Length >= 2)
        {
            error = "عدد درست نیست";
        }
        if (error is not null) return "❌ " + error;

        var changed = parts.Length >= 2;
        return (changed ? "✅ ذخیره شد — از بررسی بعدی (حداکثر ۱۵ دقیقه) اعمال می‌شود.\n\n" : "") +
               "💱 <b>قیمت بروکر شما</b>\n" +
               $"قیمت این برنامه (آخرین کندل): <code>{(appPrice is { } p ? P(p) : "—")}</code>\n" +
               $"اختلاف فعلی: <code>{settings.PriceOffset.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture)}$</code>\n\n" +
               "قیمت هر بروکر (FTMO، FundedNext …) کمی فرق دارد. برای یکی کردن:\n" +
               "قیمت فعلی طلا را از چارت بروکر بخوانید و بنویسید:\n" +
               "<code>/offset broker 3667.20</code>\n" +
               "یا اختلاف را مستقیم بنویسید: <code>/offset 2.5</code>\n" +
               "بعد از آن، همهٔ سیگنال‌ها، حد ضرر، حد سود و چارت به قیمت بروکر شما هستند.";
    }

    private string BacktestCommand(string text)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2 && parts[1].Equals("run", StringComparison.OrdinalIgnoreCase))
        {
            return backtest.Start()
                ? "🧪 بک‌تست شروع شد: دانلود چند ماه تاریخچهٔ طلا و امتحان استراتژی. چند دقیقه طول می‌کشد؛ نتیجه را برایتان می‌فرستم."
                : reports.BacktestText();
        }
        return reports.BacktestText();
    }

    private string SettingsText() =>
        "⚙️ <b>تنظیمات</b>\n\n" +
        $"🕐 زمان ربات: <b>{settings.Label}</b> (الان {settings.Time(DateTime.UtcNow)})\n\n" +
        $"💱 اختلاف قیمت با بروکر: {settings.PriceOffset.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture)}$ (تغییر با /offset)\n\n" +
        "همهٔ ساعت‌ها در پیام‌های ربات به این وقت نشان داده می‌شوند. برای تغییر، یکی را انتخاب کنید:";

    /// <summary>Buttons inside the message, one per time zone; the current one is marked ✅.</summary>
    private string ZonePicker()
    {
        var current = settings.Current.Id;
        var rows = BotSettings.Zones
            .Select(z => new { text = (z.Id == current ? "✅ " : "") + z.Button, callback_data = "tz:" + z.Id })
            .Chunk(2)
            .ToArray();
        return JsonSerializer.Serialize(new { inline_keyboard = rows });
    }

    /// <summary>Saves "took it / skipped it" from the buttons under a signal.</summary>
    private (string Note, string Markup)? JournalTap(string data)
    {
        var parts = data.Split(':');
        if (parts.Length != 2 || !long.TryParse(parts[1], out var id) || store.Get(id) is not { } sig) return null;
        switch (parts[0])
        {
            case "take":
            case "skip":
                sig.Taken = parts[0] == "take";
                store.Update(sig);
                return (sig.Taken.Value ? "✅ ثبت شد: گرفتم" : "❌ ثبت شد: نگرفتم", TelegramNotifier.JournalDoneButton(id, sig.Taken.Value));
            case "undo":
                sig.Taken = null;
                store.Update(sig);
                return ("دوباره انتخاب کنید", TelegramNotifier.JournalButtons(id));
            default:
                return null;
        }
    }

    private async Task HandleButtonAsync(HttpClient http, string baseUrl, JsonElement cb, CancellationToken ct)
    {
        var id = cb.GetProperty("id").GetString();
        var from = cb.GetProperty("from").GetProperty("id").GetInt64().ToString(CultureInfo.InvariantCulture);
        var data = cb.TryGetProperty("data", out var d) ? d.GetString() ?? "" : "";
        string note = "";
        if (data.StartsWith("sp:") && from == options.Value.TelegramChatId && data.Split(':') is [_, "ai" or "as", var aiId] && int.TryParse(aiId, out var aiTicket))
        {
            note = await subscribers.SupportAiAsync(aiTicket, data.StartsWith("sp:as:"), ct); // Phase 75
        }
        else if (data.StartsWith("sp:") && from == options.Value.TelegramChatId && data.Split(':') is [_, "r" or "c", var spId] && int.TryParse(spId, out var ticketId))
        {
            if (data[3] == 'r')
            {
                support.StartAdminReply(ticketId);
                await notifier.SendTextAsync($"↩️ جواب برای #{ticketId} را بنویسید (پیام بعدی شما برای کاربر فرستاده می‌شود):", ct,
                    JsonSerializer.Serialize(new { force_reply = true }));
                note = "";
            }
            else note = support.Close(ticketId) is null ? "پیدا نشد" : $"✅ #{ticketId} بسته شد";
        }
        else if ((data.StartsWith("buy:") || data.StartsWith("pay:") || data.StartsWith("dc:") || data.StartsWith("sp:u:") || data.StartsWith("us:") || data.StartsWith("uj:") || data.StartsWith("m:") || data.StartsWith("ai:") || data.StartsWith("rt:"))
            && await subscribers.HandleCallbackAsync(long.Parse(from, CultureInfo.InvariantCulture), data, ct,
                cb.TryGetProperty("message", out var tapped) && tapped.TryGetProperty("message_id", out var tappedId) ? tappedId.GetInt64() : 0) is { } shopNote)
        {
            note = shopNote;
        }
        else if (data.StartsWith("pf:") && await propBot.HandleCallbackAsync(long.Parse(from, CultureInfo.InvariantCulture), data, ct) is { } propNote)
        {
            note = propNote;
        }
        else if (data.StartsWith("at:") && await autoBot.HandleCallbackAsync(long.Parse(from, CultureInfo.InvariantCulture), data, ct) is { } autoNote)
        {
            note = autoNote;
        }
        else if (from == options.Value.TelegramChatId && data.StartsWith("cmd:"))
        {
            await AdminTextAsync(data[4..], 0, ct); // an inline button that runs a command
        }
        else if (from == options.Value.TelegramChatId && data.StartsWith("ask:") && Asks.TryGetValue(data[4..], out var ask))
        {
            _askPrefix = data[4..];
            await notifier.SendTextAsync(ask.Question, ct, JsonSerializer.Serialize(new { force_reply = true, input_field_placeholder = ask.Example }));
        }
        else if (from == options.Value.TelegramChatId && data.StartsWith("jp:"))
        {
            // Journal panel buttons: ask before reset / delete / wipe, clear marks at once.
            var p = data.Split(':');
            var cmd = p[1] switch
            {
                "clr" when p.Length == 3 => "/journal clear " + p[2],
                "del" when p.Length == 3 => "/journal del " + p[2],
                "reset" => "/journal reset",
                "wipe" => "/journal wipe",
                _ => null,
            };
            if (cmd is not null)
            {
                var (jt, jm) = journalAdmin.Command(cmd);
                await notifier.SendTextAsync(jt, ct, jm ?? Keyboard);
            }
        }
        else if (from == options.Value.TelegramChatId && JournalTap(data) is { } journal)
        {
            note = journal.Note;
            if (cb.TryGetProperty("message", out var m))
                await PostAsync(http, baseUrl + "editMessageReplyMarkup", new
                {
                    chat_id = m.GetProperty("chat").GetProperty("id").GetInt64(),
                    message_id = m.GetProperty("message_id").GetInt64(),
                    reply_markup = JsonDocument.Parse(journal.Markup).RootElement,
                }, ct);
        }
        else if (from == options.Value.TelegramChatId && data.StartsWith("close:") && long.TryParse(data[6..], out var closeId)
                 && store.Get(closeId) is { } toClose)
        {
            _awaitingCloseId = closeId;
            note = "قیمت بستن را بفرستید";
            await notifier.SendTextAsync(
                $"🔒 معاملهٔ #{closeId} ({(toClose.Side == Side.Buy ? "خرید" : "فروش")} از {P(toClose.Entry)})\n" +
                "به چه قیمتی بستید؟ فقط عدد را بفرستید، مثلاً <code>" + P(toClose.Entry) + "</code>\n" +
                "(قیمت چارت بروکر خودتان)",
                ct, JsonSerializer.Serialize(new { force_reply = true, input_field_placeholder = "مثلاً " + P(toClose.Entry) }));
        }
        else if (from == options.Value.TelegramChatId && data.StartsWith("jr:") && journalAdmin.Confirmed(data) is { } journalReply)
        {
            note = "✅";
            if (cb.TryGetProperty("message", out var jm))
                await PostAsync(http, baseUrl + "editMessageReplyMarkup", new
                {
                    chat_id = jm.GetProperty("chat").GetProperty("id").GetInt64(),
                    message_id = jm.GetProperty("message_id").GetInt64(),
                    reply_markup = new { inline_keyboard = Array.Empty<object[]>() },
                }, ct);
            await notifier.SendTextAsync(journalReply, ct, Keyboard);
        }
        else if (from == options.Value.TelegramChatId && data.StartsWith("unclose:") && long.TryParse(data[8..], out var undoId))
        {
            note = "پاک شد";
            await notifier.SendTextAsync(reports.UndoClose(undoId), ct, Keyboard);
        }
        else if (from == options.Value.TelegramChatId && data.StartsWith("tz:") && settings.SetZone(data[3..]))
        {
            note = "✅ " + settings.Label;
            await notifier.SendTextAsync(
                $"✅ زمان ربات تغییر کرد: <b>{settings.Label}</b>\nساعت الان: {settings.Time(DateTime.UtcNow)}", ct, Keyboard);
        }
        // Tells Telegram the tap was handled, so the button stops loading.
        await PostAsync(http, baseUrl + "answerCallbackQuery", new { callback_query_id = id, text = note }, ct);
    }

    /// <summary>
    /// Nobody can know when the next signal comes, so this shows what can be known:
    /// the next check, the next killzone (when setups are most likely), news pauses, and market hours.
    /// </summary>
    private string Next()
    {
        var now = DateTime.UtcNow;
        var sb = new StringBuilder("⏰ <b>سیگنال بعدی</b>\n");
        sb.AppendLine("زمان دقیق سیگنال معلوم نیست؛ ربات هر ۱۵ دقیقه بازار را بررسی می‌کند و فقط وقتی ستاپ خوب باشد سیگنال می‌دهد.\n");

        if (!MarketClock.IsMarketOpen(now))
        {
            var open = now;
            for (var i = 0; i < 4 * 24 * 4 && !MarketClock.IsMarketOpen(open); i++)
                open = open.AddMinutes(15 - open.Minute % 15).AddSeconds(-open.Second);
            sb.AppendLine($"⛔ بازار بسته است. باز می‌شود: {settings.Day(open)} {settings.Time(open)} ({In(open - now)})");
            return sb.ToString();
        }

        var nextCheck = new DateTime(now.Ticks - now.Ticks % TimeSpan.FromMinutes(15).Ticks, DateTimeKind.Utc).AddMinutes(15).AddSeconds(20);
        sb.AppendLine($"🔄 بررسی بعدی: <b>{settings.Time(nextCheck)}</b> ({In(nextCheck - now)})");

        var killzones = MarketClock.Snapshot(now).Sessions
            .Where(w => w.IsKillzone && w.Key != "kz_asia")
            .OrderBy(w => w.StartUtc)
            .ToList();
        var current = killzones.FirstOrDefault(w => w.IsOpen);
        if (current is not null)
            sb.AppendLine($"🎯 الان {SessionsDari[current.Key].Replace("🎯 ", "")} است (بهترین وقت سیگنال) تا {settings.Time(current.EndUtc)}");
        var upcoming = killzones.FirstOrDefault(w => w.StartUtc > now);
        if (upcoming is not null)
            sb.AppendLine($"🎯 بعدی: {SessionsDari[upcoming.Key].Replace("🎯 ", "")} {settings.Time(upcoming.StartUtc)} – {settings.Time(upcoming.EndUtc)} ({In(upcoming.StartUtc - now)})");

        var s = options.Value.Signals;
        var nextNews = news.Events.Where(NewsFilter.IsHighImpactUsd)
            .FirstOrDefault(e => e.TimeUtc.AddMinutes(s.NewsBlackoutAfterMinutes) > now && e.TimeUtc < now.AddHours(24));
        if (nextNews is not null)
            sb.AppendLine($"📰 توقف به‌خاطر خبر: {settings.Time(nextNews.TimeUtc.AddMinutes(-s.NewsBlackoutBeforeMinutes))} – {settings.Time(nextNews.TimeUtc.AddMinutes(s.NewsBlackoutAfterMinutes))} ({WebUtility.HtmlEncode(nextNews.Title)})");

        if (store.GetOpen().Count > 0)
            sb.AppendLine("\n📌 یک سیگنال باز دارید؛ تا بسته شدن آن، سیگنال جدید داده نمی‌شود.");
        else if (state.Result is { } r)
            sb.AppendLine($"\nالان: خرید — {Why(r.BlockedReason ?? r.BuyReason)} | فروش — {Why(r.BlockedReason ?? r.SellReason)}");

        sb.Append($"\n(همه زمان‌ها به {settings.Label})");
        return sb.ToString();
    }

    private static string In(TimeSpan d)
    {
        var m = Math.Max(0, (int)Math.Ceiling(d.TotalMinutes));
        return m < 60 ? $"{m} دقیقه دیگر" : $"{m / 60} ساعت و {m % 60} دقیقه دیگر";
    }

    private string Status()
    {
        var r = state.Result;
        if (state.LastRunUtc is null || r is null) return "⏳ هنوز اولین بررسی تمام نشده. چند دقیقه بعد دوباره امتحان کنید.";
        var price = state.Candles.Count > 0 ? P(state.Candles[^1].Close) : "—";
        var sb = new StringBuilder();
        sb.AppendLine("📊 <b>تحلیل فعلی طلا XAUUSD</b>");
        sb.AppendLine($"قیمت: <code>{price}</code>");
        sb.AppendLine($"بازار: {(MarketClock.IsMarketOpen(DateTime.UtcNow) ? "باز ✅" : "بسته ⛔")}");
        sb.AppendLine();
        sb.AppendLine($"H4: {Trend(r.H4Trend)}");
        sb.AppendLine($"H1: {Trend(r.H1Trend)}");
        sb.AppendLine($"M15: {Trend(r.M15Trend)}");
        sb.AppendLine();
        sb.AppendLine($"خرید: {Why(r.BlockedReason ?? r.BuyReason)}");
        sb.AppendLine($"فروش: {Why(r.BlockedReason ?? r.SellReason)}");
        if (state.Blackout is { } b) sb.AppendLine($"\n📰 خبر مهم: {WebUtility.HtmlEncode(b.Title)} — {settings.Time(b.TimeUtc)}");
        // Phase 155: the other live markets (BTC…) — why there is (no) signal right now
        Dictionary<string, EngineResult> others;
        Dictionary<string, Candle> lasts;
        lock (state.OtherResults) { others = new(state.OtherResults); lasts = new(state.OtherLast); }
        var open = store.GetOpen();
        foreach (var (symbol, other) in others.OrderBy(o => o.Key))
            sb.Append('\n').Append(MarketWhy(symbol, other, lasts.TryGetValue(symbol, out var last) ? last : null,
                (prices as OffsetCandleProvider)?.SourceOf(symbol),
                open.Any(s => (s.Symbol ?? "").Equals(symbol, StringComparison.OrdinalIgnoreCase)),
                DateTime.UtcNow, options.Value.Signals, settings.Time));
        sb.AppendLine($"\nآخرین بررسی: {settings.Time(state.LastRunUtc.Value)} ({settings.Label})");
        return sb.ToString();
    }

    /// <summary>Phase 160: «⚡ quick signal» — computes right now and answers with a setup (plus chart) or why there is none.</summary>
    private async Task QuickAsync(CancellationToken ct)
    {
        QuickResult r;
        try { r = await quick.RunAsync(DateTime.UtcNow, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Quick signal failed");
            await notifier.SendTextAsync("❌ قیمت‌ها الان خوانده نشد. چند دقیقه بعد دوباره امتحان کنید.", ct, Keyboard);
            return;
        }
        if (r.Signal is { } sig)
        {
            try
            {
                var s = options.Value.Signals;
                var png = ChartImage.Render(r.Candles, sig, SmcOverview.Build(r.Candles, DateTime.UtcNow, s.SwingStrength, s.ProtectedStructure));
                await notifier.SendPhotoAsync(png, $"⚡ Q#{sig.Id} XAUUSD {(sig.Side == Side.Buy ? "BUY" : "SELL")}", ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Quick signal chart failed"); }
        }
        await notifier.SendTextAsync(QuickText(r, options.Value.Signals.MinScore, settings.Time, settings.Risk.Balance, settings.Risk.ContractSize), ct, Keyboard);
    }

    /// <summary>Phase 160: the quick signal text (admin only, Dari).</summary>
    public static string QuickText(QuickResult r, int normalMinScore, Func<DateTime, string> time, double equity = 0, double contract = 100)
    {
        var sb = new StringBuilder();
        var price = r.Candles.Count > 0 ? r.Candles[^1].Close : (double?)null;
        if (r.Signal is { } s)
        {
            var head = r.IsNew ? "⚡ <b>سیگنال سریع طلا</b>" : s.IsOpen ? "⚡ <b>سیگنال سریع باز</b> (هنوز تمام نشده)" : "⚡ <b>همان ستاپ قبلی</b>";
            sb.AppendLine($"{head} — Q#{s.Id}");
            sb.AppendLine($"{(s.Side == Side.Buy ? "🟢 خرید" : "🔴 فروش")} {(s.OrderType == OrderType.Market ? "مارکت" : "لیمیت")}");
            sb.AppendLine($"ورود: <code>{P(s.Entry)}</code>");
            sb.AppendLine($"حد ضرر: <code>{P(s.CurrentStop)}</code>");
            sb.AppendLine($"حد سود ۱/۲/۳: <code>{P(s.Tp1)}</code> / <code>{P(s.Tp2)}</code> / <code>{P(s.Tp3)}</code>");
            sb.AppendLine($"امتیاز: {s.Score}/100 (سیگنال معمولی: حداقل {normalMinScore})");
            if (s.Score < normalMinScore) sb.AppendLine("⚠️ ضعیف‌تر از سیگنال معمولی؛ با حجم کمتر.");
            sb.Append(TelegramNotifier.LotTable(equity, s.Entry, s.CurrentStop, contract));
            sb.AppendLine();
            sb.Append(Phases(s)).AppendLine(NextStep(s, price, time));
        }
        else
        {
            var e = r.Engine;
            sb.AppendLine("⚡ <b>الان ستاپ سریعی نیست</b>");
            if (price is { } p) sb.AppendLine($"قیمت: <code>{P(p)}</code>");
            sb.AppendLine($"H4: {Trend(e.H4Trend)} | H1: {Trend(e.H1Trend)} | M15: {Trend(e.M15Trend)}");
            sb.AppendLine($"خرید: {Why(e.BlockedReason ?? e.BuyReason)}");
            sb.AppendLine($"فروش: {Why(e.BlockedReason ?? e.SellReason)}");
            sb.Append("👉 ").AppendLine(Missing(e, QuickSignalService.QuickMinScore));
        }
        if (r.Blackout is { } b)
            sb.AppendLine($"\n📰 <b>خبر مهم:</b> {WebUtility.HtmlEncode(b.Title)} ساعت {time(b.TimeUtc)} — قیمت ممکن است تند حرکت کند.");
        var st = r.Stats;
        sb.AppendLine($"\n📊 سیگنال‌های سریع تا حالا: {st.Given}، بسته {st.Closed}، برد {st.Wins}، جمع {st.TotalR.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R");
        sb.Append("<i>فقط برای شما؛ برای اعضا فرستاده نمی‌شود. فقط در کیل‌زون لندن و نیویورک، حداقل امتیاز ").Append(QuickSignalService.QuickMinScore).Append(".</i>");
        return sb.ToString();
    }

    /// <summary>Phase 155: one market's state in short — price, source, trends, buy/sell reason, killzone, what is missing.</summary>
    public static string MarketWhy(string symbol, EngineResult r, Candle? last, string? source, bool hasOpenSignal, DateTime nowUtc,
        SignalSettings s, Func<DateTime, string> time)
    {
        var crypto = MarketClock.IsAlwaysOpen(symbol);
        var name = symbol.Replace("/", "") + (crypto && symbol.EndsWith("/USD", StringComparison.OrdinalIgnoreCase) ? "T" : "");
        var sb = new StringBuilder($"{(crypto ? "🪙" : "📈")} <b>{name}</b>");
        if (last is { } c) sb.Append($" — <code>{c.Close.ToString("0.##", CultureInfo.InvariantCulture)}</code>");
        if (source is not null) sb.Append($" ({WebUtility.HtmlEncode(source)})");
        sb.AppendLine();
        sb.AppendLine($"H4: {Trend(r.H4Trend)} | H1: {Trend(r.H1Trend)} | M15: {Trend(r.M15Trend)}");
        if (hasOpenSignal)
        {
            sb.AppendLine("📌 یک سیگنال باز دارد؛ تا بسته شدن آن، سیگنال جدیدی برای این بازار داده نمی‌شود.");
            return sb.ToString();
        }
        sb.AppendLine($"خرید: {Why(r.BlockedReason ?? r.BuyReason)}");
        sb.AppendLine($"فروش: {Why(r.BlockedReason ?? r.SellReason)}");
        if (s.KillzoneOnly && r.BlockedReason is null && crypto)
        {
            if (MarketClock.KillzoneByClock(nowUtc) is { } kz)
                sb.AppendLine($"🎯 الان {SessionsDari[kz].Replace("🎯 ", "")} است");
            else
            {
                var t = new DateTime(nowUtc.Ticks - nowUtc.Ticks % TimeSpan.FromMinutes(15).Ticks, DateTimeKind.Utc);
                for (var i = 0; i < 96 && MarketClock.KillzoneByClock(t) is null; i++) t = t.AddMinutes(15);
                if (MarketClock.KillzoneByClock(t) is { } next)
                    sb.AppendLine($"🎯 کیل‌زون بعدی: {SessionsDari[next].Replace("🎯 ", "")} از {time(t)}");
            }
        }
        sb.Append("👉 ").AppendLine(Missing(r, s.MinScore));
        return sb.ToString();
    }

    /// <summary>The one thing that is missing for a signal, in plain words.</summary>
    public static string Missing(EngineResult r, int minScore)
    {
        if (r.Signal is not null) return "ستاپ آماده است ✅";
        if (r.BlockedReason is { } b) return b switch
        {
            "NEWS" => "صبر تا تمام شدن توقف خبر.",
            "MARKET_CLOSED" => "صبر تا باز شدن بازار.",
            _ => Why(b),
        };
        var codes = new[] { r.BuyReason, r.SellReason }.Where(c => c is not null).Select(c => c!).ToList();
        if (codes.FirstOrDefault(c => c.StartsWith("LOW_SCORE")) is { } low && low.Split(':') is [_, var sc])
            return $"ستاپ هست ولی امتیاز {sc} از ۱۰۰ است؛ حداقل {minScore} لازم است.";
        if (codes.Any(c => c == "NOT_KILLZONE")) return "ستاپ نزدیک است، فقط باید کیل‌زون لندن یا نیویورک شروع شود.";
        if (codes.Count > 0 && codes.All(c => c is "H1_NOT_ALIGNED" or "M15_NOT_ALIGNED" or "H4_AGAINST" or "H4_NOT_ALIGNED"))
            return "روندها با هم یکی نیستند؛ صبر تا ۱۵ دقیقه و ۱ ساعته هم‌جهت شوند.";
        return "هنوز ستاپ کامل نیست؛ ربات هر ۱۵ دقیقه دوباره بررسی می‌کند.";
    }

    private string LastSignal()
    {
        var s = store.GetRecent(1).FirstOrDefault();
        if (s is null) return "هنوز سیگنالی داده نشده. وقتی ستاپ خوبی پیدا شود، خودکار فرستاده می‌شود.";
        var status = s.Status switch
        {
            SignalStatus.Pending => "⏳ در انتظار ورود",
            SignalStatus.Active => s.TpHit > 0 ? $"🟢 فعال — حد سود {s.TpHit} رسیده" : "🟢 فعال",
            SignalStatus.Closed => "بسته شد",
            SignalStatus.Expired => "⌛ منقضی شد",
            _ => "لغو شد",
        };
        var result = s.ResultR is { } r ? $"\nنتیجه: {r.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R" : "";
        double? price = state.Candles.Count > 0 ? state.Candles[^1].Close : null;
        return $"📈 <b>آخرین سیگنال</b>\n" +
               $"{(s.Side == Side.Buy ? "🟢 خرید" : "🔴 فروش")} #{s.Id} — {(s.OrderType == OrderType.Market ? "مارکت" : "لیمیت")}\n" +
               $"زمان: {settings.Day(s.CreatedUtc)} {settings.Time(s.CreatedUtc)} ({settings.Label})\n" +
               $"ورود: <code>{P(s.Entry)}</code>\n" +
               $"حد ضرر فعلی: <code>{P(s.CurrentStop)}</code>\n" +
               $"حد سود ۱/۲/۳: <code>{P(s.Tp1)}</code> / <code>{P(s.Tp2)}</code> / <code>{P(s.Tp3)}</code>\n" +
               (price is { } p ? $"قیمت الان: <code>{P(p)}</code>\n" : "") +
               $"وضعیت: {status}{result}\n\n" +
               Phases(s) + "\n" + NextStep(s, price, settings.Time);
    }

    /// <summary>The life of a signal as a checklist: ✅ done, 👉 now, ⚪ still to come.</summary>
    public static string Phases(Signal s)
    {
        // Phases: 0 entry, 1 trade active, 2 TP1, 3 TP2, 4 TP3.
        var neverFilled = s.Status != SignalStatus.Pending && s.FilledUtc is null;
        var done = s.Status == SignalStatus.Pending || neverFilled ? 0 : 2 + s.TpHit;
        int? current = s.IsOpen && done < 5 ? done : null;
        string[] names =
        [
            s.OrderType == OrderType.Limit ? $"منتظر ورود در {P(s.Entry)}" : $"ورود مارکت در {P(s.Entry)}",
            "معامله فعال",
            "حد سود ۱ — بستن ۵۰٪، حد ضرر به ورود",
            "حد سود ۲ — بستن ۳۰٪، حد ضرر به حد سود ۱",
            "حد سود ۳ — بستن ۲۰٪ باقی‌مانده",
        ];
        var sb = new StringBuilder("<b>مراحل:</b>\n");
        for (var i = 0; i < names.Length; i++)
        {
            var mark = i < done ? "✅"
                : i == current ? "👉"
                : i == 0 && neverFilled ? "❌"
                : s.IsOpen ? "⚪" : "➖";
            sb.AppendLine($"{mark} {names[i]}");
        }
        return sb.ToString();
    }

    /// <summary>What happens next for this signal and what the trader should do.</summary>
    public static string NextStep(Signal s, double? price, Func<DateTime, string>? time = null)
    {
        time ??= utc => utc.ToString("HH:mm", CultureInfo.InvariantCulture) + " UTC";
        string Dist(double level) => price is { } p ? $" ({Math.Abs(level - p).ToString("0.00", CultureInfo.InvariantCulture)}$ فاصله)" : "";
        return s.Status switch
        {
            SignalStatus.Pending =>
                $"👉 <b>مرحلهٔ بعد:</b> وقتی قیمت به <code>{P(s.Entry)}</code> برسد{Dist(s.Entry)}، معامله فعال می‌شود.\n" +
                $"اگر تا {(s.ExpiresUtc is { } e ? time(e) : "—")} نرسد، یا قیمت قبل از ورود به حد سود ۱ برسد، سفارش لغو می‌شود.",
            SignalStatus.Active when s.TpHit == 0 =>
                $"👉 <b>مرحلهٔ بعد:</b> حد سود ۱ در <code>{P(s.Tp1)}</code>{Dist(s.Tp1)} — آنجا ۵۰٪ را ببندید و حد ضرر را به ورود ({P(s.Entry)}) ببرید.\n" +
                $"🛑 حد ضرر: <code>{P(s.CurrentStop)}</code>{Dist(s.CurrentStop)}",
            SignalStatus.Active when s.TpHit == 1 =>
                $"👉 <b>مرحلهٔ بعد:</b> حد سود ۲ در <code>{P(s.Tp2)}</code>{Dist(s.Tp2)} — آنجا ۳۰٪ دیگر را ببندید و حد ضرر را به حد سود ۱ ({P(s.Tp1)}) ببرید.\n" +
                $"🔒 حد ضرر الان در نقطهٔ ورود است؛ این معامله دیگر ضرر نمی‌کند.",
            SignalStatus.Active =>
                $"👉 <b>مرحلهٔ بعد:</b> حد سود ۳ در <code>{P(s.Tp3)}</code>{Dist(s.Tp3)} — ۲۰٪ باقی‌مانده را ببندید.\n" +
                $"🔒 حد ضرر در حد سود ۱ ({P(s.Tp1)}) است؛ سود قسمتی از معامله قفل شده.",
            _ => (s.CloseReason switch
                {
                    "sl" => "❌ حد ضرر خورد.\n",
                    "trail" => s.TpHit >= 2 ? "🔒 باقی معامله در حد سود ۱ بسته شد.\n" : "🔒 باقی معامله در نقطهٔ ورود بسته شد.\n",
                    "tp3" => "🏆 همهٔ حد سودها رسید.\n",
                    "expired" => "⌛ قیمت به نقطهٔ ورود نرسید.\n",
                    "tp1_before_fill" => "↩️ قیمت بدون ورود به حد سود ۱ رفت.\n",
                    "news" => "📰 به‌خاطر خبر مهم لغو شد.\n",
                    _ => "",
                }) + "🏁 این سیگنال تمام شده. منتظر سیگنال بعدی باشید (دکمهٔ ⏰ سیگنال بعدی).",
        };
    }

    private string News()
    {
        var now = DateTime.UtcNow;
        var events = news.Events
            .Where(e => NewsFilter.IsHighImpactUsd(e) && e.TimeUtc >= now.AddMinutes(-30) && e.TimeUtc <= now.AddHours(24))
            .ToList();
        if (events.Count == 0) return "📰 در ۲۴ ساعت آینده خبر مهم دالر نیست.";
        var sb = new StringBuilder("📰 <b>خبرهای مهم دالر (۲۴ ساعت آینده)</b>\n");
        foreach (var e in events)
        {
            sb.Append($"\n🔴 {settings.Time(e.TimeUtc)} — {WebUtility.HtmlEncode(e.Title)}");
            if (e.Forecast is not null) sb.Append($" (پیش‌بینی: {WebUtility.HtmlEncode(e.Forecast)})");
        }
        var s = options.Value.Signals;
        sb.Append($"\n\nاز {s.NewsBlackoutBeforeMinutes} دقیقه قبل تا {s.NewsBlackoutAfterMinutes} دقیقه بعد از هر خبر، سیگنال داده نمی‌شود.");
        return sb.ToString();
    }

    private string Sessions()
    {
        var snap = MarketClock.Snapshot(DateTime.UtcNow);
        var sb = new StringBuilder($"🕐 <b>سشن‌های بازار</b> ({settings.Label})\nبازار طلا: {(snap.MarketOpen ? "باز ✅" : "بسته ⛔")}\n");
        foreach (var w in snap.Sessions)
        {
            var name = SessionsDari.GetValueOrDefault(w.Key, w.Key);
            sb.Append($"\n{(w.IsOpen ? "🟢" : "⚪")} {name}: {settings.Time(w.StartUtc)} – {settings.Time(w.EndUtc)}");
        }
        return sb.ToString();
    }

    private static string Trend(Direction? d) => d switch
    {
        Direction.Bullish => "صعودی ▲",
        Direction.Bearish => "نزولی ▼",
        _ => "خنثی",
    };

    private static string Why(string? code)
    {
        if (code is null) return "—";
        var parts = code.Split(':');
        var text = WhyDari.GetValueOrDefault(parts[0], code);
        return parts.Length > 1 ? $"{text} ({parts[1]}/100)" : text;
    }

    private static string P(double price) => price.ToString("0.00", CultureInfo.InvariantCulture);

}
