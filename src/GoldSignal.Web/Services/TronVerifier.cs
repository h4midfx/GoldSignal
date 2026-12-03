using System.Globalization;
using System.Text.Json;

namespace GoldSignal.Web.Services;

/// <summary>One USDT transfer into the wallet, as TronGrid reports it.</summary>
public sealed record TronTransfer(string TxId, string To, string Token, double Usdt, DateTime TimeUtc);

/// <summary>What the automatic check found for a transaction ID.</summary>
public enum TronResult { Ok, NotFound, WrongWallet, TooLittle, TooOld, Unavailable }

/// <summary>
/// Checks a USDT (TRC20) payment on the Tron blockchain through the free public TronGrid API, so a correct payment is
/// approved at once instead of waiting for the admin. Only reads public blockchain data; no key or wallet secret is used.
/// When TronGrid cannot be reached or the transfer is not found, the payment goes to the admin as before.
/// </summary>
public sealed class TronVerifier(HttpClient http, ILogger<TronVerifier> log)
{
    /// <summary>The official USDT contract on Tron.</summary>
    public const string UsdtContract = "TR7NHqjeKQxGTCi8q8ZY4pL8otSzgjLj6t";

    public static bool IsTron(string network) =>
        network.Contains("TRC20", StringComparison.OrdinalIgnoreCase) || network.Contains("Tron", StringComparison.OrdinalIgnoreCase);

    /// <summary>A Tron transaction ID is 64 hex characters.</summary>
    public static bool LooksLikeTxId(string tx) => tx.Length == 64 && tx.All(Uri.IsHexDigit);

    /// <summary>
    /// The pure decision: is <paramref name="txId"/> among the transfers, into <paramref name="wallet"/>, of USDT, for at
    /// least <paramref name="usd"/> (1 cent tolerance) and not older than the payment (minus 1 hour for clock differences)?
    /// </summary>
    public static TronResult Match(IEnumerable<TronTransfer> transfers, string txId, string wallet, double usd, DateTime paymentCreatedUtc)
    {
        var t = transfers.FirstOrDefault(x => string.Equals(x.TxId, txId, StringComparison.OrdinalIgnoreCase));
        if (t is null) return TronResult.NotFound;
        if (!string.Equals(t.To, wallet.Trim(), StringComparison.Ordinal)) return TronResult.WrongWallet;
        if (!string.Equals(t.Token, UsdtContract, StringComparison.Ordinal)) return TronResult.NotFound;
        if (t.Usdt + 0.01 < usd) return TronResult.TooLittle;
        if (t.TimeUtc < paymentCreatedUtc.AddHours(-1)) return TronResult.TooOld;
        return TronResult.Ok;
    }

    /// <summary>Reads TronGrid's answer for /v1/accounts/{wallet}/transactions/trc20.</summary>
    public static List<TronTransfer> Parse(string json)
    {
        var list = new List<TronTransfer>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return list;
        foreach (var e in data.EnumerateArray())
        {
            var token = e.TryGetProperty("token_info", out var ti) && ti.TryGetProperty("address", out var a) ? a.GetString() ?? "" : "";
            var decimals = e.TryGetProperty("token_info", out var ti2) && ti2.TryGetProperty("decimals", out var d) && d.TryGetInt32(out var dd) ? dd : 6;
            var raw = e.TryGetProperty("value", out var v) ? v.GetString() ?? "0" : "0";
            var amount = decimal.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var r) ? (double)(r / (decimal)Math.Pow(10, decimals)) : 0;
            var ms = e.TryGetProperty("block_timestamp", out var b) && b.TryGetInt64(out var bt) ? bt : 0;
            list.Add(new TronTransfer(
                e.TryGetProperty("transaction_id", out var id) ? id.GetString() ?? "" : "",
                e.TryGetProperty("to", out var to) ? to.GetString() ?? "" : "",
                token, amount, DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime));
        }
        return list;
    }

    /// <summary>Looks the transaction up among the wallet's latest confirmed USDT deposits.</summary>
    public async Task<TronResult> CheckAsync(string txId, string wallet, double usd, DateTime paymentCreatedUtc, CancellationToken ct)
    {
        try
        {
            var url = $"https://api.trongrid.io/v1/accounts/{Uri.EscapeDataString(wallet.Trim())}/transactions/trc20" +
                      $"?only_to=true&only_confirmed=true&limit=200&contract_address={UsdtContract}";
            using var res = await http.GetAsync(url, ct);
            if (!res.IsSuccessStatusCode)
            {
                log.LogWarning("TronGrid answered {Status}", (int)res.StatusCode);
                return TronResult.Unavailable;
            }
            return Match(Parse(await res.Content.ReadAsStringAsync(ct)), txId, wallet, usd, paymentCreatedUtc);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            log.LogWarning("TronGrid not reachable: {Message}", ex.Message);
            return TronResult.Unavailable;
        }
    }
}
