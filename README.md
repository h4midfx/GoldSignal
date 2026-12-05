# GoldSignal: XAUUSD SMC signals (M15)

A web app that checks gold (XAUUSD) every 15 minutes with Smart Money Concepts rules and sends
limit or market signals with a stop loss and 3 take-profit levels. The app is in Dari and English, with a Telegram bot,
market hours, an economic calendar with a news filter, and a lot-size calculator.

> ⚠️ This is not financial advice. No system wins every trade. Run it on a demo account for several weeks
> before you use it on a prop account.

## How a signal is found

On every closed 15-minute candle, for buys (sells use the same rules on the chart turned upside down):

| Step | Rule | Points |
|---|---|---|
| H1 trend | Last H1 structure break is bullish (required) | 15 |
| H4 trend | H4 bullish (+15). If H4 is bearish, no buy | 15 |
| M15 break | Fresh BOS (+5) or CHoCH (+10), at most 12 candles old | 10 |
| Liquidity sweep | The move started by taking the Asian low or a previous swing low | 20 |
| FVG | Entry at the middle of an untouched fair value gap left by the move | 15 |
| Order block | Fresh order block where the move started | 10 |
| Discount | Entry is in the lower half of the move (premium for sells) | 10 |
| Killzone | London (02–05 NY) or New York (07–10 NY) killzone | 5 |

* A signal needs at least **70/100** points (`MinScore`), and only comes in the London and New York killzones (`KillzoneOnly`).
* Limit entries sit at the near edge of the FVG (`EntryMode: Edge`); TP1 is at 1R (`Tp1R`).
* **Market** order if the price is already inside the zone, otherwise **limit**. A limit order is cancelled after 2 hours,
  or if the price reaches TP1 before the entry is filled.
* **SL**: below the swept low, plus a small buffer. Setups whose stop is wider than 3× ATR are skipped.
* **TP1** = 1.5R (close 50%, move SL to entry), **TP2** = next untouched swing high, between 2R and 4R
  (close 30%, move SL to TP1), **TP3** = at least 4R (close 20%).
* Only **one open signal at a time**.
* **News filter**: no new signals from 30 minutes before to 30 minutes after high-impact USD news (NFP, CPI, FOMC…),
  and limit orders that have not been filled are cancelled.
* H1 and H4 candles are built from the M15 candles, so only one price request is made every 15 minutes.

## Run it

You need the .NET 10 SDK.

```powershell
dotnet run --project src/GoldSignal.Web
```

Open the address it prints (for example http://localhost:5155). Without settings it runs in **DEMO mode**
with made-up prices. These are only for trying the app; never trade them.

## Real prices and Telegram

1. Get a free API key at https://twelvedata.com (the free plan allows 800 requests a day; the app uses about 100).
2. Create a Telegram bot with **@BotFather** and copy the token. Send your bot a message, then open
   `https://api.telegram.org/bot<TOKEN>/getUpdates` to find your `chat.id`.
3. Copy `src/GoldSignal.Web/appsettings.Local.example.json` to `appsettings.Local.json` in the same folder and fill in
   your values. Git ignores this file, so your keys stay private.

The Twelve Data price can differ a little from your prop firm's price. Always check the levels on your own chart.

### Sharing signals with other people

The bot only answers commands from your own `TelegramChatId`, because commands can change your settings and journal.
To let other people follow the signals:

1. Create a Telegram channel (or group) and add your bot as an **admin** that can post messages.
2. Put its ID in `appsettings.Local.json`: `"TelegramChannelId": "@your_channel_name"` for a public channel,
   or the number starting with `-100` for a private one.
3. Restart the app.

Every new signal, chart and trade update (TP hit, SL, cancelled…) is then posted to the channel too. The channel copy
leaves out your lot size and the journal buttons, so your account size and journal stay private. Commands, settings,
reports and the journal still work only in your own chat.

## Settings (`appsettings.json` → `GoldSignal:Signals`)

| Setting | Default | Meaning |
|---|---|---|
| `MinScore` | 70 | Minimum score to send a signal |
| `KillzoneOnly` | true | Only London / New York killzones |
| `EntryMode` | Edge | Limit entry at the FVG edge ("Mid" = middle) |
| `Tp1R` | 1.0 | First take profit in R |
| `RequireSweep` / `RequireH4` | false / false | Extra filters |
| `CostPerTrade` | 0.35 | Backtest only: spread + commission, $ per ounce |
| `MaxBreakAgeCandles` | 12 | How old (in M15 candles) the structure break may be |
| `LimitExpiryCandles` | 8 | Cancel an unfilled limit after this many candles |
| `MaxRiskAtr` / `MinRiskAtr` | 3.0 / 0.6 | Allowed stop distance, in ATR(14) |
| `NewsBlackoutBeforeMinutes` / `AfterMinutes` | 30 / 30 | News pause window |

## Project layout

* `src/GoldSignal.Core`: SMC detection (swings, BOS/CHoCH, FVG, order blocks, sweeps), signal engine, trade tracker, market hours.
* `src/GoldSignal.Web`: background worker, Twelve Data and demo prices, Forex Factory calendar, Telegram, SQLite store, API and the web page (`wwwroot`).
* `tests/GoldSignal.Tests`: unit tests and a replay test that runs the engine candle by candle.

## Backtest results (honest)

Over 14 months of real 15-minute data (Sep 2025 – Dec 2026), after $0.35/oz costs, the current settings made
47 trades: 66% won, +15.3R, biggest drop 4.1R. **But** a walk-forward test (choose settings on the past,
trade the next months) lost 8.2R, so the strategy does **not** have a proven edge yet. Forward-test on a demo
account before using it on a prop account.

## Step 2 and 3 features

* **Prop risk manager** (`/risk`, Risk page): account size, risk per trade, daily loss limit, max loss,
  losses in a row. No new signal when one more losing trade would break a limit. Each signal shows the lot size.
* **Journal**: "took it / skipped it" buttons under every signal (Telegram and web). Skipped signals don't count.
* **Backtest** (`/backtest run`, Backtest page): about 7 months of real 15-minute history, replayed candle by candle.
* **Daily report** at 22:00 (bot time zone), Monday to Friday, or `/report` any time.
* **Chart timeframes** M5, M15, H1, H4, D1 with SMC drawings, plus past signals and their results.
* **Broker price offset** (`/offset broker 3667.20`, Risk page): shifts all prices to match FTMO / FundedNext charts.
* **Web password** (`GoldSignal:WebPassword`): required before running the app on a server. See `docs/DEPLOY.md`.
* **Strategy options** for tuning: `RequireSweep`, `KillzoneOnly`, `Tp1R` (in `GoldSignal:Signals`).
  `tests/GoldSignal.Tests/TuningRun.cs` compares settings on the first 60% of the history and checks them on the last 40%
  (run with the environment variable `GS_HISTORY` pointing at `data/history-m15.json`).

## Step 4 and 5 features

* **BOS / CHoCH lines** on the chart: a dashed line from the broken high or low to the candle that broke it.
* **Chart picture** with every Telegram signal (entry, SL, TPs, zone, BOS/CHoCH).
* **News reminder** 15 minutes before high-impact USD news.
* **Live scoreboard** (`/score`, Signals page): real results since `StrategySince`, next to the backtest.
* **Weekly report** every Friday with the daily report, plus a picture of the live results (equity curve in R)
  against the backtest average. `/week` shows the text any time. Sent to your own chat only, never the channel.
* **Price-feed alert**: if no fresh prices arrive for 45 minutes while the market is open (API key used up,
  internet down…), the bot tells you on Telegram, and again when prices are back.

## Step 6, 7, 8 and 9 features

**6. Closing a trade yourself.** Under every signal in Telegram there is a **🔒 I closed it** button (and `/close`;
on the web page a **🔒 I closed it** button on the card). The bot asks for your close price (your broker's chart),
saves it and works out your real result: parts the plan closes at TPs the bot saw hit count at those TPs, the rest at
your price. Your result is used for the account, daily loss limit and reports. The bot still follows the signal to the end,
so the strategy scoreboard can still be compared with the backtest. Typing `/close 3 3745.20` also works, and so do
Dari digits.

**7. Running all the time.**
* After a restart, the bot tells you if it was off while the market was open (signals may have been missed).
* A daily backup of the database and settings goes to `data/backups/` (the last 14 days are kept).
* `scripts/start-bot.ps1` starts the bot and restarts it after a crash. `scripts/install-autostart.ps1` makes Windows
  start it when you log in. `scripts/deploy-server.ps1 -Server 1.2.3.4` publishes it to a Linux server (see `docs/DEPLOY.md`).

**8. Results analysis.** `/analysis` (and the Backtest page) shows the real results by session (London / New York
killzone), side, score, order type and weekday, and how your own closes compare with the bot's plan.
`/export` (or the download button) gives all signals as a CSV file for Excel.

**9. Selling signals.** Anyone can open the bot in Telegram and press Start:
* New users get free test signals (default **5**, set by the admin).
* More signals are bought with **Telegram Stars** (paid inside Telegram) or **USDT**: the user sends the transaction ID
  and the admin checks the wallet and taps Approve.
* Packages: a number of signals, or VIP = unlimited signals for some days. Prices are set by the admin.
* Users who get a signal also get its TP/SL updates. Users with no signals left get a short "new signal, /buy" notice
  (at most every 12 hours). Demo signals are never sent to users.
* Admin (your own chat): `/admin`, `/users`, `/give @user 10` (or `30d`, `unlimited`), `/take`, `/block`, `/unblock`,
  `/payments`, `/refund`, `/broadcast`, `/sales` (trial, packages, wallet, on/off). The same is on the web page under **💎 Sales**.
* If `TelegramChannelId` is set, the channel still gets every signal for free. Clear it if you sell signals.

> Before selling: the strategy has no proven edge yet (see Backtest results). Selling trading signals may need a
> licence in some countries, and Telegram's rules say digital goods in bots should be paid with Stars. Check both first.


## Step 10 features (growing sales and building trust)

* **Invite friends:** `/invite` gives each user a personal link (`t.me/<bot>?start=ref_<id>`). When an invited friend
  makes their first payment, the inviter gets free signals (default 3, `/sales referral 3`).
* **Promo codes:** `/promo add GOLD5 5 100` = 5 free signals for the first 100 users (`7d` = 7 VIP days; an optional
  fifth number = days the code is valid). Users type `/promo GOLD5`. Each user can use a code once. `/promo list`, `/promo del GOLD5`.
* **VIP reminders:** users get a message 3 days before their VIP ends, and again when it has ended.
* **Public history:** `/history` shows every real signal with its result, losses included, so buyers can judge the bot honestly.

## Step 11 features (English and personal lot size)
- **English for subscribers**: `/lang` (or the 🌐 button) switches a user between Dari and English. New users whose Telegram app is not in Dari/Farsi/Pashto start in English. Signals, TP/SL updates, the shop, payments, history, invites and reminders are all in the user's language. The command menu is in English for English Telegram apps.
- **Personal lot size**: `/lot 5000 1` = a $5000 account with 1% risk per trade. Every signal then shows that user's own lot size and money at risk (gold: 100 oz per lot, silver: 5000 oz). `/lot off` turns it off.
- **News warning for open trades**: before high-impact USD news, everyone who holds an open (filled) signal gets a warning to check their stop loss.

## Step 12 features (free channel, 3-month VIP, public status page)
- **Channel teaser mode** (on by default when selling and `TelegramChannelId` is set): the public channel gets only "new BUY/SELL signal sent to members" with the score and a link to the bot. TP hits are posted, and when the trade is over the full levels and the result are posted, so the channel shows every result, wins and losses. Switch: `/sales teaser on|off` or the checkbox in the 💎 Sales tab.
- **Weekly results post**: every Friday the channel gets the week's signals with the bot's result (no account money).
- **VIP 3 months** package (`vip90`): 90 days for 3600⭐ / 120 USDT (20% cheaper than 3 × one month). Added once to existing setups; if you delete it, it stays deleted.
- **Public status page** `/status` (no login, even with `WebPassword`): bot running or not, market open, live score, a results chart (total R after each signal), and every finished signal. Open signals are only counted, never shown.

## Step 13 features (shadow strategy)
- A second, much simpler strategy runs in the **shadow**: a London breakout (Asian range 00:00–07:00 UTC; first 15-minute close outside it before 10:00 UTC; stop at the middle of the range; target 2R; closed at 16:00 UTC if neither is hit). It is **only recorded** (`data/shadow-london.json`), never sent.
- `/analysis` in Telegram and the analysis card on the 🧪 Backtest tab compare it with the SMC strategy: live since the settings went live, and on the backtest's price history (`/api/shadow`).
- Use it as a reference point: if after 30+ trades the plain breakout does better per trade than SMC, the SMC filters are not adding value.

## Step 14 features (silver as a second market)
- Turn on more markets in `appsettings.Local.json`: `"GoldSignal": { "ExtraSymbols": ["XAG/USD"] }`. The same SMC strategy scans silver every 15 minutes (about 96 more Twelve Data requests a day; the free plan has 800).
- One open signal at a time **per market**; the prop risk rules (daily loss, open risk) count all markets together.
- Silver signals show 3 decimals, say XAGUSD/نقره, and use 5000 oz per lot for the lot size (yours and subscribers'). The broker price offset (`/offset`) is for gold only.
- The web page's chart and analysis still show gold; silver signals appear in the signal list, Telegram, the status page and the reports.

## Step 15 features (MT5 copy-trading EA)
- `mt5/GoldSignalCopier.mq5`: an MT5 Expert Advisor that reads `/api/ea/signals` and places the trades with your risk %, split 50/30/20 over TP1/TP2/TP3, moves the stop like the bot, and cancels or closes when the bot does. **Demo accounts only** unless you turn on `AllowLiveAccount`. Setup: `mt5/README.md`.
- The feed needs `EaKey` in `appsettings.Local.json` (sent as the `X-EA-Key` header); without it the feed is off.

## Step 16 features (journal admin)
- Telegram (admin only): the «📓 ژورنال» button shows the last 10 signals with 🧹 (clear) and 🗑 (delete) buttons. Typed `/journal` still works: `/journal clear 12` clears "took it / skipped" and your own close of #12; `/journal reset` clears them for all signals; `/journal del 12` deletes #12; `/journal wipe` deletes all finished signals (open ones stay). Reset, delete and wipe ask for confirmation with a button.
- Web page: a 🗑 button on every signal card, and "Clear the whole journal" / "Delete finished signals" under the stats.
- Every delete makes a backup first (`data/backups/before-delete-….db`), and a deleted setup is never sent again.

## Step 17 features (auto trade from Telegram, buttons only)
- **No new `/` commands.** Everything is a button. The admin keyboard has «📓 ژورنال», «🤖 ترید خودکار», «👑 فروش و کاربران» (sales and user actions as inline buttons; anything that needs input asks for it with a reply prompt) and «📊 گزارش‌ها و فایل». Subscribers get «🤖 Auto trade», and «📦 My lot size» now asks for the size in a reply. `journal`, `lot` and `lang` were taken out of the command menu.
- **Auto trade (MetaApi):** in «🤖 Auto trade» a user taps Connect and sends their MT5 login, server and password. The password is sent once to MetaApi and is **never stored**; the bot deletes that Telegram message at once. The account is checked, then auto trade stays **off** until the user turns it on. Settings: risk % per trade (default 0.5%), and the symbol names at their broker (e.g. `XAUUSD.m`).
- Each new signal is placed with the user's risk, split 50/30/20 over TP1/TP2/TP3 (one position at TP2 when the lot is too small). A limit order is used while the price is on the right side; otherwise it enters at market only within 0.3R of the entry. The stop is moved like the bot's after TP1/TP2, and leftover orders and positions are cancelled or closed when the bot cancels or closes the signal. Subscribers only auto-trade signals they received (credits and VIP still apply).
- **Real accounts** need the user to type `REAL` once to confirm. Demo accounts are strongly recommended.
- Who may use it: by default **only you** (each connected account costs money at MetaApi). In 🤖 the admin button «👑 مشترکین» switches off → VIP only → everyone. At most `AutoTradeMaxAccounts` subscriber accounts.
- **Setup:** create a MetaApi account (metaapi.cloud) and make an API token. Then in Telegram: «🤖 ترید خودکار» → «🔑 توکن MetaApi» → paste it. The bot checks it, deletes your message and saves it in `data/metaapi-token.txt` (gitignored). Or put it in `appsettings.Local.json`: `"GoldSignal": { "MetaApiToken": "…" }` (optional `MetaApiClientUrl` and `MetaApiRegion`, default `new-york`). Without a token, auto trade is off.
- ⚠️ **Cost:** MetaApi bills each connected (deployed) account. Check their pricing before you let subscribers connect. «Disconnect» undeploys and removes the account.
- ⚠️ **Legal:** trading other people's accounts can count as managing money or giving investment advice in many countries, and needs a license. Prop firms (FTMO and others) may forbid copy trading or third-party trading tools. Users take every risk, and the bot only copies its own signals.

## Step 18–22 features (fair credits, win-back, BTC shadow, VIP mornings, auto-trade results)
- **Untriggered signals are free (18):** if a limit signal expires or is cancelled before its entry fills, everyone who paid one signal for it gets it back, with a note in the update message. VIP users pay nothing anyway. Switch: 👑 → «🔁 برگشت سیگنال باز‌نشده» (`/sales refund on|off`).
- **Win-back (20):** 3 days after a user's signals run out, they get one message with what the bot did since then (signals, wins, losses, total R). It is only sent when the total is positive. Switch: «📊 پیام برگشت مشتری» (`/sales winback on|off`). VIP-ending reminders were already there.
- **VIP morning summary (21):** weekdays from 08:00 bot time, VIP members get the gold price, H4/H1 trend, today's big USD news, the open signal and the last 7 days' result. Switch: «☀️ خلاصهٔ صبح VIP» (`/sales daily on|off`).
- **BTC shadow market (19):** `ShadowSymbols` (default `["BTC/USD"]`, about 96 more Twelve Data requests a day; `[]` turns it off) runs the same SMC strategy on BTC. Signals are followed and saved in `data/shadow-markets.json` but **never sent**. 📊 → «🌑 BTC و بازار سایه‌ای» shows the live results and a backtest on the last 1500 candles. If BTC proves itself, move it to `ExtraSymbols`. The engine only trades on weekdays in the London/New York sessions, also for BTC.
- **Auto-trade results (22):** 🤖 → «📊 نتیجهٔ معامله‌ها» shows each auto-traded signal's money result (profit + swap + commission from MT5's closed deals, 30 days), the total, balance and equity.

## Step 23 features (prop-firm rules mode)
- New button **«🏦 پراپ فرم / Prop firm»** for subscribers. The admin opens it from 🤖 → «🏦 قوانین پراپ». Pick FTMO, FundedNext or The5ers (5% daily / 10% max loss), or send your own limits (e.g. `4 8`). «🔄 New challenge» starts the count again, and «⛔ Turn off» switches it off.
- **Risk is capped:** at most a quarter of the daily limit per trade and never more than 1%. The personal lot size in every signal uses this lower risk.
- **Skip warnings:** before each signal the bot adds the user's losses today and since the challenge started, plus every open signal (it could still lose) and the new one. If that would pass **80%** of the daily or max limit, the signal comes with "⛔ skip this one". For manual traders the losses are estimated from the signals they received (result R × risk %). The day resets at midnight Central European time, like FTMO.
- **Auto trade:** uses the real account. It takes the balance when prop mode is first used, and the balance at the start of each prop day (read right after midnight in Europe). A trade that could break a limit is not opened, and the user gets a message why.
- Firms change their rules, so each user should check their own challenge. The bot keeps a 20% safety margin.

## Step 24–26 features (MT5 alerts, BTC live, subscriber page)
- **MT5 disconnect alerts (24):** while the market is open, the bot checks every auto-trade account each run. If an account is not connected to its broker for 30 minutes, the owner gets one message saying what to do (changed password → disconnect and connect again; check open positions in MT5). When it is back they get another message. An account MetaApi has undeployed is deployed again.
- **Turn BTC live (25):** 📊 → «🌑 BTC و بازار سایه‌ای» now has a «🚀 BTC/USD → زنده» button. From the next check, BTC signals are sent to you and to subscribers like gold (one open signal per market; the risk rules count all markets together). «🌑 → سایه» turns it back. Saved in `data/bot-settings.json`. BTC lot = 1 coin. Auto trade uses the BTC symbol set in 🤖 → «₿ BTC» (default `BTCUSD`).
- **Private subscriber page (26):** each user gets a secret link `/me/{key}` in «👤 حساب من / My account». The page shows their access, every signal they received with its result, a results chart, their prop status and their auto trades. No password: the 32-character random key is the access check. It only appears when the bot is reachable from the internet: set `"PublicUrl": "https://your-address"` in `appsettings.Local.json` (a server, or a tunnel such as Cloudflare Tunnel to port 5190). Without `PublicUrl` no link is shown.

## Step 27 features (going online)
- **Two ways, both in `docs/DEPLOY.md`:** a free Cloudflare quick tunnel from this PC (`scripts/start-tunnel.ps1`: prints the address and sets `PublicUrl` by itself), or a 24/7 Linux server with one command (`scripts/deploy-server.ps1 -Server IP -Setup -Domain your.domain -CopySettings -CopyData`). The server gets a self-contained build (no .NET needed), a `goldsignal` service, https through Caddy and a firewall (`scripts/server-setup.sh`).
- **Safe by default:** without `WebPassword`, the admin page only opens on this computer; visitors from the internet (directly, or through a tunnel or proxy) get "locked". The status page, the EA feed and subscriber pages stay public. After 10 wrong passwords in 15 minutes, that address must wait.
- The bot understands proxy headers (Caddy, Cloudflare), so login cookies are https-only online. `PublicUrl` is read live, so a new tunnel address works without a restart.

## Step 28 features (monthly invite race)
- «🎁 دعوت دوستان / Invite friends» now also shows **this month's invite race**: the top 5 (names masked, e.g. `Ah***`; "you" for yourself) and your own place.
- Ranked by invited friends who made their **first purchase** this month, then by friends who joined. Only buyers count for prizes, so fake accounts win nothing.
- On the 1st of each month, places 1–3 get **10 / 5 / 3 free signals** automatically and a congratulations message; you get the result list. The first month after this update is not paid backwards.
- 👑 → «🏆 جدول دعوت این ماه» (full names), «🏆 روشن / خاموش», «✏️ جایزه‌ها» (e.g. `10 5 3`; `/sales prizes …`).

## Step 29–30 features (backups to Telegram, user activity)
- **Nightly backup to Telegram (29):** the daily backup (database, subscribers, settings, auto-trade accounts, shadow markets) is zipped and sent to your own chat once a day, so it survives a dead PC or server. Secrets are never in it: no `appsettings.Local.json`, no MetaApi token. 📊 → «💾 پشتیبان همین حالا» sends one right away. Off: `"BackupToTelegram": false`. To restore: stop the bot, put the files into `data/`, start it.
- **User activity (30):** 👑 → «📈 فعالیت و در خطر رفتن»: users, active in 7/30 days, paying, VIP, auto trade, gone, and **paying users who may leave** (VIP ends within 7 days, VIP ended and not renewed, signals used up, not seen for 14 days), each with a «🎁 +2» gift button. The full table is the web page `/admin/users` (behind the web password).

## Step 31–35 features (crypto auto-check, strategy check, win-back discount, best signal, daily close)
- **Automatic USDT check (31):** when the network is TRC20 and a user sends a 64-character TX hash, the bot looks it up on the public Tron blockchain (TronGrid, no key needed): right wallet, real USDT contract, enough money, not older than the order. Correct → the package is active at once and you get a "🤖💲 auto-approved" note. Not found after ~6 minutes, wrong wallet, too little, or TronGrid down → it goes to you with the reason and the usual ✅/❌ buttons. A TX hash can be used only once. 👑 → «🤖 چک کریپتو» turns it off (`/sales autocrypto off`).
- **Monthly strategy check (32):** on the first run of each month (and from 📊 → «🔬 چک ماهانهٔ استراتژی»), the strategy is backtested with minimum scores 60–80 and checked walk-forward: each month uses the score that was best in the 6 months before it, on data it had not seen. A change is only suggested when that beat the current score out of sample and the new score is at least 2R better in the last 6 months. Then one button «✅ امتیاز X را بگذار» switches it (saved in `data/bot-settings.json`; the reply shows how to switch back). Nothing changes by itself.
- **Win-back discount (33):** users about to leave (paying users from the activity list, or trial users whose free signals ran out 3+ days ago) get a personal **20 % discount for 48 hours** on all packages, at most once per 30 days, sent between 10:00 and 21:00. The shop shows the lower Stars/USDT prices; the discount is used up by one purchase. You get a list of who received it. 👑 → «🎁 تخفیف خودکار ۲۰٪» / «🎁 تخفیف خاموش», `/sales discount 25`, `/sales discounthours 72`.
- **Best signal of the week (34):** every Friday with the weekly report, the public channel gets the week's best winning signal as a chart picture with entry, stop, TP reached and result, plus the bot link. Only real, finished wins; nothing is posted in a week without one. 👑 → «🏆 بهترین هفته در کانال».
- **Tagesabschluss for subscribers (35):** on weekdays at the daily report hour, every user with access gets the day's close: each signal sent or finished today with its result (✅ +2R, ❌ −1R, ⏳ open, ⚪ not filled), the day's total in R, signals still open from before, and the big USD news of the next trading day. Each user can turn it off with «🔕» under the message (and on again). 👑 → «🌙 جمع‌بندی شب» turns it off for everyone.

## Step 36–40 features (backup prices, proof, support, weak setups, mini app)
- **Backup price source (36):** when Twelve Data fails, prices come from Yahoo Finance (public data, no key): gold from the COMEX gold future GC=F, BTC from BTC-USD. While both work, the bot learns the price difference to XAU/USD every 6 hours (saved in `data/backup-price-offset.txt`) and adds it, so levels stay right. After a failure Twelve Data is skipped for 5 minutes, then tried again. You get one message when it switches to the backup and one when it is back. Backtests always use Twelve Data. Silver has no backup.
- **Proof of honest results (37):** every channel signal ends with a fingerprint (`🔏 …`, the first 16 characters of a SHA-256 of `id|symbol|side|entry|stop|tp1|tp2|tp3|time`). When the trade is over, the channel result post shows that exact text. The public page `/track` lists every real signal (IDs without gaps, wins and losses) with its fingerprint and a «بررسی» button that recomputes it in the visitor's browser. Levels of open signals stay hidden there (they belong to members).
- **Support inbox (38):** users have a «💬 پشتیبانی / Support» button. Their message reaches you with «↩️ جواب» and «✅ بستن»; your next message is sent to them (your own Telegram account is never shown), and they can answer with «💬 Reply». 👑 → «💬 پیام‌های پشتیبانی» lists open tickets. At most 6 messages an hour per user, 2000 characters each. Saved in `data/support.json` (also in the backup).
- **Weak setups (39):** 📊 → «🧹 ستاپ‌های ضعیف» shows the last 12 months of backtest results per session (Asia, London, New York, late; UTC hours) and weekday. A group with at least 15 trades and −3R or worse is marked ⚠️ with a «⛔ بستن» button; blocked groups (⛔) send no signals until you tap «✅ باز کردن». Buys or sells as a whole are never suggested. The monthly strategy check also sends this when something is weak. Nothing is blocked by itself.
- **Telegram mini app (40):** with an https `PublicUrl`, «👤 حساب من / My account» also shows «📱 باز کردن», which opens the subscriber's own page inside Telegram (`/app`). Telegram signs who the user is and the server checks that signature with the bot token, so no key or password is needed.

## Step 41–45 features (next signal, strategy, one crypto, settings)
- **⏰ Next signal? (41):** a new subscriber button. It says honestly that nobody knows the exact time, then shows: market open or when it opens, the next check, the current or next main hours (London / New York), a news pause, and for gold (and the live crypto) the trends on H4/H1/M15 and what is still missing for a buy and a sell (e.g. "waiting for a fresh break of structure"). An open signal on a market is shown instead.
- **📘 Our strategy (42):** in ⚙️ Settings: the rules in plain words (trend, sweep, break of structure, entry in the FVG/order block, minimum score, main hours, news pause, three targets, limit expiry), always with the numbers that are set right now.
- **One crypto market (43):** 📊 → «🪙 سیگنال کریپتو»: BTC or ETH or off — never two at once (the old «🚀 live» button follows the same rule). Same strategy and hours as gold; 1 lot = 1 coin; a crypto signal costs one signal credit like gold (free for VIP).
- **⚙️ Settings for subscribers (44):** the keyboard has «⚙️ تنظیمات / Settings» (language moved there): crypto signals on/off, evening report on/off, VIP morning summary on/off, offers and discounts on/off, «📘 Our strategy», «⏰ Next signal». Users with crypto off do not get (or pay for) crypto signals.
- **⚙️ Strategy settings (45):** 📊 → «⚙️ تنظیمات استراتژی»: minimum score (±5), main hours only, 4-hour trend required, sweep required, news pause before/after, limit expiry, TP1 in R, largest stop in ATR — each one tap, used from the next check, saved in `data/bot-settings.json`, with the appsettings value shown next to a changed one and «↩️ همه به حالت اصلی».

## Step 46–51 features (news protection, sales report, price alerts, alive ping, renew, Telegram group)
- **News protection for auto trades (46):** about 15 minutes before big USD news, every auto-trade position that is at least ¼ of the signal's risk in profit gets its stop moved to its entry (never loosened), and the owner gets a 🛡 message. On by default; 🤖 → «🛡 محافظت قبل از خبر» turns it off per account.
- **Weekly sales report (47):** every Monday from 09:00 (bot time), and 👑 → «📊 گزارش فروش هفته»: Stars and USDT (≈ $), payments, first-time buyers and renewals, new users and how many bought, best package, sales after the win-back discount, invited first buyers, users at risk — each compared with the week before.
- **Price alerts (48):** ⚙️ → «🔔 هشدار قیمت»: up to 3 gold price alerts per user; the bot sends one message when a 15-minute candle reaches the price (prices more than 20 % away are refused as typos; alerts expire after 30 days). Clearly marked "not a signal".
- **Alive ping (49):** set `"HealthPingUrl": "https://hc-ping.com/…"` (a free check from healthchecks.io: period 15 min, grace 30 min). The bot opens it after every run; if the PC is off or the bot crashed, healthchecks.io tells you. Empty = off.
- **One-tap renew (50):** the "VIP ends in 3 days" and "VIP ended" messages have «👑 تمدید … — ⭐» (straight to the Stars invoice of the shortest VIP package) and «💎 همهٔ بسته‌ها».
- **Telegram members group and community chat (51):** add the bot to your private group as an admin (invite + ban rights); it asks you once «✅ بله، گروه اعضا». Members get a personal one-time link (1 person, 1 hour) from ⚙️ → «👥 گروه اعضا». Who may join: VIP only (default) or everyone with signals left; when that ends the bot removes them (kick, not a permanent ban) and tells them. The group also gets every signal, chart and update (switchable). A public community chat link (`https://t.me/…`) can be shown to everyone in ⚙️. 👑 → «👥 گروه تلگرام».

## Step 52–65 features (time zones, lessons, journal, AI assistant, inline menu…)

- **52 Own time zone** — ⚙️ → «🕐 Time zone» (Kabul, Tehran, Germany, Dubai, Istanbul, London, New York, UTC). Every time a member sees (signals, news, evening report, VIP morning, discounts) uses their zone; the evening report and morning summary come at *their* evening and morning.
- **53 Seven short lessons** — one a day after joining, 10:00–20:00 in the member's zone (risk, SL/TP, partial closes, limit orders, news, losses, journal). Stop button under each; admin: `/sales lessons off`.
- **54 Personal journal** — «✅ I took it / ❌ Skipped» under every signal; ⚙️ or 🏠 → «📒 My trades» shows the member's own result in R and dollars.
- **55 Sound only for what matters** — signals, TP/SL updates and price alerts ring; reports, lessons, offers, reminders and broadcasts arrive silently.
- **56 Messages to one group** — 👑 → 📢 all / 👑 VIP / 🎟 trial (never paid) / 💳 buyers / 😴 inactive 14 days.
- **57 Free VIP week for invited friends** — `/sales invitevip 7` (0 = off).
- **58 Monthly results picture** — on the 1st (from 10:00) last month's equity curve and numbers go to the public channel; `/sales monthly off`.
- **59 Close-half advice** — at TP1/TP2 the update says exactly how many of the member's own lots to close and keep.
- **60 Daily loss stop** — after 2 losses in the member's day: "stop for today", no more signals that day (nothing taken from the balance). Members can turn it off in ⚙️.
- **61 SMC vs London breakout** — 📊 → «🧪 SMC در برابر لندن»: month by month, live and backtest.
- **62 Admin dashboard** — `http://localhost:5190/admin` (behind the web password once online).
- **63 Watchdog** — `scripts\start-bot.ps1` restarts the bot after a crash *and* when it hangs (no answer for 5 minutes); log in `logs\watchdog.log`. `scripts\install-autostart.ps1` starts it with Windows.
- **64 Inline menu with Back** — the keyboard has only «🏠 Menu» and «💎 Buy»; everything opens as inline buttons in the same message with «🔙 Main menu» / «🔙 Back».
- **65 🧠 AI assistant (Claude)** — its own place in the menu, separate from signals. Members chat with it about gold and trading (it sees the live price, trend, open signals and news); 3 questions a day, 20 for VIP (`/sales aifree 3`, `/sales aivip 20`). About 30 minutes before every high-impact USD news, Claude (with web search) analyses the market and the news and explains what could happen; members get a silent note with a «📰 Read» button (`/sales ainews off`). Put your key in `appsettings.Local.json` as `"AnthropicApiKey"` (from console.anthropic.com); without a key the AI stays hidden. Model: Claude Opus 5.5 — each question costs roughly 1–3 cents, each news analysis a few cents plus web search.

## Step 66–75 features (crypto USDT sizing, AI extras, leaderboard, gifts, CSV)

- **66** BTCUSDT signals show your USDT risk and position size instead of lots; partial-close advice in USDT.
- **67** «🧠 Why this signal? (AI)» button under every signal (only when the Anthropic key is set).
- **68** AI weekly outlook: every Sunday from 18:00 (bot time) it goes quietly to VIP members; also in 🧠 → «🗓 AI weekly outlook».
- **69** In the AI chat, send a chart screenshot (with or without a question): the AI comments on it.
- **70** «🏆 Weekly leaderboard» in 📒 My trades: members ranked by the R of trades they marked «✅ I took it» (names partly hidden).
- **71** Reminders: when a trade is 70% of the way to TP1 (get ready to move SL to breakeven) and to TP3 (trail the stop). Not sent to members who skipped it.
- **72** Channel posts of closed signals end with a 30-day win-rate badge (from 5 decided trades).
- **73** 💎 Buy → «🎁 Buy as a gift»: after paying with Stars the buyer gets a one-time link (`?start=gift_CODE`, 90 days) for a friend; the buyer is told when it is used.
- **74** Dashboard links: `/admin/users.csv` and `/admin/payments.csv` (open in Excel).
- **75** Support tickets have «🧠 پیش‌نویس AI»: the AI writes a reply draft, «✅ همین را بفرست» sends it.

## Step 77–83 features (quiet hours, more settings, copy button, ratings, weekly report)

- **77** ⚙️ → «🌙 Quiet hours» (22–07, 23–08, 00–08, 21–06 in the user's own time): every message, even signals, arrives without sound.
- **78** ⚙️ switch for the close-to-TP reminders.
- **79** ⚙️ switch for the chart picture sent with new signals.
- **80** «📋 Copy entry / SL / TP» button under each signal copies one line like `XAUUSD SELL LIMIT 2650.5 SL 2660 TP1 2640 TP2 2630 TP3 2615.25`.
- **81** When a signal closes, members who took it can tap 👍 / 👎; the dashboard shows the 30-day result.
- **82** Dashboard card: AI requests and tokens today.
- **83** Sunday from 19:00 (user's time): «📅 Your week» with the user's own marked trades, result and place on the leaderboard (switch in ⚙️).

## Step 84–89 features (personal signal filters, AI review, share a win)

- **84–86** ⚙️ → «🎯 Signal filter»: only strong signals (score ≥80 / ≥85), no new signals in the hour around big USD news, and a daily maximum (1/2/3). Filtered signals are not sent and cost nothing.
- **87** 📒 My trades → «🧠 AI review of my trades»: coach-style tips from the user's own journal (counts as one AI question).
- **88** `AiDailyCap` (default 400) in appsettings: the whole bot stops asking the AI after that many requests a day, to protect the Anthropic bill.
- **89** A signal that closed in profit gets «📤 Share your win with friends»: a Telegram share message with the user's own invite link.

## Step 90–94 features (market panel, news calendar, lot buttons, admin digest, AI quick questions)

- **90** Main menu → «📊 Market now»: price and today's change, high/low/range, open sessions (Asia, London, New York, overlap), open signals, next big news.
- **91** Main menu → «📅 News calendar»: USD news for the next 7 days in the user's own time, with forecast and previous.
- **92** «📦 My lot size» now has buttons for the account size ($100–$50,000) and the risk (0.5/1/2%); typing still works.
- **93** The admin's daily report also has new users, active users, VIP, sales, gifts, pending crypto, open support, AI use and 👍/👎.
- **94** The 🧠 AI panel has one-tap questions (gold today, what is SMC, risk per trade, this week's news).

## Step 95–100 features (broadcast buy button, loyalty, history periods, FAQ, what's new, pause)

- **95** Admin broadcasts get a «💎 Buy signals» button for members without VIP.
- **96** 30 / 100 / 365 days with the bot: a thank-you and 1 free signal (VIP: 1 extra day). Only within 3 days of the date, so old members are not all thanked at once. `Loyalty` in the sales settings turns it off.
- **97** «📜 History» has 7 days / 30 days / All buttons.
- **98** «❓ Help» → «❓ Common questions»: one-tap answers (TP1–TP3, limit orders, payment, lot size…).
- **99** «❓ Help» → «🆕 What's new».
- **100** Admin 📊 → «⏸ توقف / ادامهٔ سیگنال‌ها»: no new signals until turned on again (open ones are still followed; you are told once a day when a setup was skipped).

## Step 101–104 features (near-entry note, direction and order filters, alert button)

- **101** Limit signals: when price comes within a quarter of the stop distance from the entry (and the signal is over 20 minutes old), members get «price is close to the entry — place your limit order now». Once per signal; not for members who skipped it or turned TP reminders off.
- **102** ⚙️ → «🎯 Signal filter»: buy only / sell only / both.
- **103** Same panel: market orders only / limit orders only / any.
- **104** «📊 Market now» has a «🔔 Price alert» button.

## Step 105–110 features (signal feedback, monthly report, reset, London-open note)

- **105** Dashboard «آخرین سیگنال‌ها» shows for each signal how many members took / skipped it and its 👍 / 👎.
- **106** On the 1st of each month (from 10:00, user's time) members get «🗓 Your month» with last month's own results (same switch as the weekly report).
- **107** 📒 My trades shows how much of the user's signals are marked.
- **108** ⚙️ → «♻️ Reset to default settings» (asks first; language, time zone, lots, alerts and journal stay).
- **109** `/admin/signals.csv`: every real signal with levels, result, took/skipped and 👍/👎 (link in the dashboard).
- **110** ⚙️ switch «🇬🇧 London-open note»: 15 minutes before 07:00 UTC on weekdays (off by default).

## Step 111–115 features (streaks and «📊 My breakdown»)

- **111** «📒 My trades» shows the current win or loss streak and the best win streak (taken trades only; breakeven is ignored). A loss streak gets a calm "keep your risk the same" line.
- **112** New button «📊 My breakdown» next to the leaderboard: results by session (Asia, London, London + New York, New York) by when the signal was sent.
- **113** The same panel splits results by buy / sell and by market / limit orders.
- **114** Average time in a trade, and the best and weakest weekday.
- **115** Results for strong (85+) and other signals; if the weaker ones lost and the strong ones won, it suggests the «🎯 Signal filter» (with a button to it).

## Step 116 (flaky internet)

- **116** Telegram calls (sending, editing, button answers and polling) are tried up to 3 more times when the connection could not even be opened (SSL reset, connect timeout). Errors after the request may have reached Telegram are not repeated, so no double messages.

## Step 117–120 features (open signals, connection report, months, what's new)

- **117** «📌 Open signals» in the main menu and the market panel: each open signal the member received with entry, SL, TP1, and where price is now (R so far and distance to the next TP, or distance to a limit entry). The admin sees all.
- **118** The daily admin report shows how often the Telegram connection dropped and was retried, and warns if calls failed even after 3 retries.
- **119** «📊 My breakdown» adds results for the last three months.
- **120** «🆕 What's new» lists open signals, my breakdown and streaks.

## Step 121–125 features (monthly goal, your size in open signals, expiry)

- **121** ⚙️ «🎯 Monthly goal»: tap to cycle off → +5R → +10R → +20R. «📒 My trades» shows the month so far with a bar, e.g. `+6R of +10R ▰▰▰▰▰▰▱▱▱▱ 60%`. Reset settings turns it off.
- **122** The monthly report shows how far the member got toward the goal.
- **123** «📌 Open signals» shows the member's own lot size and money at risk for limit signals still waiting (when a lot size is set).
- **124** Waiting limit signals show how long until they are cancelled if not filled.
- **125** «🆕 What's new» mentions the monthly goal.

## Step 126–130 features (goal note, mark earlier signals, 30-day board)

- **126** When a member's taken trades reach their monthly goal, they get one «🎯🎉 You reached this month's goal» note (once per month, silent).
- **127** «📝 Mark earlier signals» under «📒 My trades»: the newest 6 received signals not marked yet, each with ✅ / ❌ buttons, and «🔄 Show the next ones».
- **128** The leaderboard has a switch between the last 7 days and the last 30 days.
- **129** The daily admin report shows how many members set a monthly goal and how many reached it.
- **130** «🆕 What's new» mentions these.

## Step 131–136 features (pay only on TP, BTC safety, update note)

- **131** A signal paid from a member's balance counts only when it reaches TP1. If it fills but ends at SL, breakeven or is cancelled before TP1, the signal is given back and the member is told in the update message. New signals say so under them. Admin switch: `/sales paytp on|off` (on by default). The old rule (limit never filled → given back) stays.
- **132** BTC signals use half the member's usual risk for the shown size (`MemberTools.CryptoRiskFactor`).
- **133** Every BTC signal has a note that Bitcoin is new in the bot.
- **134** BTC safety switch: after 5+ closed BTC signals with -4R or worse (last 10), BTC goes back to test mode by itself and the admin gets a message.
- **135** «📊 Real results» shows gold and BTC results apart.
- **136** After an update, every member gets one silent «🆕 The bot was updated» note (change `MemberTools.UpdateVersion` and the texts for the next update).

## Step 137–141 features (given-back count, time in trade, gold vs BTC)

- **137** «👤 My account» shows how many signals were given back (no TP1, or the limit never filled).
- **138** The daily admin report shows how many signals were given back in the last 24 hours.
- **139** When a filled signal closes, the update says how long the trade took (`⏱ Time in trade: 3h 20m`).
- **140** «📊 My breakdown» splits results by market (gold / Bitcoin) once the member has BTC trades.
- **141** A new update note (version `2026-12-04b`) tells members about these.

## Step 142–146 features (bad internet, /net, update note retries, market opens)

- **142** When prices cannot be loaded (internet down), member messages still run: reports, goal notes, update notes.
- **143** Admin «🌐 چک اینترنت ربات» (`/net`) in «More»: checks Telegram, TwelveData, Yahoo, the news calendar and GitHub right now and says what is blocked.
- **144** The update note is tracked per member (`LastUpdateNote`) and sent again next run to anyone it did not reach.
- **145** «📊 Market now» at the weekend says when gold opens again in the member's time, and that Bitcoin trades 24/7.
- **146** The update note mentions this.

## Step 147–150 features (no lost members or signals on bad internet)

- **147** A member is marked «gone» only when Telegram says they blocked the bot or the chat no longer exists (403 / chat not found), not when the internet drops. Before, a dropped connection while sending a signal, lesson, broadcast or discount stopped all future signals to that member.
- **148** A signal that could not be sent because of the connection is tried again after 20 s and 60 s. If it never arrives, the member's signal is given back.
- **149** The admin gets a message when a signal could not reach some members.
- **150** Update note `2026-12-05` tells members about it.

## Step 151–154 features (nothing lost when Telegram drops)

- **151** A TP/SL/cancel update that could not be sent because of the connection is tried again after 20 s, then from the outbox.
- **152** After Telegram was unreachable for 5+ minutes, the admin gets «📶 Telegram was not reachable from … to …» with how long, once the connection is back.
- **153** «🌐 چک اینترنت ربات» also shows retries and failures since the bot started, and the last outage.
- **154** An outbox (memory only) keeps lost updates and price alerts and sends them on every run of the bot (about every 15 minutes) for up to 2 hours. A price alert that could not be sent is no longer lost.
