// TLADe Terminal 1.0.0 — MetaTrader 5 — the DLL behind "TLADe Terminal.mq5", reads payload v3 (docs/PAYLOAD_V3_SPEC.md),
// 7 December 2026.
//
// MetaTrader 5 lets an indicator neither go on the internet nor read JSON, so the indicator hands this DLL the chart's
// candles and the chart's geometry, and the DLL does what the Sierra Chart study does: the fetch, the calculations (the
// C++ port of the shared .NET calc, tools/indicatorV3/sierra/calc, checked against the C# golden harnesses) and the
// picture (the same GDI+ painter, sierra/TLADe_Painter.h), drawn into a transparent ARGB bitmap the indicator shows on
// the chart. Fetch and bars are sierra/TLADe_Host.h: one copy for both hosts.
//
// What MetaTrader adds, and only here:
// - The clock. MetaTrader stamps candles with the broker's server clock, not UTC, and the broker's zone is not published
//   (IG: London time, read on 7/12/2026). The calculations need UTC (the ET sessions: Asia 18:00, EU 03:00, RTH 09:30), so
//   the offset is read from the data, week by week: the first candle after each weekend is the Globex open, Sunday 18:00
//   ET (the US 500 / US 100 CFDs open with the futures: IG, 23:00 on its clock in winter and in summer). Checked against
//   the server's offset now (TimeTradeServer − TimeGMT, from the indicator): when the latest week disagrees, the broker
//   opens at another hour and every week is moved by the difference.
// - The CME maintenance hour. The CFDs quote through 17:00–18:00 ET, when the futures do not trade: those candles are left
//   out of the calculations, so the futures day is the terminal's.
// - The price scale. The levels and the calculations are in futures prices (ES / NQ). A CFD on the cash index trades about
//   one spread (ES−SPX, NQ−NDX, published in the payload) below the future: the candles are moved up by the spread before
//   the calculations, and the picture is drawn and labelled back on the CFD's scale (shift = −spread + fine offset; a CFD
//   on the future: shift = fine offset). The bridge's "TLADe Levels" indicator places its levels the same way.
//
// The API key is wiped from memory after use and never logged.
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <objidl.h>
#include <gdiplus.h>

#include <algorithm>
#include <cmath>
#include <fstream>
#include <memory>
#include <sstream>
#include <string>
#include <vector>

#include "calc/tlade_calc.h"
#include "calc/tlade_json.h"
#include "TLADe_Host.h"
#include "TLADe_Painter.h"

#pragma comment(lib, "gdiplus.lib")

#define TLT_API extern "C" __declspec(dllexport)

namespace {

using namespace tlade;
using namespace tlade_host;

// The indicator's settings, in the order "TLADe Terminal.mq5" sends them (the Sierra study's order).
enum Setting
{
    SView, SGexColumnWidth, SAnalysisColumnWidth, SShowLevelLines, SShowWorldlines, SShowBreakouts, SShowFvg,
    SShowSessionAvwap, SShowSessionBoxes, SShowPaLevels, SLevelCount, SLevelRange, SShowZeroGamma, SShowMaxPain,
    SShowDeltaFlip, SShowVolBands, SShowEm, SShowCallWalls, SShowPutWalls, SShowCharmMagnet, SShowDayRange, SCount
};

// MetaTrader writes the symbol, the period and the indicators' names in the plot's top-left corner: the GEX column's badge
// goes below them. To be checked on a live chart.
static const float GexBadgeTop = 40;
static const float AnalysisBadgeTop = 4;

static const int64_t HourS = 3600, DayS = 86400;

static std::string Narrow(const wchar_t* w)
{
    if (!w || !*w) return std::string();
    int n = WideCharToMultiByte(CP_UTF8, 0, w, -1, nullptr, 0, nullptr, nullptr);
    std::string s(n > 0 ? n - 1 : 0, '\0');
    if (n > 1) WideCharToMultiByte(CP_UTF8, 0, w, -1, &s[0], n, nullptr, nullptr);
    return s;
}

/// Sunday 18:00 ET of the day `days` (days since 1970-01-01), in Unix seconds: the Globex open.
static int64_t GlobexOpenSec(int64_t days)
{
    int64_t noonMs = days * dn::DAY_MS + 12 * 3600000LL;
    return days * DayS + 18 * HourS + (Worldlines::isEdtAt(noonMs) ? 4 : 5) * HourS;
}

struct State
{
    ULONG_PTR gdiplusToken = 0;
    TerminalView v;
    Fetcher fetcher{ L"TLADe-MetaTrader5-Terminal/1.0.0" };
    std::string status, apiNote, info;
    std::string sourceKey;
    int set[SCount] = { 0, 140, 190, 1, 1, 0, 0, 0, 0, 0, 6, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1 };

    // The scale: the CFD follows the future, or the cash index; what is left goes in the fine offset.
    bool future = false;
    double fineOffset = 0;
    double spread = std::nan("");     // from the payload; none until one is applied
    double shift = std::nan("");      // CFD price − futures price

    // The broker's clock: the server's offset now (seconds east of UTC), from the indicator.
    int64_t serverOffsetNow = 0;
    bool haveServerOffset = false;

    // The chart's candles as MetaTrader gives them: start times on the server's clock (seconds), oldest first.
    std::vector<int64_t> srv;
    std::vector<double> o, h, l, c, vol;
    std::vector<int64_t> chartMs;     // their starts in Unix ms UTC: the x of a time
    BarFeed feed;                     // the candles the calculations read (futures scale, maintenance hour out)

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

    // ── The calculations: the Sierra study's Recompute / Structures / Apply ─────────────────────────────────
    void Recompute()
    {
        ViewSettings vs;
        int r = set[SLevelRange];   // ExpectedMove; 3; 5; 8; 10 percent
        optd range;
        if (r == 1) range = 3; else if (r == 2) range = 5; else if (r == 3) range = 8; else if (r == 4) range = 10;
        vs.NetView = set[SView] == 1;
        vs.LevelCount = set[SLevelCount];
        vs.RangePct = range;
        vs.Visibility.ZeroGamma = set[SShowZeroGamma] != 0;
        vs.Visibility.MaxPain = set[SShowMaxPain] != 0;
        vs.Visibility.DeltaFlip = set[SShowDeltaFlip] != 0;
        vs.Visibility.VolBands = set[SShowVolBands] != 0;
        vs.Visibility.Em = set[SShowEm] != 0;
        vs.Visibility.CallWall = set[SShowCallWalls] != 0;
        vs.Visibility.PutWall = set[SShowPutWalls] != 0;
        v.recompute(feed.hasBars ? &feed.bars5 : nullptr, vs, feed.hasBars ? &feed.daily : nullptr, UtcNowMs());
    }

    void Structures()
    {
        if (!feed.hasBars || feed.bars5.empty()) return;
        bool st = feed.fine && (set[SShowBreakouts] || set[SShowFvg] || set[SShowSessionAvwap] || set[SShowSessionBoxes] || set[SShowPaLevels]);
        v.computeStructures(feed.bars5, &feed.daily, UtcNowMs(), feed.fine && set[SShowWorldlines] != 0, st);
    }

    void UpdateShift()
    {
        double s = std::isnan(spread) ? std::nan("") : (future ? 0.0 : -spread) + fineOffset;
        bool changed = std::isnan(s) != std::isnan(shift) || (!std::isnan(s) && s != shift);
        shift = s;
        if (changed) { feed.Clear(); ReadBars(); }
    }

    void Apply(const std::string& json)
    {
        std::string r;
        try { r = v.apply(json); }
        catch (const std::exception& e) { r = std::string("not JSON: ") + e.what(); }
        if (r == "same") { apiNote.clear(); if (!std::isnan(spread)) status.clear(); return; }
        if (!r.empty()) { status = r; return; }
        apiNote.clear();
        status.clear();
        try { JVal root = MiniJson::parse(json); auto sp = MiniJson::num(&root, "spread"); spread = sp ? *sp : std::nan(""); }
        catch (...) { spread = std::nan(""); }
        if (std::isnan(spread)) { status = "the levels came without their spread: nothing drawn"; return; }
        double before = shift;
        UpdateShift();
        Recompute();
        // A payload that arrives after the bars (the API answers later): its Expected Move draws the H1 lines now.
        if (feed.hasBars && !feed.bars5.empty())
            v.computeStructures(feed.bars5, nullptr, 0, feed.fine && set[SShowWorldlines] != 0, false);
        if (before != shift) Structures();
    }

    // ── The broker's clock → UTC ─────────────────────────────────────────────────────────────────────────
    // Each weekend gap (24 h or more) ends at a Globex open: the offset of that week is the open's server time less the
    // Sunday 18:00 ET it stands for (the Sunday within a day of it), rounded to the quarter hour. Candles before the first
    // open found take the first week's offset; with no weekend in the data, the server's offset now.
    void ChartTimes()
    {
        size_t n = srv.size();
        std::vector<std::pair<int64_t, int64_t>> weeks;   // (server time of the open, offset in seconds)
        for (size_t i = 1; i < n; i++)
        {
            if (srv[i] - srv[i - 1] < DayS) continue;
            int64_t s = srv[i], best = INT64_MAX;
            int64_t day = (s >= 0 ? s / DayS : (s - DayS + 1) / DayS);
            for (int64_t d = day - 2; d <= day + 1; d++)
            {
                if (((d % 7) + 7 + 4) % 7 != 0) continue;   // 1970-01-01 was a Thursday: (d + 4) % 7 == 0 on Sundays
                int64_t off = s - GlobexOpenSec(d);
                if (std::llabs(off) <= 14 * HourS && std::llabs(off) < std::llabs(best)) best = off;
            }
            if (best == INT64_MAX) continue;
            best = (int64_t)std::llround((double)best / 900.0) * 900;
            weeks.emplace_back(s, best);
        }
        info.clear();
        if (!weeks.empty() && haveServerOffset && weeks.back().second != serverOffsetNow)
        {
            // The broker's open is not the Globex open: every week moves by what the server says now.
            int64_t delta = serverOffsetNow - weeks.back().second;
            for (auto& w : weeks) w.second += delta;
            info = "server clock: the weekly open is " + std::to_string(-delta / 60) + " min from Sunday 18:00 ET; offsets moved to the server's";
        }
        int64_t fallback = haveServerOffset ? serverOffsetNow : 0;
        chartMs.resize(n);
        size_t k = 0;
        for (size_t i = 0; i < n; i++)
        {
            while (k < weeks.size() && weeks[k].first <= srv[i]) k++;
            int64_t off = weeks.empty() ? fallback : k == 0 ? weeks[0].second : weeks[k - 1].second;
            chartMs[i] = (srv[i] - off) * 1000LL;
        }
        if (info.empty())
        {
            int64_t off = weeks.empty() ? fallback : weeks.back().second;
            char buf[96];
            std::snprintf(buf, sizeof buf, "server clock UTC%+.2g h (%s)", off / 3600.0, weeks.empty() ? "the server's, no weekend in the data" : "read from the weekly open");
            info = buf;
        }
    }

    // The candles the calculations read: all but those in the CME maintenance hour (17:00–17:59 ET), on the futures'
    // scale. The last chart candle is the forming one; it stays last so the BarFeed leaves it out.
    void ReadBars()
    {
        if (std::isnan(shift) || srv.size() < 2) return;
        std::vector<int> keep;
        keep.reserve(srv.size());
        for (size_t i = 0; i < srv.size(); i++)
        {
            int m = Worldlines::etMins(chartMs[i]);
            if (i + 1 == srv.size() || m < 17 * 60 || m >= 18 * 60) keep.push_back((int)i);
        }
        double s = shift;
        bool fresh = feed.Update((int)keep.size(), true,
            [&](int i) { return chartMs[keep[i]]; },
            [&](int i, int64_t t) { int j = keep[i]; return Bar5(t, o[j] - s, h[j] - s, l[j] - s, c[j] - s, vol[j]); });
        if (!fresh) return;
        Recompute();
        Structures();
    }

    // The source: the override when there is one (a file path, or the JSON itself), else the TLADe API with the key.
    void Source(const std::string& ticker, std::string& apiKey, const std::string& ov)
    {
        std::string key = ov + "|" + apiKey + "|" + ticker;
        if (key == sourceKey) { Wipe(key); return; }
        Wipe(sourceKey);
        sourceKey = key;
        Wipe(key);
        fetcher.Stop();
        if (!ov.empty())
        {
            if (ov[0] == '{') { Apply(ov); return; }
            std::ifstream f(ov, std::ios::binary);
            if (!f) { status = "override not read: cannot open " + ov; return; }
            std::ostringstream ss; ss << f.rdbuf();
            Apply(ss.str());
            return;
        }
        if (ticker.empty()) { status = "this symbol is not a US 500 or US 100: pick the index in the settings"; return; }
        if (apiKey.empty()) { status = "no API key (TLADe terminal > API key)"; return; }
        if (!v.hasPayload()) status = "loading " + ticker + "...";
        if (!fetcher.Start(ticker, apiKey)) status = "API: the fetch thread could not be started";
    }

    bool TakeFetch()
    {
        std::string json, err;
        if (!fetcher.Take(json, err)) return false;
        if (!json.empty()) { Apply(json); Wipe(json); return true; }
        // The last payload read stays on the chart; the error is said, not hidden.
        if (!v.hasPayload()) status = "API: " + err; else apiNote = err;
        return true;
    }
};

static State* S(int64_t h) { return reinterpret_cast<State*>(h); }

} // namespace

// ── The DLL's functions (TLADe Terminal.mq5 #imports them) ───────────────────────────────────────────────────

TLT_API int64_t TLT_Create()
{
    try { return reinterpret_cast<int64_t>(new State()); }
    catch (...) { return 0; }
}

TLT_API void TLT_Destroy(int64_t h)
{
    delete S(h);
}

/// The indicator's settings, in the Setting order. Recomputes when the payload is there.
TLT_API void TLT_Settings(int64_t h, const int* values, int n)
{
    State* s = S(h);
    if (!s || !values) return;
    for (int i = 0; i < n && i < SCount; i++) s->set[i] = values[i];
    try { if (s->v.hasPayload()) { s->Recompute(); s->Structures(); } }
    catch (const std::exception& e) { s->status = std::string("error: ") + e.what(); }
}

/// The scale: future != 0 when the CFD follows the future (levels as published), else the cash index (levels less the
/// spread); fineOffset: points added on top, in the CFD's prices.
TLT_API void TLT_Scale(int64_t h, int future, double fineOffset)
{
    State* s = S(h);
    if (!s) return;
    s->future = future != 0;
    s->fineOffset = fineOffset;
    try { s->UpdateShift(); }
    catch (const std::exception& e) { s->status = std::string("error: ") + e.what(); }
}

/// The source: ticker "SPX" / "NDX" ("" when the symbol is neither), the API key, the payload override.
TLT_API void TLT_Source(int64_t h, const wchar_t* ticker, const wchar_t* apiKey, const wchar_t* payloadOverride)
{
    State* s = S(h);
    if (!s) return;
    std::string t = Narrow(ticker), key = Trim(Narrow(apiKey)), ov = Trim(Narrow(payloadOverride));
    try { s->Source(t, key, ov); }
    catch (const std::exception& e) { s->status = std::string("error: ") + e.what(); }
    Wipe(key);
}

/// The server's offset from UTC now, in seconds (TimeTradeServer() − TimeGMT()).
TLT_API void TLT_Clock(int64_t h, int64_t serverOffsetSec)
{
    State* s = S(h);
    if (!s) return;
    s->serverOffsetNow = (int64_t)std::llround((double)serverOffsetSec / 900.0) * 900;
    s->haveServerOffset = true;
}

/// The chart's candles 0..n-1 (oldest first, the last one forming), as OnCalculate gives them; only [from, n) is read,
/// the rest is kept from the calls before (from = 0: all of them again). Times on the server's clock, in seconds.
/// Returns 1 when the picture changed.
TLT_API int TLT_Bars(int64_t h, const int64_t* time, const double* open, const double* high, const double* low,
                     const double* close, const int64_t* volume, int n, int from)
{
    State* s = S(h);
    if (!s || n < 0) return 0;
    try
    {
        if (from <= 0 || from > (int)s->srv.size() || n < from) from = 0;
        bool grew = n != (int)s->srv.size() || from == 0;
        s->srv.resize(from); s->o.resize(from); s->h.resize(from); s->l.resize(from); s->c.resize(from); s->vol.resize(from);
        for (int i = from; i < n; i++)
        {
            s->srv.push_back(time[i]); s->o.push_back(open[i]); s->h.push_back(high[i]); s->l.push_back(low[i]);
            s->c.push_back(close[i]); s->vol.push_back((double)volume[i]);
        }
        if (!grew) return 0;   // the forming candle moved: the calculations read only closed candles
        s->ChartTimes();
        s->ReadBars();
        return 1;
    }
    catch (const std::exception& e) { s->status = std::string("error: ") + e.what(); return 1; }
}

/// The fetch thread's answer, applied here. Returns 1 when the picture changed.
TLT_API int TLT_Poll(int64_t h)
{
    State* s = S(h);
    if (!s) return 0;
    try { return s->TakeFetch() ? 1 : 0; }
    catch (const std::exception& e) { s->status = std::string("error: ") + e.what(); return 1; }
}

/// One line for the indicator's log: the scale and the clock. Returns its length (written up to cap − 1 characters).
TLT_API int TLT_Info(int64_t h, wchar_t* out, int cap)
{
    State* s = S(h);
    if (!s || !out || cap <= 0) return 0;
    std::string t;
    if (std::isnan(s->spread)) t = "no levels yet; ";
    else
    {
        char buf[160];
        std::snprintf(buf, sizeof buf, "%s, spread %.2f, fine offset %.2f: levels moved by %+.2f; ", s->future ? "CFD on the future" : "CFD on the cash index",
            s->spread, s->fineOffset, s->shift);
        t = buf;
    }
    t += s->info;
    std::wstring w = tlade_paint::W(t);
    int n = std::min((int)w.size(), cap - 1);
    std::copy(w.begin(), w.begin() + n, out);
    out[n] = 0;
    return n;
}

/// The picture, into pixels (w × h, ARGB, not premultiplied, row by row from the top), transparent where nothing is
/// drawn. priceTop / priceBottom: the chart's prices at its top and bottom edge (CFD scale). xLast: the x of the newest
/// candle's centre; step: pixels from one candle to the next; firstVisible: the index (oldest first) of the leftmost
/// candle.
TLT_API int TLT_Render(int64_t h, uint32_t* pixels, int w, int hgt, double priceTop, double priceBottom,
                       double xLast, double step, int firstVisible)
{
    State* s = S(h);
    if (!s || !pixels || w < 10 || hgt < 10 || !(priceTop > priceBottom)) return 0;
    try
    {
        Gdiplus::Bitmap bmp(w, hgt, PixelFormat32bppARGB);
        {
            Gdiplus::Graphics g(&bmp);
            g.Clear(Gdiplus::Color(0, 0, 0, 0));
            auto st = s->v.state();
            auto& p = s->painter;
            p.View = s->set[SView] == 1 ? tlade_paint::ViewTab::NetGex : tlade_paint::ViewTab::TotalGex;
            p.GexColumnWidth = s->set[SGexColumnWidth];
            p.AnalysisColumnWidth = s->set[SAnalysisColumnWidth];
            p.ShowLevelLines = s->set[SShowLevelLines] != 0;
            p.ShowWorldlines = s->set[SShowWorldlines] != 0;
            p.ShowBreakouts = s->set[SShowBreakouts] != 0;
            p.ShowFvg = s->set[SShowFvg] != 0;
            p.ShowSessionAvwap = s->set[SShowSessionAvwap] != 0;
            p.ShowSessionBoxes = s->set[SShowSessionBoxes] != 0;
            p.ShowPaLevels = s->set[SShowPaLevels] != 0;
            p.ShowCharmMagnet = s->set[SShowCharmMagnet] != 0;
            p.ShowDayRange = s->set[SShowDayRange] != 0;
            p.Fine = s->feed.fine; p.BarsNote = s->feed.barsNote; p.Status = s->status; p.IdentText = s->IdentText();
            p.GexBadgeTop = GexBadgeTop; p.AnalysisBadgeTop = AnalysisBadgeTop;
            p.TickSize = 0.25;   // ES and NQ: the calculations and the picture's offsets are on the futures' scale
            double shift = std::isnan(s->shift) ? 0.0 : s->shift;
            p.PriceShift = shift;

            const std::vector<int64_t>& ms = s->chartMs;
            int n = (int)ms.size();
            int64_t firstVisibleMs = 0;
            if (n > 0) firstVisibleMs = ms[std::max(0, std::min(n - 1, firstVisible))] - 3600000LL;
            double span = priceTop - priceBottom;
            auto Y = [&](double price) { return (float)((priceTop - (price + shift)) / span * hgt); };
            // x of a time (Unix ms): the candle that holds it. Left of the first candle: far left, as ATAS's XAt.
            auto X = [&](int64_t t) -> float
            {
                if (ms.empty()) return NAN;
                int lo = 0, hi = n - 1, k = -1;
                while (lo <= hi) { int mid = (lo + hi) / 2; if (ms[mid] <= t) { k = mid; lo = mid + 1; } else hi = mid - 1; }
                if (k < 0) return -100000.0f;
                return (float)(xLast - (double)(n - 1 - k) * step);
            };
            p.Paint(g, Gdiplus::Rect(0, 0, w, hgt), *st, Y, X, firstVisibleMs);
        }
        Gdiplus::BitmapData d;
        Gdiplus::Rect r(0, 0, w, hgt);
        if (bmp.LockBits(&r, Gdiplus::ImageLockModeRead, PixelFormat32bppARGB, &d) != Gdiplus::Ok) return 0;
        for (int y = 0; y < hgt; y++)
            std::memcpy(pixels + (size_t)y * w, (const uint8_t*)d.Scan0 + (size_t)y * d.Stride, (size_t)w * 4);
        bmp.UnlockBits(&d);
        return 1;
    }
    catch (...) { return 0; }
}
