using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace GoldSignal.Web.Services;

/// <summary>
/// Private, hidden panel (Persian) for the castle game player (castle/castle_bot.py). It exists only when
/// CastlePassword is set, only answers the admin chat, and only opens after the admin types that password
/// (the message is deleted right away). Nothing about it appears in any menu, command list or help text.
/// The player runs as its own Python process; this class starts/stops it and talks to it through files in its folder:
/// control.json (we write), status.json and events.jsonl (it writes), castle_bot.pid.
/// </summary>
public sealed class CastleBot(TelegramNotifier tg, BotSettings settings, IOptions<AppOptions> options, IHostEnvironment env,
    ILogger<CastleBot> log) : BackgroundService
{
    private static readonly TimeSpan UnlockTime = TimeSpan.FromMinutes(15);
    private readonly object _lock = new();
    private DateTime _unlockedUntil;
    private long _eventsPos = -1;
    private readonly List<DateTime> _autoStarts = [];
    private bool _gaveUpNoted;

    private AppOptions O => options.Value;
    public bool Enabled => !string.IsNullOrWhiteSpace(O.CastlePassword);
    private long AdminId => long.TryParse(O.TelegramChatId, out var id) ? id : 0;
    private string Folder => Path.GetFullPath(Path.Combine(env.ContentRootPath, O.CastleFolder));
    private string FilePath(string name) => Path.Combine(Folder, name);
    private bool Unlocked { get { lock (_lock) return DateTime.UtcNow < _unlockedUntil; } }

    // ------------------------------------------------------------------ Telegram entry points

    /// <summary>The admin typed something. True when it was the password (then the panel opens).</summary>
    public async Task<bool> HandleTextAsync(long chatId, long messageId, string text, CancellationToken ct)
    {
        if (!Enabled || chatId != AdminId || !string.Equals(text.Trim(), O.CastlePassword.Trim(), StringComparison.OrdinalIgnoreCase))
            return false;
        lock (_lock) _unlockedUntil = DateTime.UtcNow + UnlockTime;
        if (messageId > 0) await tg.CallAsync("deleteMessage", new { chat_id = chatId, message_id = messageId }, ct);
        await tg.SendToAsync(chatId, PanelText(), ct, PanelMarkup(), silent: true);
        return true;
    }

    /// <summary>"cs:…" buttons. Returns the short note for answerCallbackQuery, or null when not ours.</summary>
    public async Task<string?> HandleCallbackAsync(long chatId, string data, long messageId, CancellationToken ct)
    {
        if (!data.StartsWith("cs:")) return null;
        if (!Enabled || chatId != AdminId) return "";
        if (!Unlocked)
        {
            if (messageId > 0) await tg.CallAsync("deleteMessage", new { chat_id = chatId, message_id = messageId }, ct);
            return "🔒";
        }
        lock (_lock) _unlockedUntil = DateTime.UtcNow + UnlockTime; // every tap keeps it open
        string note = "";
        string? extra = null;
        switch (data[3..])
        {
            case "lock":
                lock (_lock) _unlockedUntil = DateTime.MinValue;
                if (messageId > 0) await tg.CallAsync("deleteMessage", new { chat_id = chatId, message_id = messageId }, ct);
                return "🔒";
            case "start":
                SetControl(c => c["run"] = true);
                note = StartPlayer(out var why) ? "🟢 روشن شد" : "❌ " + why;
                await Task.Delay(1500, ct);
                break;
            case "stop":
                SetControl(c => c["run"] = false);
                note = StopPlayer() ? "🔴 خاموش شد" : "خاموش بود";
                break;
            case "pause":
                SetControl(c => c["paused"] = true);
                note = "⏸ از دور بعدی متوقف می‌شود";
                break;
            case "resume":
                SetControl(c => c["paused"] = false);
                note = "▶️ از دور بعدی ادامه می‌دهد";
                break;
            case "atk":
                var on = !(ReadControl().TryGetValue("attack", out var a) && a is false);
                SetControl(c => c["attack"] = !on);
                note = on ? "⛔ حمله خاموش شد" : "⚔️ حمله روشن شد";
                break;
            case "notify":
                var n = Notify();
                SetControl(c => c["notify"] = !n);
                note = n ? "🔕 اعلان‌ها خاموش" : "🔔 اعلان‌ها روشن";
                break;
            case "events":
                extra = RecentEventsText(12);
                break;
        }
        var text = PanelText() + (extra is null ? "" : "\n\n" + extra);
        if (messageId <= 0 || await tg.CallAsync("editMessageText", new
            {
                chat_id = chatId, message_id = messageId, text, parse_mode = "HTML",
                reply_markup = JsonDocument.Parse(PanelMarkup()).RootElement,
            }, ct) is null)
        {
            await tg.SendToAsync(chatId, text, ct, PanelMarkup(), silent: true);
        }
        return note;
    }

    // ------------------------------------------------------------------ background: auto start + notifications

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!Enabled) return;
        try { await Task.Delay(TimeSpan.FromSeconds(20), ct); } catch (OperationCanceledException) { return; }
        while (!ct.IsCancellationRequested)
        {
            try
            {
                KeepRunning();
                await SendNewEventsAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "Castle check failed");
            }
            try { await Task.Delay(TimeSpan.FromSeconds(30), ct); } catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>Starts the player when it should run but does not (app start, crash). Gives up after 3 tries in 30 minutes.</summary>
    private void KeepRunning()
    {
        var wanted = ReadControl().TryGetValue("run", out var r) ? r is true : O.CastleAutoStart;
        if (!wanted || IsRunning() || !File.Exists(FilePath("castle_bot.py"))) return;
        var now = DateTime.UtcNow;
        _autoStarts.RemoveAll(t => now - t > TimeSpan.FromMinutes(30));
        if (_autoStarts.Count >= 3)
        {
            if (!_gaveUpNoted)
            {
                _gaveUpNoted = true;
                _ = tg.SendToAsync(AdminId, "⚠️ <b>ربات قلعه</b> چند بار پشت هم بسته شد و دیگر خودکار روشن نمی‌شود. " +
                                            "«📜 آخرین کارها» را در پنل ببینید.", CancellationToken.None, silent: true);
            }
            return;
        }
        _autoStarts.Add(now);
        _gaveUpNoted = false;
        if (!StartPlayer(out var why)) log.LogWarning("Castle player did not start: {Why}", why);
    }

    private async Task SendNewEventsAsync(CancellationToken ct)
    {
        var path = FilePath("events.jsonl");
        if (!File.Exists(path)) { _eventsPos = 0; return; }
        var length = new FileInfo(path).Length;
        if (_eventsPos < 0 || length < _eventsPos) { _eventsPos = length; return; } // first look / file was reset: don't resend old ones
        if (length == _eventsPos) return;
        string chunk;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            fs.Seek(_eventsPos, SeekOrigin.Begin);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            chunk = await reader.ReadToEndAsync(ct);
        }
        var lastNewline = chunk.LastIndexOf('\n');
        if (lastNewline < 0) return; // a line is still being written
        _eventsPos += Encoding.UTF8.GetByteCount(chunk[..(lastNewline + 1)]);
        if (!Notify()) return;
        foreach (var line in chunk[..lastNewline].Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (EventText(line, withTime: false) is { } text && !line.Contains("\"kind\": \"train\""))
                await tg.SendToAsync(AdminId, text, ct, silent: true);
        }
    }

    // ------------------------------------------------------------------ process

    public bool IsRunning() => RunningProcess() is not null;

    private Process? RunningProcess()
    {
        try
        {
            if (!int.TryParse(File.ReadAllText(FilePath("castle_bot.pid")).Trim(), out var pid)) return null;
            var p = Process.GetProcessById(pid);
            return !p.HasExited && p.ProcessName.Contains("python", StringComparison.OrdinalIgnoreCase) ? p : null;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private bool StartPlayer(out string why)
    {
        why = "";
        if (IsRunning()) return true;
        if (!File.Exists(FilePath("castle_bot.py"))) { why = "پوشهٔ castle پیدا نشد"; return false; }
        if (!File.Exists(FilePath("secrets_local.py"))) { why = "فایل secrets_local.py نیست"; return false; }
        try
        {
            var psi = new ProcessStartInfo(O.CastlePython) { WorkingDirectory = Folder, UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add("castle_bot.py");
            psi.ArgumentList.Add("--quiet");
            Process.Start(psi);
            log.LogInformation("Castle player started");
            return true;
        }
        catch (Exception ex)
        {
            why = "پایتون اجرا نشد";
            log.LogWarning(ex, "Could not start the castle player");
            return false;
        }
    }

    private bool StopPlayer()
    {
        if (RunningProcess() is not { } p) return false;
        try { p.Kill(); p.WaitForExit(5000); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        try { File.Delete(FilePath("castle_bot.pid")); } catch (IOException) { }
        return true;
    }

    // ------------------------------------------------------------------ control.json

    private Dictionary<string, object?> ReadControl()
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(FilePath("control.json")));
            return doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => (object?)(p.Value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => p.Value.ToString(),
            }));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private void SetControl(Action<Dictionary<string, object?>> change)
    {
        lock (_lock)
        {
            var c = ReadControl();
            change(c);
            var tmp = FilePath("control.json.tmp");
            File.WriteAllText(tmp, JsonSerializer.Serialize(c));
            File.Move(tmp, FilePath("control.json"), overwrite: true);
        }
    }

    private bool Notify() => !(ReadControl().TryGetValue("notify", out var n) && n is false);

    // ------------------------------------------------------------------ texts (Persian)

    internal static readonly Dictionary<string, string> Fa = new()
    {
        ["vikings"] = "وایکینگ", ["cavalry"] = "اسب‌سوار", ["swordsman"] = "شمشیرزن", ["archer"] = "کماندار",
        ["eagle-eye"] = "عقاب نظر", ["soldier"] = "سرباز", ["horse-rider"] = "اسب‌سوار", ["young-archer"] = "کماندار جوان",
        ["spearman"] = "نیزه‌دار", ["hound"] = "سگ شکاری", ["spy"] = "جاسوس", ["scout"] = "دیده‌بان",
        ["castel"] = "قلعه", ["barracks"] = "سربازخانه", ["hospital"] = "بیمارستان", ["wall"] = "دیوار",
        ["research"] = "پژوهشگاه", ["alliance"] = "اتحاد", ["hideout"] = "مخفیگاه", ["camp"] = "اردوگاه",
        ["iron"] = "آهن", ["wood"] = "چوب", ["stone"] = "سنگ", ["food"] = "غذا", ["gold"] = "طلا",
    };

    private static string F(string key) => Fa.TryGetValue(key, out var v) ? v : key;
    private static string N(double v) => v.ToString("N0", CultureInfo.InvariantCulture);
    private static string H(string s) => WebUtility.HtmlEncode(s);

    private string LocalTime(string? iso) =>
        DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)
            ? settings.Time(t) : "؟";

    public string PanelText()
    {
        var sb = new StringBuilder("🏰 <b>پنل قلعه</b>\n\n");
        var running = IsRunning();
        var ctrl = ReadControl();
        var paused = ctrl.TryGetValue("paused", out var p) && p is true;
        var attackOn = !(ctrl.TryGetValue("attack", out var a) && a is false);
        sb.AppendLine("ربات: " + (!running ? "🔴 خاموش" : paused ? "⏸ متوقف موقت" : "🟢 در حال بازی"));
        sb.AppendLine("حمله: " + (attackOn ? "⚔️ روشن" : "⛔ خاموش") + " | اعلان‌ها: " + (Notify() ? "🔔" : "🔕"));
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(FilePath("status.json")));
            var s = doc.RootElement;
            if (s.TryGetProperty("dry_run", out var dry) && dry.GetBoolean()) sb.AppendLine("🧪 حالت آزمایشی (کاری انجام نمی‌دهد)");
            sb.AppendLine($"🕐 آخرین بررسی: {LocalTime(s.GetProperty("time").GetString())}\n");
            sb.AppendLine($"⚡ قدرت: <b>{N(s.GetProperty("power").GetDouble())}</b> | 🔋 استامینا: {s.GetProperty("stamina").GetInt32()}");
            if (s.TryGetProperty("castle_level", out var cl) && cl.ValueKind == JsonValueKind.Number)
                sb.AppendLine($"🏰 سطح قلعه: {cl.GetInt32()}");
            sb.AppendLine($"🦅 قدرت عقاب نظر در قلعه: {N(s.GetProperty("eagle_power").GetDouble())}");
            var home = s.GetProperty("home").EnumerateObject().Select(x => $"{F(x.Name)} {N(x.Value.GetDouble())}").ToList();
            sb.AppendLine("🏠 نیرو در قلعه: " + (home.Count == 0 ? "هیچ (همه بیرون)" : string.Join("، ", home)));
            var m = s.GetProperty("marches");
            sb.AppendLine($"🚩 لشکرکشی: {m.GetProperty("used_capacity").GetInt32()} از {m.GetProperty("capacity").GetInt32()}");
            var inj = s.GetProperty("injured");
            if (inj.TryGetProperty("used_capacity", out var iu))
                sb.AppendLine($"🏥 زخمی: {iu.GetInt32()} از {inj.GetProperty("capacity").GetInt32()}");
            var res = s.GetProperty("resources").EnumerateObject()
                .Where(x => x.Name != "scroll").Select(x => $"{F(x.Name)} {N(x.Value.GetDouble())}");
            sb.AppendLine("💰 " + string.Join(" | ", res));
            foreach (var t in s.GetProperty("training").EnumerateArray())
                sb.AppendLine($"🏹 {F(t.GetProperty("structure").GetString()!.Split('-')[0])}: {t.GetProperty("number")} سرباز تا {LocalTime(t.GetProperty("end_at").GetString())}");
            foreach (var u in s.GetProperty("upgrading").EnumerateArray())
                sb.AppendLine($"🏗 {F(u.GetProperty("structure").GetString()!.Split('-')[0])} ← سطح {u.GetProperty("level")} تا {LocalTime(u.GetProperty("end_at").GetString())}");
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException or UnauthorizedAccessException)
        {
            sb.AppendLine("\nهنوز گزارشی از بازی نیست.");
        }
        sb.AppendLine("\n<i>قانون‌ها: فقط عقاب نظر آموزش (حداکثر). همهٔ حمله‌ها (وایکینگ و اسب‌سوار) فقط با عقاب نظر؛ ۷۰٪ قدرت دشمن کافی است.</i>");
        return sb.ToString();
    }

    private string PanelMarkup()
    {
        var ctrl = ReadControl();
        var running = IsRunning();
        var paused = ctrl.TryGetValue("paused", out var p) && p is true;
        var attackOn = !(ctrl.TryGetValue("attack", out var a) && a is false);
        object B(string text, string d) => new { text, callback_data = "cs:" + d };
        return JsonSerializer.Serialize(new
        {
            inline_keyboard = new[]
            {
                new[] { B("🔄 تازه کردن", "refresh"), B("📜 آخرین کارها", "events") },
                new[] { paused ? B("▶️ ادامه", "resume") : B("⏸ توقف موقت", "pause"), attackOn ? B("⛔ خاموش کردن حمله", "atk") : B("⚔️ روشن کردن حمله", "atk") },
                new[] { running ? B("🔴 خاموش کردن ربات", "stop") : B("🟢 روشن کردن ربات", "start") },
                new[] { Notify() ? B("🔕 خاموش کردن اعلان", "notify") : B("🔔 روشن کردن اعلان", "notify"), B("🔒 قفل و پنهان", "lock") },
            },
        });
    }

    private string RecentEventsText(int count)
    {
        var path = FilePath("events.jsonl");
        if (!File.Exists(path)) return "📜 هنوز کاری ثبت نشده.";
        string[] lines;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var reader = new StreamReader(fs, Encoding.UTF8))
            lines = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var texts = lines.TakeLast(count * 2).Select(l => EventText(l, withTime: true)).OfType<string>().TakeLast(count).ToList();
        return texts.Count == 0 ? "📜 هنوز کاری ثبت نشده." : "📜 <b>آخرین کارها</b>\n" + string.Join("\n", texts);
    }

    /// <summary>One line of events.jsonl in Persian, or null when it can't be read.</summary>
    public string? EventText(string line, bool withTime)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var e = doc.RootElement;
            var when = withTime ? LocalTime(e.GetProperty("time").GetString()) + " " : "";
            string Str(string k) => e.TryGetProperty(k, out var v) ? v.ToString() : "";
            switch (Str("kind"))
            {
                case "attack":
                    var troops = e.TryGetProperty("troops", out var tr)
                        ? string.Join("، ", tr.EnumerateArray().Select(t => $"{N(t.GetProperty("number").GetDouble())} {F(t.GetProperty("slug").GetString()!)}"))
                        : "";
                    return withTime
                        ? $"{when}⚔️ حمله به {F(Str("target"))} سطح {Str("level")}"
                        : $"⚔️ <b>حمله به {F(Str("target"))} سطح {Str("level")}</b>\n" +
                          $"قدرت من {N(e.GetProperty("power").GetDouble())} — دشمن {N(e.GetProperty("enemy").GetDouble())}\n" +
                          $"نیرو: {H(troops)}\nزمان رسیدن: حدود {Str("minutes")} دقیقه";
                case "upgrade":
                    return $"{when}🏗 {F(Str("building"))} به سطح {Str("level")} ارتقا رفت";
                case "train":
                    return $"{when}🏹 {Str("number")} {F(Str("unit"))} در حال آموزش";
                case "started":
                    return $"{when}▶️ ربات قلعه روشن شد";
                case "error":
                    return $"{when}⚠️ ربات قلعه: {H(Str("text"))}";
                default:
                    return null;
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }
}
