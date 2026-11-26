//+------------------------------------------------------------------+
//| TLADe Levels — the TLADe GEX levels on a US 500 / US 100 CFD     |
//| (prototype, 26/11/2026).                                          |
//| It draws what TLADe publishes and nothing else: the levels come   |
//| from the TLADe Feed service, in futures scale (ES / NQ), and are  |
//| moved to the CFD's own scale:                                     |
//|   CFD on the cash index (most of them): level - the ES-SPX /      |
//|   NQ-NDX spread published with the levels;                        |
//|   CFD on the future: level as it is.                              |
//| Fine offset adds what is left (on IG, 26/11/2026: about 1 point   |
//| on US 500, 2 on US Tech 100).                                     |
//|                                                                    |
//| The look is the terminal's (terminal/components/LWChart.tsx):      |
//| Call Wall pink, Put Wall cyan, Zero Gamma white, Max Pain red,     |
//| Delta Flip amber, EM violet, Vol Bands grey, Charm orange; tags   |
//| in the level's colour on the left, the mass ("305.4M wall /       |
//| magnet") in a column right after the last candle, on the row of   |
//| its price, the price in the level's colour by the scale, the      |
//| GEX profile behind the candles, the dark chart with the Boreal     |
//| candles. The chart's own colours are given back when it goes.      |
//+------------------------------------------------------------------+
#property indicator_chart_window
#property indicator_plots 0
#property copyright "TLADe — tradelikeadealer.com"
#property version   "1.31"

#include <Canvas\Canvas.mqh>

enum TLADeIndex { INDEX_AUTO = 0, INDEX_SPX = 1, INDEX_NDX = 2 };
enum TLADeScale { SCALE_AUTO = 0, SCALE_CASH = 1, SCALE_FUTURES = 2 };

input TLADeIndex Index        = INDEX_AUTO;        // Index: from the symbol, or SPX / NDX
input TLADeScale Scale        = SCALE_AUTO;        // The CFD follows: auto, the cash index, or the future
input double     FineOffset   = 0.0;               // Fine offset, in points of this CFD
input int        Walls        = 10;                // GEX walls: the heaviest, half above and half below the price
input bool       TLADeLook    = true;              // The terminal's dark chart and candles (yours come back when removed)
input bool       MakeRoom     = true;              // Free room after the last candle (chart shift)
input bool       ShowProfile  = true;              // GEX profile: one bar per strike, behind the candles
input int        ProfileWidth = 16;                // Longest profile bar, in percent of the chart's width
input bool       Highlight    = true;              // Profile bars of the walls drawn in full colour, the others dimmed (HL ON)
input bool       ShowMass     = true;              // The mass on each wall: "305.4M wall" / "465.9M magnet"
input color      CallColor    = C'244,114,182';    // Call Wall
input color      PutColor     = C'34,211,238';     // Put Wall
input color      ZgColor      = clrWhite;          // Zero Gamma
input color      MaxPainColor = C'239,68,68';      // Max Pain
input color      DfColor      = C'245,158,11';     // Delta Flip
input color      EmColor      = C'139,92,246';     // Expected Move
input color      VolColor     = C'148,163,184';    // Vol Bands
input color      CharmColor   = C'249,115,22';     // Charm Magnet
input color      SpotColor    = C'251,191,36';     // Spot

const string PFX = "TLADe_";
const color  INK = C'10,14,23';    // the terminal's background, also the text inside the tags
string   g_ticker = "";
double   g_stamp = -1;
double   g_offset = 0;

struct Level { double price; string code; double mass; double net; bool magnet; string strike; };
// What the canvas draws for a line: its tag (left), its mass (on the line, walls only) and its price (by the scale).
struct Mark  { double price; color clr; string tag; string mass; string word; };
struct Bar   { double price; double score; int sign; string strike; };
Mark     g_marks[];
Bar      g_bars[];
string   g_loaded = " ";      // the strikes of the walls drawn, for Highlight
CCanvas  g_back, g_front;     // behind the candles: the profile; in front: tags, masses, prices, spot
bool     g_backOk = false, g_frontOk = false;
const string BACK = "TLADeProfile", FRONT = "TLADeTags";
uint     g_lastPaint = 0;

//--- the chart's own look, kept to give it back
const ENUM_CHART_PROPERTY_INTEGER LOOK[] = { CHART_COLOR_BACKGROUND, CHART_COLOR_FOREGROUND, CHART_COLOR_GRID, CHART_COLOR_CHART_UP,
   CHART_COLOR_CHART_DOWN, CHART_COLOR_CANDLE_BULL, CHART_COLOR_CANDLE_BEAR, CHART_COLOR_CHART_LINE, CHART_COLOR_BID, CHART_SHIFT };
long     g_had[];
double   g_hadShiftSize = -1;

void TakeChart()
{
   ArrayResize(g_had, ArraySize(LOOK));
   for(int i = 0; i < ArraySize(LOOK); i++) g_had[i] = ChartGetInteger(0, LOOK[i]);
   g_hadShiftSize = ChartGetDouble(0, CHART_SHIFT_SIZE);
   if(TLADeLook)
   {
      ChartSetInteger(0, CHART_COLOR_BACKGROUND, INK);
      ChartSetInteger(0, CHART_COLOR_FOREGROUND, C'139,148,158');
      ChartSetInteger(0, CHART_COLOR_GRID, C'24,29,39');
      ChartSetInteger(0, CHART_COLOR_CHART_UP, PutColor);      // Boreal: bull cyan, bear pink
      ChartSetInteger(0, CHART_COLOR_CANDLE_BULL, PutColor);
      ChartSetInteger(0, CHART_COLOR_CHART_DOWN, CallColor);
      ChartSetInteger(0, CHART_COLOR_CANDLE_BEAR, CallColor);
      ChartSetInteger(0, CHART_COLOR_CHART_LINE, PutColor);
      ChartSetInteger(0, CHART_COLOR_BID, C'71,85,105');
   }
   if(MakeRoom)
   {
      ChartSetInteger(0, CHART_SHIFT, true);
      if(ChartGetDouble(0, CHART_SHIFT_SIZE) < 22) ChartSetDouble(0, CHART_SHIFT_SIZE, 22);
   }
}

void GiveChartBack()
{
   if(ArraySize(g_had) != ArraySize(LOOK)) return;
   for(int i = 0; i < ArraySize(LOOK); i++) ChartSetInteger(0, LOOK[i], g_had[i]);
   if(g_hadShiftSize > 0) ChartSetDouble(0, CHART_SHIFT_SIZE, g_hadShiftSize);
}

string ReadCommon(const string fn)
{
   if(!FileIsExist(fn, FILE_COMMON)) return "";
   int h = FileOpen(fn, FILE_READ | FILE_TXT | FILE_ANSI | FILE_COMMON);
   if(h == INVALID_HANDLE) return "";
   string s = FileReadString(h);
   FileClose(h);
   return s;
}

bool Has(string text, const string what) { StringToUpper(text); return StringFind(text, what) >= 0; }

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

void Info(const string text)
{
   string n = PFX + "info";
   if(ObjectFind(0, n) < 0) ObjectCreate(0, n, OBJ_LABEL, 0, 0, 0);
   ObjectSetInteger(0, n, OBJPROP_CORNER, CORNER_LEFT_LOWER);
   ObjectSetInteger(0, n, OBJPROP_ANCHOR, ANCHOR_LEFT_LOWER);
   ObjectSetInteger(0, n, OBJPROP_XDISTANCE, 8);
   ObjectSetInteger(0, n, OBJPROP_YDISTANCE, 8);
   ObjectSetInteger(0, n, OBJPROP_COLOR, C'100,116,139');
   ObjectSetString(0, n, OBJPROP_FONT, "Consolas");
   ObjectSetInteger(0, n, OBJPROP_FONTSIZE, 8);
   ObjectSetInteger(0, n, OBJPROP_SELECTABLE, false);
   ObjectSetInteger(0, n, OBJPROP_HIDDEN, true);
   ObjectSetString(0, n, OBJPROP_TEXT, text);
}

string Mass(const double m) { return m >= 1000 ? DoubleToString(m / 1000, 2) + "B" : DoubleToString(m, 1) + "M"; }

// A line, and its mark for the canvas. A wall on the same price as a system level joins its tag, as the terminal does
// ("MP · CW 2", "VH · CW 7"), and keeps the system level's colour.
void Line(const string id, const double price, const color c, const int width, const ENUM_LINE_STYLE style,
          const string tag, const string mass, const string word, const string tip)
{
   for(int i = 0; i < ArraySize(g_marks); i++)
      if(MathAbs(g_marks[i].price - price) < _Point * 0.5 && mass != "")
      {
         g_marks[i].tag += " · " + tag; g_marks[i].mass = mass; g_marks[i].word = word;
         ObjectSetString(0, PFX + "L" + DoubleToString(price, _Digits), OBJPROP_TOOLTIP, tip);
         return;
      }
   string n = PFX + "L" + DoubleToString(price, _Digits);
   ObjectCreate(0, n, OBJ_HLINE, 0, 0, price);
   ObjectSetInteger(0, n, OBJPROP_COLOR, c);
   ObjectSetInteger(0, n, OBJPROP_WIDTH, width);
   ObjectSetInteger(0, n, OBJPROP_STYLE, style);
   ObjectSetInteger(0, n, OBJPROP_BACK, true);
   ObjectSetInteger(0, n, OBJPROP_SELECTABLE, false);
   ObjectSetInteger(0, n, OBJPROP_HIDDEN, true);
   ObjectSetString(0, n, OBJPROP_TOOLTIP, tip);
   int k = ArraySize(g_marks);
   ArrayResize(g_marks, k + 1);
   g_marks[k].price = price; g_marks[k].clr = c; g_marks[k].tag = tag; g_marks[k].mass = mass; g_marks[k].word = word;
}

void DrawWall(const Level &w, const string code, const string rank, const string futName)
{
   g_loaded += w.strike + " ";
   string kind = code == "CW" ? "Call Wall" : "Put Wall";
   string tip = kind + (rank == "" ? "" : " " + rank) + (w.magnet ? " · magnet (calls and puts balanced)" : "") + " · " + Mass(w.mass) + " of GEX"
                + (w.net > 0 ? ", net " + Mass(w.net) : "") + " · " + w.strike + " " + futName;
   Line("W" + w.strike, w.price, code == "CW" ? CallColor : PutColor, rank == "1" || rank == "2" ? 2 : 1, STYLE_SOLID,
        code + (rank == "" ? "" : " " + rank), Mass(w.mass), w.magnet ? "magnet" : "wall", tip);
}

//--- the canvases
bool Canvas(CCanvas &cv, bool &ok, const string name, const bool behind, const int w, const int h)
{
   if(!ok)
   {
      ok = cv.CreateBitmapLabel(0, 0, name, 0, 0, w, h, COLOR_FORMAT_ARGB_NORMALIZE);
      if(!ok) { Print("TLADe Levels: no canvas, error ", GetLastError()); return false; }
      ObjectSetInteger(0, name, OBJPROP_BACK, behind);
      ObjectSetInteger(0, name, OBJPROP_SELECTABLE, false);
      ObjectSetInteger(0, name, OBJPROP_HIDDEN, true);
   }
   else if(cv.Width() != w || cv.Height() != h) cv.Resize(w, h);
   cv.Erase(0x00000000);
   return true;
}

int YOf(const double price) { int x, y; ChartTimePriceToXY(0, 0, iTime(_Symbol, _Period, 0), price, x, y); return y; }

// A tag: a box in the level's colour, the text in the background's ink. Returns its width.
int Tag(CCanvas &cv, const int x, const int y, const string text, const color c, const bool right)
{
   int tw = cv.TextWidth(text), bw = tw + 10;
   int x1 = right ? x - bw : x, x2 = right ? x : x + bw;
   cv.FillRectangle(x1, y - 7, x2, y + 7, ColorToARGB(c, 240));
   cv.TextOut(x1 + 5, y, text, ColorToARGB(c == ZgColor || c == VolColor ? INK : INK, 255), TA_LEFT | TA_VCENTER);
   return bw;
}

void Paint()
{
   int w = (int)ChartGetInteger(0, CHART_WIDTH_IN_PIXELS), h = (int)ChartGetInteger(0, CHART_HEIGHT_IN_PIXELS, 0);
   if(w < 40 || h < 40) return;
   g_lastPaint = GetTickCount();
   const int TAGW = 92;   // the tag column on the left; the profile starts after it, as the terminal's column after its scale
   int maxLen = (int)(w * MathMax(4, MathMin(50, ProfileWidth)) / 100.0);

   // Behind: the profile.
   if(ShowProfile && Canvas(g_back, g_backOk, BACK, true, w, h))
   {
      int n = ArraySize(g_bars), ys[];
      ArrayResize(ys, n);
      for(int i = 0; i < n; i++) ys[i] = YOf(g_bars[i].price);
      for(int i = 0; i < n; i++)
      {
         if(ys[i] < -20 || ys[i] > h + 20) continue;
         int gap = 1000;
         for(int j = 0; j < n; j++) if(j != i && MathAbs(ys[j] - ys[i]) < gap) gap = MathAbs(ys[j] - ys[i]);
         int half = (int)MathMax(1, MathMin(7, gap * 0.42));
         int len = (int)MathMax(2, maxLen * MathAbs(g_bars[i].score) / 10.0);
         bool on = !Highlight || StringFind(g_loaded, " " + g_bars[i].strike + " ") >= 0;
         g_back.FillRectangle(TAGW, ys[i] - half, TAGW + len, ys[i] + half,
                              ColorToARGB(g_bars[i].sign >= 0 ? CallColor : PutColor, (uchar)(on ? 190 : 70)));
      }
      g_back.Update();
   }

   // In front: tags, masses, prices, spot. Tags that would touch move apart, top to bottom, as the terminal stacks them.
   if(!Canvas(g_front, g_frontOk, FRONT, false, w, h)) return;
   g_front.FontSet("Consolas", -85, FW_BOLD);
   int n = ArraySize(g_marks), ys[], order[];
   ArrayResize(ys, n); ArrayResize(order, n);
   for(int i = 0; i < n; i++) { ys[i] = YOf(g_marks[i].price); order[i] = i; }
   for(int i = 0; i < n; i++) for(int j = i + 1; j < n; j++) if(ys[order[j]] < ys[order[i]]) { int t = order[i]; order[i] = order[j]; order[j] = t; }
   // The masses: a column right after the last candle, never over the candles (26/11/2026). Each one on the row of its
   // price box, so two close walls never write over each other. If the free room is too narrow and the chart stands on
   // the last candle, the room grows (up to MT5's 50%); scrolled back, the column leans on the prices, on a plate.
   double bid = SymbolInfoDouble(_Symbol, SYMBOL_BID);
   int lastX = 0, lastY = 0;
   ChartTimePriceToXY(0, 0, iTime(_Symbol, _Period, 0), bid, lastX, lastY);
   int step = 1 << (int)MathMin(5, ChartGetInteger(0, CHART_SCALE));   // pixels from one bar to the next
   int blockW = 0, boxW = g_front.TextWidth("SPOT " + DoubleToString(bid, _Digits)) + 10;
   for(int i = 0; i < n; i++)
   {
      g_front.FontSet("Consolas", -85, FW_BOLD);
      boxW = MathMax(boxW, g_front.TextWidth(DoubleToString(g_marks[i].price, _Digits)) + 10);
      if(!ShowMass || g_marks[i].mass == "") continue;
      g_front.FontSet("Consolas", -95, FW_HEAVY);
      int mw = g_front.TextWidth(g_marks[i].mass);
      g_front.FontSet("Consolas", -80, FW_BOLD);
      blockW = MathMax(blockW, mw + 4 + g_front.TextWidth(g_marks[i].word));
   }
   g_front.FontSet("Consolas", -85, FW_BOLD);
   int colX = lastX + step / 2 + 10, prices = w - 2 - boxW - 8;
   bool onLast = lastX > 0 && lastX < w;
   if(blockW > 0 && colX + blockW > prices)
   {
      if(MakeRoom && onLast)
      {
         double need = MathMin(50, 100.0 * (w - lastX + (colX + blockW - prices) + 6) / w);
         if(need > ChartGetDouble(0, CHART_SHIFT_SIZE) + 0.5) ChartSetDouble(0, CHART_SHIFT_SIZE, need);   // repaints with the room
      }
      colX = prices - blockW;
   }
   uint plate = ColorToARGB((color)ChartGetInteger(0, CHART_COLOR_BACKGROUND), 225);

   int lastL = -1000, lastR = -1000;
   for(int k = 0; k < n; k++)
   {
      int i = order[k], y = ys[i];
      if(y < -10 || y > h + 10) continue;
      int yl = MathMax(y, lastL + 15), yr = MathMax(y, lastR + 15);
      lastL = yl; lastR = yr;
      Tag(g_front, 2, yl, g_marks[i].tag, g_marks[i].clr, false);
      Tag(g_front, w - 2, yr, DoubleToString(g_marks[i].price, _Digits), g_marks[i].clr, true);
      if(ShowMass && g_marks[i].mass != "")
      {
         g_front.FillRectangle(colX - 3, yr - 7, colX + blockW + 3, yr + 7, plate);   // the line does not cross the text
         g_front.FontSet("Consolas", -95, FW_HEAVY);
         g_front.TextOut(colX, yr, g_marks[i].mass, ColorToARGB(clrWhite, 235), TA_LEFT | TA_VCENTER);
         int mw = g_front.TextWidth(g_marks[i].mass);
         g_front.FontSet("Consolas", -80, FW_BOLD);
         g_front.TextOut(colX + mw + 4, yr, g_marks[i].word, ColorToARGB(g_marks[i].clr, 235), TA_LEFT | TA_VCENTER);
         g_front.FontSet("Consolas", -85, FW_BOLD);
      }
   }
   int ys2 = YOf(bid);
   if(ys2 > 0 && ys2 < h) Tag(g_front, w - 2, ys2, "SPOT " + DoubleToString(bid, _Digits), SpotColor, true);
   g_front.Update();
}

void Draw()
{
   ObjectsDeleteAll(0, PFX);
   ArrayResize(g_marks, 0);
   ArrayResize(g_bars, 0);
   g_loaded = " ";
   if(g_ticker == "") { Info("TLADe: this symbol is not a US 500 or US 100 CFD. Pick the index in the settings."); Paint(); return; }
   string body = ReadCommon("TLADe\\feed_" + g_ticker + ".txt");
   if(body == "") { Info("TLADe: no levels yet. Start the TLADe Feed service (Navigator > Services)."); Paint(); return; }

   string parts[];
   double spread = EMPTY_VALUE;
   string levels = "", profile = "";
   int np = StringSplit(body, '|', parts);
   for(int i = 0; i < np; i++)
   {
      string p = parts[i];
      if(StringSubstr(p, 0, 2) == "S:") spread = StringToDouble(StringSubstr(p, 2));
      else if(StringSubstr(p, 0, 2) == "L:") levels = StringSubstr(p, 2);
      else if(StringSubstr(p, 0, 2) == "P:") profile = StringSubstr(p, 2);
   }
   if(spread == EMPTY_VALUE) { Info("TLADe: the levels came without their spread: nothing drawn."); Paint(); return; }

   bool future = FollowsFuture();
   g_offset = (future ? 0.0 : -spread) + FineOffset;

   // The rows of P:: "T:date,session,hh:mm", "B:magnet strikes,0,0", "N:strike:netM ...,CW1,PW1", then the profile.
   string session = "", magnets = " ", nets = " ", cw1 = "", pw1 = "";
   bool hasNet = false;
   string rows[];
   int nr = StringSplit(profile, ';', rows);
   for(int i = 0; i < nr; i++)
   {
      string f[];
      int nf = StringSplit(rows[i], ',', f);
      string head = StringSubstr(rows[i], 0, 2);
      if(head == "T:") { session = StringSubstr(rows[i], 2); StringReplace(session, ",", " "); continue; }
      if(head == "B:") { if(nf > 0) magnets = " " + StringSubstr(f[0], 2) + " "; continue; }
      if(head == "N:") { if(nf == 3) { nets = " " + StringSubstr(f[0], 2) + " "; cw1 = f[1]; pw1 = f[2]; hasNet = true; } continue; }
      if(nf != 3) continue;
      ushort c0 = StringGetCharacter(f[0], 0);
      if(c0 < '0' || c0 > '9') continue;
      int k = ArraySize(g_bars);
      ArrayResize(g_bars, k + 1);
      g_bars[k].strike = f[0]; g_bars[k].price = StringToDouble(f[0]) + g_offset;
      g_bars[k].score = StringToDouble(f[1]); g_bars[k].sign = (int)StringToInteger(f[2]);
   }

   Level walls[];
   int nw = 0;
   string items[];
   int ni = StringSplit(levels, ';', items);
   double price = SymbolInfoDouble(_Symbol, SYMBOL_BID);
   string futName = g_ticker == "SPX" ? "ES" : "NQ";
   for(int i = 0; i < ni; i++)
   {
      string f[];
      if(StringSplit(items[i], ',', f) < 5) continue;
      double fut = StringToDouble(f[0]);
      string code = f[1];
      double at = NormalizeDouble(fut + g_offset, _Digits);
      string tip = f[2] + " · " + DoubleToString(fut, 0) + " " + futName;
      if(code == "CW" || code == "PW")
      {
         ArrayResize(walls, nw + 1);
         walls[nw].price = at; walls[nw].code = code; walls[nw].mass = StringToDouble(f[4]); walls[nw].strike = f[0];
         walls[nw].magnet = StringFind(magnets, " " + f[0] + " ") >= 0;
         int at2 = StringFind(nets, " " + f[0] + ":");
         walls[nw].net = at2 < 0 ? 0 : StringToDouble(StringSubstr(nets, at2 + StringLen(f[0]) + 2));
         nw++;
         continue;
      }
      if(code == "ZG")       Line("ZG", at, ZgColor, 2, STYLE_SOLID, "ZG", "", "", "Zero Gamma · " + DoubleToString(fut, 0) + " " + futName);
      else if(code == "MP")  Line("MP", at, MaxPainColor, 2, STYLE_SOLID, "MP", "", "", tip);
      else if(code == "DF")  Line("DF", at, DfColor, 2, STYLE_SOLID, "DF", "", "", tip);
      else if(code == "EH")  Line("EH", at, EmColor, 1, STYLE_SOLID, "EM H", "", "", tip);
      else if(code == "EL")  Line("EL", at, EmColor, 1, STYLE_SOLID, "EM L", "", "", tip);
      else if(code == "EHR") Line("EHR", at, EmColor, 2, STYLE_SOLID, "EM H RTH", "", "", tip);
      else if(code == "ELR") Line("ELR", at, EmColor, 2, STYLE_SOLID, "EM L RTH", "", "", tip);
      else if(code == "VH")  Line("VH", at, VolColor, 1, STYLE_DOT, "VH", "", "", tip);
      else if(code == "VL")  Line("VL", at, VolColor, 1, STYLE_DOT, "VL", "", "", tip);
      else if(code == "CM")  Line("CM", at, CharmColor, 1, STYLE_DASH, "CM", "", "", tip);
      // EMR is a width, not a price: nothing to draw.
   }

   // The heaviest walls by total GEX, half above and half below the price (the terminal's split in its TOT view).
   bool shown[];
   ArrayResize(shown, nw);
   ArrayInitialize(shown, false);
   int half = (int)MathCeil(MathMax(0, Walls) / 2.0);
   for(int side = 0; side < 2; side++)
      for(int k = 0; k < half; k++)
      {
         int best = -1;
         for(int i = 0; i < nw; i++)
         {
            if(shown[i] || (side == 0 ? walls[i].price <= price : walls[i].price > price)) continue;
            if(best < 0 || walls[i].mass > walls[best].mass) best = i;
         }
         if(best < 0) break;
         shown[best] = true;
      }
   // The terminal's numbers (terminal/services/levelTitle.ts, rankWalls): 1 is the strike TLADe published as CW 1 / PW 1,
   // always drawn, outside the count; the others by NET GEX, the largest first, from 2. Without the N: row (an older
   // feed) no numbers at all: a number that differs from the terminal's is worse than none.
   for(int i = 0; i < nw; i++)
      if(hasNet && ((walls[i].code == "CW" && walls[i].strike == cw1) || (walls[i].code == "PW" && walls[i].strike == pw1))) shown[i] = true;
   for(int kind = 0; kind < 2; kind++)
   {
      string code = kind == 0 ? "CW" : "PW", first = kind == 0 ? cw1 : pw1;
      bool done[];
      ArrayResize(done, nw);
      ArrayInitialize(done, false);
      int next = 1;
      for(int i = 0; i < nw && hasNet; i++)
         if(shown[i] && walls[i].code == code && walls[i].strike == first) { DrawWall(walls[i], code, "1", futName); done[i] = true; next = 2; }
      while(true)
      {
         int best = -1;
         for(int i = 0; i < nw; i++)
            if(shown[i] && !done[i] && walls[i].code == code && (best < 0 || (hasNet ? walls[i].net > walls[best].net : walls[i].mass > walls[best].mass))) best = i;
         if(best < 0) break;
         done[best] = true;
         DrawWall(walls[best], code, hasNet ? IntegerToString(next) : "", futName);
         next++;
      }
   }

   bool live = GlobalVariableCheck("TLADe." + g_ticker + ".live") && GlobalVariableGet("TLADe." + g_ticker + ".live") > 0;
   Info(StringFormat("TLADe %s · %s ET · %s · %s CFD %+.2f", g_ticker, session, live ? "live" : "free levels, 3 trading days old",
        future ? "future" : "cash", g_offset));
   Paint();
   ChartRedraw();
}

int OnInit()
{
   g_ticker = IndexOfSymbol();
   g_stamp = -1;
   TakeChart();
   EventSetTimer(5);
   Draw();
   return INIT_SUCCEEDED;
}

void OnDeinit(const int reason)
{
   EventKillTimer();
   ObjectsDeleteAll(0, PFX);
   if(g_backOk) { g_back.Destroy(); g_backOk = false; }
   if(g_frontOk) { g_front.Destroy(); g_frontOk = false; }
   GiveChartBack();   // every time: a new start takes the chart's own look again, never the one it set
   ChartRedraw();
}

void OnTimer()
{
   string gv = "TLADe." + g_ticker + ".stamp";
   double s = GlobalVariableCheck(gv) ? GlobalVariableGet(gv) : 0;
   if(s != g_stamp) { g_stamp = s; Draw(); }
}

void OnChartEvent(const int id, const long &lparam, const double &dparam, const string &sparam)
{
   if(id == CHARTEVENT_CHART_CHANGE) { Paint(); ChartRedraw(); }   // scrolled or zoomed
}

int OnCalculate(const int rates_total, const int prev_calculated, const int begin, const double &price[])
{
   // The spot tag follows the price, a few times a second at most.
   if(prev_calculated > 0 && GetTickCount() - g_lastPaint > 400) { Paint(); ChartRedraw(); }
   return rates_total;
}
