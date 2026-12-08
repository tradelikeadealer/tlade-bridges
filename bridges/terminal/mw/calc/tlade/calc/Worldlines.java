// TLADe — H1 AVWAP displacement lines (worldlines), the terminal's calculation ported to C#.
// Java copy of tools/indicatorV3/calc/TLADeWorldlines.cs (for MotiveWave), line for line; the C# is checked against the
// terminal and this copy against the C# (tools/indicatorV3/mw/calc/test). Bar5, WlPoint, WlHold and Worldline, public
// classes of the same C# file, are in their own files as Java requires.
//
// COPY of the terminal, which is canonical: terminal/services/clientEngineService.ts (getET, getETMinutes,
// aggregate5mToH1, isQualityBreakout, detectDisplacements, findSwingAnchor, refineAnchorTo5m, trackWorldlines,
// findWorldlineHolds) and the selection in terminal/components/ChartSection.tsx computedWorldlines (FVG only, every
// live line plus the 4 most recently dead). LAGRANGE_PCT from terminal/services/strategy/params.ts.
// Verified against the golden case the terminal's own code writes (tools/indicatorV3/v3_sample.mjs → golden.worldlines);
// a change in the terminal must be ported here and the golden re-run.
//
// Pure: no NinjaTrader types. Bars are 5m, START time in Unix ms (NinjaTrader stamps a bar with its END time: the caller
// subtracts the 5 minutes), ascending, closed or not (nowMs decides).
package tlade.calc;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

public final class Worldlines
{
    private Worldlines() { }

    // clientEngineService.ts
    private static final double K_DISPLACEMENT = 1.0;
    private static final int LOOKBACK_BARS = 5;
    private static final double RTH_MINUTES_PER_DAY = 390;
    private static final double TF_MINUTES = 60;
    // strategy/params.ts
    public static final double LAGRANGE_PCT = 0.045;
    // ChartSection.tsx computedWorldlines
    private static final int DEAD_TAIL = 4;
    private static final long HOUR_MS = 3600000L, FIVE_MIN_MS = 300000L;

    private static final class Disp
    {
        long BarTs; int BarIndex; boolean Bull; double Body; String Intensity;
        boolean HasFvg; Long BirthTs; long AnchorTs; double AnchorPrice;
    }

    /** The ET clock of a timestamp (C#: EtMinutes(ts, out etMins, out etDate)). */
    public static final class Et
    {
        public final int etMins; public final String etDate;
        Et(int etMins, String etDate) { this.etMins = etMins; this.etDate = etDate; }
    }

    // ── getET / getETMinutes: pure arithmetic, US DST (2nd Sunday of March → 1st Sunday of November) ──
    private static long utc(int y, int m0, int d, int h) { return DotNet.utcMs(y, m0 + 1, d, h); }
    private static int dow(int y, int m0, int d) { return DotNet.dayOfWeek(DotNet.daysFromCivil(y, m0 + 1, d)); }

    // isEdtAt
    public static boolean isEdtAt(long ts)
    {
        int[] d = DotNet.civilFromDays(Math.floorDiv(ts, DotNet.DAY_MS));
        int year = d[0], month = d[1] - 1;
        boolean edt = false;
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

    public static Et etMinutes(long ts)
    {
        long local = ts + (isEdtAt(ts) ? -4 : -5) * 3600000L;
        int localHour = (int) (Math.floorMod(local, DotNet.DAY_MS) / 3600000L);
        int utcMinute = (int) (Math.floorMod(ts, 3600000L) / 60000L);
        int etMins = localHour * 60 + utcMinute;      // as getETMinutes: ET hour, UTC minute
        String etDate = DotNet.formatDays(Math.floorDiv(local, DotNet.DAY_MS));
        return new Et(etMins, etDate);
    }

    // ── aggregate5mToH1 ──
    public static List<Bar5> aggregateH1(List<Bar5> bars)
    {
        List<String> order = new ArrayList<>();
        Map<String, List<Bar5>> buckets = new HashMap<>();
        for (Bar5 c : bars)
        {
            Et et = etMinutes(c.T); int m = et.etMins; String dt = et.etDate;
            String key = dt + "#" + (m / 60);
            List<Bar5> arr = buckets.get(key);
            if (arr == null) { arr = new ArrayList<>(); buckets.put(key, arr); order.add(key); }
            arr.add(c);
        }
        List<Bar5> outp = new ArrayList<>();
        for (String k : order)
        {
            List<Bar5> arr = DotNet.orderByLong(buckets.get(k), b -> b.T, false);
            Bar5 first = arr.get(0); Bar5 last = arr.get(arr.size() - 1);
            double hi = first.H, lo = first.L, vol = 0;
            for (Bar5 c : arr) { if (c.H > hi) hi = c.H; if (c.L < lo) lo = c.L; vol += c.V; }
            outp.add(new Bar5(first.T, first.O, hi, lo, last.C, vol));
        }
        return DotNet.orderByLong(outp, b -> b.T, false);
    }

    private static boolean qualityBreakout(Bar5 curr, Bar5 prev, boolean bull)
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

    private static double hlc3(Bar5 c) { return (c.H + c.L + c.C) / 3; }

    /** SwingAnchor(h, di, bull, lookback, out ts, out price): { ts, price } as a small holder. */
    private static final class Anchor { long ts; double price; Anchor(long ts, double price) { this.ts = ts; this.price = price; } }

    private static Anchor swingAnchor(List<Bar5> h, int di, boolean bull, int lookback)
    {
        int minIdx = Math.max(2, di - lookback);
        for (int j = di; j >= minIdx; j--)
        {
            Bar5 cj = h.get(j);
            Bar5 l1 = j - 1 >= 0 ? h.get(j - 1) : null, l2 = j - 2 >= 0 ? h.get(j - 2) : null;
            Bar5 r1 = j + 1 <= di ? h.get(j + 1) : null, r2 = j + 2 <= di ? h.get(j + 2) : null;
            boolean pivot = bull
                ? (l1 == null || cj.L <= l1.L) && (l2 == null || cj.L <= l2.L) && (r1 == null || cj.L <= r1.L) && (r2 == null || cj.L <= r2.L)
                : (l1 == null || cj.H >= l1.H) && (l2 == null || cj.H >= l2.H) && (r1 == null || cj.H >= r1.H) && (r2 == null || cj.H >= r2.H);
            if (pivot) return new Anchor(cj.T, hlc3(cj));
        }
        return new Anchor(h.get(di).T, hlc3(h.get(di)));
    }

    // ── detectDisplacements ──
    private static List<Disp> detect(List<Bar5> h, double gviDaily)
    {
        List<Disp> outp = new ArrayList<>();
        if (h.size() < 3) return outp;
        boolean gviValid = !Double.isNaN(gviDaily) && !Double.isInfinite(gviDaily) && gviDaily > 0;
        double gviTf = gviValid ? gviDaily * Math.sqrt(TF_MINUTES / RTH_MINUTES_PER_DAY) * K_DISPLACEMENT : Double.POSITIVE_INFINITY;
        int lastClosed = h.size() - 2;
        for (int i = 1; i <= lastClosed; i++)
        {
            Bar5 c = h.get(i), prev = h.get(i - 1);
            Boolean dir = null;
            if (qualityBreakout(c, prev, true)) dir = true;
            else if (qualityBreakout(c, prev, false)) dir = false;
            if (dir == null) continue;
            boolean bull = dir;
            double body = Math.abs(c.C - c.O);
            boolean fvg = false; Long birth = null;
            if (i + 1 <= lastClosed)
            {
                Bar5 next = h.get(i + 1);
                fvg = bull ? next.L > prev.H : next.H < prev.L;
                if (fvg) birth = next.T + (long) (TF_MINUTES * 60000);   // the close of the H1 confirming the FVG
            }
            String intensity = body >= gviTf ? "STRONG" : fvg ? "REGULAR" : "WEAK";
            Anchor a = swingAnchor(h, i, bull, LOOKBACK_BARS);
            Disp d = new Disp();
            d.BarTs = c.T; d.BarIndex = i; d.Bull = bull; d.Body = body; d.Intensity = intensity; d.HasFvg = fvg; d.BirthTs = birth; d.AnchorTs = a.ts; d.AnchorPrice = a.price;
            outp.add(d);
        }
        return outp;
    }

    private static int rank(String s) { return "STRONG".equals(s) ? 3 : "REGULAR".equals(s) ? 2 : 1; }

    // ── trackWorldlines ──
    private static List<Worldline> track(List<Disp> disps, List<Bar5> b5, double em, long nowMs)
    {
        List<Worldline> outp = new ArrayList<>();
        if (b5.size() == 0 || disps.size() == 0) return outp;
        if (Double.isNaN(em) || Double.isInfinite(em) || em <= 0) return outp;
        double deathBuffer = LAGRANGE_PCT * em;
        Map<Long, Integer> tsToIdx = new HashMap<>();
        for (int i = 0; i < b5.size(); i++) tsToIdx.put(b5.get(i).T, i);

        List<String> order = new ArrayList<>();
        Map<String, Disp> canonical = new HashMap<>();
        for (Disp d : disps)
        {
            String key = (d.Bull ? "bull" : "bear") + "-" + d.AnchorTs;
            Disp prev = canonical.get(key);
            if (prev == null) { canonical.put(key, d); order.add(key); continue; }
            if (rank(d.Intensity) > rank(prev.Intensity))
            {
                Disp n = new Disp();
                n.BarTs = prev.BarTs; n.BarIndex = prev.BarIndex; n.Bull = d.Bull; n.Body = d.Body; n.Intensity = d.Intensity; n.HasFvg = d.HasFvg;
                n.BirthTs = prev.BirthTs != null ? prev.BirthTs : d.BirthTs; n.AnchorTs = d.AnchorTs; n.AnchorPrice = d.AnchorPrice;
                canonical.put(key, n);
            }
        }

        for (String key : order)
        {
            Disp d = canonical.get(key);
            // refineAnchorTo5m: the lowest low (bull) / highest high (bear) 5m bar inside the anchor's H1 bucket.
            long aTs = d.AnchorTs; double aPrice = d.AnchorPrice;
            int best = -1; double bestVal = d.Bull ? Double.POSITIVE_INFINITY : Double.NEGATIVE_INFINITY;
            long end = d.AnchorTs + HOUR_MS;
            for (int i = 0; i < b5.size(); i++)
            {
                Bar5 c = b5.get(i);
                if (c.T < d.AnchorTs) continue;
                if (c.T >= end) break;
                if (d.Bull) { if (c.L < bestVal) { bestVal = c.L; best = i; } }
                else { if (c.H > bestVal) { bestVal = c.H; best = i; } }
            }
            if (best >= 0) { aTs = b5.get(best).T; aPrice = hlc3(b5.get(best)); }
            Integer anchorIdxO = tsToIdx.get(aTs);
            if (anchorIdxO == null) continue;
            int anchorIdx = anchorIdxO;

            Worldline w = new Worldline();
            w.Id = (d.Bull ? "bull" : "bear") + "-" + d.AnchorTs; w.Bull = d.Bull; w.Intensity = d.Intensity; w.AnchorTs = aTs; w.AnchorPrice = aPrice; w.DisplacementBarTs = d.BarTs;
            double cumPV = 0, cumV = 0;
            // Judged from its birth (Stefano 4/12/2026); without one, from the displacement H1's close, as before.
            long minDeathTs = d.BirthTs != null ? d.BirthTs : d.BarTs + HOUR_MS;
            long armFrom = d.BirthTs != null ? d.BirthTs : Long.MIN_VALUE;
            boolean prevWrong = false; double prevLow = 0, prevHigh = 0;
            for (int i = anchorIdx; i < b5.size(); i++)
            {
                Bar5 bar = b5.get(i);
                double tp = (bar.H + bar.L + bar.C) / 3;
                double v = bar.V > 0 ? bar.V : 1;
                cumPV += tp * v; cumV += v;
                double avwap = cumV > 0 ? cumPV / cumV : tp;
                w.Series.add(new WlPoint(bar.T, avwap));
                boolean closed = bar.T + FIVE_MIN_MS <= nowMs;
                if (closed && prevWrong && bar.T >= minDeathTs)
                {
                    boolean accepted = w.Bull
                        ? bar.C < prevLow && bar.C < avwap - deathBuffer
                        : bar.C > prevHigh && bar.C > avwap + deathBuffer;
                    if (accepted) { w.Alive = false; w.DeathTs = bar.T; w.DeathPrice = bar.C; break; }
                }
                prevWrong = closed && bar.T >= armFrom && (w.Bull ? bar.C < avwap : bar.C > avwap);
                prevLow = bar.L; prevHigh = bar.H;
            }
            outp.add(w);
        }
        return outp;
    }

    // ── findWorldlineHolds ──
    private static List<WlHold> holds(Worldline w, List<Bar5> b5)
    {
        List<WlHold> holds = new ArrayList<>();
        if (!w.Alive || w.Series.size() == 0) return holds;
        Map<Long, Double> at = new HashMap<>();
        for (WlPoint p : w.Series) at.put(p.Ts, p.Value);
        boolean armed = false, touched = false;
        double lo = Double.POSITIVE_INFINITY, hi = Double.NEGATIVE_INFINITY;
        for (Bar5 c : b5)
        {
            Double vO = at.get(c.T);
            if (vO == null) continue;
            double v = vO;
            boolean beyond = w.Bull ? c.C > v : c.C < v;
            if (!armed) { if (w.Bull ? c.L > v : c.H < v) armed = true; continue; }
            if (!touched) { touched = c.L <= v && c.H >= v; lo = Double.POSITIVE_INFINITY; hi = Double.NEGATIVE_INFINITY; }
            if (!touched) continue;
            lo = Math.min(lo, c.L); hi = Math.max(hi, c.H);
            if (beyond) { WlHold h = new WlHold(); h.Ts = c.T; h.Low = lo; h.High = hi; holds.add(h); touched = false; armed = false; }
        }
        return holds;
    }

    /** The lines the chart draws: ChartSection computedWorldlines at 5m, RTH off. */
    public static List<Worldline> compute(List<Bar5> bars5m, double expectedMove, long nowMs)
    {
        if (Double.isNaN(expectedMove) || Double.isInfinite(expectedMove) || expectedMove <= 0 || bars5m.size() == 0) return new ArrayList<>();
        List<Bar5> h1 = aggregateH1(bars5m);
        List<Disp> disps = new ArrayList<>();
        for (Disp d : detect(h1, expectedMove)) if (d.HasFvg) disps.add(d);
        List<Worldline> all = track(disps, bars5m, expectedMove, nowMs);
        for (Worldline w : all) w.Holds = holds(w, bars5m);
        List<Worldline> alive = new ArrayList<>(), deadAll = new ArrayList<>();
        for (Worldline w : all) if (w.Alive) alive.add(w);
        for (Worldline w : all) if (!w.Alive) deadAll.add(w);
        List<Worldline> dead = DotNet.orderByLong(deadAll, w -> w.DeathTs != null ? w.DeathTs : 0, true);
        alive.addAll(dead.subList(0, Math.min(DEAD_TAIL, dead.size())));
        return alive;
    }
}
