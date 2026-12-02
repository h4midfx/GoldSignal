using GoldSignal.Core;
using GoldSignal.Web.Services;

namespace GoldSignal.Tests;

public class SignalPhaseTests
{
    private static Signal Sig(SignalStatus status, int tpHit = 0, bool filled = true, string? close = null) => new()
    {
        Id = 1, Side = Side.Buy, OrderType = OrderType.Limit, Entry = 100, StopLoss = 98,
        Tp1 = 103, Tp2 = 105, Tp3 = 108, CurrentStop = 98, Status = status, TpHit = tpHit,
        FilledUtc = filled ? DateTime.UtcNow : null, CloseReason = close, ExpiresUtc = DateTime.UtcNow.AddHours(1),
    };

    private static string[] Marks(Signal s) =>
        TelegramBot.Phases(s).Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(l => l.Split(' ')[0]).ToArray();

    [Fact]
    public void Waiting_for_entry_points_at_entry()
    {
        Assert.Equal(["👉", "⚪", "⚪", "⚪", "⚪"], Marks(Sig(SignalStatus.Pending, filled: false)));
        Assert.Contains("100.00", TelegramBot.NextStep(Sig(SignalStatus.Pending, filled: false), 101));
    }

    [Fact]
    public void Active_points_at_tp1_then_tp2()
    {
        Assert.Equal(["✅", "✅", "👉", "⚪", "⚪"], Marks(Sig(SignalStatus.Active)));
        Assert.Equal(["✅", "✅", "✅", "👉", "⚪"], Marks(Sig(SignalStatus.Active, tpHit: 1)));
        Assert.Contains("105.00", TelegramBot.NextStep(Sig(SignalStatus.Active, tpHit: 1), 104));
    }

    [Fact]
    public void Finished_signals()
    {
        Assert.Equal(["✅", "✅", "✅", "✅", "✅"], Marks(Sig(SignalStatus.Closed, tpHit: 3, close: "tp3")));
        Assert.Equal(["✅", "✅", "➖", "➖", "➖"], Marks(Sig(SignalStatus.Closed, close: "sl")));
        Assert.Equal(["❌", "➖", "➖", "➖", "➖"], Marks(Sig(SignalStatus.Expired, filled: false, close: "expired")));
        Assert.Contains("حد ضرر خورد", TelegramBot.NextStep(Sig(SignalStatus.Closed, close: "sl"), 98));
    }
}
