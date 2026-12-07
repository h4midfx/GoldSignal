using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GoldSignal.Core;
using Microsoft.Extensions.Options;

namespace GoldSignal.Web.Services;

/// <summary>
/// Shadow markets (BTC/USD by default): the same SMC strategy runs on them every 15 minutes, and its signals are
/// followed and recorded in data/shadow-markets.json, but never sent to anyone. With a backtest on the loaded price
/// history, it shows whether a market is worth selling before it goes live (the «🚀 live» button in the report).
/// </summary>
public sealed class MarketShadowService(ICandleProvider provider, BotSettings botSettings, IOptions<AppOptions> options, ILogger<MarketShadowService> log)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private readonly object _lock = new();
    private List<Signal>? _signals;
    private readonly Dictionary<string, (DateTime At, BacktestResult Result)> _backtests = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> Symbols => options.Value.ShadowSymbols;

    public bool IsLive(string symbol) => botSettings.LiveMarkets.Contains(symbol, StringComparer.OrdinalIgnoreCase);

    /// <summary>/markets [live|shadow SYMBOL]: the report, and buttons that turn a shadow market live or back.</summary>
    public (string Text, string Markup) Command(string text)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var note = "";
        if (parts.Length == 3 && Symbols.Contains(parts[2], StringComparer.OrdinalIgnoreCase) && parts[1] is "live" or "shadow")
        {
            botSettings.SetLive(parts[2], parts[1] == "live");
            log.LogInformation("Market {Symbol} set to {Mode} by the admin", parts[2], parts[1]);
            note = parts[1] == "live"
                ? $"🚀 <b>{parts[2]} زنده شد.</b> از بررسی بعدی، سیگنال‌هایش برای شما و مشترکین فرستاده می‌شود (یک سیگنال باز در هر بازار؛ قوانین ریسک برای همه با هم).\n\n"
                : $"🌑 <b>{parts[2]} به حالت سایه برگشت.</b> دیگر فرستاده نمی‌شود، فقط ثبت می‌شود.\n\n";
        }
        var rows = Symbols.Select(s => new object[]
        {
            IsLive(s) ? new { text = $"🌑 {s} → سایه", callback_data = $"cmd:/markets shadow {s}" }
                      : new { text = $"🚀 {s} → زنده (ارسال)", callback_data = $"cmd:/markets live {s}" },
        }).ToList();
        return (note + Text(), JsonSerializer.Serialize(new { inline_keyboard = rows }));
    }
    private string PathFor => Path.Combine(options.Value.DataFolder, provider.IsDemo ? "shadow-markets-demo.json" : "shadow-markets.json");

    public List<Signal> Signals(string? symbol = null)
    {
        lock (_lock)
        {
            _signals ??= Load();
            return _signals.Where(s => symbol is null || s.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase)).ToList();
        }
    }

    /// <summary>One run: load prices, follow the open shadow signal, look for a new one. A failure never stops gold.</summary>
    public async Task RunAsync(DateTime nowUtc, NewsEvent? blackout, CancellationToken ct)
    {
        foreach (var symbol in Symbols.Distinct(StringComparer.OrdinalIgnoreCase).Where(s => !IsLive(s))) // live ones are traded for real
        {
            try
            {
                var candles = await provider.GetM15Async(symbol, 1500, ct);
                if (candles.Count < 300) continue;
                Step(symbol, candles, nowUtc, blackout, options.Value.Signals, provider.IsDemo);
                lock (_lock)
                {
                    if (!_backtests.TryGetValue(symbol, out var b) || nowUtc - b.At > TimeSpan.FromHours(12))
                        _backtests[symbol] = (nowUtc, Backtester.Run(candles, options.Value.Signals));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "Shadow market {Symbol} failed", symbol);
            }
        }
    }

    /// <summary>Follows open shadow signals of this market and adds a new one when there is none (one at a time).</summary>
    public void Step(string symbol, IReadOnlyList<Candle> candles, DateTime nowUtc, NewsEvent? blackout, SignalSettings settings, bool isDemo)
    {
        lock (_lock)
        {
            _signals ??= Load();
            var changed = false;
            foreach (var s in _signals.Where(s => s.IsOpen && s.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase)))
            {
                changed |= SignalTracker.Update(s, candles);
                if (blackout is not null) changed |= SignalTracker.CancelPending(s, nowUtc, "news");
            }
            if (!_signals.Any(s => s.IsOpen && s.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase)) &&
                SignalEngine.Evaluate(candles, nowUtc, settings, blackout, isDemo, symbol).Signal is { } sig)
            {
                sig.Symbol = symbol;
                sig.SetupKey = symbol + ":" + sig.SetupKey;
                if (_signals.All(s => s.SetupKey != sig.SetupKey))
                {
                    sig.Id = _signals.Count == 0 ? 1 : _signals.Max(s => s.Id) + 1;
                    _signals.Add(sig);
                    changed = true;
                    log.LogInformation("Shadow {Symbol} {Side} signal recorded at {Entry}", symbol, sig.Side, sig.Entry);
                }
            }
            if (changed) Save();
        }
    }

    /// <summary>The admin's report: live shadow results and the backtest on the loaded history, per market.</summary>
    public string Text()
    {
        if (Symbols.Count == 0) return "🌑 بازار سایه‌ای تنظیم نشده (ShadowSymbols).";
        var sb = new StringBuilder("🌑 <b>بازارهای سایه‌ای</b> (فقط ثبت می‌شود، برای کسی فرستاده نمی‌شود)\n");
        foreach (var symbol in Symbols)
        {
            var list = Signals(symbol);
            var closed = list.Where(s => s.Status == SignalStatus.Closed && s.ResultR is not null).ToList();
            sb.AppendLine($"\n<b>{symbol}</b>{(IsLive(symbol) ? " 🚀 زنده — سیگنال‌ها فرستاده می‌شوند" : "")} — ثبت سایه‌ای:");
            if (list.Count == 0) sb.AppendLine("هنوز سیگنالی نیست (فقط در ساعات لندن و نیویورک، روزهای کاری).");
            else
            {
                var total = closed.Sum(s => s.ResultR!.Value);
                var wins = closed.Count(s => s.ResultR > 0.05);
                sb.AppendLine($"{list.Count} سیگنال، {closed.Count} بسته: {wins} برد، {closed.Count(s => s.ResultR < -0.05)} باخت، " +
                              $"جمعاً <b>{R(total)}</b>" + (closed.Count > 0 ? $"، میانگین {R(total / closed.Count)}" : ""));
                if (list.FirstOrDefault(s => s.IsOpen) is { } open)
                    sb.AppendLine($"باز: {(open.Side == Side.Buy ? "خرید" : "فروش")} {open.Entry.ToString("F2", CultureInfo.InvariantCulture)} ({(open.Status == SignalStatus.Pending ? "لیمیت" : "فعال")})");
            }
            (DateTime At, BacktestResult Result) b;
            lock (_lock) if (!_backtests.TryGetValue(symbol, out b)) continue;
            var r = b.Result;
            sb.AppendLine($"بک‌تست {r.FromUtc:dd.MM}–{r.ToUtc:dd.MM} ({r.Candles} کندل): {r.Closed} معامله، برد {r.WinRate:0}٪، " +
                          $"جمعاً <b>{R(r.TotalR)}</b>، PF {r.ProfitFactor:0.00}، بیشترین افت {r.MaxDrawdownR:0.#}R");
        }
        sb.Append("\n💡 بعد از ۳۰+ معاملهٔ سایه‌ای با نتیجهٔ خوب، دکمهٔ «🚀 زنده» را بزنید تا واقعاً فرستاده شود. لات BTC = ۱ کوین.");
        return sb.ToString();
    }

    private static string R(double v) => v.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture) + "R";

    private List<Signal> Load()
    {
        try { return File.Exists(PathFor) ? JsonSerializer.Deserialize<List<Signal>>(File.ReadAllText(PathFor), Json) ?? [] : []; }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            log.LogWarning(ex, "Could not read the shadow markets");
            return [];
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(options.Value.DataFolder);
            File.WriteAllText(PathFor, JsonSerializer.Serialize(_signals, Json));
        }
        catch (IOException ex) { log.LogWarning(ex, "Could not save the shadow markets"); }
    }
}
