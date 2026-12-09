using GoldSignal.Web.Services;

namespace GoldSignal.Tests;

/// <summary>Phases 151–154: outbox and Telegram outage notes.</summary>
[Collection("ConnectRetryStatics")]
public class Phase151Tests
{
    [Fact]
    public void Outbox_keeps_fresh_messages_and_drops_old_ones()
    {
        var box = new Outbox();
        var now = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
        box.Add(1, "a", null, now.AddHours(1));
        box.Add(2, "b", "{}", now.AddMinutes(-1));
        var (due, dropped) = box.Take(now);
        Assert.Single(due);
        Assert.Equal(1, due[0].ChatId);
        Assert.Equal(1, dropped);
        Assert.Equal(0, box.Count);
        for (var i = 0; i < 600; i++) box.Add(i, "x", null, now.AddHours(1));
        Assert.Equal(500, box.Count);
    }

    [Fact]
    public void Outage_reported_only_after_five_minutes()
    {
        ConnectRetryHandler.ResetOutage();
        var t = new DateTime(2026, 12, 5, 2, 0, 0, DateTimeKind.Utc);
        ConnectRetryHandler.Record(false, t);
        ConnectRetryHandler.Record(true, t.AddMinutes(3));
        Assert.Null(ConnectRetryHandler.TakeOutage());

        ConnectRetryHandler.Record(false, t.AddHours(1));
        ConnectRetryHandler.Record(false, t.AddHours(2));
        ConnectRetryHandler.Record(true, t.AddHours(3).AddMinutes(30));
        var o = ConnectRetryHandler.TakeOutage();
        Assert.Equal((t.AddHours(1), t.AddHours(3).AddMinutes(30)), o);
        Assert.Null(ConnectRetryHandler.TakeOutage());
        ConnectRetryHandler.PutBackOutage(o!.Value);
        Assert.NotNull(ConnectRetryHandler.TakeOutage());
        Assert.Equal(o, ConnectRetryHandler.Totals.LastOutage);
        ConnectRetryHandler.ResetOutage();
    }

    [Fact]
    public void Outage_note_text()
    {
        var note = MemberTools.OutageNote("2026-12-05 02:00", "05:30", "3 ساعت 30 دقیقه", 4);
        Assert.Contains("02:00", note);
        Assert.Contains("4 پیام", note);
        Assert.DoesNotContain("پیام جامانده", MemberTools.OutageNote("a", "b", "c", 0));
        Assert.Equal(TimeSpan.FromHours(2), MemberTools.OutboxKeep);
    }
}
