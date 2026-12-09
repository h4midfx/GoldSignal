using System.Text.Json;
using System.Text.Json.Serialization;
using GoldSignal.Core;
using Microsoft.Extensions.Options;

namespace GoldSignal.Web.Services;

/// <summary>What one tap on «⚡ quick signal» found.</summary>
public sealed record QuickResult(
    Signal? Signal, bool IsNew, EngineResult Engine, NewsEvent? Blackout, IReadOnlyList<Candle> Candles, QuickStats Stats);

/// <summary>So far: quick signals given, finished, won, and their total R.</summary>
public sealed record QuickStats(int Given, int Closed, int Wins, double TotalR);

/// <summary>
/// Phase 160: «⚡ quick signal» for the admin only. On a tap it reads fresh gold prices and runs the same engine
/// with quick rules (any time of day, lower minimum score), so there is often an answer right away.
/// Quick signals are never sent to members; each one is followed like a real signal and its result is recorded,
/// so we can see if quick signals are worth giving to members later.
/// </summary>
public sealed class QuickSignalService(ICandleProvider provider, NewsService news, IOptions<AppOptions> options, ILogger<QuickSignalService> log)
{
    /// <summary>Quick rules: lower than the normal minimum score (70).</summary>
    public const int QuickMinScore = 55;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private readonly object _lock = new();
    private List<Signal>? _signals;
    private string PathFor => Path.Combine(options.Value.DataFolder, "quick-signals.json");

    /// <summary>The normal strategy settings with the quick changes: any time of day, minimum score 55.</summary>
    public static SignalSettings QuickSettings(SignalSettings normal)
    {
        var s = JsonSerializer.Deserialize<SignalSettings>(JsonSerializer.Serialize(normal))!;
        s.KillzoneOnly = true; // Phase 164: outside the killzones the backtest lost money (score 55: about -10R)
        s.MinScore = Math.Min(normal.MinScore, QuickMinScore);
        return s;
    }

    public async Task<QuickResult> RunAsync(DateTime nowUtc, CancellationToken ct)
    {
        var candles = await provider.GetM15Async(1500, ct);
        var s = options.Value.Signals;
        var blackout = NewsFilter.ActiveBlackout(news.Events, nowUtc, s.NewsBlackoutBeforeMinutes, s.NewsBlackoutAfterMinutes);
        var engine = SignalEngine.Evaluate(candles, nowUtc, QuickSettings(s), null, provider.IsDemo, options.Value.Symbol);
        return Take(engine, candles, blackout, nowUtc);
    }

    /// <summary>Keeps an open quick signal (one at a time), else records the new setup when there is one.</summary>
    public QuickResult Take(EngineResult engine, IReadOnlyList<Candle> candles, NewsEvent? blackout, DateTime nowUtc)
    {
        lock (_lock)
        {
            _signals ??= Load();
            var changed = Follow(candles);
            var open = _signals.FirstOrDefault(x => x.IsOpen);
            Signal? sig = open;
            var isNew = false;
            if (open is null && engine.Signal is { } fresh)
            {
                fresh.Symbol = options.Value.Symbol;
                fresh.SetupKey = "quick:" + fresh.SetupKey;
                if (_signals.FirstOrDefault(x => x.SetupKey == fresh.SetupKey) is { } same) sig = same; // the same setup as before
                else
                {
                    fresh.Id = _signals.Count == 0 ? 1 : _signals.Max(x => x.Id) + 1;
                    fresh.CreatedUtc = nowUtc;
                    _signals.Add(fresh);
                    sig = fresh;
                    isNew = changed = true;
                }
            }
            if (changed) Save();
            return new QuickResult(sig, isNew, engine, blackout, candles, StatsLocked());
        }
    }

    /// <summary>Every 15 minutes: follows open quick signals on the newest prices.</summary>
    public void Step(IReadOnlyList<Candle> candles)
    {
        lock (_lock)
        {
            _signals ??= Load();
            if (Follow(candles)) Save();
        }
    }

    public QuickStats Stats() { lock (_lock) { _signals ??= Load(); return StatsLocked(); } }

    private QuickStats StatsLocked()
    {
        var closed = _signals!.Where(x => x.Status == SignalStatus.Closed && x.ResultR is not null).ToList();
        return new QuickStats(_signals!.Count, closed.Count, closed.Count(x => x.ResultR > 0), closed.Sum(x => x.ResultR!.Value));
    }

    private bool Follow(IReadOnlyList<Candle> candles)
    {
        var changed = false;
        if (candles.Count == 0) return false;
        foreach (var x in _signals!.Where(x => x.IsOpen)) changed |= SignalTracker.Update(x, candles);
        return changed;
    }

    private List<Signal> Load()
    {
        try { return File.Exists(PathFor) ? JsonSerializer.Deserialize<List<Signal>>(File.ReadAllText(PathFor), Json) ?? [] : []; }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            log.LogWarning(ex, "Could not read the quick signals");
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
        catch (IOException ex) { log.LogWarning(ex, "Could not save the quick signals"); }
    }
}
