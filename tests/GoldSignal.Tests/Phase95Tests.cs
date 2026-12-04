using GoldSignal.Web.Services;

namespace GoldSignal.Tests;

/// <summary>Phases 95–100: loyalty milestones, FAQ, what's new.</summary>
public class Phase95Tests
{
    [Fact]
    public void Loyalty_thanks_once_near_each_milestone()
    {
        var now = new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
        Assert.Null(MemberTools.LoyaltyDue(new Subscriber { JoinedUtc = now.AddDays(-29) }, now));
        Assert.Equal(30, MemberTools.LoyaltyDue(new Subscriber { JoinedUtc = now.AddDays(-30.5) }, now));
        Assert.Null(MemberTools.LoyaltyDue(new Subscriber { JoinedUtc = now.AddDays(-31), LoyaltyDays = 30 }, now));
        Assert.Null(MemberTools.LoyaltyDue(new Subscriber { JoinedUtc = now.AddDays(-50) }, now));   // missed the window: no surprise gift
        Assert.Equal(100, MemberTools.LoyaltyDue(new Subscriber { JoinedUtc = now.AddDays(-101), LoyaltyDays = 30 }, now));
        Assert.Equal(365, MemberTools.LoyaltyDue(new Subscriber { JoinedUtc = now.AddDays(-365) }, now));
    }

    [Fact]
    public void Faq_and_whats_new_are_filled_in_both_languages()
    {
        Assert.True(MemberTools.Faq.Length >= 5);
        Assert.All(MemberTools.Faq, f => Assert.False(string.IsNullOrWhiteSpace(f.QFa) || string.IsNullOrWhiteSpace(f.AEn)));
        Assert.Contains("What's new", MemberTools.WhatsNewEn);
        Assert.Contains("تازه‌ها", MemberTools.WhatsNewFa);
    }
}
