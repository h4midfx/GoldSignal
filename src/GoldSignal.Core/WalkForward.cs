namespace GoldSignal.Core;

/// <summary>One tested month: which score the past months chose, and what it and the current score made in that month.</summary>
public sealed record WalkForwardMonth(string Month, int Picked, double R, double CurrentR);

/// <summary>
/// The walk-forward result. <see cref="WalkR"/> is what "always use the score that was best over the past months"
/// really made on months it had not seen; <see cref="CurrentR"/> is the current score on the same months.
/// </summary>
public sealed record WalkForwardResult(
    int Current, int Recommended, bool Switch, double WalkR, double CurrentR,
    double RecommendedRecentR, double CurrentRecentR, IReadOnlyDictionary<int, double> RecentByScore,
    IReadOnlyList<WalkForwardMonth> Months);

/// <summary>
/// Monthly check whether the minimum setup score still fits the market. Each candidate score is backtested once over
/// the whole history; then, month by month, the score that was best over the previous <c>trainMonths</c> months is
/// "traded" in the next month. A change is only suggested when that rule beat the current score out of sample AND
/// the suggested score is clearly better (≥ 2R) over the recent months, so one lucky month does not flip the setting.
/// </summary>
public static class WalkForward
{
    public static readonly int[] Scores = [60, 65, 70, 75, 80];

    public static IReadOnlyList<int> Candidates(int current) => Scores.Contains(current) ? Scores : [.. Scores.Append(current).Order()];

    public static WalkForwardResult Evaluate(IReadOnlyDictionary<int, IReadOnlyList<MonthStat>> byScore, int current, int trainMonths = 6)
    {
        if (!byScore.ContainsKey(current)) throw new ArgumentException("The current score must be among the tested ones", nameof(current));
        var months = byScore.Values.SelectMany(m => m.Select(x => x.Month)).Distinct().Order(StringComparer.Ordinal).ToList();
        double R(int score, string month) => byScore[score].FirstOrDefault(m => m.Month == month)?.R ?? 0;
        double Sum(int score, IEnumerable<string> ms) => ms.Sum(m => R(score, m));
        // Best over a window; ties go to the score closest to the current one (change only when it pays).
        int Best(IReadOnlyList<string> window) => byScore.Keys
            .OrderByDescending(s => Math.Round(Sum(s, window), 2)).ThenBy(s => Math.Abs(s - current)).First();

        var tested = new List<WalkForwardMonth>();
        for (var i = trainMonths; i < months.Count; i++)
        {
            var picked = Best(months.GetRange(i - trainMonths, trainMonths));
            tested.Add(new WalkForwardMonth(months[i], picked, R(picked, months[i]), R(current, months[i])));
        }
        var recent = months.Skip(Math.Max(0, months.Count - trainMonths)).ToList();
        var recommended = recent.Count == 0 ? current : Best(recent);
        var walk = Math.Round(tested.Sum(t => t.R), 2);
        var cur = Math.Round(tested.Sum(t => t.CurrentR), 2);
        var recR = Math.Round(Sum(recommended, recent), 2);
        var curR = Math.Round(Sum(current, recent), 2);
        var change = recommended != current && tested.Count >= 3 && walk > cur && recR >= curR + 2;
        return new WalkForwardResult(current, recommended, change, walk, cur, recR, curR,
            byScore.Keys.Order().ToDictionary(s => s, s => Math.Round(Sum(s, recent), 2)), tested);
    }
}
