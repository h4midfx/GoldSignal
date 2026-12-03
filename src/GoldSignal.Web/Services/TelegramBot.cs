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

    internal static readonly string Keyboard = JsonSerializer.Serialize(new
    {
        keyboard = new[]
        {
            new[] { new { text = BtnStatus }, new { text = BtnSignal } },
            new[] { new { text = BtnNext }, new { text = BtnNews } },
            new[] { new { text = BtnRisk }, new { text = BtnReport } },
            new[] { new { text = BtnBacktest }, new { text = BtnSessions } },
            new[] { new { text = BtnSettings }, new { text = BtnHelp } },
        },
        resize_keyboard = true,
        is_persistent = true,
    });

    private const string Description =
        "🟡 ربات سیگنال طلا (XAUUSD) — تایم ۱۵ دقیقه، روش SMC\n\n" +
        "ربات هر ۱۵ دقیقه بازار را بررسی می‌کند و وقتی ستاپ خوب پیدا شود، سیگنال خرید یا فروش (مارکت یا لیمیت) با حد ضرر و ۳ حد سود می‌فرستد.\n\n" +
        "منو:\n" +
        "📊 /status — تحلیل فعلی\n" +
        "📈 /signal — آخرین سیگنال\n" +
        "⏰ /next — زمان بررسی بعدی\n" +
        "📰 /news — خبرهای مهم\n" +
        "🕐 /sessions — سشن‌های بازار\n" +
        "🛡 /risk — مدیریت ریسک پراپ\n" +
        "📋 /report — گزارش روز\n" +
        "🧪 /backtest — بک‌تست\n" +
        "⚙️ /settings — تنظیمات و انتخاب وقت\n\n" +
        "⚠️ مشورهٔ مالی نیست.";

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
                    if (!update.TryGetProperty("message", out var msg)) continue;
                    if (msg.GetProperty("date").GetInt64() < started) continue; // ignore old messages
                    var chatId = msg.GetProperty("chat").GetProperty("id").GetInt64().ToString(CultureInfo.InvariantCulture);
                    if (chatId != o.TelegramChatId) continue;
                    var text = msg.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
                    var (reply, markup) = Reply(text);
                    await notifier.SendTextAsync(reply, ct, markup);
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
                new { command = "settings", description = "⚙️ تنظیمات (وقت)" },
                new { command = "help", description = "❓ راهنما و منو" },
            },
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

    internal string Answer(string text) => Reply(text).Text;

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
            ("/week", _) => (reports.WeeklyReport(DateTime.UtcNow), Keyboard),
            ("/report", _) or (_, BtnReport) => (reports.DailyReport(DateTime.UtcNow), Keyboard),
            ("/backtest", _) or (_, BtnBacktest) => (BacktestCommand(t), Keyboard),
            _ => (Help, Keyboard),
        };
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
        if (from == options.Value.TelegramChatId && JournalTap(data) is { } journal)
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
        sb.AppendLine($"\nآخرین بررسی: {settings.Time(state.LastRunUtc.Value)} ({settings.Label})");
        return sb.ToString();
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
