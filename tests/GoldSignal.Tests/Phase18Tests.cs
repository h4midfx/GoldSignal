using GoldSignal.Core;
using GoldSignal.Web.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace GoldSignal.Tests;

/// <summary>Phases 18–22: refunds for untriggered signals, win-back, BTC shadow market, MetaApi token from Telegram.</summary>
public class Phase18Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"gs-p18-{Guid.NewGuid():N}");

    public Phase18Tests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    [Fact]
    public void Refund_is_due_only_for_paid_signals_that_never_filled()
    {
        var s = new Signal { Status = SignalStatus.Expired, PaidBy = [5] };
        Assert.True(s.RefundDue);
        s.CreditsRefunded = true;
        Assert.False(s.RefundDue); // only once

        Assert.False(new Signal { Status = SignalStatus.Cancelled, PaidBy = [] }.RefundDue); // nobody paid (VIP / free)
        Assert.False(new Signal { Status = SignalStatus.Closed, PaidBy = [5] }.RefundDue);
        Assert.False(new Signal { Status = SignalStatus.Cancelled, PaidBy = [5], FilledUtc = DateTime.UtcNow }.RefundDue); // it did trade
        Assert.True(new Signal { Status = SignalStatus.Cancelled, PaidBy = [5] }.RefundDue);
    }

    [Fact]
    public void Refund_gives_one_signal_back_to_each_known_user()
    {
        var subs = new SubscriberStore(Path.Combine(_dir, "subscribers.json"));
        subs.Register(5, "a", null, DateTime.UtcNow);
        var before = subs.Get(5)!.Credits;
        var done = subs.RefundCredits([5, 5, 999]);
        Assert.Equal([5L], done);
        Assert.Equal(before + 1, subs.Get(5)!.Credits);
        Assert.True(subs.Sales.RefundUntriggered);
        Assert.True(subs.Sales.WinBack);
        Assert.True(subs.Sales.VipDaily);
    }

    private static Signal Closed(DateTime created, double r) =>
        new() { CreatedUtc = created, Status = SignalStatus.Closed, ResultR = r, ClosedUtc = created.AddHours(3) };

    [Fact]
    public void Win_back_shows_results_once_after_three_days_when_positive()
    {
        var now = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        var u = new Subscriber { ChatId = 5, Credits = 0, OutOfCreditsUtc = now.AddDays(-4) };
        Signal[] good = [Closed(now.AddDays(-3), 2), Closed(now.AddDays(-2), -1), Closed(now.AddDays(-1), 1.5), Closed(now.AddDays(-10), 5)];

        var text = SubscriberBot.WinBackText(u, good, now);
        Assert.NotNull(text);
        Assert.Contains("+2.5R", text); // the old +5R before running out does not count

        Assert.Null(SubscriberBot.WinBackText(new Subscriber { Credits = 0, OutOfCreditsUtc = now.AddDays(-1) }, good, now)); // too early
        Assert.Null(SubscriberBot.WinBackText(new Subscriber { Credits = 3, OutOfCreditsUtc = now.AddDays(-4) }, good, now)); // bought again
        Assert.Null(SubscriberBot.WinBackText(new Subscriber { Credits = 0, OutOfCreditsUtc = now.AddDays(-4), WinBackSentFor = now.AddDays(-4) }, good, now)); // sent
        Assert.Null(SubscriberBot.WinBackText(u, [Closed(now.AddDays(-3), -1), Closed(now.AddDays(-2), -1)], now)); // losses: stay quiet
    }

    [Fact]
    public void Shadow_market_records_and_follows_signals_without_sending()
    {
        var options = Options.Create(new AppOptions { DataFolder = _dir });
        var demo = new DemoCandleProvider(7, 60000);
        var shadow = new MarketShadowService(demo, new BotSettings(options), options, NullLogger<MarketShadowService>.Instance);
        Assert.Equal(["BTC/USD"], shadow.Symbols);

        var candles = demo.GetM15Async(3000, CancellationToken.None).Result;
        var settings = new SignalSettings { KillzoneOnly = false };
        // Walk the history like the live loop does, so signals are found and followed.
        for (var i = 400; i < candles.Count; i += 4)
        {
            var window = candles.Take(i).ToList();
            shadow.Step("BTC/USD", window, window[^1].TimeUtc.AddMinutes(15), null, settings, isDemo: false);
        }
        var list = shadow.Signals("BTC/USD");
        Assert.NotEmpty(list);
        Assert.All(list, s => Assert.Equal("BTC/USD", s.Symbol));
        Assert.True(list.Count(s => s.IsOpen) <= 1); // one at a time
        Assert.Equal(list.Count, list.Select(s => s.Id).Distinct().Count());
        Assert.True(File.Exists(Path.Combine(_dir, "shadow-markets-demo.json")) || File.Exists(Path.Combine(_dir, "shadow-markets.json")));
        Assert.Contains("BTC/USD", shadow.Text());
    }

    [Fact]
    public async Task A_malformed_MetaApi_token_is_refused_without_a_network_call()
    {
        var options = Options.Create(new AppOptions { DataFolder = _dir });
        var api = new MetaApiClient(new HttpClient(), options, NullLogger<MetaApiClient>.Instance);
        Assert.False(api.IsConfigured);
        Assert.Equal("FORMAT", await api.SaveTokenAsync("short", CancellationToken.None));
        Assert.Equal("FORMAT", await api.SaveTokenAsync("has a space in it but is long enough", CancellationToken.None));
        Assert.False(File.Exists(Path.Combine(_dir, "metaapi-token.txt")));

        File.WriteAllText(Path.Combine(_dir, "metaapi-token.txt"), "saved-token-from-telegram-0123456789");
        Assert.True(new MetaApiClient(new HttpClient(), options, NullLogger<MetaApiClient>.Instance).IsConfigured);
    }
}
