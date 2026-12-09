//+------------------------------------------------------------------+
//| GoldSignalCopier.mq5                                             |
//| Copies GoldSignal signals into MetaTrader 5.                     |
//|                                                                  |
//| SAFETY: runs on DEMO accounts only unless AllowLiveAccount=true. |
//| Signals are not financial advice. Test on demo for weeks first.  |
//+------------------------------------------------------------------+
#property copyright "GoldSignal"
#property version   "1.00"
#property description "Copies GoldSignal signals (entry, stop, 3 take-profits) with your own risk %. Demo accounts only by default."

#include <Trade\Trade.mqh>

//--- inputs
input string ApiUrl           = "http://127.0.0.1:5190/api/ea/signals"; // Feed URL (also add the site in Tools > Options > Expert Advisors > Allow WebRequest)
input string ApiKey           = "";          // The EaKey from appsettings.Local.json
input double RiskPercent      = 0.5;         // Risk per signal in % of equity
input double MaxMinLotRiskPercent = 1.0;     // Small account: still open the smallest lot if it risks at most this % (0 = skip)
input string GoldSymbol       = "XAUUSD";    // Your broker's gold symbol (e.g. XAUUSD, XAUUSD.r, GOLD)
input string SilverSymbol     = "XAGUSD";    // Your broker's silver symbol
input bool   AllowLiveAccount = false;       // Must be true to trade a REAL account (think twice)
input bool   AllowDemoSignals = false;       // Copy signals made from made-up demo prices (testing only)
input int    PollSeconds      = 20;          // How often to read the feed
input int    MaxAgeMinutes    = 20;          // Do not open a market signal older than this
input double MaxSlipR         = 0.3;         // Do not enter late if price moved more than this many R from entry
input long   MagicNumber      = 270915;      // Identifies this EA's trades

CTrade trade;

//+------------------------------------------------------------------+
int OnInit()
  {
   if(AccountInfoInteger(ACCOUNT_TRADE_MODE) == ACCOUNT_TRADE_MODE_REAL && !AllowLiveAccount)
     {
      Alert("GoldSignalCopier: this is a REAL account. The EA only trades demo accounts unless AllowLiveAccount=true.");
      return INIT_FAILED;
     }
   if(StringLen(ApiKey) < 8)
     {
      Alert("GoldSignalCopier: set ApiKey (the EaKey from appsettings.Local.json).");
      return INIT_FAILED;
     }
   if(RiskPercent <= 0 || RiskPercent > 5)
     {
      Alert("GoldSignalCopier: RiskPercent must be between 0 and 5.");
      return INIT_FAILED;
     }
   trade.SetExpertMagicNumber(MagicNumber);
   trade.SetDeviationInPoints(50);
   EventSetTimer(MathMax(5, PollSeconds));
   Print("GoldSignalCopier started. Account mode: ",
         AccountInfoInteger(ACCOUNT_TRADE_MODE) == ACCOUNT_TRADE_MODE_REAL ? "REAL" : "DEMO", ", risk ", RiskPercent, "%");
   return INIT_SUCCEEDED;
  }

void OnDeinit(const int reason) { EventKillTimer(); }

//+------------------------------------------------------------------+
void OnTimer()
  {
   string text;
   if(!Fetch(text))
      return;
   string lines[];
   int n = StringSplit(text, '\n', lines);
   if(n < 1 || StringFind(lines[0], "#GoldSignal EA feed v1") != 0)
     {
      Print("GoldSignalCopier: unexpected feed (check ApiUrl)");
      return;
     }
   for(int i = 1; i < n; i++)
     {
      string line = lines[i];
      StringTrimRight(line);
      StringTrimLeft(line);
      if(StringLen(line) > 0)
         Handle(line);
     }
  }

//+------------------------------------------------------------------+
bool Fetch(string &text)
  {
   char body[], result[];
   string headers = "X-EA-Key: " + ApiKey + "\r\n", resultHeaders;
   ResetLastError();
   int code = WebRequest("GET", ApiUrl, headers, 10000, body, result, resultHeaders);
   if(code == -1)
     {
      Print("GoldSignalCopier: WebRequest failed (error ", GetLastError(),
            "). Add the URL in Tools > Options > Expert Advisors > Allow WebRequest for listed URL.");
      return false;
     }
   if(code != 200)
     {
      Print("GoldSignalCopier: feed answered HTTP ", code, code == 401 ? " (wrong ApiKey, or EaKey not set)" : "");
      return false;
     }
   text = CharArrayToString(result, 0, WHOLE_ARRAY, CP_UTF8);
   return true;
  }

//+------------------------------------------------------------------+
//| id;symbol;side;type;entry;stop;tp1;tp2;tp3;status;tpHit;currentStop;createdUnix;expiresUnix;demo
void Handle(const string line)
  {
   string f[];
   if(StringSplit(line, ';', f) < 15)
      return;
   long   id       = StringToInteger(f[0]);
   string market   = f[1];
   bool   buy      = f[2] == "BUY";
   bool   isLimit  = f[3] == "LIMIT";
   double entry    = StringToDouble(f[4]);
   double stop     = StringToDouble(f[5]);
   double tp[3];
   tp[0] = StringToDouble(f[6]);
   tp[1] = StringToDouble(f[7]);
   tp[2] = StringToDouble(f[8]);
   string status   = f[9];
   double curStop  = StringToDouble(f[11]);
   datetime created = (datetime)StringToInteger(f[12]);
   bool   demo     = f[14] == "1";
   if(demo && !AllowDemoSignals)
      return;

   string sym = StringFind(market, "XAG") == 0 ? SilverSymbol : GoldSymbol;
   if(!SymbolSelect(sym, true))
     {
      Print("GoldSignalCopier: symbol ", sym, " not found. Set GoldSymbol/SilverSymbol to your broker's names.");
      return;
     }

   if(status == "CLOSED")    { CloseAll(id); return; }
   if(status == "EXPIRED" || status == "CANCELLED") { DeleteOrders(id); return; }

   // PENDING or ACTIVE
   MoveStops(id, buy, curStop);
   if(Handled(id))
      return;
   Open(id, sym, buy, isLimit, status == "ACTIVE", entry, stop, tp, created);
  }

//+------------------------------------------------------------------+
string Tag(long id, int part) { return "GS#" + IntegerToString(id) + "/" + IntegerToString(part); }
string Key(long id) { return "GS_" + IntegerToString(AccountInfoInteger(ACCOUNT_LOGIN)) + "_" + IntegerToString(id); }
bool   Handled(long id) { return GlobalVariableCheck(Key(id)); }
void   MarkHandled(long id) { GlobalVariableSet(Key(id), (double)TimeCurrent()); }
bool   IsOurs(long magic, const string comment, long id) { return magic == MagicNumber && StringFind(comment, "GS#" + IntegerToString(id) + "/") == 0; }

//+------------------------------------------------------------------+
//| Volume for RiskPercent of equity, split 50/30/20 for TP1/TP2/TP3. |
//| Too small to split: one position with TP2.                        |
//+------------------------------------------------------------------+
int Volumes(const string sym, double entry, double stop, double &vol[], int &tpIndex[])
  {
   double tickSize  = SymbolInfoDouble(sym, SYMBOL_TRADE_TICK_SIZE);
   double tickValue = SymbolInfoDouble(sym, SYMBOL_TRADE_TICK_VALUE_LOSS);
   if(tickValue <= 0)
      tickValue = SymbolInfoDouble(sym, SYMBOL_TRADE_TICK_VALUE);
   double vMin  = SymbolInfoDouble(sym, SYMBOL_VOLUME_MIN);
   double vMax  = SymbolInfoDouble(sym, SYMBOL_VOLUME_MAX);
   double vStep = SymbolInfoDouble(sym, SYMBOL_VOLUME_STEP);
   double dist  = MathAbs(entry - stop);
   if(tickSize <= 0 || tickValue <= 0 || dist <= 0 || vStep <= 0)
      return 0;
   double lossPerLot = dist / tickSize * tickValue;
   double riskMoney  = AccountInfoDouble(ACCOUNT_EQUITY) * RiskPercent / 100.0;
   double total      = MathMin(riskMoney / lossPerLot, vMax);

   double share[3] = {0.5, 0.3, 0.2};
   bool split = true;
   for(int i = 0; i < 3; i++)
      if(MathFloor(total * share[i] / vStep) * vStep < vMin)
         split = false;
   if(split)
     {
      ArrayResize(vol, 3);
      ArrayResize(tpIndex, 3);
      for(int i = 0; i < 3; i++)
        {
         vol[i] = NormalizeDouble(MathFloor(total * share[i] / vStep) * vStep, 8);
         tpIndex[i] = i;
        }
      return 3;
     }
   double one = MathFloor(total / vStep) * vStep;
   if(one < vMin)
     {
      // Small account: the smallest lot risks more than RiskPercent. Open it anyway if it stays under MaxMinLotRiskPercent.
      double equity  = AccountInfoDouble(ACCOUNT_EQUITY);
      double minRisk = equity > 0 ? lossPerLot * vMin / equity * 100.0 : 999;
      if(MaxMinLotRiskPercent <= 0 || minRisk > MaxMinLotRiskPercent)
        {
         Print("GoldSignalCopier: ", RiskPercent, "% risk is below the minimum lot for ", sym,
               " (smallest lot risks ", DoubleToString(minRisk, 2), "%); signal skipped.");
         return 0;
        }
      Print("GoldSignalCopier: opening the smallest lot ", DoubleToString(vMin, 2), " for ", sym,
            ", it risks ", DoubleToString(minRisk, 2), "% (more than ", RiskPercent, "%).");
      one = vMin;
     }
   ArrayResize(vol, 1);
   ArrayResize(tpIndex, 1);
   vol[0] = NormalizeDouble(one, 8);
   tpIndex[0] = 1; // TP2
   return 1;
  }

//+------------------------------------------------------------------+
void Open(long id, const string sym, bool buy, bool isLimit, bool active, double entry, double stop,
          const double &tp[], datetime created)
  {
   int digits = (int)SymbolInfoInteger(sym, SYMBOL_DIGITS);
   double ask = SymbolInfoDouble(sym, SYMBOL_ASK);
   double bid = SymbolInfoDouble(sym, SYMBOL_BID);
   double risk = MathAbs(entry - stop);
   double vol[];
   int tpIndex[];
   int parts = Volumes(sym, entry, stop, vol, tpIndex);
   if(parts == 0)
     {
      MarkHandled(id);
      return;
     }

   bool pendingOrder = isLimit && !active;
   if(pendingOrder)
     {
      // A buy limit must be below the price (sell limit above); if price is already through the entry, wait:
      // the bot marks it ACTIVE on its next check and the late-entry rules below decide.
      if((buy && ask <= entry) || (!buy && bid >= entry))
         return;
     }
   else
     {
      double now = buy ? ask : bid;
      // The feed's times are UTC. A limit that filled later has an old creation time, so only the price check applies to it.
      bool tooOld = !isLimit && TimeGMT() - created > MaxAgeMinutes * 60;
      bool tooFar = risk > 0 && MathAbs(now - entry) / risk > MaxSlipR;
      bool pastStop = buy ? now <= stop : now >= stop;
      if(tooOld || tooFar || pastStop)
        {
         Print("GoldSignalCopier: #", id, " skipped (", tooOld ? "too old" : pastStop ? "price past stop" : "price moved too far", ").");
         MarkHandled(id);
         return;
        }
     }

   int placed = 0;
   for(int i = 0; i < parts; i++)
     {
      double sl = NormalizeDouble(stop, digits);
      double t  = NormalizeDouble(tp[tpIndex[i]], digits);
      string c  = Tag(id, i + 1);
      bool ok;
      if(pendingOrder)
         ok = buy ? trade.BuyLimit(vol[i], NormalizeDouble(entry, digits), sym, sl, t, ORDER_TIME_GTC, 0, c)
                  : trade.SellLimit(vol[i], NormalizeDouble(entry, digits), sym, sl, t, ORDER_TIME_GTC, 0, c);
      else
         ok = buy ? trade.Buy(vol[i], sym, 0, sl, t, c) : trade.Sell(vol[i], sym, 0, sl, t, c);
      if(ok && (trade.ResultRetcode() == TRADE_RETCODE_DONE || trade.ResultRetcode() == TRADE_RETCODE_PLACED))
         placed++;
      else
         Print("GoldSignalCopier: #", id, " part ", i + 1, " failed: ", trade.ResultRetcode(), " ", trade.ResultRetcodeDescription());
     }
   Print("GoldSignalCopier: #", id, " ", buy ? "BUY " : "SELL ", sym, " ", pendingOrder ? "limit " : "market ", placed, "/", parts, " parts placed.");
   MarkHandled(id); // never place the same signal twice, even if a part failed
  }

//+------------------------------------------------------------------+
//| The bot moves the stop to entry after TP1 and to TP1 after TP2.   |
//+------------------------------------------------------------------+
void MoveStops(long id, bool buy, double curStop)
  {
   if(curStop <= 0)
      return;
   for(int i = PositionsTotal() - 1; i >= 0; i--)
     {
      ulong ticket = PositionGetTicket(i);
      if(ticket == 0 || !IsOurs(PositionGetInteger(POSITION_MAGIC), PositionGetString(POSITION_COMMENT), id))
         continue;
      string sym = PositionGetString(POSITION_SYMBOL);
      double point = SymbolInfoDouble(sym, SYMBOL_POINT);
      double sl = PositionGetDouble(POSITION_SL);
      double target = NormalizeDouble(curStop, (int)SymbolInfoInteger(sym, SYMBOL_DIGITS));
      bool better = buy ? (sl == 0 || target > sl + point) : (sl == 0 || target < sl - point);
      if(better && !trade.PositionModify(ticket, target, PositionGetDouble(POSITION_TP)))
         Print("GoldSignalCopier: could not move the stop of #", id, ": ", trade.ResultRetcodeDescription());
     }
  }

void CloseAll(long id)
  {
   DeleteOrders(id);
   for(int i = PositionsTotal() - 1; i >= 0; i--)
     {
      ulong ticket = PositionGetTicket(i);
      if(ticket != 0 && IsOurs(PositionGetInteger(POSITION_MAGIC), PositionGetString(POSITION_COMMENT), id))
         if(!trade.PositionClose(ticket))
            Print("GoldSignalCopier: could not close #", id, ": ", trade.ResultRetcodeDescription());
     }
  }

void DeleteOrders(long id)
  {
   for(int i = OrdersTotal() - 1; i >= 0; i--)
     {
      ulong ticket = OrderGetTicket(i);
      if(ticket != 0 && IsOurs(OrderGetInteger(ORDER_MAGIC), OrderGetString(ORDER_COMMENT), id))
         if(!trade.OrderDelete(ticket))
            Print("GoldSignalCopier: could not delete the order of #", id, ": ", trade.ResultRetcodeDescription());
     }
  }
//+------------------------------------------------------------------+
