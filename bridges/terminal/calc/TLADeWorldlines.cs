// TLADe — H1 AVWAP displacement lines (worldlines), the terminal's calculation ported to C#.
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
using System;
using System.Collections.Generic;
using System.Linq;

namespace TLADe.Calc
{
    public sealed class Bar5
    {
        public long T; public double O, H, L, C, V;
        public Bar5(long t, double o, double h, double l, double c, double v) { T = t; O = o; H = h; L = l; C = c; V = v; }
    }

    public sealed class WlPoint { public long Ts; public double Value; public WlPoint(long ts, double v) { Ts = ts; Value = v; } }
    public sealed class WlHold { public long Ts; public double Low, High; }

    public sealed class Worldline
    {
        public string Id;
        public bool Bull;
        public string Intensity;          // STRONG / REGULAR / WEAK
        public long AnchorTs; public double AnchorPrice;
        public long DisplacementBarTs;
        public List<WlPoint> Series = new List<WlPoint>();
        public bool Alive = true;
        public long? DeathTs; public double? DeathPrice;
        public List<WlHold> Holds = new List<WlHold>();
    }

    public static class Worldlines
    {
        // clientEngineService.ts
        const double K_DISPLACEMENT = 1.0;
        const int LOOKBACK_BARS = 5;
        const double RTH_MINUTES_PER_DAY = 390;
        const double TF_MINUTES = 60;
        // strategy/params.ts
        public const double LAGRANGE_PCT = 0.045;
        // ChartSection.tsx computedWorldlines
        const int DEAD_TAIL = 4;
        const long HOUR_MS = 3600000L, FIVE_MIN_MS = 300000L;

        sealed class Disp
        {
            public long BarTs; public int BarIndex; public bool Bull; public double Body; public string Intensity;
            public bool HasFvg; public long? BirthTs; public long AnchorTs; public double AnchorPrice;
        }

        // ── getET / getETMinutes: pure arithmetic, US DST (2nd Sunday of March → 1st Sunday of November) ──
        static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        static long Utc(int y, int m0, int d, int h) { return (long)(new DateTime(y, m0 + 1, d, h, 0, 0, DateTimeKind.Utc) - Epoch).TotalMilliseconds; }
        static int Dow(int y, int m0, int d) { return (int)new DateTime(y, m0 + 1, d, 0, 0, 0, DateTimeKind.Utc).DayOfWeek; }

        // isEdtAt
        public static bool IsEdtAt(long ts)
        {
            DateTime d = Epoch.AddMilliseconds(ts);
            int year = d.Year, month = d.Month - 1;
            bool edt = false;
            if (month > 2 && month < 10) edt = true;
            else if (month == 2)
            {
                int firstSunday = (7 - Dow(year, 2, 1)) % 7 + 1;
                edt = ts >= Utc(year, 2, firstSunday + 7, 7);
            }
            else if (month == 10)
            {
                int firstSunday = (7 - Dow(year, 10, 1)) % 7 + 1;
                edt = ts < Utc(year, 10, firstSunday, 6);
            }
            return edt;
        }

        public static void EtMinutes(long ts, out int etMins, out string etDate)
        {
            DateTime d = Epoch.AddMilliseconds(ts);
            DateTime local = Epoch.AddMilliseconds(ts + (IsEdtAt(ts) ? -4 : -5) * 3600000L);
            etMins = local.Hour * 60 + d.Minute;      // as getETMinutes: ET hour, UTC minute
            etDate = local.ToString("yyyy-MM-dd");
        }

        // ── aggregate5mToH1 ──
        public static List<Bar5> AggregateH1(List<Bar5> bars)
        {
            var order = new List<string>();
            var buckets = new Dictionary<string, List<Bar5>>();
            foreach (var c in bars)
            {
                int m; string dt; EtMinutes(c.T, out m, out dt);
                string key = dt + "#" + (m / 60);
                List<Bar5> arr;
                if (!buckets.TryGetValue(key, out arr)) { arr = new List<Bar5>(); buckets[key] = arr; order.Add(key); }
                arr.Add(c);
            }
            var outp = new List<Bar5>();
            foreach (var k in order)
            {
                var arr = buckets[k].OrderBy(b => b.T).ToList();
                var first = arr[0]; var last = arr[arr.Count - 1];
                double hi = first.H, lo = first.L, vol = 0;
                foreach (var c in arr) { if (c.H > hi) hi = c.H; if (c.L < lo) lo = c.L; vol += c.V; }
                outp.Add(new Bar5(first.T, first.O, hi, lo, last.C, vol));
            }
            return outp.OrderBy(b => b.T).ToList();
        }

        static bool QualityBreakout(Bar5 curr, Bar5 prev, bool bull)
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

        static double Hlc3(Bar5 c) { return (c.H + c.L + c.C) / 3; }

        static void SwingAnchor(List<Bar5> h, int di, bool bull, int lookback, out long ts, out double price)
        {
            int minIdx = Math.Max(2, di - lookback);
            for (int j = di; j >= minIdx; j--)
            {
                Bar5 cj = h[j];
                Bar5 l1 = j - 1 >= 0 ? h[j - 1] : null, l2 = j - 2 >= 0 ? h[j - 2] : null;
                Bar5 r1 = j + 1 <= di ? h[j + 1] : null, r2 = j + 2 <= di ? h[j + 2] : null;
                bool pivot = bull
                    ? (l1 == null || cj.L <= l1.L) && (l2 == null || cj.L <= l2.L) && (r1 == null || cj.L <= r1.L) && (r2 == null || cj.L <= r2.L)
                    : (l1 == null || cj.H >= l1.H) && (l2 == null || cj.H >= l2.H) && (r1 == null || cj.H >= r1.H) && (r2 == null || cj.H >= r2.H);
                if (pivot) { ts = cj.T; price = Hlc3(cj); return; }
            }
            ts = h[di].T; price = Hlc3(h[di]);
        }

        // ── detectDisplacements ──
        static List<Disp> Detect(List<Bar5> h, double gviDaily)
        {
            var outp = new List<Disp>();
            if (h.Count < 3) return outp;
            bool gviValid = !double.IsNaN(gviDaily) && !double.IsInfinity(gviDaily) && gviDaily > 0;
            double gviTf = gviValid ? gviDaily * Math.Sqrt(TF_MINUTES / RTH_MINUTES_PER_DAY) * K_DISPLACEMENT : double.PositiveInfinity;
            int lastClosed = h.Count - 2;
            for (int i = 1; i <= lastClosed; i++)
            {
                Bar5 c = h[i], prev = h[i - 1];
                bool? dir = null;
                if (QualityBreakout(c, prev, true)) dir = true;
                else if (QualityBreakout(c, prev, false)) dir = false;
                if (dir == null) continue;
                bool bull = dir.Value;
                double body = Math.Abs(c.C - c.O);
                bool fvg = false; long? birth = null;
                if (i + 1 <= lastClosed)
                {
                    Bar5 next = h[i + 1];
                    fvg = bull ? next.L > prev.H : next.H < prev.L;
                    if (fvg) birth = next.T + (long)(TF_MINUTES * 60000);   // the close of the H1 confirming the FVG
                }
                string intensity = body >= gviTf ? "STRONG" : fvg ? "REGULAR" : "WEAK";
                long ats; double ap; SwingAnchor(h, i, bull, LOOKBACK_BARS, out ats, out ap);
                outp.Add(new Disp { BarTs = c.T, BarIndex = i, Bull = bull, Body = body, Intensity = intensity, HasFvg = fvg, BirthTs = birth, AnchorTs = ats, AnchorPrice = ap });
            }
            return outp;
        }

        static int Rank(string s) { return s == "STRONG" ? 3 : s == "REGULAR" ? 2 : 1; }

        // ── trackWorldlines ──
        static List<Worldline> Track(List<Disp> disps, List<Bar5> b5, double em, long nowMs)
        {
            var outp = new List<Worldline>();
            if (b5.Count == 0 || disps.Count == 0) return outp;
            if (double.IsNaN(em) || double.IsInfinity(em) || em <= 0) return outp;
            double deathBuffer = LAGRANGE_PCT * em;
            var tsToIdx = new Dictionary<long, int>();
            for (int i = 0; i < b5.Count; i++) tsToIdx[b5[i].T] = i;

            var order = new List<string>();
            var canonical = new Dictionary<string, Disp>();
            foreach (var d in disps)
            {
                string key = (d.Bull ? "bull" : "bear") + "-" + d.AnchorTs;
                Disp prev;
                if (!canonical.TryGetValue(key, out prev)) { canonical[key] = d; order.Add(key); continue; }
                if (Rank(d.Intensity) > Rank(prev.Intensity))
                    canonical[key] = new Disp { BarTs = prev.BarTs, BarIndex = prev.BarIndex, Bull = d.Bull, Body = d.Body, Intensity = d.Intensity, HasFvg = d.HasFvg, BirthTs = prev.BirthTs ?? d.BirthTs, AnchorTs = d.AnchorTs, AnchorPrice = d.AnchorPrice };
            }

            foreach (var key in order)
            {
                Disp d = canonical[key];
                // refineAnchorTo5m: the lowest low (bull) / highest high (bear) 5m bar inside the anchor's H1 bucket.
                long aTs = d.AnchorTs; double aPrice = d.AnchorPrice;
                int best = -1; double bestVal = d.Bull ? double.PositiveInfinity : double.NegativeInfinity;
                long end = d.AnchorTs + HOUR_MS;
                for (int i = 0; i < b5.Count; i++)
                {
                    Bar5 c = b5[i];
                    if (c.T < d.AnchorTs) continue;
                    if (c.T >= end) break;
                    if (d.Bull) { if (c.L < bestVal) { bestVal = c.L; best = i; } }
                    else { if (c.H > bestVal) { bestVal = c.H; best = i; } }
                }
                if (best >= 0) { aTs = b5[best].T; aPrice = Hlc3(b5[best]); }
                int anchorIdx;
                if (!tsToIdx.TryGetValue(aTs, out anchorIdx)) continue;

                var w = new Worldline { Id = (d.Bull ? "bull" : "bear") + "-" + d.AnchorTs, Bull = d.Bull, Intensity = d.Intensity, AnchorTs = aTs, AnchorPrice = aPrice, DisplacementBarTs = d.BarTs };
                double cumPV = 0, cumV = 0;
                // Judged from its birth (Stefano 4/12/2026); without one, from the displacement H1's close, as before.
                long minDeathTs = d.BirthTs ?? d.BarTs + HOUR_MS;
                long armFrom = d.BirthTs ?? long.MinValue;
                bool prevWrong = false; double prevLow = 0, prevHigh = 0;
                for (int i = anchorIdx; i < b5.Count; i++)
                {
                    Bar5 bar = b5[i];
                    double tp = (bar.H + bar.L + bar.C) / 3;
                    double v = bar.V > 0 ? bar.V : 1;
                    cumPV += tp * v; cumV += v;
                    double avwap = cumV > 0 ? cumPV / cumV : tp;
                    w.Series.Add(new WlPoint(bar.T, avwap));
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
                outp.Add(w);
            }
            return outp;
        }

        // ── findWorldlineHolds ──
        static List<WlHold> Holds(Worldline w, List<Bar5> b5)
        {
            var holds = new List<WlHold>();
            if (!w.Alive || w.Series.Count == 0) return holds;
            var at = new Dictionary<long, double>();
            foreach (var p in w.Series) at[p.Ts] = p.Value;
            bool armed = false, touched = false;
            double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
            foreach (var c in b5)
            {
                double v;
                if (!at.TryGetValue(c.T, out v)) continue;
                bool beyond = w.Bull ? c.C > v : c.C < v;
                if (!armed) { if (w.Bull ? c.L > v : c.H < v) armed = true; continue; }
                if (!touched) { touched = c.L <= v && c.H >= v; lo = double.PositiveInfinity; hi = double.NegativeInfinity; }
                if (!touched) continue;
                lo = Math.Min(lo, c.L); hi = Math.Max(hi, c.H);
                if (beyond) { holds.Add(new WlHold { Ts = c.T, Low = lo, High = hi }); touched = false; armed = false; }
            }
            return holds;
        }

        /// <summary>The lines the chart draws: ChartSection computedWorldlines at 5m, RTH off.</summary>
        public static List<Worldline> Compute(List<Bar5> bars5m, double expectedMove, long nowMs)
        {
            if (double.IsNaN(expectedMove) || double.IsInfinity(expectedMove) || expectedMove <= 0 || bars5m.Count == 0) return new List<Worldline>();
            var h1 = AggregateH1(bars5m);
            var disps = Detect(h1, expectedMove).Where(d => d.HasFvg).ToList();
            var all = Track(disps, bars5m, expectedMove, nowMs);
            foreach (var w in all) w.Holds = Holds(w, bars5m);
            var alive = all.Where(w => w.Alive).ToList();
            var dead = all.Where(w => !w.Alive).OrderByDescending(w => w.DeathTs ?? 0).Take(DEAD_TAIL).ToList();
            alive.AddRange(dead);
            return alive;
        }
    }
}
