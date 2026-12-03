using System.Globalization;
using GoldSignal.Core;
using Microsoft.Extensions.Options;

namespace GoldSignal.Web.Services;

/// <summary>
/// Keeps the bot honest about being offline and keeps your data safe:
/// a heartbeat file written on every run (so after a restart the bot can tell you how long it was off,
/// and whether signals may have been missed), and a daily backup of the database and settings.
/// </summary>
public sealed class UptimeService(SignalStore store, BotSettings settings, IOptions<AppOptions> options, ILogger<UptimeService> log)
{
    /// <summary>How many daily backups to keep.</summary>
    public const int KeepBackups = 14;

    private string Folder => options.Value.DataFolder;
    private string HeartbeatPath => Path.Combine(Folder, "heartbeat.txt");
    private bool _startupChecked;

    /// <summary>
    /// On the first run after a start: the Telegram message to send if the bot was off for more than 30 minutes
    /// while the gold market was open, else null. Later runs return null.
    /// </summary>
    public string? StartupMessage(DateTime nowUtc)
    {
        if (_startupChecked) return null;
        _startupChecked = true;
        if (!File.Exists(HeartbeatPath)) return null;
        if (!DateTime.TryParse(File.ReadAllText(HeartbeatPath).Trim(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var last))
            return null;
        return OfflineMessage(last.ToUniversalTime(), nowUtc, settings);
    }

    /// <summary>The "bot was off" text, or null when the gap was short or the market was closed the whole time.</summary>
    public static string? OfflineMessage(DateTime lastUtc, DateTime nowUtc, BotSettings settings)
    {
        var gap = nowUtc - lastUtc;
        if (gap < TimeSpan.FromMinutes(30)) return null;
        var marketMinutes = 0;
        for (var t = lastUtc; t < nowUtc; t = t.AddMinutes(15))
            if (MarketClock.IsMarketOpen(t)) marketMinutes += 15;
        if (marketMinutes < 30) return null;
        var hours = (int)gap.TotalHours;
        var length = hours > 0 ? $"{hours} ساعت و {gap.Minutes} دقیقه" : $"{gap.Minutes} دقیقه";
        return "🟢 <b>ربات دوباره روشن شد</b>\n" +
               $"⚠️ ربات از {settings.Day(lastUtc)} {settings.Time(lastUtc)} تا {settings.Time(nowUtc)} ({length}) خاموش بود " +
               "و بازار در این مدت باز بود؛ ممکن است سیگنالی از دست رفته باشد.\n" +
               "معامله‌های باز را روی چارت بروکر خودتان چک کنید. برای ۲۴ ساعته: docs/DEPLOY.md";
    }

    /// <summary>When the signal check last ran, or null if never.</summary>
    public DateTime? LastBeatUtc()
    {
        try
        {
            return File.Exists(HeartbeatPath) &&
                   DateTime.TryParse(File.ReadAllText(HeartbeatPath).Trim(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t)
                ? t.ToUniversalTime() : null;
        }
        catch (IOException) { return null; }
    }

    public void Beat(DateTime nowUtc)
    {
        try { File.WriteAllText(HeartbeatPath, nowUtc.ToString("O", CultureInfo.InvariantCulture)); }
        catch (IOException ex) { log.LogWarning(ex, "Could not write the heartbeat"); }
    }

    /// <summary>Once a day: copies the database and settings to data/backups/yyyy-MM-dd and removes old copies.</summary>
    public void DailyBackup(DateTime nowUtc)
    {
        var root = Path.Combine(Folder, "backups");
        var dir = Path.Combine(root, nowUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        if (Directory.Exists(dir)) return;
        try
        {
            Directory.CreateDirectory(dir);
            store.BackupTo(Path.Combine(dir, "goldsignal.db"));
            foreach (var name in new[] { "bot-settings.json", "subscribers.json" })
            {
                var src = Path.Combine(Folder, name);
                if (File.Exists(src)) File.Copy(src, Path.Combine(dir, name), overwrite: true);
            }
            foreach (var old in Directory.GetDirectories(root).OrderByDescending(d => d).Skip(KeepBackups))
                Directory.Delete(old, recursive: true);
            log.LogInformation("Backup written to {Dir}", dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            log.LogWarning(ex, "Daily backup failed");
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }
}
