// TLADe Terminal 1.0.0 — Sierra Chart (ACSIL) — reads payload v3 (docs/PAYLOAD_V3_SPEC.md), 7 December 2026.
//
// The Sierra Chart twin of tools/indicatorV3/atas/TLADeTerminalATAS.cs: the same view, the same settings, the same
// calculations. Everything between the payload and the picture is the C++ port of the shared .NET half
// (tools/indicatorV3/calc → sierra/calc, checked case by case against the C# golden harnesses); this file only reads
// Sierra's bars, runs the fetch thread and hands the picture to the GDI+ painter (TLADe_Painter.h).
//
// Data, as ATAS: the chart's own candles, the closed ones (the forming candle is left out) → 5m buckets (the last bucket
// only once the candle after it has opened) → the last 5 days and the daily bars → the calculations. The 5m drawings (H1
// lines and the structures) stay off on a chart whose candles are longer than 5 minutes (ATAS's median-gap rule and
// notice) and on a chart that shows only the regular session (read from the bars, as the Quantower port does).
// Bar times: Sierra's BaseDateTimeIn is in the chart's time zone; it is converted to UTC (ConvertDateTimeFromChartTimeZone)
// and read as Unix ms, the calc library's clock.
// Fetch: WinHTTP on a thread of its own (the v2 study's pattern), every TerminalView::FetchEverySec, X-API-Key header,
// 8 s timeouts; the key is wiped from memory after use and never logged. The payload is applied on Sierra's thread.
// Painting: one GDI pass (sc.p_GDIFunction) with GDI+ on Sierra's device context, ATAS's OnRender order.
#include "sierrachart.h"

#include <objidl.h>
#include <gdiplus.h>

#include <algorithm>
#include <fstream>
#include <sstream>
#include <string>
#include <vector>

#include "calc/tlade_calc.h"
#include "TLADe_Host.h"
#include "TLADe_Painter.h"
#include "TLADe_Symbol.h"

#pragma comment(lib, "gdiplus.lib")

SCDLLName("TLADe Terminal")

namespace TLADeTerminal
{
using namespace tlade;
using namespace tlade_host;

// ── Settings: the ATAS indicator's, in its order (Sierra has no groups: connection 0-2, view 3-12, levels 13-23) ──
enum In
{
    InAutoFetch, InApiKey, InPayloadOverride,
    InView, InGexColumnWidth, InAnalysisColumnWidth, InShowLevelLines, InShowWorldlines, InShowBreakouts, InShowFvg,
    InShowSessionAvwap, InShowSessionBoxes, InShowPaLevels,
    InLevelCount, InLevelRange, InShowZeroGamma, InShowMaxPain, InShowDeltaFlip, InShowVolBands, InShowEm,
    InShowCallWalls, InShowPutWalls, InShowCharmMagnet, InShowDayRange
};

static const int StateKey = 1;

// Sierra writes the chart's region data line (the symbol, the bar's values, the studies' names) in the plot's top-left
// corner, where the GEX column's badge sits: the badge, the ident line and the status line go below it. The Analysis
// badge keeps ATAS's 4 at the top right. Chosen from the headers and the other ports; to be checked on a live chart.
static const float GexBadgeTop = 40;
static const float AnalysisBadgeTop = 4;

struct State
{
    ULONG_PTR gdiplusToken = 0;
    TerminalView v;
    Fetcher fetcher{ L"TLADe-SierraChart-Terminal/1.0.0" };
    std::string status, apiNote;
    std::string sourceKey, settingsKey;

    // The chart's candles → the 5m and daily bars (TLADe_Host.h).
    BarFeed feed;
    int lastCount = -1;

    tlade_paint::Painter painter;

    State()
    {
        Gdiplus::GdiplusStartupInput in;
        Gdiplus::GdiplusStartup(&gdiplusToken, &in, NULL);
    }
    ~State()
    {
        fetcher.Stop();
        Wipe(sourceKey);
        painter.Release();
        if (gdiplusToken) Gdiplus::GdiplusShutdown(gdiplusToken);
    }

    std::string IdentText() const
    {
        auto st = v.state();
        return apiNote.empty() ? st->Ident : st->Ident + " | API: " + apiNote;
    }
};

// ── Settings ──────────────────────────────────────────────────────────────────────────────────────────────
static std::string SettingsKey(SCStudyInterfaceRef sc)
{
    std::string k;
    for (int i = InView; i <= InShowPutWalls; i++)
    {
        if (i == InGexColumnWidth || i == InAnalysisColumnWidth || i == InShowLevelLines) continue;
        k += std::to_string(i == InView || i == InLevelRange ? sc.Input[i].GetIndex() : i == InLevelCount ? sc.Input[i].GetInt() : sc.Input[i].GetYesNo());
        k += "|";
    }
    return k;
}

static int64_t NowMs(SCStudyInterfaceRef sc)
{
    // In replay the clock is the replay's (Sierra's GetCurrentDateTime picks it), read in UTC; else Windows' UTC clock.
    if (sc.ReplayStatus != REPLAY_STOPPED)
        return sc.ConvertDateTimeFromChartTimeZone(sc.CurrentDateTimeForReplay, TIMEZONE_UTC).ToUNIXTimeInMilliseconds();
    return UtcNowMs();
}

static void Recompute(SCStudyInterfaceRef sc, State& s)
{
    s.settingsKey = SettingsKey(sc);
    int r = sc.Input[InLevelRange].GetIndex();   // ExpectedMove;Pct3;Pct5;Pct8;Pct10
    optd range;
    if (r == 1) range = 3; else if (r == 2) range = 5; else if (r == 3) range = 8; else if (r == 4) range = 10;
    ViewSettings vs;
    vs.NetView = sc.Input[InView].GetIndex() == 1;
    vs.LevelCount = sc.Input[InLevelCount].GetInt();
    vs.RangePct = range;
    vs.Visibility.ZeroGamma = sc.Input[InShowZeroGamma].GetYesNo() != 0;
    vs.Visibility.MaxPain = sc.Input[InShowMaxPain].GetYesNo() != 0;
    vs.Visibility.DeltaFlip = sc.Input[InShowDeltaFlip].GetYesNo() != 0;
    vs.Visibility.VolBands = sc.Input[InShowVolBands].GetYesNo() != 0;
    vs.Visibility.Em = sc.Input[InShowEm].GetYesNo() != 0;
    vs.Visibility.CallWall = sc.Input[InShowCallWalls].GetYesNo() != 0;
    vs.Visibility.PutWall = sc.Input[InShowPutWalls].GetYesNo() != 0;
    // The Hold/Break's confluences read the daily breakouts and PDH/PDL/PWH/PWL, and the clock.
    s.v.recompute(s.feed.hasBars ? &s.feed.bars5 : nullptr, vs, s.feed.hasBars ? &s.feed.daily : nullptr, NowMs(sc));
}

static void Structures(SCStudyInterfaceRef sc, State& s)
{
    if (!s.feed.hasBars || s.feed.bars5.empty()) return;
    bool st = s.feed.fine && (sc.Input[InShowBreakouts].GetYesNo() || sc.Input[InShowFvg].GetYesNo() || sc.Input[InShowSessionAvwap].GetYesNo()
        || sc.Input[InShowSessionBoxes].GetYesNo() || sc.Input[InShowPaLevels].GetYesNo());
    s.v.computeStructures(s.feed.bars5, &s.feed.daily, NowMs(sc), s.feed.fine && sc.Input[InShowWorldlines].GetYesNo(), st);
}

static void Apply(SCStudyInterfaceRef sc, State& s, const std::string& json)
{
    std::string r;
    try { r = s.v.apply(json); }
    catch (const std::exception& e) { r = std::string("not JSON: ") + e.what(); }
    if (r == "same") { s.apiNote.clear(); s.status.clear(); return; }
    if (!r.empty()) { s.status = r; return; }
    s.apiNote.clear();
    s.status.clear();
    Recompute(sc, s);
    // A payload that arrives after the bars (the API answers later): its Expected Move draws the H1 lines now.
    if (s.feed.hasBars && !s.feed.bars5.empty())
        s.v.computeStructures(s.feed.bars5, nullptr, 0, s.feed.fine && sc.Input[InShowWorldlines].GetYesNo(), false);
}

// The source: the override when there is one (a file path, or the JSON itself), else the TLADe API with the key. Read
// again whenever the source settings change. While a replay runs no fetch is started (the v2 study's rule): what is
// loaded stays; the fetch starts again when the replay stops.
static void EnsureSource(SCStudyInterfaceRef sc, State& s)
{
    const char* ovc = sc.Input[InPayloadOverride].GetString();
    const char* kc = sc.Input[InApiKey].GetString();
    std::string ov = Trim(ovc ? ovc : ""), apiKey = Trim(kc ? kc : "");
    bool autoFetch = sc.Input[InAutoFetch].GetYesNo() != 0;
    bool replay = sc.ReplayStatus != REPLAY_STOPPED;
    std::string key = ov + "|" + (autoFetch ? "True" : "False") + "|" + apiKey + "|" + sc.Symbol.GetChars() + "|" + (replay ? "replay" : "");
    if (key == s.sourceKey) { Wipe(key); Wipe(apiKey); return; }
    Wipe(s.sourceKey);
    s.sourceKey = key;
    Wipe(key);
    s.fetcher.Stop();
    if (!ov.empty())
    {
        if (ov[0] == '{') { Apply(sc, s, ov); Wipe(apiKey); return; }
        std::ifstream f(ov, std::ios::binary);
        if (!f) { s.status = "override not read: cannot open " + ov; Wipe(apiKey); return; }
        std::ostringstream ss; ss << f.rdbuf();
        Apply(sc, s, ss.str());
        Wipe(apiKey);
        return;
    }
    if (!autoFetch) { s.status = "no data: set the API key, or a payload override"; Wipe(apiKey); return; }
    if (apiKey.empty()) { s.status = "no API key (TLADe terminal > API key)"; return; }
    std::string ticker = TerminalView::tickerOf(tlade_sierra::RootOf(sc.Symbol.GetChars()));
    if (ticker.empty()) { s.status = "TLADe levels exist for ES / MES (SPX) and NQ / MNQ (NDX)"; Wipe(apiKey); return; }
    if (replay) { Wipe(apiKey); return; }
    if (!s.v.hasPayload()) s.status = "loading " + ticker + "...";
    if (!s.fetcher.Start(ticker, apiKey)) s.status = "API: the fetch thread could not be started";
    Wipe(apiKey);
}

static void TakeFetch(SCStudyInterfaceRef sc, State& s)
{
    std::string json, err;
    if (!s.fetcher.Take(json, err)) return;
    if (!json.empty()) { Apply(sc, s, json); Wipe(json); return; }
    // The last payload read stays on the chart; the error is said, not hidden.
    if (!s.v.hasPayload()) s.status = "API: " + err; else s.apiNote = err;
}

// The chart's closed candles → 5m bars (the last bucket only when the candle after it has opened) → the calculations.
static void ReadBars(SCStudyInterfaceRef sc, State& s)
{
    int n = sc.ArraySize;                       // candles 0..n-1, the last one still forming
    bool fresh = s.feed.Update(n, sc.IsFullRecalculation != 0,
        [&](int i) { return sc.ConvertDateTimeFromChartTimeZone(sc.BaseDateTimeIn[i], TIMEZONE_UTC).ToUNIXTimeInMilliseconds(); },
        [&](int i, int64_t t) { return Bar5(t, (double)sc.BaseData[SC_OPEN][i], (double)sc.BaseData[SC_HIGH][i], (double)sc.BaseData[SC_LOW][i],
            (double)sc.BaseData[SC_LAST][i], (double)sc.BaseData[SC_VOLUME][i]); });
    if (!fresh) return;
    Recompute(sc, s);
    Structures(sc, s);
}

// ── Drawing ───────────────────────────────────────────────────────────────────────────────────────────────
static void SCDLLCALL DrawToChart(HWND, HDC dc, SCStudyInterfaceRef sc)
{
    State* sp = static_cast<State*>(sc.GetPersistentPointer(StateKey));
    if (!sp || !dc) return;
    State& s = *sp;
    auto st = s.v.state();
    auto& p = s.painter;
    p.View = sc.Input[InView].GetIndex() == 1 ? tlade_paint::ViewTab::NetGex : tlade_paint::ViewTab::TotalGex;
    p.GexColumnWidth = sc.Input[InGexColumnWidth].GetInt();
    p.AnalysisColumnWidth = sc.Input[InAnalysisColumnWidth].GetInt();
    p.ShowLevelLines = sc.Input[InShowLevelLines].GetYesNo() != 0;
    p.ShowWorldlines = sc.Input[InShowWorldlines].GetYesNo() != 0;
    p.ShowBreakouts = sc.Input[InShowBreakouts].GetYesNo() != 0;
    p.ShowFvg = sc.Input[InShowFvg].GetYesNo() != 0;
    p.ShowSessionAvwap = sc.Input[InShowSessionAvwap].GetYesNo() != 0;
    p.ShowSessionBoxes = sc.Input[InShowSessionBoxes].GetYesNo() != 0;
    p.ShowPaLevels = sc.Input[InShowPaLevels].GetYesNo() != 0;
    p.ShowCharmMagnet = sc.Input[InShowCharmMagnet].GetYesNo() != 0;
    p.ShowDayRange = sc.Input[InShowDayRange].GetYesNo() != 0;
    p.Fine = s.feed.fine; p.BarsNote = s.feed.barsNote; p.Status = s.status; p.IdentText = s.IdentText();
    p.GexBadgeTop = GexBadgeTop; p.AnalysisBadgeTop = AnalysisBadgeTop;
    p.TickSize = sc.TickSize > 0 ? sc.TickSize : 0.25;

    const int left = sc.StudyRegionLeftCoordinate, right = sc.StudyRegionRightCoordinate;
    const int top = sc.StudyRegionTopCoordinate, bottom = sc.StudyRegionBottomCoordinate;
    if (right - left < 10 || bottom - top < 10) return;
    const std::vector<int64_t>& ms = s.feed.ms;
    // An hour before the first visible candle, Unix ms: points older than this are not drawn.
    int64_t firstVisible = 0;
    if (!ms.empty())
        firstVisible = ms[std::max(0, std::min((int)ms.size() - 1, sc.IndexOfFirstVisibleBar))] - 3600000LL;
    auto Y = [&](double price) { return (float)sc.RegionValueToYPixelCoordinate((float)price, sc.GraphRegion); };
    // x of a time (Unix ms): the candle that holds it. Left of the first candle: far left, as ATAS's XAt.
    auto X = [&](int64_t t) -> float
    {
        if (ms.empty()) return NAN;
        int lo = 0, hi = (int)ms.size() - 1, k = -1;
        while (lo <= hi) { int mid = (lo + hi) / 2; if (ms[mid] <= t) { k = mid; lo = mid + 1; } else hi = mid - 1; }
        if (k < 0) return -100000.0f;
        return (float)sc.BarIndexToXPixelCoordinate(k);
    };

    int saved = SaveDC(dc);
    {
        Gdiplus::Graphics g(dc);
        p.Paint(g, Gdiplus::Rect(left, top, right - left, bottom - top), *st, Y, X, firstVisible);
    }
    RestoreDC(dc, saved);
}

} // namespace TLADeTerminal

SCSFExport scsf_TLADe_Terminal(SCStudyInterfaceRef sc)
{
    using namespace TLADeTerminal;
    if (sc.SetDefaults)
    {
        sc.GraphName = "TLADe Terminal";
        sc.StudyDescription = "TLADe Terminal 1.0.0: the TLADe terminal on your chart: GEX column TOT/NET, GEX levels, Analysis column with Hold/Break, H1 lines.";
        sc.GraphRegion = 0;
        sc.AutoLoop = 0;
        sc.UpdateAlways = 1;            // the fetch thread's answer is applied on the next call
        sc.DisplayStudyName = 0;        // keeps the region data line short: the GEX column covers its left end
        sc.DisplayStudyInputValues = 0; // and never shows the API key

        auto yn = [&](int i, const char* name, int v, const char* d) { sc.Input[i].Name = name; sc.Input[i].SetYesNo(v); if (d) sc.Input[i].SetDescription(d); };
        auto in = [&](int i, const char* name, int v, int lo, int hi, const char* d) { sc.Input[i].Name = name; sc.Input[i].SetInt(v); sc.Input[i].SetIntLimits(lo, hi); if (d) sc.Input[i].SetDescription(d); };

        // TLADe connection
        yn(InAutoFetch, "Auto-fetch from TLADe API", 1, nullptr);
        sc.Input[InApiKey].Name = "API key (from TLADe Terminal)";
        sc.Input[InApiKey].SetString("");
        sc.Input[InPayloadOverride].Name = "Payload override";
        sc.Input[InPayloadOverride].SetString("");
        sc.Input[InPayloadOverride].SetDescription("A v3 payload file, or the JSON itself. When set, it is used instead of the API.");
        // TLADe view
        sc.Input[InView].Name = "View";
        sc.Input[InView].SetCustomInputStrings("TotalGex;NetGex");
        sc.Input[InView].SetCustomInputIndex(0);
        sc.Input[InView].SetDescription("TOT GEX (call / put) or NET GEX, as the terminal's two tabs");
        in(InGexColumnWidth, "GEX column width", 140, 60, 600, nullptr);
        in(InAnalysisColumnWidth, "Analysis column width", 190, 100, 600, nullptr);
        yn(InShowLevelLines, "Level lines", 1, nullptr);
        yn(InShowWorldlines, "H1 displacement lines", 1, "The terminal's H1 AVWAP displacement lines (worldlines), computed on 5m bars");
        // Off by default: the GEX view and the H1 lines are the indicator; the rest is the trader's choice (Stefano, 4/12/2026).
        yn(InShowBreakouts, "Breakouts", 0, "The terminal's breakouts H1/H4/D, the last long and short per timeframe");
        yn(InShowFvg, "FVG boxes", 0, "The fair value gaps of those breakouts");
        yn(InShowSessionAvwap, "Session AVWAP", 0, "Asia, EU, US and the previous day's US, on 5m bars");
        yn(InShowSessionBoxes, "Session boxes", 0, "Asia, PreEU, EU, Pre and US ranges of each futures day, on 5m bars");
        yn(InShowPaLevels, "PDH / PDL / PWH / PWL", 0, "Previous day's and previous week's high and low");
        // TLADe levels
        in(InLevelCount, "Levels", 6, 2, 30, "How many GEX levels the chart loads: 2, 4, 6, 10, 16, 20 or 30 (half above the snapshot's price, half below)");
        sc.Input[InLevelRange].Name = "Range";
        sc.Input[InLevelRange].SetCustomInputStrings("ExpectedMove;Pct3;Pct5;Pct8;Pct10");
        sc.Input[InLevelRange].SetCustomInputIndex(0);
        sc.Input[InLevelRange].SetDescription("Where the levels are taken from: the expected-move arena, or plus and minus a percent of the snapshot's price");
        yn(InShowZeroGamma, "Zero Gamma", 1, nullptr);
        yn(InShowMaxPain, "Max Pain", 1, nullptr);
        yn(InShowDeltaFlip, "Delta Flip", 1, nullptr);
        yn(InShowVolBands, "Vol Bands", 1, nullptr);
        yn(InShowEm, "Expected Move", 1, nullptr);
        yn(InShowCallWalls, "Call Walls", 1, nullptr);
        yn(InShowPutWalls, "Put Walls", 1, nullptr);
        yn(InShowCharmMagnet, "Charm Magnet", 1, "The snapshot's charm magnet line (CM), as the terminal's legend switch");
        yn(InShowDayRange, "Day High / Low", 1, "The futures day's high and low so far, as the terminal's legend switch");
        return;
    }

    State* s = static_cast<State*>(sc.GetPersistentPointer(StateKey));
    if (sc.LastCallToFunction)
    {
        if (s) { delete s; sc.SetPersistentPointer(StateKey, nullptr); }
        return;
    }
    if (!s)
    {
        s = new State();
        sc.SetPersistentPointer(StateKey, s);
    }
    sc.p_GDIFunction = DrawToChart;

    try
    {
        EnsureSource(sc, *s);
        TakeFetch(sc, *s);
        // The work runs when a candle has opened (ATAS: CurrentBar changed) or on a full recalculation.
        if (sc.ArraySize != s->lastCount || sc.IsFullRecalculation)
        {
            s->lastCount = sc.ArraySize;
            ReadBars(sc, *s);
        }
        // A settings edit: the view follows (ATAS: at the next paint).
        if (s->v.hasPayload() && SettingsKey(sc) != s->settingsKey) { Recompute(sc, *s); Structures(sc, *s); }
    }
    catch (const std::exception& e)
    {
        s->status = std::string("error: ") + e.what();
    }
}
