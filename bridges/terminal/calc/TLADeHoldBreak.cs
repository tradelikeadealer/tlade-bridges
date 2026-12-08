// TLADe — the terminal's live Hold/Break of the published walls, ported to C# (6 December 2026).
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
using System;
using System.Collections.Generic;
using System.Linq;

namespace TLADe.Calc
{
    /// <summary>A confluence: a price (within the wall's tolerance) or a zone (containing the wall), worth some points.</summary>
    public sealed class HbSource { public bool Zone; public double Price, Low, High, Points; public string Tag; }

    public static class HoldBreak
    {
        public const double W_POINT = 0.04;                       // scoring_v2.ts
        static double Logit(double p) { return Math.Log(p / (1 - p)); }
        static double Sigmoid(double x) { return 1 / (1 + Math.Exp(-x)); }
        static double Clamp01(double p) { return Math.Min(0.999, Math.Max(0.001, p)); }
        static double Move(double hold, double points) { return Sigmoid(Logit(Clamp01(hold)) + W_POINT * points); }

        // ── Step 1: the wall's state today (computeWallState, applyWallStateHB) ──────────────────────────────────────
        /// <summary>virgin / held / flipped of a strike over the bars of the day.</summary>
        public static string WallState(double k, List<Bar5> day, double tol)
        {
            bool above = false, below = false, touched = false;
            foreach (var c in day)
            {
                if (c.L - tol <= k && k <= c.H + tol) touched = true;
                if (c.C > k) above = true;
                else if (c.C < k) below = true;
            }
            if (above && below) return "flipped";
            return touched ? "held" : "virgin";
        }

        /// <summary>A wall's hold after its state today. day: the bars of the last bar's futures day (none: unchanged).</summary>
        public static double WithWallState(double hold, double strike, List<Bar5> day)
        {
            if (day == null || day.Count == 0) return hold;
            string st = WallState(strike, day, Math.Max(2, strike * 0.0005));
            return Move(hold, st == "flipped" ? 1 : 2);
        }

        // ── Step 2: the confluences ──────────────────────────────────────────────────────────────────────────────────
        /// <summary>A wall's hold after the confluences (unchanged when none is in reach).</summary>
        public static double WithConfluences(double hold, double strike, List<HbSource> src)
        {
            if (src == null || src.Count == 0) return hold;
            double tol = Math.Max(2.0, strike * 0.0003), total = 0;
            foreach (var s in src)
                if (s.Zone ? (strike >= s.Low && strike <= s.High) : Math.Abs(s.Price - strike) <= tol) total += s.Points;
            return total == 0 ? hold : Move(hold, total);
        }

        /// <summary>Every confluence the terminal builds from its bars and the snapshot (computeClientEngines merged with
        /// computeLiveRefresh, then App.tsx's systemLevels). bars: 5m, closed; daily: the daily series (null = from the bars);
        /// nowMs: the clock the terminal reads (the AVWAP's day, the previous day of the value area, PDH/PDL/PWH/PWL);
        /// em: the Expected Move of the H1 lines (system.expectedRange); sys: the system levels, the RTH band already anchored.</summary>
        public static List<HbSource> Sources(List<Bar5> bars, List<Bar5> daily, long nowMs, double em, SystemLevels sys)
        {
            var src = new List<HbSource>();
            if (bars == null || bars.Count == 0) return src;
            Action<double, double, string> point = (p, w, tag) => { if (!double.IsNaN(p) && !double.IsInfinity(p)) src.Add(new HbSource { Price = p, Points = w, Tag = tag }); };
            // technicalLevels: PDH / PDL +1, PWH / PWL +1.5
            foreach (var l in Structure.PaLevels(bars, daily, nowMs))
                point(l.Price, l.Label == "PWH" || l.Label == "PWL" ? 1.5 : 1, l.Label);
            // indicatorLevels: VAH / VAL (POC is a target, not credited), the four AVWAP, Asia / EU / US highs and lows, EM RTH
            var va = ValueArea(PrevDayBars(bars, nowMs));
            if (va != null) { point(va[1], 1, "VAH"); point(va[2], 1, "VAL"); }
            foreach (var a in Avwap(bars, nowMs)) point(a.Value, 1, a.Key);
            foreach (var s in SessionLevels(bars)) if (!s.Key.StartsWith("Pre")) point(s.Value, 1, s.Key);
            var rth = Structure.EmRth(bars, sys != null ? sys.EmRangeRth ?? 0 : 0);
            if (rth != null) { point(rth[0], 1, "EMHi_RTH"); point(rth[1], 1, "EMLo_RTH"); }
            // bosMarkers by timeframe; fvgZones = the H1 breakouts' FVG
            var bos = Structure.Breakouts(bars, daily);
            foreach (var b in bos)
            {
                double w = b.Tf == "H1" ? 1 : b.Tf == "H4" ? 1.5 : b.Tf == "D" || b.Tf == "W" ? 2 : 0;
                if (w > 0) point(b.Price, w, "BO_" + b.Tf);
            }
            // worldlines: the live ones, at their last AVWAP value
            if (!double.IsNaN(em) && em > 0)
                foreach (var wl in Worldlines.Compute(bars, em, bars[bars.Count - 1].T + 300000L))
                    if (wl.Alive && wl.Series.Count > 0) point(wl.Series[wl.Series.Count - 1].Value, 1, "worldline");
            foreach (var b in bos)
                if (b.Tf == "H1" && b.HasFvg && b.FvgTop.HasValue && b.FvgBottom.HasValue)
                    src.Add(new HbSource { Zone = true, Low = Math.Min(b.FvgBottom.Value, b.FvgTop.Value), High = Math.Max(b.FvgBottom.Value, b.FvgTop.Value), Points = 1, Tag = "FVG" });
            // systemLevels (App.tsx): the band edges, +1 each; the RTH pair counts here too, as in the terminal
            if (sys != null)
            {
                Action<double?, string> edge = (v, tag) => { if (v.HasValue) point(v.Value, 1, tag); };
                edge(sys.VolBandHigh, "VolHi"); edge(sys.VolBandLow, "VolLo"); edge(sys.EmHigh, "EMHi"); edge(sys.EmLow, "EMLo");
                edge(sys.EmHighRth, "EMHi_RTH"); edge(sys.EmLowRth, "EMLo_RTH");
            }
            return src;
        }

        // ── The bars of the last bar's futures day (App.tsx, rthOnly off) ────────────────────────────────────────────
        public static List<Bar5> DayBars(List<Bar5> bars)
        {
            if (bars == null || bars.Count == 0) return new List<Bar5>();
            string day = Structure.FuturesDay(bars[bars.Count - 1].T);
            return bars.Where(b => Structure.FuturesDay(b.T) == day).ToList();
        }

        // ── filterPrevDayBars: the first weekday before the clock's UTC date with 10 or more bars in 09:30-16:00 ET ──
        public static List<Bar5> PrevDayBars(List<Bar5> bars, long nowMs)
        {
            var epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var day = epoch.AddMilliseconds(nowMs).Date;
            for (int step = 0; step < 14; step++)
            {
                day = day.AddDays(-1);
                if (day.DayOfWeek == DayOfWeek.Saturday || day.DayOfWeek == DayOfWeek.Sunday) continue;
                string key = day.ToString("yyyy-MM-dd");
                var rth = new List<Bar5>();
                foreach (var c in bars)
                {
                    int m; string d; Worldlines.EtMinutes(c.T, out m, out d);
                    if (d == key && m >= 570 && m <= 960) rth.Add(c);
                }
                if (rth.Count >= 10) return rth;
            }
            return new List<Bar5>();
        }

        // ── buildVP: { poc, vah, val } at 0.25, 70% value area; null without bars ────────────────────────────────────
        public static double[] ValueArea(List<Bar5> bars)
        {
            if (bars == null || bars.Count == 0) return null;
            const double tick = 0.25;
            var vol = new Dictionary<double, double>(); var order = new List<double>();   // insertion order, as a JS Map
            double total = 0;
            foreach (var b in bars)
            {
                double v = b.V > 0 ? b.V : Math.Max(1, (b.H - b.L) * 100);
                double hi = RoundToTick(b.H, tick), lo = RoundToTick(b.L, tick);
                int ticks = Math.Max(1, (int)JsRound((hi - lo) / tick) + 1);
                double per = v / ticks;
                for (double p = lo; p <= hi + tick * 0.01; p += tick)
                {
                    double r = RoundToTick(p, tick);
                    double cur;
                    if (vol.TryGetValue(r, out cur)) vol[r] = cur + per; else { vol[r] = 0 + per; order.Add(r); }
                }
                total += v;
            }
            if (order.Count == 0) return null;
            double poc = 0, maxV = double.NegativeInfinity;
            foreach (var p in order) if (vol[p] > maxV) { maxV = vol[p]; poc = p; }
            var prices = order.OrderBy(x => x).ToList();
            double target = total * 0.70, cum = vol[poc];
            int i0 = prices.IndexOf(poc), loI = i0 - 1, hiI = i0 + 1;
            double vah = poc, val = poc;
            while (cum < target && (loI >= 0 || hiI < prices.Count))
            {
                double loV = loI >= 0 ? vol[prices[loI]] : -1, hiV = hiI < prices.Count ? vol[prices[hiI]] : -1;
                if (hiV >= loV && hiI < prices.Count) { cum += hiV; vah = prices[hiI++]; }
                else if (loI >= 0) { cum += loV; val = prices[loI--]; }
                else if (hiI < prices.Count) { cum += hiV; vah = prices[hiI++]; }
            }
            return new[] { poc, vah, val };
        }

        // ── computeAVWAP: aVW / eVW / uVW / pdVW of the clock's futures day (else the last in the bars), to the cent ──
        public static List<KeyValuePair<string, double>> Avwap(List<Bar5> bars, long nowMs)
        {
            var o = new List<KeyValuePair<string, double>>();
            if (bars == null || bars.Count == 0) return o;
            int n = bars.Count;
            var fd = new string[n]; var mins = new int[n];
            for (int i = 0; i < n; i++) { string d; Worldlines.EtMinutes(bars[i].T, out mins[i], out d); fd[i] = Structure.FuturesDay(bars[i].T); }
            var days = fd.Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
            string fdNow = Structure.FuturesDay(nowMs);
            string last = days.Contains(fdNow) ? fdNow : days[days.Count - 1];
            int iNow = days.IndexOf(last);
            string prev = iNow > 0 ? days[iNow - 1] : null;
            const int EU = 180, US = 570, ASIA = 1080;
            var anchors = new KeyValuePair<string, Func<string, int, bool>>[]
            {
                new KeyValuePair<string, Func<string, int, bool>>("aVW", (d, m) => d == last),
                new KeyValuePair<string, Func<string, int, bool>>("eVW", (d, m) => d == last && m >= EU && m < ASIA),
                new KeyValuePair<string, Func<string, int, bool>>("uVW", (d, m) => d == last && m >= US && m < ASIA),
                new KeyValuePair<string, Func<string, int, bool>>("pdVW", (d, m) => prev != null && (d == last || (d == prev && m >= US && m < ASIA))),
            };
            foreach (var a in anchors)
            {
                double pv = 0, v = 0;
                for (int i = 0; i < n; i++)
                {
                    if (!a.Value(fd[i], mins[i])) continue;
                    var b = bars[i];
                    double tp = (b.H + b.L + b.C) / 3, vol = b.V > 0 ? b.V : 1;
                    pv += tp * vol; v += vol;
                }
                if (v > 0) o.Add(new KeyValuePair<string, double>(a.Key, ToFixed2(pv / v)));
            }
            return o;
        }

        // ── computeSessionBoxLevels: each session's high and low on the last bar's futures day ───────────────────────
        static readonly int[][] Sess = { new[] { 1080, 120 }, new[] { 120, 180 }, new[] { 180, 480 }, new[] { 480, 570 }, new[] { 570, 1020 } };
        static readonly string[] SessHi = { "AsiaH", "PreEUH", "EUH", "PreH", "USH" }, SessLo = { "AsiaL", "PreEUL", "EUL", "PreL", "USL" };
        public static List<KeyValuePair<string, double>> SessionLevels(List<Bar5> bars)
        {
            var o = new List<KeyValuePair<string, double>>();
            if (bars == null || bars.Count == 0) return o;
            long lastT = bars.Max(b => b.T);
            string day = Structure.FuturesDay(lastT);
            for (int k = 0; k < Sess.Length; k++)
            {
                int st = Sess[k][0], en = Sess[k][1];
                double hi = double.NegativeInfinity, lo = double.PositiveInfinity; bool any = false;
                foreach (var b in bars)
                {
                    int m; string d; Worldlines.EtMinutes(b.T, out m, out d);
                    bool inS = st > en ? (m >= st || m < en) : (m >= st && m < en);
                    if (!inS || Structure.FuturesDay(b.T) != day) continue;
                    any = true; hi = Math.Max(hi, b.H); lo = Math.Min(lo, b.L);
                }
                if (!any) continue;
                o.Add(new KeyValuePair<string, double>(SessHi[k], hi));
                o.Add(new KeyValuePair<string, double>(SessLo[k], lo));
            }
            return o;
        }

        // ── JavaScript's arithmetic where it differs from .NET's ─────────────────────────────────────────────────────
        static double JsRound(double x) { return Math.Floor(x + 0.5); }                       // Math.round: halves up
        static double RoundToTick(double price, double tick) { return JsRound(price / tick) * tick; }

        /// <summary>parseFloat(x.toFixed(2)): the integer n nearest to 100x on the exact binary value, the larger on a tie,
        /// then n / 100. Exact for every price (|x| from 2^-9 to 2^53); outside that, the plain rounding.</summary>
        public static double ToFixed2(double x)
        {
            if (double.IsNaN(x) || double.IsInfinity(x) || x == 0) return x;
            bool neg = x < 0; double a = neg ? -x : x;
            long bits = BitConverter.DoubleToInt64Bits(a);
            int exp = (int)((bits >> 52) & 0x7FF) - 1075;
            long mant = (bits & 0xFFFFFFFFFFFFFL) | (1L << 52);
            double r;
            if (exp >= 0) r = a;
            else if (-exp > 61) r = Math.Round(a * 100, MidpointRounding.AwayFromZero) / 100;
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
}
