// TLADe — breakouts (H1/H4/D with FVG) and the four session AVWAP curves, the terminal's calculation ported to C#.
// Java copy of tools/indicatorV3/calc/TLADeStructure.cs (for MotiveWave), line for line; the C# is checked against the
// terminal and this copy against the C# (tools/indicatorV3/mw/calc/test). Breakout, AvwapPoint, SessionAvwap, SessionBox
// and PaLevel, public classes of the same C# file, are in their own files as Java requires.
//
// COPY of the terminal, which is canonical:
//   terminal/services/clientEngineService.ts  globexBucketStart, aggregateForBO, aggregateDailyForBO, detectBO, detectBreakouts
//   terminal/services/sessionAvwap.ts         computeSessionAvwap (Asia, EU, US, US PD), computeSessionBoxRanges
//   terminal/services/clientEngineService.ts  getFuturesDay, aggregateToDaily, detectDailyLevels, getWeekNumber,
//                                             aggregateToWeekly, detectWeeklyLevels, computePALevels (PDH/PDL/PWH/PWL)
// Verified against the golden cases the terminal's own code writes (tools/indicatorV3/v3_entry.ts structure());
// a change in the terminal must be ported here and the golden re-run.
//
// Pure: no NinjaTrader types. 5m bars with START time in Unix ms, ascending (Bar5 from TLADeWorldlines.cs).
// The ET clock and the DST rule are Worldlines.EtMinutes / Worldlines.IsEdtAt — one copy in C#.
// (In Java: Worldlines.etMinutes / Worldlines.isEdtAt — one copy in Java.)
package tlade.calc;

import java.util.ArrayList;
import java.util.Arrays;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

public final class Structure
{
    private Structure() { }

    // sessionAvwap.ts SESSION_MINUTES
    public static final int ASIA_START = 1080, EU_START = 180, USA_START = 570;
    private static final long HOUR_MS = 3600000L;

    // ── globexBucketStart: period bucket anchored at 18:00 ET, with the DST of the bar itself ──
    public static long globexBucketStart(long ts, long periodMs)
    {
        long off = ((Worldlines.isEdtAt(ts) ? 22L : 23L) * HOUR_MS) % periodMs;
        return (long) Math.floor((double) (ts - off) / periodMs) * periodMs + off;
    }

    // ── aggregateForBO ──
    private static List<Bar5> aggregateForBO(List<Bar5> bars, long periodMs)
    {
        List<Bar5> result = new ArrayList<>();
        Bar5 bucket = null; long bucketStart = 0;
        for (Bar5 b : bars)
        {
            long slot = globexBucketStart(b.T, periodMs);
            if (bucket == null || slot != bucketStart)
            {
                if (bucket != null) result.add(bucket);
                bucketStart = slot;
                bucket = new Bar5(slot, b.O, b.H, b.L, b.C, 0);
            }
            else
            {
                bucket.H = Math.max(bucket.H, b.H);
                bucket.L = Math.min(bucket.L, b.L);
                bucket.C = b.C;
            }
        }
        if (bucket != null) result.add(bucket);
        return result;
    }

    // ── aggregateDailyForBO: ET trading day, 18:00 ET boundary (fallback when no daily series) ──
    private static List<Bar5> aggregateDailyForBO(List<Bar5> bars)
    {
        List<Bar5> result = new ArrayList<>();
        Bar5 bucket = null; String currentDay = null;
        for (Bar5 b : bars)
        {
            Worldlines.Et et = Worldlines.etMinutes(b.T); int etM = et.etMins; String etDate = et.etDate;
            String dayKey = etM >= ASIA_START
                ? DotNet.formatDays(DotNet.parseDate(etDate) + 1)
                : etDate;
            if (!dayKey.equals(currentDay))
            {
                if (bucket != null) result.add(bucket);
                currentDay = dayKey;
                bucket = new Bar5(b.T, b.O, b.H, b.L, b.C, 0);
            }
            else
            {
                bucket.H = Math.max(bucket.H, b.H);
                bucket.L = Math.min(bucket.L, b.L);
                bucket.C = b.C;
            }
        }
        if (bucket != null) result.add(bucket);
        return result;
    }

    // ── detectBO: quality breakout + FVG, closed bars only (the last bar is still forming) ──
    private static List<Breakout> detectBO(List<Bar5> bars, String tf)
    {
        List<Breakout> bos = new ArrayList<>();
        int lastClosedIdx = bars.size() - 2;
        for (int i = 1; i <= lastClosedIdx; i++)
        {
            Bar5 curr = bars.get(i); Bar5 prev = bars.get(i - 1);

            if (curr.C > prev.H)
            {
                boolean bodyOk = (curr.C - prev.H) > (curr.H - curr.C);
                boolean hasFVG = false;
                if (i + 1 <= lastClosedIdx) hasFVG = bars.get(i + 1).L > prev.H;
                boolean invalidated = false, strong = false;
                for (int j = i + 1; j <= lastClosedIdx; j++)
                {
                    Bar5 b = bars.get(j);
                    if (b.C < prev.H)
                    {
                        invalidated = true;
                        double bearBody = b.O - b.C;
                        if (b.C < b.O && bearBody > (b.C - b.L) && bearBody > 0) { strong = true; break; }
                    }
                }
                if ((bodyOk && !invalidated) || (hasFVG && !strong))
                {
                    Breakout bo = new Breakout(); bo.Time = prev.T; bo.Price = prev.H; bo.Bull = true; bo.Tf = tf; bo.Invalidated = invalidated; bo.HasFvg = hasFVG;
                    if (hasFVG && i + 1 <= lastClosedIdx)
                    {
                        bo.FvgTop = bars.get(i + 1).L; bo.FvgBottom = prev.H; bo.FvgTime = prev.T;
                        for (int j = i + 2; j <= lastClosedIdx; j++) { if (bars.get(j).L < bo.FvgTop) { bo.FvgMitigated = true; break; } }
                    }
                    bos.add(bo);
                }
            }

            if (curr.C < prev.L)
            {
                boolean bodyOk = (prev.L - curr.C) > (curr.C - curr.L);
                boolean hasFVG = false;
                if (i + 1 <= lastClosedIdx) hasFVG = bars.get(i + 1).H < prev.L;
                boolean invalidated = false, strong = false;
                for (int j = i + 1; j <= lastClosedIdx; j++)
                {
                    Bar5 b = bars.get(j);
                    if (b.C > prev.L)
                    {
                        invalidated = true;
                        double bullBody = b.C - b.O;
                        if (b.C > b.O && bullBody > (b.H - b.C) && bullBody > 0) { strong = true; break; }
                    }
                }
                if ((bodyOk && !invalidated) || (hasFVG && !strong))
                {
                    Breakout bo = new Breakout(); bo.Time = prev.T; bo.Price = prev.L; bo.Bull = false; bo.Tf = tf; bo.Invalidated = invalidated; bo.HasFvg = hasFVG;
                    if (hasFVG && i + 1 <= lastClosedIdx)
                    {
                        bo.FvgTop = prev.L; bo.FvgBottom = bars.get(i + 1).H; bo.FvgTime = prev.T;
                        for (int j = i + 2; j <= lastClosedIdx; j++) { if (bars.get(j).H > bo.FvgBottom) { bo.FvgMitigated = true; break; } }
                    }
                    bos.add(bo);
                }
            }
        }
        return bos;
    }

    // ── detectBreakouts: H1/H4 from the 5m bars, D from the daily series; last bull + last bear per timeframe ──
    public static List<Breakout> breakouts(List<Bar5> intraday5m, List<Bar5> daily)
    {
        List<Breakout> markers = new ArrayList<>();
        if (intraday5m == null || intraday5m.size() < 20) return markers;
        List<Bar5> h1 = aggregateForBO(intraday5m, HOUR_MS);
        List<Bar5> h4 = aggregateForBO(intraday5m, 4 * HOUR_MS);
        List<Bar5> d = (daily != null && daily.size() >= 3) ? daily : aggregateDailyForBO(intraday5m);
        List<List<Bar5>> series = Arrays.asList(h1, h4, d);
        String[] tfs = { "H1", "H4", "D" };
        for (int s = 0; s < 3; s++)
        {
            List<Breakout> all = detectBO(series.get(s), tfs[s]);
            Breakout lastBull = null, lastBear = null;
            for (Breakout b : all) { if (b.Bull) lastBull = b; else lastBear = b; }
            if (lastBull != null) markers.add(lastBull);
            if (lastBear != null) markers.add(lastBear);
        }
        return markers;
    }

    // ── computeSessionAvwap: Asia from 18:00, EU from 03:00, US from 09:30, US PD = yesterday's US carried on ──
    public static SessionAvwap avwap(List<Bar5> candles)
    {
        SessionAvwap r = new SessionAvwap();
        double asiaPV = 0, asiaVol = 0, euPV = 0, euVol = 0, usaPV = 0, usaVol = 0, prevPV = 0, prevVol = 0;
        for (int i = 0; i < candles.size(); i++)
        {
            Bar5 c = candles.get(i);
            long ts = c.T;
            long t = (long) Math.floor(ts / 1000.0);
            double vol = c.V != 0 ? c.V : 1;
            double price = (c.H + c.L + c.C) / 3;

            int etMins = Worldlines.etMinutes(ts).etMins;
            long prevTs = i > 0 ? candles.get(i - 1).T : ts;
            int etMinsPrev = Worldlines.etMinutes(prevTs).etMins;
            double gapHours = i > 0 ? (ts - prevTs) / 3600000.0 : 0;

            boolean dayReset = (etMins >= ASIA_START && etMinsPrev < ASIA_START) || (gapHours > 6 && etMins >= ASIA_START);
            if (dayReset)
            {
                if (usaVol > 0) { prevPV = usaPV; prevVol = usaVol; r.Prev.clear(); }
                asiaPV = 0; asiaVol = 0; r.Asia.clear();
                euPV = 0; euVol = 0; r.Eu.clear();
                usaPV = 0; usaVol = 0; r.Us.clear();
            }
            boolean euReset = (etMins >= EU_START && etMinsPrev < EU_START) || (gapHours > 6 && etMins >= EU_START && etMins < USA_START);
            if (euReset) { euPV = 0; euVol = 0; r.Eu.clear(); }
            boolean usaReset = (etMins >= USA_START && etMinsPrev < USA_START) || (gapHours > 6 && etMins >= USA_START && etMins < ASIA_START);
            if (usaReset) { usaPV = 0; usaVol = 0; r.Us.clear(); }

            if (asiaVol > 0 || etMins >= ASIA_START || etMins < EU_START)
            {
                asiaPV += price * vol; asiaVol += vol;
                if (asiaVol > 0) r.Asia.add(new AvwapPoint(t, asiaPV / asiaVol));
            }
            if (euVol > 0 || (etMins >= EU_START && etMins < USA_START))
            {
                euPV += price * vol; euVol += vol;
                if (euVol > 0) r.Eu.add(new AvwapPoint(t, euPV / euVol));
            }
            if (usaVol > 0 || (etMins >= USA_START && etMins < ASIA_START))
            {
                usaPV += price * vol; usaVol += vol;
                if (usaVol > 0) r.Us.add(new AvwapPoint(t, usaPV / usaVol));
            }
            if (prevVol > 0)
            {
                prevPV += price * vol; prevVol += vol;
                r.Prev.add(new AvwapPoint(t, prevPV / prevVol));
            }
        }
        return r;
    }

    // ── computeSessionBoxRanges: each session's high / low and first / last bar, per futures day ──
    private static final int[][] BoxDefs = { { 1080, 120 }, { 120, 180 }, { 180, 480 }, { 480, 570 }, { 570, 1020 } };
    private static final String[] BoxNames = { "Asia", "PreEU", "EU", "Pre", "US" };

    public static List<SessionBox> sessionBoxes(List<Bar5> candles)
    {
        Map<String, SessionBox> map = new HashMap<>(); List<String> order = new ArrayList<>();
        int futuresDay = 0;
        for (int i = 0; i < candles.size(); i++)
        {
            Bar5 c = candles.get(i); long ts = c.T;
            int etM = Worldlines.etMinutes(ts).etMins;
            if (i > 0)
            {
                int prevM = Worldlines.etMinutes(candles.get(i - 1).T).etMins;
                double gap = (ts - candles.get(i - 1).T) / 3600000.0;
                if ((etM >= ASIA_START && prevM < ASIA_START) || (gap > 6 && etM >= ASIA_START)) futuresDay++;
            }
            for (int k = 0; k < BoxDefs.length; k++)
            {
                int st = BoxDefs[k][0], en = BoxDefs[k][1];
                boolean inSession = st > en ? (etM >= st || etM < en) : (etM >= st && etM < en);
                if (!inSession) continue;
                String key = BoxNames[k] + "-" + futuresDay;
                SessionBox b = map.get(key);
                if (b != null)
                {
                    b.High = Math.max(b.High, c.H); b.Low = Math.min(b.Low, c.L);
                    b.Start = Math.min(b.Start, ts); b.End = Math.max(b.End, ts);
                }
                else
                {
                    SessionBox nb = new SessionBox(); nb.High = c.H; nb.Low = c.L; nb.Start = ts; nb.End = ts; nb.Session = BoxNames[k];
                    map.put(key, nb); order.add(key);
                }
            }
        }
        List<SessionBox> result = new ArrayList<>();
        for (String k : order) { SessionBox b = map.get(k); if (b.End > b.Start) result.add(b); }
        return result;
    }

    // ── PDH / PDL / PWH / PWL (computePALevels). nowMs: the clock, as the terminal reads Date.now() ──
    private static String etDate(long ts) { return Worldlines.etMinutes(ts).etDate; }
    private static int etHour(long ts) { return Worldlines.etMinutes(ts).etMins / 60; }
    private static long noonUtc(String date) { return DotNet.parseDate(date) * DotNet.DAY_MS + 12 * HOUR_MS; }

    public static String futuresDay(long ts) { return etHour(ts) >= 18 ? etDate(ts + 86400000L) : etDate(ts); }

    // ── EM RTH (computeEmRthLevels) ──
    /** The RTH expected-move band as the terminal anchors it on its candles: the first bar of 09:30-17:00 ET of the
     * bars' futures day (the last bar's), its open plus and minus half of <code>width</code> (systemGexLevels.emRangeRth).
     * { high, low }, or null when the band does not exist: no bar of that session yet, or no width. No fallback. */
    public static double[] emRth(List<Bar5> bars, double width)
    {
        if (bars == null || bars.size() == 0 || !(width > 0)) return null;
        long last = 0;
        for (Bar5 b : bars) if (b.T > last) last = b.T;
        String day = futuresDay(last);
        Bar5 open = null;
        for (Bar5 b : bars)
        {
            int etM = Worldlines.etMinutes(b.T).etMins;
            if (etM < 9 * 60 + 30 || etM >= 17 * 60) continue;   // SESSION_US_START / SESSION_US_END
            if (!futuresDay(b.T).equals(day)) continue;
            if (open == null || b.T < open.T) open = b;
        }
        if (open == null) return null;
        double half = width / 2;
        return new double[] { open.O + half, open.O - half };
    }

    private static final class DayBar { long T; double O, H, L, C; Long LastTs; }

    private static List<DayBar> aggregateToDaily(List<Bar5> intraday)
    {
        Map<String, DayBar> map = new HashMap<>(); List<String> order = new ArrayList<>();
        for (Bar5 c : intraday)
        {
            String key = futuresDay(c.T); DayBar b = map.get(key);
            if (b == null) { b = new DayBar(); b.T = noonUtc(key); b.O = c.O; b.H = c.H; b.L = c.L; b.C = c.C; b.LastTs = c.T; map.put(key, b); order.add(key); }
            else { if (c.H > b.H) b.H = c.H; if (c.L < b.L) b.L = c.L; b.C = c.C; b.LastTs = c.T; }   // intraday is in time order
        }
        List<DayBar> r = new ArrayList<>(); for (String k : order) r.add(map.get(k));
        DotNet.listSort(r, (a, b) -> Long.compare(a.T, b.T));
        return r;
    }

    /** DailyLevels(daily, nowMs, out pdh, out pdl, out prevDayTime). */
    private static final class Pd { Double pdh, pdl; Long prevDayTime; }

    private static Pd dailyLevels(List<DayBar> daily, long nowMs)
    {
        Pd o = new Pd();
        if (daily.size() < 2) return o;
        String todayET = etDate(nowMs), futuresDay = futuresDay(nowMs);
        DayBar last = daily.get(daily.size() - 1);
        String lastDate = etDate(last.T);
        boolean rolled = !futuresDay.equals(todayET);
        int prevIndex = (lastDate.equals(futuresDay) || (!rolled && lastDate.equals(todayET))) ? daily.size() - 2 : daily.size() - 1;
        if (prevIndex < 0) return o;
        DayBar prev = daily.get(prevIndex);
        o.prevDayTime = (long) Math.floor(prev.T / 1000.0);
        if (prev.LastTs != null)
        {
            int h = etHour(prev.LastTs);
            if (!(h >= 16 && h < 18)) return o;
        }
        o.pdh = prev.H; o.pdl = prev.L;
        return o;
    }

    private static String weekKey(long ts)
    {
        long copy = DotNet.parseDate(etDate(ts));
        int dow = DotNet.dayOfWeek(copy); copy = copy + (4 - (dow == 0 ? 7 : dow));
        int copyYear = DotNet.civilFromDays(copy)[0];
        long yearStart = DotNet.daysFromCivil(copyYear, 1, 1);
        int weekNo = (int) Math.ceil(((double) (copy - yearStart) + 1) / 7);
        return copyYear + "-" + weekNo;
    }

    /** WeeklyLevels(daily, nowMs, out pwh, out pwl, out prevWeekTime). */
    private static final class Pw { Double pwh, pwl; Long prevWeekTime; }

    private static Pw weeklyLevels(List<DayBar> daily, long nowMs)
    {
        Pw o = new Pw();
        Map<String, DayBar> map = new HashMap<>(); List<String> order = new ArrayList<>();
        for (DayBar c : daily)
        {
            String key = weekKey(c.T); DayBar w = map.get(key);
            if (w == null) { DayBar n = new DayBar(); n.T = c.T; n.O = c.O; n.H = c.H; n.L = c.L; n.C = c.C; map.put(key, n); order.add(key); }
            else { if (c.H > w.H) w.H = c.H; if (c.L < w.L) w.L = c.L; w.C = c.C; }
        }
        List<DayBar> weekly = new ArrayList<>(); for (String k : order) weekly.add(map.get(k));
        DotNet.listSort(weekly, (a, b) -> Long.compare(a.T, b.T));
        if (weekly.size() < 2) return o;
        int etHour = etHour(nowMs);
        int etWd = DotNet.dayOfWeek(DotNet.parseDate(etDate(nowMs)));
        boolean isLiveWeek = !(etWd == 6 || (etWd == 0 && etHour < 18) || (etWd == 5 && etHour >= 17));
        int prevWeekIdx = isLiveWeek ? weekly.size() - 2 : weekly.size() - 1;
        if (prevWeekIdx < 0) return o;
        DayBar pw = weekly.get(prevWeekIdx);
        o.pwh = pw.H; o.pwl = pw.L; o.prevWeekTime = (long) Math.floor(pw.T / 1000.0);
        return o;
    }

    // daily: the daily series (one bar per trading day, its time inside that ET date); empty = from the 5m bars.
    public static List<PaLevel> paLevels(List<Bar5> intraday, List<Bar5> daily, long nowMs)
    {
        List<DayBar> fromIntraday = aggregateToDaily(intraday);
        List<DayBar> d;
        if (daily != null && daily.size() > 0)
        {
            d = new ArrayList<>();
            for (Bar5 b : daily) { DayBar n = new DayBar(); n.T = b.T; n.O = b.O; n.H = b.H; n.L = b.L; n.C = b.C; d.add(n); }
            DotNet.listSort(d, (a, b) -> Long.compare(a.T, b.T));
        }
        else d = fromIntraday;
        List<DayBar> pdSource = fromIntraday.size() >= 2 ? fromIntraday : d;
        Pd pd = dailyLevels(pdSource, nowMs);
        Pw pw = weeklyLevels(d, nowMs);
        List<PaLevel> r = new ArrayList<>();
        add(r, "PDH", pd.pdh, pd.prevDayTime); add(r, "PDL", pd.pdl, pd.prevDayTime); add(r, "PWH", pw.pwh, pw.prevWeekTime); add(r, "PWL", pw.pwl, pw.prevWeekTime);
        return r;
    }

    private static void add(List<PaLevel> r, String l, Double v, Long t)
    {
        if (v != null && v > 0) { PaLevel p = new PaLevel(); p.Label = l; p.Price = v; p.AnchorSec = t; r.add(p); }
    }
}
