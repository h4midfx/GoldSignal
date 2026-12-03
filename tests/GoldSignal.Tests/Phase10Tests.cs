using GoldSignal.Web.Services;

namespace GoldSignal.Tests;

public class Phase10Tests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"gs-p10-{Guid.NewGuid():N}.json");
    private static readonly DateTime Now = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);

    public void Dispose()
    {
        if (File.Exists(_path)) File.Delete(_path);
    }

    private SubscriberStore StoreWithPromo(PromoCode promo)
    {
        var store = new SubscriberStore(_path);
        var sales = store.Sales;
        sales.Promos.Add(promo);
        Assert.Null(store.UpdateSales(sales));
        return store;
    }

    [Fact]
    public void Promo_code_works_once_per_user_and_respects_the_limit()
    {
        var store = StoreWithPromo(new PromoCode { Code = "GOLD5", Signals = 5, MaxUses = 2 });
        store.Register(1, "a", null, Now);
        store.Register(2, "b", null, Now);
        store.Register(3, "c", null, Now);

        Assert.Null(store.UsePromo(1, "gold5", Now).Error); // not case sensitive
        Assert.Equal(10, store.Get(1)!.Credits);              // 5 trial + 5
        Assert.Equal("ALREADY", store.UsePromo(1, "GOLD5", Now).Error);
        Assert.Null(store.UsePromo(2, "GOLD5", Now).Error);
        Assert.Equal("USED_UP", store.UsePromo(3, "GOLD5", Now).Error);
        Assert.Equal("NOT_FOUND", store.UsePromo(3, "NOPE", Now).Error);
    }

    [Fact]
    public void Expired_promo_and_vip_days_promo()
    {
        var store = StoreWithPromo(new PromoCode { Code = "OLD", Signals = 1, ExpiresUtc = Now.AddDays(-1) });
        var sales = store.Sales;
        sales.Promos.Add(new PromoCode { Code = "VIP7", Days = 7 });
        Assert.Null(store.UpdateSales(sales));
        store.Register(1, "a", null, Now);
        Assert.Equal("EXPIRED", store.UsePromo(1, "OLD", Now).Error);
        Assert.Null(store.UsePromo(1, "VIP7", Now).Error);
        Assert.Equal(Now.AddDays(7), store.Get(1)!.VipUntilUtc);
    }

    [Fact]
    public void Inviter_is_rewarded_once_on_first_payment()
    {
        var store = new SubscriberStore(_path);
        store.Register(10, "inviter", null, Now);
        store.Register(20, "friend", null, Now);
        store.Change(20, s => s.ReferredBy = 10);

        var r = store.RewardReferral(20);
        Assert.NotNull(r);
        Assert.Equal(3, r!.Value.Bonus);
        Assert.Equal(8, store.Get(10)!.Credits); // 5 trial + 3
        Assert.Null(store.RewardReferral(20));    // only the first payment counts
        Assert.Null(store.RewardReferral(10));    // nobody invited the inviter
    }

    [Fact]
    public void Invite_link_format() =>
        Assert.Equal("https://t.me/GoldBot?start=ref_42", SubscriberBot.InviteLink("GoldBot", 42));
}
