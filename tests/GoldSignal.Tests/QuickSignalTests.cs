using GoldSignal.Core;
using GoldSignal.Web.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace GoldSignal.Tests;

/// <summary>Phase 160: «⚡ quick signal» for the admin — any time of day, lower score, followed and counted.</summary>
public class QuickSignalTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"gs-quick-{Guid.NewGuid():N}");

    public QuickSignalTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private QuickSignalService Make()
    {
        var options = Options.Create(new AppOptions { DataFolder = _dir });
        return new QuickSignalService(new DemoCandleProvider(), new NewsService(new HttpClient(), options, NullLogger<NewsService>.Instance),
            options, NullLogger<QuickSignalService>.Instance);
    }

    private static readonly DateTime T0 = new(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc);

    private static Signal Buy(string key) => new()
    {
        SetupKey = key, Side = Side.Buy, OrderType = OrderType.Market, CreatedUtc = T0, LastCandleUtc = T0.AddMinutes(-15),
        Entry = 3700, StopLoss = 3690, CurrentStop = 3690, Tp1 = 3710, Tp2 = 3720, Tp3 = 3730, Score = 62,
        Status = SignalStatus.Active, FilledUtc = T0,
    };

    private static EngineResult With(Signal? s) => new(s, s is null ? "LOW_SCORE:50" : "OK", "H1_NOT_ALIGNED", null, Direction.Bullish, Direction.Bullish, Direction.Bearish);

    private static List<Candle> At(double close) => [new Candle(T0, close, close + 1, close - 1, close)];

    [Fact]
    public void Quick_rules_are_any_time_and_a_lower_score()
    {
        var normal = new SignalSettings { MinScore = 70, KillzoneOnly = false };
        var q = QuickSignalService.QuickSettings(normal);
        Assert.True(q.KillzoneOnly);
        Assert.Equal(55, q.MinScore);
        Assert.False(normal.KillzoneOnly);  // the normal settings are not touched
        Assert.Equal(70, normal.MinScore);
    }

    [Fact]
    public void A_setup_is_recorded_once_and_followed_until_it_closes()
    {
        var quick = Make();
        var first = quick.Take(With(Buy("Buy:1")), At(3700), null, T0);
        Assert.True(first.IsNew);
        Assert.Equal(1, first.Signal!.Id);
        Assert.Equal("quick:Buy:1", first.Signal.SetupKey);

        var again = quick.Take(With(Buy("Buy:2")), At(3701), null, T0.AddMinutes(5));   // one open at a time
        Assert.False(again.IsNew);
        Assert.Equal(1, again.Signal!.Id);

        // price runs through all targets: the quick signal closes with a win
        quick.Step([new Candle(T0.AddMinutes(15), 3700, 3735, 3699, 3734)]);
        var stats = quick.Stats();
        Assert.Equal(1, stats.Given);
        Assert.Equal(1, stats.Closed);
        Assert.Equal(1, stats.Wins);
        Assert.True(stats.TotalR > 0);

        var same = quick.Take(With(Buy("Buy:1")), At(3734), null, T0.AddMinutes(30));     // the same setup again: not new
        Assert.False(same.IsNew);
        var next = quick.Take(With(Buy("Buy:3")), At(3734), null, T0.AddMinutes(30));
        Assert.True(next.IsNew);
        Assert.Equal(2, next.Signal!.Id);
        Assert.Equal(2, Make().Stats().Given);   // saved to disk
    }

    [Fact]
    public void Text_shows_the_setup_or_why_there_is_none()
    {
        static string T(DateTime t) => t.ToString("HH:mm");
        var quick = Make();
        var none = TelegramBot.QuickText(quick.Take(With(null), At(3700), null, T0), 70, T);
        Assert.Contains("الان ستاپ سریعی نیست", none);
        Assert.Contains("امتیاز 50 از ۱۰۰ است؛ حداقل 55", none);
        Assert.Contains("برای اعضا فرستاده نمی‌شود", none);

        var news = new NewsEvent(T0.AddMinutes(20), "USD", "CPI", "High", null, null);
        var text = TelegramBot.QuickText(quick.Take(With(Buy("Buy:9")), At(3700), news, T0), 70, T);
        Assert.Contains("سیگنال سریع طلا", text);
        Assert.Contains("Q#1", text);
        Assert.Contains("🟢 خرید", text);
        Assert.Contains("3700.00", text);
        Assert.Contains("امتیاز: 62/100 (سیگنال معمولی: حداقل 70)", text);
        Assert.Contains("ضعیف‌تر از سیگنال معمولی", text);
        Assert.Contains("CPI", text);
        Assert.Contains("سیگنال‌های سریع تا حالا: 1", text);
    }
}
