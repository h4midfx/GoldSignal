using System.Diagnostics;
using System.Text;

namespace GoldSignal.Web.Services;

/// <summary>Phase 143: /net — can this PC reach the services the bot needs right now?</summary>
public static class NetCheck
{
    public static readonly (string Name, string Url, bool Needed)[] Targets =
    [
        ("Telegram", "https://api.telegram.org", true),
        ("TwelveData (قیمت اصلی)", "https://api.twelvedata.com", true),
        ("Yahoo (قیمت پشتیبان)", "https://query1.finance.yahoo.com", false),
        ("تقویم خبر", "https://nfs.faireconomy.media", false),
        ("GitHub (push)", "https://github.com", false),
    ];

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    /// <summary>One line per service: ✅ with the time, or ❌ with the reason.</summary>
    public static string Line(string name, bool ok, long ms, string? error) =>
        ok ? $"✅ {name} — {ms} ms" : $"❌ {name} — {error}";

    public static async Task<string> RunAsync(CancellationToken ct)
    {
        var tasks = Targets.Select(async t =>
        {
            var sw = Stopwatch.StartNew();
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Head, t.Url);
                using var response = await Http.SendAsync(request, ct);
                return (t, ok: true, ms: sw.ElapsedMilliseconds, error: (string?)null); // any answer means the site is reachable
            }
            catch (HttpRequestException ex) { return (t, ok: false, ms: 0L, error: ex.HttpRequestError switch
                {
                    HttpRequestError.NameResolutionError => "نام سایت پیدا نشد (DNS / اینترنت قطع)",
                    HttpRequestError.SecureConnectionError => "اتصال امن قطع شد (فیلتر یا VPN)",
                    HttpRequestError.ConnectionError => "وصل نشد (مسدود یا قطع)",
                    _ => ex.Message,
                }); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return (t, ok: false, ms: 0L, error: "جواب نداد (۸ ثانیه)"); }
        }).ToList();
        var results = await Task.WhenAll(tasks);
        var sb = new StringBuilder("🌐 <b>چک اینترنت ربات</b>\n\n");
        foreach (var r in results) sb.AppendLine(Line(r.t.Name, r.ok, r.ms, r.error));
        var neededDown = results.Where(r => !r.ok && r.t.Needed).Select(r => r.t.Name).ToList();
        var (retries, gaveUp, last) = ConnectRetryHandler.Totals; // Phase 153
        sb.AppendLine($"\n📊 از روشن شدن ربات: {retries} بار وصل دوباره، {gaveUp} بار ناموفق" +
                      (last is { } o ? $"\n📶 آخرین قطعی تلگرام: {o.Start:yyyy-MM-dd HH:mm} تا {o.End:HH:mm} UTC" : ""));
        sb.Append(neededDown.Count == 0
            ? "\n👍 چیزهای لازم برای ربات در دسترس است."
            : $"\n⚠️ {string.Join("، ", neededDown)} در دسترس نیست؛ اینترنت یا VPN این کامپیوتر را چک کنید.");
        return sb.ToString();
    }
}
