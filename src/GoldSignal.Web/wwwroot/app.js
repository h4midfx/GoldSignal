"use strict";

// ---------- Translations ----------
const T = {
  fa: {
    tabRisk: "ریسک", tabBacktest: "بک‌تست",
    riskStatus: "وضعیت حساب", riskSettings: "قوانین حساب پراپ",
    dailyPct: "حد ضرر روزانه (٪)", maxPct: "حد ضرر کل (٪)", streak: "باخت پشت سر هم در روز",
    save: "ذخیره", saved: "✅ ذخیره شد",
    riskNote: "حدها از موجودی شروع حساب حساب می‌شوند (مثل بیشتر پراپ‌ها). روز جدید ساعت 00:00 به وقت ربات شروع می‌شود. وقتی یک معاملهٔ دیگر از حد بگذرد، ربات سیگنال جدید نمی‌دهد.",
    equityNow: "حساب الان", nextRisk: "ریسک معاملهٔ بعدی", dailyUsed: "حد ضرر امروز", ddUsed: "حد ضرر کل",
    lossesToday: "باخت پشت سر هم امروز", openRisk: "ریسک معاملهٔ باز",
    canTrade: "✅ سیگنال داده می‌شود",
    block: { LOSS_STREAK: "⛔ باخت‌های پشت سر هم امروز به حد رسید — بقیهٔ روز استراحت کنید", DAILY_LIMIT: "⛔ یک معاملهٔ دیگر از حد ضرر روزانه بیشتر می‌شود", MAX_DRAWDOWN: "⛔ یک معاملهٔ دیگر از حد ضرر کل بیشتر می‌شود" },
    backtestTitle: "بک‌تست روی تاریخچهٔ واقعی طلا",
    backtestNote: "استراتژی روی چند ماه تاریخچهٔ ۱۵ دقیقه، کندل به کندل مثل معاملهٔ واقعی امتحان می‌شود. هزینهٔ اسپرد و کمیسیون (۰٫۳۵ دالر در هر اونس) کم شده است. نتیجهٔ گذشته تضمین آینده نیست؛ توقف خبری در بک‌تست حساب نشده.",
    backtestRun: "اجرای بک‌تست", btDownload: "⏳ دانلود تاریخچهٔ قیمت…", btReplay: "⏳ در حال امتحان: {p}٪", btNone: "هنوز بک‌تست اجرا نشده.",
    btDone: "آخرین اجرا: {t}", btPeriod: "دوره", btSignals: "سیگنال", btClosed: "بسته", btWinRate: "درصد برد", btTotalR: "مجموع R",
    btAvgR: "میانگین R", btPf: "Profit factor", btMaxDd: "بیشترین افت (R)", btStreak: "باخت پشت سر هم", btExpired: "منقضی / لغو",
    anTitle: "تحلیل نتایج واقعی", anExport: "📤 دانلود همهٔ سیگنال‌ها (CSV / Excel)",
    anShadow: "🧪 مقایسه با استراتژی سایه (شکست لندن، فقط ثبت می‌شود)", anLive: "زنده", anBt: "بک‌تست", anAvg: "میانگین",
    anNone: "هنوز سیگنال واقعی بسته نشده. بعد از چند معامله اینجا معلوم می‌شود کدام سشن، جهت و امتیاز بهتر کار می‌کند.",
    anSummary: "{n} سیگنال بسته‌شده.", anFew: "تعداد هنوز کم است؛ این اعداد بیشتر شانس است تا قاعده.",
    anMine: "معامله‌های شما: {n}، مجموع {r}R.", anVsBot: "بستن دستی شما در {n} معامله نسبت به نقشهٔ ربات: {r}R.",
    anSession: "سشن", anSide: "جهت", anScore: "امتیاز", anOrder: "نوع سفارش", anDay: "روز هفته",
    an: { london: "کیل‌زون لندن", newyork: "کیل‌زون نیویورک", other: "وقت‌های دیگر", Buy: "خرید", Sell: "فروش", Market: "مارکت", Limit: "لیمیت",
      Monday: "دوشنبه", Tuesday: "سه‌شنبه", Wednesday: "چهارشنبه", Thursday: "پنجشنبه", Friday: "جمعه", Sunday: "یکشنبه" },
    btMoney: "با ریسک فعلی ≈", equityCurve: "منحنی نتیجه (R)", byMonth: "ماه به ماه", trades: "معامله",
    took: "✅ گرفتم", skippedBtn: "❌ نگرفتم", journalQ: "ژورنال:", pnl: "سود/ضرر", lotsLbl: "حجم",
    loadingChart: "در حال بارگذاری…", chartError: "بارگذاری چارت ناموفق بود",
    totalMoney: "مجموع $", takenCount: "گرفته‌شده",
    jReset: "پاک کردن ژورنال همه", jWipe: "🗑 حذف سیگنال‌های تمام‌شده", jDelete: "حذف این سیگنال",
    jDeleteAsk: "سیگنال #{id} کامل حذف شود؟ (قبلش نسخهٔ پشتیبان ساخته می‌شود)",
    jResetAsk: "«گرفتم/نگرفتم» و بستن دستی همهٔ سیگنال‌ها پاک شود؟ خود سیگنال‌ها می‌مانند.", jResetDone: "✅ ژورنال {n} سیگنال پاک شد.",
    jWipeAsk: "همهٔ سیگنال‌های تمام‌شده حذف شوند؟ آمار و تاریخچه از صفر شروع می‌شود. سیگنال‌های باز می‌مانند. (قبلش پشتیبان ساخته می‌شود)",
    jWipeDone: "🗑 {n} سیگنال حذف شد. پشتیبان: data/{b}", jNothing: "چیزی برای حذف نبود.",
    iClosed: "🔒 بستم", myClose: "بستن شما", myCloseAsk: "معاملهٔ #{id} را به چه قیمتی بستید؟ (قیمت چارت بروکر)", removeClose: "پاک کن", changeClose: "تغییر",
    liveScore: "📊 نتیجهٔ واقعی از {d}: {n} معامله، برد {w}٪، {r}R، میانگین {a}R — بک‌تست: برد {bw}٪، میانگین {ba}R.",
    liveFew: "هنوز معاملهٔ کافی نیست (حدود ۲۰ لازم است).",
    offsetTitle: "قیمت بروکر شما (FTMO، FundedNext …)", offsetNote: "قیمت این برنامه با چارت بروکر شما کمی فرق دارد. قیمت فعلی طلا را از چارت بروکر بنویسید و «حساب کن» را بزنید، بعد ذخیره کنید. همهٔ سیگنال‌ها، حد ضرر، حد سود و چارت به قیمت بروکر شما جابه‌جا می‌شوند.",
    appPrice: "قیمت این برنامه", brokerPrice: "قیمت در چارت بروکر", calcOffset: "حساب کن", offsetLbl: "اختلاف ($)", offsetSaved: "✅ ذخیره شد — از بررسی بعدی اعمال می‌شود",
    title: "سیگنال طلا",
    tzKabul: "وقت کابل", tzBerlin: "وقت آلمان",
    demoBanner: "🧪 حالت دمو: قیمت‌ها ساختگی هستند. با این سیگنال‌ها معامله نکنید. برای قیمت واقعی، کلید Twelve Data را تنظیم کنید.",
    tabSales: "💎 فروش", salesTitle: "فروش سیگنال", salesSettings: "تنظیمات", salesEnabled: "فروش روشن (خاموش = همه رایگان)",
    salesTrial: "سیگنال آزمایشی رایگان برای کاربر جدید", salesWallet: "آدرس کیف پول USDT (خالی = بدون کریپتو)", salesNetwork: "شبکه",
    salesSupport: "پشتیبانی (@name)", salesReferral: "جایزهٔ دعوت (سیگنال برای هر دوستی که خرید کند)", salesTeaser: "کانال عمومی: فقط خبر سیگنال و نتیجه (بدون ورود و حد ضرر)", salesPackages: "بسته‌ها", salesAddPack: "+ بسته", salesGive: "هدیه / دسترسی رایگان",
    salesWho: "کاربر (@username یا شمارهٔ چت)", salesWhat: "چه چیزی (10 = سیگنال، 30d = روز VIP، unlimited)", salesGiveBtn: "🎁 بده",
    salesTakeBtn: "پس بگیر", salesPayments: "پرداخت‌ها", salesUsers: "کاربران",
    salesNote: "هر کسی که ربات را در تلگرام /start کند، سیگنال آزمایشی می‌گیرد و بعد می‌تواند با Stars یا USDT بخرد. پرداخت‌های کریپتو را بعد از چک کردن کیف پول تأیید کنید.",
    sUsers: "کاربران", sActive: "فعال", sVip: "VIP", sWithCredits: "با سیگنال", sStars: "Stars", sUsd: "USDT",
    pkId: "شناسه", pkTitle: "نام", pkSignals: "سیگنال", pkDays: "روز VIP", pkStars: "Stars", pkUsd: "USDT",
    approve: "✅ تأیید", reject: "❌ رد", block: "مسدود", unblock: "آزاد", credits: "سیگنال", joined: "عضویت", paid: "پرداخت",
    tabSignals: "سیگنال‌ها", tabChart: "چارت", tabNews: "اخبار", tabSessions: "اوقات بازار", tabCalc: "محاسبهٔ لات",
    analysisNow: "تحلیل فعلی", buy: "خرید", sell: "فروش",
    nextCheck: "بررسی بعدی", lastRun: "آخرین بررسی",
    stats: "آمار", statsNote: "نتیجه به R حساب می‌شود (۱R = فاصلهٔ ورود تا حد ضرر). بستن مرحله‌ای: ۵۰٪ در TP1، ۳۰٪ در TP2، ۲۰٪ در TP3.",
    disclaimer: "⚠️ این ابزار مشورهٔ مالی نیست. هیچ سیستمی همیشه درست نیست؛ اول روی حساب دمو امتحان کنید و ریسک هر معامله را کم نگه دارید.",
    asiaRange: "رنج آسیا",
    newsTitle: "تقویم اقتصادی این هفته", highOnly: "فقط خبرهای مهم دالر (USD)",
    newsNote: "از {b} دقیقه قبل تا {a} دقیقه بعد از خبر مهم دالر، سیگنال جدید داده نمی‌شود و سفارش‌های لیمیت لغو می‌شوند.",
    sessionsTitle: "سشن‌ها و کیل‌زون‌ها",
    sessionsNote: "بازار طلا از یکشنبه ساعت ۱۸:۰۰ تا جمعه ۱۷:۰۰ به وقت نیویورک باز است و هر روز یک ساعت (۱۷ تا ۱۸ نیویورک) بسته می‌شود. نزدیک این ساعت اسپرد زیاد می‌شود. کیل‌زون‌ها زمان‌هایی هستند که بیشترین حرکت را دارند.",
    calcTitle: "محاسبهٔ حجم معامله (لات)",
    balance: "موجودی حساب ($)", riskPct: "ریسک هر معامله (٪)", entry: "ورود", sl: "حد ضرر",
    contract: "اندازهٔ قرارداد (اونس در ۱ لات)", fillFromSignal: "پر کردن از آخرین سیگنال",
    calcNote: "در بیشتر بروکرها ۱ لات طلا = ۱۰۰ اونس است، یعنی هر ۱ دالر حرکت = ۱۰۰ دالر برای ۱ لات. اندازهٔ قرارداد را با حساب پراپ خود چک کنید.",
    riskMoney: "مبلغ ریسک", lots: "حجم (لات)", slDistance: "فاصلهٔ حد ضرر",
    minLotNote: "⚠️ کمترین حجم 0.01 لات است و اینجا {m}$ ریسک دارد ({p}٪ حساب)، بیشتر از ریسک تنظیم‌شده.",
    bullish: "صعودی ▲", bearish: "نزولی ▼", neutral: "خنثی",
    marketOpen: "بازار باز است", marketClosed: "بازار بسته است",
    telegramOn: "✅ تلگرام وصل است", telegramOff: "تلگرام تنظیم نشده (در appsettings.Local.json)",
    noSignals: "هنوز سیگنالی نیست. سیستم هر ۱۵ دقیقه بازار را بررسی می‌کند.",
    market: "مارکت", limit: "لیمیت", score: "امتیاز", tp: "حد سود", expires: "اعتبار تا", result: "نتیجه",
    created: "زمان", newsBlock: "📰 خبر مهم: {t} — {time}. تا پایان این زمان سیگنال داده نمی‌شود.",
    open: "باز", closesIn: "بسته می‌شود تا", opensIn: "باز می‌شود تا", now: "اکنون",
    total: "همه", winRate: "درصد برد", totalR: "مجموع R", wins: "برد", losses: "باخت", be: "سربه‌سر",
    forecast: "پیش‌بینی", previous: "قبلی", noNews: "خبری نیست (یا هنوز دانلود نشده).",
    nextEntry: "مرحلهٔ بعد: ورود وقتی قیمت به {p} برسد",
    nextTp1: "مرحلهٔ بعد: حد سود ۱ در {p} — ۵۰٪ را ببندید و حد ضرر را به {sl} ببرید",
    nextTp2: "مرحلهٔ بعد: حد سود ۲ در {p} — ۳۰٪ را ببندید و حد ضرر را به {sl} ببرید",
    nextTp3: "مرحلهٔ بعد: حد سود ۳ در {p} — ۲۰٪ باقی‌مانده را ببندید",
    status: { Pending: "در انتظار ورود", Active: "فعال", Closed: "بسته شد", Expired: "منقضی شد", Cancelled: "لغو شد" },
    sessions: { sydney: "سیدنی", tokyo: "توکیو", london: "لندن", newyork: "نیویورک", kz_asia: "کیل‌زون آسیا", kz_london: "کیل‌زون لندن", kz_newyork: "کیل‌زون نیویورک" },
    why: {
      OK: "✅ ستاپ آماده است", NOT_ENOUGH_DATA: "دیتای کافی نیست", MARKET_CLOSED: "بازار بسته است",
      NEWS: "به‌خاطر خبر مهم متوقف است", H1_NOT_ALIGNED: "روند ۱ ساعته هم‌جهت نیست", H4_AGAINST: "روند ۴ ساعته مخالف است",
      M15_NOT_ALIGNED: "ساختار ۱۵ دقیقه هم‌جهت نیست", NO_FRESH_BREAK: "شکست ساختار تازه‌ای نیست",
      NO_ENTRY_ZONE: "ناحیهٔ ورود (FVG/OB) پیدا نشد", INVALIDATED: "ستاپ باطل شد", SL_TOO_WIDE: "حد ضرر خیلی بزرگ است",
      PRICE_AWAY: "قیمت از ناحیهٔ ورود خیلی دور شده", LOW_SCORE: "امتیاز کم است ({n})",
      NO_SWEEP: "نقدینگی جمع نشده (Sweep نیست)", NOT_KILLZONE: "خارج از کیل‌زون", H4_NOT_ALIGNED: "روند ۴ ساعته هم‌جهت نیست",
    },
    reasons: {
      HTF_H1: "روند ۱ ساعته هم‌جهت", HTF_H4: "روند ۴ ساعته هم‌جهت", CHOCH: "CHoCH در ۱۵ دقیقه", BOS: "BOS در ۱۵ دقیقه",
      SWEEP_SWING: "جمع شدن نقدینگی سقف/کف قبلی", SWEEP_ASIA: "جمع شدن نقدینگی سشن آسیا", FVG: "ورود در FVG",
      OB: "اوردر بلاک تازه", DISCOUNT: "ناحیهٔ ارزان (Discount)", PREMIUM: "ناحیهٔ گران (Premium)",
      KILLZONE_LONDON: "کیل‌زون لندن", KILLZONE_NY: "کیل‌زون نیویورک",
    },
    close: { sl: "حد ضرر خورد", trail: "بسته با حد ضرر متحرک", tp3: "حد سود ۳ رسید", expired: "لیمیت فعال نشد", tp1_before_fill: "قیمت بدون ورود رفت", news: "به‌خاطر خبر لغو شد" },
  },
  en: {
    tabRisk: "Risk", tabBacktest: "Backtest",
    riskStatus: "Account status", riskSettings: "Prop account rules",
    dailyPct: "Daily loss limit (%)", maxPct: "Max loss (%)", streak: "Losses in a row per day",
    save: "Save", saved: "✅ Saved",
    riskNote: "Limits are a percent of the starting balance (as at most prop firms). A new day starts at 00:00 in the bot's time zone. When one more trade would break a limit, no new signals are sent.",
    equityNow: "Account now", nextRisk: "Risk of next trade", dailyUsed: "Daily loss used", ddUsed: "Max loss used",
    lossesToday: "Losses in a row today", openRisk: "Open trade risk",
    canTrade: "✅ Signals are sent",
    block: { LOSS_STREAK: "⛔ Too many losses in a row today — take the rest of the day off", DAILY_LIMIT: "⛔ One more trade would break the daily loss limit", MAX_DRAWDOWN: "⛔ One more trade would break the max loss limit" },
    backtestTitle: "Backtest on real gold history",
    backtestNote: "The strategy is replayed candle by candle on months of 15-minute history, like live trading. Spread and commission ($0.35 per ounce) are subtracted. Past results don't guarantee the future; the news pause is not included.",
    backtestRun: "Run backtest", btDownload: "⏳ Downloading price history…", btReplay: "⏳ Testing: {p}%", btNone: "No backtest yet.",
    btDone: "Last run: {t}", btPeriod: "Period", btSignals: "Signals", btClosed: "Closed", btWinRate: "Win rate", btTotalR: "Total R",
    btAvgR: "Average R", btPf: "Profit factor", btMaxDd: "Max drawdown (R)", btStreak: "Losing streak", btExpired: "Expired / cancelled",
    anTitle: "Real results analysis", anExport: "📤 Download all signals (CSV / Excel)",
    anShadow: "🧪 Compared with the shadow strategy (London breakout, recorded only)", anLive: "Live", anBt: "Backtest", anAvg: "average",
    anNone: "No real signal has closed yet. After a few trades this shows which session, side and score work best.",
    anSummary: "{n} closed signals.", anFew: "Still few trades; these numbers are more luck than rule.",
    anMine: "Your trades: {n}, total {r}R.", anVsBot: "Your own closes in {n} trades compared with the bot's plan: {r}R.",
    anSession: "Session", anSide: "Side", anScore: "Score", anOrder: "Order type", anDay: "Weekday",
    an: { london: "London killzone", newyork: "New York killzone", other: "Other times", Buy: "Buy", Sell: "Sell", Market: "Market", Limit: "Limit",
      Monday: "Monday", Tuesday: "Tuesday", Wednesday: "Wednesday", Thursday: "Thursday", Friday: "Friday", Sunday: "Sunday" },
    btMoney: "At current risk ≈", equityCurve: "Equity curve (R)", byMonth: "By month", trades: "trades",
    took: "✅ Took it", skippedBtn: "❌ Skipped", journalQ: "Journal:", pnl: "P/L", lotsLbl: "Size",
    loadingChart: "Loading…", chartError: "Could not load the chart",
    totalMoney: "Total $", takenCount: "Taken",
    jReset: "Clear the whole journal", jWipe: "🗑 Delete finished signals", jDelete: "Delete this signal",
    jDeleteAsk: "Delete signal #{id} for good? (a backup is made first)",
    jResetAsk: "Clear \"took it / skipped\" and your own closes for all signals? The signals stay.", jResetDone: "✅ Journal cleared for {n} signals.",
    jWipeAsk: "Delete all finished signals? Stats and history start from zero. Open signals stay. (a backup is made first)",
    jWipeDone: "🗑 {n} signals deleted. Backup: data/{b}", jNothing: "Nothing to delete.",
    iClosed: "🔒 I closed it", myClose: "Your close", myCloseAsk: "At which price did you close #{id}? (your broker's chart)", removeClose: "Remove", changeClose: "Change",
    liveScore: "📊 Real results since {d}: {n} trades, {w}% won, {r}R, average {a}R — backtest: {bw}% won, average {ba}R.",
    liveFew: "Not enough trades yet (about 20 needed).",
    offsetTitle: "Your broker's price (FTMO, FundedNext …)", offsetNote: "This app's price differs a little from your broker's chart. Type the current gold price from your broker's chart, press Calculate, then Save. All signals, SL, TP and the chart are shifted to your broker's prices.",
    appPrice: "App price", brokerPrice: "Price on broker chart", calcOffset: "Calculate", offsetLbl: "Difference ($)", offsetSaved: "✅ Saved — applied from the next check",
    title: "Gold Signals",
    tzKabul: "Kabul time", tzBerlin: "Germany time",
    demoBanner: "🧪 DEMO MODE: prices are made up. Do not trade these signals. Set a Twelve Data key for real prices.",
    tabSales: "💎 Sales", salesTitle: "Selling signals", salesSettings: "Settings", salesEnabled: "Selling on (off = everything free)",
    salesTrial: "Free test signals for new users", salesWallet: "USDT wallet address (empty = no crypto)", salesNetwork: "Network",
    salesSupport: "Support (@name)", salesReferral: "Invite reward (signals per invited friend who buys)", salesTeaser: "Public channel: only a teaser and the result (no entry/SL)", salesPackages: "Packages", salesAddPack: "+ Package", salesGive: "Gift / free access",
    salesWho: "User (@username or chat ID)", salesWhat: "What (10 = signals, 30d = VIP days, unlimited)", salesGiveBtn: "🎁 Give",
    salesTakeBtn: "Take back", salesPayments: "Payments", salesUsers: "Users",
    salesNote: "Anyone who sends /start to the bot in Telegram gets test signals and can then buy with Stars or USDT. Approve crypto payments after checking your wallet.",
    sUsers: "Users", sActive: "Active", sVip: "VIP", sWithCredits: "With signals", sStars: "Stars", sUsd: "USDT",
    pkId: "ID", pkTitle: "Name", pkSignals: "Signals", pkDays: "VIP days", pkStars: "Stars", pkUsd: "USDT",
    approve: "✅ Approve", reject: "❌ Reject", block: "Block", unblock: "Unblock", credits: "Signals", joined: "Joined", paid: "Paid",
    tabSignals: "Signals", tabChart: "Chart", tabNews: "News", tabSessions: "Market hours", tabCalc: "Lot calculator",
    analysisNow: "Current analysis", buy: "Buy", sell: "Sell",
    nextCheck: "Next check", lastRun: "Last check",
    stats: "Statistics", statsNote: "Results are in R (1R = distance from entry to stop loss). Partial closes: 50% at TP1, 30% at TP2, 20% at TP3.",
    disclaimer: "⚠️ This tool is not financial advice. No system is always right: test on a demo account first and keep the risk per trade small.",
    asiaRange: "Asian range",
    newsTitle: "This week's economic calendar", highOnly: "Only high-impact USD news",
    newsNote: "From {b} minutes before to {a} minutes after high-impact USD news, no new signals are sent and limit orders are cancelled.",
    sessionsTitle: "Sessions and killzones",
    sessionsNote: "Gold trades from Sunday 18:00 to Friday 17:00 New York time, with a one-hour daily break (17:00–18:00 New York). Spreads widen around the break. Killzones are the hours with the biggest moves.",
    calcTitle: "Position size (lots)",
    balance: "Account balance ($)", riskPct: "Risk per trade (%)", entry: "Entry", sl: "Stop loss",
    contract: "Contract size (oz per lot)", fillFromSignal: "Fill from latest signal",
    calcNote: "At most brokers 1 lot of gold = 100 oz, so a $1 move = $100 per lot. Check the contract size with your prop firm.",
    riskMoney: "Risk amount", lots: "Size (lots)", slDistance: "Stop distance",
    minLotNote: "⚠️ The smallest size is 0.01 lots and here it risks ${m} ({p}% of the account), more than your set risk.",
    bullish: "Bullish ▲", bearish: "Bearish ▼", neutral: "Neutral",
    marketOpen: "Market open", marketClosed: "Market closed",
    telegramOn: "✅ Telegram connected", telegramOff: "Telegram not set up (in appsettings.Local.json)",
    noSignals: "No signals yet. The system checks the market every 15 minutes.",
    market: "Market", limit: "Limit", score: "Score", tp: "TP", expires: "Valid until", result: "Result",
    created: "Time", newsBlock: "📰 High-impact news: {t} — {time}. No signals until this window ends.",
    open: "Open", closesIn: "closes in", opensIn: "opens in", now: "now",
    total: "All", winRate: "Win rate", totalR: "Total R", wins: "Wins", losses: "Losses", be: "Break-even",
    forecast: "Forecast", previous: "Previous", noNews: "No news (or not downloaded yet).",
    nextEntry: "Next: entry when price reaches {p}",
    nextTp1: "Next: TP1 at {p} — close 50% and move SL to {sl}",
    nextTp2: "Next: TP2 at {p} — close 30% and move SL to {sl}",
    nextTp3: "Next: TP3 at {p} — close the last 20%",
    status: { Pending: "Waiting for entry", Active: "Active", Closed: "Closed", Expired: "Expired", Cancelled: "Cancelled" },
    sessions: { sydney: "Sydney", tokyo: "Tokyo", london: "London", newyork: "New York", kz_asia: "Asia killzone", kz_london: "London killzone", kz_newyork: "New York killzone" },
    why: {
      OK: "✅ Setup ready", NOT_ENOUGH_DATA: "Not enough data", MARKET_CLOSED: "Market closed",
      NEWS: "Paused for high-impact news", H1_NOT_ALIGNED: "H1 trend does not agree", H4_AGAINST: "H4 trend is against",
      M15_NOT_ALIGNED: "M15 structure does not agree", NO_FRESH_BREAK: "No fresh structure break",
      NO_ENTRY_ZONE: "No entry zone (FVG/OB)", INVALIDATED: "Setup invalidated", SL_TOO_WIDE: "Stop loss too wide",
      PRICE_AWAY: "Price too far from the entry zone", LOW_SCORE: "Score too low ({n})",
      NO_SWEEP: "No liquidity sweep", NOT_KILLZONE: "Outside the killzones", H4_NOT_ALIGNED: "H4 trend does not agree",
    },
    reasons: {
      HTF_H1: "H1 trend agrees", HTF_H4: "H4 trend agrees", CHOCH: "CHoCH on M15", BOS: "BOS on M15",
      SWEEP_SWING: "Previous swing liquidity swept", SWEEP_ASIA: "Asian session liquidity swept", FVG: "Entry in FVG",
      OB: "Fresh order block", DISCOUNT: "Discount zone", PREMIUM: "Premium zone",
      KILLZONE_LONDON: "London killzone", KILLZONE_NY: "New York killzone",
    },
    close: { sl: "Stop loss hit", trail: "Closed by trailing stop", tp3: "TP3 reached", expired: "Limit not filled", tp1_before_fill: "Price left without entry", news: "Cancelled for news" },
  },
};

let lang = localStorage.getItem("lang") || "fa";
let tz = localStorage.getItem("tz") || "Europe/Berlin";
const t = (key) => key.split(".").reduce((o, k) => (o ? o[k] : undefined), T[lang]) ?? key;
const fill = (s, vals) => s.replace(/\{(\w+)\}/g, (_, k) => vals[k] ?? "");
const $ = (id) => document.getElementById(id);
const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const price = (v) => (v == null ? "—" : Number(v).toFixed(2));

function fmtTime(iso, opts = {}, zone = tz) {
  if (!iso) return "—";
  const d = typeof iso === "number" ? new Date(iso * 1000) : new Date(iso);
  return new Intl.DateTimeFormat(lang === "fa" ? "fa-AF-u-nu-latn" : "en-GB", {
    timeZone: zone, hour: "2-digit", minute: "2-digit", hour12: false, ...opts,
  }).format(d);
}
const fmtDateTime = (iso) => fmtTime(iso, { weekday: "short", day: "numeric", month: "short" });

async function api(path) {
  const r = await fetch("/api/" + path, { cache: "no-store" });
  if (!r.ok) throw new Error(path + ": " + r.status);
  return r.json();
}

// ---------- Language and tabs ----------
function applyLang() {
  document.documentElement.lang = lang === "fa" ? "fa-AF" : "en";
  document.documentElement.dir = lang === "fa" ? "rtl" : "ltr";
  document.title = t("title") + " — XAUUSD";
  document.querySelectorAll("[data-i18n]").forEach((el) => { el.textContent = t(el.dataset.i18n); });
  $("lang").textContent = lang === "fa" ? "English" : "دری";
  renderAll();
}

$("lang").onclick = () => { lang = lang === "fa" ? "en" : "fa"; localStorage.setItem("lang", lang); applyLang(); };
$("tz").value = tz;
$("tz").onchange = (e) => { tz = e.target.value; localStorage.setItem("tz", tz); renderAll(); applyChartTimeFormat(); };

let activeTab = "signals";
document.querySelectorAll(".tab").forEach((b) => b.onclick = () => {
  activeTab = b.dataset.tab;
  document.querySelectorAll(".tab").forEach((x) => x.classList.toggle("active", x === b));
  document.querySelectorAll(".tab-page").forEach((p) => p.classList.toggle("active", p.id === "tab-" + activeTab));
  if (activeTab === "chart") loadChart();
  if (activeTab === "risk") loadRisk();
  if (activeTab === "backtest") loadBacktest();
  if (activeTab === "sales") loadSales();
  if (activeTab === "calc") loadRisk();
});

// ---------- Data ----------
const data = { state: null, signals: [], stats: null, news: null, sessions: null };

async function loadState() {
  try { data.state = await api("state"); } catch (e) { data.state = null; showError(e.message); return; }
  renderState();
}
async function loadSignals() {
  try { [data.signals, data.stats, data.score] = await Promise.all([api("signals?limit=40"), api("stats"), api("score")]); } catch { return; }
  renderSignals(); renderStats();
}
async function loadNews() { try { data.news = await api("news"); } catch { return; } renderNews(); }
async function loadSessions() { try { data.sessions = await api("sessions"); } catch { return; } renderSessions(); }

function showError(msg) { const b = $("error-banner"); b.hidden = !msg; b.textContent = msg || ""; }

function renderAll() { renderState(); renderSignals(); renderStats(); renderNews(); renderSessions(); renderCalc(); renderRisk(); renderBacktest(); }

function trendText(v) {
  if (v === "Bullish") return `<span class="up">${t("bullish")}</span>`;
  if (v === "Bearish") return `<span class="down">${t("bearish")}</span>`;
  return t("neutral");
}
function whyText(code) {
  if (!code) return "—";
  const [k, n] = code.split(":");
  const s = t("why." + k);
  return fill(s === "why." + k ? code : s, { n });
}

function renderState() {
  const s = data.state;
  if (!s) return;
  $("price").textContent = price(s.price);
  $("market-status").textContent = s.marketOpen ? t("marketOpen") : t("marketClosed");
  $("market-status").className = s.marketOpen ? "up" : "down";
  $("demo-banner").hidden = !s.isDemo;
  showError(s.lastError ? "⚠️ " + s.lastError : "");
  $("trend-h4").innerHTML = trendText(s.trends.h4);
  $("trend-h1").innerHTML = trendText(s.trends.h1);
  $("trend-m15").innerHTML = trendText(s.trends.m15);
  $("why-buy").textContent = whyText(s.blockedReason || s.buyReason);
  $("why-sell").textContent = whyText(s.blockedReason || s.sellReason);
  $("last-run").textContent = fmtTime(s.lastRunUtc);
  $("telegram-status").textContent = s.telegram ? t("telegramOn") : t("telegramOff");
  const nb = $("news-banner");
  nb.hidden = !s.blackout;
  if (s.blackout) nb.textContent = fill(t("newsBlock"), { t: s.blackout.title, time: fmtTime(s.blackout.timeUtc) });
}

function tick() {
  const now = new Date();
  const next = new Date(Math.floor(now.getTime() / 900000) * 900000 + 900000 + 20000);
  const sec = Math.max(0, Math.round((next - now) / 1000));
  $("countdown").textContent = `${Math.floor(sec / 60)}:${String(sec % 60).padStart(2, "0")}`;
  $("clock-kabul").textContent = fmtTime(now.toISOString(), { second: "2-digit" }, "Asia/Kabul");
  $("clock-berlin").textContent = fmtTime(now.toISOString(), { second: "2-digit" }, "Europe/Berlin");
  $("clock-ny").textContent = fmtTime(now.toISOString(), { second: "2-digit" }, "America/New_York");
}

function renderStats() {
  const s = data.stats;
  if (!s) return;
  const cell = (label, value, cls = "") => `<div><small>${label}</small><b class="ltr ${cls}">${value}</b></div>`;
  $("stats").innerHTML =
    cell(t("total"), s.total) +
    cell(t("winRate"), s.closed ? s.winRate + "%" : "—") +
    cell(t("totalR"), (s.totalR > 0 ? "+" : "") + s.totalR, s.totalR > 0 ? "up" : s.totalR < 0 ? "down" : "") +
    cell(t("wins"), s.wins, "up") + cell(t("losses"), s.losses, "down") + cell(t("be"), s.breakEven) +
    cell(t("totalMoney"), (s.totalMoney > 0 ? "+" : "") + s.totalMoney.toFixed(2), s.totalMoney > 0 ? "up" : s.totalMoney < 0 ? "down" : "") +
    cell(t("takenCount"), s.taken) + cell(t("skippedBtn"), s.skipped);
  const sc = data.score;
  $("live-score").innerHTML = !sc ? "" : fill(t("liveScore"), {
    d: fmtTime(sc.sinceUtc, { day: "numeric", month: "short", hour: undefined, minute: undefined }),
    n: sc.trades, w: sc.winRate, r: (sc.totalR > 0 ? "+" : "") + sc.totalR,
    bw: sc.backtestWinRate ?? "—", ba: sc.backtestAverageR ?? "—", a: sc.averageR,
  }) + (sc.trades < 20 ? " " + t("liveFew") : "");
}

function renderSignals() {
  const list = $("signal-list");
  if (!data.signals.length) { list.innerHTML = `<div class="empty">${t("noSignals")}</div>`; return; }
  list.innerHTML = data.signals.map((s) => {
    const buy = s.side === "Buy";
    const isOpen = s.status === "Pending" || s.status === "Active";
    let badge = "badge", label = t("status." + s.status);
    if (isOpen) badge += " open";
    else if (s.resultR > 0) badge += " win";
    else if (s.resultR < 0) badge += " loss";
    if (s.resultR != null) label += ` · <span class="ltr">${s.resultR > 0 ? "+" : ""}${s.resultR}R</span>`;
    const tp = (n, v) => `<dt>${t("tp")} ${n}</dt><dd class="ltr ${s.tpHit >= n ? "hit" : ""}">${price(v)}${s.tpHit >= n ? " ✓" : ""}</dd>`;
    const reasons = s.reasons.map((r) => `<li>${esc(t("reasons." + r))}</li>`).join("");
    const myR = s.myResultR;
    const closeNote = s.closeReason ? `<div class="muted small">${esc(t("close." + s.closeReason))}</div>` : "";
    const nextStep = !isOpen ? "" : `<div class="next-step">👉 ${
      s.status === "Pending" ? fill(t("nextEntry"), { p: price(s.entry) })
      : s.tpHit >= 2 ? fill(t("nextTp3"), { p: price(s.tp3) })
      : s.tpHit === 1 ? fill(t("nextTp2"), { p: price(s.tp2), sl: price(s.tp1) })
      : fill(t("nextTp1"), { p: price(s.tp1), sl: price(s.entry) })}</div>`;
    return `<article class="signal ${buy ? "buy" : "sell"} ${isOpen ? "open" : ""}">
      <header>
        <span class="side">${buy ? t("buy") : t("sell")} · ${s.orderType === "Market" ? t("market") : t("limit")}${s.isDemo ? " · DEMO" : ""}</span>
        <span class="${badge}">${label}</span>
      </header>
      <div class="muted small">#${s.id} · ${fmtDateTime(s.createdUtc)}</div>
      <dl class="levels">
        <dt>${t("entry")}</dt><dd class="ltr">${price(s.entry)}</dd>
        <dt>${t("sl")}</dt><dd class="ltr down">${price(s.stopLoss)}</dd>
        ${tp(1, s.tp1)}${tp(2, s.tp2)}${tp(3, s.tp3)}
        ${s.expiresUtc && s.status === "Pending" ? `<dt>${t("expires")}</dt><dd class="ltr">${fmtTime(s.expiresUtc)}</dd>` : ""}
      </dl>
      <div class="muted small">${t("score")}: <span class="ltr">${s.score}/100</span></div>
      <div class="score"><span style="width:${s.score}%"></span></div>
      ${nextStep}
      ${s.lots != null ? `<div class="muted small">${t("lotsLbl")}: <span class="ltr">${s.lots.toFixed(2)} lot · $${(s.riskMoney ?? 0).toFixed(2)}</span></div>` : ""}
      ${myR == null && s.resultR != null && s.riskMoney != null && s.taken !== false ? `<div class="muted small">${t("pnl")}: <span class="ltr ${s.resultR > 0 ? "up" : s.resultR < 0 ? "down" : ""}">${(s.resultR * s.riskMoney).toFixed(2)}$</span></div>` : ""}
      ${myR != null ? `<div class="my-close small">🔒 ${t("myClose")}: <span class="ltr">${price(s.myClosePrice)} · <b class="${myR > 0 ? "up" : myR < 0 ? "down" : ""}">${myR > 0 ? "+" : ""}${myR}R</b>${s.riskMoney != null ? ` · ${(myR * s.riskMoney).toFixed(2)}$` : ""}</span>
        <button data-close="${s.id}">${t("changeClose")}</button><button data-unclose="${s.id}">${t("removeClose")}</button></div>` : ""}
      <div class="journal"><span class="muted small">${t("journalQ")}</span>
        <button class="take ${s.taken === true ? "on" : ""}" data-journal="${s.id}" data-value="${s.taken === true ? "none" : "true"}">${t("took")}</button>
        <button class="skip ${s.taken === false ? "on" : ""}" data-journal="${s.id}" data-value="${s.taken === false ? "none" : "false"}">${t("skippedBtn")}</button>
        ${myR == null && s.taken !== false && !s.isDemo && ["Active", "Closed", "Pending"].includes(s.status) ? `<button class="close-btn" data-close="${s.id}">${t("iClosed")}</button>` : ""}
        <button class="del-btn" data-delete="${s.id}" title="${t("jDelete")}">🗑</button>
      </div>
      <ul class="reasons">${reasons}</ul>
      ${closeNote}
    </article>`;
  }).join("");
}

function renderNews() {
  const n = data.news;
  if (!n) return;
  $("news-note").textContent = fill(t("newsNote"), { b: n.blackoutBeforeMinutes, a: n.blackoutAfterMinutes });
  const highOnly = $("news-high-only").checked;
  const events = n.events.filter((e) => !highOnly || (e.currency === "USD" && e.impact === "High"));
  if (!events.length) { $("news-list").innerHTML = `<p class="muted">${t("noNews")}</p>`; return; }
  const now = Date.now();
  let html = "", lastDay = "";
  for (const e of events) {
    const day = fmtTime(e.timeUtc, { weekday: "long", day: "numeric", month: "long", hour: undefined, minute: undefined });
    if (day !== lastDay) { html += `<div class="news-day">${esc(day)}</div>`; lastDay = day; }
    const time = new Date(e.timeUtc).getTime();
    const blackout = e.currency === "USD" && e.impact === "High" &&
      now >= time - n.blackoutBeforeMinutes * 60000 && now <= time + n.blackoutAfterMinutes * 60000;
    const num = (label, v) => v && `${t(label)}: <span class="ltr">${esc(v)}</span>`;
    const nums = [num("forecast", e.forecast), num("previous", e.previous)].filter(Boolean).join(" · ");
    html += `<div class="news-item ${time < now ? "past" : ""} ${blackout ? "blackout" : ""}">
      <span class="ltr">${fmtTime(e.timeUtc)}</span>
      <span><span class="impact ${esc(e.impact)}"></span> ${esc(e.currency)}</span>
      <span class="ltr" style="text-align:start">${esc(e.title)}</span>
      <span class="nums">${nums}</span>
    </div>`;
  }
  $("news-list").innerHTML = html;
}
$("news-high-only").onchange = renderNews;

function renderSessions() {
  const s = data.sessions;
  if (!s) return;
  const now = Date.now();
  const until = (iso) => {
    const m = Math.max(0, Math.round((new Date(iso).getTime() - now) / 60000));
    return `${Math.floor(m / 60)}h ${m % 60}m`;
  };
  $("session-list").innerHTML = s.sessions.map((x) => `
    <div class="session ${x.isOpen ? "open" : ""} ${x.isKillzone ? "kz" : ""}">
      <span class="name">${esc(t("sessions." + x.key))}</span>
      <span class="ltr">${fmtTime(x.startUtc, { weekday: "short" })} – ${fmtTime(x.endUtc)}</span>
      <span class="when">${x.isOpen ? `<b class="up">${t("open")}</b> · ${t("closesIn")} <span class="ltr">${until(x.endUtc)}</span>`
                                    : `${t("opensIn")} <span class="ltr">${until(x.startUtc)}</span>`}</span>
    </div>`).join("");
}

// ---------- Lot calculator ----------
let calcTouched = false;
["c-balance", "c-risk", "c-entry", "c-sl", "c-contract"].forEach((id) => $(id).addEventListener("input", () => {
  if (id !== "c-entry" && id !== "c-sl") calcTouched = true;
  renderCalc();
}));
$("c-fill").onclick = () => {
  const s = data.signals[0];
  if (!s) return;
  $("c-entry").value = s.entry; $("c-sl").value = s.stopLoss;
  renderCalc();
};
function renderCalc() {
  const bal = +$("c-balance").value, risk = +$("c-risk").value, entry = +$("c-entry").value, sl = +$("c-sl").value;
  const contract = +$("c-contract").value || 100;
  const dist = Math.abs(entry - sl);
  if (!bal || !risk || !entry || !sl || !dist) { $("c-result").innerHTML = ""; return; }
  const money = bal * risk / 100;
  const lots = Math.floor(money / (dist * contract) * 100) / 100;
  $("c-result").innerHTML =
    `<div><small>${t("riskMoney")}</small><b class="ltr">$${money.toFixed(2)}</b></div>` +
    `<div><small>${t("slDistance")}</small><b class="ltr">$${dist.toFixed(2)}</b></div>` +
    `<div><small>${t("lots")}</small><b class="ltr">${Math.max(lots, 0.01).toFixed(2)}</b></div>` +
    // Phase 165: below 0.01 lot it used to show 0.00; now the smallest lot and what it really risks.
    (lots < 0.01 ? `<p class="warn-note">${fill(t("minLotNote"), { m: (dist * contract * 0.01).toFixed(2), p: (dist * contract * 0.01 / bal * 100).toFixed(2) })}</p>` : "");
}

// ---------- Chart ----------
let chart, series, zones = null, priceLines = [];
let chartTf = localStorage.getItem("chartTf") || "M15", lastChartTf = null;
document.querySelectorAll("#tf-bar .tf").forEach((b) => {
  b.classList.toggle("active", b.dataset.tf === chartTf);
  b.onclick = () => {
    chartTf = b.dataset.tf;
    localStorage.setItem("chartTf", chartTf);
    document.querySelectorAll("#tf-bar .tf").forEach((x) => x.classList.toggle("active", x === b));
    loadChart();
  };
});
const zoneCanvas = $("zones");

function applyChartTimeFormat() {
  if (!chart) return;
  chart.applyOptions({
    localization: { timeFormatter: (time) => fmtTime(time, { day: "numeric", month: "short" }) },
    timeScale: { tickMarkFormatter: (time) => fmtTime(time) },
  });
}

function ensureChart() {
  if (chart || !window.LightweightCharts) return;
  chart = LightweightCharts.createChart($("chart"), {
    autoSize: true,
    layout: { background: { color: "#171a21" }, textColor: "#c9c9c9" },
    grid: { vertLines: { color: "#22262f" }, horzLines: { color: "#22262f" } },
    rightPriceScale: { borderColor: "#2a2f3a" },
    timeScale: { borderColor: "#2a2f3a", timeVisible: true, secondsVisible: false },
    crosshair: { mode: 0 },
  });
  series = chart.addCandlestickSeries({
    upColor: "#26a69a", downColor: "#ef5350", borderVisible: false, wickUpColor: "#26a69a", wickDownColor: "#ef5350",
  });
  applyChartTimeFormat();
  requestAnimationFrame(drawZones);
}

async function loadChart() {
  ensureChart();
  if (!chart) return;
  let res;
  $("chart-note").textContent = t("loadingChart");
  try { res = await api(`candles?count=400&tf=${chartTf}`); } catch { $("chart-note").textContent = t("chartError"); return; }
  $("chart-note").textContent = "";
  const tfChanged = res.tf !== lastChartTf;
  lastChartTf = res.tf;
  const candles = res.candles;
  series.setData(candles);
  if (tfChanged) chart.timeScale().fitContent();
  const ov = res.overview || { breaks: [], fvgs: [], orderBlocks: [], sweeps: [] };
  const toSec = (iso) => Math.floor(new Date(iso).getTime() / 1000);
  // BOS / CHoCH are drawn as lines (see drawZones), not as arrows.
  const markers = [
    ...ov.sweeps.map((s) => ({
      time: toSec(s.timeUtc), position: s.direction === "Bullish" ? "belowBar" : "aboveBar",
      color: "#d4af37", shape: "circle", text: "$",
    })),
  ];
  // Past signals: where each was sent and how it ended, snapped to this timeframe's candles.
  const tfSec = { M5: 300, M15: 900, H1: 3600, H4: 14400, D1: 86400 }[res.tf] || 900;
  const first = candles.length ? candles[0].time : 0;
  const snap = (iso) => Math.floor(toSec(iso) / tfSec) * tfSec;
  for (const sg of data.signals) {
    const buy = sg.side === "Buy";
    const t0 = snap(sg.createdUtc);
    if (t0 >= first) markers.push({
      time: t0, position: buy ? "belowBar" : "aboveBar", color: "#d4af37",
      shape: buy ? "arrowUp" : "arrowDown", text: `#${sg.id} ${buy ? "BUY" : "SELL"}`,
    });
    if (sg.closedUtc && sg.resultR != null && snap(sg.closedUtc) >= first) markers.push({
      time: snap(sg.closedUtc), position: "inBar", shape: "circle",
      color: sg.resultR > 0 ? "#26a69a" : sg.resultR < 0 ? "#ef5350" : "#9a9ca3",
      text: `#${sg.id} ${sg.resultR > 0 ? "+" : ""}${sg.resultR}R`,
    });
  }
  markers.sort((a, b) => a.time - b.time);
  series.setMarkers(markers);

  const lastTime = candles.length ? candles[candles.length - 1].time : 0;
  zones = {
    lastTime,
    // A dashed line from the broken swing to the candle that closed beyond it, labelled in the middle.
    lines: ov.breaks.map((b) => ({
      from: toSec(b.swingTimeUtc), to: toSec(b.timeUtc), level: b.level, kind: b.kind,
      bull: b.direction === "Bullish",
    })),
    boxes: [
      ...ov.fvgs.map((f) => ({ from: toSec(f.timeUtc), to: lastTime, top: f.top, bottom: f.bottom, fill: f.direction === "Bullish" ? "rgba(38,166,154,.22)" : "rgba(239,83,80,.22)" })),
      ...ov.orderBlocks.map((o) => ({ from: toSec(o.timeUtc), to: lastTime, top: o.top, bottom: o.bottom, fill: o.direction === "Bullish" ? "rgba(38,166,154,.10)" : "rgba(239,83,80,.10)", stroke: o.direction === "Bullish" ? "#26a69a" : "#ef5350" })),
      ...(ov.asia ? [{ from: toSec(ov.asia.startUtc), to: toSec(ov.asia.endUtc), top: ov.asia.high, bottom: ov.asia.low, fill: "rgba(212,175,55,.06)", stroke: "#d4af37", dash: true }] : []),
    ],
  };

  priceLines.forEach((l) => series.removePriceLine(l));
  priceLines = [];
  const sig = data.signals.find((s) => s.status === "Pending" || s.status === "Active");
  if (sig) {
    const line = (p, color, title, style = 0) => priceLines.push(series.createPriceLine({ price: p, color, lineWidth: 1, lineStyle: style, axisLabelVisible: true, title }));
    line(sig.entry, "#d4af37", (sig.side === "Buy" ? "BUY " : "SELL ") + (sig.orderType === "Market" ? "MKT" : "LMT"));
    line(sig.stopLoss, "#ef5350", "SL");
    line(sig.tp1, "#26a69a", "TP1", 2);
    line(sig.tp2, "#26a69a", "TP2", 2);
    line(sig.tp3, "#26a69a", "TP3", 2);
  }
}

function drawZones() {
  requestAnimationFrame(drawZones);
  if (activeTab !== "chart" || !chart || !zones) return;
  const wrap = $("chart-wrap");
  const dpr = window.devicePixelRatio || 1;
  const w = wrap.clientWidth, h = wrap.clientHeight;
  if (zoneCanvas.width !== w * dpr || zoneCanvas.height !== h * dpr) {
    zoneCanvas.width = w * dpr; zoneCanvas.height = h * dpr;
    zoneCanvas.style.width = w + "px"; zoneCanvas.style.height = h + "px";
  }
  const ctx = zoneCanvas.getContext("2d");
  ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  ctx.clearRect(0, 0, w, h);
  const ts = chart.timeScale();
  const plotRight = w - chart.priceScale("right").width();
  ctx.save();
  ctx.beginPath(); ctx.rect(0, 0, plotRight, h); ctx.clip();
  for (const b of zones.boxes) {
    let x1 = ts.timeToCoordinate(b.from);
    let x2 = b.to >= zones.lastTime ? plotRight : ts.timeToCoordinate(b.to);
    if (x1 == null) x1 = 0;
    if (x2 == null) x2 = plotRight;
    const y1 = series.priceToCoordinate(b.top), y2 = series.priceToCoordinate(b.bottom);
    if (y1 == null || y2 == null) continue;
    ctx.fillStyle = b.fill;
    ctx.fillRect(x1, y1, x2 - x1, y2 - y1);
    if (b.stroke) {
      ctx.setLineDash(b.dash ? [4, 4] : []);
      ctx.strokeStyle = b.stroke; ctx.lineWidth = 1;
      ctx.strokeRect(x1 + 0.5, y1 + 0.5, x2 - x1, y2 - y1);
    }
  }
  for (const l of zones.lines || []) {
    const x1 = ts.timeToCoordinate(l.from) ?? 0, x2 = ts.timeToCoordinate(l.to); // swing older than the chart: start at the left edge
    const y = series.priceToCoordinate(l.level);
    if (x1 == null || x2 == null || y == null) continue;
    const color = l.bull ? "#26a69a" : "#ef5350";
    const yy = Math.round(y) + 0.5;
    ctx.setLineDash(l.kind === "CHoCH" ? [6, 3] : [3, 3]);
    ctx.strokeStyle = color;
    ctx.lineWidth = l.kind === "CHoCH" ? 1.5 : 1;
    ctx.beginPath(); ctx.moveTo(x1, yy); ctx.lineTo(x2, yy); ctx.stroke();
    ctx.setLineDash([]);
    ctx.font = `${l.kind === "CHoCH" ? "bold " : ""}11px Segoe UI, sans-serif`;
    ctx.fillStyle = color;
    ctx.textAlign = "center";
    ctx.textBaseline = l.bull ? "bottom" : "top";
    ctx.fillText(l.kind, (x1 + x2) / 2, l.bull ? yy - 2 : yy + 2);
  }
  ctx.restore();
}

// ---------- Journal ----------
document.addEventListener("click", async (e) => {
  const b = e.target.closest("[data-journal]");
  if (!b) return;
  await fetch(`/api/signals/${b.dataset.journal}/taken?value=${b.dataset.value}`, { method: "POST" });
  loadSignals();
});

// ---------- Your own close price ----------
document.addEventListener("click", async (e) => {
  const c = e.target.closest("[data-close]"), u = e.target.closest("[data-unclose]");
  if (c) {
    const value = prompt(fill(t("myCloseAsk"), { id: c.dataset.close }));
    if (!value) return;
    const res = await fetch(`/api/signals/${c.dataset.close}/close?price=${encodeURIComponent(value.trim())}`, { method: "POST" });
    if (!res.ok) { const err = await res.json().catch(() => ({})); alert(err.error || "Error"); return; }
  } else if (u) {
    await fetch(`/api/signals/${u.dataset.unclose}/close`, { method: "DELETE" });
  } else return;
  loadSignals();
});

// ---------- Journal admin: delete a signal, clear all marks, delete finished signals (a backup is made first) ----------
document.addEventListener("click", async (e) => {
  const d = e.target.closest("[data-delete]");
  if (!d || !confirm(fill(t("jDeleteAsk"), { id: d.dataset.delete }))) return;
  const r = await fetch(`/api/signals/${d.dataset.delete}`, { method: "DELETE" });
  const j = await r.json().catch(() => ({}));
  if (!r.ok) { alert(j.error || "Error"); return; }
  loadSignals();
});
$("j-reset").onclick = async () => {
  if (!confirm(t("jResetAsk"))) return;
  const j = await (await fetch("/api/journal/reset", { method: "POST" })).json();
  alert(fill(t("jResetDone"), { n: j.changed }));
  loadSignals();
};
$("j-wipe").onclick = async () => {
  if (!confirm(t("jWipeAsk"))) return;
  const j = await (await fetch("/api/journal/wipe", { method: "POST" })).json();
  alert(j.deleted ? fill(t("jWipeDone"), { n: j.deleted, b: j.backup }) : t("jNothing"));
  loadSignals();
};

// ---------- Risk ----------
let riskData = null;
async function loadRisk() {
  try { riskData = await api("risk"); } catch { return; }
  const r = riskData.settings;
  $("r-balance").value = r.balance; $("r-risk").value = r.riskPercent; $("r-daily").value = r.dailyLossPercent;
  $("r-max").value = r.maxDrawdownPercent; $("r-streak").value = r.maxLossesInRow; $("r-contract").value = r.contractSize;
  $("o-value").value = riskData.priceOffset;
  // The lot calculator starts from your own account (not the 10,000 placeholder) until you type something there.
  if (!calcTouched) {
    $("c-balance").value = riskData.status ? riskData.status.equity : r.balance;
    $("c-risk").value = r.riskPercent; $("c-contract").value = r.contractSize;
    renderCalc();
  }
  $("o-price").textContent = data.state && data.state.price != null ? price(data.state.price) : "—";
  renderRisk();
}
function meter(label, used, limit) {
  const p = limit > 0 ? Math.min(1, used / limit) : 0;
  const color = p >= 0.7 ? "var(--sell)" : p >= 0.4 ? "var(--warn)" : "var(--buy)";
  return `<div class="meter"><div class="row"><span>${label}</span><span class="ltr">$${used.toFixed(2)} / $${limit.toFixed(2)} (${Math.round(p * 100)}%)</span></div>
    <div class="bar"><span style="width:${p * 100}%; background:${color}"></span></div></div>`;
}
function renderRisk() {
  if (!riskData) return;
  const s = riskData.status;
  $("risk-status").innerHTML =
    `<div class="stats">
      <div><small>${t("equityNow")}</small><b class="ltr">$${s.equity.toFixed(2)}</b></div>
      <div><small>${t("nextRisk")}</small><b class="ltr">$${s.nextRiskMoney.toFixed(2)}</b></div>
      <div><small>${t("lossesToday")}</small><b class="ltr">${s.lossesInRowToday} / ${riskData.settings.maxLossesInRow}</b></div>
    </div><br>` +
    meter(t("dailyUsed"), s.dailyUsed, s.dailyLimit) +
    meter(t("ddUsed"), s.drawdownUsed, s.drawdownLimit) +
    (s.openRisk > 0 ? `<p class="muted small">${t("openRisk")}: <span class="ltr">$${s.openRisk.toFixed(2)}</span></p>` : "") +
    `<p class="${s.canTrade ? "state-ok" : "state-block"}">${s.canTrade ? t("canTrade") : t("block." + s.blockReason)}</p>`;
}
$("r-save").onclick = async () => {
  const body = {
    balance: +$("r-balance").value, riskPercent: +$("r-risk").value, dailyLossPercent: +$("r-daily").value,
    maxDrawdownPercent: +$("r-max").value, maxLossesInRow: +$("r-streak").value, contractSize: +$("r-contract").value,
  };
  const r = await fetch("/api/risk", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
  const j = await r.json();
  $("r-msg").textContent = r.ok ? t("saved") : "❌ " + j.error;
  if (r.ok) { riskData = { ...riskData, ...j }; renderRisk(); }
};

$("o-save").onclick = async () => {
  const r = await fetch(`/api/offset?value=${encodeURIComponent(+$("o-value").value || 0)}`, { method: "POST" });
  const j = await r.json();
  $("o-msg").textContent = r.ok ? t("offsetSaved") : "❌ " + j.error;
};
$("o-calc").onclick = () => {
  const broker = +$("o-broker").value;
  if (!broker || !data.state || data.state.price == null) return;
  const current = (+$("o-value").value || 0);
  // The app price already includes the current offset; add the remaining difference.
  $("o-value").value = (current + broker - data.state.price).toFixed(2);
};

// ---------- Backtest ----------
let btData = null, btChart = null, btSeries = null, btTimer = null;
async function loadAnalytics() {
  let a;
  try { a = await api("analytics"); } catch { return; }
  const sign = (v) => (v > 0 ? "+" : "") + v;
  const label = (k) => (T[lang].an && T[lang].an[k]) || k;
  let summary = a.trades ? fill(t("anSummary"), { n: a.trades }) + (a.trades < 30 ? " " + t("anFew") : "") : t("anNone");
  if (a.myTrades) summary += " " + fill(t("anMine"), { n: a.myTrades, r: sign(a.myTotalR) });
  if (a.comparedTrades) summary += " " + fill(t("anVsBot"), { n: a.comparedTrades, r: sign(a.myMinusBotR) });
  $("an-summary").textContent = summary;
  const all = [...a.bySession, ...a.bySide, ...a.byScore, ...a.byOrderType, ...a.byWeekday];
  const maxAbs = Math.max(1, ...all.map((g) => Math.abs(g.totalR)));
  const block = (title, rows) => !rows.length ? "" : `<h3 class="small">${title}</h3>` + rows.map((g) => `<div class="month-row">
      <span>${esc(label(g.key))}</span>
      <div><div class="mbar" style="width:${Math.abs(g.totalR) / maxAbs * 100}%; background:${g.totalR >= 0 ? "var(--buy)" : "var(--sell)"}"></div>
        <span class="muted small">${g.trades} ${t("trades")} · ${g.winRate}%</span></div>
      <b class="ltr ${g.totalR >= 0 ? "up" : "down"}">${sign(g.totalR)}R</b></div>`).join("");
  $("an-groups").innerHTML = block(t("anSession"), a.bySession) + block(t("anSide"), a.bySide) + block(t("anScore"), a.byScore) +
    block(t("anOrder"), a.byOrderType) + block(t("anDay"), a.byWeekday);
  loadShadow();
}

async function loadShadow() {
  let d;
  try { d = await api("shadow"); } catch { return; }
  const c = d.compare, sign = (v) => (v > 0 ? "+" : "") + v;
  const row = (name, trades, win, total, avg) =>
    `<tr><td>${name}</td><td class="ltr">${trades}</td><td class="ltr">${win}%</td><td class="ltr ${total >= 0 ? "up" : "down"}">${sign(total)}R</td><td class="ltr">${sign(avg)}R</td></tr>`;
  let html = `<h3 class="small">${t("anShadow")}</h3><table class="tbl"><tr><th></th><th>#</th><th>%</th><th>R</th><th>${t("anAvg")}</th></tr>` +
    row(`SMC · ${t("anLive")}`, c.main.trades, c.main.winRate, c.main.totalR, c.main.averageR) +
    row(`London · ${t("anLive")}`, c.live.trades, c.live.winRate, c.live.totalR, c.live.averageR);
  if (c.mainBacktest && c.backtest) html +=
    row(`SMC · ${t("anBt")}`, c.mainBacktest.closed, c.mainBacktest.winRate, c.mainBacktest.totalR, c.mainBacktest.averageR) +
    row(`London · ${t("anBt")}`, c.backtest.trades, c.backtest.winRate, c.backtest.totalR, c.backtest.averageR);
  $("an-shadow").innerHTML = html + "</table>";
}

async function loadBacktest() {
  if (!riskData) loadRisk();
  loadAnalytics();
  try { btData = await api("backtest"); } catch { return; }
  renderBacktest();
  clearTimeout(btTimer);
  if (btData.running) btTimer = setTimeout(loadBacktest, 2000);
}
$("bt-run").onclick = async () => { await fetch("/api/backtest", { method: "POST" }); loadBacktest(); };
function renderBacktest() {
  const d = btData;
  if (!d) return;
  $("bt-run").disabled = d.running;
  $("bt-status").textContent = d.running ? (d.stage === "download" ? t("btDownload") : fill(t("btReplay"), { p: Math.round(d.progress) }))
    : d.error ? "❌ " + d.error : d.finishedUtc ? fill(t("btDone"), { t: fmtDateTime(d.finishedUtc) }) : t("btNone");
  const b = d.result;
  $("bt-chart-card").hidden = $("bt-months-card").hidden = !b;
  if (!b) { $("bt-stats").innerHTML = ""; return; }
  const sign = (v) => (v > 0 ? "+" : "") + v;
  const cell = (label, value, cls = "") => `<div><small>${label}</small><b class="ltr ${cls}">${value}</b></div>`;
  const riskMoney = riskData ? riskData.status.nextRiskMoney : null;
  $("bt-stats").innerHTML =
    cell(t("btPeriod"), `${fmtTime(b.fromUtc, { day: "numeric", month: "short", hour: undefined, minute: undefined })} – ${fmtTime(b.toUtc, { day: "numeric", month: "short", hour: undefined, minute: undefined })}`) +
    cell(t("btSignals"), b.signals) + cell(t("btClosed"), b.closed) +
    cell(t("btWinRate"), b.winRate + "%") +
    cell(t("btTotalR"), sign(b.totalR) + "R", b.totalR > 0 ? "up" : "down") +
    cell(t("btAvgR"), sign(b.averageR) + "R") + cell(t("btPf"), b.profitFactor) +
    cell(t("btMaxDd"), b.maxDrawdownR + "R", "down") + cell(t("btStreak"), b.longestLosingStreak) +
    cell(t("wins"), b.wins, "up") + cell(t("losses"), b.losses, "down") + cell(t("btExpired"), `${b.expired} / ${b.cancelled}`) +
    (riskMoney ? cell(t("btMoney"), `${b.totalR * riskMoney >= 0 ? "+" : ""}$${(b.totalR * riskMoney).toFixed(0)}`, b.totalR > 0 ? "up" : "down") : "");

  const maxAbs = Math.max(1, ...b.months.map((m) => Math.abs(m.r)));
  $("bt-months").innerHTML = b.months.map((m) => `<div class="month-row">
      <span class="ltr">${m.month}</span>
      <div><div class="mbar" style="width:${Math.abs(m.r) / maxAbs * 100}%; background:${m.r >= 0 ? "var(--buy)" : "var(--sell)"}"></div>
        <span class="muted small">${m.trades} ${t("trades")} · ${m.wins}W / ${m.losses}L</span></div>
      <b class="ltr ${m.r >= 0 ? "up" : "down"}">${sign(m.r)}R</b></div>`).join("");

  if (!window.LightweightCharts) return;
  if (!btChart) {
    btChart = LightweightCharts.createChart($("bt-chart"), {
      autoSize: true, layout: { background: { color: "#171a21" }, textColor: "#c9c9c9" },
      grid: { vertLines: { color: "#22262f" }, horzLines: { color: "#22262f" } },
      timeScale: { timeVisible: false }, rightPriceScale: { borderColor: "#2a2f3a" },
    });
    btSeries = btChart.addBaselineSeries({ baseValue: { type: "price", price: 0 },
      topLineColor: "#26a69a", topFillColor1: "rgba(38,166,154,.3)", topFillColor2: "rgba(38,166,154,.02)",
      bottomLineColor: "#ef5350", bottomFillColor1: "rgba(239,83,80,.02)", bottomFillColor2: "rgba(239,83,80,.3)" });
  }
  // Equity points can share a timestamp; the chart needs strictly increasing times.
  const pts = [];
  for (const p of b.equity) {
    const time = pts.length && p.time <= pts[pts.length - 1].time ? pts[pts.length - 1].time + 1 : p.time;
    pts.push({ time, value: p.r });
  }
  btSeries.setData(pts);
  btChart.timeScale().fitContent();
}

// ---------- Start ----------
applyLang();
tick();
setInterval(tick, 1000);
loadState(); loadSignals(); loadNews(); loadSessions();
setInterval(loadState, 30000);
setInterval(loadSignals, 60000);
setInterval(loadSessions, 60000);
setInterval(loadNews, 300000);
setInterval(() => { if (activeTab === "chart") loadChart(); }, 60000);

// ---------- Sales (selling signals) ----------
let salesData = null;
async function loadSales() {
  try { salesData = await api("sales"); } catch { return; }
  const d = salesData, st = d.settings;
  const cell = (label, value) => `<div><small>${label}</small><b class="ltr">${value}</b></div>`;
  $("sales-stats").innerHTML = cell(t("sUsers"), d.users) + cell(t("sActive"), d.active) + cell(t("sVip"), d.vip) +
    cell(t("sWithCredits"), d.withCredits) + cell(t("sStars"), "⭐ " + d.stars) + cell(t("sUsd"), d.usd.toFixed(2));
  $("s-enabled").checked = st.enabled; $("s-trial").value = st.trialSignals; $("s-wallet").value = st.cryptoWallet;
  $("s-network").value = st.cryptoNetwork; $("s-support").value = st.supportContact; $("s-referral").value = st.referralBonus; $("s-teaser").checked = st.channelTeaser;
  renderPackages(st.packages);
  $("s-payments").innerHTML = !d.payments.length ? `<p class="muted small">—</p>` : `<table class="tbl"><tr><th>#</th><th></th><th></th><th></th><th></th><th></th><th></th></tr>` +
    d.payments.map((p) => `<tr><td class="ltr">${esc(p.id)}</td><td>${esc(p.user || String(p.chatId))}</td><td>${esc(p.method)} · ${esc(p.packageId)}</td>
      <td class="ltr">${p.stars ? "⭐" + p.stars : ""}${p.usd ? " " + p.usd + " USDT" : ""}</td><td class="ltr small">${esc(p.reference || "")}</td>
      <td>${esc(p.status)}</td><td>${p.status === "pending" ? `<button data-pay="${p.id}" data-ok="true">${t("approve")}</button> <button data-pay="${p.id}" data-ok="false">${t("reject")}</button>` : fmtDateTime(p.createdUtc)}</td></tr>`).join("") + `</table>`;
  const now = Date.now();
  $("s-users").innerHTML = !d.subscribers.length ? `<p class="muted small">—</p>` : `<table class="tbl"><tr><th></th><th>ID</th><th>${t("credits")}</th><th>VIP</th><th>${t("paid")}</th><th>${t("joined")}</th><th></th></tr>` +
    d.subscribers.map((u) => `<tr><td>${u.blocked ? "⛔ " : u.gone ? "💤 " : ""}${esc(u.display)}</td><td class="ltr">${u.chatId}</td><td class="ltr">${u.credits}</td>
      <td>${u.unlimited ? "♾" : u.vipUntilUtc && new Date(u.vipUntilUtc).getTime() > now ? fmtDateTime(u.vipUntilUtc) : "—"}</td>
      <td class="ltr">${u.starsPaid ? "⭐" + u.starsPaid : ""} ${u.usdPaid ? u.usdPaid + "$" : ""}</td><td>${fmtDateTime(u.joinedUtc)}</td>
      <td><button data-block="${u.chatId}" data-value="${!u.blocked}">${u.blocked ? t("unblock") : t("block")}</button></td></tr>`).join("") + `</table>`;
}
function renderPackages(packages) {
  $("s-packages").innerHTML = `<table class="tbl"><tr><th>${t("pkId")}</th><th>${t("pkTitle")}</th><th>${t("pkSignals")}</th><th>${t("pkDays")}</th><th>${t("pkStars")}</th><th>${t("pkUsd")}</th><th></th></tr>` +
    packages.map((p) => `<tr class="pk"><td><input class="ltr" data-f="id" value="${esc(p.id)}" size="5"></td><td><input data-f="title" value="${esc(p.title)}" size="14"></td>
      <td><input type="number" data-f="signals" value="${p.signals}" min="0" style="width:60px"></td><td><input type="number" data-f="days" value="${p.days}" min="0" style="width:60px"></td>
      <td><input type="number" data-f="stars" value="${p.stars}" min="0" style="width:70px"></td><td><input type="number" data-f="cryptoUsd" value="${p.cryptoUsd}" min="0" step="0.5" style="width:70px"></td>
      <td><button data-delpack>✕</button></td></tr>`).join("") + `</table>`;
}
function readPackages() {
  return [...document.querySelectorAll("#s-packages tr.pk")].map((tr) => {
    const v = (f) => tr.querySelector(`[data-f="${f}"]`).value;
    return { id: v("id").trim(), title: v("title").trim(), signals: +v("signals") || 0, days: +v("days") || 0, stars: +v("stars") || 0, cryptoUsd: +v("cryptoUsd") || 0 };
  });
}
$("s-addpack").onclick = () => renderPackages([...readPackages(), { id: "new", title: "", signals: 10, days: 0, stars: 250, cryptoUsd: 10 }]);
$("s-save").onclick = async () => {
  const body = { ...salesData.settings, referralBonus: +$("s-referral").value || 0, channelTeaser: $("s-teaser").checked, enabled: $("s-enabled").checked, trialSignals: +$("s-trial").value || 0, cryptoWallet: $("s-wallet").value.trim(),
    cryptoNetwork: $("s-network").value.trim(), supportContact: $("s-support").value.trim(), packages: readPackages() };
  const r = await fetch("/api/sales/settings", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
  const j = await r.json();
  $("s-msg").textContent = r.ok ? t("saved") : "❌ " + j.error;
  if (r.ok) loadSales();
};
async function giveOrTake(kind) {
  const r = await fetch(`/api/sales/${kind}?who=${encodeURIComponent($("g-who").value.trim())}&what=${encodeURIComponent($("g-what").value.trim())}`, { method: "POST" });
  const j = await r.json();
  $("g-msg").textContent = r.ok ? j.message : "❌ " + j.error;
  loadSales();
}
$("g-give").onclick = () => giveOrTake("give");
$("g-take").onclick = () => giveOrTake("take");
document.addEventListener("click", async (e) => {
  const del = e.target.closest("[data-delpack]");
  if (del) { del.closest("tr").remove(); return; }
  const pay = e.target.closest("[data-pay]"), blk = e.target.closest("[data-block]");
  if (pay) await fetch(`/api/sales/payments/${pay.dataset.pay}?approve=${pay.dataset.ok}`, { method: "POST" });
  else if (blk) await fetch(`/api/sales/block?who=${blk.dataset.block}&value=${blk.dataset.value}`, { method: "POST" });
  else return;
  loadSales();
});
