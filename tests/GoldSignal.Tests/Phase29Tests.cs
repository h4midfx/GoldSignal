using System.IO.Compression;
using GoldSignal.Web.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace GoldSignal.Tests;

/// <summary>Phases 29–30: backups for Telegram, user activity.</summary>
public class Phase29Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"gs-p29-{Guid.NewGuid():N}");

    public Phase29Tests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    [Fact]
    public void Admin_hears_once_when_the_watchdog_stops_and_once_when_it_is_back()
    {
        var options = Options.Create(new AppOptions { DataFolder = _dir });
        var file = Path.Combine(_dir, "watchdog-alive.txt");
        var uptime = new UptimeService(new SignalStore(options), new BotSettings(options), options, NullLogger<UptimeService>.Instance)
        {
            WatchdogFile = file,
        };
        var now = DateTime.UtcNow;
        Assert.Null(uptime.WatchdogNotice(now));                       // started without the watchdog: quiet
        File.WriteAllText(file, "x");
        File.SetLastWriteTimeUtc(file, now.AddMinutes(-1));
        Assert.Null(uptime.WatchdogNotice(now));                       // fresh
        File.SetLastWriteTimeUtc(file, now.AddMinutes(-12));
        Assert.Contains("watchdog", uptime.WatchdogNotice(now));
        Assert.Null(uptime.WatchdogNotice(now.AddMinutes(15)));        // not again
        File.SetLastWriteTimeUtc(file, now);
        Assert.Contains("دوباره کار می‌کند", uptime.WatchdogNotice(now));
        Assert.Null(uptime.WatchdogNotice(now));
    }

    [Fact]
    public void Backup_zip_has_the_data_but_never_the_token()
    {
        var options = Options.Create(new AppOptions { DataFolder = _dir });
        var store = new SignalStore(options);
        File.WriteAllText(Path.Combine(_dir, "subscribers.json"), "{}");
        File.WriteAllText(Path.Combine(_dir, "autotrade.json"), "[]");
        File.WriteAllText(Path.Combine(_dir, "metaapi-token.txt"), "secret-token");
        var uptime = new UptimeService(store, new BotSettings(options), options, NullLogger<UptimeService>.Instance);

        var dir = uptime.DailyBackup(DateTime.UtcNow);
        Assert.NotNull(dir);
        Assert.Null(uptime.DailyBackup(DateTime.UtcNow)); // once a day

        foreach (var zip in new[] { UptimeService.Zip(dir!), uptime.ZipNow() })
        {
            using var archive = new ZipArchive(new MemoryStream(zip));
            var names = archive.Entries.Select(e => e.Name).ToList();
            Assert.Contains("goldsignal.db", names);
            Assert.Contains("subscribers.json", names);
            Assert.Contains("autotrade.json", names);
            Assert.DoesNotContain("metaapi-token.txt", names);
        }
    }

    private static readonly DateTime Now = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Paying_users_who_may_leave_are_found()
    {
        Subscriber Paid(Action<Subscriber> set)
        {
            var u = new Subscriber { ChatId = 1, StarsPaid = 250, Credits = 5, JoinedUtc = Now.AddDays(-40), LastSeenUtc = Now.AddDays(-1) };
            set(u);
            return u;
        }
        Assert.Null(UserActivity.Risk(Paid(_ => { }), Now));
        Assert.Contains("VIP 3", UserActivity.Risk(Paid(u => u.VipUntilUtc = Now.AddDays(2.5)), Now));
        Assert.Equal("VIP تمام شد و تمدید نکرد", UserActivity.Risk(Paid(u => { u.VipUntilUtc = Now.AddDays(-3); u.Credits = 0; }), Now));
        Assert.Equal("سیگنال‌هایش تمام شد", UserActivity.Risk(Paid(u => u.Credits = 0), Now));
        Assert.Contains("20 روز", UserActivity.Risk(Paid(u => u.LastSeenUtc = Now.AddDays(-20)), Now));
        Assert.Null(UserActivity.Risk(Paid(u => u.Unlimited = true), Now));
        Assert.Null(UserActivity.Risk(new Subscriber { Credits = 0 }, Now)); // never paid: not a leaving customer
    }

    [Fact]
    public void Summary_and_gift_buttons()
    {
        Subscriber[] all =
        [
            new() { ChatId = 1, Name = "A", StarsPaid = 100, Credits = 0, JoinedUtc = Now.AddDays(-30), LastSeenUtc = Now.AddDays(-2) },
            new() { ChatId = 2, Name = "B", Credits = 3, JoinedUtc = Now.AddDays(-5), LastSeenUtc = Now },
            new() { ChatId = 3, Name = "C", UsdPaid = 50, VipUntilUtc = Now.AddDays(20), JoinedUtc = Now.AddDays(-60), LastSeenUtc = Now.AddDays(-40), Gone = true },
        ];
        var rows = UserActivity.Rows(all, Now);
        Assert.Equal(1, rows[0].User.ChatId); // at risk first
        var s = UserActivity.Summary(rows, [2], Now);
        Assert.Equal((3, 2, 2, 2, 1, 1, 1, 1), (s.Users, s.Active7, s.Active30, s.Paying, s.Vip, s.AutoTrade, s.AtRisk, s.Gone));
        var (text, markup) = UserActivity.Telegram(rows, s, null);
        Assert.Contains("سیگنال‌هایش تمام شد", text);
        Assert.Contains("cmd:/give 1 2", markup);
        Assert.DoesNotContain("cmd:/give 2 2", markup);
        Assert.Contains("<table>", UserActivity.Html(rows, s, new BotSettings(Options.Create(new AppOptions { DataFolder = Path.GetTempPath() })), Now));
    }
}
