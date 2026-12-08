// TLADe — the terminal's level selection and analysis field, ported to C# (NinjaTrader 8 and any .NET host).
//
// One port of these terminal sources, line for line, checked against the terminal on its own golden cases
// (tools/indicatorV3, every archived snapshot):
//   terminal/services/chartLevels.ts     selectChartLevels, deduplicateLevels   -> Levels.Chart
//   terminal/services/sessionLevels.ts   sessionArena, viewArena, selectSessionLevels, inZoneOf, systemStrikes
//   terminal/services/levelsBy.ts        levelMass, selectForView
//   terminal/services/levelTitle.ts      levelAxisTitle, isZeroGammaLevel, rankWalls, rankedWallTitle, shortSystemTitle
//   terminal/services/analysisLevels.ts  poolIndices, analysisCountFor
//   terminal/services/guideContext.ts    radarLevels (the chart's loaded set), fieldLevels, fieldGeometry,
//                                        buildBattlefieldArrows                  -> Levels.Radar, Levels.Field
// Not ported, because the payload does not carry their input: the flow arrows of the axis titles (flow1d / flow5d are
// computed by the terminal, not published) and the price-action lines (TLADeStructure.cs draws those on its own).
// JavaScript semantics kept on purpose: stable sorts (OrderBy), Math.round = floor(x + 0.5), first-match replace,
// insertion-ordered maps.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TLADe.Calc
{
    /// <summary>A wall of the payload (walls / band): the fields the terminal's chart and analysis read.</summary>
    public class GexWall
    {
        public double Strike;
        public string Label, State;
        public bool IsBalanced, Spring;
        public double Call, Put;
        public double? HoldV2, BreakV2;
    }

    /// <summary>The snapshot's system levels (payload `system`), futures scale.</summary>
    public class SystemLevels
    {
        public double? ZeroGamma, MaxPain, DeltaFlip, EmHigh, EmLow, EmHighRth, EmLowRth, VolBandHigh, VolBandLow, PutWall1, CallWall1;
        /// <summary>context.zeroGamma: where the analysis' reclaim stops. ZeroGamma above is systemGexLevels' (the chart's line).</summary>
        public double? ContextZeroGamma;
        /// <summary>systemGexLevels.emRangeRth: the WIDTH of the RTH expected-move band. The terminal anchors it on the RTH open
        /// (Structure.EmRth) and writes the band into EmHighRth / EmLowRth (TerminalView.Recompute, as App.tsx).</summary>
        public double? EmRangeRth;
        /// <summary>system.charmMagnet: the chart's Charm Magnet line (LWChart.tsx CHARM MAGNET LINE), its strike and its kind as
        /// published ("Pressure", ...); null when the snapshot has none.</summary>
        public double? CharmMagnet;
        public string CharmMagnetKind;
    }

    /// <summary>The rule constants the payload carries (payload `rules`, generated from the terminal's sources).</summary>
    public class LevelRules
    {
        public double AdjacentGap = 6, ZoneGap = 11, ArenaBufferEm = 0.25, ReserveStepEm = 0.5, MinTargetPts = 10, MinTargetPct = 0.00135;
        public int FillBands = 2, ReserveWalls = 2;
    }

    /// <summary>The chart legend's switches (ChartSection: showZeroGamma, showMaxPain, showDeltaFlip, showVolBands, showEM,
    /// showCallWall, showPutWall). The GEX block itself (showGexLevels) is always on in the terminal.</summary>
    public class LevelVisibility
    {
        public bool ZeroGamma = true, MaxPain = true, DeltaFlip = true, VolBands = true, Em = true, CallWall = true, PutWall = true;
    }

    public class LevelPayload
    {
        public string Ticker, DateId, SessionId;
        public long? PublishedAtMs;
        public double? Spot;
        public SystemLevels System = new SystemLevels();
        public List<GexWall> Walls = new List<GexWall>(), Band = new List<GexWall>();
        public LevelRules Rules = new LevelRules();
    }

    public class ChartLine { public double Price; public string Title, Color; public int LineStyle; public double LineWidth; }

    public class ChartSelection
    {
        public List<ChartLine> Lines = new List<ChartLine>();
        /// <summary>LWChart's loadedStrikeKey: every wall with a line (the active GEX bars and the Quantum nodes).</summary>
        public List<double> LoadedStrikes = new List<double>();
    }

    public class RadarLevel
    {
        public double Strike, Mass, Net, Tot;
        public string Type, Label, Side;
        public double? HoldV2, BreakV2;
    }

    public class Radar
    {
        public List<RadarLevel> Loaded = new List<RadarLevel>();
        public List<double> FarFirst = new List<double>();
        public List<RadarLevel> Pool = new List<RadarLevel>();
        public double? Spot;
    }

    public class FieldArrow { public string Kind, Side; public double From, To; }

    public class Field
    {
        public double GLo, GHi, CurLo, CurHi;
        public List<FieldArrow> Arrows = new List<FieldArrow>();
    }

    public class Arena { public double Lo, Hi, Step; }

    public static class Levels
    {
        // ── JavaScript arithmetic ────────────────────────────────────────────────────────────────────────
        private static double JsRound(double x) { return Math.Floor(x + 0.5); }
        private static double R2(double x) { return JsRound(x * 100) / 100; }
        private static long K(double x) { return (long)JsRound(x * 100); }

        // ── levelsBy.ts ──────────────────────────────────────────────────────────────────────────────────
        /// <summary>levelMass: net = |call + put|, total = |call| + |put|.</summary>
        public static double LevelMass(double call, double put, string by)
        {
            return by == "net" ? Math.Abs(call + put) : Math.Abs(call) + Math.Abs(put);
        }

        private class Picked { public List<double> First = new List<double>(), Reserve = new List<double>(); }

        private static Picked SelectForView(string by, Func<string, List<double>, Picked> run, double gap, Func<double, double> totalOf, Func<double, bool> magnetAt)
        {
            if (by != "both") return run(by, null);
            var t0 = run("total", null); var n0 = run("net", null);
            var t = run("total", n0.First); var n = run("net", t0.First);
            Func<List<double>, List<double>> uniq = a =>
            {
                var order = new List<long>(); var val = new Dictionary<long, double>();
                foreach (var v in a) { long k = K(v); if (!val.ContainsKey(k)) order.Add(k); val[k] = v; }
                return order.Select(k => val[k]).ToList();
            };
            Func<List<double>, List<double>, List<double>> settle = (list, held) =>
            {
                var kept = new List<double>();
                foreach (var v in list.OrderByDescending(totalOf))
                    if (!held.Concat(kept).Any(k => Math.Abs(k - v) >= 0.01 && Math.Abs(k - v) <= gap && magnetAt(k) == magnetAt(v))) kept.Add(v);
                return list.Where(v => kept.Contains(v)).ToList();
            };
            var first = settle(uniq(t.First.Concat(n.First).ToList()), new List<double>());
            var loaded = new HashSet<long>(first.Select(K));
            var reserve = settle(uniq(t.Reserve.Concat(n.Reserve).ToList()).Where(v => !loaded.Contains(K(v))).ToList(), first);
            return new Picked { First = first, Reserve = reserve };
        }

        // ── levelTitle.ts ────────────────────────────────────────────────────────────────────────────────
        public static bool IsZeroGammaLabel(string label)
        {
            string u = (label ?? "").ToUpperInvariant();
            return u.Contains("ZERO") || u.Contains("ZG");
        }

        private static string AxisTitle(GexWall w) { return (w.Label ?? "") + (w.Spring ? " !S!" : ""); }

        private static string ReplaceFirst(string s, string pattern, string with)
        {
            return new Regex(pattern, RegexOptions.IgnoreCase).Replace(s, with.Replace("$", "$$"), 1);
        }

        private static string RankedWallTitle(string title, int? rank, bool max)
        {
            if (max) return ReplaceFirst(ReplaceFirst(title, "Call Wall", "Max CW"), "Put Wall", "Max PW");
            string n = rank.HasValue && rank.Value != 0 ? " " + rank.Value.ToString(CultureInfo.InvariantCulture) : "";
            return ReplaceFirst(ReplaceFirst(title, "Call Wall", "CW" + n), "Put Wall", "PW" + n);
        }

        internal static string ShortSystemTitle(string t)
        {
            t = ReplaceFirst(t, "ZERO GAMMA", "ZG"); t = ReplaceFirst(t, "Max Pain", "MP"); t = ReplaceFirst(t, "Delta Flip", "DF");
            t = ReplaceFirst(t, "Charm Magnet", "CM"); t = ReplaceFirst(t, "Vol High", "VH"); return ReplaceFirst(t, "Vol Low", "VL");
        }

        private static string WallKind(GexWall w)
        {
            string u = (w.Label ?? "").ToUpperInvariant();
            return u.Contains("CALL WALL") ? "CW" : u.Contains("PUT WALL") ? "PW" : null;
        }

        // ── sessionLevels.ts ─────────────────────────────────────────────────────────────────────────────
        public static Arena SessionArena(SystemLevels s, LevelRules R)
        {
            bool globex = s.EmHigh.HasValue && s.EmLow.HasValue && s.EmHigh.Value > s.EmLow.Value;
            bool rth = s.EmHighRth.HasValue && s.EmLowRth.HasValue && s.EmHighRth.Value > s.EmLowRth.Value;
            if (!globex && !rth) return null;
            double em = globex ? s.EmHigh.Value - s.EmLow.Value : s.EmHighRth.Value - s.EmLowRth.Value;
            double hi = Math.Max(globex ? s.EmHigh.Value : double.NegativeInfinity, rth ? s.EmHighRth.Value : double.NegativeInfinity);
            double lo = Math.Min(globex ? s.EmLow.Value : double.PositiveInfinity, rth ? s.EmLowRth.Value : double.PositiveInfinity);
            return new Arena { Lo = lo - em * R.ArenaBufferEm, Hi = hi + em * R.ArenaBufferEm, Step = em * R.ReserveStepEm };
        }

        /// <summary>viewArena: rangePct null = the expected-move arena ('em'), else ± that percent of the snapshot's spot.</summary>
        public static Arena ViewArena(SystemLevels s, double? spot, double? rangePct, LevelRules R)
        {
            var arena = SessionArena(s, R);
            if (!rangePct.HasValue || !(spot.HasValue && spot.Value > 0)) return arena;
            double half = spot.Value * rangePct.Value / 100;
            return new Arena { Lo = spot.Value - half, Hi = spot.Value + half, Step = arena != null ? arena.Step : half / 2 };
        }

        private static bool InZoneOf(double strike, IEnumerable<double> others, double gap)
        {
            return others.Any(o => Math.Abs(o - strike) >= 0.01 && Math.Abs(o - strike) <= gap);
        }

        private static List<double> SystemStrikes(SystemLevels s)
        {
            return new[] { s.ZeroGamma, s.MaxPain, s.EmHigh, s.EmLow, s.EmHighRth, s.EmLowRth, s.VolBandHigh, s.VolBandLow }
                .Where(v => v.HasValue).Select(v => v.Value).ToList();
        }

        private struct SW { public double Strike, Mass; }

        /// <summary>selectSessionLevels with `extra` empty (the chart and the analysis never pass the profile's strikes).</summary>
        private static Picked SelectSession(List<SW> walls, double spot, int perSide, Arena arena, double? rHigh, double? rLow,
            List<double> firstWalls, List<double> gateLevels, LevelRules R)
        {
            double gap = R.ZoneGap; int fillBands = R.FillBands;
            var inside = arena != null ? walls.Where(w => w.Strike >= arena.Lo && w.Strike <= arena.Hi).ToList() : walls;
            var takenOrder = new List<double>(); var taken = new HashSet<double>();
            Func<IEnumerable<SW>, int, List<double>> take = (list, n) =>
            {
                var o = new List<double>();
                foreach (var w in list.OrderByDescending(x => x.Mass))
                {
                    if (o.Count >= n) break;
                    if (taken.Contains(w.Strike)) continue;
                    if (takenOrder.Concat(firstWalls).Any(t => Math.Abs(t - w.Strike) <= gap)) continue;
                    taken.Add(w.Strike); takenOrder.Add(w.Strike); o.Add(w.Strike);
                }
                return o;
            };
            var up = take(inside.Where(w => w.Strike >= spot), perSide);
            var dn = take(inside.Where(w => w.Strike < spot), perSide);
            if (arena == null) return new Picked { First = up.Concat(dn).ToList() };

            var pool = walls;
            Action<List<double>, int> fill = (side, sign) =>
            {
                for (int k = 1; k <= fillBands && side.Count < perSide && arena.Step > 0; k++)
                {
                    double edge = sign > 0 ? arena.Hi : arena.Lo;
                    var band = pool.Where(w => { double d = sign * (w.Strike - edge); return d > (k - 1) * arena.Step && d <= k * arena.Step && (sign > 0 ? w.Strike >= spot : w.Strike < spot); });
                    side.AddRange(take(band, Math.Min(R.ReserveWalls, perSide - side.Count)));
                }
            };
            fill(up, 1); fill(dn, -1);
            var res = new Picked { First = up.Concat(dn).ToList() };
            double buffer = arena.Step * (R.ArenaBufferEm / R.ReserveStepEm);
            Action<string> extend = dir =>
            {
                int sign = dir == "down" ? -1 : 1;
                double? seen = dir == "down" ? rLow : rHigh;
                double ext = seen.HasValue ? (sign > 0 ? Math.Max(seen.Value, spot) : Math.Min(seen.Value, spot)) : spot;
                double edge = dir == "down" ? arena.Lo + buffer : arena.Hi - buffer;
                for (int k = 0; k < 12; k++)
                {
                    var side = takenOrder.Concat(gateLevels ?? new List<double>()).Distinct()
                        .Where(v => dir == "down" ? v < spot : v >= spot).OrderBy(v => sign * v).ToList();
                    double gate = side.Count >= 2 ? side[side.Count - 2] : side.Count == 1 ? side[0] : edge;
                    bool touched = sign * (ext - gate) >= 0;
                    bool pastEm = fillBands == 0 && k == 0 && sign * (ext - edge) > 0;
                    if (!touched && !pastEm) return;
                    double outer = side.Count > 0 ? side[side.Count - 1] : (sign * (spot - edge) > 0 ? spot : edge);
                    var got = take(pool.Where(w => sign * (w.Strike - outer) > 0 && sign * (w.Strike - outer) <= arena.Step), Math.Min(R.ReserveWalls, perSide));
                    if (got.Count == 0) return;
                    res.Reserve.AddRange(got);
                }
            };
            extend("up"); extend("down");
            return res;
        }

        // ── chartLevels.ts ───────────────────────────────────────────────────────────────────────────────
        private class Entry { public double Strike; public string Label, Display, Color; public double LineWidth; public int LineStyle; }

        private static readonly HashSet<string> SystemLabels = new HashSet<string> { "ZERO GAMMA", "Max Pain", "Delta Flip", "EM High Globex", "EM Low Globex", "EM High RTH", "EM Low RTH", "Vol High", "Vol Low" };
        private static readonly HashSet<string> PaLabels = new HashSet<string> { "PDH", "PDL", "PWH", "PWL", "PMH", "PML" };

        /// <summary>The published walls plus the band's, each strike once, the published copy winning (bandLevels.withBand).</summary>
        public static List<GexWall> WithBand(LevelPayload p)
        {
            if (p.Band.Count == 0) return p.Walls.ToList();
            var at = new HashSet<long>(p.Walls.Select(w => K(w.Strike)));
            return p.Walls.Concat(p.Band.Where(b => !at.Contains(K(b.Strike)))).ToList();
        }

        /// <summary>
        /// selectChartLevels: the lines the chart draws and their titles. `levelsBy` is the view's criterion ("net" for NET GEX,
        /// "both" for TOT GEX + QUANT), `rangeHigh/Low` the high and low traded since the snapshot (touchedRange), `rangePct` the
        /// viewer's range (null = EM). lineStyle: 0 solid, 2 dashed, 4 dotted (the user's level line style).
        /// </summary>
        public static ChartSelection Chart(LevelPayload p, LevelVisibility vis, int levelCount, string levelsBy, double? rangeHigh, double? rangeLow,
            double? rangePct, int userLineStyle = 0, string skinBull = "#22d3ee", string skinBear = "#f472b6")
        {
            var R = p.Rules; var sys = p.System;
            var levels = WithBand(p);
            double? filterSpot = p.Spot;

            // deduplicateLevels
            var order = new List<double>(); var map = new Dictionary<double, Entry>();
            Action<double, Entry> set = (s, e) => { e.Strike = s; if (!map.ContainsKey(s)) order.Add(s); map[s] = e; };
            bool rthEm = sys.EmHighRth.HasValue || sys.EmLowRth.HasValue;
            string preEmColor = rthEm ? "#6d5b9c" : "#8b5cf6"; double preEmWidth = rthEm ? 1 : 2;
            if (vis.ZeroGamma && sys.ZeroGamma.HasValue) set(sys.ZeroGamma.Value, new Entry { Label = "ZERO GAMMA", Color = "#ffffff", LineWidth = 2, LineStyle = userLineStyle });
            if (vis.MaxPain && sys.MaxPain.HasValue) set(sys.MaxPain.Value, new Entry { Label = "Max Pain", Color = "#ef4444", LineWidth = 2, LineStyle = userLineStyle });
            if (vis.DeltaFlip && sys.DeltaFlip.HasValue) set(sys.DeltaFlip.Value, new Entry { Label = "Delta Flip", Color = "#f59e0b", LineWidth = 2, LineStyle = userLineStyle });
            if (vis.Em && sys.EmHigh.HasValue) set(sys.EmHigh.Value, new Entry { Label = "EM High Globex", Color = preEmColor, LineWidth = preEmWidth, LineStyle = userLineStyle });
            if (vis.Em && sys.EmLow.HasValue) set(sys.EmLow.Value, new Entry { Label = "EM Low Globex", Color = preEmColor, LineWidth = preEmWidth, LineStyle = userLineStyle });
            if (vis.Em && sys.EmHighRth.HasValue) set(sys.EmHighRth.Value, new Entry { Label = "EM High RTH", Color = "#8b5cf6", LineWidth = 2, LineStyle = userLineStyle });
            if (vis.Em && sys.EmLowRth.HasValue) set(sys.EmLowRth.Value, new Entry { Label = "EM Low RTH", Color = "#8b5cf6", LineWidth = 2, LineStyle = userLineStyle });
            if (vis.VolBands && sys.VolBandHigh.HasValue) set(sys.VolBandHigh.Value, new Entry { Label = "Vol High", Color = "#94a3b8", LineWidth = 1, LineStyle = userLineStyle });
            if (vis.VolBands && sys.VolBandLow.HasValue) set(sys.VolBandLow.Value, new Entry { Label = "Vol Low", Color = "#94a3b8", LineWidth = 1, LineStyle = userLineStyle });
            foreach (var level in levels)
            {
                double s = level.Strike;
                if (IsZeroGammaLabel(level.Label)) continue;
                if (map.ContainsKey(s)) { var held = map[s]; held.Display = (held.Display ?? held.Label) + " · " + AxisTitle(level); continue; }
                string lbl = (level.Label ?? "").ToUpperInvariant();
                string color = "#9ca3af";
                if (lbl.Contains("CALL WALL") || lbl.Contains("CW")) color = skinBear;
                else if (lbl.Contains("PUT WALL") || lbl.Contains("PW")) color = skinBull;
                else if (lbl.Contains("MAGNET") || lbl.Contains("MAG")) color = "#4ade80";
                else if (level.State == "resistance") color = skinBear;
                else if (level.State == "support") color = skinBull;
                set(s, new Entry { Label = AxisTitle(level), Color = color, LineWidth = 1, LineStyle = userLineStyle });
            }
            var allLevels = order.Select(s => map[s]).ToList();

            double currentSpot = filterSpot.HasValue && filterSpot.Value != 0 ? filterSpot.Value : 0;
            int halfCount = (int)Math.Ceiling(levelCount / 2.0);
            var systemPA = allLevels.Where(l => SystemLabels.Contains(l.Label) || PaLabels.Contains(l.Label)).ToList();
            var gexOnly = allLevels.Where(l => !SystemLabels.Contains(l.Label) && !PaLabels.Contains(l.Label)).ToList();
            var rawAt = new Dictionary<double, GexWall>();
            foreach (var l in levels) rawAt[l.Strike] = l;

            Func<double?, double?> firstStrike = o =>
            {
                if (!o.HasValue) return null;
                var hit = levels.FirstOrDefault(l => Math.Abs(l.Strike - o.Value) < 0.01);
                return hit != null ? hit.Strike : o.Value;
            };
            double? pw1 = firstStrike(sys.PutWall1), cw1 = firstStrike(sys.CallWall1);
            Func<double, bool> isFirst = s => (pw1.HasValue && s == pw1.Value) || (cw1.HasValue && s == cw1.Value);
            var firstWalls = gexOnly.Where(l => isFirst(l.Strike)).ToList();
            foreach (var f in new[] { Tuple.Create(pw1, "Put Wall", skinBull), Tuple.Create(cw1, "Call Wall", skinBear) })
            {
                if (!f.Item1.HasValue || allLevels.Any(l => l.Strike == f.Item1.Value)) continue;
                firstWalls.Add(new Entry { Strike = f.Item1.Value, Label = f.Item2, Color = f.Item3, LineWidth = 1, LineStyle = 0 });
            }

            var arena = ViewArena(sys, filterSpot, rangePct, R);
            var firstList = new[] { pw1, cw1 }.Where(v => v.HasValue).Select(v => v.Value).ToList();
            var sel = gexOnly.Where(l => !isFirst(l.Strike)).ToList();
            Func<string, List<double>, Picked> run = (by, gate) => SelectSession(
                sel.Select(l => new SW { Strike = l.Strike, Mass = rawAt.ContainsKey(l.Strike) ? LevelMass(rawAt[l.Strike].Call, rawAt[l.Strike].Put, by) : 0 }).ToList(),
                currentSpot, halfCount, arena, rangeHigh, rangeLow, firstList, gate, R);
            var picked = SelectForView(levelsBy, run, R.AdjacentGap,
                s => rawAt.ContainsKey(s) ? LevelMass(rawAt[s].Call, rawAt[s].Put, "total") : 0,
                s => rawAt.ContainsKey(s) && rawAt[s].IsBalanced);
            var firstSet = new HashSet<double>(picked.First);
            var newAt = new HashSet<double>(picked.Reserve);
            var gexAbove = gexOnly.Where(l => firstSet.Contains(l.Strike) && l.Strike >= currentSpot).ToList();
            var gexBelow = gexOnly.Where(l => firstSet.Contains(l.Strike) && l.Strike < currentSpot).ToList();
            var gexReserve = picked.Reserve.Select(s => gexOnly.First(l => l.Strike == s)).ToList();

            var kindAt = new Dictionary<double, string>();
            foreach (var l in levels) kindAt[l.Strike] = l.Label ?? "";
            foreach (var l in firstWalls.Concat(gexReserve)) if (!kindAt.ContainsKey(l.Strike)) kindAt[l.Strike] = l.Label;
            Func<Entry, bool> switchedOff = l =>
            {
                string kind; kindAt.TryGetValue(l.Strike, out kind);
                return (kind == "Call Wall" && !vis.CallWall) || (kind == "Put Wall" && !vis.PutWall);
            };
            var loadedEntries = firstWalls.Concat(gexAbove).Concat(gexBelow).Concat(gexReserve).ToList();
            var filtered = loadedEntries.Where(l => !switchedOff(l)).Concat(systemPA).ToList();

            var wallAt = new Dictionary<double, GexWall>();
            foreach (var l in levels) if (!IsZeroGammaLabel(l.Label)) wallAt[l.Strike] = l;
            var loadedAt = loadedEntries.Select(l => l.Strike).ToList();
            var yielded = new HashSet<double>(systemPA.Where(l => wallAt.ContainsKey(l.Strike) && !isFirst(l.Strike) && InZoneOf(l.Strike, loadedAt, R.ZoneGap)).Select(l => l.Strike));
            var loadedWalls = gexAbove.Concat(gexBelow).Concat(gexReserve).Concat(systemPA.Where(l => !yielded.Contains(l.Strike)))
                .Where(l => wallAt.ContainsKey(l.Strike)).Select(l => wallAt[l.Strike]).ToList();

            // rankWalls over the loaded walls but the Max ones; the published PW 1 / CW 1 are always 'max'.
            var ranks = new Dictionary<double, int>();
            foreach (var kind in new[] { "CW", "PW" })
            {
                int i = 0;
                foreach (var w in loadedWalls.Where(w => !isFirst(w.Strike) && WallKind(w) == kind).OrderByDescending(w => Math.Abs(w.Call + w.Put)))
                    ranks[w.Strike] = ++i;
            }

            var loadedKey = firstWalls.Select(f => f.Strike).Concat(loadedWalls.Select(w => w.Strike)).Select(R2).Distinct().OrderBy(v => v).ToList();

            Func<Entry, string> nameOf = l => (yielded.Contains(l.Strike) ? l.Label : l.Display ?? l.Label) ?? "";
            Func<Entry, string> titleOf = l =>
            {
                int r; bool has = ranks.TryGetValue(l.Strike, out r);
                return RankedWallTitle(ShortSystemTitle(nameOf(l)), has ? (int?)r : null, isFirst(l.Strike));
            };
            var topLoaded = new HashSet<double>();
            foreach (var kind in new[] { "Call Wall", "Put Wall" })
            {
                var best = gexAbove.Concat(gexBelow).Concat(gexReserve).Where(l => wallAt.ContainsKey(l.Strike)).Select(l => wallAt[l.Strike])
                    .Where(w => w.Label == kind).Select(w => { int r; return new { s = w.Strike, r = ranks.TryGetValue(w.Strike, out r) && !isFirst(w.Strike) ? (double)r : double.PositiveInfinity }; })
                    .OrderBy(x => x.r).FirstOrDefault();
                if (best != null) topLoaded.Add(best.s);
            }

            var outSel = new ChartSelection { LoadedStrikes = loadedKey };
            foreach (var level in filtered)
            {
                bool top = topLoaded.Contains(level.Strike) && !SystemLabels.Contains(level.Label) && !PaLabels.Contains(level.Label);
                bool max = isFirst(level.Strike);
                outSel.Lines.Add(new ChartLine
                {
                    Price = level.Strike, Color = level.Color, LineWidth = level.LineWidth,
                    LineStyle = max ? 2 : top ? 0 : level.LineStyle,
                    Title = newAt.Contains(level.Strike) ? titleOf(level) + " · NEW" : titleOf(level),
                });
            }
            return outSel;
        }

        // ── analysisLevels.ts ────────────────────────────────────────────────────────────────────────────
        private static readonly int[] AnalysisCounts = { 2, 4, 6, 10, 16, 20 };
        public static int AnalysisCountFor(int displayCount)
        {
            int best = AnalysisCounts[0];
            foreach (var c in AnalysisCounts) if (c <= displayCount) best = c;
            return best;
        }

        private static List<RadarLevel> Pool(List<RadarLevel> levels, double spot, double? volLow, int perSide)
        {
            // poolIndices; the radar levels carry no Zero Gamma (filtered out before) and a finite strike.
            var above = levels.Where(l => l.Strike >= spot).OrderByDescending(l => l.Mass).Take(perSide);
            var below = levels.Where(l => l.Strike < spot).OrderByDescending(l => l.Mass).Take(perSide);
            var o = above.Concat(below).ToList();
            if (volLow.HasValue && !o.Any(l => l.Strike < volLow.Value))
            {
                var keeper = levels.Where(l => l.Strike < volLow.Value).OrderByDescending(l => l.Mass).FirstOrDefault();
                if (keeper != null) o.Add(keeper);
            }
            return o;
        }

        // ── guideContext.ts: radarLevels ─────────────────────────────────────────────────────────────────
        /// <summary>The levels the analysis works on: the chart's own (guideContext radarLevels, chartLevelCount given).
        /// `levelsBy` as for Chart; `liveSpot` the price now. Null when the terminal's radarLevels is null.</summary>
        public static Radar RadarLevels(LevelPayload p, int levelCount, string levelsBy, double? liveSpot, double? rangeHigh, double? rangeLow, double? rangePct)
        {
            var R = p.Rules; var sgl = p.System;
            if (p.Walls.Count == 0) return null;
            double? spotV = liveSpot ?? p.Spot;
            Func<GexWall, RadarLevel> mapLevel = l =>
            {
                double callAbs = Math.Abs(l.Call), putAbs = Math.Abs(l.Put);
                string type = IsZeroGammaLabel(l.Label) ? "ZG" : callAbs + putAbs < 1e6 ? "MAGNET" : l.IsBalanced ? "MAGNET" : "WALL";
                return new RadarLevel
                {
                    Strike = l.Strike, Type = type,
                    Label = type == "MAGNET" ? "Magnet" : (callAbs >= putAbs ? "Call Wall" : "Put Wall"),
                    Mass = LevelMass(l.Call, l.Put, levelsBy == "net" ? "net" : "total"), Net = LevelMass(l.Call, l.Put, "net"), Tot = LevelMass(l.Call, l.Put, "total"),
                    Side = callAbs >= putAbs ? "call" : "put", HoldV2 = l.HoldV2, BreakV2 = l.BreakV2,
                };
            };
            var mapped = p.Walls.Select(mapLevel).Where(x => x.Type != "ZG").ToList();
            var mappedBand = p.Band.Select(mapLevel).Where(x => x.Type != "ZG" && !mapped.Any(m => Math.Abs(m.Strike - x.Strike) < 0.01)).ToList();
            var arena = ViewArena(sgl, p.Spot, rangePct, R);
            var candidates = arena != null ? mapped.Where(l => l.Strike >= arena.Lo && l.Strike <= arena.Hi).ToList() : mapped;
            int analysisCount = AnalysisCountFor(levelCount);
            var pool = !spotV.HasValue ? candidates.OrderByDescending(l => l.Mass).Take(analysisCount * 2).ToList()
                : Pool(candidates, spotV.Value, sgl.VolBandLow, analysisCount);
            if (pool.Count == 0) return null;
            var rl = new Radar { Pool = pool, Spot = spotV };
            if (!p.Spot.HasValue) return rl;   // no snapshot spot: the terminal's `loaded` is undefined

            double snapSpot = p.Spot.Value;
            Func<double, double, bool> near = (a, b) => Math.Abs(a - b) < 0.01;
            var pinnedAt = SystemStrikes(sgl).Concat(new[] { sgl.PutWall1, sgl.CallWall1 }.Where(v => v.HasValue).Select(v => v.Value)).ToList();
            Func<double, bool> isPinned = s => pinnedAt.Any(x => near(x, s));
            var withBandL = mapped.Concat(mappedBand).ToList();
            var pinned = withBandL.Where(l => isPinned(l.Strike)).ToList();
            var rest = withBandL.Where(l => !isPinned(l.Strike)).ToList();
            var firstAt = new[] { sgl.PutWall1, sgl.CallWall1 }.Where(v => v.HasValue).Select(v => v.Value).ToList();
            Func<string, List<double>, Picked> run = (by, gate) => SelectSession(
                rest.Select(l => new SW { Strike = l.Strike, Mass = by == "net" ? l.Net : l.Tot }).ToList(),
                snapSpot, (int)Math.Ceiling(levelCount / 2.0), arena, rangeHigh, rangeLow, firstAt, gate, R);
            var picked = SelectForView(levelsBy, run, R.AdjacentGap,
                s => { var l = rest.FirstOrDefault(x => x.Strike == s); return l != null ? l.Tot : 0; },
                s => { var l = rest.FirstOrDefault(x => x.Strike == s); return l != null && l.Type == "MAGNET"; });
            Func<double, RadarLevel> byStrike = s => rest.First(l => l.Strike == s);
            var loadedAt = picked.First.Concat(picked.Reserve).Concat(firstAt).ToList();
            var pinnedKept = pinned.Where(l => firstAt.Any(f => near(f, l.Strike)) || !InZoneOf(l.Strike, loadedAt, R.ZoneGap)).ToList();
            var counted = picked.First.Concat(picked.Reserve).ToList();
            if (arena != null)
                rl.FarFirst = firstAt.Where(f => (f > arena.Hi && !counted.Any(k => k >= f)) || (f < arena.Lo && !counted.Any(k => k <= f))).ToList();
            rl.Loaded = pinnedKept.Concat(picked.First.Select(byStrike)).Concat(picked.Reserve.Select(byStrike)).ToList();
            return rl;
        }

        // ── guideContext.ts: fieldLevels, fieldGeometry, buildBattlefieldArrows ─────────────────────────
        private static List<RadarLevel> FieldLevels(List<RadarLevel> loaded, LevelRules R)
        {
            var kept = new List<RadarLevel>();
            foreach (var l in loaded.OrderByDescending(x => x.Tot))
                if (!kept.Any(k => Math.Abs(k.Strike - l.Strike) >= 0.01 && Math.Abs(k.Strike - l.Strike) <= R.AdjacentGap)) kept.Add(l);
            return loaded.Where(l => kept.Contains(l)).ToList();
        }

        /// <summary>
        /// buildBattlefieldArrows: the Gamma range, the Daily elapsed range, the stages and the sectors. `liveSpot` the price
        /// now, `dayHigh/dayLow` the futures day's high and low (asiaRead.dayHigh / dayLow). Null when the terminal draws none.
        /// </summary>
        public static Field BattlefieldArrows(LevelPayload p, Radar rl, double? liveSpot, double? dayHigh, double? dayLow)
        {
            var R = p.Rules;
            if (rl == null || rl.Pool.Count == 0) return null;
            // The ratio of the display scale to the published one: 1 on ES/NQ, where both spots are the live price.
            double? ctxSpot = liveSpot ?? p.Spot;
            double factor = (ctxSpot.HasValue && ctxSpot.Value != 0 && rl.Spot.HasValue && rl.Spot.Value != 0) ? rl.Spot.Value / ctxSpot.Value : 1;
            if (!p.System.VolBandHigh.HasValue || !p.System.VolBandLow.HasValue) return null;
            double volHi = p.System.VolBandHigh.Value * factor, volLo = p.System.VolBandLow.Value * factor;
            double? zeroGamma = p.System.ContextZeroGamma.HasValue ? p.System.ContextZeroGamma.Value * factor : (double?)null;
            double spot = rl.Spot ?? 0;
            var loaded = FieldLevels(rl.Loaded, R);
            double minGap = spot * 0.002, snapWin = spot * 0.003;
            var strikeCandidates = rl.Pool.Select(l => l.Strike).Where(s => s > 0).ToList();
            Func<double, double> snapToStrike = edge =>
            {
                var nearS = strikeCandidates.Where(s => Math.Abs(s - edge) <= snapWin).OrderBy(s => Math.Abs(s - edge)).ToList();
                return nearS.Count > 0 ? nearS[0] : edge;
            };
            double gLo = snapToStrike(volLo), gHi = snapToStrike(volHi);
            if (gLo > gHi) { double t = gLo; gLo = gHi; gHi = t; }
            if (gHi - gLo < minGap) { gLo = volLo; gHi = volHi; }
            double curHi = dayHigh ?? spot, curLo = dayLow ?? spot;

            var arrows = new List<FieldArrow>();
            bool merged = dayHigh.HasValue && dayLow.HasValue && Math.Abs(curHi - gHi) < 1 && Math.Abs(curLo - gLo) < 1;
            arrows.Add(new FieldArrow { Kind = "range", From = gLo, To = gHi });
            if (!merged && dayHigh.HasValue && dayLow.HasValue && curHi > curLo) arrows.Add(new FieldArrow { Kind = "daily", From = curLo, To = curHi });

            var far = new HashSet<double>(rl.FarFirst.Select(R2));
            double minTarget = Math.Min(R.MinTargetPts, spot * R.MinTargetPct);
            Action<string, double, double?, double?, double?> chain = (dir, anchor, bound, reclaimTo, cap) =>
            {
                Func<double, bool> within = s => !bound.HasValue || (dir == "up" ? s <= bound.Value : s >= bound.Value);
                Func<RadarLevel, bool> beyond = l => (dir == "up" ? l.Strike > anchor : l.Strike < anchor) && within(l.Strike);
                var targets = loaded.Where(beyond).Select(l => R2(l.Strike)).Where(x => !far.Contains(x)).Distinct().ToList();
                double prev = anchor;
                double stageEps = minGap * 0.2;
                foreach (var pp in (dir == "up" ? targets.OrderBy(x => x) : targets.OrderByDescending(x => x)))
                {
                    if (Math.Abs(pp - prev) < stageEps) continue;
                    if (reclaimTo.HasValue && prev == anchor && pp <= reclaimTo.Value) { prev = pp; continue; }
                    bool reclaim = reclaimTo.HasValue && prev != anchor && prev <= reclaimTo.Value && (!cap.HasValue || prev < cap.Value);
                    double to = reclaim && cap.HasValue && pp > cap.Value ? cap.Value : pp;
                    if (Math.Abs(to - prev) >= minTarget - 0.01) arrows.Add(new FieldArrow { Kind = reclaim ? "reclaim" : dir, From = prev, To = to });
                    prev = pp;
                }
                double? end = cap ?? bound;
                if (reclaimTo.HasValue && end.HasValue && prev != anchor && end.Value - prev >= minTarget - 0.01 && (!bound.HasValue || prev < bound.Value - 0.01))
                    arrows.Add(new FieldArrow { Kind = "reclaim", From = prev, To = end.Value });
            };
            bool confirmedNeg = spot < volLo;
            var reentryL = loaded.Select(l => l.Strike).Where(s => s > spot && s >= gLo).OrderBy(s => s).ToList();
            if (confirmedNeg) chain("up", spot, reentryL.Count > 0 ? reentryL[0] : gLo, curHi, zeroGamma);
            chain("up", Math.Max(gHi, curHi), null, null, null);
            chain("down", Math.Min(gLo, curLo), null, null, null);

            var field = new Field { GLo = gLo, GHi = gHi, CurLo = curLo, CurHi = curHi, Arrows = arrows };
            if (dayHigh.HasValue && dayLow.HasValue && curHi > curLo)
            {
                const double eps = 0.01;
                var inside = loaded.Select(l => R2(l.Strike)).Distinct().Where(s => s > curLo + eps && s < curHi - eps).OrderBy(s => s).ToList();
                double minStage = minTarget, top = curHi, bottom = curLo;
                var rest = new List<FieldArrow>();
                foreach (var a in arrows)
                {
                    if (a.Kind == "range" || a.Kind == "daily") { rest.Add(a); continue; }
                    double lo = Math.Min(a.From, a.To), hi = Math.Max(a.From, a.To);
                    if (lo >= curLo - eps && hi <= curHi + eps) continue;
                    if (a.Kind != "down" && lo < curHi - eps)
                    {
                        if (hi - curHi >= minStage - 0.01) rest.Add(new FieldArrow { Kind = "up", From = curHi, To = hi }); else top = Math.Max(top, hi);
                        continue;
                    }
                    if (a.Kind == "down" && hi > curLo + eps)
                    {
                        if (curLo - lo >= minStage - 0.01) rest.Add(new FieldArrow { Kind = a.Kind, From = curLo, To = lo }); else bottom = Math.Min(bottom, lo);
                        continue;
                    }
                    rest.Add(a.Kind == "reclaim" ? new FieldArrow { Kind = "up", From = a.From, To = a.To } : a);
                }
                var edges = new List<double> { bottom }; edges.AddRange(inside); edges.Add(top);
                for (int i = 0; i < edges.Count - 1; i++)
                {
                    double a = edges[i], b = edges[i + 1];
                    rest.Add(new FieldArrow { Kind = "sector", From = a, To = b, Side = b <= spot ? "down" : a >= spot ? "up" : "mid" });
                }
                field.Arrows = rest;
            }
            return field;
        }

        // ── The payload ──────────────────────────────────────────────────────────────────────────────────
        private static double? Num(Dictionary<string, object> o, string k) { object v; return o != null && o.TryGetValue(k, out v) && v is double ? (double?)(double)v : null; }

        private static GexWall WallOf(Dictionary<string, object> w)
        {
            object v;
            return new GexWall
            {
                Strike = Num(w, "strike") ?? 0, Label = w.TryGetValue("label", out v) ? v as string : null, State = w.TryGetValue("state", out v) ? v as string : null,
                IsBalanced = w.TryGetValue("isBalanced", out v) && v is bool && (bool)v, Spring = w.TryGetValue("spring", out v) && v is bool && (bool)v,
                Call = Num(w, "callGex") ?? 0, Put = Num(w, "putGex") ?? 0, HoldV2 = Num(w, "holdV2"), BreakV2 = Num(w, "breakV2"),
            };
        }

        /// <summary>The payload v3 as MiniJson parses it.</summary>
        public static LevelPayload FromJson(Dictionary<string, object> p)
        {
            object v;
            var o = new LevelPayload
            {
                Ticker = p.TryGetValue("ticker", out v) ? v as string : null, DateId = p.TryGetValue("dateId", out v) ? v as string : null,
                SessionId = p.TryGetValue("sessionId", out v) ? v as string : null, Spot = Num(p, "spot"),
            };
            DateTime pub;
            if (p.TryGetValue("publishedAt", out v) && v is string && DateTime.TryParse((string)v, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out pub))
                o.PublishedAtMs = (long)(pub - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
            var s = p["system"] as Dictionary<string, object>;
            o.System = new SystemLevels
            {
                ZeroGamma = Num(s, "zeroGamma"), MaxPain = Num(s, "maxPain"), DeltaFlip = Num(s, "deltaFlip"), EmHigh = Num(s, "emHigh"), EmLow = Num(s, "emLow"),
                EmHighRth = Num(s, "emHighRth"), EmLowRth = Num(s, "emLowRth"), VolBandHigh = Num(s, "volBandHigh"), VolBandLow = Num(s, "volBandLow"),
                PutWall1 = Num(s, "putWall1"), CallWall1 = Num(s, "callWall1"), ContextZeroGamma = Num(s, "contextZeroGamma"),
                EmRangeRth = Num(s, "emRangeRth"),
            };
            var cm = s.TryGetValue("charmMagnet", out v) ? v as Dictionary<string, object> : null;
            if (cm != null) { o.System.CharmMagnet = Num(cm, "strike"); o.System.CharmMagnetKind = cm.TryGetValue("tipo", out v) ? v as string : null; }
            foreach (var w in (List<object>)p["walls"]) o.Walls.Add(WallOf((Dictionary<string, object>)w));
            if (p.TryGetValue("band", out v) && v is List<object>) foreach (var w in (List<object>)v) o.Band.Add(WallOf((Dictionary<string, object>)w));
            var r = p.TryGetValue("rules", out v) ? v as Dictionary<string, object> : null;
            if (r != null)
            {
                var cs = r.TryGetValue("CHART_SELECTION", out v) ? v as Dictionary<string, object> : null;
                o.Rules = new LevelRules
                {
                    AdjacentGap = Num(r, "ADJACENT_GAP") ?? 6, ZoneGap = Num(cs, "zoneGap") ?? 11, FillBands = (int)(Num(cs, "fillBands") ?? 2),
                    ArenaBufferEm = Num(r, "ARENA_BUFFER_EM") ?? 0.25, ReserveStepEm = Num(r, "RESERVE_STEP_EM") ?? 0.5, ReserveWalls = (int)(Num(r, "RESERVE_WALLS") ?? 2),
                    MinTargetPts = Num(r, "MIN_TARGET_PTS") ?? 10, MinTargetPct = Num(r, "MIN_TARGET_PCT") ?? 0.00135,
                };
            }
            return o;
        }
    }

    /// <summary>A small JSON reader (objects, arrays, numbers, strings, true/false/null): no extra assembly to reference.</summary>
    public static class MiniJson
    {
        public static double? Num(Dictionary<string, object> o, string k)
        {
            object v;
            return o != null && o.TryGetValue(k, out v) && v is double ? (double?)(double)v : null;
        }

        public static object Parse(string s) { int i = 0; return Value(s, ref i); }

        private static void Ws(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

        private static bool At(string s, int i, string word) { return string.CompareOrdinal(s, i, word, 0, word.Length) == 0; }

        private static object Value(string s, ref int i)
        {
            Ws(s, ref i);
            char c = s[i];
            if (c == '{')
            {
                var o = new Dictionary<string, object>(); i++; Ws(s, ref i);
                if (s[i] == '}') { i++; return o; }
                while (true)
                {
                    Ws(s, ref i); string k = Str(s, ref i); Ws(s, ref i); i++;   // ':'
                    o[k] = Value(s, ref i); Ws(s, ref i);
                    if (s[i++] == '}') return o;
                }
            }
            if (c == '[')
            {
                var a = new List<object>(); i++; Ws(s, ref i);
                if (s[i] == ']') { i++; return a; }
                while (true)
                {
                    a.Add(Value(s, ref i)); Ws(s, ref i);
                    if (s[i++] == ']') return a;
                }
            }
            if (c == '"') return Str(s, ref i);
            if (At(s, i, "true")) { i += 4; return true; }
            if (At(s, i, "false")) { i += 5; return false; }
            if (At(s, i, "null")) { i += 4; return null; }
            int st = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            return double.Parse(s.Substring(st, i - st), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private static string Str(string s, ref int i)
        {
            var sb = new StringBuilder(); i++;   // opening quote
            while (s[i] != '"')
            {
                if (s[i] == '\\')
                {
                    i++;
                    char e = s[i];
                    if (e == 'u') { sb.Append((char)Convert.ToInt32(s.Substring(i + 1, 4), 16)); i += 4; }
                    else sb.Append(e == 'n' ? '\n' : e == 't' ? '\t' : e == 'r' ? '\r' : e == 'b' ? '\b' : e == 'f' ? '\f' : e);
                }
                else sb.Append(s[i]);
                i++;
            }
            i++;
            return sb.ToString();
        }
    }
}
