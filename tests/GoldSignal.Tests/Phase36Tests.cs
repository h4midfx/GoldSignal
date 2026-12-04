using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using GoldSignal.Core;
using GoldSignal.Web.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace GoldSignal.Tests;

public class Phase36Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"gs-p36-{Guid.NewGuid():N}");

    public Phase36Tests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    // ------------------------------------------------ Phase 36: backup prices

    private sealed class Fake(string name, Func<IReadOnlyList<Candle>>? m15) : ICandleProvider
    {
        public int Calls;
        public string Name => name;
        public bool IsDemo => false;
        public Task<IReadOnlyList<Candle>> GetM15Async(int count, CancellationToken ct) { Calls++; return Task.FromResult(m15?.Invoke() ?? throw new HttpRequestException("down")); }
        public Task<IReadOnlyList<Candle>> GetM15Async(string symbol, int count, CancellationToken ct) => GetM15Async(count, ct);
        public Task<IReadOnlyList<Candle>> GetHistoryAsync(int requests, CancellationToken ct) => GetM15Async(0, ct);
        public Task<IReadOnlyList<Candle>> GetCandlesAsync(string interval, int count, CancellationToken ct) => GetM15Async(count, ct);
    }

    private static List<Candle> Series(double start, int n = 30) =>
        Enumerable.Range(0, n).Select(i => new Candle(new DateTime(2026, 12, 3, 8, 0, 0, DateTimeKind.Utc).AddMinutes(15 * i), start + i, start + i + 1, start + i - 1, start + i)).ToList();

    [Fact]
    public void Offset_is_the_median_difference_of_matching_candles()
    {
        Assert.Equal(-12, FallbackCandleProvider.Offset(Series(4000), Series(4012)));
        Assert.Null(FallbackCandleProvider.Offset(Series(4000, 10), Series(4012, 10))); // too few to trust
    }

    [Fact]
    public async Task Backup_takes_over_shifted_and_both_switches_are_told()
    {
        var mainUp = true;
        var main = new Fake("Twelve Data", () => mainUp ? Series(4000) : throw new HttpRequestException("down"));
        var backup = new Fake("Yahoo (backup)", () => Series(4012));
        var p = new FallbackCandleProvider(main, backup, _dir, NullLogger<FallbackCandleProvider>.Instance);

        Assert.Equal(4000, (await p.GetM15Async(30, default))[0].Close); // learns the offset (−12) on the side
        Assert.Equal(-12, p.GoldOffset);
        mainUp = false;
        var during = await p.GetM15Async(30, default);
        Assert.True(p.UsingBackup);
        Assert.Equal(4000, during[0].Close); // 4012 − 12
        Assert.Contains(p.TakeNotices(), n => n.Contains("Twelve Data"));

        var calls = main.Calls;
        await p.GetM15Async(30, default);
        Assert.Equal(calls, main.Calls); // the main source is skipped for 5 minutes after a failure
        Assert.Equal(-12, new FallbackCandleProvider(main, backup, _dir, NullLogger<FallbackCandleProvider>.Instance).GoldOffset); // saved
    }

    [Fact]
    public void Yahoo_chart_is_read_and_gaps_and_forming_candles_skipped()
    {
        var t0 = new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var json = "{\"chart\":{\"result\":[{\"timestamp\":[" + t0 + "," + (t0 + 900) + "," + (t0 + 1800) + "],\"indicators\":{\"quote\":[{" +
                   "\"open\":[4001.1,null,4003],\"high\":[4005,4006,4007],\"low\":[4000,4001,4002],\"close\":[4004.444,4005,4006]}]}}],\"error\":null}}";
        var now = DateTimeOffset.FromUnixTimeSeconds(t0 + 1800 + 600).UtcDateTime; // the third candle is still forming
        var list = YahooProvider.Parse(json, now, 15);
        var c = Assert.Single(list);
        Assert.Equal(4004.44, c.Close);
        Assert.Equal("GC=F", YahooProvider.TickerFor("XAU/USD"));
        Assert.Equal("BTC-USD", YahooProvider.TickerFor("BTC/USD"));
        Assert.Null(YahooProvider.TickerFor("XAG/USD"));
    }

    // ------------------------------------------------ Phase 37: fingerprints

    private static Signal Sig(long id, double entry = 3650.5) => new()
    {
        Id = id, Symbol = "XAU/USD", Side = Side.Buy, Entry = entry, StopLoss = 3640, Tp1 = 3660, Tp2 = 3670, Tp3 = 3680.25,
        CreatedUtc = new DateTime(2026, 12, 3, 9, 15, 20, DateTimeKind.Utc), Status = SignalStatus.Closed, ResultR = 2,
    };

    [Fact]
    public void Fingerprint_is_sha256_of_the_shown_text_and_changes_with_any_level()
    {
        var s = Sig(7);
        Assert.Equal("7|XAU/USD|BUY|3650.5|3640|3660|3670|3680.25|2026-12-03T09:15:20Z", SignalProof.Canonical(s));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(SignalProof.Canonical(s)))), SignalProof.Hash(s));
        Assert.NotEqual(SignalProof.Hash(s), SignalProof.Hash(Sig(7, 3650.6)));
        Assert.Equal(16, SignalProof.Short(s).Length);
        Assert.Contains(SignalProof.Short(s), TelegramNotifier.ProofLine(s, "https://gold.example.com"));
        Assert.Contains("https://gold.example.com/track", TelegramNotifier.ProofLine(s, "https://gold.example.com/"));
    }

    [Fact]
    public void Track_page_hides_levels_of_open_signals_and_never_shows_demo()
    {
        var options = Options.Create(new AppOptions { DataFolder = _dir });
        var open = Sig(8); open.Status = SignalStatus.Active; open.ResultR = null;
        var demo = Sig(9); demo.IsDemo = true;
        var html = TrackPage.Render([Sig(7), open, demo], new BotSettings(options), DateTime.UtcNow);
        Assert.Contains(SignalProof.Canonical(Sig(7)), html);
        Assert.DoesNotContain(SignalProof.Canonical(open), html);
        Assert.Contains(SignalProof.Short(open), html); // the fingerprint is public, the levels are not
        Assert.DoesNotContain(SignalProof.Short(demo), html);
        Assert.True(WebLogin.IsPublicPath("/track"));
    }

    // ------------------------------------------------ Phase 38: support

    [Fact]
    public void Support_keeps_one_open_ticket_per_user_and_limits_spam()
    {
        var path = Path.Combine(_dir, "support.json");
        var desk = new SupportDesk(path);
        var now = new DateTime(2026, 12, 3, 9, 0, 0, DateTimeKind.Utc);
        var (t1, _) = desk.AddFromUser(5, "Ali", "Where is my package?", 0, now);
        var (t2, _) = desk.AddFromUser(5, "Ali", "Hello?", 0, now.AddMinutes(1));
        Assert.Equal(t1!.Id, t2!.Id);
        Assert.NotNull(desk.AddFromAdmin(t1.Id, "Activated now 👍", now.AddMinutes(2)));
        for (var i = 0; i < 4; i++) desk.AddFromUser(5, "Ali", "x" + i, 0, now.AddMinutes(3));
        Assert.Equal("TOO_MANY", desk.AddFromUser(5, "Ali", "again", 0, now.AddMinutes(4)).Refused);
        Assert.Null(desk.AddFromUser(5, "Ali", "later", 0, now.AddHours(2)).Refused);

        desk.Close(t1.Id);
        var again = new SupportDesk(path); // saved
        Assert.Empty(again.OpenTickets());
        var (t3, _) = again.AddFromUser(5, "Ali", "New question", 0, now.AddHours(3));
        Assert.NotEqual(t1.Id, t3!.Id); // a closed ticket stays closed; writing again starts a new one
        Assert.False(again.Get(t1.Id)!.Open);
        var (other, _) = again.AddFromUser(6, "Sara", "Hi", 0, now);
        Assert.NotEqual(t1.Id, other!.Id);
        Assert.Equal(2000, again.AddFromUser(7, "Long", new string('a', 5000), 0, now).Ticket!.Messages[0].Text.Length);
        Assert.All(new[] { "sp:r:999", "sp:c:999", "sp:u:999" }, d => Assert.True(d.Length <= 64));
    }

    [Fact]
    public void Admin_reply_and_user_writing_are_taken_once()
    {
        var desk = new SupportDesk(Path.Combine(_dir, "s.json"));
        desk.StartWriting(5, 3);
        Assert.True(desk.TakeWriting(5, out var id));
        Assert.Equal(3, id);
        Assert.False(desk.TakeWriting(5, out _));
        desk.StartAdminReply(4);
        Assert.Equal(4, desk.TakeAdminReply());
        Assert.Null(desk.TakeAdminReply());
    }

    // ------------------------------------------------ Phase 39: weak setups

    [Fact]
    public void Weak_groups_need_enough_trades_and_a_real_loss_and_never_a_side()
    {
        var trades = new List<Signal>();
        var id = 0;
        void Add(int hour, double r, int n, DayOfWeek day = DayOfWeek.Tuesday)
        {
            for (var i = 0; i < n; i++)
            {
                var date = new DateTime(2026, 6, 2, hour, 0, 0, DateTimeKind.Utc); // a Tuesday
                date = date.AddDays(((int)day - (int)DayOfWeek.Tuesday + 7) % 7 + 7 * i);
                trades.Add(new Signal { Id = ++id, Side = Side.Sell, CreatedUtc = date, Status = SignalStatus.Closed, ResultR = r });
            }
        }
        Add(14, -0.5, 16); // New York: −8R in 16 trades → weak
        Add(9, 1.5, 20);   // London: wins
        Add(20, -1, 5);    // late: too few trades to judge
        var weak = WeakSetups.Find(trades);
        Assert.Contains(weak, g => g.Key == "session:NewYork");
        Assert.DoesNotContain(weak, g => g.Key == "session:Late");
        Assert.DoesNotContain(weak, g => g.Key.StartsWith("side:"));

        var ny = trades[0];
        Assert.True(WeakSetups.IsBlocked(ny, ["session:NewYork"]));
        Assert.False(WeakSetups.IsBlocked(trades[20], ["session:NewYork"]));
        Assert.Contains("day:Tue", WeakSetups.Keys(ny));
    }

    [Fact]
    public void Blocked_groups_are_saved()
    {
        var options = Options.Create(new AppOptions { DataFolder = _dir });
        new BotSettings(options).SetBlocked("session:NewYork", true);
        Assert.Equal(["session:NewYork"], new BotSettings(options).BlockedGroups);
        new BotSettings(options).SetBlocked("session:NewYork", false);
        Assert.Empty(new BotSettings(options).BlockedGroups);
    }

    // ------------------------------------------------ Phase 40: mini app

    private static string Signed(string token, long userId, DateTime when, bool tamper = false)
    {
        var fields = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["auth_date"] = new DateTimeOffset(when).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
            ["query_id"] = "AAE1",
            ["user"] = $"{{\"id\":{userId},\"first_name\":\"Ali\"}}",
        };
        var check = string.Join('\n', fields.Select(f => $"{f.Key}={f.Value}"));
        var secret = HMACSHA256.HashData(Encoding.UTF8.GetBytes("WebAppData"), Encoding.UTF8.GetBytes(token));
        var hash = Convert.ToHexStringLower(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(check)));
        if (tamper) fields["user"] = "{\"id\":999,\"first_name\":\"Ali\"}";
        return string.Join('&', fields.Select(f => $"{f.Key}={Uri.EscapeDataString(f.Value)}")) + "&hash=" + hash;
    }

    [Fact]
    public void Mini_app_trusts_only_data_signed_with_the_bot_token()
    {
        const string token = "123456:test-token";
        var now = new DateTime(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc);
        Assert.Equal(42, MiniApp.Validate(Signed(token, 42, now.AddMinutes(-1)), token, now));
        Assert.Null(MiniApp.Validate(Signed(token, 42, now, tamper: true), token, now));   // changed user
        Assert.Null(MiniApp.Validate(Signed("999:other", 42, now), token, now));           // other bot
        Assert.Null(MiniApp.Validate(Signed(token, 42, now.AddDays(-2)), token, now));      // too old
        Assert.Null(MiniApp.Validate("", token, now));
        Assert.Null(MiniApp.Validate("hash=zz", token, now));
        Assert.True(WebLogin.IsPublicPath("/app"));
        Assert.True(WebLogin.IsPublicPath("/api/app/auth"));
    }
}
