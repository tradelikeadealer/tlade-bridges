// TLADe — breakouts (H1/H4/D with FVG) and the four session AVWAP curves, the terminal's calculation ported to C#.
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
using System;
using System.Collections.Generic;

namespace TLADe.Calc
{
    public sealed class Breakout
    {
        public long Time; public double Price; public bool Bull; public string Tf;
        public bool Invalidated, HasFvg, FvgMitigated;
        public double? FvgTop, FvgBottom; public long? FvgTime;
        public string Label { get { return "BO " + (Bull ? "L" : "S") + " " + Tf; } }
    }

    public sealed class AvwapPoint { public long T; public double V; public AvwapPoint(long t, double v) { T = t; V = v; } }   // T: Unix seconds

    public sealed class SessionAvwap
    {
        public List<AvwapPoint> Asia = new List<AvwapPoint>(), Eu = new List<AvwapPoint>(), Us = new List<AvwapPoint>(), Prev = new List<AvwapPoint>();
    }

    public sealed class SessionBox { public long Start, End; public double High, Low; public string Session; }   // Start/End: bar start, ms
    public sealed class PaLevel { public string Label; public double Price; public long? AnchorSec; }

    public static class Structure
    {
        // sessionAvwap.ts SESSION_MINUTES
        public const int ASIA_START = 1080, EU_START = 180, USA_START = 570;
        const long HOUR_MS = 3600000L;

        // ── globexBucketStart: period bucket anchored at 18:00 ET, with the DST of the bar itself ──
        public static long GlobexBucketStart(long ts, long periodMs)
        {
            long off = ((Worldlines.IsEdtAt(ts) ? 22L : 23L) * HOUR_MS) % periodMs;
            return (long)Math.Floor((double)(ts - off) / periodMs) * periodMs + off;
        }

        // ── aggregateForBO ──
        static List<Bar5> AggregateForBO(List<Bar5> bars, long periodMs)
        {
            var result = new List<Bar5>();
            Bar5 bucket = null; long bucketStart = 0;
            foreach (var b in bars)
            {
                long slot = GlobexBucketStart(b.T, periodMs);
                if (bucket == null || slot != bucketStart)
                {
                    if (bucket != null) result.Add(bucket);
                    bucketStart = slot;
                    bucket = new Bar5(slot, b.O, b.H, b.L, b.C, 0);
                }
                else
                {
                    bucket.H = Math.Max(bucket.H, b.H);
                    bucket.L = Math.Min(bucket.L, b.L);
                    bucket.C = b.C;
                }
            }
            if (bucket != null) result.Add(bucket);
            return result;
        }

        // ── aggregateDailyForBO: ET trading day, 18:00 ET boundary (fallback when no daily series) ──
        static List<Bar5> AggregateDailyForBO(List<Bar5> bars)
        {
            var result = new List<Bar5>();
            Bar5 bucket = null; string currentDay = null;
            foreach (var b in bars)
            {
                int etM; string etDate; Worldlines.EtMinutes(b.T, out etM, out etDate);
                string dayKey = etM >= ASIA_START
                    ? DateTime.ParseExact(etDate, "yyyy-MM-dd", null).AddDays(1).ToString("yyyy-MM-dd")
                    : etDate;
                if (dayKey != currentDay)
                {
                    if (bucket != null) result.Add(bucket);
                    currentDay = dayKey;
                    bucket = new Bar5(b.T, b.O, b.H, b.L, b.C, 0);
                }
                else
                {
                    bucket.H = Math.Max(bucket.H, b.H);
                    bucket.L = Math.Min(bucket.L, b.L);
                    bucket.C = b.C;
                }
            }
            if (bucket != null) result.Add(bucket);
            return result;
        }

        // ── detectBO: quality breakout + FVG, closed bars only (the last bar is still forming) ──
        static List<Breakout> DetectBO(List<Bar5> bars, string tf)
        {
            var bos = new List<Breakout>();
            int lastClosedIdx = bars.Count - 2;
            for (int i = 1; i <= lastClosedIdx; i++)
            {
                var curr = bars[i]; var prev = bars[i - 1];

                if (curr.C > prev.H)
                {
                    bool bodyOk = (curr.C - prev.H) > (curr.H - curr.C);
                    bool hasFVG = false;
                    if (i + 1 <= lastClosedIdx) hasFVG = bars[i + 1].L > prev.H;
                    bool invalidated = false, strong = false;
                    for (int j = i + 1; j <= lastClosedIdx; j++)
                    {
                        var b = bars[j];
                        if (b.C < prev.H)
                        {
                            invalidated = true;
                            double bearBody = b.O - b.C;
                            if (b.C < b.O && bearBody > (b.C - b.L) && bearBody > 0) { strong = true; break; }
                        }
                    }
                    if ((bodyOk && !invalidated) || (hasFVG && !strong))
                    {
                        var bo = new Breakout { Time = prev.T, Price = prev.H, Bull = true, Tf = tf, Invalidated = invalidated, HasFvg = hasFVG };
                        if (hasFVG && i + 1 <= lastClosedIdx)
                        {
                            bo.FvgTop = bars[i + 1].L; bo.FvgBottom = prev.H; bo.FvgTime = prev.T;
                            for (int j = i + 2; j <= lastClosedIdx; j++) { if (bars[j].L < bo.FvgTop.Value) { bo.FvgMitigated = true; break; } }
                        }
                        bos.Add(bo);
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
                        var b = bars[j];
                        if (b.C > prev.L)
                        {
                            invalidated = true;
                            double bullBody = b.C - b.O;
                            if (b.C > b.O && bullBody > (b.H - b.C) && bullBody > 0) { strong = true; break; }
                        }
                    }
                    if ((bodyOk && !invalidated) || (hasFVG && !strong))
                    {
                        var bo = new Breakout { Time = prev.T, Price = prev.L, Bull = false, Tf = tf, Invalidated = invalidated, HasFvg = hasFVG };
                        if (hasFVG && i + 1 <= lastClosedIdx)
                        {
                            bo.FvgTop = prev.L; bo.FvgBottom = bars[i + 1].H; bo.FvgTime = prev.T;
                            for (int j = i + 2; j <= lastClosedIdx; j++) { if (bars[j].H > bo.FvgBottom.Value) { bo.FvgMitigated = true; break; } }
                        }
                        bos.Add(bo);
                    }
                }
            }
            return bos;
        }

        // ── detectBreakouts: H1/H4 from the 5m bars, D from the daily series; last bull + last bear per timeframe ──
        public static List<Breakout> Breakouts(List<Bar5> intraday5m, List<Bar5> daily)
        {
            var markers = new List<Breakout>();
            if (intraday5m == null || intraday5m.Count < 20) return markers;
            var h1 = AggregateForBO(intraday5m, HOUR_MS);
            var h4 = AggregateForBO(intraday5m, 4 * HOUR_MS);
            var d = (daily != null && daily.Count >= 3) ? daily : AggregateDailyForBO(intraday5m);
            foreach (var pair in new[] { Tuple.Create(h1, "H1"), Tuple.Create(h4, "H4"), Tuple.Create(d, "D") })
            {
                var all = DetectBO(pair.Item1, pair.Item2);
                Breakout lastBull = null, lastBear = null;
                foreach (var b in all) { if (b.Bull) lastBull = b; else lastBear = b; }
                if (lastBull != null) markers.Add(lastBull);
                if (lastBear != null) markers.Add(lastBear);
            }
            return markers;
        }

        // ── computeSessionAvwap: Asia from 18:00, EU from 03:00, US from 09:30, US PD = yesterday's US carried on ──
        public static SessionAvwap Avwap(List<Bar5> candles)
        {
            var r = new SessionAvwap();
            double asiaPV = 0, asiaVol = 0, euPV = 0, euVol = 0, usaPV = 0, usaVol = 0, prevPV = 0, prevVol = 0;
            for (int i = 0; i < candles.Count; i++)
            {
                var c = candles[i];
                long ts = c.T;
                long t = (long)Math.Floor(ts / 1000.0);
                double vol = c.V != 0 ? c.V : 1;
                double price = (c.H + c.L + c.C) / 3;

                int etMins; string dd; Worldlines.EtMinutes(ts, out etMins, out dd);
                long prevTs = i > 0 ? candles[i - 1].T : ts;
                int etMinsPrev; Worldlines.EtMinutes(prevTs, out etMinsPrev, out dd);
                double gapHours = i > 0 ? (ts - prevTs) / 3600000.0 : 0;

                bool dayReset = (etMins >= ASIA_START && etMinsPrev < ASIA_START) || (gapHours > 6 && etMins >= ASIA_START);
                if (dayReset)
                {
                    if (usaVol > 0) { prevPV = usaPV; prevVol = usaVol; r.Prev.Clear(); }
                    asiaPV = 0; asiaVol = 0; r.Asia.Clear();
                    euPV = 0; euVol = 0; r.Eu.Clear();
                    usaPV = 0; usaVol = 0; r.Us.Clear();
                }
                bool euReset = (etMins >= EU_START && etMinsPrev < EU_START) || (gapHours > 6 && etMins >= EU_START && etMins < USA_START);
                if (euReset) { euPV = 0; euVol = 0; r.Eu.Clear(); }
                bool usaReset = (etMins >= USA_START && etMinsPrev < USA_START) || (gapHours > 6 && etMins >= USA_START && etMins < ASIA_START);
                if (usaReset) { usaPV = 0; usaVol = 0; r.Us.Clear(); }

                if (asiaVol > 0 || etMins >= ASIA_START || etMins < EU_START)
                {
                    asiaPV += price * vol; asiaVol += vol;
                    if (asiaVol > 0) r.Asia.Add(new AvwapPoint(t, asiaPV / asiaVol));
                }
                if (euVol > 0 || (etMins >= EU_START && etMins < USA_START))
                {
                    euPV += price * vol; euVol += vol;
                    if (euVol > 0) r.Eu.Add(new AvwapPoint(t, euPV / euVol));
                }
                if (usaVol > 0 || (etMins >= USA_START && etMins < ASIA_START))
                {
                    usaPV += price * vol; usaVol += vol;
                    if (usaVol > 0) r.Us.Add(new AvwapPoint(t, usaPV / usaVol));
                }
                if (prevVol > 0)
                {
                    prevPV += price * vol; prevVol += vol;
                    r.Prev.Add(new AvwapPoint(t, prevPV / prevVol));
                }
            }
            return r;
        }

        // ── computeSessionBoxRanges: each session's high / low and first / last bar, per futures day ──
        static readonly int[][] BoxDefs = { new[] { 1080, 120 }, new[] { 120, 180 }, new[] { 180, 480 }, new[] { 480, 570 }, new[] { 570, 1020 } };
        static readonly string[] BoxNames = { "Asia", "PreEU", "EU", "Pre", "US" };

        public static List<SessionBox> SessionBoxes(List<Bar5> candles)
        {
            var map = new Dictionary<string, SessionBox>(); var order = new List<string>();
            int futuresDay = 0;
            for (int i = 0; i < candles.Count; i++)
            {
                var c = candles[i]; long ts = c.T;
                int etM; string dd; Worldlines.EtMinutes(ts, out etM, out dd);
                if (i > 0)
                {
                    int prevM; Worldlines.EtMinutes(candles[i - 1].T, out prevM, out dd);
                    double gap = (ts - candles[i - 1].T) / 3600000.0;
                    if ((etM >= ASIA_START && prevM < ASIA_START) || (gap > 6 && etM >= ASIA_START)) futuresDay++;
                }
                for (int k = 0; k < BoxDefs.Length; k++)
                {
                    int st = BoxDefs[k][0], en = BoxDefs[k][1];
                    bool inSession = st > en ? (etM >= st || etM < en) : (etM >= st && etM < en);
                    if (!inSession) continue;
                    string key = BoxNames[k] + "-" + futuresDay;
                    SessionBox b;
                    if (map.TryGetValue(key, out b))
                    {
                        b.High = Math.Max(b.High, c.H); b.Low = Math.Min(b.Low, c.L);
                        b.Start = Math.Min(b.Start, ts); b.End = Math.Max(b.End, ts);
                    }
                    else { map[key] = new SessionBox { High = c.H, Low = c.L, Start = ts, End = ts, Session = BoxNames[k] }; order.Add(key); }
                }
            }
            var result = new List<SessionBox>();
            foreach (var k in order) { var b = map[k]; if (b.End > b.Start) result.Add(b); }
            return result;
        }

        // ── PDH / PDL / PWH / PWL (computePALevels). nowMs: the clock, as the terminal reads Date.now() ──
        static string EtDate(long ts) { int m; string d; Worldlines.EtMinutes(ts, out m, out d); return d; }
        static int EtHour(long ts) { int m; string d; Worldlines.EtMinutes(ts, out m, out d); return m / 60; }
        static long NoonUtc(string date) { var d = DateTime.ParseExact(date, "yyyy-MM-dd", null); return (long)(new DateTime(d.Year, d.Month, d.Day, 12, 0, 0, DateTimeKind.Utc) - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds; }

        public static string FuturesDay(long ts) { return EtHour(ts) >= 18 ? EtDate(ts + 86400000L) : EtDate(ts); }

        // ── EM RTH (computeEmRthLevels) ──
        /// <summary>The RTH expected-move band as the terminal anchors it on its candles: the first bar of 09:30-17:00 ET of the
        /// bars' futures day (the last bar's), its open plus and minus half of <paramref name="width"/> (systemGexLevels.emRangeRth).
        /// { high, low }, or null when the band does not exist: no bar of that session yet, or no width. No fallback.</summary>
        public static double[] EmRth(List<Bar5> bars, double width)
        {
            if (bars == null || bars.Count == 0 || !(width > 0)) return null;
            long last = 0;
            foreach (var b in bars) if (b.T > last) last = b.T;
            string day = FuturesDay(last);
            Bar5 open = null;
            foreach (var b in bars)
            {
                int etM; string d; Worldlines.EtMinutes(b.T, out etM, out d);
                if (etM < 9 * 60 + 30 || etM >= 17 * 60) continue;   // SESSION_US_START / SESSION_US_END
                if (FuturesDay(b.T) != day) continue;
                if (open == null || b.T < open.T) open = b;
            }
            if (open == null) return null;
            double half = width / 2;
            return new[] { open.O + half, open.O - half };
        }

        sealed class DayBar { public long T; public double O, H, L, C; public long? LastTs; }

        static List<DayBar> AggregateToDaily(List<Bar5> intraday)
        {
            var map = new Dictionary<string, DayBar>(); var order = new List<string>();
            foreach (var c in intraday)
            {
                string key = FuturesDay(c.T); DayBar b;
                if (!map.TryGetValue(key, out b)) { b = new DayBar { T = NoonUtc(key), O = c.O, H = c.H, L = c.L, C = c.C, LastTs = c.T }; map[key] = b; order.Add(key); }
                else { if (c.H > b.H) b.H = c.H; if (c.L < b.L) b.L = c.L; b.C = c.C; b.LastTs = c.T; }   // intraday is in time order
            }
            var r = new List<DayBar>(); foreach (var k in order) r.Add(map[k]);
            r.Sort((a, b) => a.T.CompareTo(b.T));
            return r;
        }

        static void DailyLevels(List<DayBar> daily, long nowMs, out double? pdh, out double? pdl, out long? prevDayTime)
        {
            pdh = null; pdl = null; prevDayTime = null;
            if (daily.Count < 2) return;
            string todayET = EtDate(nowMs), futuresDay = FuturesDay(nowMs);
            var last = daily[daily.Count - 1];
            string lastDate = EtDate(last.T);
            bool rolled = futuresDay != todayET;
            int prevIndex = (lastDate == futuresDay || (!rolled && lastDate == todayET)) ? daily.Count - 2 : daily.Count - 1;
            if (prevIndex < 0) return;
            var prev = daily[prevIndex];
            prevDayTime = (long)Math.Floor(prev.T / 1000.0);
            if (prev.LastTs != null)
            {
                int h = EtHour(prev.LastTs.Value);
                if (!(h >= 16 && h < 18)) return;
            }
            pdh = prev.H; pdl = prev.L;
        }

        static string WeekKey(long ts)
        {
            var p = EtDate(ts).Split('-');
            var copy = new DateTime(int.Parse(p[0]), int.Parse(p[1]), int.Parse(p[2]), 0, 0, 0, DateTimeKind.Utc);
            int dow = (int)copy.DayOfWeek; copy = copy.AddDays(4 - (dow == 0 ? 7 : dow));
            var yearStart = new DateTime(copy.Year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            int weekNo = (int)Math.Ceiling(((copy - yearStart).TotalDays + 1) / 7);
            return copy.Year + "-" + weekNo;
        }

        static void WeeklyLevels(List<DayBar> daily, long nowMs, out double? pwh, out double? pwl, out long? prevWeekTime)
        {
            pwh = null; pwl = null; prevWeekTime = null;
            var map = new Dictionary<string, DayBar>(); var order = new List<string>();
            foreach (var c in daily)
            {
                string key = WeekKey(c.T); DayBar w;
                if (!map.TryGetValue(key, out w)) { map[key] = new DayBar { T = c.T, O = c.O, H = c.H, L = c.L, C = c.C }; order.Add(key); }
                else { if (c.H > w.H) w.H = c.H; if (c.L < w.L) w.L = c.L; w.C = c.C; }
            }
            var weekly = new List<DayBar>(); foreach (var k in order) weekly.Add(map[k]);
            weekly.Sort((a, b) => a.T.CompareTo(b.T));
            if (weekly.Count < 2) return;
            int etHour = EtHour(nowMs);
            var p = EtDate(nowMs).Split('-');
            int etWd = (int)new DateTime(int.Parse(p[0]), int.Parse(p[1]), int.Parse(p[2]), 12, 0, 0, DateTimeKind.Utc).DayOfWeek;
            bool isLiveWeek = !(etWd == 6 || (etWd == 0 && etHour < 18) || (etWd == 5 && etHour >= 17));
            int prevWeekIdx = isLiveWeek ? weekly.Count - 2 : weekly.Count - 1;
            if (prevWeekIdx < 0) return;
            var pw = weekly[prevWeekIdx];
            pwh = pw.H; pwl = pw.L; prevWeekTime = (long)Math.Floor(pw.T / 1000.0);
        }

        // daily: the daily series (one bar per trading day, its time inside that ET date); empty = from the 5m bars.
        public static List<PaLevel> PaLevels(List<Bar5> intraday, List<Bar5> daily, long nowMs)
        {
            var fromIntraday = AggregateToDaily(intraday);
            List<DayBar> d;
            if (daily != null && daily.Count > 0)
            {
                d = new List<DayBar>();
                foreach (var b in daily) d.Add(new DayBar { T = b.T, O = b.O, H = b.H, L = b.L, C = b.C });
                d.Sort((a, b) => a.T.CompareTo(b.T));
            }
            else d = fromIntraday;
            var pdSource = fromIntraday.Count >= 2 ? fromIntraday : d;
            double? pdh, pdl, pwh, pwl; long? pdt, pwt;
            DailyLevels(pdSource, nowMs, out pdh, out pdl, out pdt);
            WeeklyLevels(d, nowMs, out pwh, out pwl, out pwt);
            var r = new List<PaLevel>();
            Action<string, double?, long?> add = (l, v, t) => { if (v != null && v.Value > 0) r.Add(new PaLevel { Label = l, Price = v.Value, AnchorSec = t }); };
            add("PDH", pdh, pdt); add("PDL", pdl, pdt); add("PWH", pwh, pwt); add("PWL", pwl, pwt);
            return r;
        }
    }
}
