namespace GoldSignal.Web.Services;

/// <summary>
/// Phase 53: seven short trading lessons, one a day after a user joins (between 10:00 and 20:00 in the user's time zone).
/// Each lesson has a button to stop the rest. The admin can turn the lessons off for everyone (/sales lessons off).
/// </summary>
public static class Lessons
{
    private static readonly (string Fa, string En)[] All =
    [
        (
            "📚 <b>درس ۱ از ۷ — ریسک: مهم‌ترین قانون</b>\n\n" +
            "در هر معامله فقط <b>۱٪</b> (حداکثر ۲٪) حساب را ریسک کنید. با ۱٪ حتی ۱۰ باخت پشت سر هم فقط حدود ۱۰٪ حساب است و می‌توانید ادامه دهید.\n" +
            "حجم لات را خودتان حدس نزنید: دکمهٔ «📦 حجم لات من» را بزنید، اندازهٔ حساب را بفرستید؛ زیر هر سیگنال لات دقیق شما نوشته می‌شود.",
            "📚 <b>Lesson 1 of 7 — Risk: the most important rule</b>\n\n" +
            "Risk only <b>1%</b> (at most 2%) of your account on each trade. At 1%, even 10 losses in a row cost only about 10%, and you can keep going.\n" +
            "Don't guess your lot size: tap «📦 My lot size», send your account size, and every signal shows your exact lot."
        ),
        (
            "📚 <b>درس ۲ از ۷ — ورود، حد ضرر، حد سود</b>\n\n" +
            "<b>Entry</b> قیمت ورود است. <b>SL</b> (حد ضرر) جایی است که ایدهٔ معامله غلط شده؛ همیشه <b>همان لحظهٔ ورود</b> SL را بگذارید.\n" +
            "<b>TP1، TP2، TP3</b> سه حد سود هستند. هیچ‌وقت SL را دورتر نکنید؛ فقط نزدیک‌تر (مثلاً به نقطهٔ ورود).",
            "📚 <b>Lesson 2 of 7 — Entry, stop loss, take profit</b>\n\n" +
            "<b>Entry</b> is where you get in. <b>SL</b> (stop loss) is where the trade idea is wrong; always set it <b>the moment you enter</b>.\n" +
            "<b>TP1, TP2, TP3</b> are three profit targets. Never move your SL further away; only closer (for example to entry)."
        ),
        (
            "📚 <b>درس ۳ از ۷ — بستن مرحله‌ای</b>\n\n" +
            "در TP1 <b>۵۰٪</b> حجم را ببندید و SL را به نقطهٔ ورود ببرید؛ از این به بعد معامله بدون ریسک است.\n" +
            "در TP2 <b>۳۰٪</b> دیگر را ببندید و SL را به TP1 ببرید. باقی (۲۰٪) تا TP3 می‌ماند.\n" +
            "ربات در هر TP دقیقاً می‌گوید با لات شما چند لات ببندید.",
            "📚 <b>Lesson 3 of 7 — Closing in parts</b>\n\n" +
            "At TP1 close <b>50%</b> and move your SL to entry; from then on the trade has no risk.\n" +
            "At TP2 close another <b>30%</b> and move your SL to TP1. The rest (20%) runs to TP3.\n" +
            "At each TP the bot tells you exactly how many lots to close for your account."
        ),
        (
            "📚 <b>درس ۴ از ۷ — سفارش لیمیت و مارکت</b>\n\n" +
            "<b>Market</b> یعنی همین حالا با قیمت فعلی وارد شوید. <b>Limit</b> یعنی سفارش را در قیمت ورود بگذارید و صبر کنید تا قیمت برسد.\n" +
            "سفارش لیمیت تاریخ انقضا دارد؛ اگر تا آن وقت پر نشد، آن را پاک کنید. دنبال قیمت ندوید.",
            "📚 <b>Lesson 4 of 7 — Limit and market orders</b>\n\n" +
            "<b>Market</b> means enter now at the current price. <b>Limit</b> means place the order at the entry price and wait for price to come.\n" +
            "A limit order has an expiry time; if it is not filled by then, delete it. Don't chase the price."
        ),
        (
            "📚 <b>درس ۵ از ۷ — خبرهای مهم</b>\n\n" +
            "در خبرهای بزرگ دالر (NFP، CPI، فدرال رزرو) قیمت طلا در چند ثانیه چند دالر می‌پرد و اسپرد زیاد می‌شود.\n" +
            "برای همین ربات نزدیک خبر سیگنال نمی‌دهد و قبل از خبر به معامله‌های باز هشدار می‌دهد. در این وقت‌ها شما هم صبر کنید.",
            "📚 <b>Lesson 5 of 7 — Big news</b>\n\n" +
            "On big USD news (NFP, CPI, the Fed) gold can jump several dollars in seconds and the spread gets wide.\n" +
            "That is why the bot sends no signals near the news and warns open trades before it. Wait at those times too."
        ),
        (
            "📚 <b>درس ۶ از ۷ — باخت عادی است</b>\n\n" +
            "هیچ استراتژی‌ای همیشه نمی‌برد. مهم این است که بردها بزرگ‌تر از باخت‌ها باشند (R).\n" +
            "بعد از <b>۲ باخت در یک روز</b> برای همان روز دست نگه دارید؛ ربات هم همین را به شما می‌گوید. انتقام از بازار گرفتن حساب را خالی می‌کند.",
            "📚 <b>Lesson 6 of 7 — Losses are normal</b>\n\n" +
            "No strategy wins every time. What matters is that wins are bigger than losses (R).\n" +
            "After <b>2 losses in one day</b>, stop for that day; the bot tells you too. Trading for revenge empties accounts."
        ),
        (
            "📚 <b>درس ۷ از ۷ — نظم و ژورنال</b>\n\n" +
            "زیر هر سیگنال «✅ گرفتم» یا «❌ نگرفتم» را بزنید؛ در ⚙️ → «📒 معاملات من» نتیجهٔ واقعی خودتان را می‌بینید.\n" +
            "اول روی حساب دمو امتحان کنید، بعد با پول کم. ثبات مهم‌تر از یک برد بزرگ است. موفق باشید! 🌟",
            "📚 <b>Lesson 7 of 7 — Discipline and a journal</b>\n\n" +
            "Under each signal tap «✅ I took it» or «❌ Skipped»; in ⚙️ → «📒 My trades» you see your own real result.\n" +
            "Try on a demo account first, then with small money. Being steady matters more than one big win. Good luck! 🌟"
        ),
    ];

    public static int Count => All.Length;

    /// <summary>Lesson number <paramref name="index"/> (0-based) in the user's language.</summary>
    public static string Text(int index, string lang) => lang == "en" ? All[index].En : All[index].Fa;

    /// <summary>True when the next lesson is due: lessons on, not all sent, at least ~a day since joining / the last one, daytime.</summary>
    public static bool Due(Subscriber u, DateTime nowUtc, DateTime userLocal) =>
        !u.LessonsOff && u.LessonsSent < Count && userLocal.Hour is >= 10 and < 20
        && nowUtc - (u.LastLessonUtc ?? u.JoinedUtc) >= TimeSpan.FromHours(20);
}
