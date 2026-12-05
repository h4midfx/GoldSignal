using GoldSignal.Web.Services;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace GoldSignal.Tests;

/// <summary>The hidden castle panel: password only for the admin, Persian texts from the player's files.</summary>
public class CastleBotTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "castle-test-" + Guid.NewGuid().ToString("N"));

    public CastleBotTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private CastleBot Make(string password)
    {
        var options = Options.Create(new AppOptions
        {
            DataFolder = _dir, TelegramChatId = "1", CastlePassword = password, CastleFolder = _dir, CastleAutoStart = false,
        });
        var settings = new BotSettings(options);
        var subs = new SubscriberStore(Path.Combine(_dir, "subscribers.json"));
        var tg = new TelegramNotifier(new HttpClient(), options, settings, subs, NullLogger<TelegramNotifier>.Instance);
        return new CastleBot(tg, settings, options, new HostingEnvironment { ContentRootPath = _dir }, NullLogger<CastleBot>.Instance);
    }

    [Fact]
    public async Task Only_the_admin_typing_the_password_opens_the_panel()
    {
        var castle = Make("castle");
        Assert.False(await castle.HandleTextAsync(1, 0, "hello", CancellationToken.None));
        Assert.False(await castle.HandleTextAsync(2, 0, "castle", CancellationToken.None)); // someone else
        Assert.True(await castle.HandleTextAsync(1, 0, "  Castle ", CancellationToken.None));
        Assert.False(await Make("").HandleTextAsync(1, 0, "castle", CancellationToken.None)); // no password = no panel
    }

    [Fact]
    public async Task Buttons_need_the_password_first_and_ignore_others()
    {
        var castle = Make("castle");
        Assert.Null(await castle.HandleCallbackAsync(1, "pf:x", 0, CancellationToken.None)); // not ours
        Assert.Equal("🔒", await castle.HandleCallbackAsync(1, "cs:pause", 0, CancellationToken.None));
        Assert.False(File.Exists(Path.Combine(_dir, "control.json")));
        await castle.HandleTextAsync(1, 0, "castle", CancellationToken.None);
        Assert.Equal("", await castle.HandleCallbackAsync(2, "cs:pause", 0, CancellationToken.None)); // not the admin
        Assert.NotEqual("🔒", await castle.HandleCallbackAsync(1, "cs:pause", 0, CancellationToken.None));
        Assert.Contains("\"paused\":true", File.ReadAllText(Path.Combine(_dir, "control.json")));
        await castle.HandleCallbackAsync(1, "cs:atk", 0, CancellationToken.None);
        Assert.Contains("\"attack\":false", File.ReadAllText(Path.Combine(_dir, "control.json")));
        await castle.HandleCallbackAsync(1, "cs:lock", 0, CancellationToken.None);
        Assert.Equal("🔒", await castle.HandleCallbackAsync(1, "cs:resume", 0, CancellationToken.None));
    }

    [Fact]
    public void Events_and_status_are_shown_in_Persian()
    {
        var castle = Make("castle");
        var attack = """{"time": "2026-12-05T12:00:00+00:00", "kind": "attack", "target": "cavalry", "level": 3, "enemy": 9000, "power": 7200, "minutes": 5, "troops": [{"slug": "eagle-eye", "number": 60}]}""";
        var text = castle.EventText(attack, withTime: false)!;
        Assert.Contains("اسب‌سوار سطح 3", text);
        Assert.Contains("60 عقاب نظر", text);
        Assert.Contains("🏗 قلعه به سطح 6", castle.EventText("""{"time": "2026-12-05T12:00:00+00:00", "kind": "upgrade", "building": "castel", "level": 6}""", true));
        Assert.Null(castle.EventText("not json", true));

        File.WriteAllText(Path.Combine(_dir, "status.json"), """
            {"time": "2026-12-05T12:00:00+00:00", "paused": false, "dry_run": false, "power": 316482, "stamina": 82,
             "resources": {"gold": 1, "scroll": 0, "iron": 97804}, "marches": {"used_capacity": 1, "capacity": 2},
             "injured": {"used_capacity": 66, "capacity": 200}, "home": {"eagle-eye": 60}, "eagle_power": 7200,
             "training": [{"structure": "barracks-b", "end_at": "2026-12-05T13:00:00+00:00", "number": 125}], "upgrading": [], "castle_level": 5}
            """);
        var panel = castle.PanelText();
        Assert.Contains("🔴 خاموش", panel); // no player process in the test
        Assert.Contains("316,482", panel);
        Assert.Contains("عقاب نظر 60", panel);
        Assert.Contains("سربازخانه: 125", panel);
        Assert.DoesNotContain("scroll", panel);
    }
}
