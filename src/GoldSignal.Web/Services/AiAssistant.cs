using System.Globalization;
using System.Text;
using Anthropic;
using Anthropic.Models.Beta;
using Anthropic.Models.Beta.Messages;
using GoldSignal.Core;
using Microsoft.Extensions.Options;

namespace GoldSignal.Web.Services;

/// <summary>
/// Phase 65: the 🧠 AI assistant (Claude). Its own place in the bot, apart from the signals:
/// • Chat: members ask anything about gold, trading, the bot's signals; the answer knows the live market
///   (price, H1/H4 trend, open signals, the next big USD news). A few questions a day (more for VIP).
/// • News analysis: ~30 minutes before every high-impact USD event, Claude (with web search for the forecast and the
///   market mood) explains what could happen to gold at news time. Members get a silent note with a button; the text
///   waits in 🧠 → «📰 تحلیل خبر».
/// Needs "AnthropicApiKey" in appsettings.Local.json; without it the whole feature stays hidden.
/// It never sends signals and is never financial advice.
/// </summary>
public sealed class AiAssistant(IOptions<AppOptions> options, MarketState market, SignalStore signals, NewsService news, BotSettings settings,
    ILogger<AiAssistant> log)
{
    public const string Model = "claude-opus-5-5";
    private const int MaxTurns = 10; // remembered questions + answers per user

    private readonly object _lock = new();
    private AnthropicClient? _client;
    private readonly Dictionary<long, List<(bool User, string Text)>> _history = [];
    private readonly HashSet<long> _chatting = [];
    private readonly Dictionary<long, (string Day, int Count)> _used = [];
    private NewsAnalysis? _lastAnalysis;

    public sealed record NewsAnalysis(DateTime EventUtc, string Title, string Fa, string En, DateTime MadeUtc);

    public bool Enabled => !string.IsNullOrWhiteSpace(options.Value.AnthropicApiKey);

    private AnthropicClient Client
    {
        get
        {
            lock (_lock) return _client ??= new AnthropicClient { ApiKey = options.Value.AnthropicApiKey };
        }
    }

    // ---------------------------------------------------------------- chat mode

    public void StartChat(long chatId) { lock (_lock) _chatting.Add(chatId); }
    public void StopChat(long chatId) { lock (_lock) { _chatting.Remove(chatId); _history.Remove(chatId); } }
    public bool IsChatting(long chatId) { lock (_lock) return _chatting.Contains(chatId); }

    /// <summary>Questions left today (UTC day) for this user.</summary>
    public int Left(long chatId, int dailyLimit)
    {
        var day = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        lock (_lock) return _used.TryGetValue(chatId, out var u) && u.Day == day ? Math.Max(0, dailyLimit - u.Count) : dailyLimit;
    }

    private void Count(long chatId)
    {
        var day = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        lock (_lock) _used[chatId] = _used.TryGetValue(chatId, out var u) && u.Day == day ? (day, u.Count + 1) : (day, 1);
    }

    private const string ChatSystem =
        "You are the AI assistant inside GoldSignal, a Telegram bot that sends XAUUSD (gold) trade signals made with " +
        "Smart Money Concepts on the 15-minute chart (H1/H4 trend, liquidity sweeps, order blocks, fair value gaps; three " +
        "take-profits: close 50% at TP1 and move the stop to entry, 30% at TP2, the rest at TP3). The bot also sends one " +
        "crypto market's signals when the admin turns it on.\n" +
        "Your users are mostly retail traders from Afghanistan and Iran. Answer in the language the user writes in: Dari " +
        "(Afghan Persian, use Afghan words such as دالر), Pashto, or English. If the user's language setting is given, prefer it. Keep answers short and clear for a phone screen: a few " +
        "short paragraphs or bullet points, no tables, no Markdown headings. You may use <b>bold</b> (Telegram HTML); " +
        "never use other HTML tags, and never use * or # for formatting.\n" +
        "You explain trading, risk management, the market situation and the bot's signals. You do not invent signals, " +
        "entry prices or targets, and you do not promise profit. When asked whether to buy or sell now, explain the " +
        "current picture from the market data you are given, both scenarios, and that the user decides; mention the " +
        "1% risk rule. If the market data does not contain something, say you don't know rather than guessing a number. " +
        "You are not a licensed financial advisor; say so briefly only when someone asks for personal financial advice.";

    /// <summary>The user's question → Claude's answer (Telegram HTML), or a short error in the user's language.</summary>
    public async Task<string> AskAsync(long chatId, string lang, string question, CancellationToken ct, byte[]? image = null)
    {
        List<(bool User, string Text)> past;
        lock (_lock) past = _history.TryGetValue(chatId, out var h) ? [.. h] : [];
        var messages = new List<BetaMessageParam>();
        foreach (var (user, text) in past)
            messages.Add(user ? new BetaUserMessageParam { Content = text } : new BetaAssistantMessageParam { Content = text });
        // The live market goes with the new question (not in the system prompt, so the system prompt stays cached).
        var langName = lang switch { "en" => "English", "ps" => "Pashto", _ => "Dari" };
        var prompt = $"<market_now>\n{MarketContext(DateTime.UtcNow)}\n</market_now>\n<user_language>{langName}</user_language>\n\n{question}";
        if (image is null) messages.Add(new BetaUserMessageParam { Content = prompt });
        else
        {
            // Phase 69: a chart screenshot. Comment on what is visible; never invent a signal from it.
            messages.Add(new BetaUserMessageParam
            {
                Content = new List<BetaContentBlockParam>
                {
                    new BetaImageBlockParam { Source = new BetaBase64ImageSource { Data = Convert.ToBase64String(image), MediaType = "image/jpeg" } },
                    new BetaTextBlockParam { Text = prompt + "\n\n(The user sent this chart screenshot. Describe the trend, structure, key levels and risks you can see, " +
                        "compare with the live data if it is gold, and remind them it is an opinion, not a signal.)" },
                },
            });
            question = "[chart screenshot] " + question;
        }
        var answer = await CallAsync(ChatSystem, messages, Effort.Low, webSearch: false, ct);
        if (answer is null)
            return lang == "en" ? "❌ The AI could not answer right now. Please try again in a minute." : "❌ هوش مصنوعی الان جواب نداد. یک دقیقه بعد دوباره امتحان کنید.";
        Count(chatId);
        lock (_lock)
        {
            if (!_history.TryGetValue(chatId, out var h)) _history[chatId] = h = [];
            h.Add((true, question));
            h.Add((false, answer));
            while (h.Count > MaxTurns * 2) h.RemoveRange(0, 2);
        }
        return CleanHtml(answer);
    }

    // ---------------------------------------------------------------- news analysis

    public NewsAnalysis? LastAnalysis { get { lock (_lock) return _lastAnalysis; } }

    private const string NewsSystem =
        "You are a gold (XAUUSD) market analyst for retail traders. A high-impact USD news release is about 30 minutes away. " +
        "Use web search to find the consensus forecast, the previous value, and what the market currently expects (Fed " +
        "expectations, dollar index, yields), then combine it with the live gold data you are given.\n" +
        "Write a short analysis for a phone screen with these parts: 1) what the news is and why it moves gold; " +
        "2) where gold is now (price, trend, nearby levels from the data); 3) scenario if the number is stronger than " +
        "expected (good for the dollar → usually gold down) and if weaker (usually gold up), with rough ranges based on " +
        "the usual move size; 4) a practical note: spreads widen, avoid entering in the first minutes, keep the stop loss. " +
        "No promises, no exact entry signals. Use <b>bold</b> for the part titles only; no other HTML, no Markdown, no tables.\n" +
        "Write it twice: first in Dari (Afghan Persian, use دالر), then a line containing only =====EN=====, then the same in English.";

    /// <summary>Makes (once per event) the pre-news analysis in Dari and English. Null if the AI is off or failed.</summary>
    public async Task<NewsAnalysis?> AnalyzeNewsAsync(NewsEvent e, CancellationToken ct)
    {
        if (!Enabled) return null;
        lock (_lock)
            if (_lastAnalysis is { } last && last.EventUtc == e.TimeUtc && last.Title == e.Title) return last;
        var prompt = $"<news>\n{e.Title} ({e.Currency}, high impact) at {e.TimeUtc:yyyy-MM-dd HH:mm} UTC" +
                     (e.Forecast is not null ? $"\nForecast: {e.Forecast}, previous: {e.Previous ?? "?"}" : "") +
                     $"\n</news>\n<market_now>\n{MarketContext(DateTime.UtcNow)}\n</market_now>";
        var text = await CallAsync(NewsSystem, [new BetaUserMessageParam { Content = prompt }], Effort.Medium, webSearch: true, ct);
        if (text is null) return null;
        var parts = text.Split("=====EN=====", 2);
        var analysis = new NewsAnalysis(e.TimeUtc, e.Title, CleanHtml(parts[0].Trim()), CleanHtml(parts.Length > 1 ? parts[1].Trim() : parts[0].Trim()), DateTime.UtcNow);
        lock (_lock) _lastAnalysis = analysis;
        return analysis;
    }

    // ---------------------------------------------------------------- Phase 67: why this signal

    private readonly Dictionary<(long Id, string Lang), string> _why = [];

    /// <summary>Plain-words explanation of a signal (cached per signal and language).</summary>
    public async Task<string?> ExplainSignalAsync(Signal s, string lang, CancellationToken ct)
    {
        lock (_lock) if (_why.TryGetValue((s.Id, lang), out var cached)) return cached;
        var langName = lang switch { "en" => "English", "ps" => "Pashto", _ => "Dari (Afghan Persian)" };
        var prompt = $"<signal>\n{SignalTexts.DisplayMarket(s)} {(s.Side == Side.Buy ? "BUY" : "SELL")} {s.OrderType}, entry {s.Entry}, stop {s.StopLoss}, " +
                     $"TP1 {s.Tp1}, TP2 {s.Tp2}, TP3 {s.Tp3}, score {s.Score}/100, reasons (codes of the SMC engine): {string.Join(", ", s.Reasons)}\n</signal>\n" +
                     $"<market_now>\n{MarketContext(DateTime.UtcNow)}\n</market_now>\n\n" +
                     $"Explain this signal to a beginner in {langName}: why the bot took it (what each reason means in simple words), " +
                     "where the trade idea is wrong (the stop), how the targets are managed, and what could go against it. " +
                     "Short: at most 8 short lines. Do not add new levels or change the signal.";
        var text = await CallAsync(ChatSystem, [new BetaUserMessageParam { Content = prompt }], Effort.Low, webSearch: false, ct);
        if (text is null) return null;
        text = CleanHtml(text);
        lock (_lock)
        {
            if (_why.Count > 200) _why.Clear();
            _why[(s.Id, lang)] = text;
        }
        return text;
    }

    // ---------------------------------------------------------------- Phase 68: weekly outlook

    public sealed record Outlook(DateTime MadeUtc, string Fa, string En);
    private Outlook? _outlook;
    public Outlook? LastOutlook { get { lock (_lock) return _outlook; } }

    private const string OutlookSystem =
        "You are a gold (XAUUSD) market analyst writing the weekly outlook for retail traders on Sunday evening. " +
        "Use web search for this week's economic calendar (USD high-impact events with dates), central bank expectations, " +
        "the dollar and yields, and important geopolitical risks. Combine with the live gold data you are given.\n" +
        "Write for a phone screen: 1) last week in two lines; 2) the big events this week with days; 3) key gold levels " +
        "(from the data) and the bullish / bearish scenarios; 4) one line on risk. No promises, no entry signals. " +
        "Use <b>bold</b> for part titles only; no other HTML, no Markdown, no tables.\n" +
        "Write it twice: first in Dari (Afghan Persian, use دالر), then a line containing only =====EN=====, then English.";

    public async Task<Outlook?> WeeklyOutlookAsync(CancellationToken ct)
    {
        if (!Enabled) return null;
        var text = await CallAsync(OutlookSystem, [new BetaUserMessageParam { Content = $"<market_now>\n{MarketContext(DateTime.UtcNow)}\n</market_now>" }],
            Effort.Medium, webSearch: true, ct);
        if (text is null) return null;
        var parts = text.Split("=====EN=====", 2);
        var outlook = new Outlook(DateTime.UtcNow, CleanHtml(parts[0].Trim()), CleanHtml(parts.Length > 1 ? parts[1].Trim() : parts[0].Trim()));
        lock (_lock) _outlook = outlook;
        return outlook;
    }

    // ---------------------------------------------------------------- Phase 75: support reply drafts

    private readonly Dictionary<int, string> _drafts = [];

    public string? Draft(int ticketId) { lock (_lock) return _drafts.GetValueOrDefault(ticketId); }

    /// <summary>A reply draft for a support ticket, for the admin to approve. Plain text (it is HTML-encoded when sent).</summary>
    public async Task<string?> DraftSupportAsync(SupportTicket t, string lang, string sales, CancellationToken ct)
    {
        var langName = lang switch { "en" => "English", "ps" => "Pashto", _ => "Dari (Afghan Persian)" };
        var convo = string.Join("\n", t.Messages.TakeLast(10).Select(m => (m.FromAdmin ? "Admin: " : "User: ") + m.Text));
        var prompt = $"<shop>\n{sales}\n</shop>\n<conversation>\n{convo}\n</conversation>\n\n" +
                     $"Write the admin's next reply to the user in {langName}: friendly, short (at most 5 lines), correct about the shop " +
                     "facts above, no promises of profit. If you cannot know the answer (for example a payment problem), say the admin will check. " +
                     "Plain text only, no HTML or Markdown. Write only the reply.";
        var text = await CallAsync(ChatSystem, [new BetaUserMessageParam { Content = prompt }], Effort.Low, webSearch: false, ct);
        if (text is null) return null;
        text = text.Replace("**", "").Trim();
        lock (_lock) _drafts[t.Id] = text;
        return text;
    }

    // ---------------------------------------------------------------- shared

    private async Task<string?> CallAsync(string system, List<BetaMessageParam> messages, Effort effort, bool webSearch, CancellationToken ct)
    {
        if (!Enabled) return null;
        if (options.Value.AiDailyCap > 0 && UsageToday().Calls >= options.Value.AiDailyCap)
        {
            log.LogWarning("AI daily cap of {Cap} requests reached; no more AI answers until midnight UTC", options.Value.AiDailyCap);
            return null;
        }
        try
        {
            var p = new MessageCreateParams
            {
                Model = Model,
                MaxTokens = 16000,
                Betas = [AnthropicBeta.ServerSideFallback2026_07_01],
                Fallbacks = new Default(), // a declined request is answered by a fallback model in the same call
                System = new List<BetaTextBlockParam> { new() { Text = system, CacheControl = new BetaCacheControlEphemeral() } },
                OutputConfig = new BetaOutputConfig { Effort = effort },
                Messages = messages,
            };
            if (webSearch) p = p with { Tools = [new BetaWebSearchTool20260209 { MaxUses = 3 }] };
            var response = await Client.Beta.Messages.Create(p, ct);
            CountUsage(response.Usage.InputTokens, response.Usage.OutputTokens);
            if (response.StopReason == "refusal")
            {
                log.LogWarning("The AI declined a request");
                return null;
            }
            var sb = new StringBuilder();
            foreach (var block in response.Content)
                if (block.TryPickText(out var t)) sb.Append(t.Text);
            var text = sb.ToString().Trim();
            return text.Length == 0 ? null : text;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "AI request failed");
            return null;
        }
    }

    // ---------------------------------------------------------------- Phase 82: usage today (for the dashboard)

    private DateTime _usageDay;
    private int _calls;
    private long _tokensIn, _tokensOut;

    private void CountUsage(long tokensIn, long tokensOut)
    {
        lock (_lock)
        {
            if (_usageDay != DateTime.UtcNow.Date) { _usageDay = DateTime.UtcNow.Date; _calls = 0; _tokensIn = 0; _tokensOut = 0; }
            _calls++;
            _tokensIn += tokensIn;
            _tokensOut += tokensOut;
        }
    }

    /// <summary>AI requests and tokens since midnight UTC (counts restart with the bot).</summary>
    public (int Calls, long TokensIn, long TokensOut) UsageToday()
    {
        lock (_lock) return _usageDay == DateTime.UtcNow.Date ? (_calls, _tokensIn, _tokensOut) : (0, 0, 0);
    }

    /// <summary>What the AI is told about the market right now (plain text).</summary>
    public string MarketContext(DateTime nowUtc)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Time: {nowUtc:yyyy-MM-dd HH:mm} UTC");
        var candles = market.Candles;
        if (candles.Count > 0)
        {
            var last = candles[^1];
            var day = candles.Where(c => c.TimeUtc > nowUtc.AddHours(-24)).ToList();
            sb.AppendLine($"Gold XAUUSD price: {last.Close.ToString("F2", CultureInfo.InvariantCulture)} (15-min candle {last.TimeUtc:HH:mm} UTC)");
            if (day.Count > 0)
                sb.AppendLine($"Last 24h: high {day.Max(c => c.High).ToString("F2", CultureInfo.InvariantCulture)}, low {day.Min(c => c.Low).ToString("F2", CultureInfo.InvariantCulture)}");
        }
        if (market.Result is { } r) sb.AppendLine($"Trend: H4 {r.H4Trend?.ToString() ?? "unclear"}, H1 {r.H1Trend?.ToString() ?? "unclear"}");
        var open = signals.GetOpen().Where(s => !s.IsDemo).ToList();
        if (open.Count == 0) sb.AppendLine("Open bot signals: none");
        foreach (var s in open)
            sb.AppendLine($"Open bot signal #{s.Id}: {SignalTexts.DisplayMarket(s)} {(s.Side == Side.Buy ? "BUY" : "SELL")} entry {s.Entry:0.##} SL {s.StopLoss:0.##} TP1 {s.Tp1:0.##} TP2 {s.Tp2:0.##} TP3 {s.Tp3:0.##}, status {s.Status}, TP hit {s.TpHit}");
        var recent = signals.GetRecent(10).Where(s => !s.IsDemo && s.Status == SignalStatus.Closed && s.ResultR is not null).Take(5).ToList();
        if (recent.Count > 0)
            sb.AppendLine("Last closed signals: " + string.Join(", ", recent.Select(s => $"#{s.Id} {s.ResultR!.Value.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R")));
        var next = news.Events.Where(e => NewsFilter.IsHighImpactUsd(e) && e.TimeUtc > nowUtc && e.TimeUtc < nowUtc.AddHours(36)).Take(4).ToList();
        sb.AppendLine(next.Count == 0 ? "High-impact USD news in the next 36h: none"
            : "High-impact USD news: " + string.Join("; ", next.Select(e => $"{e.Title} at {e.TimeUtc:ddd HH:mm} UTC" + (e.Forecast is not null ? $" (forecast {e.Forecast}, previous {e.Previous})" : ""))));
        sb.Append($"Show times to the user in their zone: {settings.Current.Id} (now {settings.Time(nowUtc)}).");
        return sb.ToString();
    }

    /// <summary>Telegram HTML allows only a few tags: keep &lt;b&gt;, escape everything else.</summary>
    public static string CleanHtml(string text)
    {
        if (text.Length > 3800) text = text[..3800] + "…";
        var safe = System.Net.WebUtility.HtmlEncode(text.Replace("**", ""));
        safe = safe.Replace("&lt;b&gt;", "<b>").Replace("&lt;/b&gt;", "</b>");
        // Unbalanced bold breaks the whole Telegram message: drop all bold then.
        var opens = safe.Split("<b>").Length - 1;
        var closes = safe.Split("</b>").Length - 1;
        if (opens != closes) safe = safe.Replace("<b>", "").Replace("</b>", "");
        return safe;
    }
}
