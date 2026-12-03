using GoldSignal.Core;
using GoldSignal.Web.Services;

namespace GoldSignal.Tests;

public class Phase15Tests
{
    private static readonly DateTime Now = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Feed_has_header_open_and_recent_signals_only()
    {
        var open = new Signal
        {
            Id = 5, Side = Side.Buy, OrderType = OrderType.Limit, Entry = 3650, StopLoss = 3640, Tp1 = 3660, Tp2 = 3670, Tp3 = 3690,
            Status = SignalStatus.Active, TpHit = 1, CurrentStop = 3650, CreatedUtc = new DateTime(2026, 12, 3, 9, 0, 0, DateTimeKind.Utc),
        };
        var silver = new Signal
        {
            Id = 6, Symbol = "XAG/USD", Side = Side.Sell, Entry = 31.5, StopLoss = 31.7, Tp1 = 31.3, Tp2 = 31.1, Tp3 = 30.7,
            Status = SignalStatus.Pending, CreatedUtc = Now,
        };
        var old = new Signal { Id = 1, Status = SignalStatus.Closed, CreatedUtc = Now.AddDays(-3), ClosedUtc = Now.AddDays(-2) };
        var lines = EaFeed.Build([old, open, silver], Now).TrimEnd('\n').Split('\n');

        Assert.Equal(EaFeed.Header, lines[0]);
        Assert.Equal(3, lines.Length);
        Assert.Equal("5;XAUUSD;BUY;LIMIT;3650.00;3640.00;3660.00;3670.00;3690.00;ACTIVE;1;3650.00;1796288400;0;0", lines[1]);
        Assert.StartsWith("6;XAGUSD;SELL;MARKET;31.500;31.700;", lines[2]);
        Assert.Contains(";PENDING;0;31.700;", lines[2]); // no current stop yet: the first stop
    }

    [Fact]
    public void Key_check()
    {
        Assert.True(EaFeed.KeyOk("secret-key-123", "secret-key-123"));
        Assert.False(EaFeed.KeyOk("secret-key-123", "wrong"));
        Assert.False(EaFeed.KeyOk("", ""));        // no key set = feed off
        Assert.False(EaFeed.KeyOk("secret-key-123", null));
    }
}
