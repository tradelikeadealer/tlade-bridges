//+------------------------------------------------------------------+
//| TLADe Terminal 1.0.0 — the TLADe terminal on a MetaTrader 5      |
//| chart of a US 500 or US 100 CFD: the GEX column (TOT / NET), the |
//| GEX levels, the Analysis column with Hold / Break, the H1 lines. |
//|                                                                    |
//| MetaTrader 5 lets an indicator neither go on the internet nor     |
//| read JSON: TLADe_Terminal_MT5.dll (MQL5\Libraries) downloads the  |
//| levels with your API key, runs the terminal's calculations on     |
//| this chart's candles and draws the picture; this indicator hands  |
//| it the candles and the chart's geometry and shows the picture.    |
//| Needs "Allow DLL imports" in the indicator's Common tab.          |
//|                                                                    |
//| The levels are published on the futures (ES / NQ); a CFD on the   |
//| cash index trades about one spread below: the DLL moves the       |
//| candles up for the calculations and draws everything back on      |
//| this chart's scale. Fine offset adds what is left.                 |
//+------------------------------------------------------------------+
#property copyright   "TLADe — tradelikeadealer.com"
#property version     "1.00"
#property description "TLADe Terminal 1.0.0: the TLADe terminal on your US 500 / US 100 chart: GEX column TOT/NET, GEX levels, Analysis column with Hold/Break, H1 lines."
#property indicator_chart_window
#property indicator_buffers 0
#property indicator_plots   0

#import "TLADe_Terminal_MT5.dll"
long TLT_Create();
void TLT_Destroy(long h);
void TLT_Settings(long h, int &values[], int n);
void TLT_Scale(long h, int future, double fineOffset);
void TLT_Source(long h, string ticker, string apiKey, string payloadOverride);
void TLT_Clock(long h, long serverOffsetSec);
int  TLT_Bars(long h, const datetime &time[], const double &open[], const double &high[], const double &low[],
              const double &close[], const long &volume[], int n, int from);
int  TLT_Poll(long h);
int  TLT_Info(long h, ushort &out[], int cap);
int  TLT_Render(long h, uint &pixels[], int w, int hgt, double priceTop, double priceBottom, double xLast, double step, int firstVisible);
#import

enum TLADeIndex { INDEX_AUTO = 0, INDEX_SPX = 1, INDEX_NDX = 2 };
enum TLADeScale { SCALE_AUTO = 0, SCALE_CASH = 1, SCALE_FUTURES = 2 };
enum TLADeView  { TotalGex = 0, NetGex = 1 };
enum TLADeRange { ExpectedMove = 0, Pct3 = 1, Pct5 = 2, Pct8 = 3, Pct10 = 4 };

input group "TLADe connection"
input string     ApiKey          = "";            // API key (from TLADe Terminal)
input string     PayloadOverride = "";            // Payload override: a v3 payload file, or the JSON itself
input TLADeIndex Index           = INDEX_AUTO;    // Index: from the symbol, or SPX / NDX
input TLADeScale Scale           = SCALE_AUTO;    // The CFD follows: auto, the cash index, or the future
input double     FineOffset      = 0.0;           // Fine offset, in points of this CFD
input group "TLADe view"
input TLADeView  View            = TotalGex;      // View: TOT GEX (call / put) or NET GEX
input int        GexColumnWidth  = 140;           // GEX column width
input int        AnalysisColumnWidth = 190;       // Analysis column width
input bool       ShowLevelLines  = true;          // Level lines
input bool       ShowWorldlines  = true;          // H1 displacement lines
input bool       ShowBreakouts   = false;         // Breakouts H1 / H4 / D
input bool       ShowFvg         = false;         // FVG boxes
input bool       ShowSessionAvwap = false;        // Session AVWAP
input bool       ShowSessionBoxes = false;        // Session boxes
input bool       ShowPaLevels    = false;         // PDH / PDL / PWH / PWL
input group "TLADe levels"
input int        LevelCount      = 6;             // Levels: 2, 4, 6, 10, 16, 20 or 30
input TLADeRange LevelRange      = ExpectedMove;  // Range: the expected-move arena, or a percent of the price
input bool       ShowZeroGamma   = true;          // Zero Gamma
input bool       ShowMaxPain     = true;          // Max Pain
input bool       ShowDeltaFlip   = true;          // Delta Flip
input bool       ShowVolBands    = true;          // Vol Bands
input bool       ShowEm          = true;          // Expected Move
input bool       ShowCallWalls   = true;          // Call Walls
input bool       ShowPutWalls    = true;          // Put Walls
input bool       ShowCharmMagnet = true;          // Charm Magnet
input bool       ShowDayRange    = true;          // Day High / Low

const string PIC = "TLADeTerminal.pic";
const string RES = "::TLADeTerminal";

long   g_h = 0;
int    g_total = 0;
uint   g_px[];
string g_info = "";

bool Has(string text, const string what) { StringToUpper(text); return StringFind(text, what) >= 0; }

// The bridge's TLADe Levels rules (bridge/bridges/mt5/TLADe Levels.mq5): the index from the symbol's name and
// description, the scale from its name, path and description.
string IndexOfSymbol()
{
   if(Index == INDEX_SPX) return "SPX";
   if(Index == INDEX_NDX) return "NDX";
   string s = _Symbol + " " + SymbolInfoString(_Symbol, SYMBOL_DESCRIPTION);
   if(Has(s, "500") || Has(s, "SPX") || Has(s, "S&P")) return "SPX";
   if(Has(s, "100") || Has(s, "NAS") || Has(s, "NDX") || Has(s, "TEC")) return "NDX";
   return "";
}

bool FollowsFuture()
{
   if(Scale == SCALE_FUTURES) return true;
   if(Scale == SCALE_CASH) return false;
   string s = _Symbol + " " + SymbolInfoString(_Symbol, SYMBOL_PATH) + " " + SymbolInfoString(_Symbol, SYMBOL_DESCRIPTION);
   if(Has(s, "CASH")) return false;
   return Has(s, "FUT") || Has(_Symbol, "FT");
}

void LogInfo()
{
   ushort buf[];
   ArrayResize(buf, 512);
   int n = TLT_Info(g_h, buf, 512);
   string s = ShortArrayToString(buf, 0, n);
   if(s != g_info) { g_info = s; Print("TLADe Terminal: ", s); }
}

void Render()
{
   if(g_h == 0) return;
   int w = (int)ChartGetInteger(0, CHART_WIDTH_IN_PIXELS);
   int h = (int)ChartGetInteger(0, CHART_HEIGHT_IN_PIXELS, 0);
   if(w < 10 || h < 10 || g_total < 1) return;
   double top = ChartGetDouble(0, CHART_PRICE_MAX, 0), bottom = ChartGetDouble(0, CHART_PRICE_MIN, 0);
   int xLast = 0, yLast = 0;
   if(!ChartTimePriceToXY(0, 0, iTime(_Symbol, _Period, 0), top, xLast, yLast)) return;
   double step = (double)(1 << (int)ChartGetInteger(0, CHART_SCALE));
   int firstVisible = g_total - 1 - (int)ChartGetInteger(0, CHART_FIRST_VISIBLE_BAR);
   if(ArraySize(g_px) != w * h) ArrayResize(g_px, w * h);
   if(TLT_Render(g_h, g_px, w, h, top, bottom, (double)xLast, step, firstVisible) == 0) return;
   if(!ResourceCreate(RES, g_px, w, h, 0, 0, w, COLOR_FORMAT_ARGB_NORMALIZE)) { Print("TLADe Terminal: no picture, error ", GetLastError()); return; }
   if(ObjectFind(0, PIC) < 0)
   {
      ObjectCreate(0, PIC, OBJ_BITMAP_LABEL, 0, 0, 0);
      ObjectSetInteger(0, PIC, OBJPROP_CORNER, CORNER_LEFT_UPPER);
      ObjectSetInteger(0, PIC, OBJPROP_XDISTANCE, 0);
      ObjectSetInteger(0, PIC, OBJPROP_YDISTANCE, 0);
      ObjectSetInteger(0, PIC, OBJPROP_BACK, false);
      ObjectSetInteger(0, PIC, OBJPROP_SELECTABLE, false);
      ObjectSetInteger(0, PIC, OBJPROP_HIDDEN, true);
      ObjectSetString(0, PIC, OBJPROP_BMPFILE, RES);
   }
   ChartRedraw(0);
}

int OnInit()
{
   if(!MQLInfoInteger(MQL_DLLS_ALLOWED))
   {
      Print("TLADe Terminal: tick \"Allow DLL imports\" in the indicator's Common tab: the DLL downloads and draws the levels");
      return INIT_FAILED;
   }
   g_h = TLT_Create();
   if(g_h == 0) { Print("TLADe Terminal: the DLL could not start"); return INIT_FAILED; }
   int set[] = { (int)View, GexColumnWidth, AnalysisColumnWidth, ShowLevelLines, ShowWorldlines, ShowBreakouts, ShowFvg,
                 ShowSessionAvwap, ShowSessionBoxes, ShowPaLevels, LevelCount, (int)LevelRange, ShowZeroGamma, ShowMaxPain,
                 ShowDeltaFlip, ShowVolBands, ShowEm, ShowCallWalls, ShowPutWalls, ShowCharmMagnet, ShowDayRange };
   TLT_Settings(g_h, set, ArraySize(set));
   TLT_Clock(g_h, (long)(TimeTradeServer() - TimeGMT()));
   TLT_Scale(g_h, FollowsFuture() ? 1 : 0, FineOffset);
   TLT_Source(g_h, IndexOfSymbol(), ApiKey, PayloadOverride);
   EventSetTimer(1);
   return INIT_SUCCEEDED;
}

void OnDeinit(const int reason)
{
   EventKillTimer();
   ObjectDelete(0, PIC);
   ResourceFree(RES);
   if(g_h != 0) { TLT_Destroy(g_h); g_h = 0; }
   ChartRedraw(0);
}

int OnCalculate(const int rates_total, const int prev_calculated, const datetime &time[], const double &open[],
                const double &high[], const double &low[], const double &close[], const long &tick_volume[],
                const long &volume[], const int &spread[])
{
   if(g_h == 0) return 0;
   g_total = rates_total;
   int from = prev_calculated <= 0 ? 0 : prev_calculated - 1;
   if(TLT_Bars(g_h, time, open, high, low, close, tick_volume, rates_total, from) != 0) { Render(); LogInfo(); }
   return rates_total;
}

void OnTimer()
{
   if(g_h == 0) return;
   TLT_Clock(g_h, (long)(TimeTradeServer() - TimeGMT()));
   if(TLT_Poll(g_h) != 0) { Render(); LogInfo(); }
}

void OnChartEvent(const int id, const long &lparam, const double &dparam, const string &sparam)
{
   if(id == CHARTEVENT_CHART_CHANGE) Render();
}
