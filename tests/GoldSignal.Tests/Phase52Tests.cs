using System.Text.Json;
using GoldSignal.Core;
using GoldSignal.Web.Services;
using Microsoft.Extensions.Options;

namespace GoldSignal.Tests;

public class Phase52Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"gs-p52-{Guid.NewGuid():N}");

    public Phase52Tests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private BotSettings Settings() => new(Options.Create(new AppOptions { DataFolder = _dir }));

    private static Signal Closed(long id, double r, DateTime closed, params long[] sentTo) => new()
    {
        Id = id, Status = SignalStatus.Closed, ResultR = r, ClosedUtc = closed, CreatedUtc = closed.AddHours(-2), SentTo = [.. sentTo],
    };

    // ------------------------------------------------ Phase 52: per-user time zone

    [Fact]
    public void A_user_zone_changes_times_only_inside_its_scope()
    {
        var settings = Settings();
        settings.SetZone("UTC");
        var noon = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal("12:00", settings.Time(noon));
        using (settings.UseZone("Asia/Kabul"))
        {
            Assert.Equal("16:30", settings.Time(noon));
            Assert.Equal("Asia/Kabul", settings.Current.Id);
            Assert.Equal("UTC", settings.BotZone.Id);
            Assert.Equal(new DateTime(2026, 12, 1, 19, 30, 0, DateTimeKind.Utc), settings.DayStartUtc(noon));
        }
        Assert.Equal("12:00", settings.Time(noon));
        using (settings.UseZone("Nowhere/Unknown")) Assert.Equal("12:00", settings.Time(noon));
        Assert.Equal("🇦🇫 Kabul", BotSettings.ZoneName(BotSettings.Zones.First(z => z.Id == "Asia/Kabul"), "en"));
    }

    [Fact]
    public void Zone_picker_and_menus_fit_telegram_limits_and_have_back_buttons()
    {
        foreach (var markup in new[] { SubscriberBot.ZonePicker("fa"), SubscriberBot.MainMenu("en", ai: true), SubscriberBot.WithBack(null, "fa") })
        {
            var data = JsonDocument.Parse(markup).RootElement.GetProperty("inline_keyboard").EnumerateArray()
                .SelectMany(r => r.EnumerateArray()).Where(b => b.TryGetProperty("callback_data", out _)).Select(b => b.GetProperty("callback_data").GetString()!).ToList();
            Assert.All(data, d => Assert.True(d.Length <= 64));
        }
        Assert.Contains("m:ai", SubscriberBot.MainMenu("en", ai: true));
        Assert.DoesNotContain("m:ai", SubscriberBot.MainMenu("en"));
        var withBack = SubscriberBot.WithBack(SubscriberBot.ZonePicker("en"), "en", "us:open");
        Assert.Contains("us:tz:0", withBack);
        Assert.Contains("us:open", withBack);
        var (_, panel) = SubscriberBot.SettingsPanel(new Subscriber { Lang = "en" }, null, false, false, lessonsOn: true, aiOn: true);
        foreach (var d in new[] { "us:tz", "us:journal", "us:loss", "us:lessons", "us:ainews" }) Assert.Contains(d, panel);
    }

    // ------------------------------------------------ Phase 53: lessons

    [Fact]
    public void Lessons_come_one_a_day_in_daytime_until_all_seven()
    {
        var now = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);
        var u = new Subscriber { JoinedUtc = now.AddHours(-30) };
        Assert.Equal(7, Lessons.Count);
        Assert.True(Lessons.Due(u, now, now));
        Assert.False(Lessons.Due(u, now, now.Date.AddHours(23)));                      // night for the user
        Assert.False(Lessons.Due(new Subscriber { JoinedUtc = now.AddHours(-2) }, now, now)); // joined today
        u.LessonsSent = 1; u.LastLessonUtc = now.AddHours(-5);
        Assert.False(Lessons.Due(u, now, now));
        u.LessonsSent = 7; u.LastLessonUtc = now.AddDays(-3);
        Assert.False(Lessons.Due(u, now, now));
        Assert.Contains("Lesson 1 of 7", Lessons.Text(0, "en"));
        Assert.Contains("درس ۷ از ۷", Lessons.Text(6, "fa"));
    }

    // ------------------------------------------------ Phase 54: personal journal

    [Fact]
    public void Journal_counts_only_what_the_user_took()
    {
        var now = DateTime.UtcNow;
        var all = new List<Signal> { Closed(1, 2, now, 5), Closed(2, -1, now, 5), Closed(3, 1.5, now, 5), Closed(4, 3, now, 5) };
        var u = new Subscriber { ChatId = 5, Lang = "en", AccountSize = 1000, RiskPercent = 1, Journal = new() { [1] = true, [2] = true, [3] = false } };
        var text = MemberTools.JournalText(u, all, "en");
        Assert.Contains("Taken: <b>2</b>", text);
        Assert.Contains("+1R", text);            // 2 − 1
        Assert.Contains("$+10", text);           // 1R = 1% of 1000
        Assert.Contains("had you taken them: +1.5R", text);
        Assert.Contains("Not marked: 1", text);  // #4
        Assert.Contains("uj:t:9", MemberTools.JournalButtons(9, "fa"));
    }

    // ------------------------------------------------ Phase 56: targeted broadcast

    [Fact]
    public void Broadcast_groups_pick_the_right_users()
    {
        var now = DateTime.UtcNow;
        var vip = new Subscriber { VipUntilUtc = now.AddDays(5), StarsPaid = 600, JoinedUtc = now, LastSeenUtc = now };
        var trial = new Subscriber { JoinedUtc = now.AddDays(-30), LastSeenUtc = now.AddDays(-20) };
        Assert.True(MemberTools.InAudience(vip, "vip", now));
        Assert.False(MemberTools.InAudience(trial, "vip", now));
        Assert.True(MemberTools.InAudience(trial, "trial", now));
        Assert.False(MemberTools.InAudience(vip, "trial", now));
        Assert.True(MemberTools.InAudience(vip, "paying", now));
        Assert.True(MemberTools.InAudience(trial, "inactive", now));
        Assert.False(MemberTools.InAudience(vip, "inactive", now));
        Assert.True(MemberTools.InAudience(trial, "all", now));
    }

    // ------------------------------------------------ Phase 58: monthly picture

    [Fact]
    public void Month_report_uses_only_last_month()
    {
        var now = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        var all = new List<Signal>
        {
            Closed(1, 2, new DateTime(2026, 11, 3, 9, 0, 0, DateTimeKind.Utc)),
            Closed(2, -1, new DateTime(2026, 11, 20, 9, 0, 0, DateTimeKind.Utc)),
            Closed(3, 5, new DateTime(2026, 10, 30, 9, 0, 0, DateTimeKind.Utc)),
            Closed(4, 1, new DateTime(2026, 11, 21, 9, 0, 0, DateTimeKind.Utc)) ,
        };
        all[3].IsDemo = true;
        var m = ReportService.MonthReport(all, now, "https://t.me/bot")!.Value;
        Assert.Equal(2, m.Points.Count);
        Assert.Equal(1, m.Points[^1].TotalR, 3);
        Assert.Contains("November 2026", m.Caption);
        Assert.DoesNotContain("<b>", m.Caption); // photo captions are plain text
        Assert.Null(ReportService.MonthReport(all, new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc), ""));

        var settings = Settings();
        Assert.False(settings.TryClaimMonthlyPost(now));               // first start: wait for next month
        Assert.False(settings.TryClaimMonthlyPost(now.AddDays(3)));
        Assert.True(settings.TryClaimMonthlyPost(now.AddMonths(1)));
        Assert.False(settings.TryClaimMonthlyPost(now.AddMonths(1).AddHours(1)));
    }

    // ------------------------------------------------ Phase 59: close-half advice

    [Fact]
    public void Close_plan_splits_lots_and_handles_tiny_positions()
    {
        Assert.Equal((0.5, 0.5), MemberTools.ClosePlan(1.0, 1));
        Assert.Equal((0.3, 0.2), MemberTools.ClosePlan(1.0, 2));
        Assert.Equal((0.02, 0.01), MemberTools.ClosePlan(0.03, 1)); // 0.03 lots: 0.02 at TP1
        Assert.Equal((0.01, 0.0), MemberTools.ClosePlan(0.03, 2));  // then the last 0.01 at TP2
        Assert.Equal((0.01, 0.0), MemberTools.ClosePlan(0.01, 1));
        Assert.Null(MemberTools.ClosePlan(0.01, 2));
        Assert.Contains("close 0.50 lots", MemberTools.CloseAdvice(1.0, 1, "en"));
        Assert.Contains("all 0.01 lots", MemberTools.CloseAdvice(0.01, 1, "en"));
    }

    [Fact]
    public void Crypto_signals_show_usdt_risk_and_position_not_lots()
    {
        var btc = new Signal { Id = 3, Symbol = "BTC/USD", Side = Side.Buy, Entry = 100000, StopLoss = 99000, Tp1 = 102000, Tp2 = 103000, Tp3 = 104000 };
        var c = SignalTexts.CryptoSize(10, btc.Entry, btc.StopLoss)!.Value;
        Assert.Equal(0.01, c.Coins, 6);
        Assert.Equal(1000, c.PositionUsdt, 3);
        Assert.Equal(1, c.StopPct, 3);
        var en = SignalTexts.NewSignal(btc, "en", lots: 0.02, riskMoney: 20);
        Assert.Contains("risk <b>20 USDT</b>", en);
        Assert.Contains("position <b>2000 USDT</b>", en);
        Assert.DoesNotContain("lots", en);
        Assert.Contains("Example: risk <b>10 USDT</b>", SignalTexts.NewSignal(btc, "en"));
        Assert.Contains("close 1000 USDT", MemberTools.CryptoCloseAdvice(btc, 20, 1, "en"));
        Assert.Equal("", MemberTools.CryptoCloseAdvice(btc, null, 1, "en"));
    }

    // ------------------------------------------------ Phase 60: daily loss stop

    [Fact]
    public void Two_losses_today_stop_new_signals_unless_turned_off()
    {
        var day = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc);
        var all = new List<Signal> { Closed(1, -1, day.AddHours(9), 5), Closed(2, -1, day.AddHours(11), 5), Closed(3, -1, day.AddHours(-3), 5) };
        var u = new Subscriber { ChatId = 5 };
        Assert.Equal(2, MemberTools.LossesToday(all, u, day));
        Assert.True(MemberTools.StoppedToday(all, u, day));
        u.Journal[2] = false; // skipped it → not the user's loss
        Assert.False(MemberTools.StoppedToday(all, u, day));
        u.Journal.Clear(); u.LossStopOff = true;
        Assert.False(MemberTools.StoppedToday(all, u, day));
    }

    // ------------------------------------------------ Phase 62 / 65

    [Fact]
    public void Dashboard_shows_the_main_numbers()
    {
        var now = DateTime.UtcNow;
        var data = new AdminDashboard.Data(now, now.AddMinutes(-5), null, 3650.5, [], [Closed(7, 1.5, now, 1, 2)],
            new ReportService.LiveScore(now.AddDays(-30), 10, 6, 4, 60, 5, 0.5, null, null),
            new ShadowSummary(8, 3, 5, 37.5, -2, -0.25), [new Subscriber { VipUntilUtc = now.AddDays(2) }],
            new SalesReport.Numbers(600, 50, 2, 3, 1, 1, 1, 0, 0, "s30"), 1, 0, [("MinScore", "70")], "BTC/USD", "وقت آلمان");
        var html = AdminDashboard.Html(data);
        Assert.Contains("✅ زنده", html);
        Assert.Contains("3650.50", html);
        Assert.Contains("BTCUSD", html);
        Assert.Contains("+1.5R", html);
    }

    [Fact]
    public void Ai_text_is_made_safe_for_telegram()
    {
        Assert.Equal("<b>Gold</b> &lt;script&gt;", AiAssistant.CleanHtml("<b>Gold</b> <script>"));
        Assert.Equal("Gold up", AiAssistant.CleanHtml("<b>Gold up"));   // unbalanced bold is removed
        Assert.Equal("bold", AiAssistant.CleanHtml("**bold**"));
    }
}
