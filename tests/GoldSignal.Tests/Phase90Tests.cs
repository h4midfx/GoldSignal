using GoldSignal.Core;
using GoldSignal.Web.Services;

namespace GoldSignal.Tests;

/// <summary>Phases 90–94: sessions, day range, menu buttons, AI quick questions.</summary>
public class Phase90Tests
{
    [Fact]
    public void Sessions_follow_utc_hours_and_the_weekend()
    {
        var wed = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc); // a Wednesday
        Assert.Contains("🌏 Asia (Sydney/Tokyo)", MemberTools.Sessions(wed.AddHours(3), "en"));
        var overlap = MemberTools.Sessions(wed.AddHours(13), "en");
        Assert.Contains("🇬🇧 London", overlap);
        Assert.Contains("🇺🇸 New York", overlap);
        Assert.Contains(overlap, s => s.Contains("overlap"));
        Assert.Equal(["🇺🇸 New York"], MemberTools.Sessions(wed.AddHours(18), "en"));
        var saturday = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
        Assert.Single(MemberTools.Sessions(saturday, "en"), s => s.Contains("closed"));
        Assert.Contains(MemberTools.Sessions(new DateTime(2026, 12, 6, 22, 30, 0, DateTimeKind.Utc), "en"), s => s.Contains("Asia"));
    }

    [Fact]
    public void Day_range_uses_only_todays_candles()
    {
        var day = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc);
        var candles = new List<Candle>
        {
            new(day.AddHours(-1), 1, 999, 0.5, 2),
            new(day, 2650, 2660, 2645, 2655),
            new(day.AddMinutes(15), 2655, 2670, 2650, 2668),
        };
        Assert.Equal((2650, 2670, 2645, 2668), MemberTools.DayRange(candles, day));
        Assert.Null(MemberTools.DayRange(candles, day.AddDays(1)));
    }

    [Fact]
    public void Menu_has_market_and_calendar_and_ai_panel_has_quick_questions()
    {
        var menu = SubscriberBot.MainMenu("en", ai: true);
        Assert.Contains("m:market", menu);
        Assert.Contains("m:calendar", menu);
        Assert.Equal(4, MemberTools.QuickQuestions.Length);
        Assert.Contains(5000d, MemberTools.AccountChoices);
        Assert.Contains(0.5, MemberTools.RiskChoices);
    }
}
