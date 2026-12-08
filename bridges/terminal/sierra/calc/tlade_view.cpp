// TLADe terminal view — the platform-neutral half of the indicator.
// C++ copy of tools/indicatorV3/calc/TLADeView.cs (for Sierra Chart); checked against the C# (sierra/test/viewtest.cpp).
//
// What an indicator needs between the v3 payload and its own drawing code, written once (Regola #12):
//   - loading: the payload's own lists (GEX profile, walls, Quantum nodes). The HTTP call itself is the platform's
//     (the Sierra study uses WinHTTP with the same URL, header and timeout as TerminalView.Fetch);
//   - the terminal's chart and Analysis column for the chart's bars and the user's settings (Levels);
//   - the structures from the 5m bars (Worldlines, Structure);
//   - the bars themselves when a platform has no 5m series of its own: its candles bucketed to 5m, days from them.
// The C# replaces each list whole (volatile fields); here they live in one ViewState, replaced whole under a mutex.
#include "tlade_calc.h"

#include <unordered_set>

namespace tlade {

const char* TerminalView::ApiUrl = "https://europe-west1-omggex.cloudfunctions.net/indicatorData";

std::string TerminalView::tickerOf(const std::string& root0)
{
    size_t b = root0.find_first_not_of(" \t\r\n"), e = root0.find_last_not_of(" \t\r\n");
    std::string root = b == std::string::npos ? "" : dn::upper(root0.substr(b, e - b + 1));
    if (root == "ES" || root == "MES") return "SPX";
    if (root == "NQ" || root == "MNQ") return "NDX";
    return "";
}

// string.Format("{0}", x) of a MiniJson value
static std::string toStr(const JVal* o)
{
    if (!o || o->isNull()) return "";
    switch (o->t)
    {
        case JVal::Str: return *o->s;
        case JVal::Bool: return o->b ? "True" : "False";
        case JVal::Num: return dn::doubleToString(o->n);
        case JVal::Arr: return "System.Collections.Generic.List`1[System.Object]";
        case JVal::Obj: return "System.Collections.Generic.Dictionary`2[System.String,System.Object]";
        default: return "";
    }
}

// Convert.ToDouble(object) for what MiniJson yields: null → 0, a number, a bool → 1 / 0, a string parsed (invariant).
static double toDouble(const JVal& o)
{
    switch (o.t)
    {
        case JVal::Null: return 0;
        case JVal::Num: return o.n;
        case JVal::Bool: return o.b ? 1 : 0;
        case JVal::Str: return std::stod(*o.s);
        default: throw std::runtime_error("Unable to cast object to type 'System.IConvertible'.");
    }
}

std::string TerminalView::apply(const std::string& json)
{
    JVal rootV = MiniJson::parse(json);
    if (!rootV.isObj()) return "not JSON";
    // A sample file is { payload, golden }: its payload. Its golden block is the terminal's answer, not read here.
    const JVal* p = rootV.has("payload") ? rootV.get("payload") : &rootV;
    if (p && !p->isObj()) p = nullptr;
    auto v = MiniJson::num(p, "v");
    if (!v || *v != 3) return "not a v3 payload";
    std::string key = toStr(&p->at("ticker")) + "|" + toStr(&p->at("dateId")) + "|" + toStr(&p->at("sessionId")) + "|" + toStr(p->get("publishedAt"));
    auto cur = state();
    if (key == _key && cur->Payload) return "same";
    // Everything computed for the previous payload (levels, items, structures) stays until the next recompute, as the
    // C#'s fields do; what the payload brings is replaced.
    auto st = std::make_shared<ViewState>(*cur);
    st->Profile.clear(); st->NodeRows.clear(); st->HasCharmMagnet = false; st->CharmMagnet = ViewLevel();
    for (auto& o : p->at("profile").list())
    {
        auto& a = o.list();
        ViewStrike s; s.Price = toDouble(a.at(0)); s.Call = toDouble(a.at(1)); s.Put = toDouble(a.at(2));
        st->Profile.push_back(s);
    }
    std::vector<ViewWall> walls;
    for (const char* k : { "walls", "band" })
        for (auto& o : p->at(k).list())
        {
            if (!o.isObj()) throw std::runtime_error("Unable to cast a wall to Dictionary<string, object>.");
            ViewWall vw; vw.Price = MiniJson::num(&o, "strike").value_or(0); vw.HoldV2 = MiniJson::num(&o, "holdV2"); vw.Hot = std::string(k) == "walls";
            walls.push_back(vw);
        }
    // The Quantum nodes: published first, then the band file's for strikes not published (terminal/services/bandLevels.ts withBand).
    std::unordered_set<int64_t> seen;
    for (const char* k : { "nodes", "bandNodes" })
        for (auto& o : p->at(k).list())
        {
            auto& a = o.list();
            double s = toDouble(a.at(0));
            if (!seen.insert((int64_t)dn::round(s * 100)).second || !a.at(4).isNum()) continue;
            ViewNode n;
            n.Price = s; if (a.at(1).isNum()) n.LagUp = a[1].n; if (a.at(2).isNum()) n.LagDown = a[2].n;
            n.Wall = a.at(3).isStr() && *a[3].s == "REPULSOR"; n.Mass = a[4].n;
            st->NodeRows.push_back(n);
        }
    // Without it the terminal draws no H1 line at all, live or dead (ChartSection computedWorldlines).
    const JVal& sys = p->at("system");
    st->Em = MiniJson::num(sys.isObj() ? &sys : nullptr, "expectedRange").value_or(std::nan(""));
    st->Walls = walls; _pubWalls = walls;
    st->Payload = std::make_shared<LevelPayload>(Levels::fromJson(*p));
    // ChartSection.tsx charmMagnet → LWChart.tsx CHARM MAGNET LINE: orange #f97316, 2px, solid, titled
    // shortSystemTitle("Charm Magnet (<kind>)").
    optd cmS = st->Payload->System.CharmMagnet;
    if (cmS && *cmS > 0)
    {
        ViewLevel cm; cm.Price = *cmS; cm.Rgb[0] = 249; cm.Rgb[1] = 115; cm.Rgb[2] = 22; cm.Width = 2;
        const std::string& kind = st->Payload->System.CharmMagnetKind;
        cm.Title = Levels::shortSystemTitle(kind.empty() ? "Charm Magnet" : "Charm Magnet (" + kind + ")");
        st->HasCharmMagnet = true; st->CharmMagnet = cm;
    }
    _pubEmHighRth = st->Payload->System.EmHighRth; _pubEmLowRth = st->Payload->System.EmLowRth;
    _key = key;
    st->Ident = toStr(&p->at("ticker")) + " " + toStr(&p->at("dateId")) + " " + toStr(&p->at("sessionId"));
    publish(st);
    return "";
}

void TerminalView::recompute(const std::vector<Bar5>* bars, const ViewSettings& s, const std::vector<Bar5>* daily, int64_t nowMs)
{
    auto cur = state();
    if (!cur->Payload) return;
    auto st = std::make_shared<ViewState>(*cur);
    // The C# writes the anchored RTH band into the payload it holds; here into a copy, published with the rest.
    auto pp = std::make_shared<LevelPayload>(*cur->Payload);
    LevelPayload& p = *pp;
    optd live, rHi, rLo, dHi, dLo;
    if (bars && !bars->empty())
    {
        live = (*bars)[bars->size() - 1].C;
        std::string day = Structure::futuresDay((*bars)[bars->size() - 1].T);
        for (auto& b : *bars)
        {
            if (p.PublishedAtMs && b.T >= *p.PublishedAtMs)
            { if (!rHi || b.H > *rHi) rHi = b.H; if (!rLo || b.L < *rLo) rLo = b.L; }
            if (Structure::futuresDay(b.T) == day)
            { if (!dHi || b.H > *dHi) dHi = b.H; if (!dLo || b.L < *dLo) dLo = b.L; }
        }
    }
    // The RTH expected-move band, anchored on these bars and written into the system levels before anything reads them,
    // as App.tsx does with computeEmRthLevels. Without it (before 09:30) the payload's own stays.
    double rthBand[2];
    bool hasRth = Structure::emRth(bars, p.System.EmRangeRth.value_or(0), rthBand);
    p.System.EmHighRth = hasRth ? optd(rthBand[0]) : _pubEmHighRth;
    p.System.EmLowRth = hasRth ? optd(rthBand[1]) : _pubEmLowRth;
    // The Hold/Break the terminal prints: the published one moved by the wall's state today and the confluences on these
    // bars (App.tsx enrichedSnapshot), on the published walls only. Without bars it stays as published.
    st->Walls = enrichWalls(_pubWalls, bars, daily, nowMs, p.System, cur->Em);
    std::string by = s.NetView ? "net" : "both";
    int count = displayCount(s.LevelCount);
    ChartSelection chart = Levels::chart(p, s.Visibility, count, by, rHi, rLo, s.RangePct);
    auto rl = Levels::radarLevels(p, count, by, live, rHi, rLo, s.RangePct);
    auto field = Levels::battlefieldArrows(p, rl, live, dHi, dLo);

    st->Loaded.clear();
    for (auto& l : chart.Lines)
    {
        ViewLevel vl; vl.Price = l.Price; vl.Title = l.Title; hex(l.Color, vl.Rgb); vl.Dashed = l.LineStyle == 2; vl.Width = (float)l.LineWidth;
        st->Loaded.push_back(vl);
    }
    // LWChart.tsx visibleStrikeSet = the chart's loaded walls: the active GEX bars and the Quantum nodes.
    std::unordered_set<uint64_t> active;
    st->Active.clear();
    for (double v : chart.LoadedStrikes) if (active.insert(dn::key(dn::round(v * 100) / 100)).second) st->Active.push_back(dn::key(dn::round(v * 100) / 100));
    st->Nodes.clear();
    for (auto& n : st->NodeRows) if (active.count(dn::key(dn::round(n.Price * 100) / 100))) st->Nodes.push_back(n);
    st->Items.clear();
    if (field)
        // fieldBoxes.ts keeps the box's prices low-first (field.from = min, field.to = max) and LWChart's analysisItems read
        // them so: a "down" box (7255.93 > 7225.93) is left from its top and targets its base.
        for (auto& a : field->Arrows)
        {
            ViewItem it;
            it.Kind = a.Kind; if (a.Kind == "sector") it.Side = a.Side ? *a.Side : std::string("mid");
            it.From = std::min(a.From, a.To); it.To = std::max(a.From, a.To); it.Lo = std::min(a.From, a.To); it.Hi = std::max(a.From, a.To);
            st->Items.push_back(it);
        }
    // LWChart.tsx analysisItems: the Break share of the level a box is left from, and of its other edge.
    for (auto& it : st->Items)
    {
        bool sDown = it.Side && *it.Side == "down", sMid = it.Side && *it.Side == "mid";
        double leave = it.Kind == "down" || sDown || sMid ? it.To : it.From;
        it.BreakPct = st->pctAt(leave);
        it.BreakPctLo = sMid ? st->pctAt(it.From) : std::nullopt;
        it.BreakPctFar = sMid ? std::nullopt : st->pctAt(leave == it.From ? it.To : it.From);
    }
    st->HasDayRange = dHi && dLo;
    if (st->HasDayRange) { st->DayRange[0] = *dHi; st->DayRange[1] = *dLo; }
    st->Payload = pp;
    publish(st);
}

std::vector<ViewWall> TerminalView::enrichWalls(const std::vector<ViewWall>& pub, const std::vector<Bar5>* bars, const std::vector<Bar5>* daily, int64_t nowMs, const SystemLevels& sys, double em)
{
    bool anyHot = false; for (auto& w : pub) if (w.Hot && w.HoldV2) { anyHot = true; break; }
    if (!bars || bars->empty() || !anyHot) return pub;
    if (nowMs <= 0) nowMs = (*bars)[bars->size() - 1].T + 300000LL;
    auto day = HoldBreak::dayBars(*bars);
    auto src = HoldBreak::sources(*bars, daily, nowMs, em, &sys);
    std::vector<ViewWall> o;
    for (auto& w : pub)
    {
        if (!w.Hot || !w.HoldV2) { o.push_back(w); continue; }
        double h = HoldBreak::withConfluences(HoldBreak::withWallState(*w.HoldV2, w.Price, day), w.Price, src);
        ViewWall n; n.Price = w.Price; n.HoldV2 = h; n.Hot = true;
        o.push_back(n);
    }
    return o;
}

void TerminalView::computeStructures(const std::vector<Bar5>& bars, const std::vector<Bar5>* daily, int64_t nowMs, bool worldlines, bool structures)
{
    if (bars.empty()) return;
    auto st = std::make_shared<ViewState>(*state());
    st->LastBarMs = bars[bars.size() - 1].T;
    // Every bar handed over is closed: "now" is the end of the last one.
    if (worldlines && !std::isnan(st->Em)) st->Wl = Worldlines::compute(bars, st->Em, bars[bars.size() - 1].T + 300000LL);
    if (structures)
    {
        st->Bo = Structure::breakouts(bars, daily);
        st->Av = Structure::avwap(bars); st->HasAv = true;
        st->Boxes = Structure::sessionBoxes(bars);
        st->Pa = Structure::paLevels(bars, daily, nowMs);
    }
    publish(st);
}

// ── The bars ──
std::vector<Bar5> TerminalView::lastDays(const std::vector<Bar5>& all, int days)
{
    std::vector<std::string> seen;
    for (auto& b : all) { std::string d = Worldlines::etDate(b.T); if (seen.empty() || seen.back() != d) seen.push_back(d); }
    if (seen.empty()) return {};
    std::string first = seen[std::max(0, (int)seen.size() - days)];
    std::vector<Bar5> o;
    for (auto& b : all) if (Worldlines::etDate(b.T).compare(first) >= 0) o.push_back(b);   // string.CompareOrdinal
    return o;
}

std::vector<Bar5> TerminalView::to5m(const std::vector<Bar5>& candles)
{
    std::vector<Bar5> o;
    for (auto& c : candles)
    {
        int64_t t = c.T - ((c.T % 300000LL) + 300000LL) % 300000LL;
        if (o.empty() || o.back().T != t) o.emplace_back(t, c.O, c.H, c.L, c.C, c.V);
        else { Bar5& cur = o.back(); cur.H = std::max(cur.H, c.H); cur.L = std::min(cur.L, c.L); cur.C = c.C; cur.V += c.V; }
    }
    return o;
}

std::vector<Bar5> TerminalView::dailyFrom(const std::vector<Bar5>& bars)
{
    std::vector<Bar5> o;
    std::string day; bool has = false;
    for (auto& b : bars)
    {
        std::string d = Structure::futuresDay(b.T);
        if (!has || d != day)
        {
            day = d; has = true;
            o.emplace_back(midnightEtMsOfDays(dn::parseDate(d)), b.O, b.H, b.L, b.C, b.V);
        }
        else { Bar5& cur = o.back(); cur.H = std::max(cur.H, b.H); cur.L = std::min(cur.L, b.L); cur.C = b.C; cur.V += b.V; }
    }
    return o;
}

int64_t TerminalView::midnightEtMsOfDays(int64_t days)
{
    int64_t d = days * dn::DAY_MS;
    int64_t noon = d + 12 * 3600000LL;
    return d + (Worldlines::isEdtAt(noon) ? 4 : 5) * 3600000LL;
}

// ── Small rules the drawing reads ──
int TerminalView::displayCount(int n)
{
    static const int counts[] = { 2, 4, 6, 10, 16, 20, 30 };
    if (n <= 0) return 6;
    int best = counts[0];
    for (int c : counts) if (std::abs(c - n) <= std::abs(best - n)) best = c;
    return best;
}

void TerminalView::hex(const std::string& h, int rgb[3])
{
    if (h.empty() || h[0] != '#' || h.size() < 7) { rgb[0] = 156; rgb[1] = 163; rgb[2] = 175; return; }
    for (int i = 0; i < 3; i++) rgb[i] = (int)std::stoi(h.substr(1 + 2 * i, 2), nullptr, 16);
}

std::string TerminalView::fmt(double p)
{
    std::string s = dn::format00(std::floor(p * 100 + 0.5) / 100);
    return dn::endsWith(s, ".00") ? s.substr(0, s.size() - 3) : s;
}

bool ViewState::isActive(double price) const
{
    uint64_t k = dn::key(dn::round(price * 100) / 100);
    for (uint64_t a : Active) if (a == k) return true;
    return false;
}

opti ViewState::pctAt(double price) const
{
    for (auto& w : Walls)
        if (std::fabs(w.Price - price) < 0.02 && w.HoldV2)
            return (int)dn::roundAwayFromZero((1 - std::max(0.0, std::min(1.0, *w.HoldV2))) * 100);
    return std::nullopt;
}

bool ViewState::isLevel(double price) const
{
    for (auto& o : Items)
        if (o.Kind == "daily" && (std::fabs(o.From - price) < 0.02 || std::fabs(o.To - price) < 0.02)) return false;
    return true;
}

} // namespace tlade
