# GoldSignalCopier (MetaTrader 5 EA)

Copies GoldSignal signals into MT5: entry, stop loss, and three positions (50% / 30% / 20%) with TP1 / TP2 / TP3.
It moves the stop like the bot says (to entry after TP1, to TP1 after TP2), cancels limit orders the bot cancels,
and closes what is left when the bot closes the signal.

**Safety first**
- It refuses REAL accounts unless you set `AllowLiveAccount = true`. Run it on a demo account for weeks first.
- It never copies signals made from demo (made-up) prices unless `AllowDemoSignals = true`.
- It never opens the same signal twice, skips market signals older than `MaxAgeMinutes`, and skips late entries when price moved more than `MaxSlipR` from the entry or is past the stop.
- Signals are not financial advice. An EA can lose money fast; check every trade it makes at first.

## Set up
1. In `src/GoldSignal.Web/appsettings.Local.json` add a long random key: `"GoldSignal": { "EaKey": "..." }`, then restart the bot.
2. Copy `GoldSignalCopier.mq5` to MT5: File → Open Data Folder → `MQL5/Experts/`. Open it in MetaEditor and press Compile (F7).
3. MT5: Tools → Options → Expert Advisors → tick **Allow WebRequest for listed URL** and add `http://127.0.0.1:5190` (or your server's address).
4. Drag the EA onto any chart, turn on Algo Trading, and set:
   - `ApiUrl` — `http://127.0.0.1:5190/api/ea/signals` when MT5 runs on the same PC as the bot
   - `ApiKey` — the same EaKey
   - `RiskPercent` — risk per signal (start with 0.25–0.5)
   - `GoldSymbol` / `SilverSymbol` — your broker's names (e.g. `XAUUSD.r`, `GOLD`)
5. Watch the Experts tab for its messages.

If the risk is too small to split into 3 parts, it opens one position with TP2.
The bot's gold prices already include your `/offset`, so levels match your broker's chart.
