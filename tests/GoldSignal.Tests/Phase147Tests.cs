using GoldSignal.Web.Services;

namespace GoldSignal.Tests;

/// <summary>Phases 147–150: no lost members or signals on bad internet.</summary>
public class Phase147Tests
{
    [Fact]
    public void Only_a_real_telegram_answer_means_gone()
    {
        Assert.True(TelegramNotifier.IsGoneAnswer(403, "{\"ok\":false,\"description\":\"Forbidden: bot was blocked by the user\"}"));
        Assert.True(TelegramNotifier.IsGoneAnswer(400, "{\"description\":\"Bad Request: chat not found\"}"));
        Assert.True(TelegramNotifier.IsGoneAnswer(400, "Forbidden: user is deactivated"));
        Assert.False(TelegramNotifier.IsGoneAnswer(400, "{\"description\":\"Bad Request: can't parse entities\"}"));
        Assert.False(TelegramNotifier.IsGoneAnswer(429, "Too Many Requests"));
        Assert.False(TelegramNotifier.IsGoneAnswer(502, "Bad Gateway"));
    }

    [Fact]
    public void Retry_waits_and_admin_note()
    {
        Assert.Equal([TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(60)], MemberTools.SignalRetryWaits);
        var note = MemberTools.UndeliveredNote(12, 2);
        Assert.Contains("#12", note);
        Assert.Contains("2 عضو", note);
        Assert.Contains("internet drops", MemberTools.UpdateNoteEn);
        Assert.Equal("2026-12-05", MemberTools.UpdateVersion);
    }
}
