namespace GoldSignal.Web.Services;

/// <summary>
/// Phase 116: the internet here drops some connections to Telegram (SSL reset, connect timeout).
/// When the connection could not even be opened, nothing reached Telegram, so it is safe to try again:
/// up to 3 more tries with a short wait. Other errors are passed on unchanged (no double messages).
/// </summary>
public sealed class ConnectRetryHandler(ILogger<ConnectRetryHandler> log) : DelegatingHandler
{
    private static int _retries, _gaveUp, _totalRetries, _totalGaveUp;
    private static readonly Lock OutageLock = new();
    private static DateTime? _outageStart, _lastFailure;
    private static (DateTime Start, DateTime End)? _pendingOutage, _lastOutage;

    /// <summary>Phase 152: an outage shorter than this is not reported.</summary>
    public static readonly TimeSpan ReportAfter = TimeSpan.FromMinutes(5);

    /// <summary>Phase 153: since the bot started.</summary>
    public static (int Retries, int GaveUp, (DateTime Start, DateTime End)? LastOutage) Totals
    {
        get { lock (OutageLock) return (_totalRetries, _totalGaveUp, _lastOutage); }
    }

    /// <summary>Phase 152: a finished outage of 5+ minutes not yet reported (and forgets it).</summary>
    public static (DateTime Start, DateTime End)? TakeOutage()
    {
        lock (OutageLock) { var o = _pendingOutage; _pendingOutage = null; return o; }
    }

    public static void PutBackOutage((DateTime Start, DateTime End) o)
    {
        lock (OutageLock) _pendingOutage ??= o;
    }

    /// <summary>Phase 152: called after every give-up and every success (time passed in for tests).</summary>
    public static void Record(bool ok, DateTime nowUtc)
    {
        lock (OutageLock)
        {
            if (!ok)
            {
                _outageStart ??= nowUtc;
                _lastFailure = nowUtc;
                _totalGaveUp++;
                return;
            }
            if (_outageStart is { } start)
            {
                if (nowUtc - start >= ReportAfter)
                {
                    _pendingOutage = (start, nowUtc);
                    _lastOutage = (start, nowUtc);
                }
                _outageStart = null;
            }
        }
    }

    /// <summary>For tests.</summary>
    public static void ResetOutage()
    {
        lock (OutageLock) { _outageStart = _lastFailure = null; _pendingOutage = _lastOutage = null; }
    }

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
                var response = await base.SendAsync(request, ct);
                Record(true, DateTime.UtcNow);
                return response;
            }
            catch (HttpRequestException ex) when (attempt > 3 && IsConnectFailure(ex))
            {
                Interlocked.Increment(ref _gaveUp);
                Record(false, DateTime.UtcNow);
                throw;
            }
            catch (HttpRequestException ex) when (attempt <= 3 && IsConnectFailure(ex) && !ct.IsCancellationRequested)
            {
                Interlocked.Increment(ref _retries);
                Interlocked.Increment(ref _totalRetries);
                log.LogInformation("Telegram connection failed ({Error}); try {Attempt} of 3 again", ex.HttpRequestError, attempt);
                await Task.Delay(TimeSpan.FromMilliseconds(400 * attempt), ct);
            }
        }
    }
}
