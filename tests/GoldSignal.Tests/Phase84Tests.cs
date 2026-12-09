using GoldSignal.Core;
using GoldSignal.Web.Services;

namespace GoldSignal.Tests;

/// <summary>Phases 84–89: personal signal filters, share link.</summary>
public class Phase84Tests
{
    private static readonly DateTime Now = new(2026, 12, 4, 14, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Strength_filter_holds_back_weaker_signals()
    {
        var u = new Subscriber { ChatId = 1, MinScore = 85 };
        Assert.Equal("score", MemberTools.FilteredOut(u, new Signal { Id = 9, Score = 80 }, [], [], Now, Now.Date));
        Assert.Null(MemberTools.FilteredOut(u, new Signal { Id = 9, Score = 90 }, [], [], Now, Now.Date));
    }

    [Fact]
    public void News_filter_only_near_big_usd_news()
    {
        var u = new Subscriber { ChatId = 1, NewsSkip = true };
        var big = new NewsEvent(Now.AddMinutes(40), "USD", "Non-Farm Employment Change", "High", null, null);
        Assert.Equal("news", MemberTools.FilteredOut(u, new Signal { Id = 9, Score = 75 }, [], [big], Now, Now.Date));
        var later = new NewsEvent(Now.AddHours(3), "USD", "Non-Farm Employment Change", "High", null, null);
        Assert.Null(MemberTools.FilteredOut(u, new Signal { Id = 9, Score = 75 }, [], [later], Now, Now.Date));
        Assert.Null(MemberTools.FilteredOut(new Subscriber { ChatId = 1 }, new Signal { Id = 9 }, [], [big], Now, Now.Date));
    }

    [Fact]
    public void Daily_maximum_counts_todays_signals()
    {
        var u = new Subscriber { ChatId = 1, MaxPerDay = 2 };
        var today = new[] { new Signal { Id = 1, CreatedUtc = Now.AddHours(-3), SentTo = [1] }, new Signal { Id = 2, CreatedUtc = Now.AddHours(-1), SentTo = [1] } };
        Assert.Equal("max", MemberTools.FilteredOut(u, new Signal { Id = 3 }, today, [], Now, Now.Date));
        Assert.Null(MemberTools.FilteredOut(u, new Signal { Id = 3 }, today.Take(1), [], Now, Now.Date));
        Assert.Equal("score ≥80, not at news time, max 2 a day", MemberTools.FilterSummary(new Subscriber { MinScore = 80, NewsSkip = true, MaxPerDay = 2 }, "en"));
    }

    [Fact]
    public void Share_button_carries_the_invite_link()
    {
        var s = new Signal { Id = 12, ResultR = 2.5 };
        var url = MemberTools.ShareUrl(s, "https://t.me/GoldBot?start=ref_7", "en");
        Assert.StartsWith("https://t.me/share/url?url=https%3A%2F%2Ft.me%2FGoldBot%3Fstart%3Dref_7&text=", url);
        Assert.Contains("%2B2.5R", url);
        Assert.Contains(url, MemberTools.RateButtons(12, "en", url).Replace("\\u0026", "&"));
    }
}
