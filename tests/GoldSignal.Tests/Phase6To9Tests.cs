using GoldSignal.Core;
using GoldSignal.Web.Services;

namespace GoldSignal.Tests;

public class ManualCloseTests
{
    private static readonly DateTime Now = new(2026, 12, 3, 14, 0, 0, DateTimeKind.Utc);

    private static Signal Buy(SignalStatus status = SignalStatus.Active, int tpHit = 0) => new()
    {
        Id = 1, Side = Side.Buy, Entry = 100, StopLoss = 90, Tp1 = 110, Tp2 = 120, Tp3 = 140,
        Status = status, TpHit = tpHit, CurrentStop = 90, RiskMoney = 50, CreatedUtc = Now.AddHours(-2),
    };

    [Fact]
    public void Whole_position_closed_at_your_price()
    {
        var s = Buy();
        Assert.Null(SignalTracker.ManualClose(s, 105, Now));
        Assert.Equal(0.5, s.MyResultR);
        Assert.Equal(105, s.MyClosePrice);
        Assert.True(s.Taken);
        Assert.Equal(SignalStatus.Active, s.Status); // the bot keeps following the signal
    }

    [Fact]
    public void Parts_already_closed_at_tp1_count_at_tp1()
    {
        var s = Buy(tpHit: 1);
        SignalTracker.ManualClose(s, 105, Now);
        Assert.Equal(0.75, s.MyResultR); // 50% at +1R, 50% at +0.5R
    }

    [Fact]
    public void Sell_loss_and_bad_prices()
    {
        var s = new Signal { Side = Side.Sell, Entry = 100, StopLoss = 110, Tp1 = 90, Tp2 = 80, Tp3 = 60, Status = SignalStatus.Active };
        SignalTracker.ManualClose(s, 104, Now);
        Assert.Equal(-0.4, s.MyResultR);
        Assert.Equal("FAR_PRICE", SignalTracker.ManualClose(s, 200, Now));
        Assert.Equal("BAD_PRICE", SignalTracker.ManualClose(s, -1, Now));
        SignalTracker.ClearManualClose(s);
        Assert.Null(s.MyResultR);
    }

    [Fact]
    public void Risk_uses_your_close_and_frees_the_open_risk()
    {
        var rs = new RiskSettings { Balance = 10000, RiskPercent = 0.5 };
        var s = Buy();
        Assert.Equal(50, RiskRules.Evaluate([s], rs, Now.Date).OpenRisk);
        SignalTracker.ManualClose(s, 95, Now); // -0.5R
        var r = RiskRules.Evaluate([s], rs, Now.Date);
        Assert.Equal(0, r.OpenRisk);
        Assert.Equal(-25, r.TotalPnl);
        Assert.Equal(-25, r.TodayPnl);
    }

    [Theory]
    [InlineData("3745.20", 3745.20)]
    [InlineData("3745,2", 3745.2)]
    [InlineData("۳۷۴۵٫۵", 3745.5)]
    [InlineData(" 3700 ", 3700)]
    public void Price_typed_in_many_ways(string text, double expected)
    {
        Assert.True(TelegramBot.TryPrice(text, out var p));
        Assert.Equal(expected, p, 6);
    }

    [Fact]
    public void Not_a_price() => Assert.False(TelegramBot.TryPrice("hello", out _));
}

public class AnalyticsTests
{
    [Fact]
    public void Groups_by_session_side_and_score()
    {
        // 07:00 UTC = 02:00 New York (London killzone) in winter; 13:00 UTC = 08:00 New York (New York killzone).
        var day = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc);
        Signal S(int hour, Side side, int score, double r) => new()
        {
            CreatedUtc = day.AddHours(hour), Side = side, Score = score, Status = SignalStatus.Closed, ResultR = r, Entry = 100, StopLoss = 99,
        };
        var a = Analytics.Build([S(7, Side.Buy, 85, 2), S(13, Side.Sell, 72, -1), S(13, Side.Buy, 91, 1), S(18, Side.Buy, 80, -1),
                                 new Signal { IsDemo = true, Status = SignalStatus.Closed, ResultR = 5 }]);
        Assert.Equal(4, a.Trades);
        Assert.Equal(["london", "newyork", "other"], a.BySession.Select(g => g.Key));
        Assert.Equal(0, a.BySession.Single(g => g.Key == "newyork").TotalR);
        Assert.Equal(2, a.BySide.Single(g => g.Key == "Buy").TotalR);
        Assert.Equal(1, a.ByScore.Single(g => g.Key == "90+").Trades);
        Assert.Equal(0, a.BySide.Single(g => g.Key == "Sell").WinRate);
    }

    [Fact]
    public void Csv_has_a_header_and_one_line_per_signal()
    {
        var csv = Analytics.Csv([new Signal { Id = 7, Entry = 3700.5, StopLoss = 3690, CreatedUtc = DateTime.UtcNow, MyClosePrice = 3710, MyResultR = 0.95 }]);
        var lines = csv.Trim().Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("id,created_utc", lines[0]);
        Assert.Contains("3700.5", lines[1]);
        Assert.Contains("0.95", lines[1]);
    }
}

public class SubscriberStoreTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"gs-subs-{Guid.NewGuid():N}.json");

    public void Dispose()
    {
        if (File.Exists(_path)) File.Delete(_path);
    }

    [Fact]
    public void New_user_gets_the_free_trial_once()
    {
        var store = new SubscriberStore(_path);
        var now = DateTime.UtcNow;
        var (s, isNew) = store.Register(42, "Ali", "ali", now);
        Assert.True(isNew);
        Assert.Equal(5, s.Credits);
        store.Change(42, x => x.Credits = 1);
        var (again, isNew2) = store.Register(42, "Ali", "ali", now);
        Assert.False(isNew2);
        Assert.Equal(1, again.Credits);
        // Saved to disk.
        Assert.Equal(1, new SubscriberStore(_path).Find("@ALI")!.Credits);
    }

    [Fact]
    public void Trial_size_comes_from_the_admin_settings()
    {
        var store = new SubscriberStore(_path);
        var sales = store.Sales;
        sales.TrialSignals = 2;
        Assert.Null(store.UpdateSales(sales));
        Assert.Equal(2, store.Register(1, "x", null, DateTime.UtcNow).Sub.Credits);
    }

    [Fact]
    public void Vip_days_add_up_and_access_follows()
    {
        var now = new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc);
        var s = new Subscriber();
        Assert.False(s.HasAccess(now));
        SubscriberStore.Apply(s, 0, 30, now);
        SubscriberStore.Apply(s, 0, 30, now);
        Assert.Equal(now.AddDays(60), s.VipUntilUtc);
        Assert.True(s.HasAccess(now.AddDays(59)));
        Assert.False(s.HasAccess(now.AddDays(61)));
        s.Blocked = true;
        Assert.False(s.HasAccess(now));
    }

    [Fact]
    public void Bad_packages_are_refused()
    {
        var store = new SubscriberStore(_path);
        var sales = store.Sales;
        sales.Packages.Add(new SalesPackage { Id = "s10", Signals = 1, Stars = 1 });
        Assert.NotNull(store.UpdateSales(sales)); // duplicate id
        sales = store.Sales;
        sales.Packages.Add(new SalesPackage { Id = "x", Stars = 10 });
        Assert.NotNull(store.UpdateSales(sales)); // neither signals nor days
    }
}
