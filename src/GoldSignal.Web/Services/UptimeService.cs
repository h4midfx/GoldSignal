using System.IO.Compression;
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

    /// <summary>Phase 157: the file scripts/start-bot.ps1 touches every minute while it watches the bot.</summary>
    public string WatchdogFile { get; init; } = Path.Combine("..", "..", "logs", "watchdog-alive.txt");
    private bool _watchdogDown;

    /// <summary>
    /// Phase 157: one admin message when the watchdog stops touching its file (then a crash would not restart the
    /// bot) and one when it is back. Nothing when the bot was started without the watchdog (no file at all).
    /// </summary>
    public string? WatchdogNotice(DateTime nowUtc)
    {
        if (!File.Exists(WatchdogFile)) return null;
        var age = nowUtc - File.GetLastWriteTimeUtc(WatchdogFile);
        if (age > TimeSpan.FromMinutes(5) && !_watchdogDown)
        {
            _watchdogDown = true;
            return "⚠️ <b>نگهبان ربات (watchdog) کار نمی‌کند</b>\n" +
                   $"از {(int)age.TotalMinutes} دقیقه پیش خبری از آن نیست. ربات الان کار می‌کند، ولی اگر بسته شود خودش دوباره روشن نمی‌شود.\n" +
                   "روشن کردن: <code>powershell -ExecutionPolicy Bypass -File scripts\\start-bot.ps1</code>";
        }
        if (age <= TimeSpan.FromMinutes(5) && _watchdogDown)
        {
            _watchdogDown = false;
            return "✅ نگهبان ربات (watchdog) دوباره کار می‌کند.";
        }
        return null;
    }

    public void Beat(DateTime nowUtc)
    {
        try { File.WriteAllText(HeartbeatPath, nowUtc.ToString("O", CultureInfo.InvariantCulture)); }
        catch (IOException ex) { log.LogWarning(ex, "Could not write the heartbeat"); }
    }

    /// <summary>
    /// The files a backup holds besides the database. Secrets are left out on purpose: the MetaApi token
    /// (metaapi-token.txt) and appsettings.Local.json never go into a backup that may be sent to Telegram.
    /// </summary>
    public static readonly string[] BackupFiles =
        ["bot-settings.json", "subscribers.json", "autotrade.json", "shadow-markets.json", "shadow-london.json", "support.json", "backup-price-offset.txt"];

    /// <summary>Once a day: copies the database and settings to data/backups/yyyy-MM-dd and removes old copies.
    /// Returns the new folder, or null when today's backup already exists or failed.</summary>
    public string? DailyBackup(DateTime nowUtc)
    {
        var root = Path.Combine(Folder, "backups");
        var dir = Path.Combine(root, nowUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        if (Directory.Exists(dir)) return null;
        try
        {
            WriteBackup(dir);
            foreach (var old in Directory.GetDirectories(root).OrderByDescending(d => d).Skip(KeepBackups))
                Directory.Delete(old, recursive: true);
            log.LogInformation("Backup written to {Dir}", dir);
            return dir;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            log.LogWarning(ex, "Daily backup failed");
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
            return null;
        }
    }

    private void WriteBackup(string dir)
    {
        Directory.CreateDirectory(dir);
        store.BackupTo(Path.Combine(dir, "goldsignal.db"));
        foreach (var name in BackupFiles)
        {
            var src = Path.Combine(Folder, name);
            if (File.Exists(src)) File.Copy(src, Path.Combine(dir, name), overwrite: true);
        }
    }

    /// <summary>A backup folder as a zip file in memory (for Telegram, which takes up to 50 MB).</summary>
    public static byte[] Zip(string dir)
    {
        using var ms = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            foreach (var file in Directory.GetFiles(dir))
                zip.CreateEntryFromFile(file, Path.GetFileName(file), System.IO.Compression.CompressionLevel.Optimal);
        return ms.ToArray();
    }

    /// <summary>A fresh backup right now, zipped (the «💾 Backup now» button). Nothing is kept on disk.</summary>
    public byte[] ZipNow()
    {
        var dir = Path.Combine(Path.GetTempPath(), "goldsignal-backup-" + Guid.NewGuid().ToString("N"));
        try
        {
            WriteBackup(dir);
            return Zip(dir);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>Sends a backup zip to your own Telegram chat, unless it is too big for Telegram.</summary>
    public async Task SendAsync(TelegramNotifier telegram, byte[] zip, DateTime nowUtc, CancellationToken ct)
    {
        var name = $"goldsignal-backup-{nowUtc:yyyy-MM-dd-HHmm}.zip";
        if (zip.Length > 45 * 1024 * 1024)
        {
            await telegram.SendTextAsync($"💾 پشتیبان {zip.Length / 1024 / 1024} مگابایت است، برای تلگرام بزرگ است؛ فقط در data/backups ماند.", ct);
            return;
        }
        await telegram.SendPrivateDocumentAsync(zip, name,
            $"💾 پشتیبان {settings.Day(nowUtc)} {settings.Time(nowUtc)} — سیگنال‌ها، ژورنال، مشترکین، تنظیمات ({zip.Length / 1024} KB). " +
            "برای برگرداندن: فایل‌ها را در پوشهٔ data بگذارید (ربات خاموش). توکن‌ها و رمزها داخلش نیستند.", ct);
    }
}
