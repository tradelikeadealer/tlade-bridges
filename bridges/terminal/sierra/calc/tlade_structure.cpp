// TLADe — breakouts (H1/H4/D with FVG), the four session AVWAP curves, session boxes, PDH/PDL/PWH/PWL and the EM RTH band.
// C++ copy of tools/indicatorV3/calc/TLADeStructure.cs (for Sierra Chart), line for line; the C# is checked against the
// terminal and this copy against the C# (sierra/test/sttest.cpp).
//
// COPY of the terminal, which is canonical:
//   terminal/services/clientEngineService.ts  globexBucketStart, aggregateForBO, aggregateDailyForBO, detectBO, detectBreakouts
//   terminal/services/sessionAvwap.ts         computeSessionAvwap (Asia, EU, US, US PD), computeSessionBoxRanges
//   terminal/services/clientEngineService.ts  getFuturesDay, aggregateToDaily, detectDailyLevels, getWeekNumber,
//                                             aggregateToWeekly, detectWeeklyLevels, computePALevels (PDH/PDL/PWH/PWL)
// Pure: no Sierra types. 5m bars with START time in Unix ms, ascending. The ET clock is Worldlines::etMinutes.
#include "tlade_calc.h"

#include <unordered_map>

namespace tlade { namespace Structure {

static const int64_t HOUR_MS = 3600000LL;

// ── globexBucketStart: period bucket anchored at 18:00 ET, with the DST of the bar itself ──
int64_t globexBucketStart(int64_t ts, int64_t periodMs)
{
    int64_t off = ((Worldlines::isEdtAt(ts) ? 22LL : 23LL) * HOUR_MS) % periodMs;
    return (int64_t)std::floor((double)(ts - off) / periodMs) * periodMs + off;
}

// ── aggregateForBO ──
static std::vector<Bar5> aggregateForBO(const std::vector<Bar5>& bars, int64_t periodMs)
{
    std::vector<Bar5> result;
    bool has = false; Bar5 bucket; int64_t bucketStart = 0;
    for (auto& b : bars)
    {
        int64_t slot = globexBucketStart(b.T, periodMs);
        if (!has || slot != bucketStart)
        {
            if (has) result.push_back(bucket);
            bucketStart = slot;
            bucket = Bar5(slot, b.O, b.H, b.L, b.C, 0); has = true;
        }
        else
        {
            bucket.H = std::max(bucket.H, b.H);
            bucket.L = std::min(bucket.L, b.L);
            bucket.C = b.C;
        }
    }
    if (has) result.push_back(bucket);
    return result;
}

// ── aggregateDailyForBO: ET trading day, 18:00 ET boundary (fallback when no daily series) ──
static std::vector<Bar5> aggregateDailyForBO(const std::vector<Bar5>& bars)
{
    std::vector<Bar5> result;
    bool has = false; Bar5 bucket; std::string currentDay; bool hasDay = false;
    for (auto& b : bars)
    {
        int etM; std::string etDate; Worldlines::etMinutes(b.T, etM, etDate);
        std::string dayKey = etM >= ASIA_START ? dn::formatDays(dn::parseDate(etDate) + 1) : etDate;
        if (!hasDay || dayKey != currentDay)
        {
            if (has) result.push_back(bucket);
            currentDay = dayKey; hasDay = true;
            bucket = Bar5(b.T, b.O, b.H, b.L, b.C, 0); has = true;
        }
        else
        {
            bucket.H = std::max(bucket.H, b.H);
            bucket.L = std::min(bucket.L, b.L);
            bucket.C = b.C;
        }
    }
    if (has) result.push_back(bucket);
    return result;
}

// ── detectBO: quality breakout + FVG, closed bars only (the last bar is still forming) ──
static std::vector<Breakout> detectBO(const std::vector<Bar5>& bars, const char* tf)
{
    std::vector<Breakout> bos;
    int lastClosedIdx = (int)bars.size() - 2;
    for (int i = 1; i <= lastClosedIdx; i++)
    {
        const Bar5& curr = bars[i]; const Bar5& prev = bars[i - 1];

        if (curr.C > prev.H)
        {
            bool bodyOk = (curr.C - prev.H) > (curr.H - curr.C);
            bool hasFVG = false;
            if (i + 1 <= lastClosedIdx) hasFVG = bars[i + 1].L > prev.H;
            bool invalidated = false, strong = false;
            for (int j = i + 1; j <= lastClosedIdx; j++)
            {
                const Bar5& b = bars[j];
                if (b.C < prev.H)
                {
                    invalidated = true;
                    double bearBody = b.O - b.C;
                    if (b.C < b.O && bearBody > (b.C - b.L) && bearBody > 0) { strong = true; break; }
                }
            }
            if ((bodyOk && !invalidated) || (hasFVG && !strong))
            {
                Breakout bo; bo.Time = prev.T; bo.Price = prev.H; bo.Bull = true; bo.Tf = tf; bo.Invalidated = invalidated; bo.HasFvg = hasFVG;
                if (hasFVG && i + 1 <= lastClosedIdx)
                {
                    bo.FvgTop = bars[i + 1].L; bo.FvgBottom = prev.H; bo.FvgTime = prev.T;
                    for (int j = i + 2; j <= lastClosedIdx; j++) { if (bars[j].L < *bo.FvgTop) { bo.FvgMitigated = true; break; } }
                }
                bos.push_back(bo);
            }
        }

        if (curr.C < prev.L)
        {
            bool bodyOk = (prev.L - curr.C) > (curr.C - curr.L);
            bool hasFVG = false;
            if (i + 1 <= lastClosedIdx) hasFVG = bars[i + 1].H < prev.L;
            bool invalidated = false, strong = false;
            for (int j = i + 1; j <= lastClosedIdx; j++)
            {
                const Bar5& b = bars[j];
                if (b.C > prev.L)
                {
                    invalidated = true;
                    double bullBody = b.C - b.O;
                    if (b.C > b.O && bullBody > (b.H - b.C) && bullBody > 0) { strong = true; break; }
                }
            }
            if ((bodyOk && !invalidated) || (hasFVG && !strong))
            {
                Breakout bo; bo.Time = prev.T; bo.Price = prev.L; bo.Bull = false; bo.Tf = tf; bo.Invalidated = invalidated; bo.HasFvg = hasFVG;
                if (hasFVG && i + 1 <= lastClosedIdx)
                {
                    bo.FvgTop = prev.L; bo.FvgBottom = bars[i + 1].H; bo.FvgTime = prev.T;
                    for (int j = i + 2; j <= lastClosedIdx; j++) { if (bars[j].H > *bo.FvgBottom) { bo.FvgMitigated = true; break; } }
                }
                bos.push_back(bo);
            }
        }
    }
    return bos;
}

// ── detectBreakouts: H1/H4 from the 5m bars, D from the daily series; last bull + last bear per timeframe ──
std::vector<Breakout> breakouts(const std::vector<Bar5>& intraday5m, const std::vector<Bar5>* daily)
{
    std::vector<Breakout> markers;
    if (intraday5m.size() < 20) return markers;
    std::vector<Bar5> series[3];
    series[0] = aggregateForBO(intraday5m, HOUR_MS);
    series[1] = aggregateForBO(intraday5m, 4 * HOUR_MS);
    series[2] = (daily && daily->size() >= 3) ? *daily : aggregateDailyForBO(intraday5m);
    const char* tfs[] = { "H1", "H4", "D" };
    for (int s = 0; s < 3; s++)
    {
        auto all = detectBO(series[s], tfs[s]);
        const Breakout* lastBull = nullptr; const Breakout* lastBear = nullptr;
        for (auto& b : all) { if (b.Bull) lastBull = &b; else lastBear = &b; }
        if (lastBull) markers.push_back(*lastBull);
        if (lastBear) markers.push_back(*lastBear);
    }
    return markers;
}

// ── computeSessionAvwap: Asia from 18:00, EU from 03:00, US from 09:30, US PD = yesterday's US carried on ──
SessionAvwap avwap(const std::vector<Bar5>& candles)
{
    SessionAvwap r;
    double asiaPV = 0, asiaVol = 0, euPV = 0, euVol = 0, usaPV = 0, usaVol = 0, prevPV = 0, prevVol = 0;
    for (size_t i = 0; i < candles.size(); i++)
    {
        const Bar5& c = candles[i];
        int64_t ts = c.T;
        int64_t t = (int64_t)std::floor(ts / 1000.0);
        double vol = c.V != 0 ? c.V : 1;
        double price = (c.H + c.L + c.C) / 3;

        int etMins = Worldlines::etMins(ts);
        int64_t prevTs = i > 0 ? candles[i - 1].T : ts;
        int etMinsPrev = Worldlines::etMins(prevTs);
        double gapHours = i > 0 ? (ts - prevTs) / 3600000.0 : 0;

        bool dayReset = (etMins >= ASIA_START && etMinsPrev < ASIA_START) || (gapHours > 6 && etMins >= ASIA_START);
        if (dayReset)
        {
            if (usaVol > 0) { prevPV = usaPV; prevVol = usaVol; r.Prev.clear(); }
            asiaPV = 0; asiaVol = 0; r.Asia.clear();
            euPV = 0; euVol = 0; r.Eu.clear();
            usaPV = 0; usaVol = 0; r.Us.clear();
        }
        bool euReset = (etMins >= EU_START && etMinsPrev < EU_START) || (gapHours > 6 && etMins >= EU_START && etMins < USA_START);
        if (euReset) { euPV = 0; euVol = 0; r.Eu.clear(); }
        bool usaReset = (etMins >= USA_START && etMinsPrev < USA_START) || (gapHours > 6 && etMins >= USA_START && etMins < ASIA_START);
        if (usaReset) { usaPV = 0; usaVol = 0; r.Us.clear(); }

        if (asiaVol > 0 || etMins >= ASIA_START || etMins < EU_START)
        {
            asiaPV += price * vol; asiaVol += vol;
            if (asiaVol > 0) r.Asia.emplace_back(t, asiaPV / asiaVol);
        }
        if (euVol > 0 || (etMins >= EU_START && etMins < USA_START))
        {
            euPV += price * vol; euVol += vol;
            if (euVol > 0) r.Eu.emplace_back(t, euPV / euVol);
        }
        if (usaVol > 0 || (etMins >= USA_START && etMins < ASIA_START))
        {
            usaPV += price * vol; usaVol += vol;
            if (usaVol > 0) r.Us.emplace_back(t, usaPV / usaVol);
        }
        if (prevVol > 0)
        {
            prevPV += price * vol; prevVol += vol;
            r.Prev.emplace_back(t, prevPV / prevVol);
        }
    }
    return r;
}

// ── computeSessionBoxRanges: each session's high / low and first / last bar, per futures day ──
static const int BoxDefs[5][2] = { { 1080, 120 }, { 120, 180 }, { 180, 480 }, { 480, 570 }, { 570, 1020 } };
static const char* BoxNames[5] = { "Asia", "PreEU", "EU", "Pre", "US" };

std::vector<SessionBox> sessionBoxes(const std::vector<Bar5>& candles)
{
    std::unordered_map<std::string, SessionBox> map; std::vector<std::string> order;
    int futuresDay = 0;
    for (size_t i = 0; i < candles.size(); i++)
    {
        const Bar5& c = candles[i]; int64_t ts = c.T;
        int etM = Worldlines::etMins(ts);
        if (i > 0)
        {
            int prevM = Worldlines::etMins(candles[i - 1].T);
            double gap = (ts - candles[i - 1].T) / 3600000.0;
            if ((etM >= ASIA_START && prevM < ASIA_START) || (gap > 6 && etM >= ASIA_START)) futuresDay++;
        }
        for (int k = 0; k < 5; k++)
        {
            int st = BoxDefs[k][0], en = BoxDefs[k][1];
            bool inSession = st > en ? (etM >= st || etM < en) : (etM >= st && etM < en);
            if (!inSession) continue;
            std::string key = std::string(BoxNames[k]) + "-" + std::to_string(futuresDay);
            auto it = map.find(key);
            if (it != map.end())
            {
                SessionBox& b = it->second;
                b.High = std::max(b.High, c.H); b.Low = std::min(b.Low, c.L);
                b.Start = std::min(b.Start, ts); b.End = std::max(b.End, ts);
            }
            else
            {
                SessionBox nb; nb.High = c.H; nb.Low = c.L; nb.Start = ts; nb.End = ts; nb.Session = BoxNames[k];
                map.emplace(key, nb); order.push_back(key);
            }
        }
    }
    std::vector<SessionBox> result;
    for (auto& k : order) { const SessionBox& b = map[k]; if (b.End > b.Start) result.push_back(b); }
    return result;
}

// ── PDH / PDL / PWH / PWL (computePALevels). nowMs: the clock, as the terminal reads Date.now() ──
static std::string etDate(int64_t ts) { return Worldlines::etDate(ts); }
static int etHour(int64_t ts) { return Worldlines::etMins(ts) / 60; }
static int64_t noonUtc(const std::string& date) { return dn::parseDate(date) * dn::DAY_MS + 12 * HOUR_MS; }

std::string futuresDay(int64_t ts) { return etHour(ts) >= 18 ? etDate(ts + 86400000LL) : etDate(ts); }

// ── EM RTH (computeEmRthLevels) ──
bool emRth(const std::vector<Bar5>* bars, double width, double out[2])
{
    if (!bars || bars->empty() || !(width > 0)) return false;
    int64_t last = 0;
    for (auto& b : *bars) if (b.T > last) last = b.T;
    std::string day = futuresDay(last);
    const Bar5* open = nullptr;
    for (auto& b : *bars)
    {
        int etM = Worldlines::etMins(b.T);
        if (etM < 9 * 60 + 30 || etM >= 17 * 60) continue;   // SESSION_US_START / SESSION_US_END
        if (futuresDay(b.T) != day) continue;
        if (!open || b.T < open->T) open = &b;
    }
    if (!open) return false;
    double half = width / 2;
    out[0] = open->O + half; out[1] = open->O - half;
    return true;
}

namespace {
struct DayBar { int64_t T = 0; double O = 0, H = 0, L = 0, C = 0; optl LastTs; };
}

static std::vector<DayBar> aggregateToDaily(const std::vector<Bar5>& intraday)
{
    std::unordered_map<std::string, size_t> idx; std::vector<DayBar> r;
    for (auto& c : intraday)
    {
        std::string key = futuresDay(c.T);
        auto it = idx.find(key);
        if (it == idx.end()) { DayBar b; b.T = noonUtc(key); b.O = c.O; b.H = c.H; b.L = c.L; b.C = c.C; b.LastTs = c.T; idx.emplace(key, r.size()); r.push_back(b); }
        else { DayBar& b = r[it->second]; if (c.H > b.H) b.H = c.H; if (c.L < b.L) b.L = c.L; b.C = c.C; b.LastTs = c.T; }   // intraday is in time order
    }
    dn::listSort(r, [](const DayBar& a, const DayBar& b) { return a.T < b.T ? -1 : a.T > b.T ? 1 : 0; });
    return r;
}

namespace { struct Pd { optd pdh, pdl; optl prevDayTime; }; struct Pw { optd pwh, pwl; optl prevWeekTime; }; }

static Pd dailyLevels(const std::vector<DayBar>& daily, int64_t nowMs)
{
    Pd o;
    if (daily.size() < 2) return o;
    std::string todayET = etDate(nowMs), fd = futuresDay(nowMs);
    const DayBar& last = daily[daily.size() - 1];
    std::string lastDate = etDate(last.T);
    bool rolled = fd != todayET;
    int prevIndex = (lastDate == fd || (!rolled && lastDate == todayET)) ? (int)daily.size() - 2 : (int)daily.size() - 1;
    if (prevIndex < 0) return o;
    const DayBar& prev = daily[prevIndex];
    o.prevDayTime = (int64_t)std::floor(prev.T / 1000.0);
    if (prev.LastTs)
    {
        int h = etHour(*prev.LastTs);
        if (!(h >= 16 && h < 18)) return o;
    }
    o.pdh = prev.H; o.pdl = prev.L;
    return o;
}

static std::string weekKey(int64_t ts)
{
    int64_t copy = dn::parseDate(etDate(ts));
    int dw = dn::dayOfWeek(copy); copy = copy + (4 - (dw == 0 ? 7 : dw));
    int copyYear = dn::civilFromDays(copy).y;
    int64_t yearStart = dn::daysFromCivil(copyYear, 1, 1);
    int weekNo = (int)std::ceil(((double)(copy - yearStart) + 1) / 7);
    return std::to_string(copyYear) + "-" + std::to_string(weekNo);
}

static Pw weeklyLevels(const std::vector<DayBar>& daily, int64_t nowMs)
{
    Pw o;
    std::unordered_map<std::string, size_t> idx; std::vector<DayBar> weekly;
    for (auto& c : daily)
    {
        std::string key = weekKey(c.T);
        auto it = idx.find(key);
        if (it == idx.end()) { DayBar n; n.T = c.T; n.O = c.O; n.H = c.H; n.L = c.L; n.C = c.C; idx.emplace(key, weekly.size()); weekly.push_back(n); }
        else { DayBar& w = weekly[it->second]; if (c.H > w.H) w.H = c.H; if (c.L < w.L) w.L = c.L; w.C = c.C; }
    }
    dn::listSort(weekly, [](const DayBar& a, const DayBar& b) { return a.T < b.T ? -1 : a.T > b.T ? 1 : 0; });
    if (weekly.size() < 2) return o;
    int eh = etHour(nowMs);
    int etWd = dn::dayOfWeek(dn::parseDate(etDate(nowMs)));
    bool isLiveWeek = !(etWd == 6 || (etWd == 0 && eh < 18) || (etWd == 5 && eh >= 17));
    int prevWeekIdx = isLiveWeek ? (int)weekly.size() - 2 : (int)weekly.size() - 1;
    if (prevWeekIdx < 0) return o;
    const DayBar& pw = weekly[prevWeekIdx];
    o.pwh = pw.H; o.pwl = pw.L; o.prevWeekTime = (int64_t)std::floor(pw.T / 1000.0);
    return o;
}

static void add(std::vector<PaLevel>& r, const char* l, optd v, optl t)
{
    if (v && *v > 0) { PaLevel p; p.Label = l; p.Price = *v; p.AnchorSec = t; r.push_back(p); }
}

// daily: the daily series (one bar per trading day, its time inside that ET date); null or empty = from the 5m bars.
std::vector<PaLevel> paLevels(const std::vector<Bar5>& intraday, const std::vector<Bar5>* daily, int64_t nowMs)
{
    auto fromIntraday = aggregateToDaily(intraday);
    std::vector<DayBar> d;
    if (daily && !daily->empty())
    {
        for (auto& b : *daily) { DayBar n; n.T = b.T; n.O = b.O; n.H = b.H; n.L = b.L; n.C = b.C; d.push_back(n); }
        dn::listSort(d, [](const DayBar& a, const DayBar& b) { return a.T < b.T ? -1 : a.T > b.T ? 1 : 0; });
    }
    else d = fromIntraday;
    const std::vector<DayBar>& pdSource = fromIntraday.size() >= 2 ? fromIntraday : d;
    Pd pd = dailyLevels(pdSource, nowMs);
    Pw pw = weeklyLevels(d, nowMs);
    std::vector<PaLevel> r;
    add(r, "PDH", pd.pdh, pd.prevDayTime); add(r, "PDL", pd.pdl, pd.prevDayTime); add(r, "PWH", pw.pwh, pw.prevWeekTime); add(r, "PWL", pw.pwl, pw.prevWeekTime);
    return r;
}

}} // namespace tlade::Structure
