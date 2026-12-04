using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace GoldSignal.Web.Services;

/// <summary>
/// Optional password for the web page (GoldSignal:WebPassword). Needed once the app runs on a server,
/// because the page can change risk settings and the journal. Empty password = no login (local use).
/// </summary>
public static class WebLogin
{
    private const string Cookie = "gs_auth";

    private static string Token(string password) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(password), Encoding.UTF8.GetBytes("goldsignal-web-login")));

    /// <summary>Pages anyone may open: the login, the public status page, the EA feed (own key) and subscriber pages (own key).</summary>
    public static bool IsPublicPath(string path) =>
        path is "/login.html" or "/api/login" or "/style.css" or "/status.html" or "/status" or "/api/public/status" or "/api/ea/signals"
        || path is "/track" or "/app" or "/api/app/auth"
        || path.StartsWith("/me/", StringComparison.Ordinal);

    /// <summary>
    /// Did this request come from the internet? Directly from another machine, or through a tunnel / reverse proxy
    /// on this machine (cloudflared and Caddy add these headers).
    /// </summary>
    public static bool IsFromOutside(HttpContext ctx) =>
        ctx.Connection.RemoteIpAddress is { } ip && !System.Net.IPAddress.IsLoopback(ip)
        || ctx.Request.Headers.ContainsKey("Cf-Connecting-IP") || ctx.Request.Headers.ContainsKey("X-Forwarded-For")
        || ctx.Request.Headers.ContainsKey("X-Forwarded-Host");

    // Failed logins per address: after 10 in 15 minutes, that address must wait.
    private static readonly Dictionary<string, List<DateTime>> Failures = [];

    public static bool TooManyFailures(string who, DateTime nowUtc, bool record = false)
    {
        lock (Failures)
        {
            var list = Failures.TryGetValue(who, out var l) ? l : Failures[who] = [];
            list.RemoveAll(t => nowUtc - t > TimeSpan.FromMinutes(15));
            if (record) list.Add(nowUtc);
            return list.Count >= 10;
        }
    }

    public static void UseWebLogin(this WebApplication app)
    {
        app.Use(async (ctx, next) =>
        {
            var password = ctx.RequestServices.GetRequiredService<IOptionsMonitor<AppOptions>>().CurrentValue.WebPassword;
            var path = ctx.Request.Path.Value ?? "/";
            if (IsPublicPath(path))
            {
                await next();
                return;
            }
            if (string.IsNullOrEmpty(password))
            {
                // No password: only this computer may open the admin page. From the internet it would let anyone
                // change the risk settings and delete the journal.
                if (!IsFromOutside(ctx))
                {
                    await next();
                    return;
                }
                ctx.Response.StatusCode = 403;
                await ctx.Response.WriteAsync("Locked: set GoldSignal:WebPassword in appsettings.Local.json to open the admin page from the internet.");
                return;
            }
            var cookie = ctx.Request.Cookies[Cookie];
            if (cookie is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(cookie), Encoding.UTF8.GetBytes(Token(password))))
            {
                await next();
                return;
            }
            if (path.StartsWith("/api/")) ctx.Response.StatusCode = 401;
            else ctx.Response.Redirect("/login.html");
        });

        app.MapPost("/api/login", async (HttpContext ctx, IOptionsMonitor<AppOptions> options) =>
        {
            var form = await ctx.Request.ReadFormAsync();
            var password = options.CurrentValue.WebPassword;
            var given = form["password"].ToString();
            var who = ctx.Connection.RemoteIpAddress?.ToString() ?? "?";
            if (TooManyFailures(who, DateTime.UtcNow)) return Results.Redirect("/login.html?wait=1");
            if (string.IsNullOrEmpty(password) ||
                !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(password)))
            {
                TooManyFailures(who, DateTime.UtcNow, record: true);
                await Task.Delay(1000); // slows down guessing
                return Results.Redirect("/login.html?wrong=1");
            }
            ctx.Response.Cookies.Append(Cookie, Token(password), new CookieOptions
            {
                HttpOnly = true,
                Secure = ctx.Request.IsHttps,
                SameSite = SameSiteMode.Strict,
                Expires = DateTimeOffset.UtcNow.AddDays(30),
            });
            return Results.Redirect("/");
        });
    }
}
