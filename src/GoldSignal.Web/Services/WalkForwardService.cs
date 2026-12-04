using System.Globalization;
using System.Text;
using System.Text.Json;
using GoldSignal.Core;
using Microsoft.Extensions.Options;

namespace GoldSignal.Web.Services;

/// <summary>
/// Phase 32: once a month (and from the 🔬 button) backtests the strategy with several minimum scores and runs the
/// walk-forward check (<see cref="WalkForward"/>). The admin gets the result; when another score is clearly better
/// there is one button to switch. Nothing changes without that button.
/// </summary>
public sealed class WalkForwardService(
    BacktestService backtest, TelegramNotifier notifier, BotSettings settings, IOptions<AppOptions> options, ILogger<WalkForwardService> log)
{
    private int _running;
    public WalkForwardResult? Last { get; private set; }
    /// <summary>The trades of the current score's run (for the weak-setup check), newest year only.</summary>
    private IReadOnlyList<Signal>? _trades;

    /// <summary>Starts a check in the background. False when one is already running.</summary>
    public bool Start()
    {
        if (Interlocked.Exchange(ref _running, 1) == 1) return false;
        _ = Task.Run(async () =>
        {
            try
            {
                var result = await RunAsync(CancellationToken.None);
                Last = result;
                await notifier.SendTextAsync(Text(result), CancellationToken.None, Markup(result));
                // Phase 39: the same run also shows which sessions / weekdays keep losing.
                var (weakText, weakMarkup) = WeakView();
                if (WeakSetups.Find(Trades()).Count > 0) await notifier.SendTextAsync(weakText, CancellationToken.None, weakMarkup);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Walk-forward check failed");
                await notifier.SendTextAsync("❌ چک ماهانهٔ استراتژی ناموفق بود: " + System.Net.WebUtility.HtmlEncode(ex.Message), CancellationToken.None);
            }
            finally { Interlocked.Exchange(ref _running, 0); }
        });
        return true;
    }

    private async Task<WalkForwardResult> RunAsync(CancellationToken ct)
    {
        var history = await backtest.LoadHistoryAsync();
        var current = options.Value.Signals.MinScore;
        var byScore = new Dictionary<int, IReadOnlyList<MonthStat>>();
        foreach (var score in WalkForward.Candidates(current))
        {
            var copy = Copy(options.Value.Signals);
            copy.MinScore = score;
            var run = await Task.Run(() => Backtester.Run(history, copy, ct: ct), ct);
            byScore[score] = run.Months;
            if (score == current) _trades = run.Trades.Where(t => t.CreatedUtc > run.ToUtc.AddYears(-1)).ToList();
            log.LogInformation("Walk-forward: score {Score} done", score);
        }
        return WalkForward.Evaluate(byScore, current);
    }

    private static SignalSettings Copy(SignalSettings s) =>
        JsonSerializer.Deserialize<SignalSettings>(JsonSerializer.Serialize(s))!;

    public static string Text(WalkForwardResult r)
    {
        static string F(double x) => (x >= 0 ? "+" : "") + x.ToString("0.#", CultureInfo.InvariantCulture) + "R";
        var sb = new StringBuilder("🔬 <b>چک ماهانهٔ استراتژی (walk-forward)</b>\n");
        sb.AppendLine($"حداقل امتیاز الان: <b>{r.Current}</b>");
        sb.AppendLine($"\nروی {r.Months.Count} ماهی که تست ندیده بود:");
        sb.AppendLine($"• همیشه بهترین امتیاز ۶ ماه قبل: <b>{F(r.WalkR)}</b>");
        sb.AppendLine($"• امتیاز فعلی {r.Current}: <b>{F(r.CurrentR)}</b>");
        sb.AppendLine("\n۶ ماه اخیر با هر امتیاز:");
        foreach (var (score, rr) in r.RecentByScore)
            sb.AppendLine($"{(score == r.Current ? "▶️" : score == r.Recommended ? "⭐" : "•")} {score}: {F(rr)}");
        sb.AppendLine(r.Switch
            ? $"\n💡 <b>پیشنهاد: امتیاز را به {r.Recommended} عوض کنید</b> ({F(r.RecommendedRecentR)} به جای {F(r.CurrentRecentR)} در ۶ ماه اخیر)."
            : "\n✅ امتیاز فعلی خوب است؛ تغییری لازم نیست.");
        sb.Append("<i>نتیجهٔ گذشته تضمین آینده نیست. هزینهٔ معامله حساب شده.</i>");
        return sb.ToString();
    }

    public static string? Markup(WalkForwardResult r) => !r.Switch ? null : JsonSerializer.Serialize(new
    {
        inline_keyboard = new[]
        {
            new[]
            {
                new { text = $"✅ امتیاز {r.Recommended} را بگذار", callback_data = $"cmd:/walkforward apply {r.Recommended}" },
                new { text = $"❌ همان {r.Current} بماند", callback_data = "cmd:/walkforward keep" },
            },
        },
    });

    /// <summary>Trades for the weak-setup check: the last monthly run, else the last backtest (newest 12 months).</summary>
    private IReadOnlyList<Signal> Trades()
    {
        if (_trades is { Count: > 0 } t) return t;
        if (backtest.Result is { } r) return r.Trades.Where(x => x.CreatedUtc > r.ToUtc.AddYears(-1)).ToList();
        return [];
    }

    /// <summary>📊 → «🧹 ستاپ‌های ضعیف»: results per session and weekday, block buttons for weak ones, unblock for blocked.</summary>
    public (string Text, string Markup) WeakView()
    {
        var trades = Trades();
        var groups = WeakSetups.Groups(trades);
        var weak = WeakSetups.Find(trades);
        var blocked = settings.BlockedGroups;
        var sb = new StringBuilder("🧹 <b>ستاپ‌های ضعیف</b> (بک‌تست ۱۲ ماه اخیر)\n");
        if (groups.Count == 0) sb.AppendLine("هنوز بک‌تستی نیست. 📊 → «🧪 اجرای بک‌تست» یا «🔬 چک ماهانه» را بزنید.");
        foreach (var g in groups.Where(g => !g.Key.StartsWith("side:", StringComparison.Ordinal)))
            sb.AppendLine($"{(blocked.Contains(g.Key) ? "⛔" : weak.Contains(g) ? "⚠️" : "•")} {g.Label}: {g.Trades} معامله، {g.WinRate.ToString("0", CultureInfo.InvariantCulture)}٪ برد، <b>{WeakSetups.R(g.TotalR)}</b>");
        sb.AppendLine(weak.Count == 0 ? "\n✅ گروه ضعیفی پیدا نشد (حداقل ۱۵ معامله و ۳R- یا بدتر)." : "\n⚠️ = پیشنهاد بستن. ⛔ = بسته (سیگنال‌هایش فرستاده نمی‌شود).");
        sb.Append("<i>بستن فقط وقتی معنی دارد که ضعف ادامه داشته باشد؛ ماهانه دوباره چک می‌شود.</i>");
        var rows = weak.Where(g => !blocked.Contains(g.Key)).Take(6)
            .Select(g => new object[] { new { text = $"⛔ بستن: {g.Label}", callback_data = $"cmd:/weak block {g.Key}" } })
            .Concat(blocked.Take(6).Select(k => new object[] { new { text = $"✅ باز کردن: {WeakSetups.Label(k)}", callback_data = $"cmd:/weak unblock {k}" } }))
            .ToList();
        return (sb.ToString(), JsonSerializer.Serialize(new { inline_keyboard = rows }));
    }

    /// <summary>/weak · /weak block session:NewYork · /weak unblock session:NewYork.</summary>
    public (string Text, string Markup) WeakCommand(string text)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 3 && parts[1] is "block" or "unblock" && System.Text.RegularExpressions.Regex.IsMatch(parts[2], "^(session|day):[A-Za-z]{3,8}$"))
        {
            settings.SetBlocked(parts[2], parts[1] == "block");
            var (t, m) = WeakView();
            return ((parts[1] == "block" ? $"⛔ {WeakSetups.Label(parts[2])} بسته شد.\n\n" : $"✅ {WeakSetups.Label(parts[2])} دوباره باز شد.\n\n") + t, m);
        }
        return WeakView();
    }

    /// <summary>/walkforward (run now) · /walkforward apply 75 · /walkforward keep.</summary>
    public string Command(string text)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 3 && parts[1] == "apply" && int.TryParse(parts[2], out var score) && score is >= 40 and <= 95)
        {
            var old = options.Value.Signals.MinScore;
            settings.SetMinScore(score);
            return $"✅ حداقل امتیاز از {old} به <b>{score}</b> عوض شد (از سیگنال بعدی). برگرداندن: <code>/walkforward apply {old}</code>";
        }
        if (parts.Length == 2 && parts[1] == "keep") return $"👍 امتیاز {options.Value.Signals.MinScore} می‌ماند.";
        return Start()
            ? "🔬 چک استراتژی شروع شد (چند بک‌تست، چند دقیقه طول می‌کشد). نتیجه را می‌فرستم."
            : "⏳ چک استراتژی همین حالا در حال اجراست.";
    }
}
