// TLADe — the terminal's level selection and analysis field.
// C++ copy of tools/indicatorV3/calc/TLADeLevels.cs (for Sierra Chart), line for line; the C# is checked against the
// terminal and this copy against the C# (sierra/test/lvtest.cpp, viewtest.cpp).
//
// One port of these terminal sources:
//   terminal/services/chartLevels.ts     selectChartLevels, deduplicateLevels   -> Levels::chart
//   terminal/services/sessionLevels.ts   sessionArena, viewArena, selectSessionLevels, inZoneOf, systemStrikes
//   terminal/services/levelsBy.ts        levelMass, selectForView
//   terminal/services/levelTitle.ts      levelAxisTitle, isZeroGammaLevel, rankWalls, rankedWallTitle, shortSystemTitle
//   terminal/services/analysisLevels.ts  poolIndices, analysisCountFor
//   terminal/services/guideContext.ts    radarLevels, fieldLevels, fieldGeometry, buildBattlefieldArrows
// JavaScript semantics kept on purpose (as the C#): stable sorts (OrderBy), Math.round = floor(x + 0.5), first-match
// replace, insertion-ordered maps. Sets and maps keyed by a double use dn::key (.NET's equality: -0.0 == 0.0).
#include "tlade_calc.h"

#include <cstring>
#include <deque>
#include <functional>
#include <limits>
#include <unordered_map>
#include <unordered_set>

namespace tlade { namespace Levels {

static const double INF = std::numeric_limits<double>::infinity();

// ── JavaScript arithmetic ──
static double jsRound(double x) { return std::floor(x + 0.5); }
static double r2(double x) { return jsRound(x * 100) / 100; }
static int64_t K(double x) { return (int64_t)jsRound(x * 100); }

// ── small LINQ helpers ──
static std::vector<double> concat(const std::vector<double>& a, const std::vector<double>& b) { std::vector<double> o(a); o.insert(o.end(), b.begin(), b.end()); return o; }

/// Distinct() on doubles: first occurrence kept, .NET's double equality.
static std::vector<double> distinct(const std::vector<double>& a)
{
    std::unordered_set<uint64_t> seen; std::vector<double> o;
    for (double v : a) if (seen.insert(dn::key(v)).second) o.push_back(v);
    return o;
}

using DSet = std::unordered_set<uint64_t>;
static DSet setOf(const std::vector<double>& a) { DSet s; for (double v : a) s.insert(dn::key(v)); return s; }
static bool has(const DSet& s, double v) { return s.count(dn::key(v)) > 0; }

// ── levelsBy.ts ──
double levelMass(double call, double put, const std::string& by)
{
    return by == "net" ? std::fabs(call + put) : std::fabs(call) + std::fabs(put);
}

namespace { struct Picked { std::vector<double> First, Reserve; }; }

using RunFn = std::function<Picked(const std::string&, const std::vector<double>*)>;

// selectForView's uniq
static std::vector<double> uniq(const std::vector<double>& a)
{
    std::vector<int64_t> order; std::unordered_map<int64_t, double> val;
    for (double v : a) { int64_t k = K(v); if (!val.count(k)) order.push_back(k); val[k] = v; }
    std::vector<double> o; for (int64_t k : order) o.push_back(val[k]);
    return o;
}

// selectForView's settle
static std::vector<double> settle(const std::vector<double>& list, const std::vector<double>& held, double gap,
    const std::function<double(double)>& totalOf, const std::function<bool(double)>& magnetAt)
{
    std::vector<double> kept;
    for (double v : dn::orderByDescending(list, [&](double x) { return totalOf(x); }))
    {
        bool any = false;
        for (double k : concat(held, kept))
            if (std::fabs(k - v) >= 0.01 && std::fabs(k - v) <= gap && magnetAt(k) == magnetAt(v)) { any = true; break; }
        if (!any) kept.push_back(v);
    }
    std::vector<double> o;
    for (double v : list) if (dn::contains(kept, v)) o.push_back(v);
    return o;
}

static Picked selectForView(const std::string& by, const RunFn& run, double gap, const std::function<double(double)>& totalOf, const std::function<bool(double)>& magnetAt)
{
    if (by != "both") return run(by, nullptr);
    Picked t0 = run("total", nullptr); Picked n0 = run("net", nullptr);
    Picked t = run("total", &n0.First); Picked n = run("net", &t0.First);
    std::vector<double> first = settle(uniq(concat(t.First, n.First)), {}, gap, totalOf, magnetAt);
    std::unordered_set<int64_t> loaded; for (double v : first) loaded.insert(K(v));
    std::vector<double> reserveIn;
    for (double v : uniq(concat(t.Reserve, n.Reserve))) if (!loaded.count(K(v))) reserveIn.push_back(v);
    Picked p; p.First = first; p.Reserve = settle(reserveIn, first, gap, totalOf, magnetAt);
    return p;
}

// ── levelTitle.ts ──
bool isZeroGammaLabel(const std::string& label)
{
    std::string u = dn::upper(label);
    return dn::contains(u, "ZERO") || dn::contains(u, "ZG");
}

static std::string axisTitle(const GexWall& w) { return w.Label + (w.Spring ? " !S!" : ""); }

/// new Regex(pattern, IgnoreCase).Replace(s, with, 1) for a literal ASCII pattern (every pattern here is plain words).
static std::string replaceFirst(const std::string& s, const char* pattern, const std::string& with)
{
    std::string us = dn::upper(s), up = dn::upper(pattern);
    size_t at = us.find(up);
    if (at == std::string::npos) return s;
    return s.substr(0, at) + with + s.substr(at + up.size());
}

static std::string rankedWallTitle(const std::string& title, opti rank, bool max)
{
    if (max) return replaceFirst(replaceFirst(title, "Call Wall", "Max CW"), "Put Wall", "Max PW");
    std::string n = rank && *rank != 0 ? " " + std::to_string(*rank) : "";
    return replaceFirst(replaceFirst(title, "Call Wall", "CW" + n), "Put Wall", "PW" + n);
}

std::string shortSystemTitle(std::string t)
{
    t = replaceFirst(t, "ZERO GAMMA", "ZG"); t = replaceFirst(t, "Max Pain", "MP"); t = replaceFirst(t, "Delta Flip", "DF");
    t = replaceFirst(t, "Charm Magnet", "CM"); t = replaceFirst(t, "Vol High", "VH"); return replaceFirst(t, "Vol Low", "VL");
}

static const char* wallKind(const GexWall& w)
{
    std::string u = dn::upper(w.Label);
    return dn::contains(u, "CALL WALL") ? "CW" : dn::contains(u, "PUT WALL") ? "PW" : nullptr;
}

// ── sessionLevels.ts ──
std::optional<Arena> sessionArena(const SystemLevels& s, const LevelRules& R)
{
    bool globex = s.EmHigh && s.EmLow && *s.EmHigh > *s.EmLow;
    bool rth = s.EmHighRth && s.EmLowRth && *s.EmHighRth > *s.EmLowRth;
    if (!globex && !rth) return std::nullopt;
    double em = globex ? *s.EmHigh - *s.EmLow : *s.EmHighRth - *s.EmLowRth;
    double hi = std::max(globex ? *s.EmHigh : -INF, rth ? *s.EmHighRth : -INF);
    double lo = std::min(globex ? *s.EmLow : INF, rth ? *s.EmLowRth : INF);
    Arena a; a.Lo = lo - em * R.ArenaBufferEm; a.Hi = hi + em * R.ArenaBufferEm; a.Step = em * R.ReserveStepEm;
    return a;
}

std::optional<Arena> viewArena(const SystemLevels& s, optd spot, optd rangePct, const LevelRules& R)
{
    auto arena = sessionArena(s, R);
    if (!rangePct || !(spot && *spot > 0)) return arena;
    double half = *spot * *rangePct / 100;
    Arena a; a.Lo = *spot - half; a.Hi = *spot + half; a.Step = arena ? arena->Step : half / 2;
    return a;
}

static bool inZoneOf(double strike, const std::vector<double>& others, double gap)
{
    for (double o : others) if (std::fabs(o - strike) >= 0.01 && std::fabs(o - strike) <= gap) return true;
    return false;
}

static std::vector<double> systemStrikes(const SystemLevels& s)
{
    std::vector<double> o;
    for (const optd* v : { &s.ZeroGamma, &s.MaxPain, &s.EmHigh, &s.EmLow, &s.EmHighRth, &s.EmLowRth, &s.VolBandHigh, &s.VolBandLow })
        if (*v) o.push_back(**v);
    return o;
}

namespace { struct SW { double Strike, Mass; }; }

/// selectSessionLevels with `extra` empty (the chart and the analysis never pass the profile's strikes).
static Picked selectSession(const std::vector<SW>& walls, double spot, int perSide, const std::optional<Arena>& arena, optd rHigh, optd rLow,
    const std::vector<double>& firstWalls, const std::vector<double>* gateLevels, const LevelRules& R)
{
    double gap = R.ZoneGap; int fillBands = R.FillBands;
    std::vector<SW> inside;
    if (arena) { for (auto& w : walls) if (w.Strike >= arena->Lo && w.Strike <= arena->Hi) inside.push_back(w); }
    else inside = walls;
    std::vector<double> takenOrder; DSet taken;
    auto take = [&](const std::vector<SW>& list, int n)
    {
        std::vector<double> o;
        for (auto& w : dn::orderByDescending(list, [](const SW& x) { return x.Mass; }))
        {
            if ((int)o.size() >= n) break;
            if (has(taken, w.Strike)) continue;
            bool near = false;
            for (double t : takenOrder) if (std::fabs(t - w.Strike) <= gap) { near = true; break; }
            if (!near) for (double t : firstWalls) if (std::fabs(t - w.Strike) <= gap) { near = true; break; }
            if (near) continue;
            taken.insert(dn::key(w.Strike)); takenOrder.push_back(w.Strike); o.push_back(w.Strike);
        }
        return o;
    };
    std::vector<SW> upIn, dnIn;
    for (auto& w : inside) if (w.Strike >= spot) upIn.push_back(w);
    std::vector<double> up = take(upIn, perSide);
    for (auto& w : inside) if (w.Strike < spot) dnIn.push_back(w);
    std::vector<double> dn_ = take(dnIn, perSide);
    if (!arena) { Picked p; p.First = concat(up, dn_); return p; }

    const std::vector<SW>& pool = walls;
    // fill(up, 1); fill(dn, -1);
    for (int f = 0; f < 2; f++)
    {
        std::vector<double>& side = f == 0 ? up : dn_; int sign = f == 0 ? 1 : -1;
        for (int k = 1; k <= fillBands && (int)side.size() < perSide && arena->Step > 0; k++)
        {
            double edge = sign > 0 ? arena->Hi : arena->Lo;
            std::vector<SW> band;
            for (auto& w : pool) { double d = sign * (w.Strike - edge); if (d > (k - 1) * arena->Step && d <= k * arena->Step && (sign > 0 ? w.Strike >= spot : w.Strike < spot)) band.push_back(w); }
            auto got = take(band, std::min(R.ReserveWalls, perSide - (int)side.size()));
            side.insert(side.end(), got.begin(), got.end());
        }
    }
    Picked res; res.First = concat(up, dn_);
    double buffer = arena->Step * (R.ArenaBufferEm / R.ReserveStepEm);
    // extend("up"); extend("down");
    for (int dirI = 0; dirI < 2; dirI++)
    {
        bool down = dirI == 1;
        int sign = down ? -1 : 1;
        optd seen = down ? rLow : rHigh;
        double ext = seen ? (sign > 0 ? std::max(*seen, spot) : std::min(*seen, spot)) : spot;
        double edge = down ? arena->Lo + buffer : arena->Hi - buffer;
        for (int k = 0; k < 12; k++)
        {
            std::vector<double> sideIn;
            for (double v : distinct(concat(takenOrder, gateLevels ? *gateLevels : std::vector<double>())))
                if (down ? v < spot : v >= spot) sideIn.push_back(v);
            auto side = dn::orderBy(sideIn, [&](double v) { return sign * v; });
            double gate = side.size() >= 2 ? side[side.size() - 2] : side.size() == 1 ? side[0] : edge;
            bool touched = sign * (ext - gate) >= 0;
            bool pastEm = fillBands == 0 && k == 0 && sign * (ext - edge) > 0;
            if (!touched && !pastEm) break;
            double outer = !side.empty() ? side[side.size() - 1] : (sign * (spot - edge) > 0 ? spot : edge);
            std::vector<SW> band;
            for (auto& w : pool) if (sign * (w.Strike - outer) > 0 && sign * (w.Strike - outer) <= arena->Step) band.push_back(w);
            auto got = take(band, std::min(R.ReserveWalls, perSide));
            if (got.empty()) break;
            res.Reserve.insert(res.Reserve.end(), got.begin(), got.end());
        }
    }
    return res;
}

// ── chartLevels.ts ──
namespace { struct Entry { double Strike = 0; std::string Label, Color; opts Display; double LineWidth = 0; int LineStyle = 0; }; }

static bool isSystemLabel(const std::string& l)
{
    static const char* xs[] = { "ZERO GAMMA", "Max Pain", "Delta Flip", "EM High Globex", "EM Low Globex", "EM High RTH", "EM Low RTH", "Vol High", "Vol Low" };
    for (auto x : xs) if (l == x) return true;
    return false;
}
static bool isPaLabel(const std::string& l)
{
    static const char* xs[] = { "PDH", "PDL", "PWH", "PWL", "PMH", "PML" };
    for (auto x : xs) if (l == x) return true;
    return false;
}

std::vector<GexWall> withBand(const LevelPayload& p)
{
    if (p.Band.empty()) return p.Walls;
    std::unordered_set<int64_t> at; for (auto& w : p.Walls) at.insert(K(w.Strike));
    std::vector<GexWall> o(p.Walls);
    for (auto& b : p.Band) if (!at.count(K(b.Strike))) o.push_back(b);
    return o;
}

ChartSelection chart(const LevelPayload& p, const LevelVisibility& vis, int levelCount, const std::string& levelsBy, optd rangeHigh, optd rangeLow,
    optd rangePct, int userLineStyle, const std::string& skinBull, const std::string& skinBear)
{
    const LevelRules& R = p.Rules; const SystemLevels& sys = p.System;
    std::vector<GexWall> levels = withBand(p);
    optd filterSpot = p.Spot;

    // deduplicateLevels
    std::deque<Entry> store;   // the entries (stable addresses: the C#'s references)
    std::vector<double> order; std::unordered_map<uint64_t, Entry*> map;
    auto set = [&](double s, Entry e)
    {
        e.Strike = s; store.push_back(e);
        if (!map.count(dn::key(s))) order.push_back(s);
        map[dn::key(s)] = &store.back();
    };
    auto mk = [](const char* label, const std::string& color, double w, int style) { Entry e; e.Label = label; e.Color = color; e.LineWidth = w; e.LineStyle = style; return e; };
    bool rthEm = sys.EmHighRth || sys.EmLowRth;
    std::string preEmColor = rthEm ? "#6d5b9c" : "#8b5cf6"; double preEmWidth = rthEm ? 1 : 2;
    if (vis.ZeroGamma && sys.ZeroGamma) set(*sys.ZeroGamma, mk("ZERO GAMMA", "#ffffff", 2, userLineStyle));
    if (vis.MaxPain && sys.MaxPain) set(*sys.MaxPain, mk("Max Pain", "#ef4444", 2, userLineStyle));
    if (vis.DeltaFlip && sys.DeltaFlip) set(*sys.DeltaFlip, mk("Delta Flip", "#f59e0b", 2, userLineStyle));
    if (vis.Em && sys.EmHigh) set(*sys.EmHigh, mk("EM High Globex", preEmColor, preEmWidth, userLineStyle));
    if (vis.Em && sys.EmLow) set(*sys.EmLow, mk("EM Low Globex", preEmColor, preEmWidth, userLineStyle));
    if (vis.Em && sys.EmHighRth) set(*sys.EmHighRth, mk("EM High RTH", "#8b5cf6", 2, userLineStyle));
    if (vis.Em && sys.EmLowRth) set(*sys.EmLowRth, mk("EM Low RTH", "#8b5cf6", 2, userLineStyle));
    if (vis.VolBands && sys.VolBandHigh) set(*sys.VolBandHigh, mk("Vol High", "#94a3b8", 1, userLineStyle));
    if (vis.VolBands && sys.VolBandLow) set(*sys.VolBandLow, mk("Vol Low", "#94a3b8", 1, userLineStyle));
    for (auto& level : levels)
    {
        double s = level.Strike;
        if (isZeroGammaLabel(level.Label)) continue;
        auto hit = map.find(dn::key(s));
        if (hit != map.end()) { Entry* held = hit->second; held->Display = (held->Display ? *held->Display : held->Label) + " \xC2\xB7 " + axisTitle(level); continue; }
        std::string lbl = dn::upper(level.Label);
        std::string color = "#9ca3af";
        if (dn::contains(lbl, "CALL WALL") || dn::contains(lbl, "CW")) color = skinBear;
        else if (dn::contains(lbl, "PUT WALL") || dn::contains(lbl, "PW")) color = skinBull;
        else if (dn::contains(lbl, "MAGNET") || dn::contains(lbl, "MAG")) color = "#4ade80";
        else if (level.State == "resistance") color = skinBear;
        else if (level.State == "support") color = skinBull;
        Entry e; e.Label = axisTitle(level); e.Color = color; e.LineWidth = 1; e.LineStyle = userLineStyle;
        set(s, e);
    }
    std::vector<Entry*> allLevels; for (double s : order) allLevels.push_back(map[dn::key(s)]);

    double currentSpot = filterSpot && *filterSpot != 0 ? *filterSpot : 0;
    int halfCount = (int)std::ceil(levelCount / 2.0);
    std::vector<Entry*> systemPA, gexOnly;
    for (auto* l : allLevels) if (isSystemLabel(l->Label) || isPaLabel(l->Label)) systemPA.push_back(l);
    for (auto* l : allLevels) if (!isSystemLabel(l->Label) && !isPaLabel(l->Label)) gexOnly.push_back(l);
    std::unordered_map<uint64_t, const GexWall*> rawAt;
    for (auto& l : levels) rawAt[dn::key(l.Strike)] = &l;
    auto raw = [&](double s) -> const GexWall* { auto it = rawAt.find(dn::key(s)); return it == rawAt.end() ? nullptr : it->second; };

    auto firstStrike = [&](optd o) -> optd
    {
        if (!o) return std::nullopt;
        for (auto& l : levels) if (std::fabs(l.Strike - *o) < 0.01) return l.Strike;
        return *o;
    };
    optd pw1 = firstStrike(sys.PutWall1), cw1 = firstStrike(sys.CallWall1);
    auto isFirst = [&](double s) { return (pw1 && s == *pw1) || (cw1 && s == *cw1); };
    std::vector<Entry*> firstWalls;
    for (auto* l : gexOnly) if (isFirst(l->Strike)) firstWalls.push_back(l);
    struct FDef { optd s; const char* label; std::string color; };
    for (auto& f : { FDef{ pw1, "Put Wall", skinBull }, FDef{ cw1, "Call Wall", skinBear } })
    {
        if (!f.s) continue;
        bool any = false; for (auto* l : allLevels) if (l->Strike == *f.s) { any = true; break; }
        if (any) continue;
        Entry e; e.Strike = *f.s; e.Label = f.label; e.Color = f.color; e.LineWidth = 1; e.LineStyle = 0;
        store.push_back(e); firstWalls.push_back(&store.back());
    }

    auto arena = viewArena(sys, filterSpot, rangePct, R);
    std::vector<double> firstList; if (pw1) firstList.push_back(*pw1); if (cw1) firstList.push_back(*cw1);
    std::vector<Entry*> sel; for (auto* l : gexOnly) if (!isFirst(l->Strike)) sel.push_back(l);
    RunFn run = [&](const std::string& by, const std::vector<double>* gate)
    {
        std::vector<SW> ws;
        for (auto* l : sel) { const GexWall* rw = raw(l->Strike); ws.push_back(SW{ l->Strike, rw ? levelMass(rw->Call, rw->Put, by) : 0 }); }
        return selectSession(ws, currentSpot, halfCount, arena, rangeHigh, rangeLow, firstList, gate, R);
    };
    Picked picked = selectForView(levelsBy, run, R.AdjacentGap,
        [&](double s) { const GexWall* rw = raw(s); return rw ? levelMass(rw->Call, rw->Put, "total") : 0; },
        [&](double s) { const GexWall* rw = raw(s); return rw && rw->IsBalanced; });
    DSet firstSet = setOf(picked.First);
    DSet newAt = setOf(picked.Reserve);
    std::vector<Entry*> gexAbove, gexBelow, gexReserve;
    for (auto* l : gexOnly) if (has(firstSet, l->Strike) && l->Strike >= currentSpot) gexAbove.push_back(l);
    for (auto* l : gexOnly) if (has(firstSet, l->Strike) && l->Strike < currentSpot) gexBelow.push_back(l);
    for (double s : picked.Reserve)
    {
        Entry* hit = nullptr;
        for (auto* l : gexOnly) if (l->Strike == s) { hit = l; break; }
        if (!hit) throw std::runtime_error("Sequence contains no matching element");
        gexReserve.push_back(hit);
    }

    std::unordered_map<uint64_t, std::string> kindAt;
    for (auto& l : levels) kindAt[dn::key(l.Strike)] = l.Label;
    for (auto* l : firstWalls) if (!kindAt.count(dn::key(l->Strike))) kindAt[dn::key(l->Strike)] = l->Label;
    for (auto* l : gexReserve) if (!kindAt.count(dn::key(l->Strike))) kindAt[dn::key(l->Strike)] = l->Label;
    auto switchedOff = [&](const Entry* l)
    {
        auto it = kindAt.find(dn::key(l->Strike));
        if (it == kindAt.end()) return false;
        return (it->second == "Call Wall" && !vis.CallWall) || (it->second == "Put Wall" && !vis.PutWall);
    };
    std::vector<Entry*> loadedEntries;
    for (auto* v : { &firstWalls, &gexAbove, &gexBelow, &gexReserve }) loadedEntries.insert(loadedEntries.end(), v->begin(), v->end());
    std::vector<Entry*> filtered;
    for (auto* l : loadedEntries) if (!switchedOff(l)) filtered.push_back(l);
    filtered.insert(filtered.end(), systemPA.begin(), systemPA.end());

    std::unordered_map<uint64_t, const GexWall*> wallAt;
    for (auto& l : levels) if (!isZeroGammaLabel(l.Label)) wallAt[dn::key(l.Strike)] = &l;
    auto wall = [&](double s) -> const GexWall* { auto it = wallAt.find(dn::key(s)); return it == wallAt.end() ? nullptr : it->second; };
    std::vector<double> loadedAt; for (auto* l : loadedEntries) loadedAt.push_back(l->Strike);
    DSet yielded;
    for (auto* l : systemPA) if (wall(l->Strike) && !isFirst(l->Strike) && inZoneOf(l->Strike, loadedAt, R.ZoneGap)) yielded.insert(dn::key(l->Strike));
    std::vector<const GexWall*> loadedWalls;
    {
        std::vector<Entry*> lwIn;
        for (auto* v : { &gexAbove, &gexBelow, &gexReserve }) lwIn.insert(lwIn.end(), v->begin(), v->end());
        for (auto* l : systemPA) if (!has(yielded, l->Strike)) lwIn.push_back(l);
        for (auto* l : lwIn) if (const GexWall* w = wall(l->Strike)) loadedWalls.push_back(w);
    }

    // rankWalls over the loaded walls but the Max ones; the published PW 1 / CW 1 are always 'max'.
    std::unordered_map<uint64_t, int> ranks;
    for (const char* kind : { "CW", "PW" })
    {
        int i = 0;
        std::vector<const GexWall*> ofKind;
        for (auto* w : loadedWalls) { const char* wk = wallKind(*w); if (!isFirst(w->Strike) && wk && std::strcmp(wk, kind) == 0) ofKind.push_back(w); }
        for (auto* w : dn::orderByDescending(ofKind, [](const GexWall* x) { return std::fabs(x->Call + x->Put); }))
            ranks[dn::key(w->Strike)] = ++i;
    }

    std::vector<double> lkIn;
    for (auto* f : firstWalls) lkIn.push_back(r2(f->Strike));
    for (auto* w : loadedWalls) lkIn.push_back(r2(w->Strike));
    std::vector<double> loadedKey = dn::orderBy(distinct(lkIn), [](double v) { return v; });

    auto nameOf = [&](const Entry* l) { return has(yielded, l->Strike) ? l->Label : (l->Display ? *l->Display : l->Label); };
    auto titleOf = [&](const Entry* l)
    {
        auto it = ranks.find(dn::key(l->Strike));
        return rankedWallTitle(shortSystemTitle(nameOf(l)), it != ranks.end() ? opti(it->second) : std::nullopt, isFirst(l->Strike));
    };
    DSet topLoaded;
    for (const char* kind : { "Call Wall", "Put Wall" })
    {
        bool found = false; double bestS = 0, bestR = 0;
        std::vector<Entry*> lst;
        for (auto* v : { &gexAbove, &gexBelow, &gexReserve }) lst.insert(lst.end(), v->begin(), v->end());
        for (auto* l : lst)
        {
            const GexWall* w = wall(l->Strike);
            if (!w || w->Label != kind) continue;
            auto it = ranks.find(dn::key(w->Strike));
            double rr = it != ranks.end() && !isFirst(w->Strike) ? (double)it->second : INF;
            if (!found || dn::compare(rr, bestR) < 0) { bestS = w->Strike; bestR = rr; found = true; }   // OrderBy(x => x.r).FirstOrDefault()
        }
        if (found) topLoaded.insert(dn::key(bestS));
    }

    ChartSelection outSel; outSel.LoadedStrikes = loadedKey;
    for (auto* level : filtered)
    {
        bool top = has(topLoaded, level->Strike) && !isSystemLabel(level->Label) && !isPaLabel(level->Label);
        bool max = isFirst(level->Strike);
        ChartLine line;
        line.Price = level->Strike; line.Color = level->Color; line.LineWidth = level->LineWidth;
        line.LineStyle = max ? 2 : top ? 0 : level->LineStyle;
        line.Title = has(newAt, level->Strike) ? titleOf(level) + " \xC2\xB7 NEW" : titleOf(level);
        outSel.Lines.push_back(line);
    }
    return outSel;
}

// ── analysisLevels.ts ──
int analysisCountFor(int displayCount)
{
    static const int AnalysisCounts[] = { 2, 4, 6, 10, 16, 20 };
    int best = AnalysisCounts[0];
    for (int c : AnalysisCounts) if (c <= displayCount) best = c;
    return best;
}

static std::vector<RadarLevelP> takeN(const std::vector<RadarLevelP>& sorted, int n)
{
    return std::vector<RadarLevelP>(sorted.begin(), sorted.begin() + std::max(0, std::min(n, (int)sorted.size())));
}

static std::vector<RadarLevelP> poolOf(const std::vector<RadarLevelP>& levels, double spot, optd volLow, int perSide)
{
    // poolIndices; the radar levels carry no Zero Gamma (filtered out before) and a finite strike.
    std::vector<RadarLevelP> aboveIn, belowIn;
    for (auto& l : levels) if (l->Strike >= spot) aboveIn.push_back(l);
    for (auto& l : levels) if (l->Strike < spot) belowIn.push_back(l);
    auto mass = [](const RadarLevelP& l) { return l->Mass; };
    std::vector<RadarLevelP> o = takeN(dn::orderByDescending(aboveIn, mass), perSide);
    auto b = takeN(dn::orderByDescending(belowIn, mass), perSide);
    o.insert(o.end(), b.begin(), b.end());
    if (volLow)
    {
        bool any = false; for (auto& l : o) if (l->Strike < *volLow) { any = true; break; }
        if (!any)
        {
            std::vector<RadarLevelP> under; for (auto& l : levels) if (l->Strike < *volLow) under.push_back(l);
            auto sorted = dn::orderByDescending(under, mass);
            if (!sorted.empty()) o.push_back(sorted[0]);
        }
    }
    return o;
}

// ── guideContext.ts: radarLevels ──
static RadarLevelP mapLevel(const GexWall& l, const std::string& levelsBy)
{
    double callAbs = std::fabs(l.Call), putAbs = std::fabs(l.Put);
    const char* type = isZeroGammaLabel(l.Label) ? "ZG" : callAbs + putAbs < 1e6 ? "MAGNET" : l.IsBalanced ? "MAGNET" : "WALL";
    auto r = std::make_shared<RadarLevel>();
    r->Strike = l.Strike; r->Type = type;
    r->Label = r->Type == "MAGNET" ? "Magnet" : (callAbs >= putAbs ? "Call Wall" : "Put Wall");
    r->Mass = levelMass(l.Call, l.Put, levelsBy == "net" ? "net" : "total"); r->Net = levelMass(l.Call, l.Put, "net"); r->Tot = levelMass(l.Call, l.Put, "total");
    r->Side = callAbs >= putAbs ? "call" : "put"; r->HoldV2 = l.HoldV2; r->BreakV2 = l.BreakV2;
    return r;
}

static bool nearD(double a, double b) { return std::fabs(a - b) < 0.01; }

std::optional<Radar> radarLevels(const LevelPayload& p, int levelCount, const std::string& levelsBy, optd liveSpot, optd rangeHigh, optd rangeLow, optd rangePct)
{
    const LevelRules& R = p.Rules; const SystemLevels& sgl = p.System;
    if (p.Walls.empty()) return std::nullopt;
    optd spotV = liveSpot ? liveSpot : p.Spot;
    std::vector<RadarLevelP> mapped;
    for (auto& w : p.Walls) { auto x = mapLevel(w, levelsBy); if (x->Type != "ZG") mapped.push_back(x); }
    std::vector<RadarLevelP> mappedBand;
    for (auto& w : p.Band)
    {
        auto x = mapLevel(w, levelsBy);
        if (x->Type == "ZG") continue;
        bool any = false; for (auto& m : mapped) if (std::fabs(m->Strike - x->Strike) < 0.01) { any = true; break; }
        if (!any) mappedBand.push_back(x);
    }
    auto arena = viewArena(sgl, p.Spot, rangePct, R);
    std::vector<RadarLevelP> candidates;
    if (arena) { for (auto& l : mapped) if (l->Strike >= arena->Lo && l->Strike <= arena->Hi) candidates.push_back(l); }
    else candidates = mapped;
    int analysisCount = analysisCountFor(levelCount);
    std::vector<RadarLevelP> pool = !spotV ? takeN(dn::orderByDescending(candidates, [](const RadarLevelP& l) { return l->Mass; }), analysisCount * 2)
        : poolOf(candidates, *spotV, sgl.VolBandLow, analysisCount);
    if (pool.empty()) return std::nullopt;
    Radar rl; rl.Pool = pool; rl.Spot = spotV;
    if (!p.Spot) return rl;   // no snapshot spot: the terminal's `loaded` is undefined

    double snapSpot = *p.Spot;
    std::vector<double> pinnedAt = systemStrikes(sgl);
    if (sgl.PutWall1) pinnedAt.push_back(*sgl.PutWall1);
    if (sgl.CallWall1) pinnedAt.push_back(*sgl.CallWall1);
    auto isPinned = [&](double s) { for (double x : pinnedAt) if (nearD(x, s)) return true; return false; };
    std::vector<RadarLevelP> withBandL(mapped); withBandL.insert(withBandL.end(), mappedBand.begin(), mappedBand.end());
    std::vector<RadarLevelP> pinned, rest;
    for (auto& l : withBandL) if (isPinned(l->Strike)) pinned.push_back(l);
    for (auto& l : withBandL) if (!isPinned(l->Strike)) rest.push_back(l);
    std::vector<double> firstAt; if (sgl.PutWall1) firstAt.push_back(*sgl.PutWall1); if (sgl.CallWall1) firstAt.push_back(*sgl.CallWall1);
    int perSide = (int)std::ceil(levelCount / 2.0);
    RunFn run = [&](const std::string& by, const std::vector<double>* gate)
    {
        std::vector<SW> ws;
        for (auto& l : rest) ws.push_back(SW{ l->Strike, by == "net" ? l->Net : l->Tot });
        return selectSession(ws, snapSpot, perSide, arena, rangeHigh, rangeLow, firstAt, gate, R);
    };
    auto firstOrDefault = [&](double s) -> RadarLevelP { for (auto& x : rest) if (x->Strike == s) return x; return nullptr; };
    Picked picked = selectForView(levelsBy, run, R.AdjacentGap,
        [&](double s) { auto l = firstOrDefault(s); return l ? l->Tot : 0; },
        [&](double s) { auto l = firstOrDefault(s); return l && l->Type == "MAGNET"; });
    auto byStrike = [&](double s)
    {
        auto l = firstOrDefault(s);
        if (!l) throw std::runtime_error("Sequence contains no matching element");
        return l;
    };
    std::vector<double> loadedAt = concat(concat(picked.First, picked.Reserve), firstAt);
    std::vector<RadarLevelP> pinnedKept;
    for (auto& l : pinned)
    {
        bool first = false; for (double f : firstAt) if (nearD(f, l->Strike)) { first = true; break; }
        if (first || !inZoneOf(l->Strike, loadedAt, R.ZoneGap)) pinnedKept.push_back(l);
    }
    std::vector<double> counted = concat(picked.First, picked.Reserve);
    if (arena)
    {
        std::vector<double> far;
        for (double f : firstAt)
        {
            bool anyGe = false, anyLe = false;
            for (double k : counted) { if (k >= f) anyGe = true; if (k <= f) anyLe = true; }
            if ((f > arena->Hi && !anyGe) || (f < arena->Lo && !anyLe)) far.push_back(f);
        }
        rl.FarFirst = far;
    }
    std::vector<RadarLevelP> loaded(pinnedKept);
    for (double s : picked.First) loaded.push_back(byStrike(s));
    for (double s : picked.Reserve) loaded.push_back(byStrike(s));
    rl.Loaded = loaded;
    return rl;
}

// ── guideContext.ts: fieldLevels, fieldGeometry, buildBattlefieldArrows ──
static std::vector<RadarLevelP> fieldLevels(const std::vector<RadarLevelP>& loaded, const LevelRules& R)
{
    std::vector<RadarLevelP> kept;
    for (auto& l : dn::orderByDescending(loaded, [](const RadarLevelP& x) { return x->Tot; }))
    {
        bool any = false;
        for (auto& k : kept) if (std::fabs(k->Strike - l->Strike) >= 0.01 && std::fabs(k->Strike - l->Strike) <= R.AdjacentGap) { any = true; break; }
        if (!any) kept.push_back(l);
    }
    std::vector<RadarLevelP> o;
    for (auto& l : loaded) { for (auto& k : kept) if (k.get() == l.get()) { o.push_back(l); break; } }   // reference equality, as the C# class
    return o;
}

static FieldArrow arrow(const char* kind, double from, double to) { FieldArrow a; a.Kind = kind; a.From = from; a.To = to; return a; }

// buildBattlefieldArrows' chain (a closure over arrows, loaded, far, minGap, minTarget in the C#)
static void chain(std::vector<FieldArrow>& arrows, const std::vector<RadarLevelP>& loaded, const DSet& far, double minGap, double minTarget,
    const std::string& dir, double anchor, optd bound, optd reclaimTo, optd cap)
{
    bool upDir = dir == "up";
    auto within = [&](double s) { return !bound || (upDir ? s <= *bound : s >= *bound); };
    std::vector<double> beyond;
    for (auto& l : loaded) if ((upDir ? l->Strike > anchor : l->Strike < anchor) && within(l->Strike)) beyond.push_back(r2(l->Strike));
    std::vector<double> notFar; for (double x : beyond) if (!has(far, x)) notFar.push_back(x);
    std::vector<double> targets = distinct(notFar);
    double prev = anchor;
    double stageEps = minGap * 0.2;
    auto sorted = upDir ? dn::orderBy(targets, [](double x) { return x; }) : dn::orderByDescending(targets, [](double x) { return x; });
    for (double pp : sorted)
    {
        if (std::fabs(pp - prev) < stageEps) continue;
        if (reclaimTo && prev == anchor && pp <= *reclaimTo) { prev = pp; continue; }
        bool reclaim = reclaimTo && prev != anchor && prev <= *reclaimTo && (!cap || prev < *cap);
        double to = reclaim && cap && pp > *cap ? *cap : pp;
        if (std::fabs(to - prev) >= minTarget - 0.01) arrows.push_back(arrow(reclaim ? "reclaim" : dir.c_str(), prev, to));
        prev = pp;
    }
    optd end = cap ? cap : bound;
    if (reclaimTo && end && prev != anchor && *end - prev >= minTarget - 0.01 && (!bound || prev < *bound - 0.01))
        arrows.push_back(arrow("reclaim", prev, *end));
}

std::optional<Field> battlefieldArrows(const LevelPayload& p, const std::optional<Radar>& rl, optd liveSpot, optd dayHigh, optd dayLow)
{
    const LevelRules& R = p.Rules;
    if (!rl || rl->Pool.empty()) return std::nullopt;
    // The ratio of the display scale to the published one: 1 on ES/NQ, where both spots are the live price.
    optd ctxSpot = liveSpot ? liveSpot : p.Spot;
    double factor = (ctxSpot && *ctxSpot != 0 && rl->Spot && *rl->Spot != 0) ? *rl->Spot / *ctxSpot : 1;
    if (!p.System.VolBandHigh || !p.System.VolBandLow) return std::nullopt;
    double volHi = *p.System.VolBandHigh * factor, volLo = *p.System.VolBandLow * factor;
    optd zeroGamma = p.System.ContextZeroGamma ? optd(*p.System.ContextZeroGamma * factor) : std::nullopt;
    double spot = rl->Spot ? *rl->Spot : 0;
    auto loaded = fieldLevels(rl->Loaded, R);
    double minGap = spot * 0.002, snapWin = spot * 0.003;
    std::vector<double> strikeCandidates;
    for (auto& l : rl->Pool) if (l->Strike > 0) strikeCandidates.push_back(l->Strike);
    auto snapToStrike = [&](double edge)
    {
        std::vector<double> nearIn;
        for (double s : strikeCandidates) if (std::fabs(s - edge) <= snapWin) nearIn.push_back(s);
        auto nearS = dn::orderBy(nearIn, [&](double s) { return std::fabs(s - edge); });
        return !nearS.empty() ? nearS[0] : edge;
    };
    double gLo = snapToStrike(volLo), gHi = snapToStrike(volHi);
    if (gLo > gHi) std::swap(gLo, gHi);
    if (gHi - gLo < minGap) { gLo = volLo; gHi = volHi; }
    double curHi = dayHigh ? *dayHigh : spot, curLo = dayLow ? *dayLow : spot;

    std::vector<FieldArrow> arrows;
    bool merged = dayHigh && dayLow && std::fabs(curHi - gHi) < 1 && std::fabs(curLo - gLo) < 1;
    arrows.push_back(arrow("range", gLo, gHi));
    if (!merged && dayHigh && dayLow && curHi > curLo) arrows.push_back(arrow("daily", curLo, curHi));

    DSet far; for (double f : rl->FarFirst) far.insert(dn::key(r2(f)));
    double minTarget = std::min(R.MinTargetPts, spot * R.MinTargetPct);
    bool confirmedNeg = spot < volLo;
    std::vector<double> reentryIn;
    for (auto& l : loaded) if (l->Strike > spot && l->Strike >= gLo) reentryIn.push_back(l->Strike);
    auto reentryL = dn::orderBy(reentryIn, [](double s) { return s; });
    if (confirmedNeg) chain(arrows, loaded, far, minGap, minTarget, "up", spot, !reentryL.empty() ? reentryL[0] : gLo, curHi, zeroGamma);
    chain(arrows, loaded, far, minGap, minTarget, "up", std::max(gHi, curHi), std::nullopt, std::nullopt, std::nullopt);
    chain(arrows, loaded, far, minGap, minTarget, "down", std::min(gLo, curLo), std::nullopt, std::nullopt, std::nullopt);

    Field field; field.GLo = gLo; field.GHi = gHi; field.CurLo = curLo; field.CurHi = curHi; field.Arrows = arrows;
    if (dayHigh && dayLow && curHi > curLo)
    {
        const double eps = 0.01;
        std::vector<double> r2s; for (auto& l : loaded) r2s.push_back(r2(l->Strike));
        std::vector<double> insideIn;
        for (double s : distinct(r2s)) if (s > curLo + eps && s < curHi - eps) insideIn.push_back(s);
        auto inside = dn::orderBy(insideIn, [](double s) { return s; });
        double minStage = minTarget, top = curHi, bottom = curLo;
        std::vector<FieldArrow> rest;
        for (auto& a : arrows)
        {
            if (a.Kind == "range" || a.Kind == "daily") { rest.push_back(a); continue; }
            double lo = std::min(a.From, a.To), hi = std::max(a.From, a.To);
            if (lo >= curLo - eps && hi <= curHi + eps) continue;
            if (a.Kind != "down" && lo < curHi - eps)
            {
                if (hi - curHi >= minStage - 0.01) rest.push_back(arrow("up", curHi, hi)); else top = std::max(top, hi);
                continue;
            }
            if (a.Kind == "down" && hi > curLo + eps)
            {
                if (curLo - lo >= minStage - 0.01) rest.push_back(arrow(a.Kind.c_str(), curLo, lo)); else bottom = std::min(bottom, lo);
                continue;
            }
            rest.push_back(a.Kind == "reclaim" ? arrow("up", a.From, a.To) : a);
        }
        std::vector<double> edges; edges.push_back(bottom); edges.insert(edges.end(), inside.begin(), inside.end()); edges.push_back(top);
        for (size_t i = 0; i + 1 < edges.size(); i++)
        {
            double a = edges[i], b = edges[i + 1];
            FieldArrow s = arrow("sector", a, b); s.Side = std::string(b <= spot ? "down" : a >= spot ? "up" : "mid");
            rest.push_back(s);
        }
        field.Arrows = rest;
    }
    return field;
}

// ── The payload ──
static optd num(const JVal& o, const char* k) { return MiniJson::num(&o, k); }
static std::string strOr(const JVal& o, const char* k) { const JVal* v = o.get(k); return v && v->isStr() ? *v->s : std::string(); }
static bool boolOr(const JVal& o, const char* k) { const JVal* v = o.get(k); return v && v->isBool() && v->b; }

static GexWall wallOf(const JVal& w)
{
    if (!w.isObj()) throw std::runtime_error("Unable to cast a wall to Dictionary<string, object>.");
    GexWall g;
    g.Strike = num(w, "strike").value_or(0);
    g.Label = strOr(w, "label"); g.State = strOr(w, "state");
    g.IsBalanced = boolOr(w, "isBalanced"); g.Spring = boolOr(w, "spring");
    g.Call = num(w, "callGex").value_or(0); g.Put = num(w, "putGex").value_or(0); g.HoldV2 = num(w, "holdV2"); g.BreakV2 = num(w, "breakV2");
    return g;
}

/// DateTime.TryParse(s, InvariantCulture, AdjustToUniversal | AssumeUniversal) for the ISO 8601 shapes the payload carries
/// ("2026-12-07T08:03:11.632Z"; an offset converted to UTC; no zone = UTC; a date alone = its 00:00 UTC), then
/// (long)(pub - epoch).TotalMilliseconds (ticks to ms, truncated toward zero). None when it does not parse.
optl parsePublishedAtMs(const std::string& s0)
{
    size_t b = s0.find_first_not_of(" \t\r\n"), e = s0.find_last_not_of(" \t\r\n");
    if (b == std::string::npos) return std::nullopt;
    std::string s = s0.substr(b, e - b + 1);
    auto digits = [&](size_t at, size_t n, int& out) { if (at + n > s.size()) return false; out = 0; for (size_t i = at; i < at + n; i++) { if (s[i] < '0' || s[i] > '9') return false; out = out * 10 + (s[i] - '0'); } return true; };
    int y, mo, d, h = 0, mi = 0, se = 0; int64_t ticksFrac = 0;
    if (!digits(0, 4, y) || s.size() < 10 || s[4] != '-' || !digits(5, 2, mo) || s[7] != '-' || !digits(8, 2, d)) return std::nullopt;
    if (mo < 1 || mo > 12 || d < 1 || y < 1 || d > dn::daysInMonth(y, mo)) return std::nullopt;
    size_t i = 10; int64_t offsetMin = 0;
    if (i < s.size())
    {
        if (s[i] != 'T' && s[i] != ' ') return std::nullopt;
        i++;
        if (!digits(i, 2, h) || i + 2 >= s.size() || s[i + 2] != ':' || !digits(i + 3, 2, mi)) return std::nullopt;
        i += 5;
        if (i < s.size() && s[i] == ':') { if (!digits(i + 1, 2, se)) return std::nullopt; i += 3; }
        if (i < s.size() && s[i] == '.')
        {
            i++; size_t st = i; int64_t frac = 0; int nd = 0;
            while (i < s.size() && s[i] >= '0' && s[i] <= '9') { if (nd < 7) { frac = frac * 10 + (s[i] - '0'); nd++; } i++; }
            if (i == st) return std::nullopt;
            while (nd < 7) { frac *= 10; nd++; }
            ticksFrac = frac;
        }
        if (h > 23 || mi > 59 || se > 59) return std::nullopt;
        if (i < s.size())
        {
            if (s[i] == 'Z' && i + 1 == s.size()) { }
            else if ((s[i] == '+' || s[i] == '-') )
            {
                int oh, om = 0; int sign = s[i] == '-' ? -1 : 1;
                if (!digits(i + 1, 2, oh)) return std::nullopt;
                size_t j = i + 3;
                if (j < s.size() && s[j] == ':') j++;
                if (j < s.size()) { if (!digits(j, 2, om)) return std::nullopt; j += 2; }
                if (j != s.size()) return std::nullopt;
                offsetMin = sign * (oh * 60 + om);
            }
            else return std::nullopt;
        }
    }
    int64_t ticks = (dn::daysFromCivil(y, mo, d) * 86400LL + h * 3600LL + mi * 60LL + se - offsetMin * 60LL) * 10000000LL + ticksFrac;
    return (int64_t)((double)ticks / 10000);
}

LevelPayload fromJson(const JVal& p)
{
    LevelPayload o;
    o.Ticker = strOr(p, "ticker"); o.DateId = strOr(p, "dateId"); o.SessionId = strOr(p, "sessionId"); o.Spot = num(p, "spot");
    if (const JVal* v = p.get("publishedAt")) if (v->isStr()) { auto pub = parsePublishedAtMs(*v->s); if (pub) o.PublishedAtMs = pub; }
    const JVal& s = p.at("system");
    SystemLevels& sl = o.System;
    sl.ZeroGamma = num(s, "zeroGamma"); sl.MaxPain = num(s, "maxPain"); sl.DeltaFlip = num(s, "deltaFlip"); sl.EmHigh = num(s, "emHigh"); sl.EmLow = num(s, "emLow");
    sl.EmHighRth = num(s, "emHighRth"); sl.EmLowRth = num(s, "emLowRth"); sl.VolBandHigh = num(s, "volBandHigh"); sl.VolBandLow = num(s, "volBandLow");
    sl.PutWall1 = num(s, "putWall1"); sl.CallWall1 = num(s, "callWall1"); sl.ContextZeroGamma = num(s, "contextZeroGamma");
    sl.EmRangeRth = num(s, "emRangeRth");
    if (!s.isObj()) throw std::runtime_error("Object reference not set to an instance of an object (system).");
    if (const JVal* cm = s.get("charmMagnet")) if (cm->isObj()) { sl.CharmMagnet = num(*cm, "strike"); sl.CharmMagnetKind = strOr(*cm, "tipo"); }
    for (auto& w : p.at("walls").list()) o.Walls.push_back(wallOf(w));
    if (const JVal* v = p.get("band")) if (v->isArr()) for (auto& w : *v->a) o.Band.push_back(wallOf(w));
    if (const JVal* r = p.get("rules")) if (r->isObj())
    {
        const JVal* cs = r->get("CHART_SELECTION");
        if (cs && !cs->isObj()) cs = nullptr;
        LevelRules lr;
        lr.AdjacentGap = num(*r, "ADJACENT_GAP").value_or(6); lr.ZoneGap = MiniJson::num(cs, "zoneGap").value_or(11); lr.FillBands = (int)MiniJson::num(cs, "fillBands").value_or(2);
        lr.ArenaBufferEm = num(*r, "ARENA_BUFFER_EM").value_or(0.25); lr.ReserveStepEm = num(*r, "RESERVE_STEP_EM").value_or(0.5); lr.ReserveWalls = (int)num(*r, "RESERVE_WALLS").value_or(2);
        lr.MinTargetPts = num(*r, "MIN_TARGET_PTS").value_or(10); lr.MinTargetPct = num(*r, "MIN_TARGET_PCT").value_or(0.00135);
        o.Rules = lr;
    }
    return o;
}

}} // namespace tlade::Levels
