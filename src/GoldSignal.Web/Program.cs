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
builder.Services.AddTransient<ConnectRetryHandler>();
builder.Services.AddHttpClient("telegram", c => c.Timeout = TimeSpan.FromSeconds(20)).AddHttpMessageHandler<ConnectRetryHandler>(); // Phase 116

static HttpClient Client(IServiceProvider sp, string name) => sp.GetRequiredService<IHttpClientFactory>().CreateClient(name);

// Real prices: Twelve Data, with Yahoo (gold future GC=F / BTC) as the automatic backup when it fails (Phase 36).
builder.Services.AddSingleton(sp => new FallbackCandleProvider(
    new TwelveDataProvider(Client(sp, "prices"), sp.GetRequiredService<IOptions<AppOptions>>()),
    new YahooProvider(Client(sp, "prices")),
    sp.GetRequiredService<IOptions<AppOptions>>().Value.DataFolder, sp.GetRequiredService<ILogger<FallbackCandleProvider>>()));
// The broker price offset wraps the real source.
// BTC/ETH come from Bybit (BTCUSDT / ETHUSDT perpetual), the normal source being the fallback.
builder.Services.AddSingleton<ICandleProvider>(sp => new OffsetCandleProvider(
    useRealData ? sp.GetRequiredService<FallbackCandleProvider>() : new DemoCandleProvider(),
    sp.GetRequiredService<BotSettings>(),
    useRealData ? new BybitProvider(Client(sp, "prices")) : null,
    sp.GetRequiredService<ILogger<OffsetCandleProvider>>()));

builder.Services.AddSingleton(sp => new NewsService(
    Client(sp, "news"), sp.GetRequiredService<IOptions<AppOptions>>(), sp.GetRequiredService<ILogger<NewsService>>()));
builder.Services.AddSingleton<BotSettings>();
builder.Services.AddSingleton(sp => new TelegramNotifier(
    Client(sp, "telegram"), sp.GetRequiredService<IOptions<AppOptions>>(), sp.GetRequiredService<BotSettings>(),
    sp.GetRequiredService<SubscriberStore>(), sp.GetRequiredService<ILogger<TelegramNotifier>>()));
builder.Services.AddSingleton<SignalStore>();
builder.Services.AddSingleton<MarketState>();
builder.Services.AddSingleton<BacktestService>();
builder.Services.AddSingleton<ReportService>();
builder.Services.AddSingleton<UptimeService>();
builder.Services.AddSingleton<SubscriberStore>();
builder.Services.AddSingleton<SubscriberBot>();
builder.Services.AddSingleton<ShadowService>();
builder.Services.AddSingleton<MarketShadowService>();
builder.Services.AddSingleton<JournalAdmin>();
builder.Services.AddSingleton<SupportDesk>();
builder.Services.AddSingleton<MembersGroup>();
builder.Services.AddSingleton<AiAssistant>();
builder.Services.AddSingleton<WalkForwardService>();
builder.Services.AddHttpClient("metaapi", c => c.Timeout = TimeSpan.FromSeconds(60));
builder.Services.AddSingleton(sp => new MetaApiClient(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient("metaapi"),
    sp.GetRequiredService<IOptions<AppOptions>>(), sp.GetRequiredService<ILogger<MetaApiClient>>()));
builder.Services.AddHttpClient("tron", c => c.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddSingleton(sp => new TronVerifier(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient("tron"), sp.GetRequiredService<ILogger<TronVerifier>>()));
builder.Services.AddSingleton(sp => new AutoTradeStore(sp.GetRequiredService<IOptions<AppOptions>>()));
builder.Services.AddSingleton<AutoTrader>();
builder.Services.AddSingleton<AutoTradeBot>();
builder.Services.AddSingleton<PropBot>();
builder.Services.AddSingleton<MyPage>();
builder.Services.AddSingleton<QuickSignalService>();
builder.Services.AddSingleton<ChartService>();
builder.Services.AddSingleton<SignalWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<SignalWorker>());
builder.Services.AddHttpClient("telegram-poll", c => c.Timeout = TimeSpan.FromSeconds(90)).AddHttpMessageHandler<ConnectRetryHandler>();
builder.Services.AddHostedService<TelegramBot>();

var app = builder.Build();
// Phase 77: messages to users in their quiet hours arrive without sound.
{
    var subscriberBot = app.Services.GetRequiredService<SubscriberBot>();
    app.Services.GetRequiredService<TelegramNotifier>().IsQuiet = subscriberBot.IsQuietNow;
}

if (!useRealData)
    app.Logger.LogWarning("DEMO MODE: prices are made up. Set GoldSignal:DataProvider=TwelveData and an API key for real prices.");

// Behind Caddy or a Cloudflare tunnel on this machine: use the visitor's address and https from the proxy headers.
app.UseForwardedHeaders(new ForwardedHeadersOptions
{
    ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto,
});
app.UseWebLogin();
app.UseDefaultFiles();
// Phase 165: always re-check page files (cheap, via ETag) so an update shows at once instead of an old cached app.js.
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl = "no-cache"
});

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

api.MapGet("/analytics", (SignalStore store) => Analytics.Build(store.GetAll()));
api.MapGet("/shadow", (ReportService reports, ShadowService shadow) =>
{
    var c = reports.Shadow();
    var m = c.MainBacktest;
    return new
    {
        compare = new
        {
            live = c.Live, main = c.Main, backtest = c.Backtest,
            mainBacktest = m is null ? null : new { m.Closed, m.WinRate, m.TotalR, m.AverageR },
        },
        trades = shadow.Live().TakeLast(30).Reverse(),
    };
});

// ---- Selling signals (admin) ----
api.MapGet("/sales", (SubscriberStore subs) =>
{
    var now = DateTime.UtcNow;
    var users = subs.All();
    var payments = subs.Payments();
    var paid = payments.Where(p => p.Status == "paid").ToList();
    return new
    {
        settings = subs.Sales,
        users = users.Count,
        active = users.Count(u => !u.Gone && !u.Blocked),
        vip = users.Count(u => u.IsVip(now)),
        withCredits = users.Count(u => u.Credits > 0),
        stars = paid.Sum(p => p.Stars),
        usd = paid.Sum(p => p.Usd),
        subscribers = users.OrderByDescending(u => u.LastSeenUtc).Take(200)
            .Select(u => new { u.ChatId, u.Display, u.Credits, u.VipUntilUtc, u.Unlimited, u.Blocked, u.Gone, u.SignalsReceived, u.StarsPaid, u.UsdPaid, u.JoinedUtc }),
        payments = payments.OrderByDescending(p => p.CreatedUtc).Take(100)
            .Select(p => new { p.Id, p.ChatId, user = subs.Get(p.ChatId)?.Display, p.Method, p.PackageId, p.Stars, p.Usd, p.Reference, p.Status, p.CreatedUtc }),
    };
});

api.MapPost("/sales/settings", (SalesSettings body, SubscriberStore subs) =>
    subs.UpdateSales(body) is { } error ? Results.BadRequest(new { error }) : Results.Ok(subs.Sales));

static IResult Plain(string text) =>
    text.StartsWith('❌') ? Results.BadRequest(new { error = System.Text.RegularExpressions.Regex.Replace(text, "<.*?>", "") })
                         : Results.Ok(new { message = System.Text.RegularExpressions.Regex.Replace(text, "<.*?>", "") });

api.MapPost("/sales/give", async (string who, string what, SubscriberBot bot, CancellationToken ct) => Plain(await bot.GiveAsync(who, what, ct)));
api.MapPost("/sales/take", (string who, string what, SubscriberBot bot) => Plain(bot.Take(who, what)));
api.MapPost("/sales/block", (string who, bool value, SubscriberBot bot) => Plain(bot.SetBlocked(who, value)));
api.MapPost("/sales/payments/{id}", async (string id, bool approve, SubscriberBot bot, CancellationToken ct) =>
    Plain(await bot.DecideCryptoAsync(id, approve, ct)));

api.MapGet("/export.csv", (SignalStore store) =>
    Results.File(TelegramBot.ExportCsv(store.GetAll()), "text/csv", $"goldsignal-{DateTime.UtcNow:yyyy-MM-dd}.csv"));

// Your own close price for a trade (your broker's price).
api.MapPost("/signals/{id:long}/close", (long id, string price, ReportService reports) =>
{
    if (!TelegramBot.TryPrice(price, out var p)) return Results.BadRequest(new { error = "price" });
    var (text, sig) = reports.RecordClose(id, p, DateTime.UtcNow);
    return sig is null ? Results.BadRequest(new { error = System.Text.RegularExpressions.Regex.Replace(text, "<.*?>", "") }) : Results.Ok(sig);
});

api.MapDelete("/signals/{id:long}/close", (long id, ReportService reports, SignalStore store) =>
{
    reports.UndoClose(id);
    return store.Get(id) is { } sig ? Results.Ok(sig) : Results.NotFound();
});

// Journal admin (a backup is made before every delete; deleted setups are never sent again).
api.MapDelete("/signals/{id:long}", (long id, JournalAdmin journal) =>
    journal.Delete(id) is { } backup ? Results.Ok(new { deleted = id, backup }) : Results.NotFound(new { error = $"Signal #{id} not found" }));
api.MapPost("/journal/reset", (JournalAdmin journal) => new { changed = journal.ClearAll() });
api.MapPost("/journal/wipe", (JournalAdmin journal) =>
{
    var (n, backup) = journal.DeleteFinished();
    return new { deleted = n, backup };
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

app.MapGet("/status", () => Results.Redirect("/status.html"));
// Phase 62: the admin dashboard (not a public path: the web password protects it once online).
app.MapGet("/admin", (MarketState state, SignalStore store, ReportService reports, ShadowService shadow, SubscriberStore subs, SupportDesk support,
    BotSettings settings, AiAssistant ai, IOptions<AppOptions> o) =>
{
    var now = DateTime.UtcNow;
    var adminId = long.TryParse(o.Value.TelegramChatId, out var id) ? id : 0;
    var users = subs.All().Where(u => u.ChatId != adminId).ToList();
    var payments = subs.Payments();
    var signals = o.Value.Signals;
    var data = new AdminDashboard.Data(now, state.LastRunUtc, state.LastError, state.Candles.Count > 0 ? state.Candles[^1].Close : null,
        store.GetOpen(), store.GetRecent(15).Where(s => !s.IsDemo).ToList(), reports.Score(), ShadowSummary.From(shadow.Live()), users,
        SalesReport.Count(payments, users, now.AddDays(-7), now), payments.Count(p => p.Status == "pending"), support.OpenTickets().Count,
        BotSettings.StrategyKeys.Keys.Select(k => (k, BotSettings.Read(signals, k).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture))).ToList(),
        settings.LiveCrypto, settings.BotZone.Label);
    var usage = ai.UsageToday();
    var (up, down) = MemberTools.Ratings(store.GetRecent(200), now.AddDays(-30));
    data = data with { AiOn = ai.Enabled, AiCalls = usage.Calls, AiTokens = usage.TokensIn + usage.TokensOut, ThumbsUp = up, ThumbsDown = down };
    return Results.Content(AdminDashboard.Html(data), "text/html; charset=utf-8");
});
// The admin's user table (not a public path, so the web password protects it once online).
app.MapGet("/admin/users", (SubscriberStore subs, AutoTradeStore autoAccounts, BotSettings settings, IOptions<AppOptions> o) =>
{
    var now = DateTime.UtcNow;
    var adminId = long.TryParse(o.Value.TelegramChatId, out var id) ? id : 0;
    var rows = UserActivity.Rows(subs.All().Where(u => u.ChatId != adminId), now);
    return Results.Content(UserActivity.Html(rows, UserActivity.Summary(rows, autoAccounts.All().Select(a => a.ChatId), now), settings, now), "text/html; charset=utf-8");
});
// Phase 74: CSV downloads for Excel (not public paths, so the web password protects them once online).
static IResult CsvFile(string csv, string name) =>
    Results.File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(csv)).ToArray(), "text/csv; charset=utf-8", name);
app.MapGet("/admin/users.csv", (SubscriberStore subs, IOptions<AppOptions> o) =>
{
    var adminId = long.TryParse(o.Value.TelegramChatId, out var id) ? id : 0;
    return CsvFile(AdminDashboard.UsersCsv(subs.All().Where(u => u.ChatId != adminId), DateTime.UtcNow), $"users-{DateTime.UtcNow:yyyy-MM-dd}.csv");
});
app.MapGet("/admin/signals.csv", (SignalStore store, SubscriberStore subs) =>
    CsvFile(AdminDashboard.SignalsCsv(store.GetAll(), subs.All().ToList()), $"signals-{DateTime.UtcNow:yyyy-MM-dd}.csv"));
app.MapGet("/admin/payments.csv", (SubscriberStore subs) =>
    CsvFile(AdminDashboard.PaymentsCsv(subs.Payments(), subs.All()), $"payments-{DateTime.UtcNow:yyyy-MM-dd}.csv"));
// A subscriber's private page (the long random key is the only access check; same answer for wrong and blocked keys).
// Phase 40: the subscriber page as a Telegram mini app (Telegram signs who the user is).
app.MapGet("/app", () => Results.Content(MiniApp.Shell, "text/html; charset=utf-8"));
app.MapPost("/api/app/auth", async (HttpContext ctx, MyPage page, IOptionsMonitor<AppOptions> o) =>
{
    using var doc = await System.Text.Json.JsonDocument.ParseAsync(ctx.Request.Body);
    var initData = doc.RootElement.TryGetProperty("initData", out var d) ? d.GetString() ?? "" : "";
    if (MiniApp.Validate(initData, o.CurrentValue.TelegramBotToken, DateTime.UtcNow) is not { } userId) return Results.StatusCode(403);
    return page.LinkFor(userId) is { } link ? Results.Json(new { url = new Uri(link).PathAndQuery }) : Results.NotFound();
});
// Phase 37: the public track record with every signal's fingerprint.
app.MapGet("/track", (SignalStore store, BotSettings settings) =>
    Results.Content(TrackPage.Render(store.GetAll(), settings, DateTime.UtcNow), "text/html; charset=utf-8"));
app.MapGet("/me/{key}", (string key, MyPage page) =>
    page.Render(key, DateTime.UtcNow) is { } html ? Results.Content(html, "text/html; charset=utf-8") : Results.NotFound());

// Feed for the MT5 copy-trading EA (mt5/GoldSignalCopier.mq5). Needs the X-EA-Key header; off while EaKey is empty.
api.MapGet("/ea/signals", (HttpContext ctx, SignalStore store, IOptionsMonitor<AppOptions> o) =>
    EaFeed.KeyOk(o.CurrentValue.EaKey, ctx.Request.Headers["X-EA-Key"].FirstOrDefault())
        ? Results.Text(EaFeed.Build(store.GetAll(), DateTime.UtcNow), "text/plain")
        : Results.StatusCode(StatusCodes.Status401Unauthorized));

// Public status page data (no login, see status.html): is the bot running, the live score, and finished signals.
// Open signals are only counted, never shown, so paid levels stay with members.
api.MapGet("/public/status", async (UptimeService uptime, ReportService reports, SignalStore store, TelegramNotifier tg, CancellationToken ct) =>
{
    var now = DateTime.UtcNow;
    var last = uptime.LastBeatUtc();
    var real = store.GetAll().Where(s => !s.IsDemo).ToList();
    return new
    {
        nowUtc = now,
        lastRunUtc = last,
        running = last is { } l && now - l < TimeSpan.FromMinutes(20),
        marketOpen = MarketClock.IsMarketOpen(now),
        openSignals = real.Count(s => s.IsOpen),
        score = reports.Score(),
        bot = TelegramNotifier.BotLink(await tg.BotUsernameAsync(ct)),
        curve = reports.PublicCurve().Select(p => new { timeUtc = p.TimeUtc, totalR = p.TotalR }),
        finished = real.Where(s => !s.IsOpen).OrderByDescending(s => s.Id).Take(30).Select(s => new
        {
            s.Id, market = SignalTexts.DisplayMarket(s), side = s.Side.ToString(), s.CreatedUtc, s.ClosedUtc, status = s.Status.ToString(),
            s.ResultR, s.Entry, s.StopLoss, s.Tp1, s.Tp2, s.Tp3, s.PriceDigits,
        }),
    };
});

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
