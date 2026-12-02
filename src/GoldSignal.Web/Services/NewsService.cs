using System.Globalization;
using System.Text.Json;
using GoldSignal.Core;
using Microsoft.Extensions.Options;

namespace GoldSignal.Web.Services;

/// <summary>
/// This week's economic calendar from the free Forex Factory feed.
/// Downloaded at most once an hour and kept on disk, so a failed download keeps the last copy.
/// </summary>
public sealed class NewsService(HttpClient http, IOptions<AppOptions> options, ILogger<NewsService> log)
{
    private const string FeedUrl = "https://nfs.faireconomy.media/ff_calendar_thisweek.json";
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IReadOnlyList<NewsEvent> _events = [];
    private DateTime _fetchedUtc = DateTime.MinValue;

    public IReadOnlyList<NewsEvent> Events => _events;
    public DateTime FetchedUtc => _fetchedUtc;

    private string CachePath => Path.Combine(options.Value.DataFolder, "news.json");

    public async Task<IReadOnlyList<NewsEvent>> GetEventsAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_events.Count == 0 && File.Exists(CachePath))
            {
                _events = Parse(await File.ReadAllTextAsync(CachePath, ct));
                _fetchedUtc = File.GetLastWriteTimeUtc(CachePath);
            }
            if (DateTime.UtcNow - _fetchedUtc < TimeSpan.FromHours(1)) return _events;

            try
            {
                var json = await http.GetStringAsync(FeedUrl, ct);
                _events = Parse(json);
                _fetchedUtc = DateTime.UtcNow;
                Directory.CreateDirectory(options.Value.DataFolder);
                await File.WriteAllTextAsync(CachePath, json, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "Could not download the news calendar; using the saved copy");
                _fetchedUtc = DateTime.UtcNow.AddMinutes(-45); // try again in 15 minutes
            }
            return _events;
        }
        finally
        {
            _gate.Release();
        }
    }

    internal static List<NewsEvent> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<NewsEvent>();
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var date = e.GetProperty("date").GetString();
            if (!DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.None, out var when)) continue;
            list.Add(new NewsEvent(
                when.UtcDateTime,
                Str(e, "country") ?? "",
                Str(e, "title") ?? "",
                Str(e, "impact") ?? "",
                Str(e, "forecast"),
                Str(e, "previous")));
        }
        return list.OrderBy(x => x.TimeUtc).ToList();
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
}
