using System.Text.Json;
using GoldSignal.Core;
using GoldSignal.Web.Services;

namespace GoldSignal.Tests;

public class Phase12Tests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"gs-p12-{Guid.NewGuid():N}.json");

    public void Dispose()
    {
        if (File.Exists(_path)) File.Delete(_path);
    }

    private static Signal Sig() => new()
    {
        Id = 12, Side = Side.Sell, Entry = 3650.5, StopLoss = 3660, Tp1 = 3641, Tp2 = 3631.5, Tp3 = 3612.5, Score = 85, Status = SignalStatus.Active,
    };

    [Fact]
    public void Teaser_hides_levels_and_links_the_bot()
    {
        var text = TelegramNotifier.TeaserText(Sig(), "GoldBot", 5);
        Assert.Contains("https://t.me/GoldBot", text);
        Assert.Contains("85/100", text);
        Assert.DoesNotContain("3650", text);
        Assert.DoesNotContain("3660", text);
    }

    [Fact]
    public void Teaser_update_shows_levels_only_when_trade_is_over()
    {
        var s = Sig();
        s.TpHit = 1;
        Assert.DoesNotContain("TP3 3612.50", TelegramNotifier.TeaserUpdate(s, "TP1", "GoldBot"));
        s.Status = SignalStatus.Closed;
        s.ResultR = 0.5;
        var closed = TelegramNotifier.TeaserUpdate(s, "closed", "GoldBot");
        Assert.Contains("TP3 3612.50", closed);
        Assert.Contains("3660.00", closed);
        Assert.Contains("https://t.me/GoldBot", closed);
    }

    [Fact]
    public void Old_files_get_the_3_month_package_once()
    {
        // A file from before Phase 12: no vip90, no DefaultsVersion.
        File.WriteAllText(_path, """{"Sales":{"Enabled":true,"Packages":[{"Id":"s10","Title":"10","Signals":10,"Stars":250}]}}""");
        var store = new SubscriberStore(_path);
        Assert.Contains(store.Sales.Packages, p => p.Id == "vip90" && p.Days == 90);

        // The admin deletes it: it must not come back after a restart.
        var sales = store.Sales;
        sales.Packages.RemoveAll(p => p.Id == "vip90");
        Assert.Null(store.UpdateSales(sales));
        Assert.DoesNotContain(new SubscriberStore(_path).Sales.Packages, p => p.Id == "vip90");
    }

    [Fact]
    public void Teaser_is_on_by_default_and_saved()
    {
        var store = new SubscriberStore(_path);
        Assert.True(store.Sales.ChannelTeaser);
        var sales = store.Sales;
        sales.ChannelTeaser = false;
        store.UpdateSales(sales);
        Assert.False(new SubscriberStore(_path).Sales.ChannelTeaser);
    }

    [Fact]
    public void Bot_link() => Assert.Equal("", TelegramNotifier.BotLink(null));
}
