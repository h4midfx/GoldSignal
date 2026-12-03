using System.Text.Json.Serialization;
using GoldSignal.Core;
using GoldSignal.Web.Services;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

// Private keys (Twelve Data, Telegram) go in appsettings.Local.json, which git ignores.
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);
builder.Services.Configure<AppOptions>(builder.Configuration.GetSection(AppOptions.Section));
builder.Services.PostConfigure<AppOptions>(o =>
    o.DataFolder = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, o.DataFolder)));
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

var appOptions = builder.Configuration.GetSection(AppOptions.Section).Get<AppOptions>() ?? new AppOptions();
var useRealData = appOptions.DataProvider.Equals("TwelveData", StringComparison.OrdinalIgnoreCase)
                  && !string.IsNullOrWhiteSpace(appOptions.TwelveDataApiKey);

builder.Services.AddHttpClient("prices", c => c.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddHttpClient("news", c =>
{
    c.Timeout = TimeSpan.FromSeconds(30);
    c.DefaultRequestHeaders.UserAgent.ParseAdd("GoldSignal/1.0");
});
builder.Services.AddHttpClient("telegram", c => c.Timeout = TimeSpan.FromSeconds(20));

static HttpClient Client(IServiceProvider sp, string name) => sp.GetRequiredService<IHttpClientFactory>().CreateClient(name);

// The broker price offset wraps the real source.
builder.Services.AddSingleton<ICandleProvider>(sp => new OffsetCandleProvider(
    useRealData
        ? new TwelveDataProvider(Client(sp, "prices"), sp.GetRequiredService<IOptions<AppOptions>>())
        : new DemoCandleProvider(),
    sp.GetRequiredService<BotSettings>()));

builder.Services.AddSingleton(sp => new NewsService(
    Client(sp, "news"), sp.GetRequiredService<IOptions<AppOptions>>(), sp.GetRequiredService<ILogger<NewsService>>()));
builder.Services.AddSingleton<BotSettings>();
builder.Services.AddSingleton(sp => new TelegramNotifier(
    Client(sp, "telegram"), sp.GetRequiredService<IOptions<AppOptions>>(), sp.GetRequiredService<BotSettings>(),
    sp.GetRequiredService<ILogger<TelegramNotifier>>()));
builder.Services.AddSingleton<SignalStore>();
builder.Services.AddSingleton<MarketState>();
builder.Services.AddSingleton<BacktestService>();
builder.Services.AddSingleton<ReportService>();
builder.Services.AddSingleton<ChartService>();
builder.Services.AddSingleton<SignalWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<SignalWorker>());
builder.Services.AddHttpClient("telegram-poll", c => c.Timeout = TimeSpan.FromSeconds(90));
builder.Services.AddHostedService<TelegramBot>();

var app = builder.Build();

if (!useRealData)
    app.Logger.LogWarning("DEMO MODE: prices are made up. Set GoldSignal:DataProvider=TwelveData and an API key for real prices.");

app.UseWebLogin();
app.UseDefaultFiles();
app.UseStaticFiles();

var api = app.MapGroup("/api");

api.MapGet("/state", (MarketState s, ICandleProvider p, TelegramNotifier tg, IOptions<AppOptions> o) => new
{
    nowUtc = DateTime.UtcNow,
    marketOpen = MarketClock.IsMarketOpen(DateTime.UtcNow),
    dataSource = p.Name,
    isDemo = p.IsDemo,
    telegram = tg.IsConfigured,
    lastRunUtc = s.LastRunUtc,
    lastError = s.LastError,
    price = s.Candles.Count > 0 ? s.Candles[^1].Close : (double?)null,
    lastCandleUtc = s.Candles.Count > 0 ? s.Candles[^1].TimeUtc : (DateTime?)null,
    trends = new { m15 = s.Result?.M15Trend, h1 = s.Result?.H1Trend, h4 = s.Result?.H4Trend },
    buyReason = s.Result?.BuyReason,
    sellReason = s.Result?.SellReason,
    blockedReason = s.Result?.BlockedReason,
    blackout = s.Blackout,
    minScore = o.Value.Signals.MinScore,
});

api.MapGet("/candles", async (ChartService chart, string? tf, int? count, CancellationToken ct) =>
{
    try
    {
        var (candles, overview) = await chart.GetAsync(tf ?? "M15", Math.Clamp(count ?? 300, 50, 1500), ct);
        return Results.Ok(new
        {
            tf = tf ?? "M15",
            candles = candles.Select(c => new { time = new DateTimeOffset(c.TimeUtc).ToUnixTimeSeconds(), c.Open, c.High, c.Low, c.Close }),
            overview,
        });
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        return Results.Problem(ex.Message, statusCode: 502);
    }
});

api.MapGet("/signals", (SignalStore store, int? limit) => store.GetRecent(limit ?? 50));

api.MapGet("/stats", (SignalStore store) =>
{
    var all = store.GetAll();
    var closed = all.Where(x => x.Status == SignalStatus.Closed && x.ResultR is not null).ToList();
    var wins = closed.Count(x => x.ResultR > 0);
    var losses = closed.Count(x => x.ResultR < 0);
    return new
    {
        total = all.Count,
        closed = closed.Count,
        wins,
        losses,
        breakEven = closed.Count - wins - losses,
        winRate = closed.Count > 0 ? Math.Round(100.0 * wins / closed.Count, 1) : 0,
        totalR = Math.Round(closed.Sum(x => x.ResultR!.Value), 2),
        averageR = closed.Count > 0 ? Math.Round(closed.Average(x => x.ResultR!.Value), 2) : 0,
        expired = all.Count(x => x.Status == SignalStatus.Expired),
        cancelled = all.Count(x => x.Status == SignalStatus.Cancelled),
        taken = all.Count(x => x.Taken == true),
        skipped = all.Count(x => x.Taken == false),
        totalMoney = Math.Round(closed.Sum(RiskRules.PnlMoney), 2),
    };
});

api.MapPost("/signals/{id:long}/taken", (long id, string? value, SignalStore store) =>
{
    if (store.Get(id) is not { } sig) return Results.NotFound();
    sig.Taken = value switch { "true" => true, "false" => false, _ => null };
    store.Update(sig);
    return Results.Ok(sig);
});

api.MapGet("/risk", (BotSettings settings, ReportService reports) =>
    new { settings = settings.Risk, status = reports.Risk(), timeZone = settings.Current.Id, priceOffset = settings.PriceOffset });

api.MapPost("/offset", (double value, BotSettings settings) =>
    settings.SetPriceOffset(value) is { } error ? Results.BadRequest(new { error }) : Results.Ok(new { priceOffset = settings.PriceOffset }));

api.MapPost("/risk", (RiskSettings body, BotSettings settings, ReportService reports) =>
{
    var error = settings.UpdateRisk(body);
    return error is null ? Results.Ok(new { settings = settings.Risk, status = reports.Risk() }) : Results.BadRequest(new { error });
});

api.MapGet("/backtest", (BacktestService b) => new
{
    running = b.Running,
    stage = b.Stage,
    progress = b.Progress,
    error = b.Error,
    finishedUtc = b.FinishedUtc,
    result = b.Result is { } r ? r with { Trades = r.Trades.TakeLast(100).ToList() } : null,
});

api.MapPost("/backtest", (BacktestService b) => b.Start() ? Results.Accepted() : Results.Conflict(new { error = "already running" }));

api.MapGet("/score", (ReportService reports) => reports.Score());

api.MapGet("/sessions", () => MarketClock.Snapshot(DateTime.UtcNow));

api.MapGet("/news", (NewsService news, IOptions<AppOptions> o) =>
{
    var s = o.Value.Signals;
    return new
    {
        fetchedUtc = news.FetchedUtc,
        blackoutBeforeMinutes = s.NewsBlackoutBeforeMinutes,
        blackoutAfterMinutes = s.NewsBlackoutAfterMinutes,
        events = news.Events.Where(e => e.Currency == "USD" || e.Impact == "High"),
    };
});

if (app.Environment.IsDevelopment())
{
    api.MapPost("/run", async (SignalWorker worker, CancellationToken ct) =>
    {
        await worker.RunOnceAsync(ct);
        return Results.Ok();
    });
    api.MapGet("/telegram-preview", (IEnumerable<IHostedService> hosted, string cmd) =>
        hosted.OfType<TelegramBot>().FirstOrDefault()?.Answer(cmd) ?? "bot not running");
    // Development only: the Telegram chart picture for the last signal, or a made-up one at the current price.
    api.MapGet("/chart-image", (MarketState state, SignalStore store, IOptions<AppOptions> o) =>
    {
        if (state.Candles.Count == 0) return Results.NotFound();
        var c = state.Candles[^1].Close;
        var sig = store.GetRecent(1).FirstOrDefault() ?? new Signal
        {
            Id = 0, Side = Side.Buy, OrderType = OrderType.Limit, Entry = c - 3, StopLoss = c - 8, Tp1 = c + 2, Tp2 = c + 7,
            Tp3 = c + 17, ZoneTop = c - 2, ZoneBottom = c - 4, Score = 85,
        };
        var s = o.Value.Signals;
        var png = ChartImage.Render(state.Candles, sig, SmcOverview.Build(state.Candles, DateTime.UtcNow, s.SwingStrength, s.ProtectedStructure));
        return Results.File(png, "image/png");
    });
    // Development only: the weekly equity picture; made-up trades when there are no real ones yet.
    api.MapGet("/equity-image", (ReportService reports) =>
    {
        var s = reports.Score();
        var points = reports.EquityCurve();
        if (points.Count == 0)
        {
            var total = 0.0;
            points = new[] { 1.0, -1, 2.1, 0, -1, 1.5, 3.2, -1, 1 }
                .Select((r, i) => (s.SinceUtc.AddDays(i), total += r)).ToList();
        }
        return Results.File(ChartImage.RenderEquity(points, s.BacktestAverageR ?? 0.31, s.SinceUtc), "image/png");
    });
    api.MapPost("/telegram-test",async (TelegramNotifier tg, CancellationToken ct) =>
    {
        if (!tg.IsConfigured) return Results.BadRequest("Telegram is not set up");
        await tg.SendTextAsync(TelegramBot.Help, ct, TelegramBot.Keyboard);
        return Results.Ok();
    });
}

app.Run();

public partial class Program;
