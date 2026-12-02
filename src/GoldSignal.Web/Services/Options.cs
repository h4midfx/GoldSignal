using GoldSignal.Core;

namespace GoldSignal.Web.Services;

public sealed class AppOptions
{
    public const string Section = "GoldSignal";

    /// <summary>"TwelveData" for real prices, "Demo" for made-up prices (testing only).</summary>
    public string DataProvider { get; set; } = "Demo";
    public string TwelveDataApiKey { get; set; } = "";
    public string Symbol { get; set; } = "XAU/USD";
    public string TelegramBotToken { get; set; } = "";
    public string TelegramChatId { get; set; } = "";
    /// <summary>Time zone for times in Telegram messages, until changed in the bot's ⚙️ settings.</summary>
    public string TelegramTimeZone { get; set; } = "Europe/Berlin";
    public string DataFolder { get; set; } = "data";
    /// <summary>Password for the web page. Empty = no login (fine on your own PC; set one on a server).</summary>
    public string WebPassword { get; set; } = "";
    public SignalSettings Signals { get; set; } = new();
}
