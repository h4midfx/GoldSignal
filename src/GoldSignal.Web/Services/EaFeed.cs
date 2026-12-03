using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using GoldSignal.Core;

namespace GoldSignal.Web.Services;

/// <summary>
/// The signal feed for the MT5 copy-trading EA: one signal per line, fields separated by ';', so MQL5 can read it
/// without a JSON parser. Open signals plus those that ended in the last 24 hours (so the EA can close or cancel).
/// Line: id;symbol;side;type;entry;stop;tp1;tp2;tp3;status;tpHit;currentStop;createdUnix;expiresUnix;demo
/// </summary>
public static class EaFeed
{
    public const string Header = "#GoldSignal EA feed v1";

    public static bool KeyOk(string? configured, string? given) =>
        !string.IsNullOrEmpty(configured) && given is not null &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(configured), Encoding.UTF8.GetBytes(given));

    public static string Build(IEnumerable<Signal> signals, DateTime nowUtc)
    {
        var sb = new StringBuilder(Header).Append('\n');
        foreach (var s in signals.Where(s => s.IsOpen || (s.ClosedUtc ?? s.CreatedUtc) > nowUtc.AddHours(-24)).OrderBy(s => s.Id))
        {
            string P(double v) => v.ToString("F" + s.PriceDigits, CultureInfo.InvariantCulture);
            static long U(DateTime? t) => t is { } x ? new DateTimeOffset(DateTime.SpecifyKind(x, DateTimeKind.Utc)).ToUnixTimeSeconds() : 0;
            sb.Append(string.Join(';',
                s.Id.ToString(CultureInfo.InvariantCulture),
                SignalTexts.Market(s),
                s.Side == Side.Buy ? "BUY" : "SELL",
                s.OrderType == OrderType.Market ? "MARKET" : "LIMIT",
                P(s.Entry), P(s.StopLoss), P(s.Tp1), P(s.Tp2), P(s.Tp3),
                s.Status.ToString().ToUpperInvariant(),
                s.TpHit.ToString(CultureInfo.InvariantCulture),
                P(s.CurrentStop > 0 ? s.CurrentStop : s.StopLoss),
                U(s.CreatedUtc).ToString(CultureInfo.InvariantCulture),
                U(s.ExpiresUtc).ToString(CultureInfo.InvariantCulture),
                s.IsDemo ? "1" : "0")).Append('\n');
        }
        return sb.ToString();
    }
}
