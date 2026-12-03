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
            byScore[score] = await Task.Run(() => Backtester.Run(history, copy, ct: ct).Months, ct);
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
