namespace GoldSignal.Core;

/// <summary>A trader's prop-firm challenge: daily loss and max loss limits in % of the starting balance.</summary>
public sealed class PropRules
{
    public string Firm { get; set; } = "FTMO";
    public double DailyLossPct { get; set; } = 5;
    public double MaxLossPct { get; set; } = 10;
    /// <summary>When this challenge started (only signals after it count for the max loss).</summary>
    public DateTime StartUtc { get; set; }
}

/// <summary>The verdict for one new signal under the prop rules.</summary>
public sealed record PropCheck(bool Ok, double RiskPct, double TodayPct, double TotalPct, string? Reason);

/// <summary>
/// Keeps a prop challenge alive: lowers the risk per trade so a bad day cannot break the daily limit, and says
/// "skip this signal" when its loss, on top of today's and the challenge's losses, would come within 20% of a limit.
/// Most firms (FTMO, FundedNext, The5%ers) count the day from midnight Central European time.
/// </summary>
public static class PropGuard
{
    /// <summary>Only this part of a limit is used, so spread, slippage and swaps never break it.</summary>
    public const double Safety = 0.8;

    /// <summary>Well-known 2-step challenges (daily %, max %). Rules change: users should check their firm's page.</summary>
    public static readonly IReadOnlyDictionary<string, (double Daily, double Max)> Presets = new Dictionary<string, (double, double)>
    {
        ["FTMO"] = (5, 10),
        ["FundedNext"] = (5, 10),
        ["The5ers"] = (5, 10),
    };

    public static PropRules Preset(string firm, DateTime nowUtc) =>
        Presets.TryGetValue(firm, out var p)
            ? new PropRules { Firm = firm, DailyLossPct = p.Daily, MaxLossPct = p.Max, StartUtc = nowUtc }
            : throw new ArgumentException("Unknown firm", nameof(firm));

    /// <summary>Risk per trade under the rules: never more than a quarter of the daily limit, and at most 1%.</summary>
    public static double SafeRisk(PropRules p, double wantedPct) => Math.Round(Math.Min(wantedPct, Math.Min(1.0, p.DailyLossPct / 4)), 2);

    /// <summary>The prop day (midnight to midnight, Central European time) that this moment belongs to.</summary>
    public static DateTime PropDay(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(utc, Cet).Date;

    private static readonly TimeZoneInfo Cet = FindCet();

    private static TimeZoneInfo FindCet()
    {
        foreach (var id in new[] { "Europe/Prague", "Central European Standard Time" })
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { }
        return TimeZoneInfo.Utc;
    }

    /// <summary>
    /// Check for a user who follows the signals by hand: their losses are estimated from the signals they received
    /// (result R × their risk %). Open signals count as a full loss, because they still could be.
    /// </summary>
    public static PropCheck Check(PropRules p, double wantedRiskPct, IEnumerable<Signal> received, DateTime nowUtc)
    {
        var risk = SafeRisk(p, wantedRiskPct);
        var today = PropDay(nowUtc);
        var mine = received.Where(s => !s.IsDemo && s.CreatedUtc >= p.StartUtc).ToList();
        double Pct(Signal s) => (s.MyResultR ?? s.ResultR ?? 0) * risk;
        var closed = mine.Where(s => s.Status == SignalStatus.Closed && s.ClosedUtc is not null).ToList();
        var todayPct = closed.Where(s => PropDay(s.ClosedUtc!.Value) == today).Sum(Pct);
        var totalPct = closed.Sum(Pct);
        var openRisk = mine.Count(s => s.IsOpen) * risk;
        return Verdict(p, risk, todayPct, totalPct, openRisk);
    }

    /// <summary>
    /// Check with real money (auto trade): the balance the challenge started with, the balance at the start of
    /// today, the equity now, and the money the new trade risks.
    /// </summary>
    public static PropCheck CheckMoney(PropRules p, double initialBalance, double dayStartBalance, double equity, double riskMoney)
    {
        if (initialBalance <= 0) return new PropCheck(true, 0, 0, 0, null);
        var todayPct = (equity - dayStartBalance) / initialBalance * 100;
        var totalPct = (equity - initialBalance) / initialBalance * 100;
        return Verdict(p, riskMoney / initialBalance * 100, todayPct, totalPct, 0);
    }

    private static PropCheck Verdict(PropRules p, double risk, double todayPct, double totalPct, double openRisk)
    {
        string? reason = null;
        if (-Math.Min(0, totalPct) + openRisk + risk > p.MaxLossPct * Safety) reason = "MAX";
        else if (-Math.Min(0, todayPct) + openRisk + risk > p.DailyLossPct * Safety) reason = "DAILY";
        return new PropCheck(reason is null, risk, Math.Round(todayPct, 2), Math.Round(totalPct, 2), reason);
    }
}
