using GoldSignal.Core;

namespace GoldSignal.Web.Services;

public sealed class AppOptions
{
    public const string Section = "GoldSignal";

    /// <summary>"TwelveData" for real prices, "Demo" for made-up prices (testing only).</summary>
    public string DataProvider { get; set; } = "Demo";
    public string TwelveDataApiKey { get; set; } = "";
    public string Symbol { get; set; } = "XAU/USD";
    /// <summary>
    /// More markets to scan with the same strategy, for example ["XAG/USD"] for silver. Each costs about 96 more
    /// Twelve Data requests a day (free plan: 800). Empty = gold only.
    /// </summary>
    public List<string> ExtraSymbols { get; set; } = [];
    /// <summary>Markets that are only recorded (shadow), never sent: about 96 more price requests a day each. [] = off.</summary>
    public List<string> ShadowSymbols { get; set; } = ["BTC/USD"];
    /// <summary>The address this bot is reachable at from the internet (e.g. https://gold.example.com); "" = local only, no subscriber pages.</summary>
    public string PublicUrl { get; set; } = "";
    /// <summary>
    /// Phase 49: an https "check-in" address from a free uptime monitor (e.g. healthchecks.io, set the period to
    /// 15 minutes and the grace to 30). The bot opens it after every run; when the calls stop (PC off, crash, no
    /// internet), the monitor tells you by e-mail or Telegram. Empty = off.
    /// </summary>
    public string HealthPingUrl { get; set; } = "";
    /// <summary>Phase 65: Anthropic API key for the 🧠 AI assistant (chat + pre-news analysis). Empty = the AI is hidden.</summary>
    public string AnthropicApiKey { get; set; } = "";
    /// <summary>Phase 88: at most this many AI requests a day for the whole bot (protects the Anthropic bill). 0 = no limit.</summary>
    public int AiDailyCap { get; set; } = 400;
    /// <summary>Send the nightly backup (zip) to your own Telegram chat, so it survives a dead PC or server.</summary>
    public bool BackupToTelegram { get; set; } = true;
    public string TelegramBotToken { get; set; } = "";
    public string TelegramChatId { get; set; } = "";
    /// <summary>
    /// Optional public Telegram channel or group (for example "@mygoldsignals" or "-100123…") that also gets every
    /// signal, chart and trade update, so other people can follow. The bot must be an admin there.
    /// Only TelegramChatId can use commands and change settings. Empty = signals go to your chat only.
    /// </summary>
    public string TelegramChannelId { get; set; } = "";
    /// <summary>Time zone for times in Telegram messages, until changed in the bot's ⚙️ settings.</summary>
    public string TelegramTimeZone { get; set; } = "Europe/Berlin";
    public string DataFolder { get; set; } = "data";
    /// <summary>
    /// Private: typing this word in your own chat opens a hidden panel (Persian) for the castle game player in
    /// <see cref="CastleFolder"/>. Nothing about it appears in any menu. Empty = the panel does not exist.
    /// Put it only in appsettings.Local.json.
    /// </summary>
    public string CastlePassword { get; set; } = "";
    /// <summary>Folder of castle_bot.py, relative to the web project (default: the repo's castle folder).</summary>
    public string CastleFolder { get; set; } = "../../castle";
    /// <summary>Python used to run castle_bot.py.</summary>
    public string CastlePython { get; set; } = "python";
    /// <summary>Start the castle player together with this app (unless it was stopped from the panel).</summary>
    public bool CastleAutoStart { get; set; } = true;
    /// <summary>Password for the web page. Empty = no login (fine on your own PC; set one on a server).</summary>
    public string WebPassword { get; set; } = "";
    /// <summary>
    /// Key for the MT5 copy-trading EA (mt5/GoldSignalCopier.mq5), sent as the X-EA-Key header to /api/ea/signals.
    /// Empty = the EA endpoint is off. Use a long random value; put it only in appsettings.Local.json.
    /// </summary>
    public string EaKey { get; set; } = "";
    /// <summary>
    /// Token from https://app.metaapi.cloud/token for auto trading from Telegram (users log in to MT5 inside the bot).
    /// MetaApi is paid per connected account. Empty = auto trading off. Put it only in appsettings.Local.json.
    /// </summary>
    public string MetaApiToken { get; set; } = "";
    /// <summary>MetaApi trading API address for <see cref="MetaApiRegion"/> (other regions: see the token page).</summary>
    public string MetaApiClientUrl { get; set; } = "https://mt-client-api-v1.new-york.agiliumtrade.ai";
    public string MetaApiRegion { get; set; } = "new-york";
    public SignalSettings Signals { get; set; } = new();
    /// <summary>Date the current strategy settings went live; the live scoreboard counts from here.</summary>
    public DateTime StrategySince { get; set; } = new(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc);
}
