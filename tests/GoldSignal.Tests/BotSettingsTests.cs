using GoldSignal.Web.Services;
using Microsoft.Extensions.Options;

namespace GoldSignal.Tests;

public class BotSettingsTests
{
    [Fact]
    public void Default_is_german_time_and_a_change_is_saved()
    {
        var folder = Path.Combine(Path.GetTempPath(), "gs-test-" + Guid.NewGuid().ToString("N"));
        var options = Options.Create(new AppOptions { DataFolder = folder });
        try
        {
            var settings = new BotSettings(options);
            Assert.Equal("Europe/Berlin", settings.Current.Id);
            Assert.Equal("وقت آلمان", settings.Label);
            // 2 Dec 2026 12:00 UTC = 13:00 in Germany (winter), 16:30 in Kabul (UTC+4:30).
            var noon = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);
            Assert.Equal("13:00", settings.Time(noon));

            Assert.True(settings.SetZone("Asia/Kabul"));
            Assert.Equal("16:30", settings.Time(noon));
            Assert.False(settings.SetZone("Mars/Base"));

            // A restart keeps the choice.
            Assert.Equal("Asia/Kabul", new BotSettings(options).Current.Id);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }
}
