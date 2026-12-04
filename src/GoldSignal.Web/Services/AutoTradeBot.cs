using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using static GoldSignal.Web.Services.SignalTexts;

namespace GoldSignal.Web.Services;

/// <summary>
/// The «🤖 Auto trade» panel in Telegram, only with buttons: connect MT5 (login, server, password asked one by one;
/// the password message is deleted right away and never stored), on/off, risk %, symbol names, real-account
/// confirmation, disconnect. Works the same for the admin and for subscribers.
/// </summary>
public sealed class AutoTradeBot(
    AutoTradeStore accounts,
    MetaApiClient api,
    AutoTrader trader,
    TelegramNotifier tg,
    SubscriberStore subs,
    ILogger<AutoTradeBot> log)
{
    public static readonly string[] Button = ["🤖 ترید خودکار", "🤖 Auto trade"];
    public const string RealPhrase = "REAL";

    private sealed record Pending(string Stage, string? Login = null, string? Server = null);
    private readonly Dictionary<long, Pending> _pending = [];
    private readonly object _lock = new();

    private static string Prompt(string placeholder) =>
        JsonSerializer.Serialize(new { force_reply = true, input_field_placeholder = placeholder });

    /// <summary>A typed answer to one of the panel's questions. Returns true when the message was for us.</summary>
    public async Task<bool> HandleTextAsync(long chatId, long messageId, string text, CancellationToken ct)
    {
        Pending? p;
        lock (_lock) _pending.Remove(chatId, out p);
        if (p is null) return false;
        var lang = trader.Lang(chatId);
        text = text.Trim();
        if (text.StartsWith('/') || Button.Contains(text)) return false; // they moved on; forget the question

        switch (p.Stage)
        {
            case "token" when trader.IsAdmin(chatId):
                await tg.CallAsync("deleteMessage", new { chat_id = chatId, message_id = messageId }, ct); // the token is a secret
                var error = await api.SaveTokenAsync(text, ct);
                await ShowPanelAsync(chatId, ct, error is null
                    ? "✅ توکن MetaApi درست است و ذخیره شد (پیام شما پاک شد). حالا «🔗 اتصال حساب MT5» را بزنید."
                    : $"❌ توکن قبول نشد ({error}). در metaapi.cloud → API tokens یک توکن بسازید و دوباره «🔑 توکن MetaApi» را بزنید.");
                return true;
            case "login":
                if (!text.All(char.IsDigit) || text.Length is < 3 or > 20)
                {
                    await AskAsync(chatId, new Pending("login"), L(lang, "❌ شمارهٔ حساب فقط عدد است. دوباره بفرستید:", "❌ The account number is digits only. Send it again:"), "12345678", ct);
                    return true;
                }
                await AskAsync(chatId, new Pending("server", text),
                    L(lang, "۲/۳ — نام <b>سرور</b> بروکر را دقیقاً مثل MT5 بنویسید (مثلاً <code>ICMarketsSC-Demo</code>):",
                            "2/3 — Send your broker's <b>server</b> name exactly as in MT5 (e.g. <code>ICMarketsSC-Demo</code>):"), "Broker-Server", ct);
                return true;
            case "server":
                await AskAsync(chatId, p with { Stage = "password", Server = text },
                    L(lang, "۳/۳ — <b>رمز اصلی (master)</b> حساب MT5 را بفرستید.\n🔐 پیام شما فوراً پاک می‌شود و رمز در این ربات ذخیره نمی‌شود؛ فقط یک بار به MetaApi (سرویس اتصال) فرستاده می‌شود.\nرمز investor نمی‌تواند معامله کند.",
                            "3/3 — Send the MT5 <b>master password</b>.\n🔐 Your message is deleted at once and the password is not stored by this bot; it is sent once to MetaApi (the connection service).\nAn investor password cannot trade."), "••••••••", ct);
                return true;
            case "password":
                await tg.CallAsync("deleteMessage", new { chat_id = chatId, message_id = messageId }, ct);
                await ConnectAsync(chatId, p.Login!, p.Server!, text, ct);
                return true;
            case "risk":
                if (TelegramBot.TryPrice(text.TrimEnd('%', '٪'), out var risk) && risk is >= 0.1 and <= 3)
                {
                    accounts.Change(chatId, a => a.RiskPercent = Math.Round(risk, 2));
                    await ShowPanelAsync(chatId, ct, L(lang, $"✅ ریسک هر سیگنال: {risk:0.##}٪", $"✅ Risk per signal: {risk:0.##}%"));
                }
                else await AskAsync(chatId, new Pending("risk"), L(lang, "❌ عددی بین ۰٫۱ و ۳ بفرستید (مثلاً 0.5):", "❌ Send a number between 0.1 and 3 (e.g. 0.5):"), "0.5", ct);
                return true;
            case "gsym" or "ssym" or "bsym":
                var symbol = text.Split(' ')[0];
                accounts.Change(chatId, a =>
                {
                    if (p.Stage == "gsym") a.GoldSymbol = symbol;
                    else if (p.Stage == "ssym") a.SilverSymbol = symbol;
                    else a.BtcSymbol = symbol;
                });
                await ShowPanelAsync(chatId, ct, L(lang, $"✅ نماد ذخیره شد: <code>{Html(symbol)}</code>", $"✅ Symbol saved: <code>{Html(symbol)}</code>"));
                return true;
            case "real":
                if (text == RealPhrase)
                {
                    accounts.Change(chatId, a => a.RealConfirmed = true);
                    await ShowPanelAsync(chatId, ct, L(lang, "⚠️ تأیید شد: ربات روی حساب واقعی شما معامله می‌کند.", "⚠️ Confirmed: the bot will trade your real account."));
                }
                else await ShowPanelAsync(chatId, ct, L(lang, "↩️ تأیید نشد؛ روی حساب واقعی معامله نمی‌شود.", "↩️ Not confirmed; the real account will not be traded."));
                return true;
            default:
                return false;
        }
    }

    private async Task AskAsync(long chatId, Pending next, string question, string placeholder, CancellationToken ct)
    {
        lock (_lock) _pending[chatId] = next;
        await tg.SendToAsync(chatId, question, ct, Prompt(placeholder));
    }

    /// <summary>Taps on the panel's buttons ("at:…"). Returns the short note for answerCallbackQuery, or null if not ours.</summary>
    public async Task<string?> HandleCallbackAsync(long chatId, string data, CancellationToken ct)
    {
        if (!data.StartsWith("at:")) return null;
        var lang = trader.Lang(chatId);
        var account = accounts.Get(chatId);
        switch (data[3..])
        {
            case "token" when trader.IsAdmin(chatId):
                await AskAsync(chatId, new Pending("token"),
                    "🔑 <b>توکن MetaApi</b>\n۱) در metaapi.cloud ثبت‌نام کنید.\n۲) منوی API access token → یک توکن بسازید و کپی کنید.\n۳) همین‌جا بفرستید. پیام فوراً پاک می‌شود و توکن فقط در data/ روی کامپیوتر شما ذخیره می‌شود (نه در git).",
                    "token", ct);
                return "";
            case "results" when account is not null:
                await tg.SendToAsync(chatId, await ResultsTextAsync(account, lang, ct), ct);
                return "";
            case "connect":
                if (!api.IsConfigured) return L(lang, "ترید خودکار هنوز راه‌اندازی نشده", "Auto trading is not set up yet");
                if (!trader.Allowed(chatId)) { await ShowPanelAsync(chatId, ct); return ""; }
                if (!trader.IsAdmin(chatId) && accounts.All().Count(a => !trader.IsAdmin(a.ChatId)) >= subs.Sales.AutoTradeMaxAccounts)
                    return L(lang, "ظرفیت پر است؛ بعداً امتحان کنید", "No free places; try later");
                await AskAsync(chatId, new Pending("login"),
                    L(lang, "🔗 <b>اتصال MT5</b>\n۱/۳ — <b>شمارهٔ حساب (Login)</b> را بفرستید:", "🔗 <b>Connect MT5</b>\n1/3 — Send your <b>account number (login)</b>:"), "12345678", ct);
                return "";
            case "on" or "off" when account is not null:
                accounts.Change(chatId, a => a.Enabled = data == "at:on");
                await ShowPanelAsync(chatId, ct);
                return data == "at:on" ? "▶️" : "⏸";
            case "news" when account is not null:
                accounts.Change(chatId, a => a.NewsProtect = !a.NewsProtect);
                await ShowPanelAsync(chatId, ct);
                return "🛡";
            case "risk" when account is not null:
                await AskAsync(chatId, new Pending("risk"), L(lang, $"ریسک هر سیگنال به درصد حساب؟ (الان {account.RiskPercent}٪، پیشنهاد ۰٫۲۵ تا ۱)", $"Risk per signal in % of the account? (now {account.RiskPercent}%, suggested 0.25–1)"), "0.5", ct);
                return "";
            case "gsym" or "ssym" or "bsym" when account is not null:
                var (fa, en, example) = data switch
                {
                    "at:gsym" => ("طلا", "gold", "XAUUSD, XAUUSD.r, GOLD"),
                    "at:ssym" => ("نقره", "silver", "XAGUSD"),
                    _ => ("بیت‌کوین", "bitcoin", "BTCUSD, BTCUSD.r, Bitcoin"),
                };
                await AskAsync(chatId, new Pending(data[3..]), L(lang,
                    $"نام نماد {fa} در بروکر شما؟ (مثل MT5، مثلاً {example})",
                    $"Your broker's {en} symbol? (as in MT5, e.g. {example})"), example.Split(',')[0], ct);
                return "";
            case "real" when account is not null:
                await AskAsync(chatId, new Pending("real"), L(lang,
                    $"⚠️ <b>حساب واقعی</b> — ربات با پول واقعی شما معامله می‌کند و ممکن است ضرر کنید. هیچ نتیجه‌ای تضمین نیست.\nبرای اجازه، دقیقاً بنویسید: <code>{RealPhrase}</code>",
                    $"⚠️ <b>Real account</b> — the bot will trade your real money and you can lose it. No result is guaranteed.\nTo allow it, type exactly: <code>{RealPhrase}</code>"), RealPhrase, ct);
                return "";
            case "disc" when account is not null:
                await tg.SendToAsync(chatId, L(lang, "🔌 اتصال MT5 قطع و از MetaApi حذف شود؟ پوزیشن‌های باز در MT5 می‌مانند.", "🔌 Disconnect MT5 and remove it from MetaApi? Open positions stay in MT5."), ct,
                    JsonSerializer.Serialize(new { inline_keyboard = new[] { new[] {
                        new { text = L(lang, "✅ بله، قطع کن", "✅ Yes, disconnect"), callback_data = "at:disc!" },
                        new { text = L(lang, "↩️ نه", "↩️ No"), callback_data = "at:panel" } } } }));
                return "";
            case "disc!" when account is not null:
                if (account.MetaApiId.Length > 0) await api.DeleteAccountAsync(account.MetaApiId, ct);
                accounts.Remove(chatId);
                await ShowPanelAsync(chatId, ct, L(lang, "🔌 اتصال قطع شد.", "🔌 Disconnected."));
                return "";
            case "subs" when trader.IsAdmin(chatId):
                var sales = subs.Sales;
                sales.AutoTrade = sales.AutoTrade switch { "off" => "vip", "vip" => "all", _ => "off" };
                subs.UpdateSales(sales);
                await ShowPanelAsync(chatId, ct);
                return sales.AutoTrade;
            default:
                await ShowPanelAsync(chatId, ct);
                return "";
        }
    }

    /// <summary>Money result of each auto-traded signal (last 30 days), from the account's closed deals.</summary>
    private async Task<string> ResultsTextAsync(AutoAccount a, string lang, CancellationToken ct)
    {
        var profit = await api.ProfitByPositionAsync(a.MetaApiId, 30, ct);
        var info = await api.AccountInfoAsync(a.MetaApiId, ct);
        var cur = info?.Currency ?? a.Currency;
        var sb = new StringBuilder(L(lang, "📊 <b>نتیجهٔ ترید خودکار (۳۰ روز)</b>\n", "📊 <b>Auto trade results (30 days)</b>\n"));
        double total = 0;
        var shown = 0;
        foreach (var t in a.Trades.Where(t => t.Volume > 0 && t.TimeUtc > DateTime.UtcNow.AddDays(-30)).OrderByDescending(t => t.TimeUtc).Take(15))
        {
            var closed = t.OrderIds.Where(profit.ContainsKey).ToList();
            var money = closed.Sum(id => profit[id]);
            total += money;
            shown++;
            var state = closed.Count == 0 ? L(lang, "باز یا پر نشده", "open or not filled")
                      : closed.Count < t.OrderIds.Count ? L(lang, $"{closed.Count}/{t.OrderIds.Count} بخش بسته", $"{closed.Count}/{t.OrderIds.Count} parts closed")
                      : L(lang, "بسته", "closed");
            sb.AppendLine($"#{t.SignalId} {Html(t.Symbol)} {t.Volume.ToString("0.##", CultureInfo.InvariantCulture)} {L(lang, "لات", "lots")}: " +
                          $"<b>{money.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture)} {cur}</b> ({state})");
        }
        if (shown == 0) return L(lang, "📊 در ۳۰ روز گذشته معامله‌ای باز نشده.", "📊 No trades in the last 30 days.");
        sb.AppendLine(L(lang, $"\nجمع بسته‌شده‌ها: <b>{total.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture)} {cur}</b>",
                              $"\nTotal of closed parts: <b>{total.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture)} {cur}</b>"));
        if (info is not null)
            sb.Append(L(lang, $"موجودی: {info.Balance:0.00} | اکوئیتی: {info.Equity:0.00} {cur}", $"Balance: {info.Balance:0.00} | Equity: {info.Equity:0.00} {cur}"));
        return sb.ToString();
    }

    /// <summary>The panel: connection, balance, on/off and settings, as buttons.</summary>
    public async Task ShowPanelAsync(long chatId, CancellationToken ct, string? note = null)
    {
        var lang = trader.Lang(chatId);
        var a = accounts.Get(chatId);
        var sb = new StringBuilder(note is null ? "" : note + "\n\n");
        sb.AppendLine(L(lang, "🤖 <b>ترید خودکار</b>", "🤖 <b>Auto trade</b>"));
        var rows = new List<object[]>();
        object Btn(string fa, string en, string data) => new { text = L(lang, fa, en), callback_data = data };

        if (!api.IsConfigured)
        {
            sb.AppendLine(L(lang, "هنوز راه‌اندازی نشده" + (trader.IsAdmin(chatId) ? ": اول توکن MetaApi لازم است. دکمهٔ «🔑 توکن MetaApi» را بزنید." : "."),
                                  "Not set up yet" + (trader.IsAdmin(chatId) ? ": a MetaApi token is needed first. Tap «🔑 MetaApi token»." : ".")));
            if (trader.IsAdmin(chatId)) rows.Add([Btn("🔑 توکن MetaApi", "🔑 MetaApi token", "at:token")]);
        }
        else if (a is null)
        {
            sb.AppendLine(L(lang,
                "ربات هر سیگنال را خودش در حساب MT5 شما باز می‌کند، حد ضرر را مثل ربات جابه‌جا می‌کند و وقتی ربات می‌بندد، می‌بندد.\nحساب دمو پیشنهاد می‌شود. معامله ریسک دارد و ممکن است پول از دست بدهید.",
                "The bot opens every signal in your MT5 account, moves the stop like the bot and closes when the bot closes.\nA demo account is recommended. Trading is risky and you can lose money."));
            if (trader.Allowed(chatId)) rows.Add([Btn("🔗 اتصال حساب MT5", "🔗 Connect MT5 account", "at:connect")]);
            else sb.AppendLine(L(lang, "\n👑 فقط برای اعضای VIP. خرید: /buy", "\n👑 VIP members only. Buy: /buy"));
        }
        else
        {
            sb.AppendLine($"MT5: <code>{Html(a.Login)}</code> @ {Html(a.Server)}{(a.Broker.Length > 0 ? $" ({Html(a.Broker)})" : "")}");
            sb.AppendLine(a.State switch
            {
                "ready" => (a.IsReal ? L(lang, "💰 حساب واقعی", "💰 Real account") : L(lang, "🧪 حساب دمو", "🧪 Demo account")),
                "connecting" => L(lang, "⏳ در حال اتصال (چند دقیقه)…", "⏳ Connecting (a few minutes)…"),
                _ => L(lang, "❌ خطا: ", "❌ Error: ") + Html(a.LastError ?? "?"),
            });
            if (a.State == "ready" && await api.AccountInfoAsync(a.MetaApiId, ct) is { } info)
                sb.AppendLine(L(lang, $"موجودی: {info.Balance:0.00} | اکوئیتی: {info.Equity:0.00} {info.Currency}", $"Balance: {info.Balance:0.00} | Equity: {info.Equity:0.00} {info.Currency}"));
            sb.AppendLine(L(lang, $"وضعیت: <b>{(a.CanTrade ? "▶️ روشن" : "⏸ خاموش")}</b> | ریسک هر سیگنال: {a.RiskPercent}٪",
                                  $"Status: <b>{(a.CanTrade ? "▶️ on" : "⏸ off")}</b> | Risk per signal: {a.RiskPercent}%"));
            sb.AppendLine(L(lang, $"نماد طلا: <code>{Html(a.GoldSymbol)}</code> | نقره: <code>{Html(a.SilverSymbol)}</code> | BTC: <code>{Html(a.BtcSymbol)}</code>",
                                  $"Gold symbol: <code>{Html(a.GoldSymbol)}</code> | Silver: <code>{Html(a.SilverSymbol)}</code> | BTC: <code>{Html(a.BtcSymbol)}</code>"));
            if (a.IsReal && !a.RealConfirmed) sb.AppendLine(L(lang, "⚠️ حساب واقعی تأیید نشده؛ معامله نمی‌شود.", "⚠️ Real account not confirmed; it will not trade."));
            var last = a.Trades.LastOrDefault();
            if (last is not null) sb.AppendLine(L(lang, $"آخرین: #{last.SignalId} {last.Volume:0.##} لات", $"Last: #{last.SignalId} {last.Volume:0.##} lots"));

            if (a.State == "ready")
            {
                rows.Add([a.Enabled ? Btn("⏸ خاموش کن", "⏸ Turn off", "at:off") : Btn("▶️ روشن کن", "▶️ Turn on", "at:on"), Btn("⚖️ ریسک", "⚖️ Risk", "at:risk")]);
                rows.Add([Btn("🟡 نماد طلا", "🟡 Gold symbol", "at:gsym"), Btn("⚪ نقره", "⚪ Silver", "at:ssym"), Btn("₿ BTC", "₿ BTC", "at:bsym")]);
                rows.Add([a.NewsProtect ? Btn("🛡 محافظت قبل از خبر: روشن", "🛡 News protection: on", "at:news") : Btn("🛡 محافظت قبل از خبر: خاموش", "🛡 News protection: off", "at:news")]);
                rows.Add(a.Trades.Count > 0
                    ? [Btn("📊 نتیجهٔ معامله‌ها", "📊 Trade results", "at:results"), Btn("🏦 قوانین پراپ", "🏦 Prop rules", "pf:panel")]
                    : [Btn("🏦 قوانین پراپ", "🏦 Prop rules", "pf:panel")]);
                if (a.IsReal && !a.RealConfirmed) rows.Add([Btn("⚠️ اجازه برای حساب واقعی", "⚠️ Allow real account", "at:real")]);
            }
            else if (a.State == "error") rows.Add([Btn("🔗 اتصال دوباره", "🔗 Connect again", "at:connect")]);
            rows.Add([Btn("🔄 تازه کن", "🔄 Refresh", "at:panel"), Btn("🔌 قطع اتصال", "🔌 Disconnect", "at:disc")]);
        }
        if (trader.IsAdmin(chatId))
        {
            var mode = subs.Sales.AutoTrade;
            sb.AppendLine(L(lang, $"\n👑 مشترکین: <b>{mode switch { "all" => "همه", "vip" => "فقط VIP", _ => "خاموش" }}</b> | وصل‌شده: {accounts.All().Count}",
                                  $"\n👑 Subscribers: <b>{mode}</b> | connected: {accounts.All().Count}"));
            rows.Add([Btn("👑 مشترکین: تغییر (خاموش/VIP/همه)", "👑 Subscribers: change (off/VIP/all)", "at:subs")]);
        }
        sb.Append(L(lang, "\n⚠️ مشورهٔ مالی نیست. نتیجهٔ گذشته تضمین آینده نیست.", "\n⚠️ Not financial advice. Past results do not guarantee future results."));
        await tg.SendToAsync(chatId, sb.ToString(), ct, rows.Count > 0 ? JsonSerializer.Serialize(new { inline_keyboard = rows }) : null);
    }

    private async Task ConnectAsync(long chatId, string login, string server, string password, CancellationToken ct)
    {
        var lang = trader.Lang(chatId);
        var old = accounts.Get(chatId);
        if (old?.MetaApiId.Length > 0) await api.DeleteAccountAsync(old.MetaApiId, ct);
        accounts.Upsert(new AutoAccount { ChatId = chatId, Login = login, Server = server, State = "connecting", CreatedUtc = DateTime.UtcNow });
        await tg.SendToAsync(chatId, L(lang, "🔐 رمز پاک شد. ⏳ در حال اتصال به حساب MT5… (۱ تا ۵ دقیقه)", "🔐 Password message deleted. ⏳ Connecting to your MT5 account… (1–5 minutes)"), ct);
        // The rest runs in the background so the bot keeps answering; the password lives only in this call.
        _ = Task.Run(async () =>
        {
            try
            {
                var (id, error) = await api.CreateAccountAsync(login, password, server, $"tg-{chatId}", CancellationToken.None);
                if (id is null)
                {
                    Fail(Explain(error, lang));
                    return;
                }
                accounts.Change(chatId, a => a.MetaApiId = id);
                await api.DeployAsync(id, CancellationToken.None);
                for (var i = 0; i < 36; i++) // up to 6 minutes
                {
                    var (state, connection) = await api.GetAccountAsync(id, CancellationToken.None);
                    if (state == "DEPLOYED" && connection == "CONNECTED") break;
                    if (state is "DEPLOY_FAILED") { Fail("DEPLOY_FAILED"); return; }
                    await Task.Delay(TimeSpan.FromSeconds(10));
                }
                var info = await api.AccountInfoAsync(id, CancellationToken.None);
                if (info is null)
                {
                    Fail(L(lang, "حساب به بروکر وصل نشد (رمز، سرور یا اینترنت بروکر را چک کنید).", "The account did not connect to the broker (check password, server or the broker)."));
                    return;
                }
                accounts.Change(chatId, a =>
                {
                    a.State = "ready"; a.LastError = null; a.IsReal = info.IsReal; a.Broker = info.Broker; a.Currency = info.Currency; a.Enabled = false;
                });
                await ShowPanelAsync(chatId, CancellationToken.None, L(lang,
                    $"✅ <b>وصل شد</b> — {(info.IsReal ? "حساب واقعی" : "حساب دمو")}. برای شروع «▶️ روشن کن» را بزنید.",
                    $"✅ <b>Connected</b> — {(info.IsReal ? "real account" : "demo account")}. Tap «▶️ Turn on» to start."));
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "MT5 connect failed for {Chat}", chatId);
                Fail(ex.Message);
            }

            void Fail(string why)
            {
                accounts.Change(chatId, a => { a.State = "error"; a.LastError = why; });
                _ = ShowPanelAsync(chatId, CancellationToken.None, L(lang, "❌ اتصال نشد: ", "❌ Could not connect: ") + Html(why));
            }
        }, CancellationToken.None);
    }

    private static string Explain(string? code, string lang) => code switch
    {
        "E_AUTH" => L(lang, "شمارهٔ حساب یا رمز اشتباه است.", "Wrong login or password."),
        "E_SRV_NOT_FOUND" => L(lang, "سرور بروکر پیدا نشد؛ نام را دقیقاً مثل MT5 بنویسید.", "Broker server not found; type it exactly as in MT5."),
        "ERR_OTP_REQUIRED" => L(lang, "حساب رمز یک‌بارمصرف (OTP) دارد؛ آن را در MT5 خاموش کنید.", "The account needs a one-time password (OTP); turn it off in MT5."),
        "E_PASSWORD_CHANGE_REQUIRED" => L(lang, "بروکر می‌خواهد رمز را عوض کنید؛ اول در MT5 عوض کنید.", "The broker wants a password change; change it in MT5 first."),
        "E_TRADING_ACCOUNT_DISABLED" => L(lang, "حساب در بروکر غیرفعال است.", "The account is disabled at the broker."),
        "TIMEOUT" => L(lang, "MetaApi جواب نداد؛ کمی بعد دوباره امتحان کنید.", "MetaApi did not answer; try again later."),
        _ => code ?? "?",
    };

    private static string Html(string s) => WebUtility.HtmlEncode(s);
}
