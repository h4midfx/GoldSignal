namespace GoldSignal.Core;

/// <summary>Prop account rules. Limits are a percent of the starting balance, as most prop firms count them.</summary>
public sealed class RiskSettings
{
    /// <summary>Starting account size in dollars.</summary>
    public double Balance { get; set; } = 10000;
    public double RiskPercent { get; set; } = 0.5;
    public double DailyLossPercent { get; set; } = 5;
    public double MaxDrawdownPercent { get; set; } = 10;
    /// <summary>After this many losses in a row in one day, no more signals that day.</summary>
    public int MaxLossesInRow { get; set; } = 2;
    /// <summary>Ounces in one lot (100 at most brokers).</summary>
    public double ContractSize { get; set; } = 100;
}

public sealed record RiskStatus(
    double Equity,
    double TodayPnl,
    double TotalPnl,
    double OpenRisk,
    double DailyLimit,
    double DailyUsed,
    double DrawdownLimit,
    double DrawdownUsed,
    int LossesInRowToday,
    double NextRiskMoney,
    bool CanTrade,
    string? BlockReason,
    bool DailyWarning);

public static class RiskRules
{
    /// <summary>Signals that count for the account: real (not demo) and not marked as skipped.</summary>
    public static bool Counts(Signal s) => !s.IsDemo && s.Taken != false;

    /// <summary>Profit or loss in dollars of a closed signal.</summary>
    public static double PnlMoney(Signal s) =>
        s.TradeR is { } r && s.RiskMoney is { } m && Counts(s) ? Math.Round(r * m, 2) : 0;

    /// <summary>
    /// Checks the account against the prop rules. A new trade is only allowed if, even when it and every
    /// open trade hit their stop loss, the daily loss and max drawdown limits still hold.
    /// </summary>
    public static RiskStatus Evaluate(IEnumerable<Signal> signals, RiskSettings rs, DateTime dayStartUtc)
    {
        var counted = signals.Where(Counts).ToList();
        // Your own close (if you told the bot) counts before the bot's result.
        var closed = counted.Where(s => s.IsDoneForTrader).ToList();
        var todayClosed = closed.Where(s => s.TradeClosedUtc >= dayStartUtc).OrderByDescending(s => s.TradeClosedUtc).ToList();

        var totalPnl = Math.Round(closed.Sum(PnlMoney), 2);
        var todayPnl = Math.Round(todayClosed.Sum(PnlMoney), 2);
        // Only trades that can still lose: after TP1 the stop is at entry or better.
        var openRisk = counted.Where(s => s.Status == SignalStatus.Active && s.TpHit == 0 && s.MyResultR is null).Sum(s => s.RiskMoney ?? 0);

        var equity = rs.Balance + totalPnl;
        var nextRisk = Math.Round(Math.Max(0, equity) * rs.RiskPercent / 100, 2);
        var dailyLimit = rs.Balance * rs.DailyLossPercent / 100;
        var dailyUsed = Math.Max(0, -todayPnl) + openRisk;
        var ddLimit = rs.Balance * rs.MaxDrawdownPercent / 100;
        var ddUsed = Math.Max(0, -totalPnl) + openRisk;

        var streak = 0;
        foreach (var s in todayClosed)
        {
            if (s.TradeR < 0) streak++;
            else break;
        }

        string? block = null;
        if (streak >= rs.MaxLossesInRow) block = "LOSS_STREAK";
        else if (dailyUsed + nextRisk > dailyLimit + 0.005) block = "DAILY_LIMIT";
        else if (ddUsed + nextRisk > ddLimit + 0.005) block = "MAX_DRAWDOWN";

        return new RiskStatus(
            Math.Round(equity, 2), todayPnl, totalPnl, Math.Round(openRisk, 2),
            Math.Round(dailyLimit, 2), Math.Round(dailyUsed, 2), Math.Round(ddLimit, 2), Math.Round(ddUsed, 2),
            streak, nextRisk, block is null, block, dailyUsed >= dailyLimit * 0.7);
    }

    /// <summary>Lots so that hitting the stop loses <paramref name="riskMoney"/>, rounded down to 0.01.</summary>
    public static double Lots(double riskMoney, double entry, double stopLoss, double contractSize)
    {
        var distance = Math.Abs(entry - stopLoss);
        if (distance <= 0 || contractSize <= 0) return 0;
        return Math.Floor(riskMoney / (distance * contractSize) * 100) / 100;
    }

    /// <summary>Phase 161: the risk steps shown under a signal.</summary>
    public static readonly double[] LadderPercents = [0.25, 0.5, 1, 1.5, 2];

    /// <summary>Phase 161: lots and money at risk for each risk percent of <paramref name="equity"/>.</summary>
    public static IReadOnlyList<(double Percent, double Lots, double Money)> LotLadder(
        double equity, double entry, double stopLoss, double contractSize, IEnumerable<double>? percents = null) =>
        (percents ?? LadderPercents)
            .Select(p => (p, Money: Math.Round(equity * p / 100, 2)))
            .Select(x => (x.p, Lots(x.Money, entry, stopLoss, contractSize), x.Money))
            .Where(x => x.Item2 > 0)
            .ToList();
}

