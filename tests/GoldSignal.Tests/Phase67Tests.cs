using System.Text.Json;
using GoldSignal.Core;
using GoldSignal.Web.Services;

namespace GoldSignal.Tests;

/// <summary>Phases 67–75: Why button, leaderboard, progress notes, win-rate badge, support AI button, CSV exports.</summary>
public class Phase67Tests
{
    private static Signal Closed(long id, double r, DateTime closed) => new()
    {
        Id = id, Status = SignalStatus.Closed, ResultR = r, ClosedUtc = closed, CreatedUtc = closed.AddHours(-2),
    };

    [Fact]
    public void Why_button_only_when_the_ai_is_on()
    {
        Assert.DoesNotContain("ai:why", MemberTools.JournalButtons(5, "fa"));
        var json = MemberTools.JournalButtons(5, "en", ai: true);
        Assert.Contains("ai:why:5", json);
        Assert.Contains("uj:t:5", json);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(2, doc.RootElement.GetProperty("inline_keyboard").GetArrayLength());
    }

    [Fact]
    public void Leaderboard_counts_only_taken_trades_of_the_week_and_hides_names()
    {
        var now = DateTime.UtcNow;
        var all = new[] { Closed(1, 2, now.AddDays(-1)), Closed(2, -1, now.AddDays(-2)), Closed(3, 3, now.AddDays(-20)) };
        var a = new Subscriber { ChatId = 1001, Name = "Ahmad", Journal = new() { [1] = true, [2] = true } };   // +1R
        var b = new Subscriber { ChatId = 2002, Name = "Bashir", Journal = new() { [1] = true, [3] = true } };  // +2R (3 is too old)
        var c = new Subscriber { ChatId = 3003, Name = "Cyrus", Journal = new() { [1] = false } };              // skipped: not listed
        var rank = MemberTools.Ranking([a, b, c], all, now.AddDays(-7));
        Assert.Equal([2002L, 1001L], rank.Select(x => x.User.ChatId));
        Assert.Equal(2, rank[0].R);
        var text = MemberTools.LeaderboardText([a, b, c], all, now.AddDays(-7), 1001, "en");
        Assert.Contains("B***02", text);
        Assert.Contains("A***01", text);
        Assert.DoesNotContain("Bashir", text);
        Assert.Contains("← you", text);
    }

    [Fact]
    public void Progress_note_near_tp1_and_tp3_for_both_sides()
    {
        var buy = new Signal { Id = 1, Side = Side.Buy, Status = SignalStatus.Active, Entry = 100, Tp1 = 110, Tp2 = 120, Tp3 = 130 };
        Assert.Null(MemberTools.ProgressNote(buy, 106));
        Assert.Equal("tp1", MemberTools.ProgressNote(buy, 107.5));
        buy.NearTp1Noted = true;
        Assert.Null(MemberTools.ProgressNote(buy, 108));
        buy.TpHit = 2;
        Assert.Equal("tp3", MemberTools.ProgressNote(buy, 127.5));
        var sell = new Signal { Id = 2, Side = Side.Sell, Status = SignalStatus.Active, Entry = 100, StopLoss = 110, Tp1 = 90, Tp2 = 80, Tp3 = 70 };
        Assert.Equal("tp1", MemberTools.ProgressNote(sell, 92));
        Assert.Null(MemberTools.ProgressNote(sell, 103));
        sell.Status = SignalStatus.Pending;
        Assert.Null(MemberTools.ProgressNote(sell, 92));
        Assert.Contains("breakeven", MemberTools.ProgressText(buy, "tp1", "en"));
    }

    [Fact]
    public void Badge_needs_five_decided_trades()
    {
        var now = DateTime.UtcNow;
        var four = Enumerable.Range(1, 4).Select(i => Closed(i, 1, now.AddDays(-i))).ToList();
        Assert.Null(ReportService.Badge(four, now));
        four.Add(Closed(9, -1, now.AddDays(-3)));
        var badge = ReportService.Badge(four, now);
        Assert.NotNull(badge);
        Assert.Contains("80٪", badge);
        Assert.Contains("+3R", badge);
    }

    [Fact]
    public void Support_ticket_has_an_ai_draft_button()
    {
        Assert.Contains("sp:ai:7", SupportDesk.AdminButtons(7));
    }

    [Fact]
    public void Csv_is_quoted_and_safe_for_excel()
    {
        Assert.Equal("\"a,b\"", AdminDashboard.Cell("a,b"));
        Assert.Equal("\"say \"\"hi\"\"\"", AdminDashboard.Cell("say \"hi\""));
        Assert.Equal("'=SUM(A1)", AdminDashboard.Cell("=SUM(A1)"));
        Assert.Equal("-5", AdminDashboard.Cell(-5));
        var csv = AdminDashboard.UsersCsv([new Subscriber { ChatId = 42, Name = "Ali, K", JoinedUtc = new DateTime(2026, 1, 2, 3, 4, 0) }], DateTime.UtcNow);
        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("chat_id,name", lines[0]);
        Assert.StartsWith("42,\"Ali, K\",,fa,2026-01-02 03:04", lines[1]);
        var pay = AdminDashboard.PaymentsCsv([new Payment { Id = "p1", ChatId = 42, Method = "stars", Stars = 250, Status = "paid", Note = "gift GIFTAB" }],
            [new Subscriber { ChatId = 42, Username = "ali" }]);
        Assert.Contains("p1,", pay);
        Assert.Contains("@ali", pay);
        Assert.Contains("gift GIFTAB", pay);
    }
}
