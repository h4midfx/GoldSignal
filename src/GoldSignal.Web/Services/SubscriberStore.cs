using GoldSignal.Core;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace GoldSignal.Web.Services;

/// <summary>Something a user can buy: a number of signals, or unlimited signals for some days (VIP).</summary>
/// <summary>Phase 48: "tell me when gold reaches this price" (gold only, at most 3 per user, 30 days).</summary>
public sealed class PriceAlert
{
    public double Price { get; set; }
    /// <summary>true = alert when price goes up to it, false = when it falls to it.</summary>
    public bool Above { get; set; }
    public DateTime CreatedUtc { get; set; }

    /// <summary>Did this 15-minute candle reach the price?</summary>
    public bool HitBy(GoldSignal.Core.Candle c) => Above ? c.High >= Price : c.Low <= Price;
}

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

    /// <summary>Stars after a discount in percent (at least 1 Star).</summary>
    public int StarsWith(int discountPct) => discountPct <= 0 || Stars <= 0 ? Stars : Math.Max(1, (int)Math.Round(Stars * (100 - discountPct) / 100.0));
    /// <summary>USDT after a discount in percent, to the cent.</summary>
    public double UsdWith(int discountPct) => discountPct <= 0 ? CryptoUsd : Math.Round(CryptoUsd * (100 - discountPct) / 100.0, 2);
}

/// <summary>A code users type (/promo CODE) for free signals or VIP days.</summary>
public sealed class PromoCode
{
    public string Code { get; set; } = "";
    public int Signals { get; set; }
    public int Days { get; set; }
    /// <summary>How many users can use it (0 = no limit).</summary>
    public int MaxUses { get; set; }
    public int Uses { get; set; }
    public DateTime? ExpiresUtc { get; set; }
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
    /// <summary>TRC20 only: check the TX on the blockchain and approve a correct payment at once (else the admin decides).</summary>
    public bool CryptoAutoCheck { get; set; } = true;
    /// <summary>Who users contact for help with payments (shown in /paysupport), for example "@your_name".</summary>
    public string SupportContact { get; set; } = "";
    /// <summary>Free signals for a user when a friend they invited makes a first payment (0 = no reward).</summary>
    public int ReferralBonus { get; set; } = 3;
    /// <summary>Monthly invite race: the top inviters (by friends who bought) get these free signals on the 1st.</summary>
    public bool Leaderboard { get; set; } = true;
    public List<int> LeaderboardPrizes { get; set; } = [10, 5, 3];
    /// <summary>The last month (yyyy-MM) whose prizes were given, so each month is paid once.</summary>
    public string? LeaderboardPaidMonth { get; set; }
    /// <summary>
    /// When selling and a public channel is set: the channel gets only a short "new signal for members" post with a
    /// link to the bot, and the full levels once the trade is over. false = the channel gets every signal in full.
    /// </summary>
    public bool ChannelTeaser { get; set; } = true;
    /// <summary>Who may connect MT5 for auto trading (the admin always may): "off", "vip" (VIP and unlimited users) or "all".</summary>
    public string AutoTrade { get; set; } = "off";
    /// <summary>Give the signal back to users who paid for it when its limit order never fills (expired / cancelled).</summary>
    public bool RefundUntriggered { get; set; } = true;
    /// <summary>Phase 131: a signal paid from the balance counts only when it reaches TP1; otherwise it is given back.</summary>
    public bool PayOnlyOnTp { get; set; } = true;
    /// <summary>3 days after a user's signals run out, show what the bot did since (only when it made money).</summary>
    public bool WinBack { get; set; } = true;
    /// <summary>Phase 33: one-time discount (percent, 0 = off) for users about to leave, valid for <see cref="WinBackDiscountHours"/>.</summary>
    public int WinBackDiscountPct { get; set; } = 20;
    public int WinBackDiscountHours { get; set; } = 48;
    /// <summary>Phase 34: every Friday the week's best signal (chart + result) goes to the public channel.</summary>
    public bool WeeklyBest { get; set; } = true;
    /// <summary>Phase 35: the evening "Tagesabschluss" for users with access (each can turn it off).</summary>
    public bool DailyClose { get; set; } = true;
    /// <summary>Phase 51: the private members group (null = none), who may join ("vip" or "all" with signals left),
    /// whether signals are posted there too, and a public community chat link (https://t.me/…).</summary>
    public long? GroupChatId { get; set; }
    public string GroupTitle { get; set; } = "";
    public string GroupWho { get; set; } = "vip";
    public bool GroupSignals { get; set; } = true;
    public string CommunityLink { get; set; } = "";
    /// <summary>Phase 57: free VIP days for a friend who joins with an invite link (0 = off).</summary>
    public int InviteeVipDays { get; set; } = 7;
    /// <summary>Phase 58: the monthly results picture in the public channel (1st of the month).</summary>
    public bool MonthlyPicture { get; set; } = true;
    /// <summary>Phase 53: 7 short trading lessons, one a day after joining.</summary>
    public bool Lessons { get; set; } = true;
    /// <summary>Phase 65: questions a day to the 🧠 AI assistant (normal users / VIP).</summary>
    public int AiDailyFree { get; set; } = 3;
    public int AiDailyVip { get; set; } = 20;
    /// <summary>Phase 65: the AI's pre-news analysis note for members (silent, with a button).</summary>
    public bool AiNews { get; set; } = true;
    /// <summary>Phase 96: a thank-you gift (1 signal, or 1 VIP day) after 30, 100 and 365 days with the bot.</summary>
    public bool Loyalty { get; set; } = true;
    /// <summary>A short market summary every weekday morning for VIP members.</summary>
    public bool VipDaily { get; set; } = true;
    /// <summary>Most subscriber accounts connected at once (each costs a MetaApi fee).</summary>
    public int AutoTradeMaxAccounts { get; set; } = 20;
    /// <summary>Which built-in packages were already added to this file (so a deleted one is not added again).</summary>
    public int DefaultsVersion { get; set; }
    public List<PromoCode> Promos { get; set; } = [];
    public List<SalesPackage> Packages { get; set; } =
    [
        new() { Id = "s10", Title = "۱۰ سیگنال", Signals = 10, Stars = 250, CryptoUsd = 10 },
        new() { Id = "s30", Title = "۳۰ سیگنال", Signals = 30, Stars = 600, CryptoUsd = 25 },
        new() { Id = "vip30", Title = "VIP یک ماه (نامحدود)", Days = 30, Stars = 1500, CryptoUsd = 50 },
        Vip90,
    ];

    /// <summary>3 months of VIP for the price of about 2.4 months (20% off).</summary>
    public static SalesPackage Vip90 => new() { Id = "vip90", Title = "VIP سه ماه (۲۰٪ ارزان‌تر)", Days = 90, Stars = 3600, CryptoUsd = 120 };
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
    /// <summary>Phase 137: signals given back so far (not filled, or no TP1).</summary>
    public int SignalsRefunded { get; set; }
    /// <summary>Phase 144: the last update note version this member really received.</summary>
    public string? LastUpdateNote { get; set; }
    public int StarsPaid { get; set; }
    public double UsdPaid { get; set; }
    /// <summary>The last time the user got the "out of signals" message, so it is not repeated for every signal.</summary>
    public DateTime? LastNoCreditNoticeUtc { get; set; }
    /// <summary>"fa" (Dari) or "en" (English).</summary>
    public string Lang { get; set; } = "fa";
    /// <summary>The user's own account size in dollars, for a personal lot size on every signal (null = not set).</summary>
    public double? AccountSize { get; set; }
    /// <summary>Percent of the account the user risks per trade.</summary>
    public double RiskPercent { get; set; } = 1;
    /// <summary>The user who invited this one (from the invite link).</summary>
    public long? ReferredBy { get; set; }
    /// <summary>True once the inviter got the reward for this user's first payment.</summary>
    public bool ReferralRewarded { get; set; }
    /// <summary>When this (invited) user first paid: counts for their inviter in that month's race.</summary>
    public DateTime? ReferralPaidUtc { get; set; }
    public int Referrals { get; set; }
    public int ReferralSignalsEarned { get; set; }
    public List<string> UsedPromos { get; set; } = [];
    /// <summary>The VIP end time the "ends soon" reminder was sent for, and the one the "ended" message was sent for.</summary>
    public DateTime? VipSoonNoticeFor { get; set; }
    public DateTime? VipEndedNoticeFor { get; set; }
    /// <summary>When the balance last reached 0 (for the win-back message), and which run-out it was sent for.</summary>
    public DateTime? OutOfCreditsUtc { get; set; }
    public DateTime? WinBackSentFor { get; set; }
    /// <summary>Local date (yyyy-MM-dd) of the last VIP morning summary.</summary>
    public string? LastDailyFor { get; set; }
    /// <summary>The user's prop-firm challenge (null = off): caps the risk and says when to skip a signal.</summary>
    public PropRules? Prop { get; set; }
    /// <summary>Personal discount on all packages until <see cref="DiscountUntilUtc"/> (win-back), used once.</summary>
    public int DiscountPct { get; set; }
    public DateTime? DiscountUntilUtc { get; set; }
    public DateTime? LastDiscountUtc { get; set; }
    /// <summary>Local date (yyyy-MM-dd) of the last evening Tagesabschluss, and whether the user turned it off.</summary>
    public string? LastCloseFor { get; set; }
    public bool DailyCloseOff { get; set; }
    /// <summary>User settings (⚙️): no crypto signals, no VIP morning summary, no offers (win-back, discounts, invite race).</summary>
    public bool CryptoOff { get; set; }
    public bool MorningOff { get; set; }
    public bool PromosOff { get; set; }
    public List<PriceAlert> Alerts { get; set; } = [];
    /// <summary>When the user last got a members-group invite link (null = not in the group as far as the bot knows).</summary>
    public DateTime? GroupLinkUtc { get; set; }
    /// <summary>Secret key of the user's private web page (/me/{key}); null = not made yet.</summary>
    public string? WebKey { get; set; }
    /// <summary>Phase 52: the user's own time zone (an id from BotSettings.Zones); null = the bot's zone.</summary>
    public string? TimeZone { get; set; }
    /// <summary>Phase 53: how many of the daily lessons were sent, when the last one went, and whether the user stopped them.</summary>
    public int LessonsSent { get; set; }
    public DateTime? LastLessonUtc { get; set; }
    public bool LessonsOff { get; set; }
    /// <summary>Phase 54: the user's own trade journal: signal id → true "I took it", false "I skipped it".</summary>
    public Dictionary<long, bool> Journal { get; set; } = [];
    /// <summary>Phase 60: after 2 losses in one day no more signals that day (on unless the user turns it off).</summary>
    public bool LossStopOff { get; set; }
    /// <summary>Local date (yyyy-MM-dd) the "signal skipped: daily loss stop" note was sent for.</summary>
    public string? LossStopNoticeFor { get; set; }
    /// <summary>Phase 65: no "AI news analysis ready" notes.</summary>
    public bool AiNewsOff { get; set; }
    /// <summary>Phase 77: quiet hours in the user's own time (messages arrive without sound). Null = off.</summary>
    public int? QuietFrom { get; set; }
    public int? QuietTo { get; set; }
    /// <summary>Phase 78: no "close to TP1 / TP3" reminders.</summary>
    public bool ProgressOff { get; set; }
    /// <summary>Phase 79: no chart picture with new signals.</summary>
    public bool PhotoOff { get; set; }
    /// <summary>Phase 83: no Sunday "your week" report; the last week it was sent for.</summary>
    public bool WeeklyOff { get; set; }
    public string? LastWeeklyFor { get; set; }
    /// <summary>Phase 84: only signals with at least this score (0 = all).</summary>
    public int MinScore { get; set; }
    /// <summary>Phase 85: no new signals in the hour before and after big USD news.</summary>
    public bool NewsSkip { get; set; }
    /// <summary>Phase 86: at most this many new signals a day (0 = no limit).</summary>
    public int MaxPerDay { get; set; }
    /// <summary>Phase 102: "buy", "sell" or null (both).</summary>
    public string? OnlySide { get; set; }
    /// <summary>Phase 103: "market", "limit" or null (both).</summary>
    public string? OnlyOrder { get; set; }
    /// <summary>Phase 106: the last month ("yyyy-MM") the monthly report was sent for.</summary>
    public string? LastMonthlyFor { get; set; }
    /// <summary>Phase 110: a note 15 minutes before London opens (off unless the user turns it on).</summary>
    public bool SessionPing { get; set; }
    /// <summary>Phase 121: the member's own monthly target in R (0 = off).</summary>
    public int MonthlyGoalR { get; set; }
    /// <summary>Phase 126: "yyyy-MM" of the month the "goal reached" note was sent.</summary>
    public string? LastGoalFor { get; set; }
    public string? LastSessionPingFor { get; set; }
    /// <summary>Phase 96: the last loyalty milestone (days) the user was thanked for.</summary>
    public int LoyaltyDays { get; set; }

    public bool IsVip(DateTime nowUtc) => Unlimited || VipUntilUtc > nowUtc;
    /// <summary>The discount in percent that applies right now (0 = none).</summary>
    public int DiscountNow(DateTime nowUtc) => DiscountPct > 0 && DiscountUntilUtc > nowUtc ? DiscountPct : 0;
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
        if (_data.Sales.DefaultsVersion < 2)
        {
            // Files from before the 3-month package: add it once.
            if (_data.Sales.Packages.All(p => p.Id != "vip90")) _data.Sales.Packages.Add(SalesSettings.Vip90);
            _data.Sales.DefaultsVersion = 2;
        }
    }

    public SalesSettings Sales { get { lock (_lock) return Clone(_data.Sales); } }

    public string? UpdateSales(SalesSettings s)
    {
        if (s.TrialSignals is < 0 or > 1000) return "Trial must be 0–1000";
        if (s.Packages.Any(p => string.IsNullOrWhiteSpace(p.Id) || p.Stars < 0 || p.CryptoUsd < 0 || p.Signals < 0 || p.Days < 0 || (p.Signals == 0 && p.Days == 0)))
            return "Every package needs an id and some signals or days";
        if (s.Packages.Select(p => p.Id).Distinct().Count() != s.Packages.Count) return "Package ids must be different";
        if (s.ReferralBonus is < 0 or > 1000) return "Referral bonus must be 0–1000";
        if (s.Promos.Any(p => string.IsNullOrWhiteSpace(p.Code) || p.Code.Contains(' ') || (p.Signals <= 0 && p.Days <= 0) || p.MaxUses < 0))
            return "Every promo code needs a code without spaces and some signals or days";
        if (s.Promos.Select(p => p.Code.ToUpperInvariant()).Distinct().Count() != s.Promos.Count) return "Promo codes must be different";
        lock (_lock)
        {
            s.DefaultsVersion = Math.Max(s.DefaultsVersion, _data.Sales.DefaultsVersion);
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

    /// <summary>Gives one signal back to each of these users (an untriggered signal). Returns the ones that got it.</summary>
    public List<long> RefundCredits(IEnumerable<long> chatIds)
    {
        lock (_lock)
        {
            var done = new List<long>();
            foreach (var id in chatIds.Distinct())
                if (_data.Subscribers.FirstOrDefault(x => x.ChatId == id) is { } s)
                {
                    s.Credits++;
                    s.SignalsRefunded++;
                    done.Add(id);
                }
            if (done.Count > 0) Save();
            return done;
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

    /// <summary>
    /// Uses a promo code for a user: checks it exists, is not expired or used up, and was not used by this user before.
    /// Returns (error, code) — error is null on success, and the code's signals/days were added.
    /// </summary>
    public (string? Error, PromoCode? Promo) UsePromo(long chatId, string code, DateTime nowUtc)
    {
        lock (_lock)
        {
            var user = _data.Subscribers.FirstOrDefault(x => x.ChatId == chatId);
            var promo = _data.Sales.Promos.FirstOrDefault(p => string.Equals(p.Code, code.Trim(), StringComparison.OrdinalIgnoreCase));
            if (user is null || promo is null) return ("NOT_FOUND", null);
            if (promo.ExpiresUtc < nowUtc) return ("EXPIRED", null);
            if (promo.MaxUses > 0 && promo.Uses >= promo.MaxUses) return ("USED_UP", null);
            if (user.UsedPromos.Contains(promo.Code, StringComparer.OrdinalIgnoreCase)) return ("ALREADY", null);
            promo.Uses++;
            user.UsedPromos.Add(promo.Code);
            Apply(user, promo.Signals, promo.Days, nowUtc);
            Save();
            return (null, Clone(promo));
        }
    }

    /// <summary>
    /// After a user's first real payment: gives the inviter the referral bonus, once. Returns the inviter (copy)
    /// and the bonus, or null when there is nothing to give.
    /// </summary>
    public (Subscriber Inviter, int Bonus)? RewardReferral(long buyerChatId)
    {
        lock (_lock)
        {
            var buyer = _data.Subscribers.FirstOrDefault(x => x.ChatId == buyerChatId);
            if (buyer?.ReferredBy is not { } inviterId || buyer.ReferralRewarded) return null;
            var inviter = _data.Subscribers.FirstOrDefault(x => x.ChatId == inviterId);
            var bonus = _data.Sales.ReferralBonus;
            buyer.ReferralRewarded = true;
            buyer.ReferralPaidUtc = DateTime.UtcNow;
            if (inviter is null || bonus <= 0) { Save(); return null; }
            inviter.Credits += bonus;
            inviter.ReferralSignalsEarned += bonus;
            Save();
            return (Clone(inviter), bonus);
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
