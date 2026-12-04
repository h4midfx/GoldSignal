using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace GoldSignal.Web.Services;

public sealed class SupportMessage
{
    public bool FromAdmin { get; set; }
    public string Text { get; set; } = "";
    public DateTime Utc { get; set; }
}

public sealed class SupportTicket
{
    public int Id { get; set; }
    public long ChatId { get; set; }
    public string Name { get; set; } = "";
    public bool Open { get; set; } = true;
    public DateTime CreatedUtc { get; set; }
    public List<SupportMessage> Messages { get; set; } = [];
}

/// <summary>
/// Phase 38: a support inbox with buttons. A user taps «💬 پشتیبانی / Support» and writes; the admin gets it with
/// «↩️ جواب» and «✅ بستن». The answer goes back to the user, who can write again into the same ticket. Your own
/// Telegram account is never shown. Kept in data/support.json. At most 6 user messages an hour, 2000 characters each.
/// </summary>
public sealed class SupportDesk
{
    public static readonly string[] Button = ["💬 پشتیبانی", "💬 Support"];
    private const int MaxLength = 2000;
    private const int MaxPerHour = 6;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _path;
    private readonly Lock _lock = new();
    private readonly List<SupportTicket> _tickets;
    private readonly Dictionary<long, int> _userWriting = []; // user chat → ticket id (0 = new ticket)
    private int? _adminReplyTo;

    public SupportDesk(IOptions<AppOptions> options) : this(Path.Combine(options.Value.DataFolder, "support.json")) { }

    public SupportDesk(string path)
    {
        _path = path;
        try { _tickets = File.Exists(path) ? JsonSerializer.Deserialize<List<SupportTicket>>(File.ReadAllText(path)) ?? [] : []; }
        catch (JsonException) { _tickets = []; }
    }

    public List<SupportTicket> OpenTickets() { lock (_lock) return _tickets.Where(t => t.Open).OrderBy(t => t.Id).ToList(); }
    public SupportTicket? Get(int id) { lock (_lock) return _tickets.FirstOrDefault(t => t.Id == id); }

    /// <summary>The user tapped the button or «write again»: their next message goes to this ticket (0 = a new one).</summary>
    public void StartWriting(long chatId, int ticketId = 0) { lock (_lock) _userWriting[chatId] = ticketId; }

    /// <summary>Is this user's message meant for support? Then it is taken (once).</summary>
    public bool TakeWriting(long chatId, out int ticketId) { lock (_lock) return _userWriting.Remove(chatId, out ticketId); }

    public void StartAdminReply(int ticketId) { lock (_lock) _adminReplyTo = ticketId; }
    public int? TakeAdminReply() { lock (_lock) { var t = _adminReplyTo; _adminReplyTo = null; return t; } }

    /// <summary>Adds the user's message (to their open ticket, or a new one). Null + reason when refused.</summary>
    public (SupportTicket? Ticket, string? Refused) AddFromUser(long chatId, string name, string text, int ticketId, DateTime nowUtc)
    {
        text = text.Trim();
        if (text.Length == 0) return (null, "EMPTY");
        if (text.Length > MaxLength) text = text[..MaxLength];
        lock (_lock)
        {
            var recent = _tickets.Where(t => t.ChatId == chatId).SelectMany(t => t.Messages)
                .Count(m => !m.FromAdmin && nowUtc - m.Utc < TimeSpan.FromHours(1));
            if (recent >= MaxPerHour) return (null, "TOO_MANY");
            var ticket = _tickets.FirstOrDefault(t => t.Id == ticketId && t.ChatId == chatId)
                         ?? _tickets.FirstOrDefault(t => t.ChatId == chatId && t.Open);
            if (ticket is null)
            {
                ticket = new SupportTicket { Id = _tickets.Count == 0 ? 1 : _tickets.Max(t => t.Id) + 1, ChatId = chatId, CreatedUtc = nowUtc };
                _tickets.Add(ticket);
            }
            ticket.Name = name;
            ticket.Open = true;
            ticket.Messages.Add(new SupportMessage { Text = text, Utc = nowUtc });
            Save();
            return (ticket, null);
        }
    }

    public SupportTicket? AddFromAdmin(int ticketId, string text, DateTime nowUtc)
    {
        lock (_lock)
        {
            var ticket = _tickets.FirstOrDefault(t => t.Id == ticketId);
            if (ticket is null) return null;
            ticket.Messages.Add(new SupportMessage { FromAdmin = true, Text = text.Trim().Length > MaxLength ? text.Trim()[..MaxLength] : text.Trim(), Utc = nowUtc });
            Save();
            return ticket;
        }
    }

    public SupportTicket? Close(int ticketId)
    {
        lock (_lock)
        {
            var ticket = _tickets.FirstOrDefault(t => t.Id == ticketId);
            if (ticket is null) return null;
            ticket.Open = false;
            Save();
            return ticket;
        }
    }

    /// <summary>What the admin sees for a new user message, with its buttons.</summary>
    public static (string Text, string Markup) AdminView(SupportTicket t)
    {
        var sb = new StringBuilder($"💬 <b>پشتیبانی #{t.Id}</b> — {WebUtility.HtmlEncode(t.Name)} (<code>{t.ChatId}</code>)\n");
        foreach (var m in t.Messages.TakeLast(4))
            sb.AppendLine($"{(m.FromAdmin ? "↩️ شما" : "👤")}: {WebUtility.HtmlEncode(m.Text)}");
        return (sb.ToString(), AdminButtons(t.Id));
    }

    public static string AdminButtons(int id) => JsonSerializer.Serialize(new
    {
        inline_keyboard = new[]
        {
            new[] { new { text = "↩️ جواب", callback_data = $"sp:r:{id}" }, new { text = "✅ بستن", callback_data = $"sp:c:{id}" } },
            new[] { new { text = "🧠 پیش‌نویس AI", callback_data = $"sp:ai:{id}" } },
        },
    });

    /// <summary>The admin's list of open tickets (👑 → «💬 پیام‌های پشتیبانی»).</summary>
    public (string Text, string Markup) Inbox(BotSettings settings)
    {
        var open = OpenTickets();
        var sb = new StringBuilder($"💬 <b>پیام‌های پشتیبانی باز: {open.Count}</b>\n");
        if (open.Count == 0) sb.AppendLine("همه جواب داده شده 👍");
        foreach (var t in open.Take(15))
        {
            var last = t.Messages[^1];
            sb.AppendLine($"\n#{t.Id} {WebUtility.HtmlEncode(t.Name)} — {settings.Date(last.Utc)} {settings.Time(last.Utc)} {(last.FromAdmin ? "(منتظر کاربر)" : "⏳ منتظر شما")}");
            sb.AppendLine("  " + WebUtility.HtmlEncode(last.Text.Length > 120 ? last.Text[..120] + "…" : last.Text));
        }
        var rows = open.Take(10).Select(t => new object[]
        {
            new { text = $"↩️ #{t.Id}", callback_data = $"sp:r:{t.Id}" }, new { text = $"✅ بستن #{t.Id}", callback_data = $"sp:c:{t.Id}" },
        }).ToList();
        return (sb.ToString(), JsonSerializer.Serialize(new { inline_keyboard = rows }));
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_tickets, Json));
        File.Move(tmp, _path, true);
    }

    public static string Count(int n) => n.ToString(CultureInfo.InvariantCulture);
}
