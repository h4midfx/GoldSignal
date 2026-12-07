using System.Globalization;
using System.Net;
using GoldSignal.Core;
using GoldSignal.Web.Services;
using Microsoft.Extensions.Options;

namespace GoldSignal.Tests;

/// <summary>BTC/ETH prices from Bybit (BTCUSDT / ETHUSDT perpetual), with the normal source as fallback.</summary>
public class BybitProviderTests
{
    /// <summary>Answers like Bybit: newest first, up to `limit` 15-minute candles ending at `end` (or now).</summary>
    private sealed class FakeBybit(DateTime nowUtc, bool fail = false) : HttpMessageHandler
    {
        public List<string> Urls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.ToString();
            Urls.Add(url);
            if (fail) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            var q = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
            var limit = int.Parse(q["limit"]!, CultureInfo.InvariantCulture);
            var end = q["end"] is { } e ? DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(e, CultureInfo.InvariantCulture)).UtcDateTime : nowUtc;
            var start = new DateTime(end.Ticks - end.Ticks % TimeSpan.FromMinutes(15).Ticks, DateTimeKind.Utc);
            var rows = Enumerable.Range(0, limit).Select(i =>
            {
                var t = start.AddMinutes(-15 * i);
                var p = 40000 + i;
                return $"[\"{new DateTimeOffset(t).ToUnixTimeMilliseconds()}\",\"{p}\",\"{p + 10}\",\"{p - 10}\",\"{p + 1}\",\"1\",\"1\"]";
            });
            var json = "{\"retCode\":0,\"retMsg\":\"OK\",\"result\":{\"symbol\":\"BTCUSDT\",\"list\":[" + string.Join(",", rows) + "]}}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }

    [Fact]
    public void Only_BTC_and_ETH_come_from_Bybit()
    {
        Assert.Equal("BTCUSDT", BybitProvider.TickerFor("BTC/USD"));
        Assert.Equal("ETHUSDT", BybitProvider.TickerFor("eth/usd"));
        Assert.Null(BybitProvider.TickerFor("XAU/USD"));
    }

    [Fact]
    public void Parse_drops_the_forming_candle_and_sorts_oldest_first()
    {
        var now = new DateTime(2026, 12, 5, 14, 20, 0, DateTimeKind.Utc);
        var json = """{"retCode":0,"retMsg":"OK","result":{"list":[["1796480100000","1","2","0.5","1.5","1","1"],["1796479200000","3","4","2.5","3.5","1","1"]]}}""";
        var forming = DateTimeOffset.FromUnixTimeMilliseconds(1796480100000).UtcDateTime;
        var list = BybitProvider.Parse(json, forming.AddMinutes(5), 15);
        Assert.Single(list);
        Assert.Equal(3.5, list[0].Close);
        Assert.Equal(2, BybitProvider.Parse(json, forming.AddMinutes(15), 15).Count);
        Assert.Throws<InvalidOperationException>(() => BybitProvider.Parse("""{"retCode":10001,"retMsg":"bad symbol","result":{}}""", now, 15));
    }

    [Fact]
    public async Task Gets_1500_candles_in_two_requests_without_gaps()
    {
        var fake = new FakeBybit(DateTime.UtcNow);
        var candles = await new BybitProvider(new HttpClient(fake)).GetM15Async("BTC/USD", 1500, CancellationToken.None);
        Assert.Equal(1500, candles.Count);
        Assert.Equal(2, fake.Urls.Count);
        Assert.Contains("symbol=BTCUSDT", fake.Urls[0]);
        Assert.Contains("category=linear", fake.Urls[0]);
        for (var i = 1; i < candles.Count; i++)
            Assert.Equal(TimeSpan.FromMinutes(15), candles[i].TimeUtc - candles[i - 1].TimeUtc);
        Assert.True(candles[^1].TimeUtc.AddMinutes(15) <= DateTime.UtcNow); // no forming candle
    }

    [Fact]
    public async Task Crypto_uses_Bybit_gold_does_not_and_a_Bybit_failure_falls_back()
    {
        var settings = new BotSettings(Options.Create(new AppOptions { DataFolder = Path.GetTempPath() }));
        var normal = new DemoCandleProvider();
        var live = new LiveDemo(normal);
        var bybit = new FakeBybit(DateTime.UtcNow);
        var p = new OffsetCandleProvider(live, settings, new BybitProvider(new HttpClient(bybit)));
        var btc = await p.GetM15Async("BTC/USD", 10, CancellationToken.None);
        Assert.Equal(10, btc.Count);
        Assert.Single(bybit.Urls);
        await p.GetM15Async("XAG/USD", 10, CancellationToken.None);
        Assert.Single(bybit.Urls); // silver is not asked from Bybit

        var down = new OffsetCandleProvider(live, settings, new BybitProvider(new HttpClient(new FakeBybit(DateTime.UtcNow, fail: true))));
        Assert.Equal(10, (await down.GetM15Async("BTC/USD", 10, CancellationToken.None)).Count); // from the normal source
    }

    [Fact]
    public void Members_see_BTCUSDT_the_MT5_feed_keeps_BTCUSD()
    {
        var s = new Signal { Symbol = "BTC/USD" };
        Assert.Equal("BTCUSDT", SignalTexts.DisplayMarket(s));
        Assert.Equal("BTCUSD", SignalTexts.Market(s));
        Assert.Equal("XAUUSD", SignalTexts.DisplayMarket(new Signal()));
        Assert.Contains("BTCUSDT", SignalTexts.NewSignal(s, "en"));
    }

    /// <summary>The demo source, but not marked as demo (Bybit is skipped for demo data).</summary>
    private sealed class LiveDemo(ICandleProvider inner) : ICandleProvider
    {
        public string Name => "normal";
        public bool IsDemo => false;
        public Task<IReadOnlyList<Candle>> GetM15Async(int count, CancellationToken ct) => inner.GetM15Async(count, ct);
        public Task<IReadOnlyList<Candle>> GetM15Async(string symbol, int count, CancellationToken ct) => inner.GetM15Async(symbol, count, ct);
        public Task<IReadOnlyList<Candle>> GetHistoryAsync(int requests, CancellationToken ct) => inner.GetHistoryAsync(requests, ct);
        public Task<IReadOnlyList<Candle>> GetCandlesAsync(string interval, int count, CancellationToken ct) => inner.GetCandlesAsync(interval, count, ct);
    }
}
