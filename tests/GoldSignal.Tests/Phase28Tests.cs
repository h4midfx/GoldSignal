using GoldSignal.Web.Services;

namespace GoldSignal.Tests;

/// <summary>Phase 28: monthly invite race.</summary>
public class Phase28Tests
{
    private static readonly DateTime Dec = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

    private static Subscriber Friend(long id, long inviter, DateTime joined, DateTime? paid = null) =>
        new() { ChatId = id, ReferredBy = inviter, JoinedUtc = joined, ReferralPaidUtc = paid, ReferralRewarded = paid is not null };

    [Fact]
    public void Ranked_by_buying_friends_this_month_then_by_joins()
    {
        Subscriber[] all =
        [
            new() { ChatId = 1, Name = "Ahmad" }, new() { ChatId = 2, Name = "Bashir" }, new() { ChatId = 3, Name = "Cyrus" },
            Friend(10, 1, Dec, Dec), Friend(11, 1, Dec),                       // Ahmad: 1 bought, 2 joined
            Friend(12, 2, Dec, Dec), Friend(13, 2, Dec.AddMonths(-1), Dec),    // Bashir: 2 bought (one joined in November), 1 joined
            Friend(14, 3, Dec), Friend(15, 3, Dec), Friend(16, 3, Dec),       // Cyrus: 0 bought, 3 joined
            Friend(17, 1, Dec.AddMonths(-1), Dec.AddMonths(-1)),               // last month: does not count
        ];
        var ranked = Leaderboard.Rank(all, 2026, 12);
        Assert.Equal([2L, 1L, 3L], ranked.Select(r => r.ChatId));
        Assert.Equal((2, 1), (ranked[0].Paid, ranked[0].Joined));
        Assert.Equal((1, 2), (ranked[1].Paid, ranked[1].Joined));

        var winners = Leaderboard.Winners(ranked, [10, 5, 3]);
        Assert.Equal(2, winners.Count); // Cyrus brought no buyer: no prize
        Assert.Equal((2L, 10), (winners[0].Row.ChatId, winners[0].Prize));
        Assert.Equal((1L, 5), (winners[1].Row.ChatId, winners[1].Prize));
    }

    [Fact]
    public void Blocked_inviters_and_zero_prizes_win_nothing()
    {
        Subscriber[] all = [new() { ChatId = 1, Name = "A", Blocked = true }, Friend(10, 1, Dec, Dec), new() { ChatId = 2, Name = "B" }, Friend(11, 2, Dec, Dec)];
        var ranked = Leaderboard.Rank(all, 2026, 12);
        Assert.Equal([2L], ranked.Select(r => r.ChatId));
        Assert.Empty(Leaderboard.Winners(ranked, [0]));
    }

    [Fact]
    public void Names_are_masked()
    {
        Assert.Equal("Ah***", Leaderboard.Mask("Ahmad"));
        Assert.Equal("al***", Leaderboard.Mask("@ali_trader"));
        Assert.Equal("A***", Leaderboard.Mask("A"));
    }
}
