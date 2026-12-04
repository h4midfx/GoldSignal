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
        public Dictionary<string, double>? Strategy { get; set; }
        public string? SalesReportWeek { get; set; }
        public string? MonthlyPostMonth { get; set; }
        public bool SignalsPaused { get; set; }
        public string? WeeklyOutlookDay { get; set; }
        public string? UpdateNoteVersion { get; set; }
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
    private Dictionary<string, double> _strategy = [];
    private string? _salesReportWeek;
    private string? _monthlyPostMonth;
    private string? _weeklyOutlookDay;
    private bool _signalsPaused;

    /// <summary>Phase 100: the admin paused new signals (holiday, strange market). Open signals are still followed.</summary>
    public bool SignalsPaused
    {
        get { lock (_lock) return _signalsPaused; }
        set { lock (_lock) { _signalsPaused = value; Save(); } }
    }
    private readonly SignalSettings _defaults;
    private readonly SignalSettings _signals;

    // Phase 52: a subscriber's own time zone for everything said to that subscriber (null = the bot's zone).
    private readonly AsyncLocal<(Zone Zone, TimeZoneInfo Tz)?> _userZone = new();

    private sealed class ZoneScope(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }

    /// <summary>
    /// Until the result is disposed, every time shown (Time, Date, Day, Label, DayStartUtc…) uses this zone.
    /// An unknown or null id keeps the bot's zone. Flows through awaits; ends with the using block.
    /// </summary>
    public IDisposable UseZone(string? zoneId)
    {
        var previous = _userZone.Value;
        var zone = zoneId is null ? null : Zones.FirstOrDefault(z => z.Id == zoneId);
        if (zone is not null)
        {
            try { _userZone.Value = (zone, TimeZoneInfo.FindSystemTimeZoneById(zone.Id)); }
            catch (TimeZoneNotFoundException) { }
        }
        return new ZoneScope(() => _userZone.Value = previous);
    }

    /// <summary>The bot's own zone (admin settings), even inside a subscriber's <see cref="UseZone"/>.</summary>
    public Zone BotZone { get { lock (_lock) return _zone; } }

    /// <summary>"🇦🇫 کابل" in Dari, "🇦🇫 Kabul" in English.</summary>
    public static string ZoneName(Zone z, string lang) =>
        lang == "en" ? z.Button.Split(' ')[0] + " " + z.Id.Split('/')[^1].Replace('_', ' ') : z.Button;

    private TimeZoneInfo Tz
    {
        get
        {
            if (_userZone.Value is { } u) return u.Tz;
            lock (_lock) return _tz;
        }
    }

    /// <summary>Phase 58: true once per month, from the 1st at 10:00 bot time (the monthly results picture).</summary>
    /// <summary>Phase 68: true once each Sunday from 18:00 (bot time) — time for the AI weekly outlook.</summary>
    private string? _updateNoteVersion;

    /// <summary>Phase 136: true once per version (the "what's new" note to members).</summary>
    public bool TryClaimUpdateNote(string version)
    {
        lock (_lock)
        {
            if (_updateNoteVersion == version) return false;
            _updateNoteVersion = version;
            Save();
            return true;
        }
    }

    public bool TryClaimWeeklyOutlook(DateTime nowUtc)
    {
        DateTime local;
        lock (_lock) local = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, _tz);
        if (local.DayOfWeek != DayOfWeek.Sunday || local.Hour < 18) return false;
        var day = local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        lock (_lock)
        {
            if (_weeklyOutlookDay == day) return false;
            _weeklyOutlookDay = day;
            Save();
            return true;
        }
    }

    public bool TryClaimMonthlyPost(DateTime nowUtc)
    {
        DateTime local;
        lock (_lock) local = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, _tz);
        if (local.Hour < 10) return false;
        var month = local.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        lock (_lock)
        {
            if (_monthlyPostMonth is null) { _monthlyPostMonth = month; Save(); return false; } // first start: from next month on
            if (_monthlyPostMonth == month) return false;
            _monthlyPostMonth = month;
            Save();
            return true;
        }
    }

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
        _defaults = Copy(_signals); // appsettings values, for «↩️ back to default»
        _strategy = saved.Strategy ?? [];
        _salesReportWeek = saved.SalesReportWeek;
        _monthlyPostMonth = saved.MonthlyPostMonth;
        _weeklyOutlookDay = saved.WeeklyOutlookDay;
        _updateNoteVersion = saved.UpdateNoteVersion;
        _signalsPaused = saved.SignalsPaused;
        foreach (var (k, v) in _strategy) Apply(_signals, k, v);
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
            Apply(_signals, "MinScore", _minScore.Value);
            _strategy["MinScore"] = _minScore.Value;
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

    /// <summary>Phase 47: true once per week, on Monday from 09:00 bot time (for the sales report).</summary>
    public bool TryClaimSalesReport(DateTime nowUtc)
    {
        var local = ToLocal(nowUtc);
        if (local.DayOfWeek != DayOfWeek.Monday || local.Hour < 9) return false;
        var week = local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        lock (_lock)
        {
            if (_salesReportWeek == week) return false;
            _salesReportWeek = week;
            Save();
            return true;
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
    // ---------------------------------------------------------------- strategy settings (from Telegram)

    /// <summary>The strategy settings that can be changed from Telegram, with their allowed range.</summary>
    public static readonly IReadOnlyDictionary<string, (double Min, double Max)> StrategyKeys = new Dictionary<string, (double, double)>
    {
        ["MinScore"] = (40, 95),
        ["KillzoneOnly"] = (0, 1),
        ["RequireH4"] = (0, 1),
        ["RequireSweep"] = (0, 1),
        ["NewsBefore"] = (0, 120),
        ["NewsAfter"] = (0, 120),
        ["LimitExpiryCandles"] = (2, 32),
        ["Tp1R"] = (0.5, 3),
        ["MaxRiskAtr"] = (1, 6),
    };

    public static double Read(SignalSettings s, string key) => key switch
    {
        "MinScore" => s.MinScore,
        "KillzoneOnly" => s.KillzoneOnly ? 1 : 0,
        "RequireH4" => s.RequireH4 ? 1 : 0,
        "RequireSweep" => s.RequireSweep ? 1 : 0,
        "NewsBefore" => s.NewsBlackoutBeforeMinutes,
        "NewsAfter" => s.NewsBlackoutAfterMinutes,
        "LimitExpiryCandles" => s.LimitExpiryCandles,
        "Tp1R" => s.Tp1R,
        "MaxRiskAtr" => s.MaxRiskAtr,
        _ => throw new ArgumentException("Unknown strategy setting " + key),
    };

    private static void Apply(SignalSettings s, string key, double v)
    {
        switch (key)
        {
            case "MinScore": s.MinScore = (int)v; break;
            case "KillzoneOnly": s.KillzoneOnly = v >= 0.5; break;
            case "RequireH4": s.RequireH4 = v >= 0.5; break;
            case "RequireSweep": s.RequireSweep = v >= 0.5; break;
            case "NewsBefore": s.NewsBlackoutBeforeMinutes = (int)v; break;
            case "NewsAfter": s.NewsBlackoutAfterMinutes = (int)v; break;
            case "LimitExpiryCandles": s.LimitExpiryCandles = (int)v; break;
            case "Tp1R": s.Tp1R = v; break;
            case "MaxRiskAtr": s.MaxRiskAtr = v; break;
        }
    }

    private static SignalSettings Copy(SignalSettings s) =>
        JsonSerializer.Deserialize<SignalSettings>(JsonSerializer.Serialize(s))!;

    /// <summary>The value from appsettings (before any Telegram change).</summary>
    public double StrategyDefault(string key) => Read(_defaults, key);

    /// <summary>Changes one strategy setting at once (the worker reads the same object). Error text (Dari) or null.</summary>
    public string? SetStrategy(string key, double value)
    {
        if (!StrategyKeys.TryGetValue(key, out var range)) return "این تنظیم وجود ندارد";
        if (double.IsNaN(value) || value < range.Min || value > range.Max) return $"باید بین {range.Min} و {range.Max} باشد";
        lock (_lock)
        {
            Apply(_signals, key, value);
            if (Read(_defaults, key) == value) _strategy.Remove(key); else _strategy[key] = value;
            if (key == "MinScore") _minScore = Read(_defaults, key) == value ? null : (int)value;
            Save();
        }
        return null;
    }

    /// <summary>All strategy settings back to appsettings.</summary>
    public void ResetStrategy()
    {
        lock (_lock)
        {
            foreach (var key in StrategyKeys.Keys) Apply(_signals, key, Read(_defaults, key));
            _strategy.Clear();
            _minScore = null;
            Save();
        }
    }

    // ---------------------------------------------------------------- crypto (one market at a time)

    public static readonly string[] CryptoChoices = ["BTC/USD", "ETH/USD"];

    /// <summary>The crypto market that sends signals (only one at a time), or null.</summary>
    public string? LiveCrypto { get { lock (_lock) return _liveMarkets.FirstOrDefault(m => CryptoChoices.Contains(m, StringComparer.OrdinalIgnoreCase)); } }

    /// <summary>Turns exactly one crypto market live (or none with null); gold and silver are not touched.</summary>
    public void SetCrypto(string? symbol)
    {
        lock (_lock)
        {
            _liveMarkets.RemoveAll(m => CryptoChoices.Contains(m, StringComparer.OrdinalIgnoreCase));
            if (symbol is not null && CryptoChoices.Contains(symbol, StringComparer.OrdinalIgnoreCase)) _liveMarkets.Add(symbol.ToUpperInvariant());
            Save();
        }
    }

    public void SetLive(string symbol, bool live)
    {
        lock (_lock)
        {
            _liveMarkets.RemoveAll(m => m.Equals(symbol, StringComparison.OrdinalIgnoreCase));
            // Only one crypto market at a time: turning one live turns the other off.
            if (live && CryptoChoices.Contains(symbol, StringComparer.OrdinalIgnoreCase))
                _liveMarkets.RemoveAll(m => CryptoChoices.Contains(m, StringComparer.OrdinalIgnoreCase));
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

    public Zone Current => _userZone.Value?.Zone ?? BotZone;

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
        var tz = Tz;
        var localMidnight = DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, tz).Date, DateTimeKind.Unspecified);
        return TimeZoneInfo.ConvertTimeToUtc(localMidnight, tz);
    }

    public DateTime ToLocal(DateTime utc)
    {
        return TimeZoneInfo.ConvertTimeFromUtc(utc, Tz);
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
            Strategy = _strategy,
            SalesReportWeek = _salesReportWeek,
            MonthlyPostMonth = _monthlyPostMonth,
            WeeklyOutlookDay = _weeklyOutlookDay,
            UpdateNoteVersion = _updateNoteVersion,
            SignalsPaused = _signalsPaused,
        }, Json));
    }
}
