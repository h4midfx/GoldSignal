namespace GoldSignal.Web.Services;

/// <summary>One inviter's month: friends who joined with their link, and how many of them bought.</summary>
public sealed record LeaderRow(long ChatId, string Name, int Paid, int Joined);

/// <summary>
/// The monthly invite race. Ranked by invited friends who made their first purchase in the month, then by friends
/// who joined. Only buyers count for prizes, so fake accounts win nothing.
/// </summary>
public static class Leaderboard
{
    public static List<LeaderRow> Rank(IEnumerable<Subscriber> all, int year, int month)
    {
        var list = all.ToList();
        bool In(DateTime? t) => t is { } x && x.Year == year && x.Month == month;
        return list.Where(u => !u.Blocked)
            .Select(u => new LeaderRow(u.ChatId, u.Name.Length > 0 ? u.Name : u.Display,
                list.Count(f => f.ReferredBy == u.ChatId && In(f.ReferralPaidUtc)),
                list.Count(f => f.ReferredBy == u.ChatId && In(f.JoinedUtc))))
            .Where(r => r.Paid > 0 || r.Joined > 0)
            .OrderByDescending(r => r.Paid).ThenByDescending(r => r.Joined).ThenBy(r => r.ChatId)
            .ToList();
    }

    /// <summary>Winners and their prize: places with at least one buying friend, in order.</summary>
    public static List<(LeaderRow Row, int Prize)> Winners(List<LeaderRow> ranked, IReadOnlyList<int> prizes) =>
        ranked.Where(r => r.Paid > 0).Take(prizes.Count).Select((r, i) => (r, prizes[i])).Where(w => w.Item2 > 0).ToList();

    /// <summary>"Ahmad" → "Ah***": others' names are never shown in full.</summary>
    public static string Mask(string name)
    {
        name = name.TrimStart('@');
        return name.Length <= 2 ? name + "***" : name[..2] + "***";
    }
}
