using GoldSignal.Core;
using GoldSignal.Web.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace GoldSignal.Tests;

/// <summary>Phases 24–26: MT5 disconnect alerts, turning BTC live, the subscriber's private page.</summary>
public class Phase24Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"gs-p24-{Guid.NewGuid():N}");

    public Phase24Tests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    [Fact]
    public void Disconnect_alert_after_two_bad_checks_once_and_back_online_once()
    {
        var a = new AutoAccount();
        Assert.Null(AutoTrader.ConnectionStep(a, connected: false));   // one blip: quiet
        Assert.Equal("down", AutoTrader.ConnectionStep(a, false));     // 30 minutes: tell
        Assert.Null(AutoTrader.ConnectionStep(a, false));              // only once
        Assert.Equal("up", AutoTrader.ConnectionStep(a, true));        // back
        Assert.Null(AutoTrader.ConnectionStep(a, true));
        Assert.Null(AutoTrader.ConnectionStep(a, false));              // a new blip starts from zero
        Assert.Null(AutoTrader.ConnectionStep(new AutoAccount(), true)); // never down: nothing to say
    }

    [Fact]
    public void Btc_can_be_turned_live_and_back_and_uses_its_own_sizes()
    {
        var options = Options.Create(new AppOptions { DataFolder = _dir });
        var settings = new BotSettings(options);
        var shadow = new MarketShadowService(new DemoCandleProvider(), settings, options, NullLogger<MarketShadowService>.Instance);

        var (text, markup) = shadow.Command("/markets live BTC/USD");
        Assert.Contains("BTC/USD", text);
        Assert.Contains("cmd:/markets shadow BTC/USD", markup);
        Assert.True(shadow.IsLive("BTC/USD"));
        Assert.Equal(["BTC/USD"], new BotSettings(options).LiveMarkets); // saved

        shadow.Command("/markets shadow BTC/USD");
        Assert.False(shadow.IsLive("BTC/USD"));
        shadow.Command("/markets live ETH/USD"); // not a shadow market: ignored
        Assert.Empty(settings.LiveMarkets);

        var btc = new Signal { Symbol = "BTC/USD" };
        Assert.Equal(1, SubscriberBot.ContractSize(btc));
        Assert.Equal(5000, SubscriberBot.ContractSize(new Signal { Symbol = "XAG/USD" }));
        Assert.Equal(100, SubscriberBot.ContractSize(new Signal()));
        Assert.Equal("BTCUSD", new AutoAccount().SymbolFor("BTC/USD"));
    }

    [Fact]
    public void Private_page_needs_the_right_key_and_shows_only_that_users_signals()
    {
        var options = Options.Create(new AppOptions { DataFolder = _dir, PublicUrl = "https://gold.example.test/" });
        var subs = new SubscriberStore(Path.Combine(_dir, "subscribers.json"));
        subs.Register(5, "Ali", null, DateTime.UtcNow);
        subs.Register(6, "Other", null, DateTime.UtcNow);
        var store = new SignalStore(options);
        var mineSig = new Signal { SetupKey = "a", CreatedUtc = DateTime.UtcNow, Entry = 3650.5, StopLoss = 3640, Status = SignalStatus.Closed, ResultR = 2, ClosedUtc = DateTime.UtcNow, SentTo = [5] };
        var otherSig = new Signal { SetupKey = "b", CreatedUtc = DateTime.UtcNow, Entry = 3777.25, StopLoss = 3790, Status = SignalStatus.Closed, ResultR = -1, ClosedUtc = DateTime.UtcNow, SentTo = [6] };
        Assert.True(store.TryInsert(mineSig));
        Assert.True(store.TryInsert(otherSig));
        var page = new MyPage(subs, store, new AutoTradeStore(Path.Combine(_dir, "autotrade.json")), new BotSettings(options), options);

        var link = page.LinkFor(5)!;
        Assert.StartsWith("https://gold.example.test/me/", link);
        Assert.Equal(link, page.LinkFor(5)); // the same link every time
        var key = link[(link.LastIndexOf('/') + 1)..];
        Assert.Equal(32, key.Length);

        var html = page.Render(key, DateTime.UtcNow)!;
        Assert.Contains("Ali", html);
        Assert.Contains("3650.50", html);
        Assert.DoesNotContain("3777.25", html); // someone else's signal
        Assert.Null(page.Render(key[..^1] + (key[^1] == 'a' ? 'b' : 'a'), DateTime.UtcNow));
        Assert.Null(page.Render("short", DateTime.UtcNow));

        page.NewKey(5);
        Assert.Null(page.Render(key, DateTime.UtcNow)); // the old link stops working
        Assert.NotEqual(link, page.LinkFor(5));

        subs.Change(5, s => s.Blocked = true);
        Assert.Null(page.Render(page.LinkFor(5)![^32..], DateTime.UtcNow));
    }

    [Fact]
    public void No_public_url_no_link()
    {
        var options = Options.Create(new AppOptions { DataFolder = _dir });
        var subs = new SubscriberStore(Path.Combine(_dir, "subscribers.json"));
        subs.Register(5, "Ali", null, DateTime.UtcNow);
        var page = new MyPage(subs, new SignalStore(options), new AutoTradeStore(Path.Combine(_dir, "autotrade.json")), new BotSettings(options), options);
        Assert.Null(page.LinkFor(5));
    }
}
