using System.Text.Json;
using GoldSignal.Core;
using GoldSignal.Web.Services;
using Microsoft.Extensions.Options;

namespace GoldSignal.Tests;

public class Phase41Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"gs-p41-{Guid.NewGuid():N}");

    public Phase41Tests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private (BotSettings Settings, IOptions<AppOptions> Options) New()
    {
        var options = Options.Create(new AppOptions { DataFolder = _dir });
        return (new BotSettings(options), options);
    }

    [Fact]
    public void Only_one_crypto_market_is_live_at_a_time()
    {
        var (settings, _) = New();
        settings.SetLive("XAG/USD", true);
        settings.SetCrypto("BTC/USD");
        Assert.Equal("BTC/USD", settings.LiveCrypto);
        settings.SetLive("ETH/USD", true); // the old shadow button: still only one crypto
        Assert.Equal("ETH/USD", settings.LiveCrypto);
        Assert.DoesNotContain("BTC/USD", settings.LiveMarkets);
        Assert.Contains("XAG/USD", settings.LiveMarkets); // silver is not crypto
        settings.SetCrypto(null);
        Assert.Null(settings.LiveCrypto);
        Assert.Contains("XAG/USD", settings.LiveMarkets);
    }

    [Fact]
    public void Strategy_settings_are_checked_saved_applied_and_reset()
    {
        var (settings, options) = New();
        var s = options.Value.Signals;
        Assert.Null(settings.SetStrategy("MinScore", 80));
        Assert.Null(settings.SetStrategy("KillzoneOnly", 0));
        Assert.Null(settings.SetStrategy("NewsBefore", 45));
        Assert.NotNull(settings.SetStrategy("MinScore", 200));
        Assert.NotNull(settings.SetStrategy("Nope", 1));
        Assert.Equal(80, s.MinScore);
        Assert.False(s.KillzoneOnly);
        Assert.Equal(45, s.NewsBlackoutBeforeMinutes);

        var fresh = Options.Create(new AppOptions { DataFolder = _dir });
        var again = new BotSettings(fresh);
        Assert.Equal(80, fresh.Value.Signals.MinScore); // kept after a restart
        Assert.False(fresh.Value.Signals.KillzoneOnly);
        Assert.Equal(70, again.StrategyDefault("MinScore"));

        again.ResetStrategy();
        Assert.Equal(70, fresh.Value.Signals.MinScore);
        Assert.True(fresh.Value.Signals.KillzoneOnly);
        Assert.Equal(70, new BotSettings(Options.Create(new AppOptions { DataFolder = _dir })).StrategyDefault("MinScore"));
    }

    [Fact]
    public void Strategy_panel_buttons_fit_telegram_and_cycle()
    {
        var (settings, options) = New();
        var (text, markup) = StrategyAdmin.Panel(settings, options.Value.Signals);
        Assert.Contains("حداقل امتیاز", text);
        var data = JsonDocument.Parse(markup).RootElement.GetProperty("inline_keyboard").EnumerateArray()
            .SelectMany(r => r.EnumerateArray()).Select(b => b.GetProperty("callback_data").GetString()!).ToList();
        Assert.All(data, d => Assert.True(d.Length <= 64));
        Assert.Contains("cmd:/strategy set MinScore 75", data);
        Assert.Equal(45, StrategyAdmin.Next("NewsBefore", 30));
        Assert.Equal(15, StrategyAdmin.Next("NewsBefore", 60)); // wraps
        Assert.Equal(0, StrategyAdmin.Next("KillzoneOnly", 1));

        var (_, crypto) = StrategyAdmin.Crypto("/crypto BTC/USD", settings,
            new MarketShadowService(new DemoCandleProvider(), settings, options, Microsoft.Extensions.Logging.Abstractions.NullLogger<MarketShadowService>.Instance));
        Assert.Equal("BTC/USD", settings.LiveCrypto);
        Assert.Contains("cmd:/crypto off", crypto);
    }

    [Fact]
    public void Next_signal_text_explains_what_is_missing_per_market()
    {
        var (settings, options) = New();
        var weekday = new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc); // Wednesday, London hours
        var gold = new EngineResult(null, "NO_FRESH_BREAK", "H1_NOT_ALIGNED", null, Direction.Bullish, Direction.Bullish, Direction.Bearish);
        var btc = new EngineResult(null, null, null, "NEWS", null, null, null);
        var others = new Dictionary<string, EngineResult> { ["BTC/USD"] = btc };
        var en = SubscriberInfo.NextText("en", weekday, settings, [], [], gold, others, options.Value.Signals, "BTC/USD");
        Assert.Contains("waiting for a fresh break of structure", en);
        Assert.Contains("BTCUSD", en);
        Assert.Contains("paused for big news", en);

        var open = new Signal { Id = 5, Symbol = "XAU/USD", Status = SignalStatus.Active };
        Assert.Contains("#5 is still open", SubscriberInfo.NextText("en", weekday, settings, [], [open], gold, others, options.Value.Signals, null));

        var saturday = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
        Assert.Contains("بازار بسته است", SubscriberInfo.NextText("fa", saturday, settings, [], [], gold, others, options.Value.Signals, null));
    }

    [Fact]
    public void Strategy_text_shows_the_current_numbers()
    {
        var s = new SignalSettings { MinScore = 80, NewsBlackoutBeforeMinutes = 45 };
        var en = SubscriberInfo.StrategyText("en", s, "BTC/USD");
        Assert.Contains("80/100", en);
        Assert.Contains("45 min before", en);
        Assert.Contains("BTCUSD", en);
        Assert.Contains("استراتژی ما", SubscriberInfo.StrategyText("fa", s, null));
    }

    [Fact]
    public void Settings_panel_has_a_button_for_each_choice()
    {
        var u = new Subscriber { ChatId = 5, Lang = "en", CryptoOff = true };
        var (text, markup) = SubscriberBot.SettingsPanel(u, "BTC/USD", dailyCloseOn: true, morningOn: true);
        Assert.Contains("BTCUSD signals: off", text);
        foreach (var d in new[] { "us:lang", "us:crypto", "us:close", "us:morning", "us:promos", "us:strategy", "us:next" })
            Assert.Contains(d, markup);
        var (_, noCrypto) = SubscriberBot.SettingsPanel(u, null, false, false);
        Assert.DoesNotContain("us:crypto", noCrypto);
        Assert.DoesNotContain("us:close", noCrypto);
    }
}
