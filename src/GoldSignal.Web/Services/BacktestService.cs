using System.Text.Json;
using System.Text.Json.Serialization;
using GoldSignal.Core;
using Microsoft.Extensions.Options;

namespace GoldSignal.Web.Services;

/// <summary>
/// Downloads months of gold history (cached in data/history-m15.json for a day) and replays the
/// strategy over it in the background. The last result is kept in data/backtest.json.
/// </summary>
public sealed class BacktestService(ICandleProvider provider, IOptions<AppOptions> options, ILogger<BacktestService> log)
{
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };
    private readonly Lock _lock = new();
    private BacktestResult? _result;
    private bool _loaded;

    public bool Running { get; private set; }
    public double Progress { get; private set; }
    public string? Stage { get; private set; }
    public string? Error { get; private set; }
    public DateTime? FinishedUtc { get; private set; }

    /// <summary>Raised when a run ends (also on failure), so the bot can send the result.</summary>
    public event Action? Completed;

    private string ResultPath => Path.Combine(options.Value.DataFolder, "backtest.json");
    private string HistoryPath => Path.Combine(options.Value.DataFolder, provider.IsDemo ? "history-demo.json" : "history-m15.json");

    public BacktestResult? Result
    {
        get
        {
            lock (_lock)
            {
                if (!_loaded)
                {
                    _loaded = true;
                    try
                    {
                        if (File.Exists(ResultPath))
                        {
                            _result = JsonSerializer.Deserialize<BacktestResult>(File.ReadAllText(ResultPath), Json);
                            FinishedUtc = File.GetLastWriteTimeUtc(ResultPath);
                        }
                    }
                    catch (Exception ex) { log.LogWarning(ex, "Could not read the saved backtest"); }
                }
                return _result;
            }
        }
    }

    /// <summary>Starts a backtest unless one is running. Returns false if already running.</summary>
    public bool Start()
    {
        lock (_lock)
        {
            if (Running) return false;
            Running = true;
            Progress = 0;
            Error = null;
            Stage = "download";
        }
        _ = Task.Run(RunAsync);
        return true;
    }

    private async Task RunAsync()
    {
        try
        {
            var history = await LoadHistoryAsync();
            Stage = "replay";
            var settings = options.Value.Signals;
            var progress = new Progress<double>(p => Progress = Math.Round(p * 100, 1));
            var result = await Task.Run(() => Backtester.Run(history, settings, progress: progress));
            Directory.CreateDirectory(options.Value.DataFolder);
            await File.WriteAllTextAsync(ResultPath, JsonSerializer.Serialize(result, Json));
            lock (_lock)
            {
                _result = result;
                _loaded = true;
                FinishedUtc = DateTime.UtcNow;
            }
            log.LogInformation("Backtest done: {Signals} signals, {R}R over {Candles} candles", result.Signals, result.TotalR, result.Candles);
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Backtest failed");
            Error = ex.Message;
        }
        finally
        {
            Running = false;
            Stage = null;
            Progress = 100;
            try { Completed?.Invoke(); } catch (Exception ex) { log.LogWarning(ex, "Backtest completed handler failed"); }
        }
    }

    /// <summary>The ~1.5 years of 15-minute history, from the 1-day cache or downloaded (also used by the walk-forward check).</summary>
    public async Task<IReadOnlyList<Candle>> LoadHistoryAsync()
    {
        if (File.Exists(HistoryPath) && DateTime.UtcNow - File.GetLastWriteTimeUtc(HistoryPath) < TimeSpan.FromDays(1))
        {
            var cached = JsonSerializer.Deserialize<List<Candle>>(await File.ReadAllTextAsync(HistoryPath));
            if (cached is { Count: > 500 }) return cached;
        }
        var history = await provider.GetHistoryAsync(8, CancellationToken.None); // ~1.5 years of 15-minute candles
        if (history.Count < 1000)
            throw new InvalidOperationException($"Not enough price history ({history.Count} candles)");
        Directory.CreateDirectory(options.Value.DataFolder);
        await File.WriteAllTextAsync(HistoryPath, JsonSerializer.Serialize(history));
        return history;
    }
}
