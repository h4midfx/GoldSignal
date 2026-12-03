using System.Globalization;
using System.Text;

namespace GoldSignal.Core;

public sealed record GroupStat(string Key, int Trades, int Wins, int Losses, double TotalR, double AverageR, double WinRate);

public sealed record AnalyticsResult(
    int Trades,
    IReadOnlyList<GroupStat> BySession,
    IReadOnlyList<GroupStat> BySide,
    IReadOnlyList<GroupStat> ByScore,
    IReadOnlyList<GroupStat> ByWeekday,
    IReadOnlyList<GroupStat> ByOrderType,
    int MyTrades,
    double MyTotalR,
    int ComparedTrades,
    double MyMinusBotR);

/// <summary>
/// Breaks the bot's closed signals down by session, side, score, weekday and order type, so you can see where the
/// strategy makes or loses money. Also compares your own closes with the bot's result for the same signals.
/// </summary>
public static class Analytics
{
    private static readonly TimeZoneInfo NewYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

    /// <summary>"london" (02–05 New York), "newyork" (07–10 New York) or "other".</summary>
    public static string Session(DateTime utc)
    {
        var h = TimeZoneInfo.ConvertTimeFromUtc(utc, NewYork).Hour;
        return h is >= 2 and < 5 ? "london" : h is >= 7 and < 10 ? "newyork" : "other";
    }

    public static string ScoreBucket(int score) => score >= 90 ? "90+" : score >= 80 ? "80-89" : score >= 70 ? "70-79" : "<70";

    public static AnalyticsResult Build(IEnumerable<Signal> signals)
    {
        var real = signals.Where(s => !s.IsDemo).ToList();
        var closed = real.Where(s => s.Status == SignalStatus.Closed && s.ResultR is not null).ToList();

        List<GroupStat> By(Func<Signal, string> key, IEnumerable<string>? order = null)
        {
            var groups = closed.GroupBy(key).ToDictionary(g => g.Key, g => g.ToList());
            var keys = order?.Where(groups.ContainsKey).ToList() ?? groups.Keys.OrderBy(k => k).ToList();
            return keys.Select(k => Stat(k, groups[k].Select(s => s.ResultR!.Value).ToList())).ToList();
        }

        var mine = real.Where(s => RiskRules.Counts(s) && s.IsDoneForTrader).ToList();
        var compared = real.Where(s => s.MyResultR is not null && s.Status == SignalStatus.Closed && s.ResultR is not null).ToList();
        return new AnalyticsResult(
            closed.Count,
            By(s => Session(s.CreatedUtc), ["london", "newyork", "other"]),
            By(s => s.Side.ToString(), ["Buy", "Sell"]),
            By(s => ScoreBucket(s.Score), ["90+", "80-89", "70-79", "<70"]),
            By(s => s.CreatedUtc.DayOfWeek.ToString(), ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Sunday"]),
            By(s => s.OrderType.ToString(), ["Market", "Limit"]),
            mine.Count,
            Math.Round(mine.Sum(s => s.TradeR ?? 0), 2),
            compared.Count,
            Math.Round(compared.Sum(s => s.MyResultR!.Value - s.ResultR!.Value), 2));
    }

    private static GroupStat Stat(string key, List<double> r)
    {
        var wins = r.Count(x => x > 0);
        return new GroupStat(key, r.Count, wins, r.Count(x => x < 0), Math.Round(r.Sum(), 2),
            r.Count > 0 ? Math.Round(r.Average(), 2) : 0, r.Count > 0 ? Math.Round(100.0 * wins / r.Count, 1) : 0);
    }

    /// <summary>All signals as CSV (opens in Excel / Google Sheets). Times are UTC.</summary>
    public static string Csv(IEnumerable<Signal> signals)
    {
        var sb = new StringBuilder();
        sb.AppendLine("id,created_utc,side,order_type,score,entry,stop_loss,tp1,tp2,tp3,status,tp_hit,filled_utc,closed_utc,close_reason," +
                      "bot_result_r,taken,lots,risk_money,my_close_price,my_closed_utc,my_result_r,money,session,demo");
        foreach (var s in signals.OrderBy(s => s.Id))
        {
            static string D(DateTime? t) => t?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "";
            static string N(double? v) => v?.ToString("0.##", CultureInfo.InvariantCulture) ?? "";
            sb.AppendLine(string.Join(',',
                s.Id, D(s.CreatedUtc), s.Side, s.OrderType, s.Score, N(s.Entry), N(s.StopLoss), N(s.Tp1), N(s.Tp2), N(s.Tp3),
                s.Status, s.TpHit, D(s.FilledUtc), D(s.ClosedUtc), s.CloseReason ?? "",
                N(s.ResultR), s.Taken is null ? "" : s.Taken.Value ? "yes" : "no", N(s.Lots), N(s.RiskMoney),
                N(s.MyClosePrice), D(s.MyClosedUtc), N(s.MyResultR), N(RiskRules.PnlMoney(s)), Session(s.CreatedUtc),
                s.IsDemo ? "yes" : "no"));
        }
        return sb.ToString();
    }
}
