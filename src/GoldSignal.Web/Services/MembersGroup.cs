using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace GoldSignal.Web.Services;

/// <summary>
/// Phase 51: a private Telegram members group and a public community chat.
/// • Add the bot to your group as an admin (with "invite users" and "ban users"); the bot asks you once whether to use it.
/// • Members tap ⚙️ → «👥 گروه اعضا» and get a personal one-time invite link (1 person, valid 1 hour).
/// • Who may join: VIP only (default) or everyone with signals left. When that ends, the bot removes them from the
///   group (a kick, not a ban: they can come back after paying again) and tells them.
/// • Optionally the group also gets every signal, chart and update (on by default).
/// • A public community chat link (any t.me link) can be shown to everyone in ⚙️ and Help.
/// </summary>
public sealed class MembersGroup(SubscriberStore subs, TelegramNotifier tg, IOptions<AppOptions> options, ILogger<MembersGroup> log)
{
    private readonly Dictionary<long, string> _offered = [];
    private long AdminId => long.TryParse(options.Value.TelegramChatId, out var id) ? id : 0;

    private static string L(string lang, string fa, string en) => lang == "en" ? en : fa;

    public static bool MayJoin(Subscriber u, SalesSettings sales, DateTime nowUtc) =>
        !u.Blocked && (sales.GroupWho == "all" ? u.HasAccess(nowUtc) : u.IsVip(nowUtc));

    /// <summary>The bot was added to (or removed from) a group: offer it to the admin as the members group.</summary>
    public async Task OnMyChatMemberAsync(JsonElement update, CancellationToken ct)
    {
        var chat = update.GetProperty("chat");
        var type = chat.TryGetProperty("type", out var t) ? t.GetString() : null;
        if (type is not ("group" or "supergroup")) return;
        var id = chat.GetProperty("id").GetInt64();
        var title = chat.TryGetProperty("title", out var ti) ? ti.GetString() ?? "" : "";
        var status = update.GetProperty("new_chat_member").GetProperty("status").GetString();
        var by = update.TryGetProperty("from", out var f) && f.TryGetProperty("id", out var fid) ? fid.GetInt64() : 0;
        if (status is "left" or "kicked")
        {
            if (subs.Sales.GroupChatId == id)
            {
                var s = subs.Sales; s.GroupChatId = null; subs.UpdateSales(s);
                await tg.SendToAsync(AdminId, $"👥 ربات از گروه «{WebUtility.HtmlEncode(title)}» بیرون شد؛ گروه اعضا خاموش شد.", ct);
            }
            return;
        }
        if (by != AdminId) { log.LogInformation("Bot added to group {Id} by someone else; ignored", id); return; }
        lock (_offered) _offered[id] = title;
        await tg.SendToAsync(AdminId,
            $"👥 ربات به گروه «{WebUtility.HtmlEncode(title)}» اضافه شد ({(status == "administrator" ? "ادمین ✅" : "⚠️ هنوز ادمین نیست — برای لینک دعوت و بیرون کردن باید ادمین باشد")}).\nاین گروه، گروه اعضا باشد؟", ct,
            JsonSerializer.Serialize(new { inline_keyboard = new[] { new[] { new { text = "✅ بله، گروه اعضا", callback_data = $"cmd:/group set {id}" } } } }));
    }

    /// <summary>/group · set ID · off · who vip|all · signals · community URL|off</summary>
    public (string Text, string Markup) Command(string text)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var s = subs.Sales;
        string? note = null;
        if (parts.Length >= 2)
        {
            switch (parts[1])
            {
                case "set" when parts.Length == 3 && long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && id < 0:
                    s.GroupChatId = id;
                    lock (_offered) s.GroupTitle = _offered.GetValueOrDefault(id, s.GroupTitle);
                    note = "✅ گروه اعضا وصل شد.";
                    break;
                case "off": s.GroupChatId = null; note = "⛔ گروه اعضا خاموش شد."; break;
                case "who" when parts.Length == 3 && parts[2] is "vip" or "all": s.GroupWho = parts[2]; break;
                case "signals": s.GroupSignals = !s.GroupSignals; break;
                case "community" when parts.Length == 3:
                    var url = parts[2];
                    if (url == "off") s.CommunityLink = "";
                    else if (url.StartsWith("https://t.me/", StringComparison.OrdinalIgnoreCase) && url.Length < 120 && !url.Contains('"')) s.CommunityLink = url;
                    else note = "❌ لینک باید با https://t.me/ شروع شود";
                    break;
            }
            if (note is null || !note.StartsWith('❌')) subs.UpdateSales(s);
            s = subs.Sales;
        }
        var sb = new StringBuilder(note is null ? "" : note + "\n\n");
        sb.AppendLine("👥 <b>گروه تلگرام</b>\n");
        sb.AppendLine(s.GroupChatId is null
            ? "گروه اعضا: <b>وصل نیست</b>\nربات را به گروه خصوصی خود اضافه و <b>ادمین</b> کنید (اجازهٔ دعوت و بن). خودش می‌پرسد."
            : $"گروه اعضا: <b>{WebUtility.HtmlEncode(s.GroupTitle.Length > 0 ? s.GroupTitle : s.GroupChatId.ToString()!)}</b>");
        sb.AppendLine($"چه کسی می‌تواند وارد شود: <b>{(s.GroupWho == "all" ? "همه با سیگنال باقی‌مانده" : "فقط VIP")}</b> (وقتی تمام شد، ربات بیرون می‌کند)");
        sb.AppendLine($"سیگنال‌ها در گروه هم فرستاده شود: <b>{(s.GroupSignals ? "بله ✅" : "نه ⛔")}</b>");
        sb.AppendLine($"گروه گفتگوی عمومی: {(s.CommunityLink.Length > 0 ? WebUtility.HtmlEncode(s.CommunityLink) : "—")}");
        sb.Append("\nاعضا لینک شخصی (یک‌نفره، ۱ ساعت) را از ⚙️ → «👥 گروه اعضا» می‌گیرند.");
        var rows = new List<object[]>();
        if (s.GroupChatId is not null)
        {
            rows.Add([new { text = s.GroupWho == "all" ? "👑 فقط VIP" : "🎟 همه با سیگنال", callback_data = s.GroupWho == "all" ? "cmd:/group who vip" : "cmd:/group who all" },
                      new { text = s.GroupSignals ? "⛔ سیگنال در گروه نه" : "✅ سیگنال در گروه", callback_data = "cmd:/group signals" }]);
            rows.Add([new { text = "🔌 قطع گروه اعضا", callback_data = "cmd:/group off" }]);
        }
        rows.Add([new { text = "✏️ لینک گروه گفتگو", callback_data = "ask:/group community" },
                  new { text = "🗑 بدون گروه گفتگو", callback_data = "cmd:/group community off" }]);
        return (sb.ToString(), JsonSerializer.Serialize(new { inline_keyboard = rows }));
    }

    /// <summary>A personal invite link for one user, or the reason why not (in their language).</summary>
    public async Task<string> InviteAsync(Subscriber u, CancellationToken ct)
    {
        var sales = subs.Sales;
        var lang = u.Lang;
        if (sales.GroupChatId is not { } group) return L(lang, "فعلاً گروه اعضا نداریم.", "There is no members group yet.");
        if (!MayJoin(u, sales, DateTime.UtcNow))
            return sales.GroupWho == "all"
                ? L(lang, "👥 گروه اعضا برای کسانی است که سیگنال دارند. خرید: 💎", "👥 The members group is for users with signals. Buy: 💎")
                : L(lang, "👑 گروه اعضا فقط برای VIP است. خرید: 💎", "👑 The members group is for VIP only. Buy: 💎");
        var res = await tg.CallAsync("createChatInviteLink", new Dictionary<string, object?>
        {
            ["chat_id"] = group,
            ["name"] = $"u{u.ChatId}",
            ["member_limit"] = 1,
            ["expire_date"] = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(),
        }, ct);
        if (res is not { } r || !r.TryGetProperty("invite_link", out var link))
        {
            await tg.SendToAsync(AdminId, "⚠️ ربات نتوانست لینک دعوت گروه بسازد؛ ربات باید در گروه ادمین با اجازهٔ «دعوت کاربر» باشد.", ct);
            return L(lang, "❌ لینک ساخته نشد؛ به مدیر خبر داده شد.", "❌ Could not make the link; the admin was told.");
        }
        subs.Change(u.ChatId, s => s.GroupLinkUtc = DateTime.UtcNow);
        return L(lang, $"👥 لینک شخصی شما (فقط برای یک نفر، تا ۱ ساعت):\n{link.GetString()}",
                       $"👥 Your personal link (one person, valid 1 hour):\n{link.GetString()}");
    }

    /// <summary>Every run: users who got a link but may no longer be in the group are removed (kick, not ban).</summary>
    public async Task CleanupAsync(DateTime nowUtc, CancellationToken ct)
    {
        var sales = subs.Sales;
        if (sales.GroupChatId is not { } group) return;
        foreach (var u in subs.All().Where(u => u.GroupLinkUtc is not null && u.ChatId != AdminId && !MayJoin(u, sales, nowUtc)))
        {
            var ban = await tg.CallAsync("banChatMember", new Dictionary<string, object?>
            {
                ["chat_id"] = group, ["user_id"] = u.ChatId, ["until_date"] = DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeSeconds(),
            }, ct);
            await tg.CallAsync("unbanChatMember", new Dictionary<string, object?> { ["chat_id"] = group, ["user_id"] = u.ChatId, ["only_if_banned"] = true }, ct);
            if (ban is null) { log.LogWarning("Could not remove {Chat} from the members group", u.ChatId); continue; }
            subs.Change(u.ChatId, s => s.GroupLinkUtc = null);
            await tg.SendToAsync(u.ChatId, L(u.Lang, "👥 دسترسی شما به گروه اعضا تمام شد. بعد از تمدید دوباره لینک بگیرید (⚙️).",
                "👥 Your members group access has ended. Get a new link after renewing (⚙️)."), ct);
        }
    }
}
