using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using GoldSignal.Core;
using Microsoft.Extensions.Options;

namespace GoldSignal.Web.Services;

/// <summary>
/// The public side of the bot: anyone can /start it, gets some free test signals, and can buy more with
/// Telegram Stars or USDT. The admin (TelegramChatId) sets the prices, gives free access, approves crypto
/// payments and can refund Stars. Signals and their TP/SL updates go to every user who has access.
/// </summary>
public sealed class SubscriberBot(
    SubscriberStore subs,
    SignalStore signals,
    TelegramNotifier tg,
    ReportService reports,
    BotSettings settings,
    IOptions<AppOptions> options,
    ILogger<SubscriberBot> log)
{
    private const string BtnBuy = "💎 خرید سیگنال";
    private const string BtnMe = "👤 حساب من";
    private const string BtnLast = "📈 آخرین سیگنال";
    private const string BtnRecord = "📊 نتیجهٔ واقعی ربات";
    private const string BtnHelp = "❓ راهنما";
    private const string BtnInvite = "🎁 دعوت دوستان";
    private const string BtnHistory = "📜 تاریخچهٔ سیگنال‌ها";

    private static readonly string Keyboard = JsonSerializer.Serialize(new
    {
        keyboard = new[]
        {
            new[] { new { text = BtnBuy }, new { text = BtnMe } },
            new[] { new { text = BtnLast }, new { text = BtnHistory } },
            new[] { new { text = BtnInvite }, new { text = BtnRecord } },
            new[] { new { text = BtnHelp } },
        },
        resize_keyboard = true,
        is_persistent = true,
    });

    private const string Disclaimer =
        "⚠️ سیگنال‌ها مشورهٔ مالی نیستند. معامله با طلا ریسک بالا دارد و ممکن است پول از دست بدهید. " +
        "نتیجهٔ گذشته تضمین آینده نیست. اول روی حساب دمو امتحان کنید.";

    // Crypto: the payment whose transaction ID the user's next message gives.
    private readonly Dictionary<long, string> _awaitingTx = [];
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

        var command = text.Split(' ', '@')[0].ToLowerInvariant();
        var reply = (command, text) switch
        {
            ("/start", _) => Welcome(sub, isNew),
            ("/buy", _) or (_, BtnBuy) => null,
            ("/me", _) or (_, BtnMe) => Me(sub),
            ("/signal", _) or (_, BtnLast) => LastSignal(chatId),
            ("/score", _) or (_, BtnRecord) => reports.ScoreText() + "\n\n" + Disclaimer,
            ("/paysupport", _) => PaySupport(),
            ("/tx", _) => TxCommand(chatId, text),
            ("/invite", _) or (_, BtnInvite) => await InviteAsync(sub, ct),
            ("/history", _) or (_, BtnHistory) => History(),
            ("/promo", _) => Promo(chatId, text),
            _ => Help(),
        };
        if (reply is null) await SendShopAsync(chatId, ct);
        else await tg.SendToAsync(chatId, reply, ct, Keyboard);
    }

    private string Welcome(Subscriber s, bool isNew)
    {
        var sales = subs.Sales;
        var sb = new StringBuilder("🟡 <b>به ربات سیگنال طلا (XAUUSD) خوش آمدید</b>\n\n");
        sb.AppendLine("ربات هر ۱۵ دقیقه بازار طلا را با روش SMC بررسی می‌کند و وقتی ستاپ خوب پیدا شود، سیگنال با ورود، حد ضرر و ۳ حد سود می‌فرستد. آپدیت‌های هر سیگنال (حد سود، حد ضرر) هم برایتان می‌آید.\n");
        if (!sales.Enabled) sb.AppendLine("🎁 فعلاً همهٔ سیگنال‌ها رایگان است.");
        else if (isNew && s.Credits > 0) sb.AppendLine($"🎁 <b>{s.Credits} سیگنال آزمایشی رایگان</b> برای شما فعال شد.");
        else sb.AppendLine(AccessLine(s));
        sb.AppendLine("\n💎 خرید سیگنال بیشتر: /buy\n📊 نتیجهٔ واقعی ربات تا امروز: /score\n📜 همهٔ سیگنال‌های قبلی: /history");
        if (sales.ReferralBonus > 0) sb.AppendLine($"🎁 دوستان را دعوت کنید و برای هر خرید آن‌ها {sales.ReferralBonus} سیگنال رایگان بگیرید: /invite");
        sb.AppendLine();
        sb.Append(Disclaimer);
        return sb.ToString();
    }

    private string Help() =>
        "🤖 <b>راهنما</b>\n\n" +
        "💎 /buy — خرید سیگنال (Telegram Stars یا کریپتو)\n" +
        "👤 /me — سیگنال‌های باقی‌مانده و اشتراک شما\n" +
        "📈 /signal — آخرین سیگنالی که گرفتید\n" +
        "📊 /score — نتیجهٔ واقعی ربات\n" +
        "📜 /history — همهٔ سیگنال‌ها و نتیجه‌شان (برد و باخت)\n" +
        "🎁 /invite — دعوت دوستان و سیگنال رایگان\n" +
        "🏷 /promo کد — استفاده از کد تخفیف\n" +
        "🆘 /paysupport — کمک برای پرداخت\n\n" +
        "سیگنال‌ها خودکار برایتان فرستاده می‌شوند.\n\n" + Disclaimer;

    private string AccessLine(Subscriber s)
    {
        var now = DateTime.UtcNow;
        if (s.Blocked) return "⛔ دسترسی شما بسته شده. برای سوال: /paysupport";
        if (!subs.Sales.Enabled) return "🎁 فعلاً همهٔ سیگنال‌ها رایگان است.";
        if (s.Unlimited) return "♾ دسترسی شما نامحدود است.";
        if (s.VipUntilUtc > now) return $"👑 VIP تا {settings.Date(s.VipUntilUtc.Value)} (نامحدود)" + (s.Credits > 0 ? $"، بعد از آن {s.Credits} سیگنال" : "");
        return s.Credits > 0 ? $"📦 سیگنال باقی‌مانده: <b>{s.Credits}</b>" : "📭 سیگنالی باقی نمانده. برای خرید: /buy";
    }

    private string Me(Subscriber s) =>
        $"👤 <b>حساب شما</b>\n{AccessLine(s)}\n📈 سیگنال‌های گرفته‌شده: {s.SignalsReceived}\n🗓 عضو از: {settings.Date(s.JoinedUtc)}";

    private string LastSignal(long chatId)
    {
        var last = signals.GetRecent(20).FirstOrDefault(s => s.SentTo.Contains(chatId));
        if (last is null) return "📭 هنوز سیگنالی برای شما فرستاده نشده. سیگنال‌ها خودکار می‌آیند.";
        return tg.PublicSignalText(last) + $"\n📌 وضعیت: {StatusDari(last)}";
    }

    private static string StatusDari(Signal s) => s.Status switch
    {
        SignalStatus.Pending => "سفارش لیمیت هنوز پر نشده",
        SignalStatus.Active => s.TpHit > 0 ? $"باز — TP{s.TpHit} خورده" : "باز",
        SignalStatus.Closed => $"بسته شد ({(s.ResultR ?? 0).ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R)",
        SignalStatus.Expired => "منقضی شد",
        _ => "لغو شد",
    };

    private string PaySupport()
    {
        var c = subs.Sales.SupportContact;
        return "🆘 <b>کمک برای پرداخت</b>\n" +
               (c.Length > 0 ? $"برای هر سوال یا بازپرداخت به {Html(c)} پیام بدهید." : "برای هر سوال یا بازپرداخت همین‌جا بنویسید؛ مدیر جواب می‌دهد.") +
               "\nپرداخت با Stars در صورت مشکل قابل بازپرداخت است.";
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
        await tg.SendToAsync(inviterId, $"🎉 {Html(sub.Display)} با لینک شما عضو شد." +
                                        (bonus > 0 ? $" وقتی اولین خریدش را انجام دهد، {bonus} سیگنال رایگان می‌گیرید." : ""), ct, Keyboard);
        return inviter;
    }

    private async Task<string> InviteAsync(Subscriber s, CancellationToken ct)
    {
        var bonus = subs.Sales.ReferralBonus;
        var name = await BotUsernameAsync(ct);
        if (name is null) return "❌ لینک دعوت ساخته نشد؛ کمی بعد دوباره امتحان کنید.";
        var link = InviteLink(name, s.ChatId);
        return "🎁 <b>دوستان را دعوت کنید</b>\n\n" +
               (bonus > 0 ? $"برای هر دوستی که با لینک شما عضو شود و <b>اولین خرید</b> را انجام دهد، <b>{bonus} سیگنال رایگان</b> می‌گیرید.\n" : "") +
               "دوستان شما هم سیگنال‌های آزمایشی رایگان می‌گیرند.\n\n" +
               $"لینک شما:\n{link}\n\n" +
               $"👥 دعوت‌شده‌ها: {s.Referrals} | 🎁 سیگنال جایزه تا حالا: {s.ReferralSignalsEarned}";
    }

    /// <summary>After a user's first payment, gives their inviter the bonus and tells both sides.</summary>
    private async Task RewardReferralAsync(long buyerChatId, CancellationToken ct)
    {
        if (subs.RewardReferral(buyerChatId) is not { } r) return;
        await tg.SendToAsync(r.Inviter.ChatId, $"🎁 <b>{r.Bonus} سیگنال رایگان گرفتید!</b> یکی از دوستانی که دعوت کردید خرید کرد. ممنون!\n{AccessLine(r.Inviter)}", ct, Keyboard);
        await tg.SendToAsync(AdminId, $"🎁 جایزهٔ دعوت: {Html(r.Inviter.Display)} {r.Bonus} سیگنال گرفت.", ct);
    }

    private string Promo(long chatId, string text)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return "🏷 کد را بعد از دستور بنویسید، مثلاً: <code>/promo GOLD5</code>";
        var (error, promo) = subs.UsePromo(chatId, parts[1], DateTime.UtcNow);
        if (error is not null)
            return error switch
            {
                "EXPIRED" => "⌛ این کد منقضی شده.",
                "USED_UP" => "😕 ظرفیت این کد تمام شده.",
                "ALREADY" => "ℹ️ شما این کد را قبلاً استفاده کرده‌اید.",
                _ => "❌ این کد وجود ندارد.",
            };
        log.LogInformation("Promo {Code} used by {Chat}", promo!.Code, chatId);
        var what = promo.Days > 0 ? $"{promo.Days} روز VIP" + (promo.Signals > 0 ? $" + {promo.Signals} سیگنال" : "") : $"{promo.Signals} سیگنال";
        return $"✅ <b>کد فعال شد: {what}</b>\n{AccessLine(subs.Get(chatId)!)}";
    }

    /// <summary>
    /// Every real signal with its result — wins and losses — so buyers can judge the bot honestly.
    /// Results are the bot's own (the plan: 50% at TP1, 30% at TP2, 20% at TP3).
    /// </summary>
    public string History(int count = 15)
    {
        var real = signals.GetAll().Where(s => !s.IsDemo).ToList();
        if (real.Count == 0) return "📜 هنوز سیگنال واقعی فرستاده نشده.";
        var closed = real.Where(s => s.Status == SignalStatus.Closed && s.ResultR is not null).ToList();
        var sb = new StringBuilder($"📜 <b>تاریخچهٔ سیگنال‌ها</b> (همه، با برد و باخت)\n\n");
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
            sb.AppendLine($"{icon} #{s.Id} {settings.Date(s.CreatedUtc)} {(s.Side == Side.Buy ? "خرید" : "فروش")} {s.Entry.ToString("0.00", CultureInfo.InvariantCulture)} — {StatusDari(s)}");
        }
        if (closed.Count > 0)
        {
            var total = closed.Sum(s => s.ResultR!.Value);
            var wins = closed.Count(s => s.ResultR > 0);
            sb.AppendLine($"\n<b>همه:</b> {closed.Count} بسته، {wins} برد، {closed.Count(s => s.ResultR < 0)} باخت، " +
                          $"مجموع <b>{total.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R</b>");
        }
        sb.Append("⚪ = لیمیت پر نشد یا لغو شد (بدون سود و ضرر)\n1R = فاصلهٔ ورود تا حد ضرر.\n\n" + Disclaimer);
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
                await tg.SendToAsync(u.ChatId, $"⏰ <b>VIP شما {days} روز دیگر تمام می‌شود</b> ({settings.Date(until)}).\nبرای ادامه بدون وقفه: /buy", ct, Keyboard);
            }
            else if (until <= nowUtc && nowUtc - until < TimeSpan.FromDays(7) && u.VipEndedNoticeFor != until)
            {
                subs.Change(u.ChatId, s => s.VipEndedNoticeFor = until);
                await tg.SendToAsync(u.ChatId, "👑 <b>VIP شما تمام شد.</b>\n" + AccessLine(subs.Get(u.ChatId)!) + "\nتمدید: /buy", ct, Keyboard);
            }
        }
    }

    // ---------------------------------------------------------------- shop

    private async Task SendShopAsync(long chatId, CancellationToken ct)
    {
        var sales = subs.Sales;
        var sub = subs.Get(chatId);
        if (!sales.Enabled)
        {
            await tg.SendToAsync(chatId, "🎁 فعلاً همهٔ سیگنال‌ها رایگان است؛ خرید لازم نیست.", ct, Keyboard);
            return;
        }
        var sb = new StringBuilder("💎 <b>خرید سیگنال</b>\n");
        if (sub is not null) sb.AppendLine(AccessLine(sub));
        sb.AppendLine();
        var rows = new List<object[]>();
        foreach (var p in sales.Packages)
        {
            sb.AppendLine($"• <b>{Html(p.Title)}</b> — {PackageWhat(p)}");
            var row = new List<object>();
            if (p.Stars > 0) row.Add(new { text = $"⭐ {p.Stars} Stars", callback_data = $"buy:stars:{p.Id}" });
            if (p.CryptoUsd > 0 && sales.CryptoWallet.Length > 0)
                row.Add(new { text = $"💲 {p.CryptoUsd.ToString("0.##", CultureInfo.InvariantCulture)} USDT", callback_data = $"buy:crypto:{p.Id}" });
            if (row.Count > 0) rows.Add(row.ToArray());
        }
        sb.AppendLine("\n⭐ Stars را مستقیم در تلگرام می‌خرید (کارت بانکی، Apple Pay، Google Pay).");
        if (sales.CryptoWallet.Length > 0) sb.AppendLine($"💲 کریپتو: {Html(sales.CryptoNetwork)}، بعد از تأیید مدیر فعال می‌شود.");
        sb.AppendLine();
        sb.Append(Disclaimer);
        await tg.SendToAsync(chatId, sb.ToString(), ct, JsonSerializer.Serialize(new { inline_keyboard = rows }));
    }

    private static string PackageWhat(SalesPackage p) =>
        p.Days > 0 ? $"{p.Days} روز سیگنال نامحدود" + (p.Signals > 0 ? $" + {p.Signals} سیگنال" : "") : $"{p.Signals} سیگنال";

    /// <summary>Taps on buy and admin buttons. Returns the short note for answerCallbackQuery, or null if not ours.</summary>
    public async Task<string?> HandleCallbackAsync(long fromId, string data, CancellationToken ct)
    {
        var parts = data.Split(':');
        if (parts.Length == 3 && parts[0] == "buy")
        {
            var pkg = subs.Sales.Packages.FirstOrDefault(p => p.Id == parts[2]);
            if (pkg is null) return "این بسته دیگر نیست";
            if (parts[1] == "stars") return await SendInvoiceAsync(fromId, pkg, ct) ? "" : "خطا، دوباره امتحان کنید";
            if (parts[1] == "crypto") { await StartCryptoAsync(fromId, pkg, ct); return ""; }
        }
        if (parts.Length == 3 && parts[0] == "pay" && fromId == AdminId)
            return await DecideCryptoAsync(parts[2], parts[1] == "ok", ct);
        return null;
    }

    private async Task<bool> SendInvoiceAsync(long chatId, SalesPackage p, CancellationToken ct)
    {
        var title = p.Title.Length > 32 ? p.Title[..32] : p.Title;
        var result = await tg.CallAsync("sendInvoice", new Dictionary<string, object?>
        {
            ["chat_id"] = chatId,
            ["title"] = title,
            ["description"] = $"سیگنال طلا XAUUSD — {PackageWhat(p)}. مشورهٔ مالی نیست.",
            ["payload"] = $"pkg:{p.Id}",
            ["currency"] = "XTR",
            ["prices"] = new[] { new { label = title, amount = p.Stars } },
        }, ct);
        return result is not null;
    }

    /// <summary>Telegram asks before taking the Stars: say yes only if the package still exists at that price.</summary>
    public async Task HandlePreCheckoutAsync(JsonElement q, CancellationToken ct)
    {
        var payload = Str(q, "invoice_payload");
        var amount = q.TryGetProperty("total_amount", out var a) ? a.GetInt32() : 0;
        var pkg = payload.StartsWith("pkg:") ? subs.Sales.Packages.FirstOrDefault(p => p.Id == payload[4..]) : null;
        var ok = pkg is not null && pkg.Stars == amount && Str(q, "currency") == "XTR";
        await tg.CallAsync("answerPreCheckoutQuery", new Dictionary<string, object?>
        {
            ["pre_checkout_query_id"] = Str(q, "id"),
            ["ok"] = ok,
            ["error_message"] = ok ? null : "این بسته تغییر کرده. لطفاً دوباره /buy را بزنید.",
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
        var sub = subs.Change(chatId, s => { SubscriberStore.Apply(s, signalsAdd, days, now); s.StarsPaid += stars; });
        subs.AddPayment(new Payment
        {
            ChatId = chatId, Method = "stars", PackageId = pkg?.Id ?? payload, Stars = stars, Reference = charge, Status = "paid", CreatedUtc = now,
        });
        log.LogInformation("Stars payment: {Stars} from {Chat} for {Package}", stars, chatId, pkg?.Id);
        await tg.SendToAsync(chatId, $"✅ <b>پرداخت موفق بود. ممنون!</b>\n{(sub is null ? "" : AccessLine(sub))}", ct, Keyboard);
        await tg.SendToAsync(AdminId, $"💰 فروش با Stars: {Html(sub?.Display ?? chatId.ToString(CultureInfo.InvariantCulture))} — {Html(pkg?.Title ?? payload)} — ⭐ {stars}\n" +
                                      $"بازپرداخت: <code>/refund {Html(charge)}</code>", ct);
        await RewardReferralAsync(chatId, ct);
    }

    private async Task StartCryptoAsync(long chatId, SalesPackage p, CancellationToken ct)
    {
        var sales = subs.Sales;
        if (sales.CryptoWallet.Length == 0) return;
        var pay = subs.AddPayment(new Payment
        {
            ChatId = chatId, Method = "crypto", PackageId = p.Id, Usd = p.CryptoUsd, Status = "waiting_tx", CreatedUtc = DateTime.UtcNow,
        });
        lock (_lock) _awaitingTx[chatId] = pay.Id;
        await tg.SendToAsync(chatId,
            $"💲 <b>پرداخت با کریپتو — {Html(p.Title)}</b>\n\n" +
            $"مبلغ: <b>{p.CryptoUsd.ToString("0.##", CultureInfo.InvariantCulture)} USDT</b>\n" +
            $"شبکه: <b>{Html(sales.CryptoNetwork)}</b>\n" +
            $"آدرس:\n<code>{Html(sales.CryptoWallet)}</code>\n\n" +
            "⚠️ فقط روی همین شبکه بفرستید؛ شبکهٔ اشتباه = پول گم می‌شود.\n" +
            "بعد از فرستادن، <b>شناسهٔ تراکنش (TX hash)</b> را همین‌جا بفرستید. بعد از تأیید مدیر فعال می‌شود.\n" +
            $"(اگر بعداً فرستادید: <code>/tx {pay.Id} شناسه</code>)", ct,
            JsonSerializer.Serialize(new { force_reply = true, input_field_placeholder = "TX hash" }));
    }

    private string TxCommand(long chatId, string text)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3) return "بنویسید: <code>/tx شمارهٔ_پرداخت شناسهٔ_تراکنش</code>";
        _ = OnCryptoTxAsync(chatId, parts[1], parts[2], CancellationToken.None);
        return "⏳ دریافت شد؛ بعد از بررسی مدیر خبر می‌دهیم.";
    }

    private async Task OnCryptoTxAsync(long chatId, string paymentId, string tx, CancellationToken ct)
    {
        tx = tx.Trim();
        if (subs.Payments().Any(p => p.Reference == tx && p.Status is "pending" or "paid"))
        {
            await tg.SendToAsync(chatId, "❌ این شناسهٔ تراکنش قبلاً ثبت شده.", ct, Keyboard);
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
            await tg.SendToAsync(chatId, "❌ این پرداخت پیدا نشد. دوباره /buy را بزنید.", ct, Keyboard);
            return;
        }
        await tg.SendToAsync(chatId, "⏳ <b>شناسهٔ تراکنش دریافت شد.</b> مدیر آن را بررسی می‌کند و بعد از تأیید، بسته فعال می‌شود.", ct, Keyboard);
        await NotifyAdminPendingAsync(pay, ct);
    }

    private async Task NotifyAdminPendingAsync(Payment pay, CancellationToken ct)
    {
        var sub = subs.Get(pay.ChatId);
        var pkg = subs.Sales.Packages.FirstOrDefault(p => p.Id == pay.PackageId);
        await tg.SendToAsync(AdminId,
            $"💲 <b>پرداخت کریپتو برای بررسی</b>\nاز: {Html(sub?.Display ?? "?")} (<code>{pay.ChatId}</code>)\n" +
            $"بسته: {Html(pkg?.Title ?? pay.PackageId)} — {pay.Usd.ToString("0.##", CultureInfo.InvariantCulture)} USDT\n" +
            $"TX: <code>{Html(pay.Reference ?? "")}</code>\n\n" +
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
        if (approve)
        {
            var now = DateTime.UtcNow;
            var sub = subs.Change(pay.ChatId, s => { SubscriberStore.Apply(s, pkg?.Signals ?? 0, pkg?.Days ?? 0, now); s.UsdPaid += pay.Usd; });
            await tg.SendToAsync(pay.ChatId, $"✅ <b>پرداخت شما تأیید شد. ممنون!</b>\n{(sub is null ? "" : AccessLine(sub))}", ct, Keyboard);
            await RewardReferralAsync(pay.ChatId, ct);
            return "✅ تأیید شد";
        }
        await tg.SendToAsync(pay.ChatId, "❌ پرداخت کریپتوی شما تأیید نشد (مبلغ یا تراکنش پیدا نشد). برای سوال: /paysupport", ct, Keyboard);
        return "❌ رد شد";
    }

    // ---------------------------------------------------------------- sending signals

    /// <summary>
    /// Sends a new signal to every user with access and takes one signal from their balance (VIP and unlimited
    /// users pay nothing). Users without signals left get a short notice, at most every 12 hours.
    /// Returns the chat IDs that received it. Demo signals are never sent to users.
    /// </summary>
    public async Task<List<long>> BroadcastSignalAsync(Signal signal, byte[] png, CancellationToken ct)
    {
        var sent = new List<long>();
        if (signal.IsDemo) return sent;
        var sales = subs.Sales;
        var text = tg.PublicSignalText(signal);
        foreach (var user in subs.All().Where(u => u.ChatId != AdminId && !u.Blocked && !u.Gone))
        {
            var now = DateTime.UtcNow;
            var free = !sales.Enabled || user.IsVip(now);
            if (!free && user.Credits <= 0)
            {
                if (user.LastNoCreditNoticeUtc is null || now - user.LastNoCreditNoticeUtc > TimeSpan.FromHours(12))
                {
                    subs.Change(user.ChatId, s => s.LastNoCreditNoticeUtc = now);
                    await tg.SendToAsync(user.ChatId, $"🔔 <b>سیگنال جدید طلا ({(signal.Side == Side.Buy ? "خرید" : "فروش")}) همین حالا برای اعضا فرستاده شد.</b>\n" +
                                                      "سیگنال شما تمام شده. برای گرفتن سیگنال‌های بعدی: /buy", ct, Keyboard);
                }
                continue;
            }
            // Take the signal first, give it back if Telegram cannot deliver.
            var after = subs.Change(user.ChatId, s => { if (!free) s.Credits--; s.SignalsReceived++; })!;
            if (png.Length > 0) await tg.SendPhotoToChatAsync(user.ChatId, png, $"XAUUSD {(signal.Side == Side.Buy ? "BUY" : "SELL")} #{signal.Id}", ct);
            var note = free ? "" : after.Credits switch
            {
                0 => "\n\n📭 این آخرین سیگنال شما بود. برای ادامه: /buy",
                <= 2 => $"\n\n📦 {after.Credits} سیگنال دیگر دارید. /buy",
                _ => "",
            };
            if (await tg.SendToAsync(user.ChatId, text + note, ct, Keyboard))
            {
                sent.Add(user.ChatId);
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

    /// <summary>TP/SL/cancel updates go to everyone who received the signal.</summary>
    public async Task BroadcastUpdateAsync(Signal signal, string updateText, CancellationToken ct)
    {
        var message = TelegramNotifier.UpdateMessage(signal, updateText);
        foreach (var chatId in signal.SentTo.Distinct())
        {
            await tg.SendToAsync(chatId, message, ct);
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
            default: return null;
        }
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
        await tg.SendToAsync(user.ChatId, $"🎁 <b>هدیه از مدیر: {gift}</b>\n{AccessLine(after!)}", ct, Keyboard);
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
        await tg.SendToAsync(pay.ChatId, $"↩️ {pay.Stars} Stars به شما برگردانده شد.", ct, Keyboard);
        return $"✅ {pay.Stars} Stars برگردانده شد.";
    }

    private async Task<string> BroadcastTextAsync(string message, CancellationToken ct)
    {
        var n = 0;
        foreach (var u in subs.All().Where(u => u.ChatId != AdminId && !u.Blocked && !u.Gone))
        {
            if (await tg.SendToAsync(u.ChatId, "📢 " + Html(message), ct, Keyboard)) n++;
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
        sb.AppendLine($"پشتیبانی: {Html(s.SupportContact.Length > 0 ? s.SupportContact : "—")} (<code>/sales support @name</code>)");
        sb.AppendLine($"جایزهٔ دعوت: <b>{s.ReferralBonus}</b> سیگنال برای هر دوستی که خرید کند (<code>/sales referral 3</code>)");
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
