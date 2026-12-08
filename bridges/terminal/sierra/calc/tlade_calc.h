// TLADe — the shared indicator calc library in C++ (for Sierra Chart, ACSIL), 7 December 2026.
//
// A copy of the C# calc (tools/indicatorV3/calc/*.cs: TLADeView, TLADeLevels, TLADeHoldBreak, TLADeStructure,
// TLADeWorldlines), which ATAS, NinjaTrader 8 and Quantower use unchanged and which is checked against the terminal on
// its golden cases. This copy is checked against the C# on the same cases (sierra/test/*: wl, st, lv, hb, view), as the
// Java copy for MotiveWave (tools/indicatorV3/mw/calc) is; the C# stays canonical, a change there is ported here.
//
// Mapping of C# to C++:
//   double? / long? / int?   std::optional<...>
//   string (nullable)        std::string, "" where the C# null and "" behave the same; std::optional<std::string> where
//                            they do not (ViewItem::Side, FieldArrow::Side)
//   class lists              std::vector of values; where the C# compares references (RadarLevel in FieldLevels), the
//                            elements are std::shared_ptr and compared by pointer
//   List<T>.Sort             dn::listSort (the runtime's unstable introsort, element for element)
//   OrderBy                  dn::orderBy (stable)
// Plain C++17, no platform types: the Sierra study and the console harnesses compile the same files.
#pragma once

#include <cstdint>
#include <memory>
#include <mutex>
#include <optional>
#include <string>
#include <vector>

#include "tlade_dotnet.h"
#include "tlade_json.h"

namespace tlade {

using optd = std::optional<double>;
using optl = std::optional<int64_t>;
using opti = std::optional<int>;
using opts = std::optional<std::string>;

// ── TLADeWorldlines.cs ────────────────────────────────────────────────────────────────────────────────────
/// A 5m bar: T = the bar's START time in Unix ms.
struct Bar5
{
    int64_t T = 0; double O = 0, H = 0, L = 0, C = 0, V = 0;
    Bar5() { }
    Bar5(int64_t t, double o, double h, double l, double c, double v) : T(t), O(o), H(h), L(l), C(c), V(v) { }
};

struct WlPoint { int64_t Ts = 0; double Value = 0; WlPoint() { } WlPoint(int64_t ts, double v) : Ts(ts), Value(v) { } };
struct WlHold { int64_t Ts = 0; double Low = 0, High = 0; };

/// An H1 AVWAP displacement line.
struct Worldline
{
    std::string Id;
    bool Bull = false;
    std::string Intensity;          // STRONG / REGULAR / WEAK
    int64_t AnchorTs = 0; double AnchorPrice = 0;
    int64_t DisplacementBarTs = 0;
    std::vector<WlPoint> Series;
    bool Alive = true;
    optl DeathTs; optd DeathPrice;
    std::vector<WlHold> Holds;
};

namespace Worldlines {
    const double LAGRANGE_PCT = 0.045;
    /// The ET clock of a timestamp: ET hour with the UTC minute (getETMinutes), and the ET date "yyyy-MM-dd".
    void etMinutes(int64_t ts, int& etMins, std::string& etDate);
    int etMins(int64_t ts);
    std::string etDate(int64_t ts);
    bool isEdtAt(int64_t ts);
    std::vector<Bar5> aggregateH1(const std::vector<Bar5>& bars);
    /// The lines the chart draws: ChartSection computedWorldlines at 5m, RTH off.
    std::vector<Worldline> compute(const std::vector<Bar5>& bars5m, double expectedMove, int64_t nowMs);
}

// ── TLADeStructure.cs ─────────────────────────────────────────────────────────────────────────────────────
struct Breakout
{
    int64_t Time = 0; double Price = 0; bool Bull = false; std::string Tf;
    bool Invalidated = false, HasFvg = false, FvgMitigated = false;
    optd FvgTop, FvgBottom; optl FvgTime;
    std::string label() const { return std::string("BO ") + (Bull ? "L" : "S") + " " + Tf; }
};

struct AvwapPoint { int64_t T = 0; double V = 0; AvwapPoint() { } AvwapPoint(int64_t t, double v) : T(t), V(v) { } };   // T: Unix seconds

struct SessionAvwap { std::vector<AvwapPoint> Asia, Eu, Us, Prev; };

struct SessionBox { int64_t Start = 0, End = 0; double High = 0, Low = 0; std::string Session; };   // Start/End: bar start, ms

struct PaLevel { std::string Label; double Price = 0; optl AnchorSec; };

namespace Structure {
    const int ASIA_START = 1080, EU_START = 180, USA_START = 570;
    int64_t globexBucketStart(int64_t ts, int64_t periodMs);
    std::vector<Breakout> breakouts(const std::vector<Bar5>& intraday5m, const std::vector<Bar5>* daily);
    SessionAvwap avwap(const std::vector<Bar5>& candles);
    std::vector<SessionBox> sessionBoxes(const std::vector<Bar5>& candles);
    std::string futuresDay(int64_t ts);
    /// { high, low } of the RTH expected-move band anchored on the first bar of 09:30-17:00 ET of the last bar's futures
    /// day, or false when it does not exist.
    bool emRth(const std::vector<Bar5>* bars, double width, double out[2]);
    std::vector<PaLevel> paLevels(const std::vector<Bar5>& intraday, const std::vector<Bar5>* daily, int64_t nowMs);
}

// ── TLADeLevels.cs ────────────────────────────────────────────────────────────────────────────────────────
struct GexWall
{
    double Strike = 0;
    std::string Label, State;       // null in the C# reads as "" everywhere it is used
    bool IsBalanced = false, Spring = false;
    double Call = 0, Put = 0;
    optd HoldV2, BreakV2;
};

struct SystemLevels
{
    optd ZeroGamma, MaxPain, DeltaFlip, EmHigh, EmLow, EmHighRth, EmLowRth, VolBandHigh, VolBandLow, PutWall1, CallWall1;
    /// context.zeroGamma: where the analysis' reclaim stops. ZeroGamma above is systemGexLevels' (the chart's line).
    optd ContextZeroGamma;
    /// systemGexLevels.emRangeRth: the WIDTH of the RTH expected-move band (anchored by Structure::emRth).
    optd EmRangeRth;
    /// system.charmMagnet: the chart's Charm Magnet line, its strike and its kind as published.
    optd CharmMagnet;
    std::string CharmMagnetKind;
};

struct LevelRules
{
    double AdjacentGap = 6, ZoneGap = 11, ArenaBufferEm = 0.25, ReserveStepEm = 0.5, MinTargetPts = 10, MinTargetPct = 0.00135;
    int FillBands = 2, ReserveWalls = 2;
};

struct LevelVisibility { bool ZeroGamma = true, MaxPain = true, DeltaFlip = true, VolBands = true, Em = true, CallWall = true, PutWall = true; };

struct LevelPayload
{
    std::string Ticker, DateId, SessionId;
    optl PublishedAtMs;
    optd Spot;
    SystemLevels System;
    std::vector<GexWall> Walls, Band;
    LevelRules Rules;
};

struct ChartLine { double Price = 0; std::string Title, Color; int LineStyle = 0; double LineWidth = 0; };

struct ChartSelection
{
    std::vector<ChartLine> Lines;
    /// LWChart's loadedStrikeKey: every wall with a line (the active GEX bars and the Quantum nodes).
    std::vector<double> LoadedStrikes;
};

struct RadarLevel
{
    double Strike = 0, Mass = 0, Net = 0, Tot = 0;
    std::string Type, Label, Side;
    optd HoldV2, BreakV2;
};
using RadarLevelP = std::shared_ptr<RadarLevel>;

struct Radar
{
    std::vector<RadarLevelP> Loaded;
    std::vector<double> FarFirst;
    std::vector<RadarLevelP> Pool;
    optd Spot;
};

struct FieldArrow { std::string Kind; opts Side; double From = 0, To = 0; };

struct Field { double GLo = 0, GHi = 0, CurLo = 0, CurHi = 0; std::vector<FieldArrow> Arrows; };

struct Arena { double Lo = 0, Hi = 0, Step = 0; };

namespace Levels {
    double levelMass(double call, double put, const std::string& by);
    bool isZeroGammaLabel(const std::string& label);
    std::string shortSystemTitle(std::string t);
    std::optional<Arena> sessionArena(const SystemLevels& s, const LevelRules& R);
    std::optional<Arena> viewArena(const SystemLevels& s, optd spot, optd rangePct, const LevelRules& R);
    std::vector<GexWall> withBand(const LevelPayload& p);
    ChartSelection chart(const LevelPayload& p, const LevelVisibility& vis, int levelCount, const std::string& levelsBy, optd rangeHigh, optd rangeLow,
        optd rangePct, int userLineStyle = 0, const std::string& skinBull = "#22d3ee", const std::string& skinBear = "#f472b6");
    int analysisCountFor(int displayCount);
    /// Null (false) when the terminal's radarLevels is null.
    std::optional<Radar> radarLevels(const LevelPayload& p, int levelCount, const std::string& levelsBy, optd liveSpot, optd rangeHigh, optd rangeLow, optd rangePct);
    std::optional<Field> battlefieldArrows(const LevelPayload& p, const std::optional<Radar>& rl, optd liveSpot, optd dayHigh, optd dayLow);
    /// The payload v3 as MiniJson parses it.
    LevelPayload fromJson(const JVal& p);
    /// DateTime.TryParse(s, Invariant, AdjustToUniversal | AssumeUniversal) for the ISO 8601 shapes the payload carries,
    /// in Unix ms (truncated as (long)TotalMilliseconds); none when it does not parse.
    optl parsePublishedAtMs(const std::string& s);
}

// ── TLADeHoldBreak.cs ─────────────────────────────────────────────────────────────────────────────────────
/// A confluence: a price (within the wall's tolerance) or a zone (containing the wall), worth some points.
struct HbSource { bool Zone = false; double Price = 0, Low = 0, High = 0, Points = 0; std::string Tag; };

namespace HoldBreak {
    const double W_POINT = 0.04;
    std::string wallState(double k, const std::vector<Bar5>& day, double tol);
    double withWallState(double hold, double strike, const std::vector<Bar5>& day);
    double withConfluences(double hold, double strike, const std::vector<HbSource>& src);
    std::vector<HbSource> sources(const std::vector<Bar5>& bars, const std::vector<Bar5>* daily, int64_t nowMs, double em, const SystemLevels* sys);
    std::vector<Bar5> dayBars(const std::vector<Bar5>& bars);
    std::vector<Bar5> prevDayBars(const std::vector<Bar5>& bars, int64_t nowMs);
    /// { poc, vah, val }, false without bars.
    bool valueArea(const std::vector<Bar5>& bars, double out[3]);
    std::vector<std::pair<std::string, double>> avwap(const std::vector<Bar5>& bars, int64_t nowMs);
    std::vector<std::pair<std::string, double>> sessionLevels(const std::vector<Bar5>& bars);
    double toFixed2(double x);
}

// ── TLADeView.cs ──────────────────────────────────────────────────────────────────────────────────────────
struct ViewStrike { double Price = 0, Call = 0, Put = 0; };
/// A wall with its Hold share: Hot = a published wall (hotLevels), which the terminal moves with the chart.
struct ViewWall { double Price = 0; optd HoldV2; bool Hot = false; };
struct ViewLevel { double Price = 0; std::string Title; int Rgb[3] = { 156, 163, 175 }; bool Dashed = false; float Width = 1; };
struct ViewNode { double Price = 0, Mass = 0; optd LagUp, LagDown; bool Wall = false; };
struct ViewItem
{
    std::string Kind; opts Side;
    double From = 0, To = 0, Lo = 0, Hi = 0;
    opti BreakPct, BreakPctLo, BreakPctFar;
};

/// The terminal chart's settings the user picks: the tab, Levels, range and the legend's switches.
struct ViewSettings
{
    bool NetView = false;                 // NET GEX tab; else TOT GEX ("both")
    int LevelCount = 6;
    optd RangePct;                        // none = the expected-move arena; else 3, 5, 8 or 10
    LevelVisibility Visibility;
};

/// What the drawing reads after a recompute: one immutable snapshot, replaced whole (a render reads the pointer it finds).
struct ViewState
{
    std::vector<ViewStrike> Profile;
    std::vector<ViewWall> Walls;
    std::vector<ViewNode> NodeRows;
    std::shared_ptr<LevelPayload> Payload;
    double Em = std::nan("");
    std::string Ident;
    std::vector<ViewLevel> Loaded;
    std::vector<uint64_t> Active;         // dn::key of the strikes rounded to the cent
    std::vector<ViewNode> Nodes;
    std::vector<ViewItem> Items;
    bool HasDayRange = false; double DayRange[2] = { 0, 0 };
    bool HasCharmMagnet = false; ViewLevel CharmMagnet;
    std::vector<Worldline> Wl;
    std::vector<Breakout> Bo;
    bool HasAv = false; SessionAvwap Av;
    std::vector<SessionBox> Boxes;
    std::vector<PaLevel> Pa;
    int64_t LastBarMs = 0;

    bool isActive(double price) const;
    /// The Break share of the wall at a price (1 - holdV2), none when the price is not a wall with one.
    opti pctAt(double price) const;
    /// False for an edge of the day's range: it is not a level, no Hold caption.
    bool isLevel(double price) const;
};

/// TerminalView: the platform-neutral half of the indicator. The C# keeps volatile fields replaced whole; here the same
/// fields live in a ViewState and the platform reads a shared_ptr copy of it (state()).
class TerminalView
{
public:
    // The TLADe API (functions/src/indicatorData.ts, ?v=3). 60 requests an hour per key, shared with the other TLADe
    // indicators and charts on the same key: one every 10 minutes per chart (Stefano, 6/12/2026).
    static const char* ApiUrl;
    static const int FetchEverySec = 600;

    /// The TLADe index of a chart's instrument root: ES / MES → SPX, NQ / MNQ → NDX, else "".
    static std::string tickerOf(const std::string& root);

    /// Reads a payload (a sample file's { payload, golden } too). Returns "" when applied, "same" when it is the
    /// publication already held, else the reason it was not read. Throws where the C# throws.
    std::string apply(const std::string& json);
    /// The levels and the Analysis column for the payload, the chart's 5m bars (closed, oldest first) and the settings.
    void recompute(const std::vector<Bar5>* bars, const ViewSettings& s, const std::vector<Bar5>* daily = nullptr, int64_t nowMs = 0);
    /// The H1 displacement lines and the structures from the same 5m bars.
    void computeStructures(const std::vector<Bar5>& bars, const std::vector<Bar5>* daily, int64_t nowMs, bool worldlines, bool structures);

    std::shared_ptr<const ViewState> state() const { std::lock_guard<std::mutex> g(_lock); return _st; }
    bool hasPayload() const { auto s = state(); return s && s->Payload; }

    // ── The bars ──
    static std::vector<Bar5> lastDays(const std::vector<Bar5>& all, int days);
    static std::vector<Bar5> to5m(const std::vector<Bar5>& candles);
    static std::vector<Bar5> dailyFrom(const std::vector<Bar5>& bars);
    static int64_t midnightEtMsOfDays(int64_t days);

    // ── Small rules the drawing reads ──
    static int displayCount(int n);
    static void hex(const std::string& h, int rgb[3]);
    /// A price as the terminal prints it: two decimals, ".00" dropped.
    static std::string fmt(double p);

private:
    mutable std::mutex _lock;
    std::shared_ptr<const ViewState> _st = std::make_shared<ViewState>();
    std::string _key;
    optd _pubEmHighRth, _pubEmLowRth;
    std::vector<ViewWall> _pubWalls;
    void publish(std::shared_ptr<ViewState> s) { std::lock_guard<std::mutex> g(_lock); _st = s; }
    std::vector<ViewWall> enrichWalls(const std::vector<ViewWall>& pub, const std::vector<Bar5>* bars, const std::vector<Bar5>* daily, int64_t nowMs, const SystemLevels& sys, double em);
};

} // namespace tlade
