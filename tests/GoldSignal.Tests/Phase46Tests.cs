using GoldSignal.Core;
using GoldSignal.Web.Services;

namespace GoldSignal.Tests;

public class Phase46Tests
{
    // ------------------------------------------------ Phase 46: news protection

    [Fact]
    public void News_stop_moves_only_positions_clearly_in_profit_and_never_loosens()
    {
        MetaApiPosition P(bool buy, double open, double now, double sl) => new("1", "XAUUSD", buy, 0.1, sl, 0, "GS5p0", open, now);
        Assert.Equal(3650, AutoTrader.NewsStop(P(true, 3650, 3654, 3640), signalRisk: 10));   // +4 ≥ 2.5 → stop to entry
        Assert.Null(AutoTrader.NewsStop(P(true, 3650, 3651, 3640), 10));                       // +1 < 2.5 → leave it
        Assert.Null(AutoTrader.NewsStop(P(true, 3650, 3660, 3652), 10));                       // already above entry
        Assert.Equal(3650, AutoTrader.NewsStop(P(false, 3650, 3640, 3660), 10));              // sell in profit
        Assert.Null(AutoTrader.NewsStop(P(false, 3650, 3660, 3660), 10));                      // sell in loss
        Assert.Null(AutoTrader.NewsStop(P(true, 0, 0, 3640), 10));                             // no prices from MetaApi
    }

    // ------------------------------------------------ Phase 47: weekly sales report

    [Fact]
    public void Sales_report_counts_this_week_against_the_last()
    {
        var now = new DateTime(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc);
        var users = new List<Subscriber>
        {
            new() { ChatId = 1, JoinedUtc = now.AddDays(-30) },
            new() { ChatId = 2, JoinedUtc = now.AddDays(-2), ReferredBy = 1 },
            new() { ChatId = 3, JoinedUtc = now.AddDays(-3) },
            new() { ChatId = 4, JoinedUtc = now.AddDays(-40), LastDiscountUtc = now.AddDays(-4) },
        };
        var payments = new List<Payment>
        {
            new() { ChatId = 1, Method = "stars", Stars = 250, PackageId = "s10", Status = "paid", CreatedUtc = now.AddDays(-20) },
            new() { ChatId = 1, Method = "stars", Stars = 600, PackageId = "s30", Status = "paid", CreatedUtc = now.AddDays(-1) }, // renewal
            new() { ChatId = 2, Method = "crypto", Usd = 50, PackageId = "vip30", Status = "paid", CreatedUtc = now.AddDays(-1) }, // new, invited
            new() { ChatId = 4, Method = "stars", Stars = 480, PackageId = "s30", Status = "paid", CreatedUtc = now.AddDays(-3) }, // with discount
            new() { ChatId = 3, Method = "crypto", Usd = 10, PackageId = "s10", Status = "rejected", CreatedUtc = now.AddDays(-1) },
            new() { ChatId = 3, Method = "gift", PackageId = "gift", Status = "paid", CreatedUtc = now.AddDays(-1) },
        };
        var n = SalesReport.Count(payments, users, now.AddDays(-7), now);
        Assert.Equal(1080, n.Stars);
        Assert.Equal(50, n.Usd);
        Assert.Equal(3, n.Payments);
        Assert.Equal(2, n.NewUsers);
        Assert.Equal(1, n.NewUsersWhoPaid);
        Assert.Equal(2, n.FirstBuyers); // users 2 and 4
        Assert.Equal(1, n.Renewals);
        Assert.Equal(1, n.WithDiscount);
        Assert.Equal(1, n.FromInvites);
        Assert.Equal("s30", n.BestPackage);
        Assert.Contains("گزارش فروش هفته", SalesReport.Text(payments, users, new SalesSettings().Packages, now, atRisk: 2));
    }

    // ------------------------------------------------ Phase 48: price alerts

    [Fact]
    public void Price_alerts_know_their_direction_and_refuse_typos()
    {
        var u = new Subscriber();
        var now = DateTime.UtcNow;
        Assert.Null(SubscriberBot.AddAlert(u, "3700", 3650, now, out var up));
        Assert.True(up!.Above);
        Assert.Null(SubscriberBot.AddAlert(u, "3600.5", 3650, now, out var down));
        Assert.False(down!.Above);
        Assert.Equal("FAR", SubscriberBot.AddAlert(u, "37000", 3650, now, out _));
        Assert.Equal("PRICE", SubscriberBot.AddAlert(u, "abc", 3650, now, out _));
        u.Alerts.AddRange([up, down, up]);
        Assert.Equal("MAX", SubscriberBot.AddAlert(u, "3700", 3650, now, out _));

        var candle = new Candle(now, 3690, 3701, 3685, 3699);
        Assert.True(up.HitBy(candle));
        Assert.False(down.HitBy(candle));
    }

    // ------------------------------------------------ Phase 51: members group

    [Fact]
    public void Members_group_follows_the_who_setting()
    {
        var now = DateTime.UtcNow;
        var vip = new Subscriber { VipUntilUtc = now.AddDays(3) };
        var credits = new Subscriber { Credits = 4 };
        var none = new Subscriber();
        var blocked = new Subscriber { VipUntilUtc = now.AddDays(3), Blocked = true };
        var sales = new SalesSettings();
        Assert.Equal("vip", sales.GroupWho);
        Assert.True(MembersGroup.MayJoin(vip, sales, now));
        Assert.False(MembersGroup.MayJoin(credits, sales, now));
        Assert.False(MembersGroup.MayJoin(blocked, sales, now));
        sales.GroupWho = "all";
        Assert.True(MembersGroup.MayJoin(credits, sales, now));
        Assert.False(MembersGroup.MayJoin(none, sales, now));
    }

    [Fact]
    public void Settings_panel_shows_group_and_community_buttons_only_when_set()
    {
        var u = new Subscriber { Lang = "en" };
        var (_, plain) = SubscriberBot.SettingsPanel(u, null, false, false);
        Assert.DoesNotContain("us:group", plain);
        Assert.Contains("us:alerts", plain);
        var (_, full) = SubscriberBot.SettingsPanel(u, null, false, false, hasGroup: true, community: "https://t.me/goldchat");
        Assert.Contains("us:group", full);
        Assert.Contains("https://t.me/goldchat", full);
    }
}
