using System.Globalization;
using System.Net;
using System.Text;
using GoldSignal.Core;

namespace GoldSignal.Web.Services;

/// <summary>
/// Phase 37: the public track record (/track). Every real signal, wins and losses, with its fingerprint. Levels of
/// signals that are still open stay hidden (they belong to paying members); once a signal is over, its levels and
/// the exact fingerprinted text are shown, and the browser can recompute the SHA-256 with one tap.
/// </summary>
public static class TrackPage
{
    public static string Render(IEnumerable<Signal> all, BotSettings settings, DateTime nowUtc)
    {
        static string H(string x) => WebUtility.HtmlEncode(x);
        var list = all.Where(s => !s.IsDemo).OrderByDescending(s => s.Id).ToList();
        var closed = list.Where(s => s.Status == SignalStatus.Closed && s.ResultR is not null).ToList();
        var total = closed.Sum(s => s.ResultR!.Value);
        var wins = closed.Count(s => s.ResultR > 0.05);
        var sb = new StringBuilder("<!DOCTYPE html><html lang=\"fa\" dir=\"rtl\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">")
            .Append("<title>کارنامهٔ سیگنال‌ها — GoldSignal</title><style>body{font-family:system-ui,Tahoma,sans-serif;background:#0f1115;color:#e6e6e6;margin:0;padding:16px;max-width:1100px;margin:auto}")
            .Append("h1{font-size:20px;color:#f5c542}.k{display:inline-block;background:#181b22;border-radius:8px;padding:8px 12px;margin:4px}")
            .Append("table{width:100%;border-collapse:collapse;font-size:13px;margin-top:12px}td,th{padding:6px 4px;border-bottom:1px solid #262a33;text-align:start;vertical-align:top}")
            .Append(".w{color:#4caf50}.l{color:#f44336}.m{color:#9aa0a6}code{font-size:11px;direction:ltr;unicode-bidi:embed;word-break:break-all}button{background:#262a33;color:#e6e6e6;border:0;border-radius:6px;padding:3px 8px;cursor:pointer}</style></head><body>")
            .Append("<h1>🔏 کارنامهٔ کامل سیگنال‌ها</h1>")
            .Append($"<span class=\"k\">📈 {list.Count} سیگنال</span><span class=\"k\">بسته: {closed.Count}</span><span class=\"k\">برد: {wins} ({(closed.Count == 0 ? 0 : 100.0 * wins / closed.Count).ToString("0", CultureInfo.InvariantCulture)}٪)</span>")
            .Append($"<span class=\"k\">جمع: <b class=\"{(total >= 0 ? "w" : "l")}\">{total.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R</b></span>")
            .Append("<p class=\"m\">هر سیگنال لحظهٔ فرستادن با «اثر انگشت» (SHA-256 سطح‌ها و زمان) در کانال گذاشته شده. وقتی معامله تمام شد، متن دقیق آن اینجاست؛ دکمهٔ «بررسی» همان اثر انگشت را دوباره در مرورگر شما حساب می‌کند. ")
            .Append("شماره‌ها پشت سر هم‌اند، پس هیچ سیگنالی پنهان نشده. سطح‌های سیگنال‌های باز فقط برای اعضاست.</p>")
            .Append("<table><tr><th>#</th><th>زمان</th><th>بازار</th><th>نتیجه</th><th>سطح‌ها</th><th>اثر انگشت</th></tr>");
        foreach (var s in list)
        {
            var result = s.Status switch
            {
                SignalStatus.Closed when s.ResultR is { } r => $"<span class=\"{(r >= 0 ? "w" : "l")}\">{r.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture)}R</span>",
                SignalStatus.Pending => "⏳ منتظر ورود",
                SignalStatus.Active => "📈 باز",
                _ => "<span class=\"m\">فعال نشد</span>",
            };
            var d = s.PriceDigits;
            string F(double v) => v.ToString("F" + d, CultureInfo.InvariantCulture);
            var levels = s.IsOpen ? "<span class=\"m\">🔒 تا پایان معامله</span>"
                : $"ورود {F(s.Entry)} · SL {F(s.StopLoss)}<br>TP {F(s.Tp1)} / {F(s.Tp2)} / {F(s.Tp3)}";
            var proof = s.IsOpen ? $"<code>{SignalProof.Short(s)}…</code>"
                : $"<code class=\"c\">{H(SignalProof.Canonical(s))}</code><br><code class=\"h\" data-h=\"{SignalProof.Hash(s)}\">{SignalProof.Short(s)}…</code> <button>بررسی</button>";
            sb.Append($"<tr><td>{s.Id}</td><td>{settings.Date(s.CreatedUtc)} {settings.Time(s.CreatedUtc)}</td><td>{H(SignalTexts.DisplayMarket(s))} {(s.Side == Side.Buy ? "خرید" : "فروش")}</td>")
              .Append($"<td>{result}</td><td>{levels}</td><td>{proof}</td></tr>");
        }
        sb.Append($"</table><p class=\"m\">زمان‌ها به وقت {H(settings.Label)}. 1R = فاصلهٔ ورود تا حد ضرر، بعد از هزینهٔ معامله. نتیجهٔ گذشته تضمین آینده نیست. {settings.Date(nowUtc)} {settings.Time(nowUtc)}</p>")
          .Append("<script>document.querySelectorAll('button').forEach(b=>b.onclick=async()=>{const td=b.parentElement;const t=td.querySelector('.c').textContent;const want=td.querySelector('.h').dataset.h;")
          .Append("if(!crypto.subtle){b.textContent='https لازم است';return}const buf=await crypto.subtle.digest('SHA-256',new TextEncoder().encode(t));")
          .Append("const hex=[...new Uint8Array(buf)].map(x=>x.toString(16).padStart(2,'0')).join('');b.textContent=hex===want?'✅ درست':'❌ فرق دارد'})</script></body></html>");
        return sb.ToString();
    }
}
