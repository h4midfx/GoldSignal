using System.Globalization;
using System.Text.Json;
using GoldSignal.Core;
using Microsoft.Extensions.Options;

namespace GoldSignal.Web.Services;

/// <summary>
/// Settings changed from the Telegram bot or the web page. Saved in data/bot-settings.json:
/// time zone (German time by default), prop risk rules, and when the daily report goes out.
/// </summary>
public sealed class BotSettings
{
    public sealed record Zone(string Id, string Label, string Button);

    public static readonly IReadOnlyList<Zone> Zones =
    [
        new("Europe/Berlin", "وقت آلمان", "🇩🇪 آلمان"),
        new("Asia/Kabul", "وقت کابل", "🇦🇫 کابل"),
        new("Asia/Tehran", "وقت تهران", "🇮🇷 تهران"),
        new("Asia/Dubai", "وقت دبی", "🇦🇪 دبی"),
        new("Europe/Istanbul", "وقت استانبول", "🇹🇷 استانبول"),
        new("Europe/London", "وقت لندن", "🇬🇧 لندن"),
        new("America/New_York", "وقت نیویورک", "🇺🇸 نیویورک"),
        new("UTC", "وقت UTC", "🌐 UTC"),
    ];

    private sealed class Saved
    {
        public string? TimeZone { get; set; }
        public RiskSettings? Risk { get; set; }
        public int? ReportHour { get; set; }
        public string? LastReportDay { get; set; }
        public double? PriceOffset { get; set; }
        public List<string>? LiveMarkets { get; set; }
        public int? MinScore { get; set; }
        public string? WalkForwardMonth { get; set; }
        public List<string>? BlockedGroups { get; set; }
    }

    private readonly string _path;
    private readonly Lock _lock = new();
    private Zone _zone;
    private TimeZoneInfo _tz;
    private RiskSettings _risk;
    private int _reportHour;
    private string? _lastReportDay;
    private double _priceOffset;
    private List<string> _liveMarkets = [];
    private int? _minScore;
    private string? _walkForwardMonth;
    private List<string> _blocked = [];
    private readonly SignalSettings _signals;

    public BotSettings(IOptions<AppOptions> options)
    {
        _path = Path.Combine(options.Value.DataFolder, "bot-settings.json");
        Saved saved = new();
        try
        {
            if (File.Exists(_path)) saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(_path), Json) ?? new();
        }
        catch (Exception) { /* a broken file falls back to the defaults */ }

        _zone = Zones.FirstOrDefault(z => z.Id == (saved.TimeZone ?? options.Value.TelegramTimeZone)) ?? Zones[0];
        _tz = TimeZoneInfo.FindSystemTimeZoneById(_zone.Id);
        _risk = saved.Risk ?? new RiskSettings();
        _reportHour = saved.ReportHour ?? 22;
        _lastReportDay = saved.LastReportDay;
        _priceOffset = saved.PriceOffset ?? 0;
        _liveMarkets = saved.LiveMarkets ?? [];
        _signals = options.Value.Signals;
        _minScore = saved.MinScore;
        _walkForwardMonth = saved.WalkForwardMonth;
        _blocked = saved.BlockedGroups ?? [];
        if (_minScore is { } m) _signals.MinScore = m; // the one shared settings object: the worker and backtests see it
    }

    /// <summary>The minimum setup score set from Telegram (walk-forward check), or null = appsettings.</summary>
    public int? MinScoreOverride { get { lock (_lock) return _minScore; } }

    public void SetMinScore(int score)
    {
        lock (_lock)
        {
            _minScore = Math.Clamp(score, 40, 95);
            _signals.MinScore = _minScore.Value;
            Save();
        }
    }

    /// <summary>Phase 39: groups (session:X, day:Fri…) whose signals are not sent.</summary>
    public IReadOnlyList<string> BlockedGroups { get { lock (_lock) return [.. _blocked]; } }

    public void SetBlocked(string key, bool blocked)
    {
        lock (_lock)
        {
            _blocked.Remove(key);
            if (blocked) _blocked.Add(key);
            Save();
        }
    }

    /// <summary>True once per month (yyyy-MM), from the 1st on: time for the monthly walk-forward check.</summary>
    public bool TryClaimWalkForward(DateTime nowUtc)
    {
        var month = nowUtc.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        lock (_lock)
        {
            if (_walkForwardMonth == month) return false;
            _walkForwardMonth = month;
            Save();
            return true;
        }
    }

    /// <summary>Markets turned live from Telegram (e.g. BTC/USD after its shadow test), on top of ExtraSymbols.</summary>
    public IReadOnlyList<string> LiveMarkets { get { lock (_lock) return [.. _liveMarkets]; } }

    /// <summary>Turns a market live (signals are sent) or back to shadow (only recorded).</summary>
    public void SetLive(string symbol, bool live)
    {
        lock (_lock)
        {
            _liveMarkets.RemoveAll(m => m.Equals(symbol, StringComparison.OrdinalIgnoreCase));
            if (live) _liveMarkets.Add(symbol.ToUpperInvariant());
            Save();
        }
    }

    /// <summary>Added to every price so levels match the trader's broker (broker price − data price).</summary>
    public double PriceOffset { get { lock (_lock) return _priceOffset; } }

    /// <summary>Returns an error text (Dari) or null when saved.</summary>
    public string? SetPriceOffset(double value)
    {
        if (Math.Abs(value) > 100) return "اختلاف قیمت باید بین −100 و +100 دالر باشد";
        lock (_lock)
        {
            _priceOffset = Math.Round(value, 2);
            Save();
        }
        return null;
    }

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };

    public Zone Current { get { lock (_lock) return _zone; } }

    /// <summary>For example "وقت آلمان".</summary>
    public string Label => Current.Label;

    /// <summary>A copy of the risk settings; change them with <see cref="UpdateRisk"/>.</summary>
    public RiskSettings Risk
    {
        get
        {
            lock (_lock) return JsonSerializer.Deserialize<RiskSettings>(JsonSerializer.Serialize(_risk))!;
        }
    }

    /// <summary>Hour (in the bot's time zone) when the daily report is sent, Monday to Friday.</summary>
    public int ReportHour { get { lock (_lock) return _reportHour; } }

    public bool SetZone(string id)
    {
        var zone = Zones.FirstOrDefault(z => z.Id == id);
        if (zone is null) return false;
        lock (_lock)
        {
            _zone = zone;
            _tz = TimeZoneInfo.FindSystemTimeZoneById(zone.Id);
            Save();
        }
        return true;
    }

    /// <summary>Validates and saves new risk settings. Returns an error text (Dari) or null when saved.</summary>
    public string? UpdateRisk(RiskSettings r)
    {
        if (r.Balance is < 100 or > 10_000_000) return "موجودی باید بین 100 و 10,000,000 دالر باشد";
        if (r.RiskPercent is <= 0 or > 5) return "ریسک هر معامله باید بین 0.01٪ و 5٪ باشد";
        if (r.DailyLossPercent is <= 0 or > 50) return "حد ضرر روزانه باید بین 0.1٪ و 50٪ باشد";
        if (r.MaxDrawdownPercent is <= 0 or > 100) return "حد ضرر کل باید بین 0.1٪ و 100٪ باشد";
        if (r.MaxLossesInRow is < 1 or > 20) return "تعداد باخت پشت سر هم باید بین 1 و 20 باشد";
        if (r.ContractSize is < 1 or > 1000) return "اندازهٔ قرارداد باید بین 1 و 1000 باشد";
        lock (_lock)
        {
            _risk = r;
            Save();
        }
        return null;
    }

    /// <summary>True once per local day, at or after the report hour on weekdays.</summary>
    public bool TryClaimDailyReport(DateTime nowUtc)
    {
        var local = ToLocal(nowUtc);
        if (local.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) return false;
        var day = local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        lock (_lock)
        {
            if (local.Hour < _reportHour || _lastReportDay == day) return false;
            _lastReportDay = day;
            Save();
            return true;
        }
    }

    /// <summary>Start of today (midnight in the bot's time zone), in UTC. Daily limits reset here.</summary>
    public DateTime DayStartUtc(DateTime nowUtc)
    {
        TimeZoneInfo tz;
        lock (_lock) tz = _tz;
        var localMidnight = DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, tz).Date, DateTimeKind.Unspecified);
        return TimeZoneInfo.ConvertTimeToUtc(localMidnight, tz);
    }

    public DateTime ToLocal(DateTime utc)
    {
        TimeZoneInfo tz;
        lock (_lock) tz = _tz;
        return TimeZoneInfo.ConvertTimeFromUtc(utc, tz);
    }

    public string Time(DateTime utc) => ToLocal(utc).ToString("HH:mm", CultureInfo.InvariantCulture);

    public string Date(DateTime utc) => ToLocal(utc).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

    public string Day(DateTime utc) => ToLocal(utc).DayOfWeek switch
    {
        DayOfWeek.Saturday => "شنبه",
        DayOfWeek.Sunday => "یکشنبه",
        DayOfWeek.Monday => "دوشنبه",
        DayOfWeek.Tuesday => "سه‌شنبه",
        DayOfWeek.Wednesday => "چهارشنبه",
        DayOfWeek.Thursday => "پنجشنبه",
        _ => "جمعه",
    };

    // Called inside _lock.
    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, JsonSerializer.Serialize(new Saved
        {
            TimeZone = _zone.Id,
            Risk = _risk,
            ReportHour = _reportHour,
            LastReportDay = _lastReportDay,
            PriceOffset = _priceOffset,
            LiveMarkets = _liveMarkets,
            MinScore = _minScore,
            WalkForwardMonth = _walkForwardMonth,
            BlockedGroups = _blocked,
        }, Json));
    }
}
