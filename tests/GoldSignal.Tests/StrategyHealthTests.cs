using GoldSignal.Core;
using GoldSignal.Web.Services;
using Xunit;

public class StrategyHealthTests
{
    private static BacktestResult With(params double[] monthR) => new(
        DateTime.UtcNow.AddYears(-1), DateTime.UtcNow, 1000, 10, monthR.Length, 5, 5, 0, 0, 0, 50,
        monthR.Sum(), 0.3, 1.5, 3, 2, [],
        monthR.Select((r, i) => new MonthStat($"2026-{i + 1:00}", 2, 1, 1, r)).ToList(), []);

    [Fact]
    public void Good_recent_months_say_still_working() =>
        Assert.Contains("✅", ReportService.Health(With(1, 1, 1, 1, 1, 1)));

    [Fact]
    public void Losing_recent_months_warn() =>
        Assert.Contains("⚠️", ReportService.Health(With(2, 2, 2, -1, -1, 0.5)));

    [Fact]
    public void Weak_recent_months_are_yellow() =>
        Assert.Contains("🟡", ReportService.Health(With(3, 3, 3, 0.2, 0.2, 0.2)));

    [Fact]
    public void Too_few_months_give_nothing() =>
        Assert.Equal("", ReportService.Health(With(1, 1, 1)));
}
