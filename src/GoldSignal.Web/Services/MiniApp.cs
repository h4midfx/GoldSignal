using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GoldSignal.Web.Services;

/// <summary>
/// Phase 40: the subscriber page as a Telegram mini app. Telegram opens /app inside the chat and gives it signed
/// "initData"; the server checks the signature with the bot token (Telegram's rule: secret = HMAC-SHA256("WebAppData",
/// token), hash = HMAC-SHA256(secret, sorted "key=value" lines)) and then shows that user's own page. No password and
/// no key in the link: only Telegram can sign for a user. Needs https (PublicUrl), as Telegram requires.
/// </summary>
public static class MiniApp
{
    /// <summary>The Telegram user id when <paramref name="initData"/> is genuine and at most 24 hours old, else null.</summary>
    public static long? Validate(string initData, string botToken, DateTime nowUtc)
    {
        if (string.IsNullOrEmpty(initData) || string.IsNullOrEmpty(botToken) || initData.Length > 4096) return null;
        var pairs = new SortedDictionary<string, string>(StringComparer.Ordinal);
        string? hash = null;
        foreach (var part in initData.Split('&'))
        {
            var i = part.IndexOf('=');
            if (i <= 0) continue;
            var key = Uri.UnescapeDataString(part[..i]);
            var value = Uri.UnescapeDataString(part[(i + 1)..].Replace('+', ' '));
            if (key == "hash") hash = value;
            else pairs[key] = value;
        }
        if (hash is null || hash.Length != 64) return null;
        var check = string.Join('\n', pairs.Select(p => $"{p.Key}={p.Value}"));
        var secret = HMACSHA256.HashData(Encoding.UTF8.GetBytes("WebAppData"), Encoding.UTF8.GetBytes(botToken));
        var mine = HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(check));
        byte[] theirs;
        try { theirs = Convert.FromHexString(hash); }
        catch (FormatException) { return null; }
        if (!CryptographicOperations.FixedTimeEquals(mine, theirs)) return null;
        if (!pairs.TryGetValue("auth_date", out var authText) || !long.TryParse(authText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var auth)) return null;
        var age = nowUtc - DateTimeOffset.FromUnixTimeSeconds(auth).UtcDateTime;
        if (age > TimeSpan.FromHours(24) || age < TimeSpan.FromMinutes(-5)) return null;
        if (!pairs.TryGetValue("user", out var userJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(userJson);
            return doc.RootElement.TryGetProperty("id", out var id) && id.TryGetInt64(out var v) ? v : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>The page Telegram opens: it sends the signed initData to the server and then opens the user's page.</summary>
    public const string Shell = """
        <!DOCTYPE html><html lang="fa" dir="rtl"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
        <title>GoldSignal</title><script src="https://telegram.org/js/telegram-web-app.js"></script>
        <style>body{font-family:system-ui,Tahoma,sans-serif;background:#0f1115;color:#e6e6e6;display:flex;align-items:center;justify-content:center;height:90vh;margin:0}</style>
        </head><body><p id="m">⏳ در حال باز کردن…</p><script>
        (async()=>{const tg=window.Telegram&&Telegram.WebApp;const m=document.getElementById('m');
        if(!tg||!tg.initData){m.textContent='این صفحه را از داخل ربات تلگرام باز کنید. / Open this page from the Telegram bot.';return}
        tg.ready();tg.expand();
        try{const r=await fetch('/api/app/auth',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({initData:tg.initData})});
        if(!r.ok){m.textContent='❌ '+(r.status===404?'اول ربات را /start کنید.':'دسترسی تأیید نشد.');return}
        const j=await r.json();location.replace(j.url)}catch(e){m.textContent='❌ اتصال نشد'}})();
        </script></body></html>
        """;
}
