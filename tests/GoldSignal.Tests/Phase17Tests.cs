using System.Text.Json;
using GoldSignal.Core;
using GoldSignal.Web.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace GoldSignal.Tests;

public class Phase17Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"gs-p17-{Guid.NewGuid():N}");
    private static readonly MetaApiSpec Gold = new(TickSize: 0.01, MinVolume: 0.01, MaxVolume: 100, VolumeStep: 0.01, Digits: 2, ContractSize: 100);

    public Phase17Tests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    [Fact]
    public void Split_risks_the_money_in_three_parts()
    {
        // $100 risk, 10$ stop on gold: 1 lot loses $1000, so 0.1 lot in total → 0.05 / 0.03 / 0.02.
        var parts = AutoTradeMath.Split(100, 3650, 3640, Gold, lossTickValue: 1);
        Assert.Equal([(0.05, 0), (0.03, 1), (0.02, 2)], parts);
    }

    [Fact]
    public void Split_uses_one_position_when_parts_are_too_small_and_none_when_even_that_is()
    {
        var one = AutoTradeMath.Split(30, 3650, 3640, Gold, 1); // 0.03 lot: 0.015 / 0.009 / 0.006 → one at TP2
        Assert.Equal([(0.03, 1)], one);
        Assert.Empty(AutoTradeMath.Split(5, 3650, 3640, Gold, 1)); // 0.005 lot < min 0.01
        Assert.Empty(AutoTradeMath.Split(100, 3650, 3650, Gold, 1)); // no stop distance
    }

    [Fact]
    public void Split_without_tick_value_assumes_a_usd_account()
    {
        Assert.Equal(AutoTradeMath.Split(100, 3650, 3640, Gold, 1), AutoTradeMath.Split(100, 3650, 3640, Gold, 0));
    }

    [Fact]
    public void Store_keeps_accounts_and_never_a_password()
    {
        var path = Path.Combine(_dir, "autotrade.json");
        var store = new AutoTradeStore(path);
        store.Upsert(new AutoAccount { ChatId = 7, MetaApiId = "abc", Login = "123", Server = "Demo-Server", State = "ready" });
        store.Change(7, a => a.Enabled = true);
        var again = new AutoTradeStore(path).Get(7)!;
        Assert.True(again.CanTrade);
        Assert.Equal("XAUUSD", again.SymbolFor("XAU/USD"));
        Assert.Equal("XAGUSD", again.SymbolFor("XAG/USD"));
        Assert.DoesNotContain("password", File.ReadAllText(path), StringComparison.OrdinalIgnoreCase);

        store.Change(7, a => a.IsReal = true);
        Assert.False(store.Get(7)!.CanTrade); // a real account needs the typed confirmation first
        store.Remove(7);
        Assert.Null(new AutoTradeStore(path).Get(7));
    }

    [Fact]
    public void Who_may_auto_trade_follows_the_sales_setting()
    {
        var options = Options.Create(new AppOptions { DataFolder = _dir, TelegramChatId = "1" });
        var subs = new SubscriberStore(Path.Combine(_dir, "subscribers.json"));
        subs.Register(2, "free", null, DateTime.UtcNow);
        subs.Register(3, "vip", null, DateTime.UtcNow);
        subs.Change(3, s => s.VipUntilUtc = DateTime.UtcNow.AddDays(5));
        var tg = new TelegramNotifier(new HttpClient(), options, new BotSettings(options), subs, NullLogger<TelegramNotifier>.Instance);
        var trader = new AutoTrader(new AutoTradeStore(Path.Combine(_dir, "autotrade.json")),
            new MetaApiClient(new HttpClient(), options, NullLogger<MetaApiClient>.Instance), tg, subs, options, NullLogger<AutoTrader>.Instance);

        Assert.Equal("off", subs.Sales.AutoTrade); // default: only the admin's own account (each account costs money)
        Assert.True(trader.Allowed(1)); // the admin always
        Assert.False(trader.Allowed(2));
        Assert.False(trader.Allowed(3));

        var vip = subs.Sales; vip.AutoTrade = "vip"; subs.UpdateSales(vip);
        Assert.False(trader.Allowed(2));
        Assert.True(trader.Allowed(3));

        var sales = subs.Sales; sales.AutoTrade = "all"; subs.UpdateSales(sales);
        Assert.True(trader.Allowed(2));
        sales.AutoTrade = "off"; subs.UpdateSales(sales);
        Assert.False(trader.Allowed(3));
        Assert.True(trader.Allowed(1));
    }

    [Fact]
    public void Journal_panel_has_buttons_for_each_signal()
    {
        var options = Options.Create(new AppOptions { DataFolder = _dir });
        var store = new SignalStore(options);
        var s = new Signal { SetupKey = "BUY|9", CreatedUtc = DateTime.UtcNow, Entry = 3650, StopLoss = 3640, Status = SignalStatus.Closed };
        Assert.True(store.TryInsert(s));
        var (text, markup) = new JournalAdmin(store, options, NullLogger<JournalAdmin>.Instance).Panel();
        Assert.Contains($"#{s.Id}", text);
        var data = JsonDocument.Parse(markup).RootElement.GetProperty("inline_keyboard").EnumerateArray()
            .SelectMany(r => r.EnumerateArray()).Select(b => b.GetProperty("callback_data").GetString()).ToList();
        Assert.Contains($"jp:clr:{s.Id}", data);
        Assert.Contains($"jp:del:{s.Id}", data);
        Assert.Contains("jp:reset", data);
        Assert.Contains("jp:wipe", data);
        Assert.All(data, d => Assert.True(d!.Length <= 64)); // Telegram's callback_data limit
    }
}
