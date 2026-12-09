namespace GoldSignal.Core;

public enum Side { Buy, Sell }
public enum OrderType { Market, Limit }
public enum SignalStatus { Pending, Active, Closed, Expired, Cancelled }

public sealed class Signal
{
    public long Id { get; set; }
    /// <summary>Market, as the price provider names it ("XAU/USD" gold, "XAG/USD" silver). Old signals are gold.</summary>
    public string Symbol { get; set; } = "XAU/USD";
    /// <summary>Decimals to show prices with: 3 for silver, 2 for gold.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int PriceDigits => Symbol.StartsWith("XAG", StringComparison.OrdinalIgnoreCase) ? 3 : 2;
    /// <summary>Identifies the setup (side + time of the structure break) so it is never sent twice.</summary>
    public string SetupKey { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    /// <summary>Open time of the last candle the signal has seen. Tracking starts after it.</summary>
    public DateTime LastCandleUtc { get; set; }
    public Side Side { get; set; }
    public OrderType OrderType { get; set; }
    public double Entry { get; set; }
    public double StopLoss { get; set; }
    public double Tp1 { get; set; }
    public double Tp2 { get; set; }
    public double Tp3 { get; set; }
    public double ZoneTop { get; set; }
    public double ZoneBottom { get; set; }
    public int Score { get; set; }
    public List<string> Reasons { get; set; } = [];
    public DateTime? ExpiresUtc { get; set; }
    public bool IsDemo { get; set; }

    public SignalStatus Status { get; set; }
    /// <summary>How many take-profit levels were reached (0–3).</summary>
    public int TpHit { get; set; }
    /// <summary>Stop in use now: moves to entry after TP1 and to TP1 after TP2.</summary>
    public double CurrentStop { get; set; }
    public DateTime? FilledUtc { get; set; }
    public DateTime? ClosedUtc { get; set; }
    public string? CloseReason { get; set; }
    /// <summary>Result in R (1R = the distance from entry to the first stop loss).</summary>
    public double? ResultR { get; set; }

    /// <summary>Journal: true = the trader took it, false = skipped, null = not answered (counted as taken).</summary>
    public bool? Taken { get; set; }
    /// <summary>Phase 71: the "almost at TP1" and "trail the stop toward TP3" notes were sent.</summary>
    public bool NearTp1Noted { get; set; }
    public bool NearTp3Noted { get; set; }
    /// <summary>Phase 101: "price is close to the limit entry" was sent.</summary>
    public bool NearEntryNoted { get; set; }
    /// <summary>Phase 81: members' 👍 (true) / 👎 (false) after the signal closed.</summary>
    public Dictionary<long, bool> Ratings { get; set; } = [];
    /// <summary>Money at risk if the stop loss is hit, from the risk settings when the signal was made.</summary>
    public double? RiskMoney { get; set; }
    /// <summary>Suggested position size in lots for <see cref="RiskMoney"/>.</summary>
    public double? Lots { get; set; }
    /// <summary>Phase 161: account size when the signal was made, for the lot / risk table.</summary>
    public double? Equity { get; set; }
    /// <summary>Phase 161: units in one lot for this market (100 oz gold, 1 BTC ...).</summary>
    public double? ContractSize { get; set; }

    /// <summary>Price at which the trader closed the trade themself (their broker's price), if they told the bot.</summary>
    public double? MyClosePrice { get; set; }
    public DateTime? MyClosedUtc { get; set; }
    /// <summary>
    /// The trader's own result in R: parts already closed at the TPs the bot saw hit, the rest at <see cref="MyClosePrice"/>.
    /// <see cref="ResultR"/> stays the bot's result, so the strategy can still be compared with the backtest.
    /// </summary>
    public double? MyResultR { get; set; }

    /// <summary>Telegram chat IDs of the subscribers who received this signal (they also get its TP/SL updates).</summary>
    public List<long> SentTo { get; set; } = [];

    /// <summary>Subscribers who paid one signal from their balance for this one (VIP and free users are not here).</summary>
    public List<long> PaidBy { get; set; } = [];

    /// <summary>The paid signals were given back because the limit order never filled.</summary>
    public bool CreditsRefunded { get; set; }

    /// <summary>Should the paid signals go back? Only when it expired or was cancelled before the entry was ever filled.</summary>
    public bool RefundDue => !CreditsRefunded && PaidBy.Count > 0 && FilledUtc is null &&
                             Status is SignalStatus.Expired or SignalStatus.Cancelled;

    /// <summary>Phase 131: it filled but ended (SL, breakeven, cancel) without reaching TP1: the paid signals go back.</summary>
    public bool NoTpRefundDue => !CreditsRefunded && PaidBy.Count > 0 && FilledUtc is not null && TpHit == 0 &&
                                 Status is SignalStatus.Closed or SignalStatus.Cancelled or SignalStatus.Expired;

    public bool IsOpen => Status is SignalStatus.Pending or SignalStatus.Active;

    /// <summary>The result that counts for the trader's money: their own close if given, else the bot's.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double? TradeR => MyResultR ?? (Status == SignalStatus.Closed ? ResultR : null);

    /// <summary>True when the trade is over for the trader: closed by them, or closed by the bot.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsDoneForTrader => MyResultR is not null || (Status == SignalStatus.Closed && ResultR is not null);

    /// <summary>When the trade ended for the trader.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime? TradeClosedUtc => MyClosedUtc ?? ClosedUtc;
}

public sealed class SignalSettings
{
    /// <summary>Signals scoring below this (0–100) are not sent.</summary>
    public int MinScore { get; set; } = 70;
    /// <summary>Phase 163: open signals allowed at once per market (backtest: 2 gave ~25% more trades, same quality).</summary>
    public int MaxOpenPerMarket { get; set; } = 1;
    /// <summary>The M15 structure break must be at most this many candles old.</summary>
    public int MaxBreakAgeCandles { get; set; } = 12;
    /// <summary>A limit order not filled after this many M15 candles is cancelled.</summary>
    public int LimitExpiryCandles { get; set; } = 8;
    public double MaxRiskAtr { get; set; } = 3.0;
    public double MinRiskAtr { get; set; } = 0.6;
    public double SlBufferAtr { get; set; } = 0.15;
    /// <summary>A limit is skipped when price is already more than this many R away from the entry.</summary>
    public double MaxDistanceR { get; set; } = 3.0;
    public int SwingStrength { get; set; } = 3;
    /// <summary>Only take setups where liquidity was swept before the move.</summary>
    public bool RequireSweep { get; set; }
    /// <summary>Only send signals during the London and New York killzones.</summary>
    public bool KillzoneOnly { get; set; } = true;
    /// <summary>
    /// Phase 163: New York hours (0-23) with no new signals, e.g. [17, 18] around the daily reopen where
    /// spreads are wide. Used mainly when <see cref="KillzoneOnly"/> is off.
    /// </summary>
    public int[] SkipHoursNy { get; set; } = [];
    /// <summary>First take profit, in R.</summary>
    public double Tp1R { get; set; } = 1.0;
    /// <summary>Only take buys when H4 is bullish (sells when bearish), not just "not against".</summary>
    public bool RequireH4 { get; set; }
    /// <summary>Limit entry in the FVG: "Mid" (middle) or "Edge" (near side, fills more often, wider stop).</summary>
    public string EntryMode { get; set; } = "Edge"; // Phase 165: "Market" = enter at once (live uses it: ~2x trades, more R in backtest)
    /// <summary>Backtest only: spread + commission in dollars per ounce, paid once per filled trade.</summary>
    public double CostPerTrade { get; set; } = 0.35;
    /// <summary>
    /// true: classic SMC structure (CHoCH only when the protected low/high breaks).
    /// false: every confirmed swing counts (noisier).
    /// </summary>
    public bool ProtectedStructure { get; set; } = true;
    public int NewsBlackoutBeforeMinutes { get; set; } = 30;
    public int NewsBlackoutAfterMinutes { get; set; } = 30;
}

public sealed record NewsEvent(DateTime TimeUtc, string Currency, string Title, string Impact, string? Forecast, string? Previous);

public static class NewsFilter
{
    public static bool IsHighImpactUsd(NewsEvent e) => e.Currency == "USD" && e.Impact == "High";

    /// <summary>The high-impact USD event that blocks trading right now, if any.</summary>
    public static NewsEvent? ActiveBlackout(IEnumerable<NewsEvent> events, DateTime nowUtc, int beforeMinutes, int afterMinutes) =>
        events.Where(IsHighImpactUsd)
              .Where(e => nowUtc >= e.TimeUtc.AddMinutes(-beforeMinutes) && nowUtc <= e.TimeUtc.AddMinutes(afterMinutes))
              .OrderBy(e => e.TimeUtc)
              .FirstOrDefault();
}
