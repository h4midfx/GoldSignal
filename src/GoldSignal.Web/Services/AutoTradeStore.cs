using GoldSignal.Core;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace GoldSignal.Web.Services;

/// <summary>What auto trading did with one signal on one account.</summary>
public sealed class AutoTradeRecord
{
    public long SignalId { get; set; }
    public string Symbol { get; set; } = "";
    public List<string> OrderIds { get; set; } = [];
    public double Volume { get; set; }
    public string Result { get; set; } = "";
    public DateTime TimeUtc { get; set; }
}

/// <summary>
/// A Telegram user's MT5 account connected through MetaApi. The MT5 password is never stored: it is only sent to
/// MetaApi once, when the account is connected.
/// </summary>
public sealed class AutoAccount
{
    public long ChatId { get; set; }
    public string MetaApiId { get; set; } = "";
    public string Login { get; set; } = "";
    public string Server { get; set; } = "";
    public string Broker { get; set; } = "";
    public string Currency { get; set; } = "USD";
    /// <summary>"connecting", "ready" or "error".</summary>
    public string State { get; set; } = "connecting";
    public string? LastError { get; set; }
    public bool IsReal { get; set; }
    /// <summary>A real-money account trades only after the owner confirmed it with the exact phrase.</summary>
    public bool RealConfirmed { get; set; }
    public bool Enabled { get; set; }
    public double RiskPercent { get; set; } = 0.5;
    public string GoldSymbol { get; set; } = "XAUUSD";
    public string SilverSymbol { get; set; } = "XAGUSD";
    public DateTime CreatedUtc { get; set; }
    public List<AutoTradeRecord> Trades { get; set; } = [];
    /// <summary>Prop rules for this account when the owner is not a subscriber (the admin).</summary>
    public PropRules? Prop { get; set; }
    /// <summary>Balance when the prop challenge started, and at the start of the current prop day (Central European time).</summary>
    public double PropInitialBalance { get; set; }
    public double PropDayStartBalance { get; set; }
    public DateTime? PropDay { get; set; }
    /// <summary>Checks in a row that found the account not connected to its broker, and whether the owner was told.</summary>
    public int BadChecks { get; set; }
    public bool ConnectionAlerted { get; set; }

    public bool CanTrade => State == "ready" && Enabled && (!IsReal || RealConfirmed);
    public string BtcSymbol { get; set; } = "BTCUSD";
    /// <summary>Phase 46: before big USD news, move the stop of positions in profit to their entry (default on).</summary>
    public bool NewsProtect { get; set; } = true;
    public string SymbolFor(string market) =>
        market.StartsWith("XAG", StringComparison.OrdinalIgnoreCase) ? SilverSymbol
        : market.StartsWith("BTC", StringComparison.OrdinalIgnoreCase) ? BtcSymbol
        : GoldSymbol;
}

/// <summary>Connected accounts, kept in data/autotrade.json (no passwords). Thread-safe.</summary>
public sealed class AutoTradeStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly object _lock = new();
    private readonly string _path;
    private readonly List<AutoAccount> _accounts;

    public AutoTradeStore(IOptions<AppOptions> options) : this(Path.Combine(options.Value.DataFolder, "autotrade.json")) { }

    public AutoTradeStore(string path)
    {
        _path = path;
        _accounts = File.Exists(path) ? JsonSerializer.Deserialize<List<AutoAccount>>(File.ReadAllText(path), Json) ?? [] : [];
    }

    public AutoAccount? Get(long chatId) { lock (_lock) return _accounts.FirstOrDefault(a => a.ChatId == chatId) is { } a ? Clone(a) : null; }
    public List<AutoAccount> All() { lock (_lock) return _accounts.Select(Clone).ToList(); }

    public void Upsert(AutoAccount account)
    {
        lock (_lock)
        {
            _accounts.RemoveAll(a => a.ChatId == account.ChatId);
            _accounts.Add(Clone(account));
            Save();
        }
    }

    public AutoAccount? Change(long chatId, Action<AutoAccount> change)
    {
        lock (_lock)
        {
            var a = _accounts.FirstOrDefault(x => x.ChatId == chatId);
            if (a is null) return null;
            change(a);
            if (a.Trades.Count > 200) a.Trades.RemoveRange(0, a.Trades.Count - 200);
            Save();
            return Clone(a);
        }
    }

    public bool Remove(long chatId)
    {
        lock (_lock)
        {
            var removed = _accounts.RemoveAll(a => a.ChatId == chatId) > 0;
            if (removed) Save();
            return removed;
        }
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_accounts, Json));
        File.Move(tmp, _path, true);
    }

    private static AutoAccount Clone(AutoAccount a) => JsonSerializer.Deserialize<AutoAccount>(JsonSerializer.Serialize(a, Json), Json)!;
}

public static class AutoTradeMath
{
    /// <summary>
    /// Volumes for risking <paramref name="riskMoney"/>: split 50/30/20 for TP1/TP2/TP3 when every part is at least the
    /// broker's minimum, else one position with TP2 (index 1). Empty when even the minimum lot risks too much.
    /// lossTickValue: money lost per lot when price moves one tick.
    /// </summary>
    public static List<(double Volume, int Tp)> Split(double riskMoney, double entry, double stop, MetaApiSpec spec, double lossTickValue)
    {
        var result = new List<(double, int)>();
        var dist = Math.Abs(entry - stop);
        if (dist <= 0 || spec.TickSize <= 0 || spec.VolumeStep <= 0 || riskMoney <= 0) return result;
        if (lossTickValue <= 0) lossTickValue = spec.ContractSize * spec.TickSize; // account in the quote currency (USD)
        var lossPerLot = dist / spec.TickSize * lossTickValue;
        var total = Math.Min(riskMoney / lossPerLot, spec.MaxVolume > 0 ? spec.MaxVolume : double.MaxValue);
        double Floor(double v) => Math.Round(Math.Floor(v / spec.VolumeStep + 1e-9) * spec.VolumeStep, 8);
        double[] share = [0.5, 0.3, 0.2];
        var parts = share.Select(s => Floor(total * s)).ToArray();
        if (parts.All(v => v >= spec.MinVolume))
        {
            for (var i = 0; i < 3; i++) result.Add((parts[i], i));
            return result;
        }
        var one = Floor(total);
        if (one >= spec.MinVolume) result.Add((one, 1));
        return result;
    }
}
