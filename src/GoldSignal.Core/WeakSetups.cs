using System.Globalization;

namespace GoldSignal.Core;

/// <summary>Results of one group of trades (a session, a weekday, buys or sells).</summary>
public sealed record SetupGroup(string Key, string Label, int Trades, double TotalR, double WinRate);

/// <summary>
/// Phase 39: finds groups of signals that keep losing, for example the New York session or Fridays. A group is
/// "weak" with at least <c>minTrades</c> finished trades and a total of <c>maxR</c> or worse (default −3R). The bot
/// only suggests blocking; the admin decides with a button, and can unblock the same way.
/// Sessions use UTC hours: Asia 00–07, London 07–12, New York 12–17, late 17–24.
/// </summary>
public static class WeakSetups
{
    public static string Session(DateTime utc) => utc.Hour switch { < 7 => "Asia", < 12 => "London", < 17 => "NewYork", _ => "Late" };

    /// <summary>The groups a signal belongs to: session:X, day:Mon…, side:Buy/Sell.</summary>
    public static IReadOnlyList<string> Keys(Signal s) =>
        [$"session:{Session(s.CreatedUtc)}", $"day:{s.CreatedUtc.DayOfWeek.ToString()[..3]}", $"side:{(s.Side == Side.Buy ? "Buy" : "Sell")}"];

    public static string Label(string key) => key switch
    {
        "session:Asia" => "سشن آسیا (۰۰–۰۷ UTC)",
        "session:London" => "سشن لندن (۰۷–۱۲ UTC)",
        "session:NewYork" => "سشن نیویورک (۱۲–۱۷ UTC)",
        "session:Late" => "بعد از ۱۷ UTC",
        "side:Buy" => "همهٔ خریدها",
        "side:Sell" => "همهٔ فروش‌ها",
        _ when key.StartsWith("day:", StringComparison.Ordinal) => "روز " + key[4..] switch
        {
            "Mon" => "دوشنبه", "Tue" => "سه‌شنبه", "Wed" => "چهارشنبه", "Thu" => "پنجشنبه", "Fri" => "جمعه", "Sun" => "یکشنبه", var d => d,
        },
        _ => key,
    };

    public static bool IsBlocked(Signal s, IEnumerable<string> blocked)
    {
        var set = blocked as ISet<string> ?? blocked.ToHashSet();
        return Keys(s).Any(set.Contains);
    }

    /// <summary>Every group with its results (finished trades with a result only), worst first.</summary>
    public static List<SetupGroup> Groups(IEnumerable<Signal> trades)
    {
        var done = trades.Where(t => t.Status == SignalStatus.Closed && t.ResultR is not null).ToList();
        return done.SelectMany(t => Keys(t).Select(k => (k, t.ResultR!.Value)))
            .GroupBy(x => x.k)
            .Select(g => new SetupGroup(g.Key, Label(g.Key), g.Count(), Math.Round(g.Sum(x => x.Item2), 2),
                Math.Round(100.0 * g.Count(x => x.Item2 > 0.05) / g.Count(), 1)))
            .OrderBy(g => g.TotalR).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
    }

    /// <summary>The groups worth blocking. Never suggests a side (buys or sells) — that would halve the strategy.</summary>
    public static List<SetupGroup> Find(IEnumerable<Signal> trades, int minTrades = 15, double maxR = -3) =>
        Groups(trades).Where(g => g.Trades >= minTrades && g.TotalR <= maxR && !g.Key.StartsWith("side:", StringComparison.Ordinal)).ToList();

    public static string R(double r) => r.ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture) + "R";
}
