namespace GoldSignal.Web.Services;

/// <summary>
/// Phase 116: the internet here drops some connections to Telegram (SSL reset, connect timeout).
/// When the connection could not even be opened, nothing reached Telegram, so it is safe to try again:
/// up to 3 more tries with a short wait. Other errors are passed on unchanged (no double messages).
/// </summary>
public sealed class ConnectRetryHandler(ILogger<ConnectRetryHandler> log) : DelegatingHandler
{
    private static int _retries, _gaveUp;

    /// <summary>Phase 118: retries and give-ups since the last call (the daily admin report reads and clears them).</summary>
    public static (int Retries, int GaveUp) TakeStats() => (Interlocked.Exchange(ref _retries, 0), Interlocked.Exchange(ref _gaveUp, 0));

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
            catch (HttpRequestException ex) when (attempt > 3 && IsConnectFailure(ex))
            {
                Interlocked.Increment(ref _gaveUp);
                throw;
            }
            catch (HttpRequestException ex) when (attempt <= 3 && IsConnectFailure(ex) && !ct.IsCancellationRequested)
            {
                Interlocked.Increment(ref _retries);
                log.LogInformation("Telegram connection failed ({Error}); try {Attempt} of 3 again", ex.HttpRequestError, attempt);
                await Task.Delay(TimeSpan.FromMilliseconds(400 * attempt), ct);
            }
        }
    }
}
