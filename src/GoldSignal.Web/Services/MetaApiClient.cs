using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace GoldSignal.Web.Services;

public sealed record MetaApiResult(bool Ok, string Code, string Message, string? OrderId = null, string? PositionId = null);
public sealed record MetaApiAccountInfo(string Broker, string Currency, double Balance, double Equity, bool IsReal, string Name);
public sealed record MetaApiSpec(double TickSize, double MinVolume, double MaxVolume, double VolumeStep, int Digits, double ContractSize);
public sealed record MetaApiPrice(double Bid, double Ask, double LossTickValue);
public sealed record MetaApiPosition(string Id, string Symbol, bool Buy, double Volume, double StopLoss, double TakeProfit, string Comment,
    double OpenPrice = 0, double CurrentPrice = 0);
public sealed record MetaApiOrder(string Id, string Symbol, string Type, string Comment);

/// <summary>
/// Small REST client for MetaApi (metaapi.cloud): connects MT4/MT5 accounts in the cloud and trades on them.
/// Passwords are only passed through to MetaApi when an account is created; this app never stores them.
/// Docs: https://metaapi.cloud/docs/provisioning/ and https://metaapi.cloud/docs/client/
/// </summary>
public sealed class MetaApiClient(HttpClient http, IOptions<AppOptions> options, ILogger<MetaApiClient> log)
{
    private const string Provisioning = "https://mt-provisioning-api-v1.agiliumtrade.agiliumtrade.ai/users/current/accounts";
    private static readonly HashSet<string> SuccessCodes =
        ["ERR_NO_ERROR", "TRADE_RETCODE_PLACED", "TRADE_RETCODE_DONE", "TRADE_RETCODE_DONE_PARTIAL", "TRADE_RETCODE_NO_CHANGES"];

    private string? _savedToken;
    private bool _loaded;
    private string TokenPath => Path.Combine(options.Value.DataFolder, "metaapi-token.txt");

    /// <summary>The token from appsettings.Local.json, else the one the admin pasted in Telegram (data/metaapi-token.txt).</summary>
    private string Token
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(options.Value.MetaApiToken)) return options.Value.MetaApiToken.Trim();
            if (!_loaded)
            {
                try { _savedToken = File.Exists(TokenPath) ? File.ReadAllText(TokenPath).Trim() : null; } catch (IOException) { }
                _loaded = true;
            }
            return _savedToken ?? "";
        }
    }

    public bool IsConfigured => Token.Length > 0;

    /// <summary>Checks a pasted token with MetaApi and saves it in the data folder (never in git). Returns null or an error.</summary>
    public async Task<string?> SaveTokenAsync(string token, CancellationToken ct)
    {
        token = token.Trim();
        if (token.Length < 20 || token.Any(char.IsWhiteSpace)) return "FORMAT";
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, Provisioning + "?limit=1");
            req.Headers.Add("auth-token", token);
            using var res = await http.SendAsync(req, ct);
            if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) return "E_AUTH_TOKEN";
            if (!res.IsSuccessStatusCode) return ((int)res.StatusCode).ToString(CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { return "NETWORK"; }
        Directory.CreateDirectory(options.Value.DataFolder);
        await File.WriteAllTextAsync(TokenPath, token, ct);
        _savedToken = token;
        _loaded = true;
        log.LogInformation("MetaApi token saved from Telegram");
        return null;
    }

    /// <summary>Closed-trade profit per position (profit + swap + commission) for the last days; positionId → money.</summary>
    public async Task<Dictionary<string, double>> ProfitByPositionAsync(string id, int days, CancellationToken ct)
    {
        var result = new Dictionary<string, double>();
        var to = DateTime.UtcNow.AddMinutes(5).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        var from = DateTime.UtcNow.AddDays(-days).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        if (await GetNodeAsync($"{Client}{id}/history-deals/time/{from}/{to}", ct) is JsonArray a)
            foreach (var d in a.OfType<JsonObject>())
                if (Str(d, "positionId") is { Length: > 0 } pos)
                    result[pos] = result.GetValueOrDefault(pos) + Num(d, "profit") + Num(d, "swap") + Num(d, "commission");
        return result;
    }
    private string Client => options.Value.MetaApiClientUrl.TrimEnd('/') + "/users/current/accounts/";

    /// <summary>
    /// Creates the cloud account and waits while MetaApi detects the broker settings (it answers 202 "retry later").
    /// Returns the MetaApi account id, or an error code such as E_AUTH (wrong login/password) or E_SRV_NOT_FOUND.
    /// </summary>
    public async Task<(string? Id, string? Error)> CreateAccountAsync(string login, string password, string server, string name, CancellationToken ct)
    {
        var transactionId = Guid.NewGuid().ToString("N"); // 32 characters, reused while MetaApi says "retry later"
        var body = new JsonObject
        {
            ["name"] = name, ["login"] = login, ["password"] = password, ["server"] = server,
            ["platform"] = "mt5", ["magic"] = 270915, ["type"] = "cloud-g2", ["region"] = options.Value.MetaApiRegion,
        }.ToJsonString();
        for (var attempt = 0; attempt < 15; attempt++)
        {
            using var req = Request(HttpMethod.Post, Provisioning, body);
            req.Headers.Add("transaction-id", transactionId);
            using var res = await http.SendAsync(req, ct);
            var text = await res.Content.ReadAsStringAsync(ct);
            if (res.StatusCode == HttpStatusCode.Created || res.StatusCode == HttpStatusCode.OK)
                return (Str(Parse(text), "id"), null);
            if (res.StatusCode == HttpStatusCode.Accepted)
            {
                var wait = res.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(30);
                await Task.Delay(wait < TimeSpan.FromSeconds(5) ? TimeSpan.FromSeconds(5) : wait > TimeSpan.FromSeconds(90) ? TimeSpan.FromSeconds(90) : wait, ct);
                continue;
            }
            var err = Parse(text);
            var details = err?["details"] is JsonValue v ? v.ToString() : Str(err, "error") ?? res.StatusCode.ToString();
            log.LogWarning("MetaApi create account failed: {Status} {Details} {Message}", (int)res.StatusCode, details, Str(err, "message"));
            return (null, details);
        }
        return (null, "TIMEOUT");
    }

    /// <summary>(state, connectionStatus), e.g. ("DEPLOYED", "CONNECTED"); nulls on error.</summary>
    public async Task<(string? State, string? Connection)> GetAccountAsync(string id, CancellationToken ct)
    {
        var json = await GetAsync($"{Provisioning}/{id}", ct);
        return (Str(json, "state"), Str(json, "connectionStatus"));
    }

    public Task<bool> DeployAsync(string id, CancellationToken ct) => SendOkAsync(HttpMethod.Post, $"{Provisioning}/{id}/deploy", ct);
    public Task<bool> UndeployAsync(string id, CancellationToken ct) => SendOkAsync(HttpMethod.Post, $"{Provisioning}/{id}/undeploy", ct);
    /// <summary>Removes the account from MetaApi (stops the monthly cost).</summary>
    public Task<bool> DeleteAccountAsync(string id, CancellationToken ct) => SendOkAsync(HttpMethod.Delete, $"{Provisioning}/{id}", ct);

    public async Task<MetaApiAccountInfo?> AccountInfoAsync(string id, CancellationToken ct)
    {
        var j = await GetAsync($"{Client}{id}/account-information", ct);
        if (j is null) return null;
        return new MetaApiAccountInfo(Str(j, "broker") ?? "", Str(j, "currency") ?? "USD", Num(j, "balance"), Num(j, "equity"),
            Str(j, "type") == "ACCOUNT_TRADE_MODE_REAL", Str(j, "name") ?? "");
    }

    public async Task<MetaApiSpec?> SpecAsync(string id, string symbol, CancellationToken ct)
    {
        var j = await GetAsync($"{Client}{id}/symbols/{Uri.EscapeDataString(symbol)}/specification", ct);
        if (j is null) return null;
        return new MetaApiSpec(Num(j, "tickSize"), Num(j, "minVolume"), Num(j, "maxVolume"), Num(j, "volumeStep"),
            (int)Num(j, "digits"), Num(j, "contractSize"));
    }

    public async Task<MetaApiPrice?> PriceAsync(string id, string symbol, CancellationToken ct)
    {
        var j = await GetAsync($"{Client}{id}/symbols/{Uri.EscapeDataString(symbol)}/current-price", ct);
        return j is null ? null : new MetaApiPrice(Num(j, "bid"), Num(j, "ask"), Num(j, "lossTickValue"));
    }

    public async Task<List<MetaApiPosition>> PositionsAsync(string id, CancellationToken ct)
    {
        var list = new List<MetaApiPosition>();
        if (await GetNodeAsync($"{Client}{id}/positions", ct) is JsonArray a)
            foreach (var p in a.OfType<JsonObject>())
                list.Add(new MetaApiPosition(Str(p, "id") ?? "", Str(p, "symbol") ?? "", Str(p, "type") == "POSITION_TYPE_BUY",
                    Num(p, "volume"), Num(p, "stopLoss"), Num(p, "takeProfit"), Str(p, "comment") ?? "", Num(p, "openPrice"), Num(p, "currentPrice")));
        return list;
    }

    public async Task<List<MetaApiOrder>> OrdersAsync(string id, CancellationToken ct)
    {
        var list = new List<MetaApiOrder>();
        if (await GetNodeAsync($"{Client}{id}/orders", ct) is JsonArray a)
            foreach (var o in a.OfType<JsonObject>())
                list.Add(new MetaApiOrder(Str(o, "id") ?? "", Str(o, "symbol") ?? "", Str(o, "type") ?? "", Str(o, "comment") ?? ""));
        return list;
    }

    /// <summary>Sends one trade request (see https://metaapi.cloud/docs/client/models/metatraderTrade/).</summary>
    public async Task<MetaApiResult> TradeAsync(string id, JsonObject trade, CancellationToken ct)
    {
        try
        {
            using var req = Request(HttpMethod.Post, $"{Client}{id}/trade", trade.ToJsonString());
            using var res = await http.SendAsync(req, ct);
            var j = Parse(await res.Content.ReadAsStringAsync(ct));
            var code = Str(j, "stringCode") ?? Str(j, "error") ?? ((int)res.StatusCode).ToString(CultureInfo.InvariantCulture);
            return new MetaApiResult(res.IsSuccessStatusCode && SuccessCodes.Contains(code), code, Str(j, "message") ?? "",
                Str(j, "orderId"), Str(j, "positionId"));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return new MetaApiResult(false, "NETWORK", ex.Message);
        }
    }

    // ---------------------------------------------------------------- helpers

    private HttpRequestMessage Request(HttpMethod method, string url, string? json = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Add("auth-token", Token);
        if (json is not null) req.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return req;
    }

    private async Task<bool> SendOkAsync(HttpMethod method, string url, CancellationToken ct)
    {
        try
        {
            using var req = Request(method, url);
            using var res = await http.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode) log.LogWarning("MetaApi {Method} {Url}: {Status}", method, Hide(url), (int)res.StatusCode);
            return res.IsSuccessStatusCode;
        }
        catch (HttpRequestException ex)
        {
            log.LogWarning(ex, "MetaApi {Method} failed", method);
            return false;
        }
    }

    private async Task<JsonObject?> GetAsync(string url, CancellationToken ct) => await GetNodeAsync(url, ct) as JsonObject;

    private async Task<JsonNode?> GetNodeAsync(string url, CancellationToken ct)
    {
        try
        {
            using var req = Request(HttpMethod.Get, url);
            using var res = await http.SendAsync(req, ct);
            var text = await res.Content.ReadAsStringAsync(ct);
            if (res.IsSuccessStatusCode) return JsonNode.Parse(text);
            log.LogWarning("MetaApi GET {Url}: {Status}", Hide(url), (int)res.StatusCode);
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "MetaApi GET failed");
            return null;
        }
    }

    private static string Hide(string url) => url.Split("/accounts/")[0] + "/accounts/…";

    private static JsonObject? Parse(string text)
    {
        try { return JsonNode.Parse(text) as JsonObject; }
        catch (JsonException) { return null; }
    }

    private static string? Str(JsonObject? j, string name) => j?[name] is JsonValue v ? v.ToString() : null;

    private static double Num(JsonObject? j, string name) =>
        j?[name] is JsonValue v && double.TryParse(v.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
}
