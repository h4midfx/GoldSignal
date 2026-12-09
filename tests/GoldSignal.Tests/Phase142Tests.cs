using GoldSignal.Web.Services;

namespace GoldSignal.Tests;

/// <summary>Phases 142–146: net check lines, when gold opens again.</summary>
public class Phase142Tests
{
    [Fact]
    public void Gold_opens_sunday_22_utc()
    {
        var sat = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);
        Assert.Equal(new DateTime(2026, 12, 6, 22, 0, 0), MemberTools.NextOpenUtc(sat));
        Assert.Equal("1d 12h", MemberTools.Until(sat, MemberTools.NextOpenUtc(sat)!.Value, "en"));
        var friLate = new DateTime(2026, 12, 4, 21, 30, 0, DateTimeKind.Utc);
        Assert.Equal(new DateTime(2026, 12, 6, 22, 0, 0), MemberTools.NextOpenUtc(friLate));
        var sunEvening = new DateTime(2026, 12, 6, 19, 40, 0, DateTimeKind.Utc);
        Assert.Equal("2h 20m", MemberTools.Until(sunEvening, MemberTools.NextOpenUtc(sunEvening)!.Value, "en"));
        Assert.Null(MemberTools.NextOpenUtc(new DateTime(2026, 12, 6, 22, 30, 0, DateTimeKind.Utc)));
        Assert.Null(MemberTools.NextOpenUtc(new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc)));
    }

    [Fact]
    public void Net_check_lines_and_targets()
    {
        Assert.Equal("✅ Telegram — 120 ms", NetCheck.Line("Telegram", true, 120, null));
        Assert.StartsWith("❌ GitHub", NetCheck.Line("GitHub", false, 0, "x"));
        Assert.Contains(NetCheck.Targets, t => t.Url.Contains("telegram") && t.Needed);
        Assert.Contains("opens again", MemberTools.UpdateNoteEn);
    }

    [Fact]
    public void Member_remembers_the_update_note()
    {
        var u = new Subscriber();
        Assert.Null(u.LastUpdateNote);
        u.LastUpdateNote = MemberTools.UpdateVersion;
        Assert.Equal(MemberTools.UpdateVersion, u.LastUpdateNote);
    }
}
