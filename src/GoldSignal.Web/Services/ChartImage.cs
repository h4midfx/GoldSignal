using System.Globalization;
using GoldSignal.Core;
using SkiaSharp;

namespace GoldSignal.Web.Services;

/// <summary>
/// Draws a PNG of the last M15 candles with the signal's entry zone, entry, SL, TP levels and
/// BOS/CHoCH lines, to send with each Telegram signal. Text is Latin only so any server font works.
/// </summary>
public static class ChartImage
{
    private static readonly SKColor Bg = new(0x17, 0x1a, 0x21);
    private static readonly SKColor Grid = new(0x26, 0x2a, 0x33);
    private static readonly SKColor Text = new(0xc9, 0xc9, 0xc9);
    private static readonly SKColor Up = new(0x26, 0xa6, 0x9a);
    private static readonly SKColor Down = new(0xef, 0x53, 0x50);
    private static readonly SKColor Gold = new(0xd4, 0xaf, 0x37);

    public static byte[] Render(IReadOnlyList<Candle> all, Signal s, SmcOverview? overview, int count = 90)
    {
        const int width = 1000, height = 560, right = 96, top = 40, bottom = 28, left = 8;
        var candles = all.Skip(Math.Max(0, all.Count - count)).ToList();
        if (candles.Count == 0) return [];

        // Price range: candles plus all signal levels, with a little room.
        double hi = candles.Max(c => c.High), lo = candles.Min(c => c.Low);
        foreach (var p in new[] { s.Entry, s.StopLoss, s.Tp1, s.Tp2, s.Tp3, s.ZoneTop, s.ZoneBottom })
        {
            hi = Math.Max(hi, p);
            lo = Math.Min(lo, p);
        }
        var pad = (hi - lo) * 0.05;
        hi += pad; lo -= pad;

        var plotW = width - left - right;
        var plotH = height - top - bottom;
        // Leave a few empty candle slots on the right so the levels can be read.
        var slots = candles.Count + 8;
        var step = (float)plotW / slots;
        float X(int i) => left + (i + 0.5f) * step;
        float Y(double price) => (float)(top + (hi - price) / (hi - lo) * plotH);

        using var surface = SKSurface.Create(new SKImageInfo(width, height));
        var canvas = surface.Canvas;
        canvas.Clear(Bg);

        using var font = new SKFont(SKTypeface.Default, 13);
        using var bold = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Bold), 13);
        using var paint = new SKPaint { IsAntialias = true };

        // Grid with price labels.
        paint.Color = Grid;
        paint.StrokeWidth = 1;
        for (var g = 0; g <= 6; g++)
        {
            var price = lo + (hi - lo) * g / 6;
            var y = Y(price);
            canvas.DrawLine(left, y, left + plotW, y, paint);
            paint.Color = Text;
            canvas.DrawText(price.ToString("F" + s.PriceDigits, CultureInfo.InvariantCulture), left + plotW + 6, y + 4, SKTextAlign.Left, font, paint);
            paint.Color = Grid;
        }

        // Entry zone (FVG / order block).
        paint.Style = SKPaintStyle.Fill;
        paint.Color = (s.Side == Side.Buy ? Up : Down).WithAlpha(50);
        canvas.DrawRect(SKRect.Create(X(Math.Max(0, candles.Count - 25)), Y(s.ZoneTop), plotW - (X(Math.Max(0, candles.Count - 25)) - left), Y(s.ZoneBottom) - Y(s.ZoneTop)), paint);

        // Candles.
        for (var i = 0; i < candles.Count; i++)
        {
            var c = candles[i];
            var color = c.Close >= c.Open ? Up : Down;
            paint.Color = color;
            paint.Style = SKPaintStyle.Stroke;
            paint.StrokeWidth = 1;
            canvas.DrawLine(X(i), Y(c.High), X(i), Y(c.Low), paint);
            paint.Style = SKPaintStyle.Fill;
            var bodyTop = Y(Math.Max(c.Open, c.Close));
            var bodyH = Math.Max(1, Y(Math.Min(c.Open, c.Close)) - bodyTop);
            canvas.DrawRect(SKRect.Create(X(i) - step * 0.35f, bodyTop, step * 0.7f, bodyH), paint);
        }

        // BOS / CHoCH lines inside the visible range.
        if (overview is not null)
        {
            using var dash = SKPathEffect.CreateDash([4, 3], 0);
            foreach (var b in overview.Breaks)
            {
                var i1 = candles.FindIndex(c => c.TimeUtc == b.SwingTimeUtc);
                var i2 = candles.FindIndex(c => c.TimeUtc == b.TimeUtc);
                if (i2 < 0) continue;
                if (i1 < 0) i1 = 0;
                var color = b.Direction == Direction.Bullish ? Up : Down;
                paint.Style = SKPaintStyle.Stroke;
                paint.Color = color;
                paint.StrokeWidth = b.Kind == BreakKind.CHoCH ? 1.5f : 1f;
                paint.PathEffect = dash;
                var y = Y(b.Level);
                canvas.DrawLine(X(i1), y, X(i2), y, paint);
                paint.PathEffect = null;
                paint.Style = SKPaintStyle.Fill;
                var label = b.Kind.ToString();
                canvas.DrawText(label, (X(i1) + X(i2)) / 2, b.Direction == Direction.Bullish ? y - 4 : y + 14, SKTextAlign.Center,
                    b.Kind == BreakKind.CHoCH ? bold : font, paint);
            }
        }

        // Signal levels across the right part, with labels on the price axis.
        void Level(double price, SKColor color, string label, bool dashed)
        {
            using var effect = dashed ? SKPathEffect.CreateDash([6, 4], 0) : null;
            paint.Style = SKPaintStyle.Stroke;
            paint.Color = color;
            paint.StrokeWidth = 1.5f;
            paint.PathEffect = effect;
            var y = Y(price);
            canvas.DrawLine(X(Math.Max(0, candles.Count - 25)), y, left + plotW, y, paint);
            paint.PathEffect = null;
            paint.Style = SKPaintStyle.Fill;
            canvas.DrawRect(SKRect.Create(left + plotW + 1, y - 9, right - 2, 18), paint);
            paint.Color = SKColors.Black;
            canvas.DrawText(price.ToString("F" + s.PriceDigits, CultureInfo.InvariantCulture), left + plotW + 6, y + 4, SKTextAlign.Left, bold, paint);
            paint.Color = color;
            canvas.DrawText(label, left + plotW - 4, y - 4, SKTextAlign.Right, bold, paint);
        }
        Level(s.Tp3, Up, "TP3", true);
        Level(s.Tp2, Up, "TP2", true);
        Level(s.Tp1, Up, "TP1", true);
        Level(s.StopLoss, Down, "SL", false);
        Level(s.Entry, Gold, s.OrderType == OrderType.Market ? "ENTRY (market)" : "ENTRY (limit)", false);

        // Title and time labels.
        paint.Style = SKPaintStyle.Fill;
        paint.Color = s.Side == Side.Buy ? Up : Down;
        using var title = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Bold), 18);
        canvas.DrawText($"{SignalTexts.DisplayMarket(s)} M15  {(s.Side == Side.Buy ? "BUY" : "SELL")} {(s.OrderType == OrderType.Market ? "MARKET" : "LIMIT")}  #{s.Id}",
            left + 4, 26, SKTextAlign.Left, title, paint);
        paint.Color = Text;
        canvas.DrawText($"Score {s.Score}/100", left + plotW - 4, 26, SKTextAlign.Right, font, paint);
        for (var i = 0; i < candles.Count; i += 16)
        {
            canvas.DrawText(candles[i].TimeUtc.ToString("dd.MM HH:mm", CultureInfo.InvariantCulture) + " UTC", X(i), height - 8, SKTextAlign.Center, font, paint);
        }

        return Encode(surface);
    }

    /// <summary>
    /// Draws the running total in R of the real trades (gold line) next to what the backtest's average R per trade
    /// would give after the same number of trades (grey dashed line). Empty list = no picture.
    /// </summary>
    public static byte[] RenderEquity(IReadOnlyList<(DateTime TimeUtc, double TotalR)> points, double? backtestAverageR, DateTime sinceUtc)
    {
        if (points.Count == 0) return [];
        const int width = 900, height = 420, left = 56, right = 20, top = 44, bottom = 36;
        var plotW = width - left - right;
        var plotH = height - top - bottom;
        var n = points.Count;
        var expected = backtestAverageR is { } avg ? Enumerable.Range(0, n + 1).Select(i => i * avg).ToList() : [];
        var values = points.Select(p => p.TotalR).Append(0).Concat(expected).ToList();
        double hi = Math.Max(1, values.Max()), lo = Math.Min(-1, values.Min());
        var pad = (hi - lo) * 0.08;
        hi += pad; lo -= pad;
        float X(int i) => left + (float)plotW * i / Math.Max(1, n);
        float Y(double r) => (float)(top + (hi - r) / (hi - lo) * plotH);

        using var surface = SKSurface.Create(new SKImageInfo(width, height));
        var canvas = surface.Canvas;
        canvas.Clear(Bg);
        using var font = new SKFont(SKTypeface.Default, 13);
        using var title = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Bold), 17);
        using var paint = new SKPaint { IsAntialias = true, StrokeWidth = 1 };

        // Grid every whole R step that keeps about 6 lines.
        var stepR = Math.Max(1, Math.Ceiling((hi - lo) / 6));
        for (var r = Math.Ceiling(lo / stepR) * stepR; r <= hi; r += stepR)
        {
            paint.Color = r == 0 ? Text.WithAlpha(120) : Grid;
            canvas.DrawLine(left, Y(r), left + plotW, Y(r), paint);
            paint.Color = Text;
            canvas.DrawText(r.ToString("+0;-0;0", CultureInfo.InvariantCulture) + "R", left - 6, Y(r) + 4, SKTextAlign.Right, font, paint);
        }

        if (expected.Count > 0)
        {
            using var dash = SKPathEffect.CreateDash([6, 4], 0);
            paint.Color = Text.WithAlpha(150);
            paint.StrokeWidth = 1.5f;
            paint.PathEffect = dash;
            canvas.DrawLine(X(0), Y(0), X(n), Y(expected[n]), paint);
            paint.PathEffect = null;
        }

        using var path = new SKPath();
        path.MoveTo(X(0), Y(0));
        for (var i = 0; i < n; i++) path.LineTo(X(i + 1), Y(points[i].TotalR));
        paint.Style = SKPaintStyle.Stroke;
        paint.StrokeWidth = 2.5f;
        paint.Color = Gold;
        canvas.DrawPath(path, paint);
        paint.Style = SKPaintStyle.Fill;
        for (var i = 0; i < n; i++)
        {
            var change = points[i].TotalR - (i == 0 ? 0 : points[i - 1].TotalR);
            paint.Color = change > 1e-9 ? Up : change < -1e-9 ? Down : Text;
            canvas.DrawCircle(X(i + 1), Y(points[i].TotalR), 3.5f, paint);
        }

        var last = points[^1].TotalR;
        paint.Color = last >= 0 ? Up : Down;
        canvas.DrawText($"XAUUSD live results since {sinceUtc:dd.MM.yyyy}: {n} trades, {last.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R",
            left, 28, SKTextAlign.Left, title, paint);
        paint.Color = Text;
        canvas.DrawText(expected.Count > 0 ? "gold = real   dashed = backtest average" : "gold = real", left + plotW, 28, SKTextAlign.Right, font, paint);
        canvas.DrawText("trades →", left + plotW, height - 10, SKTextAlign.Right, font, paint);
        canvas.DrawText(points[0].TimeUtc.ToString("dd.MM", CultureInfo.InvariantCulture), X(1), height - 10, SKTextAlign.Center, font, paint);
        return Encode(surface);
    }

    private static byte[] Encode(SKSurface surface)
    {
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
