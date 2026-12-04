using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace GoldSignal.Core;

/// <summary>
/// Phase 37: a fingerprint (SHA-256) of each signal's levels, posted in the public channel the moment the signal is
/// sent. The /track page later shows every signal with the exact text that was fingerprinted, so anyone can check that
/// no level, side or time was changed afterwards and no signal was hidden (the IDs have no gaps).
/// </summary>
public static class SignalProof
{
    private static string P(double x) => x.ToString("0.#####", CultureInfo.InvariantCulture);

    /// <summary>The exact text that is hashed: id|symbol|side|entry|stop|tp1|tp2|tp3|created (UTC, to the second).</summary>
    public static string Canonical(Signal s) =>
        string.Join('|', s.Id.ToString(CultureInfo.InvariantCulture), s.Symbol, s.Side == Side.Buy ? "BUY" : "SELL",
            P(s.Entry), P(s.StopLoss), P(s.Tp1), P(s.Tp2), P(s.Tp3),
            s.CreatedUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));

    public static string Hash(Signal s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical(s))));

    /// <summary>The first 16 hex characters, short enough for a Telegram post.</summary>
    public static string Short(Signal s) => Hash(s)[..16];
}
