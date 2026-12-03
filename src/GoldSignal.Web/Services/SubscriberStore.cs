using System.Text.Json;
using Microsoft.Extensions.Options;

namespace GoldSignal.Web.Services;

/// <summary>Something a user can buy: a number of signals, or unlimited signals for some days (VIP).</summary>
public sealed class SalesPackage
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>Signals added to the balance (0 for a VIP package).</summary>
    public int Signals { get; set; }
    /// <summary>Days of unlimited signals (0 for a signal package).</summary>
    public int Days { get; set; }
    /// <summary>Price in Telegram Stars (0 = not sold for Stars).</summary>
    public int Stars { get; set; }
    /// <summary>Price in USDT for crypto (0 = not sold for crypto).</summary>
    public double CryptoUsd { get; set; }
}

/// <summary>Sales settings the admin can change in Telegram (/sales) or on the web page.</summary>
public sealed class SalesSettings
{
    /// <summary>false = everyone who starts the bot gets signals free (no selling).</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Free test signals for every new user.</summary>
    public int TrialSignals { get; set; } = 5;
    /// <summary>USDT wallet address for crypto payments. Empty = no crypto option.</summary>
    public string CryptoWallet { get; set; } = "";
    public string CryptoNetwork { get; set; } = "USDT TRC20 (Tron)";
    /// <summary>Who users contact for help with payments (shown in /paysupport), for example "@your_name".</summary>
    public string SupportContact { get; set; } = "";
    public List<SalesPackage> Packages { get; set; } =
    [
        new() { Id = "s10", Title = "۱۰ سیگنال", Signals = 10, Stars = 250, CryptoUsd = 10 },
        new() { Id = "s30", Title = "۳۰ سیگنال", Signals = 30, Stars = 600, CryptoUsd = 25 },
        new() { Id = "vip30", Title = "VIP یک ماه (نامحدود)", Days = 30, Stars = 1500, CryptoUsd = 50 },
    ];
}

public sealed class Subscriber
{
    public long ChatId { get; set; }
    public string Name { get; set; } = "";
    public string? Username { get; set; }
    public DateTime JoinedUtc { get; set; }
    public DateTime? LastSeenUtc { get; set; }
    /// <summary>Signals left to receive.</summary>
    public int Credits { get; set; }
    /// <summary>Unlimited signals until this time (VIP).</summary>
    public DateTime? VipUntilUtc { get; set; }
    /// <summary>Unlimited forever (given free by the admin).</summary>
    public bool Unlimited { get; set; }
    /// <summary>Blocked by the admin: gets nothing.</summary>
    public bool Blocked { get; set; }
    /// <summary>The user blocked the bot (Telegram refused to deliver).</summary>
    public bool Gone { get; set; }
    public int SignalsReceived { get; set; }
    public int StarsPaid { get; set; }
    public double UsdPaid { get; set; }
    /// <summary>The last time the user got the "out of signals" message, so it is not repeated for every signal.</summary>
    public DateTime? LastNoCreditNoticeUtc { get; set; }

    public bool IsVip(DateTime nowUtc) => Unlimited || VipUntilUtc > nowUtc;
    public bool HasAccess(DateTime nowUtc) => !Blocked && (IsVip(nowUtc) || Credits > 0);
    public string Display => Username is { Length: > 0 } u ? "@" + u : Name.Length > 0 ? Name : ChatId.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

public sealed class Payment
{
    public string Id { get; set; } = "";
    public long ChatId { get; set; }
    /// <summary>"stars", "crypto" or "gift" (free from the admin).</summary>
    public string Method { get; set; } = "";
    public string PackageId { get; set; } = "";
    public int Stars { get; set; }
    public double Usd { get; set; }
    /// <summary>Crypto: the transaction ID the user sent. Stars: Telegram's payment charge ID (needed for refunds).</summary>
    public string? Reference { get; set; }
    /// <summary>"waiting_tx" (crypto, no TX yet), "pending" (admin must check), "paid", "rejected", "refunded".</summary>
    public string Status { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public string? Note { get; set; }
}

/// <summary>
/// Users of the public bot, their signal balance, and payments. Kept in data/subscribers.json
/// (copied in the daily backup). All methods are thread-safe.
/// </summary>
public sealed class SubscriberStore
{
    private sealed class Saved
    {
        public SalesSettings Sales { get; set; } = new();
        public List<Subscriber> Subscribers { get; set; } = [];
        public List<Payment> Payments { get; set; } = [];
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly object _lock = new();
    private readonly string _path;
    private readonly Saved _data;

    public SubscriberStore(IOptions<AppOptions> options) : this(Path.Combine(options.Value.DataFolder, "subscribers.json")) { }

    public SubscriberStore(string path)
    {
        _path = path;
        _data = File.Exists(path) ? JsonSerializer.Deserialize<Saved>(File.ReadAllText(path), Json) ?? new() : new();
    }

    public SalesSettings Sales { get { lock (_lock) return Clone(_data.Sales); } }

    public string? UpdateSales(SalesSettings s)
    {
        if (s.TrialSignals is < 0 or > 1000) return "Trial must be 0–1000";
        if (s.Packages.Any(p => string.IsNullOrWhiteSpace(p.Id) || p.Stars < 0 || p.CryptoUsd < 0 || p.Signals < 0 || p.Days < 0 || (p.Signals == 0 && p.Days == 0)))
            return "Every package needs an id and some signals or days";
        if (s.Packages.Select(p => p.Id).Distinct().Count() != s.Packages.Count) return "Package ids must be different";
        lock (_lock)
        {
            _data.Sales = Clone(s);
            Save();
        }
        return null;
    }

    /// <summary>Changes the subscriber with this chat ID inside the lock and saves. Returns a copy, or null if unknown.</summary>
    public Subscriber? Change(long chatId, Action<Subscriber> change)
    {
        lock (_lock)
        {
            var s = _data.Subscribers.FirstOrDefault(x => x.ChatId == chatId);
            if (s is null) return null;
            change(s);
            Save();
            return Clone(s);
        }
    }

    /// <summary>Adds a new user with the free trial, or updates name and last-seen of a known one. Returns (copy, isNew).</summary>
    public (Subscriber Sub, bool IsNew) Register(long chatId, string name, string? username, DateTime nowUtc)
    {
        lock (_lock)
        {
            var s = _data.Subscribers.FirstOrDefault(x => x.ChatId == chatId);
            var isNew = s is null;
            if (s is null)
            {
                s = new Subscriber { ChatId = chatId, JoinedUtc = nowUtc, Credits = _data.Sales.TrialSignals };
                _data.Subscribers.Add(s);
            }
            s.Name = name;
            s.Username = username;
            s.LastSeenUtc = nowUtc;
            s.Gone = false;
            Save();
            return (Clone(s), isNew);
        }
    }

    public Subscriber? Get(long chatId)
    {
        lock (_lock) return _data.Subscribers.FirstOrDefault(x => x.ChatId == chatId) is { } s ? Clone(s) : null;
    }

    /// <summary>Finds a user by chat ID, @username or name.</summary>
    public Subscriber? Find(string who)
    {
        who = who.Trim().TrimStart('@');
        lock (_lock)
        {
            var s = long.TryParse(who, out var id)
                ? _data.Subscribers.FirstOrDefault(x => x.ChatId == id)
                : _data.Subscribers.FirstOrDefault(x => string.Equals(x.Username, who, StringComparison.OrdinalIgnoreCase))
                  ?? _data.Subscribers.FirstOrDefault(x => string.Equals(x.Name, who, StringComparison.OrdinalIgnoreCase));
            return s is null ? null : Clone(s);
        }
    }

    public List<Subscriber> All()
    {
        lock (_lock) return _data.Subscribers.Select(Clone).ToList();
    }

    public List<Payment> Payments()
    {
        lock (_lock) return _data.Payments.Select(Clone).ToList();
    }

    public Payment AddPayment(Payment p)
    {
        lock (_lock)
        {
            if (string.IsNullOrEmpty(p.Id)) p.Id = Guid.NewGuid().ToString("N")[..8];
            _data.Payments.Add(Clone(p));
            Save();
            return p;
        }
    }

    public Payment? ChangePayment(string id, Action<Payment> change)
    {
        lock (_lock)
        {
            var p = _data.Payments.FirstOrDefault(x => x.Id == id);
            if (p is null) return null;
            change(p);
            Save();
            return Clone(p);
        }
    }

    /// <summary>Adds what a package gives (signals or VIP days) to a user.</summary>
    public static void Apply(Subscriber s, int signals, int days, DateTime nowUtc)
    {
        s.Credits += signals;
        if (days > 0) s.VipUntilUtc = (s.VipUntilUtc > nowUtc ? s.VipUntilUtc.Value : nowUtc).AddDays(days);
    }

    // Called inside _lock.
    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_data, Json));
        File.Move(tmp, _path, overwrite: true);
    }

    private static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Json), Json)!;
}
