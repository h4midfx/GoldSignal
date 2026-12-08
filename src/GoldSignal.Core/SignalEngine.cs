namespace GoldSignal.Core;

public sealed record EngineResult(
    Signal? Signal,
    string? BuyReason,
    string? SellReason,
    string? BlockedReason,
    Direction? M15Trend,
    Direction? H1Trend,
    Direction? H4Trend);

/// <summary>
/// Looks for one SMC setup on closed 15-minute candles:
/// H1/H4 trend agrees → liquidity sweep → M15 BOS/CHoCH → entry in the FVG or order block it left,
/// stop beyond the swept low/high, targets at 1.5R, the next liquidity, and 4R.
/// The buy logic is written once; sells run the same logic on the chart flipped upside down.
/// </summary>
public static class SignalEngine
{
    private sealed record Candidate(
        OrderType Type, double Entry, double StopLoss, double Tp1, double Tp2, double Tp3,
        double ZoneTop, double ZoneBottom, int Score, List<string> Reasons, DateTime BreakTimeUtc);

    /// <param name="symbol">The market; crypto (BTC/ETH) is checked all week, everything else only in gold's trading hours.</param>
    public static EngineResult Evaluate(IReadOnlyList<Candle> m15, DateTime nowUtc, SignalSettings s, NewsEvent? newsBlackout, bool isDemo,
        string? symbol = null)
    {
        var h1 = CandleMath.Aggregate(m15, Timeframe.H1);
        var h4 = CandleMath.Aggregate(m15, Timeframe.H4);
        var m15Trend = Smc.Structure(m15, s.SwingStrength, s.ProtectedStructure).Trend;
        var h1Trend = Smc.Structure(h1, s.SwingStrength, s.ProtectedStructure).Trend;
        var h4Trend = Smc.Structure(h4, s.SwingStrength, s.ProtectedStructure).Trend;

        EngineResult Blocked(string why) => new(null, null, null, why, m15Trend, h1Trend, h4Trend);

        if (m15.Count < 100) return Blocked("NOT_ENOUGH_DATA");
        var allWeek = MarketClock.IsAlwaysOpen(symbol);
        if (!allWeek && !MarketClock.IsMarketOpen(nowUtc)) return Blocked("MARKET_CLOSED");
        if (newsBlackout is not null) return Blocked("NEWS");
        if (s.SkipHoursNy is { Length: > 0 } skip && skip.Contains(MarketClock.NyHour(nowUtc))) return Blocked("SKIP_HOUR");

        var killzone = allWeek ? MarketClock.KillzoneByClock(nowUtc) : MarketClock.Snapshot(nowUtc).ActiveKillzone;
        var (buy, buyWhy) = EvaluateLong(m15, h1, h4, nowUtc, killzone, s);
        var (sell, sellWhy) = EvaluateLong(CandleMath.Mirror(m15), CandleMath.Mirror(h1), CandleMath.Mirror(h4), nowUtc, killzone, s);

        Signal? signal = null;
        if (buy is not null && (sell is null || buy.Score >= sell.Score))
            signal = ToSignal(buy, Side.Buy, m15, nowUtc, s, isDemo);
        else if (sell is not null)
            signal = ToSignal(sell, Side.Sell, m15, nowUtc, s, isDemo);

        return new EngineResult(signal, buyWhy, sellWhy, null, m15Trend, h1Trend, h4Trend);
    }

    /// <summary>Phase 163: candle size in minutes (5 for M5 ...), the smallest gap among the last candles; 15 if unknown.</summary>
    public static int BarMinutes(IReadOnlyList<Candle> candles)
    {
        var best = int.MaxValue;
        for (var i = Math.Max(1, candles.Count - 10); i < candles.Count; i++)
            best = Math.Min(best, (int)Math.Round((candles[i].TimeUtc - candles[i - 1].TimeUtc).TotalMinutes));
        return best is > 0 and < int.MaxValue ? best : 15;
    }

    private static Signal ToSignal(Candidate c, Side side, IReadOnlyList<Candle> m15, DateTime nowUtc, SignalSettings s, bool isDemo)
    {
        var k = side == Side.Buy ? 1 : -1;
        var reasons = side == Side.Buy ? c.Reasons : c.Reasons.Select(r => r == "DISCOUNT" ? "PREMIUM" : r).ToList();
        var lastCandle = m15[^1].TimeUtc;
        return new Signal
        {
            SetupKey = $"{side}:{c.BreakTimeUtc:yyyyMMddHHmm}",
            CreatedUtc = nowUtc,
            LastCandleUtc = lastCandle,
            Side = side,
            OrderType = c.Type,
            Entry = Round(k * c.Entry),
            StopLoss = Round(k * c.StopLoss),
            Tp1 = Round(k * c.Tp1),
            Tp2 = Round(k * c.Tp2),
            Tp3 = Round(k * c.Tp3),
            ZoneTop = Round(side == Side.Buy ? c.ZoneTop : -c.ZoneBottom),
            ZoneBottom = Round(side == Side.Buy ? c.ZoneBottom : -c.ZoneTop),
            Score = c.Score,
            Reasons = reasons,
            ExpiresUtc = c.Type == OrderType.Limit ? lastCandle.AddMinutes(BarMinutes(m15) * (s.LimitExpiryCandles + 1)) : null,
            IsDemo = isDemo,
            Status = c.Type == OrderType.Market ? SignalStatus.Active : SignalStatus.Pending,
            CurrentStop = Round(k * c.StopLoss),
            FilledUtc = c.Type == OrderType.Market ? nowUtc : null,
        };
    }

    /// <summary>Gold/BTC to cents; Phase 163: forex (price under 20) to 5 digits, silver/JPY-size prices to 3.</summary>
    private static double Round(double price) => Math.Round(price, Math.Abs(price) < 20 ? 5 : Math.Abs(price) < 200 ? 3 : 2);

    private static (Candidate?, string) EvaluateLong(
        IReadOnlyList<Candle> m15, IReadOnlyList<Candle> h1, IReadOnlyList<Candle> h4, DateTime nowUtc, string? killzone, SignalSettings s)
    {
        var reasons = new List<string>();
        var score = 0;

        // 1. Higher timeframe direction.
        var h1Trend = Smc.Structure(h1, s.SwingStrength, s.ProtectedStructure).Trend;
        var h4Trend = Smc.Structure(h4, s.SwingStrength, s.ProtectedStructure).Trend;
        if (h1Trend != Direction.Bullish) return (null, "H1_NOT_ALIGNED");
        if (h4Trend == Direction.Bearish) return (null, "H4_AGAINST");
        if (s.RequireH4 && h4Trend != Direction.Bullish) return (null, "H4_NOT_ALIGNED");
        score += 15; reasons.Add("HTF_H1");
        if (h4Trend == Direction.Bullish) { score += 15; reasons.Add("HTF_H4"); }

        // 2. Fresh structure break on M15.
        var m = Smc.Structure(m15, s.SwingStrength, s.ProtectedStructure);
        var last = m15.Count - 1;
        if (m.Trend != Direction.Bullish) return (null, "M15_NOT_ALIGNED");
        var brk = m.Breaks[^1];
        if (last - brk.Index > s.MaxBreakAgeCandles) return (null, "NO_FRESH_BREAK");
        if (brk.Kind == BreakKind.CHoCH) { score += 10; reasons.Add("CHOCH"); }
        else { score += 5; reasons.Add("BOS"); }

        var atrSeries = CandleMath.Atr(m15);
        var atr = atrSeries[last];
        var legIdx = Smc.LegExtremeIndex(m15, brk);
        var legLow = m15[legIdx].Low;

        // 3. Liquidity taken before the move.
        var asia = MarketClock.LastAsianRange(m15, nowUtc);
        var swept = true;
        if (asia is not null && m15[legIdx].TimeUtc >= asia.EndUtc && legLow < asia.Low)
        {
            score += 20; reasons.Add("SWEEP_ASIA");
        }
        else if (Smc.FindSweeps(m15, m.Swings, s.SwingStrength)
                    .Any(x => x.Direction == Direction.Bullish && x.Index >= legIdx - 2 && x.Index <= brk.Index))
        {
            score += 20; reasons.Add("SWEEP_SWING");
        }
        else swept = false;
        if (s.RequireSweep && !swept) return (null, "NO_SWEEP");

        // 4. Entry zone: FVG left by the move, or its order block.
        var close = m15[last].Close;
        bool Inside(double top, double bottom) => close <= top && close >= bottom;

        var fvg = Smc.FindFvgs(m15, atrSeries)
            .Where(f => f.Direction == Direction.Bullish && f.Index >= legIdx && f.Index <= brk.Index + 1 && !f.Filled)
            .Where(f => !f.Mitigated || Inside(f.Top, f.Bottom))
            .OrderByDescending(f => f.Top)
            .FirstOrDefault();
        var ob = Smc.FindOrderBlock(m15, brk);
        var obValid = ob is not null && !ob.Broken && (!ob.Mitigated || Inside(ob.Top, ob.Bottom));
        if (fvg is not null) { score += 15; reasons.Add("FVG"); }
        if (obValid) { score += 10; reasons.Add("OB"); }

        double zoneTop, zoneBottom, entry;
        if (fvg is not null) { zoneTop = fvg.Top; zoneBottom = fvg.Bottom; entry = s.EntryMode == "Edge" ? fvg.Top : fvg.Mid; }
        else if (obValid) { zoneTop = ob!.Top; zoneBottom = ob.Bottom; entry = ob.Top; }
        else return (null, "NO_ENTRY_ZONE");

        // 5. Stop loss beyond the swept low.
        // At least $0.30 on gold/BTC; Phase 163: one pip-ish (0.01%) on small prices like EUR/USD.
        var buffer = Math.Max(atr * s.SlBufferAtr, Math.Abs(close) > 500 ? 0.3 : Math.Abs(close) * 0.0001);
        var sl = legLow - buffer;

        OrderType type;
        if (close <= zoneTop)
        {
            if (close <= sl + buffer) return (null, "INVALIDATED");
            type = OrderType.Market;
            entry = close;
        }
        else if (s.EntryMode == "Market")
        {
            // Phase 165: enter now at the close instead of waiting for a pullback that may never come.
            type = OrderType.Market;
            entry = close;
        }
        else
        {
            type = OrderType.Limit;
        }

        var risk = entry - sl;
        if (risk < s.MinRiskAtr * atr) { sl = entry - s.MinRiskAtr * atr; risk = entry - sl; }
        if (risk > s.MaxRiskAtr * atr) return (null, "SL_TOO_WIDE");
        if (type == OrderType.Limit && close - entry > s.MaxDistanceR * risk) return (null, "PRICE_AWAY");

        // 6. Buy in discount: below the middle of the move's range.
        var rangeHigh = double.MinValue;
        for (var i = legIdx; i <= last; i++) rangeHigh = Math.Max(rangeHigh, m15[i].High);
        if (entry <= (legLow + rangeHigh) / 2) { score += 10; reasons.Add("DISCOUNT"); }

        if (s.KillzoneOnly && killzone is null) return (null, "NOT_KILLZONE");
        if (killzone is not null) { score += 5; reasons.Add(killzone == "kz_london" ? "KILLZONE_LONDON" : "KILLZONE_NY"); }

        if (score < s.MinScore) return (null, $"LOW_SCORE:{score}");

        // 7. Targets: 1.5R, nearest untouched swing high (buy-side liquidity), and at least 4R.
        var tp1 = entry + s.Tp1R * risk;
        var liquidity = new List<double>();
        var minTp2 = Math.Max(2, s.Tp1R + 0.5);
        if (rangeHigh > entry + minTp2 * risk) liquidity.Add(rangeHigh);
        foreach (var sw in m.Swings)
        {
            if (!sw.IsHigh || sw.Index + s.SwingStrength > last || sw.Price <= entry + minTp2 * risk) continue;
            var taken = false;
            for (var i = sw.Index + 1; i <= last && !taken; i++) taken = m15[i].High > sw.Price;
            if (!taken) liquidity.Add(sw.Price);
        }
        var tp2 = liquidity.Count > 0 ? Math.Min(liquidity.Min(), entry + 4 * risk) : entry + Math.Max(2.5, s.Tp1R + 1) * risk;
        var tp3 = entry + Math.Max(4 * risk, tp2 - entry + risk);

        return (new Candidate(type, entry, sl, tp1, tp2, tp3, zoneTop, zoneBottom, score, reasons, brk.TimeUtc), "OK");
    }
}

/// <summary>Follows a signal candle by candle: fill, take profits (50% / 30% / 20%), stop moves, close.</summary>
public static class SignalTracker
{
    private static readonly double[] Parts = [0.5, 0.3, 0.2];

    public static bool Update(Signal sig, IReadOnlyList<Candle> m15)
    {
        var changed = false;
        var buy = sig.Side == Side.Buy;
        foreach (var c in m15)
        {
            if (!sig.IsOpen) break;
            if (c.TimeUtc <= sig.LastCandleUtc) continue;
            sig.LastCandleUtc = c.TimeUtc;
            changed = true;

            bool Against(double level) => buy ? c.Low <= level : c.High >= level;
            bool InFavour(double level) => buy ? c.High >= level : c.Low <= level;

            if (sig.Status == SignalStatus.Pending)
            {
                if (sig.ExpiresUtc is { } exp && c.TimeUtc >= exp)
                {
                    Finish(sig, SignalStatus.Expired, c.TimeUtc, "expired");
                }
                else if (Against(sig.Entry))
                {
                    sig.Status = SignalStatus.Active;
                    sig.FilledUtc = c.TimeUtc;
                    sig.CurrentStop = sig.StopLoss;
                    // Same candle: we cannot know the order inside it, so assume the worst.
                    if (Against(sig.StopLoss)) Close(sig, c.TimeUtc, "sl");
                }
                else if (InFavour(sig.Tp1))
                {
                    Finish(sig, SignalStatus.Cancelled, c.TimeUtc, "tp1_before_fill");
                }
                continue;
            }

            if (Against(sig.CurrentStop))
            {
                Close(sig, c.TimeUtc, sig.TpHit == 0 ? "sl" : "trail");
                continue;
            }
            if (sig.TpHit == 0 && InFavour(sig.Tp1)) { sig.TpHit = 1; sig.CurrentStop = sig.Entry; }
            if (sig.TpHit == 1 && InFavour(sig.Tp2)) { sig.TpHit = 2; sig.CurrentStop = sig.Tp1; }
            if (sig.TpHit == 2 && InFavour(sig.Tp3)) { sig.TpHit = 3; Close(sig, c.TimeUtc, "tp3"); }
        }
        return changed;
    }

    /// <summary>Cancels a limit order that has not been filled (for example before high-impact news).</summary>
    public static bool CancelPending(Signal sig, DateTime nowUtc, string reason)
    {
        if (sig.Status != SignalStatus.Pending) return false;
        Finish(sig, SignalStatus.Cancelled, nowUtc, reason);
        return true;
    }

    /// <summary>
    /// Saves that the trader closed the trade at <paramref name="price"/>. Parts the plan closes at TPs the bot saw hit
    /// (50% at TP1, 30% at TP2) count at those TPs, the rest at the given price. Returns an error text or null.
    /// The bot keeps following the signal, so its own result can still be compared with the backtest.
    /// </summary>
    public static string? ManualClose(Signal sig, double price, DateTime nowUtc)
    {
        if (price <= 0 || double.IsNaN(price) || double.IsInfinity(price)) return "BAD_PRICE";
        if (Math.Abs(price - sig.Entry) > sig.Entry * 0.1) return "FAR_PRICE";
        if (sig.Entry == sig.StopLoss) return "BAD_PRICE";
        double R(double level) => (level - sig.Entry) / (sig.Entry - sig.StopLoss);
        double[] tps = [sig.Tp1, sig.Tp2, sig.Tp3];
        var hit = sig.Status is SignalStatus.Active or SignalStatus.Closed ? Math.Min(sig.TpHit, 2) : 0;
        double result = 0, remaining = 1;
        for (var k = 0; k < hit; k++)
        {
            result += Parts[k] * R(tps[k]);
            remaining -= Parts[k];
        }
        result += remaining * R(price);
        sig.MyClosePrice = price;
        sig.MyClosedUtc = nowUtc;
        sig.MyResultR = Math.Round(result, 2);
        sig.Taken = true;
        return null;
    }

    /// <summary>Removes the trader's own close (typo, wrong signal).</summary>
    public static void ClearManualClose(Signal sig)
    {
        sig.MyClosePrice = null;
        sig.MyClosedUtc = null;
        sig.MyResultR = null;
    }

    private static void Finish(Signal sig, SignalStatus status, DateTime time, string reason)
    {
        sig.Status = status;
        sig.ClosedUtc = time;
        sig.CloseReason = reason;
    }

    private static void Close(Signal sig, DateTime time, string reason)
    {
        Finish(sig, SignalStatus.Closed, time, reason);
        double R(double level) => (level - sig.Entry) / (sig.Entry - sig.StopLoss);
        double[] tps = [sig.Tp1, sig.Tp2, sig.Tp3];
        double result = 0, remaining = 1;
        for (var k = 0; k < sig.TpHit; k++)
        {
            result += Parts[k] * R(tps[k]);
            remaining -= Parts[k];
        }
        if (remaining > 1e-9) result += remaining * R(sig.CurrentStop);
        sig.ResultR = Math.Round(result, 2);
    }
}
