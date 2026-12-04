namespace GoldSignal.Web.Services;

/// <summary>
/// Phase 116: the internet here drops some connections to Telegram (SSL reset, connect timeout).
/// When the connection could not even be opened, nothing reached Telegram, so it is safe to try again:
/// up to 3 more tries with a short wait. Other errors are passed on unchanged (no double messages).
/// </summary>
public sealed class ConnectRetryHandler(ILogger<ConnectRetryHandler> log) : DelegatingHandler
{
    public static bool IsConnectFailure(HttpRequestException ex) =>
        ex.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError or HttpRequestError.NameResolutionError;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await base.SendAsync(request, ct);
            }
            catch (HttpRequestException ex) when (attempt <= 3 && IsConnectFailure(ex) && !ct.IsCancellationRequested)
            {
                log.LogInformation("Telegram connection failed ({Error}); try {Attempt} of 3 again", ex.HttpRequestError, attempt);
                await Task.Delay(TimeSpan.FromMilliseconds(400 * attempt), ct);
            }
        }
    }
}
