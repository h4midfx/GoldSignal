using System.Globalization;
using System.Text;
using System.Text.Json;
using GoldSignal.Core;
using Microsoft.Extensions.Options;

namespace GoldSignal.Web.Services;

/// <summary>
/// Admin tools for the journal (Telegram /journal and the web page): clear "took it / skipped" and your own close
/// for one or all signals, delete one signal, or delete all finished signals. Every delete makes a backup first
/// (data/backups/before-delete-…db) and deleted setups are never sent again.
/// </summary>
public sealed class JournalAdmin(SignalStore store, IOptions<AppOptions> options, ILogger<JournalAdmin> log)
{
    public const string Usage =
        "📓 <b>مدیریت ژورنال</b>\n" +
        "<code>/journal clear 12</code> — پاک کردن «گرفتم/نگرفتم» و بستن دستی #12\n" +
        "<code>/journal reset</code> — پاک کردن این علامت‌ها برای همهٔ سیگنال‌ها\n" +
        "<code>/journal del 12</code> — حذف کامل سیگنال #12\n" +
        "<code>/journal wipe</code> — حذف همهٔ سیگنال‌های تمام‌شده (باز‌ها می‌مانند)\n" +
        "قبل از هر حذف یک نسخهٔ پشتیبان ساخته می‌شود.";

    /// <summary>Clears Taken and your own close of one signal. Returns false if not found.</summary>
    public bool Clear(long id)
    {
        if (store.Get(id) is not { } s) return false;
        Reset(s);
        store.Update(s);
        return true;
    }

    /// <summary>Clears Taken and your own close of every signal. Returns how many changed.</summary>
    public int ClearAll()
    {
        var n = 0;
        foreach (var s in store.GetAll().Where(s => s.Taken is not null || s.MyResultR is not null))
        {
            Reset(s);
            store.Update(s);
            n++;
        }
        return n;
    }

    private static void Reset(Signal s)
    {
        s.Taken = null;
        SignalTracker.ClearManualClose(s);
    }

    /// <summary>Deletes one signal (open ones too) after a backup. Returns the backup file, or null if not found.</summary>
    public string? Delete(long id)
    {
        if (store.Get(id) is null) return null;
        var backup = Backup();
        store.Delete([id]);
        log.LogInformation("Signal #{Id} deleted by the admin (backup {Backup})", id, backup);
        return backup;
    }

    /// <summary>Deletes every finished signal after a backup; open ones are kept. Returns (count, backup file).</summary>
    public (int Count, string? Backup) DeleteFinished()
    {
        var ids = store.GetAll().Where(s => !s.IsOpen).Select(s => s.Id).ToList();
        if (ids.Count == 0) return (0, null);
        var backup = Backup();
        var n = store.Delete(ids, onlyFinished: true);
        log.LogInformation("{Count} finished signals deleted by the admin (backup {Backup})", n, backup);
        return (n, backup);
    }

    private string Backup()
    {
        var folder = Path.Combine(options.Value.DataFolder, "backups");
        Directory.CreateDirectory(folder);
        var file = $"before-delete-{DateTime.UtcNow:yyyy-MM-dd-HHmmss}.db";
        store.BackupTo(Path.Combine(folder, file));
        return "backups/" + file;
    }

    // ---------------------------------------------------------------- Telegram

    /// <summary>The «📓 Journal» panel: the last 10 signals with 🧹 (clear marks) and 🗑 (delete) buttons.</summary>
    public (string Text, string Markup) Panel()
    {
        var list = store.GetRecent(10);
        var sb = new StringBuilder("📓 <b>ژورنال</b>\n🧹 = پاک کردن «گرفتم/نگرفتم» و بستن دستی | 🗑 = حذف کامل (با پشتیبان)\n\n");
        if (list.Count == 0) sb.AppendLine("📭 هنوز سیگنالی نیست.");
        foreach (var s in list) sb.AppendLine(Line(s));
        var rows = list.Select(s => new object[]
        {
            new { text = $"🧹 #{s.Id}", callback_data = $"jp:clr:{s.Id}" },
            new { text = $"🗑 #{s.Id}", callback_data = $"jp:del:{s.Id}" },
        }).ToList();
        rows.Add([
            new { text = "🧹 ژورنال همه", callback_data = "jp:reset" },
            new { text = "🗑 حذف تمام‌شده‌ها", callback_data = "jp:wipe" },
        ]);
        return (sb.ToString(), JsonSerializer.Serialize(new { inline_keyboard = rows }));
    }

    /// <summary>/journal … for the admin: the reply text and buttons (null markup = the normal keyboard).</summary>
    public (string Text, string? Markup) Command(string text)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var action = parts.Length >= 2 ? parts[1].ToLowerInvariant() : "";
        long id = 0;
        var hasId = parts.Length >= 3 && long.TryParse(parts[2].TrimStart('#'), NumberStyles.Integer, CultureInfo.InvariantCulture, out id);
        switch (action)
        {
            case "clear" when hasId:
                return (Clear(id) ? $"✅ ژورنال #{id} پاک شد (گرفتم/نگرفتم و بستن دستی)." : $"❌ سیگنال #{id} پیدا نشد.", null);
            case "reset":
                return ("⚠️ <b>علامت‌های ژورنال همهٔ سیگنال‌ها پاک شود؟</b>\n«گرفتم/نگرفتم» و قیمت‌های بستن دستی پاک می‌شوند؛ خود سیگنال‌ها می‌مانند.",
                        Confirm("✅ بله، پاک کن", "jr:reset"));
            case "del" or "delete" when hasId:
                if (store.Get(id) is not { } s) return ($"❌ سیگنال #{id} پیدا نشد.", null);
                return ($"⚠️ <b>سیگنال #{id} کامل حذف شود؟</b>\n{Line(s)}\n" +
                        (s.IsOpen ? "این سیگنال هنوز باز است؛ بعد از حذف، دیگر دنبال نمی‌شود و آپدیتی به مشترکین نمی‌رود.\n" : "") +
                        "قبلش نسخهٔ پشتیبان ساخته می‌شود.", Confirm($"🗑 بله، #{id} حذف شود", $"jr:del:{id}"));
            case "wipe":
                var finished = store.GetAll().Count(s => !s.IsOpen);
                return finished == 0
                    ? ("📭 سیگنال تمام‌شده‌ای برای حذف نیست.", null)
                    : ($"⚠️ <b>همهٔ {finished} سیگنال تمام‌شده حذف شوند؟</b>\nآمار، تاریخچه و نتیجه‌ها از صفر شروع می‌شوند. سیگنال‌های باز می‌مانند.\nقبلش نسخهٔ پشتیبان ساخته می‌شود.",
                       Confirm($"🗑 بله، {finished} سیگنال حذف شود", "jr:wipe"));
            default:
                return (Usage + "\n\n" + Recent(), null);
        }
    }

    /// <summary>The confirm buttons. Returns the reply, or null when the data is not ours.</summary>
    public string? Confirmed(string data)
    {
        var p = data.Split(':');
        if (p.Length < 2 || p[0] != "jr") return null;
        switch (p[1])
        {
            case "no":
                return "↩️ لغو شد؛ چیزی تغییر نکرد.";
            case "reset":
                return $"✅ ژورنال {ClearAll()} سیگنال پاک شد.";
            case "del" when p.Length == 3 && long.TryParse(p[2], out var id):
                return Delete(id) is { } b ? $"🗑 سیگنال #{id} حذف شد.\n💾 پشتیبان: <code>data/{b}</code>" : $"❌ سیگنال #{id} پیدا نشد.";
            case "wipe":
                var (n, backup) = DeleteFinished();
                return n == 0 ? "📭 چیزی برای حذف نبود." : $"🗑 {n} سیگنال تمام‌شده حذف شد.\n💾 پشتیبان: <code>data/{backup}</code>";
            default:
                return null;
        }
    }

    private static string Confirm(string yes, string data) => JsonSerializer.Serialize(new
    {
        inline_keyboard = new[] { new[] { new { text = yes, callback_data = data }, new { text = "↩️ نه", callback_data = "jr:no" } } },
    });

    private string Recent()
    {
        var list = store.GetRecent(10);
        if (list.Count == 0) return "📭 هنوز سیگنالی نیست.";
        var sb = new StringBuilder("<b>۱۰ سیگنال آخر:</b>\n");
        foreach (var s in list) sb.AppendLine(Line(s));
        return sb.ToString();
    }

    private static string Line(Signal s)
    {
        var journal = s.Taken switch { true => "✅ گرفتم", false => "❌ نگرفتم", _ => "—" };
        var mine = s.MyResultR is { } r ? $" | بستن من {r.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R" : "";
        return $"#{s.Id} {SignalTexts.DisplayMarket(s)} {(s.Side == Side.Buy ? "خرید" : "فروش")} {s.Entry.ToString("F" + s.PriceDigits, CultureInfo.InvariantCulture)}" +
               $"{(s.IsDemo ? " (دمو)" : "")} — {journal}{mine}";
    }
}
