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

    public static void UseWebLogin(this WebApplication app)
    {
        app.Use(async (ctx, next) =>
        {
            var password = ctx.RequestServices.GetRequiredService<IOptionsMonitor<AppOptions>>().CurrentValue.WebPassword;
            var path = ctx.Request.Path.Value ?? "/";
            if (string.IsNullOrEmpty(password) || path is "/login.html" or "/api/login" or "/style.css" or "/status.html" or "/status" or "/api/public/status" or "/api/ea/signals" || path.StartsWith("/me/"))
            {
                await next();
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
            if (string.IsNullOrEmpty(password) ||
                !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(password)))
            {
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
