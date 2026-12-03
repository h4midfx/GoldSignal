using GoldSignal.Core;
using GoldSignal.Web.Services;
using Microsoft.Extensions.Options;

namespace GoldSignal.Tests;

public class Phase31Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"gs-p31-{Guid.NewGuid():N}");
    private const string Wallet = "TXyzWalletAddress1234567890abcdEFG";
    private static readonly string Tx = new('a', 64);

    public Phase31Tests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    // ------------------------------------------------ Phase 31: TRC20 check

    private static string TronJson(string tx, string to, string value, long ms, string token = TronVerifier.UsdtContract) =>
        "{\"data\":[{\"transaction_id\":\"" + tx + "\",\"to\":\"" + to + "\",\"value\":\"" + value + "\",\"block_timestamp\":" + ms +
        ",\"token_info\":{\"address\":\"" + token + "\",\"decimals\":6}}],\"success\":true}";

    [Fact]
    public void Tron_answer_is_read_with_six_decimals()
    {
        var ms = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var t = Assert.Single(TronVerifier.Parse(TronJson(Tx, Wallet, "25000000", ms)));
        Assert.Equal(25, t.Usdt, 6);
        Assert.Equal(new DateTime(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc), t.TimeUtc);
    }

    [Fact]
    public void Tron_match_needs_the_right_wallet_amount_token_and_time()
    {
        var created = new DateTime(2026, 12, 3, 9, 0, 0, DateTimeKind.Utc);
        TronTransfer T(string to = Wallet, double usdt = 25, string token = TronVerifier.UsdtContract, int hour = 10) =>
            new(Tx, to, token, usdt, new DateTime(2026, 12, 3, hour, 0, 0, DateTimeKind.Utc));

        Assert.Equal(TronResult.Ok, TronVerifier.Match([T()], Tx.ToUpperInvariant(), Wallet, 25, created));
        Assert.Equal(TronResult.Ok, TronVerifier.Match([T(usdt: 24.995)], Tx, Wallet, 25, created)); // 1 cent tolerance
        Assert.Equal(TronResult.NotFound, TronVerifier.Match([T()], new string('b', 64), Wallet, 25, created));
        Assert.Equal(TronResult.WrongWallet, TronVerifier.Match([T(to: "TOther")], Tx, Wallet, 25, created));
        Assert.Equal(TronResult.TooLittle, TronVerifier.Match([T(usdt: 20)], Tx, Wallet, 25, created));
        Assert.Equal(TronResult.NotFound, TronVerifier.Match([T(token: "TFakeToken")], Tx, Wallet, 25, created));
        Assert.Equal(TronResult.TooOld, TronVerifier.Match([T(hour: 7)], Tx, Wallet, 25, created)); // paid before this order
    }

    [Fact]
    public void Only_tron_networks_and_real_tx_ids_are_checked()
    {
        Assert.True(TronVerifier.IsTron("USDT TRC20 (Tron)"));
        Assert.False(TronVerifier.IsTron("USDT ERC20"));
        Assert.True(TronVerifier.LooksLikeTxId(Tx));
        Assert.False(TronVerifier.LooksLikeTxId("hello"));
        Assert.False(TronVerifier.LooksLikeTxId(new string('z', 64)));
    }

    // ------------------------------------------------ Phase 32: walk-forward

    private static IReadOnlyList<MonthStat> Months(params double[] r) =>
        r.Select((x, i) => new MonthStat($"2026-{i + 1:00}", 1, x > 0 ? 1 : 0, x < 0 ? 1 : 0, x)).ToList();

    [Fact]
    public void Walk_forward_suggests_a_score_only_when_it_wins_out_of_sample()
    {
        var byScore = new Dictionary<int, IReadOnlyList<MonthStat>>
        {
            [70] = Months(1, 1, 1, 1, 1, 1, -1, -1, -1, -1, -1, -1),
            [75] = Months(0, 0, 0, 0, 0, 0, 2, 2, 2, 2, 2, 2),
        };
        var r = WalkForward.Evaluate(byScore, 70, trainMonths: 3);
        Assert.Equal(75, r.Recommended);
        Assert.True(r.Switch);
        Assert.True(r.WalkR > r.CurrentR);
        Assert.Equal(9, r.Months.Count);

        // Same history but the other score is only a little better: keep the current one.
        var close = new Dictionary<int, IReadOnlyList<MonthStat>>
        {
            [70] = Months(1, 1, 1, 1, 1, 1),
            [75] = Months(1.2, 1.2, 1.2, 1.2, 1.2, 1.2),
        };
        Assert.False(WalkForward.Evaluate(close, 70, trainMonths: 3).Switch);
    }

    [Fact]
    public void Walk_forward_tests_the_current_score_too()
    {
        Assert.Contains(72, WalkForward.Candidates(72));
        Assert.Equal(WalkForward.Scores, WalkForward.Candidates(70));
    }

    [Fact]
    public void Min_score_from_telegram_is_kept_and_used()
    {
        var options = Options.Create(new AppOptions { DataFolder = _dir });
        new BotSettings(options).SetMinScore(75);
        Assert.Equal(75, options.Value.Signals.MinScore);

        var fresh = Options.Create(new AppOptions { DataFolder = _dir });
        var again = new BotSettings(fresh);
        Assert.Equal(75, again.MinScoreOverride);
        Assert.Equal(75, fresh.Value.Signals.MinScore); // applied at start

        var now = new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc);
        Assert.True(again.TryClaimWalkForward(now));
        Assert.False(again.TryClaimWalkForward(now.AddDays(5)));
        Assert.True(again.TryClaimWalkForward(now.AddMonths(1)));
    }

    // ------------------------------------------------ Phase 33: win-back discount

    [Fact]
    public void Discounted_prices_are_rounded_and_never_free()
    {
        var p = new SalesPackage { Stars = 250, CryptoUsd = 10 };
        Assert.Equal(200, p.StarsWith(20));
        Assert.Equal(8, p.UsdWith(20));
        Assert.Equal(250, p.StarsWith(0));
        Assert.Equal(1, new SalesPackage { Stars = 1 }.StarsWith(90));
    }

    [Fact]
    public void Discount_goes_to_leaving_users_once_a_month()
    {
        var now = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        var sales = new SalesSettings();
        var trialGone = new Subscriber { ChatId = 5, Credits = 0, OutOfCreditsUtc = now.AddDays(-4) };
        var fresh = new Subscriber { ChatId = 6, Credits = 0, OutOfCreditsUtc = now.AddDays(-1) };
        var payingLow = new Subscriber { ChatId = 7, Credits = 1, StarsPaid = 250 };
        var happy = new Subscriber { ChatId = 8, Credits = 20, StarsPaid = 600, LastSeenUtc = now };

        Assert.True(SubscriberBot.DiscountDue(trialGone, sales, now));
        Assert.False(SubscriberBot.DiscountDue(fresh, sales, now));
        Assert.True(SubscriberBot.DiscountDue(payingLow, sales, now));
        Assert.False(SubscriberBot.DiscountDue(happy, sales, now));

        trialGone.LastDiscountUtc = now.AddDays(-10);
        Assert.False(SubscriberBot.DiscountDue(trialGone, sales, now)); // once per 30 days
        trialGone.LastDiscountUtc = now.AddDays(-31);
        Assert.True(SubscriberBot.DiscountDue(trialGone, sales, now));

        sales.WinBackDiscountPct = 0;
        Assert.False(SubscriberBot.DiscountDue(trialGone, sales, now)); // switched off

        var u = new Subscriber { DiscountPct = 20, DiscountUntilUtc = now.AddHours(1) };
        Assert.Equal(20, u.DiscountNow(now));
        Assert.Equal(0, u.DiscountNow(now.AddHours(2)));
    }

    // ------------------------------------------------ Phase 34: best signal of the week

    [Fact]
    public void Best_of_week_is_the_biggest_finished_win()
    {
        var now = new DateTime(2026, 12, 4, 20, 0, 0, DateTimeKind.Utc);
        Signal S(int id, double r, int daysAgo, bool demo = false) => new()
        {
            Id = id, Status = SignalStatus.Closed, ResultR = r, ClosedUtc = now.AddDays(-daysAgo), IsDemo = demo, Entry = 3650, StopLoss = 3640,
        };
        var all = new[] { S(1, 1.5, 1), S(2, 3, 2), S(3, 5, 10), S(4, 9, 1, demo: true), S(5, -1, 1) };
        Assert.Equal(2, ReportService.BestOfWeek(all, now.AddDays(-6))!.Id);
        Assert.Null(ReportService.BestOfWeek([S(5, -1, 1)], now.AddDays(-6)));
        var caption = ReportService.BestCaption(all[1], "https://t.me/x_bot");
        Assert.Contains("+3R", caption);
        Assert.Contains("https://t.me/x_bot", caption);
        Assert.True(caption.Length <= 1024); // Telegram's caption limit
    }

    // ------------------------------------------------ Phase 35: Tagesabschluss

    [Fact]
    public void Daily_close_lists_today_and_tomorrows_news()
    {
        var options = Options.Create(new AppOptions { DataFolder = _dir, TelegramTimeZone = "UTC" });
        var settings = new BotSettings(options);
        settings.SetZone("UTC");
        var now = new DateTime(2026, 12, 3, 21, 0, 0, DateTimeKind.Utc); // Thursday
        var all = new List<Signal>
        {
            new() { Id = 10, Side = Side.Buy, CreatedUtc = now.AddHours(-8), ClosedUtc = now.AddHours(-3), Status = SignalStatus.Closed, ResultR = 2 },
            new() { Id = 11, Side = Side.Sell, CreatedUtc = now.AddHours(-2), Status = SignalStatus.Active, FilledUtc = now.AddHours(-1) },
            new() { Id = 9, Side = Side.Buy, CreatedUtc = now.AddDays(-1), Status = SignalStatus.Closed, ResultR = -1, ClosedUtc = now.AddDays(-1) },
            new() { Id = 12, Side = Side.Buy, CreatedUtc = now.AddHours(-1), Status = SignalStatus.Closed, ResultR = 5, ClosedUtc = now, IsDemo = true },
        };
        var news = new List<NewsEvent>
        {
            new(new DateTime(2026, 12, 4, 13, 30, 0, DateTimeKind.Utc), "USD", "Non-Farm Payrolls", "High", null, null),
            new(new DateTime(2026, 12, 3, 13, 30, 0, DateTimeKind.Utc), "USD", "Old news", "High", null, null),
        };
        var text = SubscriberBot.DailyCloseText("en", all, news, settings, now);
        Assert.Contains("#10", text);
        Assert.Contains("+2R", text);
        Assert.Contains("#11", text);
        Assert.DoesNotContain("#9 ", text);
        Assert.DoesNotContain("#12", text); // demo signals never
        Assert.Contains("Non-Farm Payrolls", text);
        Assert.DoesNotContain("Old news", text);

        var quiet = SubscriberBot.DailyCloseText("fa", [], [], settings, now);
        Assert.Contains("امروز سیگنالی نبود", quiet);
    }
}
