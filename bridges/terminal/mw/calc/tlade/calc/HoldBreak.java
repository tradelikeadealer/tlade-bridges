// TLADe — the terminal's live Hold/Break of the published walls, ported to C# (6 December 2026).
// Java copy of tools/indicatorV3/calc/TLADeHoldBreak.cs (for MotiveWave), line for line; the C# is checked against the
// terminal and this copy against the C# (tools/indicatorV3/mw/calc/test). HbSource, a public class of the same C# file, is
// in its own file as Java requires. KeyValuePair<string, double> is Map.Entry<String, Double>.
//
// Mother publishes the chain's own Hold/Break per wall (probs.holdV2). The terminal then moves it with what only the chart
// knows, in two steps, before the chart and the Analysis column print it:
//   1. the wall's state today (baseDoctrineHB.ts applyWallStateHB): +2 virgin or held, +1 flipped;
//   2. the confluences (confluenceHB.ts buildConfluenceSources + applyConfluenceHB): price action, previous-day value area,
//      the four AVWAP, the session highs and lows, the RTH expected move, the breakouts by timeframe, the live H1 lines,
//      the H1 FVG zones and the system band edges.
// Each step: holdV2 = sigmoid(logit(clamp(holdV2)) + W_POINT * points). Only the published walls (hotLevels): the band
// file's walls are merged after the enrichment (ChartSection withBand) and keep their published value.
//
// COPY of the terminal, which is canonical:
//   terminal/App.tsx                              enrichedSnapshot (steps 2 and 3), the systemLevels list
//   terminal/services/engine/baseDoctrineHB.ts    computeWallState, applyWallStateHB
//   terminal/services/engine/confluenceHB.ts      indicatorPoints, paPoints, BO_POINTS, buildConfluenceSources, applyConfluenceHB
//   terminal/services/engine/scoring_v2.ts        W_POINT
//   terminal/services/clientEngineService.ts      filterPrevDayBars, buildVP, computeAVWAP, computeSessionBoxLevels,
//                                                 computeClientEngines / computeLiveRefresh (which sources, from which bars)
// Verified against the terminal's own code (tools/indicatorV3/v3_entry.ts holdBreak); a change there must be ported here.
//
// Pure: no platform types. 5m bars with START time in Unix ms, ascending, all closed (Bar5 from TLADeWorldlines.cs).
// Plain C# 5: NinjaTrader 8 compiles these files with its own compiler.
package tlade.calc;

import java.util.AbstractMap;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.function.BiPredicate;

public final class HoldBreak
{
    private HoldBreak() { }

    public static final double W_POINT = 0.04;                       // scoring_v2.ts
    private static double logit(double p) { return Math.log(p / (1 - p)); }
    private static double sigmoid(double x) { return 1 / (1 + Math.exp(-x)); }
    private static double clamp01(double p) { return Math.min(0.999, Math.max(0.001, p)); }
    private static double move(double hold, double points) { return sigmoid(logit(clamp01(hold)) + W_POINT * points); }

    // ── Step 1: the wall's state today (computeWallState, applyWallStateHB) ──────────────────────────────────────
    /** virgin / held / flipped of a strike over the bars of the day. */
    public static String wallState(double k, List<Bar5> day, double tol)
    {
        boolean above = false, below = false, touched = false;
        for (Bar5 c : day)
        {
            if (c.L - tol <= k && k <= c.H + tol) touched = true;
            if (c.C > k) above = true;
            else if (c.C < k) below = true;
        }
        if (above && below) return "flipped";
        return touched ? "held" : "virgin";
    }

    /** A wall's hold after its state today. day: the bars of the last bar's futures day (none: unchanged). */
    public static double withWallState(double hold, double strike, List<Bar5> day)
    {
        if (day == null || day.size() == 0) return hold;
        String st = wallState(strike, day, Math.max(2, strike * 0.0005));
        return move(hold, st.equals("flipped") ? 1 : 2);
    }

    // ── Step 2: the confluences ──────────────────────────────────────────────────────────────────────────────────
    /** A wall's hold after the confluences (unchanged when none is in reach). */
    public static double withConfluences(double hold, double strike, List<HbSource> src)
    {
        if (src == null || src.size() == 0) return hold;
        double tol = Math.max(2.0, strike * 0.0003), total = 0;
        for (HbSource s : src)
            if (s.Zone ? (strike >= s.Low && strike <= s.High) : Math.abs(s.Price - strike) <= tol) total += s.Points;
        return total == 0 ? hold : move(hold, total);
    }

    private static void point(List<HbSource> src, double p, double w, String tag)
    {
        if (!Double.isNaN(p) && !Double.isInfinite(p)) { HbSource s = new HbSource(); s.Price = p; s.Points = w; s.Tag = tag; src.add(s); }
    }

    /** Every confluence the terminal builds from its bars and the snapshot (computeClientEngines merged with
     * computeLiveRefresh, then App.tsx's systemLevels). bars: 5m, closed; daily: the daily series (null = from the bars);
     * nowMs: the clock the terminal reads (the AVWAP's day, the previous day of the value area, PDH/PDL/PWH/PWL);
     * em: the Expected Move of the H1 lines (system.expectedRange); sys: the system levels, the RTH band already anchored. */
    public static List<HbSource> sources(List<Bar5> bars, List<Bar5> daily, long nowMs, double em, SystemLevels sys)
    {
        List<HbSource> src = new ArrayList<>();
        if (bars == null || bars.size() == 0) return src;
        // technicalLevels: PDH / PDL +1, PWH / PWL +1.5
        for (PaLevel l : Structure.paLevels(bars, daily, nowMs))
            point(src, l.Price, l.Label.equals("PWH") || l.Label.equals("PWL") ? 1.5 : 1, l.Label);
        // indicatorLevels: VAH / VAL (POC is a target, not credited), the four AVWAP, Asia / EU / US highs and lows, EM RTH
        double[] va = valueArea(prevDayBars(bars, nowMs));
        if (va != null) { point(src, va[1], 1, "VAH"); point(src, va[2], 1, "VAL"); }
        for (Map.Entry<String, Double> a : avwap(bars, nowMs)) point(src, a.getValue(), 1, a.getKey());
        for (Map.Entry<String, Double> s : sessionLevels(bars)) if (!s.getKey().startsWith("Pre")) point(src, s.getValue(), 1, s.getKey());
        double[] rth = Structure.emRth(bars, sys != null ? (sys.EmRangeRth != null ? sys.EmRangeRth : 0) : 0);
        if (rth != null) { point(src, rth[0], 1, "EMHi_RTH"); point(src, rth[1], 1, "EMLo_RTH"); }
        // bosMarkers by timeframe; fvgZones = the H1 breakouts' FVG
        List<Breakout> bos = Structure.breakouts(bars, daily);
        for (Breakout b : bos)
        {
            double w = b.Tf.equals("H1") ? 1 : b.Tf.equals("H4") ? 1.5 : b.Tf.equals("D") || b.Tf.equals("W") ? 2 : 0;
            if (w > 0) point(src, b.Price, w, "BO_" + b.Tf);
        }
        // worldlines: the live ones, at their last AVWAP value
        if (!Double.isNaN(em) && em > 0)
            for (Worldline wl : Worldlines.compute(bars, em, bars.get(bars.size() - 1).T + 300000L))
                if (wl.Alive && wl.Series.size() > 0) point(src, wl.Series.get(wl.Series.size() - 1).Value, 1, "worldline");
        for (Breakout b : bos)
            if (b.Tf.equals("H1") && b.HasFvg && b.FvgTop != null && b.FvgBottom != null)
            {
                HbSource z = new HbSource(); z.Zone = true; z.Low = Math.min(b.FvgBottom, b.FvgTop); z.High = Math.max(b.FvgBottom, b.FvgTop); z.Points = 1; z.Tag = "FVG";
                src.add(z);
            }
        // systemLevels (App.tsx): the band edges, +1 each; the RTH pair counts here too, as in the terminal
        if (sys != null)
        {
            edge(src, sys.VolBandHigh, "VolHi"); edge(src, sys.VolBandLow, "VolLo"); edge(src, sys.EmHigh, "EMHi"); edge(src, sys.EmLow, "EMLo");
            edge(src, sys.EmHighRth, "EMHi_RTH"); edge(src, sys.EmLowRth, "EMLo_RTH");
        }
        return src;
    }

    private static void edge(List<HbSource> src, Double v, String tag) { if (v != null) point(src, v, 1, tag); }

    // ── The bars of the last bar's futures day (App.tsx, rthOnly off) ────────────────────────────────────────────
    public static List<Bar5> dayBars(List<Bar5> bars)
    {
        if (bars == null || bars.size() == 0) return new ArrayList<>();
        String day = Structure.futuresDay(bars.get(bars.size() - 1).T);
        List<Bar5> o = new ArrayList<>();
        for (Bar5 b : bars) if (Structure.futuresDay(b.T).equals(day)) o.add(b);
        return o;
    }

    // ── filterPrevDayBars: the first weekday before the clock's UTC date with 10 or more bars in 09:30-16:00 ET ──
    public static List<Bar5> prevDayBars(List<Bar5> bars, long nowMs)
    {
        long day = Math.floorDiv(nowMs, DotNet.DAY_MS);   // epoch.AddMilliseconds(nowMs).Date
        for (int step = 0; step < 14; step++)
        {
            day = day - 1;
            int dow = DotNet.dayOfWeek(day);
            if (dow == 6 || dow == 0) continue;           // Saturday, Sunday
            String key = DotNet.formatDays(day);
            List<Bar5> rth = new ArrayList<>();
            for (Bar5 c : bars)
            {
                Worldlines.Et et = Worldlines.etMinutes(c.T); int m = et.etMins; String d = et.etDate;
                if (d.equals(key) && m >= 570 && m <= 960) rth.add(c);
            }
            if (rth.size() >= 10) return rth;
        }
        return new ArrayList<>();
    }

    // ── buildVP: { poc, vah, val } at 0.25, 70% value area; null without bars ────────────────────────────────────
    public static double[] valueArea(List<Bar5> bars)
    {
        if (bars == null || bars.size() == 0) return null;
        final double tick = 0.25;
        Map<Double, Double> vol = new HashMap<>(); List<Double> order = new ArrayList<>();   // insertion order, as a JS Map
        double total = 0;
        for (Bar5 b : bars)
        {
            double v = b.V > 0 ? b.V : Math.max(1, (b.H - b.L) * 100);
            double hi = roundToTick(b.H, tick), lo = roundToTick(b.L, tick);
            int ticks = Math.max(1, (int) jsRound((hi - lo) / tick) + 1);
            double per = v / ticks;
            for (double p = lo; p <= hi + tick * 0.01; p += tick)
            {
                double r = roundToTick(p, tick);
                Double cur = vol.get(DotNet.key(r));
                if (cur != null) vol.put(DotNet.key(r), cur + per); else { vol.put(DotNet.key(r), 0 + per); order.add(r); }
            }
            total += v;
        }
        if (order.size() == 0) return null;
        double poc = 0, maxV = Double.NEGATIVE_INFINITY;
        for (double p : order) if (vol.get(DotNet.key(p)) > maxV) { maxV = vol.get(DotNet.key(p)); poc = p; }
        List<Double> prices = DotNet.orderBy(order, x -> x);
        double target = total * 0.70, cum = vol.get(DotNet.key(poc));
        int i0 = DotNet.indexOf(prices, poc), loI = i0 - 1, hiI = i0 + 1;
        double vah = poc, val = poc;
        while (cum < target && (loI >= 0 || hiI < prices.size()))
        {
            double loV = loI >= 0 ? vol.get(DotNet.key(prices.get(loI))) : -1, hiV = hiI < prices.size() ? vol.get(DotNet.key(prices.get(hiI))) : -1;
            if (hiV >= loV && hiI < prices.size()) { cum += hiV; vah = prices.get(hiI++); }
            else if (loI >= 0) { cum += loV; val = prices.get(loI--); }
            else if (hiI < prices.size()) { cum += hiV; vah = prices.get(hiI++); }
        }
        return new double[] { poc, vah, val };
    }

    // ── computeAVWAP: aVW / eVW / uVW / pdVW of the clock's futures day (else the last in the bars), to the cent ──
    public static List<Map.Entry<String, Double>> avwap(List<Bar5> bars, long nowMs)
    {
        List<Map.Entry<String, Double>> o = new ArrayList<>();
        if (bars == null || bars.size() == 0) return o;
        int n = bars.size();
        String[] fd = new String[n]; int[] mins = new int[n];
        for (int i = 0; i < n; i++) { mins[i] = Worldlines.etMinutes(bars.get(i).T).etMins; fd[i] = Structure.futuresDay(bars.get(i).T); }
        List<String> days = new ArrayList<>(new LinkedHashSet<>(java.util.Arrays.asList(fd)));
        days.sort(String::compareTo);                    // OrderBy(x => x, StringComparer.Ordinal): UTF-16 code units
        String fdNow = Structure.futuresDay(nowMs);
        String last = days.contains(fdNow) ? fdNow : days.get(days.size() - 1);
        int iNow = days.indexOf(last);
        String prev = iNow > 0 ? days.get(iNow - 1) : null;
        final int EU = 180, US = 570, ASIA = 1080;
        String[] keys = { "aVW", "eVW", "uVW", "pdVW" };
        List<BiPredicate<String, Integer>> anchors = new ArrayList<>();
        anchors.add((d, m) -> d.equals(last));
        anchors.add((d, m) -> d.equals(last) && m >= EU && m < ASIA);
        anchors.add((d, m) -> d.equals(last) && m >= US && m < ASIA);
        anchors.add((d, m) -> prev != null && (d.equals(last) || (d.equals(prev) && m >= US && m < ASIA)));
        for (int a = 0; a < anchors.size(); a++)
        {
            double pv = 0, v = 0;
            for (int i = 0; i < n; i++)
            {
                if (!anchors.get(a).test(fd[i], mins[i])) continue;
                Bar5 b = bars.get(i);
                double tp = (b.H + b.L + b.C) / 3, vol = b.V > 0 ? b.V : 1;
                pv += tp * vol; v += vol;
            }
            if (v > 0) o.add(new AbstractMap.SimpleImmutableEntry<>(keys[a], toFixed2(pv / v)));
        }
        return o;
    }

    // ── computeSessionBoxLevels: each session's high and low on the last bar's futures day ───────────────────────
    private static final int[][] Sess = { { 1080, 120 }, { 120, 180 }, { 180, 480 }, { 480, 570 }, { 570, 1020 } };
    private static final String[] SessHi = { "AsiaH", "PreEUH", "EUH", "PreH", "USH" }, SessLo = { "AsiaL", "PreEUL", "EUL", "PreL", "USL" };
    public static List<Map.Entry<String, Double>> sessionLevels(List<Bar5> bars)
    {
        List<Map.Entry<String, Double>> o = new ArrayList<>();
        if (bars == null || bars.size() == 0) return o;
        long lastT = Long.MIN_VALUE;
        for (Bar5 b : bars) if (b.T > lastT) lastT = b.T;   // bars.Max(b => b.T)
        String day = Structure.futuresDay(lastT);
        for (int k = 0; k < Sess.length; k++)
        {
            int st = Sess[k][0], en = Sess[k][1];
            double hi = Double.NEGATIVE_INFINITY, lo = Double.POSITIVE_INFINITY; boolean any = false;
            for (Bar5 b : bars)
            {
                int m = Worldlines.etMinutes(b.T).etMins;
                boolean inS = st > en ? (m >= st || m < en) : (m >= st && m < en);
                if (!inS || !Structure.futuresDay(b.T).equals(day)) continue;
                any = true; hi = Math.max(hi, b.H); lo = Math.min(lo, b.L);
            }
            if (!any) continue;
            o.add(new AbstractMap.SimpleImmutableEntry<>(SessHi[k], hi));
            o.add(new AbstractMap.SimpleImmutableEntry<>(SessLo[k], lo));
        }
        return o;
    }

    // ── JavaScript's arithmetic where it differs from .NET's ─────────────────────────────────────────────────────
    private static double jsRound(double x) { return Math.floor(x + 0.5); }                       // Math.round: halves up
    private static double roundToTick(double price, double tick) { return jsRound(price / tick) * tick; }

    /** parseFloat(x.toFixed(2)): the integer n nearest to 100x on the exact binary value, the larger on a tie,
     * then n / 100. Exact for every price (|x| from 2^-9 to 2^53); outside that, the plain rounding. */
    public static double toFixed2(double x)
    {
        if (Double.isNaN(x) || Double.isInfinite(x) || x == 0) return x;
        boolean neg = x < 0; double a = neg ? -x : x;
        long bits = Double.doubleToRawLongBits(a);
        int exp = (int) ((bits >> 52) & 0x7FF) - 1075;
        long mant = (bits & 0xFFFFFFFFFFFFFL) | (1L << 52);
        double r;
        if (exp >= 0) r = a;
        else if (-exp > 61) r = DotNet.roundAwayFromZero(a * 100) / 100;
        else
        {
            int s = -exp;
            // 100 * mant < 2^60: no overflow. q, rem: 100a = q + rem / 2^s.
            long num = 100 * mant, den = 1L << s;
            long q = num >> s, rem = num & (den - 1);
            long twice = rem << 1;
            long nInt = twice >= den ? q + 1 : q;                // a tie (twice == den) goes to the larger
            r = nInt / 100.0;
        }
        return neg ? -r : r;
    }
}
