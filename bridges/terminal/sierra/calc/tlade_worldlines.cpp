// TLADe — H1 AVWAP displacement lines (worldlines), the terminal's calculation.
// C++ copy of tools/indicatorV3/calc/TLADeWorldlines.cs (for Sierra Chart), line for line; the C# is checked against the
// terminal and this copy against the C# (sierra/test/wltest.cpp).
//
// COPY of the terminal, which is canonical: terminal/services/clientEngineService.ts (getET, getETMinutes,
// aggregate5mToH1, isQualityBreakout, detectDisplacements, findSwingAnchor, refineAnchorTo5m, trackWorldlines,
// findWorldlineHolds) and the selection in terminal/components/ChartSection.tsx computedWorldlines (FVG only, every
// live line plus the 4 most recently dead). LAGRANGE_PCT from terminal/services/strategy/params.ts.
//
// Pure: no Sierra types. Bars are 5m, START time in Unix ms, ascending, closed or not (nowMs decides).
#include "tlade_calc.h"

#include <limits>
#include <unordered_map>

namespace tlade { namespace Worldlines {

// clientEngineService.ts
static const double K_DISPLACEMENT = 1.0;
static const int LOOKBACK_BARS = 5;
static const double RTH_MINUTES_PER_DAY = 390;
static const double TF_MINUTES = 60;
// ChartSection.tsx computedWorldlines
static const int DEAD_TAIL = 4;
static const int64_t HOUR_MS = 3600000LL, FIVE_MIN_MS = 300000LL;

namespace {
struct Disp
{
    int64_t BarTs = 0; int BarIndex = 0; bool Bull = false; double Body = 0; std::string Intensity;
    bool HasFvg = false; optl BirthTs; int64_t AnchorTs = 0; double AnchorPrice = 0;
};
}

// ── getET / getETMinutes: pure arithmetic, US DST (2nd Sunday of March → 1st Sunday of November) ──
static int64_t utc(int y, int m0, int d, int h) { return dn::utcMs(y, m0 + 1, d, h); }
static int dow(int y, int m0, int d) { return dn::dayOfWeek(dn::daysFromCivil(y, m0 + 1, d)); }

bool isEdtAt(int64_t ts)
{
    dn::Civil d = dn::civilFromDays(dn::floorDiv(ts, dn::DAY_MS));
    int year = d.y, month = d.m - 1;
    bool edt = false;
    if (month > 2 && month < 10) edt = true;
    else if (month == 2)
    {
        int firstSunday = (7 - dow(year, 2, 1)) % 7 + 1;
        edt = ts >= utc(year, 2, firstSunday + 7, 7);
    }
    else if (month == 10)
    {
        int firstSunday = (7 - dow(year, 10, 1)) % 7 + 1;
        edt = ts < utc(year, 10, firstSunday, 6);
    }
    return edt;
}

void etMinutes(int64_t ts, int& etMinsOut, std::string& etDateOut)
{
    int64_t local = ts + (isEdtAt(ts) ? -4 : -5) * 3600000LL;
    int localHour = (int)(dn::floorMod(local, dn::DAY_MS) / 3600000LL);
    int utcMinute = (int)(dn::floorMod(ts, 3600000LL) / 60000LL);
    etMinsOut = localHour * 60 + utcMinute;      // as getETMinutes: ET hour, UTC minute
    etDateOut = dn::formatDays(dn::floorDiv(local, dn::DAY_MS));
}

int etMins(int64_t ts)
{
    int64_t local = ts + (isEdtAt(ts) ? -4 : -5) * 3600000LL;
    return (int)(dn::floorMod(local, dn::DAY_MS) / 3600000LL) * 60 + (int)(dn::floorMod(ts, 3600000LL) / 60000LL);
}

std::string etDate(int64_t ts)
{
    int64_t local = ts + (isEdtAt(ts) ? -4 : -5) * 3600000LL;
    return dn::formatDays(dn::floorDiv(local, dn::DAY_MS));
}

// ── aggregate5mToH1 ──
std::vector<Bar5> aggregateH1(const std::vector<Bar5>& bars)
{
    std::vector<std::string> order;
    std::unordered_map<std::string, std::vector<Bar5>> buckets;
    for (auto& c : bars)
    {
        int m; std::string dt; etMinutes(c.T, m, dt);
        std::string key = dt + "#" + std::to_string(m / 60);
        auto it = buckets.find(key);
        if (it == buckets.end()) { buckets.emplace(key, std::vector<Bar5>{ c }); order.push_back(key); }
        else it->second.push_back(c);
    }
    std::vector<Bar5> outp;
    for (auto& k : order)
    {
        auto arr = dn::orderByLong(buckets[k], [](const Bar5& b) { return b.T; }, false);
        const Bar5& first = arr[0]; const Bar5& last = arr[arr.size() - 1];
        double hi = first.H, lo = first.L, vol = 0;
        for (auto& c : arr) { if (c.H > hi) hi = c.H; if (c.L < lo) lo = c.L; vol += c.V; }
        outp.emplace_back(first.T, first.O, hi, lo, last.C, vol);
    }
    return dn::orderByLong(outp, [](const Bar5& b) { return b.T; }, false);
}

static bool qualityBreakout(const Bar5& curr, const Bar5& prev, bool bull)
{
    if (bull)
    {
        if (curr.C <= prev.H) return false;
        double bodyAbove = curr.C - prev.H, upperShadow = curr.H - curr.C;
        return bodyAbove > upperShadow && bodyAbove > 0;
    }
    if (curr.C >= prev.L) return false;
    double bodyBelow = prev.L - curr.C, lowerShadow = curr.C - curr.L;
    return bodyBelow > lowerShadow && bodyBelow > 0;
}

static double hlc3(const Bar5& c) { return (c.H + c.L + c.C) / 3; }

static void swingAnchor(const std::vector<Bar5>& h, int di, bool bull, int lookback, int64_t& ts, double& price)
{
    int minIdx = std::max(2, di - lookback);
    for (int j = di; j >= minIdx; j--)
    {
        const Bar5& cj = h[j];
        const Bar5* l1 = j - 1 >= 0 ? &h[j - 1] : nullptr; const Bar5* l2 = j - 2 >= 0 ? &h[j - 2] : nullptr;
        const Bar5* r1 = j + 1 <= di ? &h[j + 1] : nullptr; const Bar5* r2 = j + 2 <= di ? &h[j + 2] : nullptr;
        bool pivot = bull
            ? (!l1 || cj.L <= l1->L) && (!l2 || cj.L <= l2->L) && (!r1 || cj.L <= r1->L) && (!r2 || cj.L <= r2->L)
            : (!l1 || cj.H >= l1->H) && (!l2 || cj.H >= l2->H) && (!r1 || cj.H >= r1->H) && (!r2 || cj.H >= r2->H);
        if (pivot) { ts = cj.T; price = hlc3(cj); return; }
    }
    ts = h[di].T; price = hlc3(h[di]);
}

// ── detectDisplacements ──
static std::vector<Disp> detect(const std::vector<Bar5>& h, double gviDaily)
{
    std::vector<Disp> outp;
    if (h.size() < 3) return outp;
    bool gviValid = !std::isnan(gviDaily) && !std::isinf(gviDaily) && gviDaily > 0;
    double gviTf = gviValid ? gviDaily * std::sqrt(TF_MINUTES / RTH_MINUTES_PER_DAY) * K_DISPLACEMENT : std::numeric_limits<double>::infinity();
    int lastClosed = (int)h.size() - 2;
    for (int i = 1; i <= lastClosed; i++)
    {
        const Bar5& c = h[i]; const Bar5& prev = h[i - 1];
        int dir = -1;
        if (qualityBreakout(c, prev, true)) dir = 1;
        else if (qualityBreakout(c, prev, false)) dir = 0;
        if (dir < 0) continue;
        bool bull = dir == 1;
        double body = std::fabs(c.C - c.O);
        bool fvg = false; optl birth;
        if (i + 1 <= lastClosed)
        {
            const Bar5& next = h[i + 1];
            fvg = bull ? next.L > prev.H : next.H < prev.L;
            if (fvg) birth = next.T + (int64_t)(TF_MINUTES * 60000);   // the close of the H1 confirming the FVG
        }
        const char* intensity = body >= gviTf ? "STRONG" : fvg ? "REGULAR" : "WEAK";
        Disp d;
        swingAnchor(h, i, bull, LOOKBACK_BARS, d.AnchorTs, d.AnchorPrice);
        d.BarTs = c.T; d.BarIndex = i; d.Bull = bull; d.Body = body; d.Intensity = intensity; d.HasFvg = fvg; d.BirthTs = birth;
        outp.push_back(d);
    }
    return outp;
}

static int rank(const std::string& s) { return s == "STRONG" ? 3 : s == "REGULAR" ? 2 : 1; }

// ── trackWorldlines ──
static std::vector<Worldline> track(const std::vector<Disp>& disps, const std::vector<Bar5>& b5, double em, int64_t nowMs)
{
    std::vector<Worldline> outp;
    if (b5.empty() || disps.empty()) return outp;
    if (std::isnan(em) || std::isinf(em) || em <= 0) return outp;
    double deathBuffer = LAGRANGE_PCT * em;
    std::unordered_map<int64_t, int> tsToIdx;
    for (int i = 0; i < (int)b5.size(); i++) tsToIdx[b5[i].T] = i;

    std::vector<std::string> order;
    std::unordered_map<std::string, Disp> canonical;
    for (auto& d : disps)
    {
        std::string key = std::string(d.Bull ? "bull" : "bear") + "-" + std::to_string(d.AnchorTs);
        auto it = canonical.find(key);
        if (it == canonical.end()) { canonical.emplace(key, d); order.push_back(key); continue; }
        const Disp& prev = it->second;
        if (rank(d.Intensity) > rank(prev.Intensity))
        {
            Disp n;
            n.BarTs = prev.BarTs; n.BarIndex = prev.BarIndex; n.Bull = d.Bull; n.Body = d.Body; n.Intensity = d.Intensity; n.HasFvg = d.HasFvg;
            n.BirthTs = prev.BirthTs ? prev.BirthTs : d.BirthTs; n.AnchorTs = d.AnchorTs; n.AnchorPrice = d.AnchorPrice;
            it->second = n;
        }
    }

    for (auto& key : order)
    {
        const Disp& d = canonical[key];
        // refineAnchorTo5m: the lowest low (bull) / highest high (bear) 5m bar inside the anchor's H1 bucket.
        int64_t aTs = d.AnchorTs; double aPrice = d.AnchorPrice;
        int best = -1; double bestVal = d.Bull ? std::numeric_limits<double>::infinity() : -std::numeric_limits<double>::infinity();
        int64_t end = d.AnchorTs + HOUR_MS;
        for (int i = 0; i < (int)b5.size(); i++)
        {
            const Bar5& c = b5[i];
            if (c.T < d.AnchorTs) continue;
            if (c.T >= end) break;
            if (d.Bull) { if (c.L < bestVal) { bestVal = c.L; best = i; } }
            else { if (c.H > bestVal) { bestVal = c.H; best = i; } }
        }
        if (best >= 0) { aTs = b5[best].T; aPrice = hlc3(b5[best]); }
        auto ai = tsToIdx.find(aTs);
        if (ai == tsToIdx.end()) continue;
        int anchorIdx = ai->second;

        Worldline w;
        w.Id = std::string(d.Bull ? "bull" : "bear") + "-" + std::to_string(d.AnchorTs); w.Bull = d.Bull; w.Intensity = d.Intensity;
        w.AnchorTs = aTs; w.AnchorPrice = aPrice; w.DisplacementBarTs = d.BarTs;
        double cumPV = 0, cumV = 0;
        // Judged from its birth (Stefano 4/12/2026); without one, from the displacement H1's close, as before.
        int64_t minDeathTs = d.BirthTs ? *d.BirthTs : d.BarTs + HOUR_MS;
        int64_t armFrom = d.BirthTs ? *d.BirthTs : std::numeric_limits<int64_t>::min();
        bool prevWrong = false; double prevLow = 0, prevHigh = 0;
        for (int i = anchorIdx; i < (int)b5.size(); i++)
        {
            const Bar5& bar = b5[i];
            double tp = (bar.H + bar.L + bar.C) / 3;
            double v = bar.V > 0 ? bar.V : 1;
            cumPV += tp * v; cumV += v;
            double avwap = cumV > 0 ? cumPV / cumV : tp;
            w.Series.emplace_back(bar.T, avwap);
            bool closed = bar.T + FIVE_MIN_MS <= nowMs;
            if (closed && prevWrong && bar.T >= minDeathTs)
            {
                bool accepted = w.Bull
                    ? bar.C < prevLow && bar.C < avwap - deathBuffer
                    : bar.C > prevHigh && bar.C > avwap + deathBuffer;
                if (accepted) { w.Alive = false; w.DeathTs = bar.T; w.DeathPrice = bar.C; break; }
            }
            prevWrong = closed && bar.T >= armFrom && (w.Bull ? bar.C < avwap : bar.C > avwap);
            prevLow = bar.L; prevHigh = bar.H;
        }
        outp.push_back(std::move(w));
    }
    return outp;
}

// ── findWorldlineHolds ──
static std::vector<WlHold> holds(const Worldline& w, const std::vector<Bar5>& b5)
{
    std::vector<WlHold> hs;
    if (!w.Alive || w.Series.empty()) return hs;
    std::unordered_map<int64_t, double> at;
    for (auto& p : w.Series) at[p.Ts] = p.Value;
    bool armed = false, touched = false;
    double lo = std::numeric_limits<double>::infinity(), hi = -std::numeric_limits<double>::infinity();
    for (auto& c : b5)
    {
        auto f = at.find(c.T);
        if (f == at.end()) continue;
        double v = f->second;
        bool beyond = w.Bull ? c.C > v : c.C < v;
        if (!armed) { if (w.Bull ? c.L > v : c.H < v) armed = true; continue; }
        if (!touched) { touched = c.L <= v && c.H >= v; lo = std::numeric_limits<double>::infinity(); hi = -std::numeric_limits<double>::infinity(); }
        if (!touched) continue;
        lo = std::min(lo, c.L); hi = std::max(hi, c.H);
        if (beyond) { WlHold h; h.Ts = c.T; h.Low = lo; h.High = hi; hs.push_back(h); touched = false; armed = false; }
    }
    return hs;
}

std::vector<Worldline> compute(const std::vector<Bar5>& bars5m, double expectedMove, int64_t nowMs)
{
    if (std::isnan(expectedMove) || std::isinf(expectedMove) || expectedMove <= 0 || bars5m.empty()) return {};
    auto h1 = aggregateH1(bars5m);
    std::vector<Disp> disps;
    for (auto& d : detect(h1, expectedMove)) if (d.HasFvg) disps.push_back(d);
    auto all = track(disps, bars5m, expectedMove, nowMs);
    for (auto& w : all) w.Holds = holds(w, bars5m);
    std::vector<Worldline> alive, deadAll;
    for (auto& w : all) if (w.Alive) alive.push_back(w);
    for (auto& w : all) if (!w.Alive) deadAll.push_back(w);
    auto dead = dn::orderByLong(deadAll, [](const Worldline& w) { return w.DeathTs ? *w.DeathTs : 0; }, true);
    for (size_t i = 0; i < dead.size() && i < (size_t)DEAD_TAIL; i++) alive.push_back(dead[i]);
    return alive;
}

}} // namespace tlade::Worldlines
