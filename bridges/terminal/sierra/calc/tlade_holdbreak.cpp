// TLADe — the terminal's live Hold/Break of the published walls.
// C++ copy of tools/indicatorV3/calc/TLADeHoldBreak.cs (for Sierra Chart), line for line; the C# is checked against the
// terminal and this copy against the C# (sierra/test/hbtest.cpp).
//
// Mother publishes the chain's own Hold/Break per wall (probs.holdV2). The terminal then moves it with what only the chart
// knows, in two steps, before the chart and the Analysis column print it:
//   1. the wall's state today (baseDoctrineHB.ts applyWallStateHB): +2 virgin or held, +1 flipped;
//   2. the confluences (confluenceHB.ts buildConfluenceSources + applyConfluenceHB).
// Each step: holdV2 = sigmoid(logit(clamp(holdV2)) + W_POINT * points). Only the published walls (hotLevels).
//
// COPY of the terminal, which is canonical:
//   terminal/App.tsx                              enrichedSnapshot, the systemLevels list
//   terminal/services/engine/baseDoctrineHB.ts    computeWallState, applyWallStateHB
//   terminal/services/engine/confluenceHB.ts      indicatorPoints, paPoints, BO_POINTS, buildConfluenceSources, applyConfluenceHB
//   terminal/services/engine/scoring_v2.ts        W_POINT
//   terminal/services/clientEngineService.ts      filterPrevDayBars, buildVP, computeAVWAP, computeSessionBoxLevels
#include "tlade_calc.h"

#include <cstring>
#include <limits>
#include <set>
#include <unordered_map>

namespace tlade { namespace HoldBreak {

static double logit(double p) { return std::log(p / (1 - p)); }
static double sigmoid(double x) { return 1 / (1 + std::exp(-x)); }
static double clamp01(double p) { return std::min(0.999, std::max(0.001, p)); }
static double move(double hold, double points) { return sigmoid(logit(clamp01(hold)) + W_POINT * points); }

// ── Step 1: the wall's state today (computeWallState, applyWallStateHB) ──
std::string wallState(double k, const std::vector<Bar5>& day, double tol)
{
    bool above = false, below = false, touched = false;
    for (auto& c : day)
    {
        if (c.L - tol <= k && k <= c.H + tol) touched = true;
        if (c.C > k) above = true;
        else if (c.C < k) below = true;
    }
    if (above && below) return "flipped";
    return touched ? "held" : "virgin";
}

double withWallState(double hold, double strike, const std::vector<Bar5>& day)
{
    if (day.empty()) return hold;
    std::string st = wallState(strike, day, std::max(2.0, strike * 0.0005));
    return move(hold, st == "flipped" ? 1 : 2);
}

// ── Step 2: the confluences ──
double withConfluences(double hold, double strike, const std::vector<HbSource>& src)
{
    if (src.empty()) return hold;
    double tol = std::max(2.0, strike * 0.0003), total = 0;
    for (auto& s : src)
        if (s.Zone ? (strike >= s.Low && strike <= s.High) : std::fabs(s.Price - strike) <= tol) total += s.Points;
    return total == 0 ? hold : move(hold, total);
}

static void point(std::vector<HbSource>& src, double p, double w, const std::string& tag)
{
    if (!std::isnan(p) && !std::isinf(p)) { HbSource s; s.Price = p; s.Points = w; s.Tag = tag; src.push_back(s); }
}

static void edge(std::vector<HbSource>& src, const optd& v, const char* tag) { if (v) point(src, *v, 1, tag); }

std::vector<HbSource> sources(const std::vector<Bar5>& bars, const std::vector<Bar5>* daily, int64_t nowMs, double em, const SystemLevels* sys)
{
    std::vector<HbSource> src;
    if (bars.empty()) return src;
    // technicalLevels: PDH / PDL +1, PWH / PWL +1.5
    for (auto& l : Structure::paLevels(bars, daily, nowMs))
        point(src, l.Price, l.Label == "PWH" || l.Label == "PWL" ? 1.5 : 1, l.Label);
    // indicatorLevels: VAH / VAL (POC is a target, not credited), the four AVWAP, Asia / EU / US highs and lows, EM RTH
    double va[3];
    if (valueArea(prevDayBars(bars, nowMs), va)) { point(src, va[1], 1, "VAH"); point(src, va[2], 1, "VAL"); }
    for (auto& a : avwap(bars, nowMs)) point(src, a.second, 1, a.first);
    for (auto& s : sessionLevels(bars)) if (!dn::startsWith(s.first, "Pre")) point(src, s.second, 1, s.first);
    double rth[2];
    if (Structure::emRth(&bars, sys ? (sys->EmRangeRth ? *sys->EmRangeRth : 0) : 0, rth)) { point(src, rth[0], 1, "EMHi_RTH"); point(src, rth[1], 1, "EMLo_RTH"); }
    // bosMarkers by timeframe; fvgZones = the H1 breakouts' FVG
    auto bos = Structure::breakouts(bars, daily);
    for (auto& b : bos)
    {
        double w = b.Tf == "H1" ? 1 : b.Tf == "H4" ? 1.5 : b.Tf == "D" || b.Tf == "W" ? 2 : 0;
        if (w > 0) point(src, b.Price, w, "BO_" + b.Tf);
    }
    // worldlines: the live ones, at their last AVWAP value
    if (!std::isnan(em) && em > 0)
        for (auto& wl : Worldlines::compute(bars, em, bars[bars.size() - 1].T + 300000LL))
            if (wl.Alive && !wl.Series.empty()) point(src, wl.Series[wl.Series.size() - 1].Value, 1, "worldline");
    for (auto& b : bos)
        if (b.Tf == "H1" && b.HasFvg && b.FvgTop && b.FvgBottom)
        {
            HbSource z; z.Zone = true; z.Low = std::min(*b.FvgBottom, *b.FvgTop); z.High = std::max(*b.FvgBottom, *b.FvgTop); z.Points = 1; z.Tag = "FVG";
            src.push_back(z);
        }
    // systemLevels (App.tsx): the band edges, +1 each; the RTH pair counts here too, as in the terminal
    if (sys)
    {
        edge(src, sys->VolBandHigh, "VolHi"); edge(src, sys->VolBandLow, "VolLo"); edge(src, sys->EmHigh, "EMHi"); edge(src, sys->EmLow, "EMLo");
        edge(src, sys->EmHighRth, "EMHi_RTH"); edge(src, sys->EmLowRth, "EMLo_RTH");
    }
    return src;
}

// ── The bars of the last bar's futures day (App.tsx, rthOnly off) ──
std::vector<Bar5> dayBars(const std::vector<Bar5>& bars)
{
    std::vector<Bar5> o;
    if (bars.empty()) return o;
    std::string day = Structure::futuresDay(bars[bars.size() - 1].T);
    for (auto& b : bars) if (Structure::futuresDay(b.T) == day) o.push_back(b);
    return o;
}

// ── filterPrevDayBars: the first weekday before the clock's UTC date with 10 or more bars in 09:30-16:00 ET ──
std::vector<Bar5> prevDayBars(const std::vector<Bar5>& bars, int64_t nowMs)
{
    int64_t day = dn::floorDiv(nowMs, dn::DAY_MS);   // epoch.AddMilliseconds(nowMs).Date
    for (int step = 0; step < 14; step++)
    {
        day = day - 1;
        int dw = dn::dayOfWeek(day);
        if (dw == 6 || dw == 0) continue;           // Saturday, Sunday
        std::string key = dn::formatDays(day);
        std::vector<Bar5> rth;
        for (auto& c : bars)
        {
            int m; std::string d; Worldlines::etMinutes(c.T, m, d);
            if (d == key && m >= 570 && m <= 960) rth.push_back(c);
        }
        if (rth.size() >= 10) return rth;
    }
    return {};
}

// ── JavaScript's arithmetic where it differs from .NET's ──
static double jsRound(double x) { return std::floor(x + 0.5); }                       // Math.round: halves up
static double roundToTick(double price, double tick) { return jsRound(price / tick) * tick; }

// ── buildVP: { poc, vah, val } at 0.25, 70% value area; false without bars ──
bool valueArea(const std::vector<Bar5>& bars, double out[3])
{
    if (bars.empty()) return false;
    const double tick = 0.25;
    std::unordered_map<uint64_t, double> vol; std::vector<double> order;   // insertion order, as a JS Map
    double total = 0;
    for (auto& b : bars)
    {
        double v = b.V > 0 ? b.V : std::max(1.0, (b.H - b.L) * 100);
        double hi = roundToTick(b.H, tick), lo = roundToTick(b.L, tick);
        int ticks = std::max(1, (int)jsRound((hi - lo) / tick) + 1);
        double per = v / ticks;
        for (double p = lo; p <= hi + tick * 0.01; p += tick)
        {
            double r = roundToTick(p, tick);
            auto it = vol.find(dn::key(r));
            if (it != vol.end()) it->second = it->second + per; else { vol.emplace(dn::key(r), 0 + per); order.push_back(r); }
        }
        total += v;
    }
    if (order.empty()) return false;
    double poc = 0, maxV = -std::numeric_limits<double>::infinity();
    for (double p : order) if (vol[dn::key(p)] > maxV) { maxV = vol[dn::key(p)]; poc = p; }
    auto prices = dn::orderBy(order, [](double x) { return x; });
    double target = total * 0.70, cum = vol[dn::key(poc)];
    int i0 = dn::indexOf(prices, poc), loI = i0 - 1, hiI = i0 + 1;
    double vah = poc, val = poc;
    int n = (int)prices.size();
    while (cum < target && (loI >= 0 || hiI < n))
    {
        double loV = loI >= 0 ? vol[dn::key(prices[loI])] : -1, hiV = hiI < n ? vol[dn::key(prices[hiI])] : -1;
        if (hiV >= loV && hiI < n) { cum += hiV; vah = prices[hiI++]; }
        else if (loI >= 0) { cum += loV; val = prices[loI--]; }
        else if (hiI < n) { cum += hiV; vah = prices[hiI++]; }
    }
    out[0] = poc; out[1] = vah; out[2] = val;
    return true;
}

// ── computeAVWAP: aVW / eVW / uVW / pdVW of the clock's futures day (else the last in the bars), to the cent ──
std::vector<std::pair<std::string, double>> avwap(const std::vector<Bar5>& bars, int64_t nowMs)
{
    std::vector<std::pair<std::string, double>> o;
    if (bars.empty()) return o;
    size_t n = bars.size();
    std::vector<std::string> fd(n); std::vector<int> mins(n);
    for (size_t i = 0; i < n; i++) { mins[i] = Worldlines::etMins(bars[i].T); fd[i] = Structure::futuresDay(bars[i].T); }
    std::set<std::string> dset(fd.begin(), fd.end());      // Distinct().OrderBy(x => x, StringComparer.Ordinal): byte order = UTF-16 order for ASCII
    std::vector<std::string> days(dset.begin(), dset.end());
    std::string fdNow = Structure::futuresDay(nowMs);
    bool hasNow = dset.count(fdNow) > 0;
    std::string last = hasNow ? fdNow : days[days.size() - 1];
    int iNow = (int)(std::find(days.begin(), days.end(), last) - days.begin());
    bool hasPrev = iNow > 0; std::string prev = hasPrev ? days[iNow - 1] : std::string();
    const int EU = 180, US = 570, ASIA = 1080;
    const char* keys[] = { "aVW", "eVW", "uVW", "pdVW" };
    for (int a = 0; a < 4; a++)
    {
        double pv = 0, v = 0;
        for (size_t i = 0; i < n; i++)
        {
            const std::string& d = fd[i]; int m = mins[i];
            bool in = a == 0 ? d == last
                : a == 1 ? d == last && m >= EU && m < ASIA
                : a == 2 ? d == last && m >= US && m < ASIA
                : hasPrev && (d == last || (d == prev && m >= US && m < ASIA));
            if (!in) continue;
            const Bar5& b = bars[i];
            double tp = (b.H + b.L + b.C) / 3, vol = b.V > 0 ? b.V : 1;
            pv += tp * vol; v += vol;
        }
        if (v > 0) o.emplace_back(keys[a], toFixed2(pv / v));
    }
    return o;
}

// ── computeSessionBoxLevels: each session's high and low on the last bar's futures day ──
static const int Sess[5][2] = { { 1080, 120 }, { 120, 180 }, { 180, 480 }, { 480, 570 }, { 570, 1020 } };
static const char* SessHi[5] = { "AsiaH", "PreEUH", "EUH", "PreH", "USH" };
static const char* SessLo[5] = { "AsiaL", "PreEUL", "EUL", "PreL", "USL" };

std::vector<std::pair<std::string, double>> sessionLevels(const std::vector<Bar5>& bars)
{
    std::vector<std::pair<std::string, double>> o;
    if (bars.empty()) return o;
    int64_t lastT = std::numeric_limits<int64_t>::min();
    for (auto& b : bars) if (b.T > lastT) lastT = b.T;   // bars.Max(b => b.T)
    std::string day = Structure::futuresDay(lastT);
    for (int k = 0; k < 5; k++)
    {
        int st = Sess[k][0], en = Sess[k][1];
        double hi = -std::numeric_limits<double>::infinity(), lo = std::numeric_limits<double>::infinity(); bool any = false;
        for (auto& b : bars)
        {
            int m = Worldlines::etMins(b.T);
            bool inS = st > en ? (m >= st || m < en) : (m >= st && m < en);
            if (!inS || Structure::futuresDay(b.T) != day) continue;
            any = true; hi = std::max(hi, b.H); lo = std::min(lo, b.L);
        }
        if (!any) continue;
        o.emplace_back(SessHi[k], hi);
        o.emplace_back(SessLo[k], lo);
    }
    return o;
}

/// parseFloat(x.toFixed(2)): the integer n nearest to 100x on the exact binary value, the larger on a tie, then n / 100.
double toFixed2(double x)
{
    if (std::isnan(x) || std::isinf(x) || x == 0) return x;
    bool neg = x < 0; double a = neg ? -x : x;
    uint64_t bits; std::memcpy(&bits, &a, 8);
    int exp = (int)((bits >> 52) & 0x7FF) - 1075;
    int64_t mant = (int64_t)((bits & 0xFFFFFFFFFFFFFULL) | (1ULL << 52));
    double r;
    if (exp >= 0) r = a;
    else if (-exp > 61) r = dn::roundAwayFromZero(a * 100) / 100;
    else
    {
        int s = -exp;
        // 100 * mant < 2^60: no overflow. q, rem: 100a = q + rem / 2^s.
        int64_t num = 100 * mant, den = 1LL << s;
        int64_t q = num >> s, rem = num & (den - 1);
        int64_t twice = rem << 1;
        int64_t nInt = twice >= den ? q + 1 : q;                // a tie (twice == den) goes to the larger
        r = nInt / 100.0;
    }
    return neg ? -r : r;
}

}} // namespace tlade::HoldBreak
