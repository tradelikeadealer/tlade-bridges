// TLADe — the terminal's level selection and analysis field, ported to C# (NinjaTrader 8 and any .NET host).
// Java copy of tools/indicatorV3/calc/TLADeLevels.cs (for MotiveWave), line for line; the C# is checked against the
// terminal and this copy against the C# (tools/indicatorV3/mw/calc/test). The other public classes of the same C# file
// (GexWall, SystemLevels, LevelRules, LevelVisibility, LevelPayload, ChartLine, ChartSelection, RadarLevel, Radar,
// FieldArrow, Field, Arena, MiniJson) are in their own files as Java requires.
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
// Java: OrderBy / OrderByDescending are DotNet.orderBy / orderByDescending (stable, .NET's double ordering); a
// Dictionary / HashSet keyed by a double uses DotNet.key (.NET's equality: -0.0 == 0.0).
package tlade.calc;

import java.time.LocalDate;
import java.time.LocalDateTime;
import java.time.OffsetDateTime;
import java.time.ZoneOffset;
import java.time.format.DateTimeFormatter;
import java.time.format.DateTimeParseException;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.ConcurrentHashMap;
import java.util.function.BiFunction;
import java.util.function.DoublePredicate;
import java.util.function.DoubleUnaryOperator;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

public final class Levels
{
    private Levels() { }

    // ── JavaScript arithmetic ────────────────────────────────────────────────────────────────────────
    private static double jsRound(double x) { return Math.floor(x + 0.5); }
    private static double r2(double x) { return jsRound(x * 100) / 100; }
    private static long k(double x) { return (long) jsRound(x * 100); }

    // ── small LINQ helpers (Concat, Distinct, Any over doubles) ──────────────────────────────────────────
    @SafeVarargs
    private static <T> List<T> concat(List<? extends T>... lists)
    {
        List<T> o = new ArrayList<>();
        for (List<? extends T> l : lists) o.addAll(l);
        return o;
    }

    /** Distinct() on doubles: first occurrence kept, .NET's double equality. */
    private static List<Double> distinct(List<Double> a)
    {
        Set<Double> seen = new HashSet<>(); List<Double> o = new ArrayList<>();
        for (Double v : a) if (seen.add(DotNet.key(v))) o.add(v);
        return o;
    }

    private static Set<Double> setOf(List<Double> a) { Set<Double> s = new HashSet<>(); for (Double v : a) s.add(DotNet.key(v)); return s; }

    // ── levelsBy.ts ──────────────────────────────────────────────────────────────────────────────────
    /** levelMass: net = |call + put|, total = |call| + |put|. */
    public static double levelMass(double call, double put, String by)
    {
        return "net".equals(by) ? Math.abs(call + put) : Math.abs(call) + Math.abs(put);
    }

    private static final class Picked { List<Double> First = new ArrayList<>(), Reserve = new ArrayList<>(); }

    private static Picked selectForView(String by, BiFunction<String, List<Double>, Picked> run, double gap, DoubleUnaryOperator totalOf, DoublePredicate magnetAt)
    {
        if (!"both".equals(by)) return run.apply(by, null);
        Picked t0 = run.apply("total", null); Picked n0 = run.apply("net", null);
        Picked t = run.apply("total", n0.First); Picked n = run.apply("net", t0.First);
        List<Double> first = settle(uniq(concat(t.First, n.First)), new ArrayList<>(), gap, totalOf, magnetAt);
        Set<Long> loaded = new HashSet<>(); for (double v : first) loaded.add(k(v));
        List<Double> reserveIn = new ArrayList<>();
        for (double v : uniq(concat(t.Reserve, n.Reserve))) if (!loaded.contains(k(v))) reserveIn.add(v);
        List<Double> reserve = settle(reserveIn, first, gap, totalOf, magnetAt);
        Picked p = new Picked(); p.First = first; p.Reserve = reserve;
        return p;
    }

    // selectForView's uniq
    private static List<Double> uniq(List<Double> a)
    {
        List<Long> order = new ArrayList<>(); Map<Long, Double> val = new HashMap<>();
        for (double v : a) { long kk = k(v); if (!val.containsKey(kk)) order.add(kk); val.put(kk, v); }
        List<Double> o = new ArrayList<>(); for (long kk : order) o.add(val.get(kk));
        return o;
    }

    // selectForView's settle
    private static List<Double> settle(List<Double> list, List<Double> held, double gap, DoubleUnaryOperator totalOf, DoublePredicate magnetAt)
    {
        List<Double> kept = new ArrayList<>();
        for (double v : DotNet.orderByDescending(list, x -> totalOf.applyAsDouble(x)))
        {
            boolean any = false;
            for (double kk : concat(held, kept))
                if (Math.abs(kk - v) >= 0.01 && Math.abs(kk - v) <= gap && magnetAt.test(kk) == magnetAt.test(v)) { any = true; break; }
            if (!any) kept.add(v);
        }
        List<Double> o = new ArrayList<>();
        for (double v : list) if (DotNet.contains(kept, v)) o.add(v);
        return o;
    }

    // ── levelTitle.ts ────────────────────────────────────────────────────────────────────────────────
    /** string.ToUpperInvariant: each UTF-16 unit by itself. */
    private static String upper(String s)
    {
        char[] c = s.toCharArray();
        for (int i = 0; i < c.length; i++) c[i] = Character.toUpperCase(c[i]);
        return new String(c);
    }

    public static boolean isZeroGammaLabel(String label)
    {
        String u = upper(label != null ? label : "");
        return u.contains("ZERO") || u.contains("ZG");
    }

    private static String axisTitle(GexWall w) { return (w.Label != null ? w.Label : "") + (w.Spring ? " !S!" : ""); }

    private static final Map<String, Pattern> Patterns = new ConcurrentHashMap<>();

    private static String replaceFirst(String s, String pattern, String with)
    {
        Pattern re = Patterns.computeIfAbsent(pattern, x -> Pattern.compile(x, Pattern.CASE_INSENSITIVE));
        return re.matcher(s).replaceFirst(Matcher.quoteReplacement(with));
    }

    private static String rankedWallTitle(String title, Integer rank, boolean max)
    {
        if (max) return replaceFirst(replaceFirst(title, "Call Wall", "Max CW"), "Put Wall", "Max PW");
        String n = rank != null && rank != 0 ? " " + Integer.toString(rank) : "";
        return replaceFirst(replaceFirst(title, "Call Wall", "CW" + n), "Put Wall", "PW" + n);
    }

    static String shortSystemTitle(String t)
    {
        t = replaceFirst(t, "ZERO GAMMA", "ZG"); t = replaceFirst(t, "Max Pain", "MP"); t = replaceFirst(t, "Delta Flip", "DF");
        t = replaceFirst(t, "Charm Magnet", "CM"); t = replaceFirst(t, "Vol High", "VH"); return replaceFirst(t, "Vol Low", "VL");
    }

    private static String wallKind(GexWall w)
    {
        String u = upper(w.Label != null ? w.Label : "");
        return u.contains("CALL WALL") ? "CW" : u.contains("PUT WALL") ? "PW" : null;
    }

    // ── sessionLevels.ts ─────────────────────────────────────────────────────────────────────────────
    public static Arena sessionArena(SystemLevels s, LevelRules R)
    {
        boolean globex = s.EmHigh != null && s.EmLow != null && s.EmHigh > s.EmLow;
        boolean rth = s.EmHighRth != null && s.EmLowRth != null && s.EmHighRth > s.EmLowRth;
        if (!globex && !rth) return null;
        double em = globex ? s.EmHigh - s.EmLow : s.EmHighRth - s.EmLowRth;
        double hi = Math.max(globex ? s.EmHigh : Double.NEGATIVE_INFINITY, rth ? s.EmHighRth : Double.NEGATIVE_INFINITY);
        double lo = Math.min(globex ? s.EmLow : Double.POSITIVE_INFINITY, rth ? s.EmLowRth : Double.POSITIVE_INFINITY);
        Arena a = new Arena(); a.Lo = lo - em * R.ArenaBufferEm; a.Hi = hi + em * R.ArenaBufferEm; a.Step = em * R.ReserveStepEm;
        return a;
    }

    /** viewArena: rangePct null = the expected-move arena ('em'), else ± that percent of the snapshot's spot. */
    public static Arena viewArena(SystemLevels s, Double spot, Double rangePct, LevelRules R)
    {
        Arena arena = sessionArena(s, R);
        if (rangePct == null || !(spot != null && spot > 0)) return arena;
        double half = spot * rangePct / 100;
        Arena a = new Arena(); a.Lo = spot - half; a.Hi = spot + half; a.Step = arena != null ? arena.Step : half / 2;
        return a;
    }

    private static boolean inZoneOf(double strike, List<Double> others, double gap)
    {
        for (double o : others) if (Math.abs(o - strike) >= 0.01 && Math.abs(o - strike) <= gap) return true;
        return false;
    }

    private static List<Double> systemStrikes(SystemLevels s)
    {
        List<Double> o = new ArrayList<>();
        for (Double v : new Double[] { s.ZeroGamma, s.MaxPain, s.EmHigh, s.EmLow, s.EmHighRth, s.EmLowRth, s.VolBandHigh, s.VolBandLow })
            if (v != null) o.add(v);
        return o;
    }

    private static final class SW { final double Strike, Mass; SW(double strike, double mass) { Strike = strike; Mass = mass; } }

    /** selectSessionLevels with `extra` empty (the chart and the analysis never pass the profile's strikes). */
    private static Picked selectSession(List<SW> walls, double spot, int perSide, Arena arena, Double rHigh, Double rLow,
        List<Double> firstWalls, List<Double> gateLevels, LevelRules R)
    {
        double gap = R.ZoneGap; int fillBands = R.FillBands;
        List<SW> inside;
        if (arena != null) { inside = new ArrayList<>(); for (SW w : walls) if (w.Strike >= arena.Lo && w.Strike <= arena.Hi) inside.add(w); }
        else inside = walls;
        List<Double> takenOrder = new ArrayList<>(); Set<Double> taken = new HashSet<>();
        BiFunction<List<SW>, Integer, List<Double>> take = (list, n) ->
        {
            List<Double> o = new ArrayList<>();
            for (SW w : DotNet.orderByDescending(list, x -> x.Mass))
            {
                if (o.size() >= n) break;
                if (taken.contains(DotNet.key(w.Strike))) continue;
                boolean near = false;
                for (double t : concat(takenOrder, firstWalls)) if (Math.abs(t - w.Strike) <= gap) { near = true; break; }
                if (near) continue;
                taken.add(DotNet.key(w.Strike)); takenOrder.add(w.Strike); o.add(w.Strike);
            }
            return o;
        };
        List<SW> upIn = new ArrayList<>(), dnIn = new ArrayList<>();
        for (SW w : inside) if (w.Strike >= spot) upIn.add(w);
        List<Double> up = take.apply(upIn, perSide);
        for (SW w : inside) if (w.Strike < spot) dnIn.add(w);
        List<Double> dn = take.apply(dnIn, perSide);
        if (arena == null) { Picked p = new Picked(); p.First = concat(up, dn); return p; }

        List<SW> pool = walls;
        // fill(up, 1); fill(dn, -1);
        for (int f = 0; f < 2; f++)
        {
            List<Double> side = f == 0 ? up : dn; int sign = f == 0 ? 1 : -1;
            for (int k = 1; k <= fillBands && side.size() < perSide && arena.Step > 0; k++)
            {
                double edge = sign > 0 ? arena.Hi : arena.Lo;
                List<SW> band = new ArrayList<>();
                for (SW w : pool) { double d = sign * (w.Strike - edge); if (d > (k - 1) * arena.Step && d <= k * arena.Step && (sign > 0 ? w.Strike >= spot : w.Strike < spot)) band.add(w); }
                side.addAll(take.apply(band, Math.min(R.ReserveWalls, perSide - side.size())));
            }
        }
        Picked res = new Picked(); res.First = concat(up, dn);
        double buffer = arena.Step * (R.ArenaBufferEm / R.ReserveStepEm);
        // extend("up"); extend("down");
        for (String dir : new String[] { "up", "down" })
        {
            int sign = dir.equals("down") ? -1 : 1;
            Double seen = dir.equals("down") ? rLow : rHigh;
            double ext = seen != null ? (sign > 0 ? Math.max(seen, spot) : Math.min(seen, spot)) : spot;
            double edge = dir.equals("down") ? arena.Lo + buffer : arena.Hi - buffer;
            for (int k = 0; k < 12; k++)
            {
                List<Double> sideIn = new ArrayList<>();
                for (double v : distinct(concat(takenOrder, gateLevels != null ? gateLevels : new ArrayList<Double>())))
                    if (dir.equals("down") ? v < spot : v >= spot) sideIn.add(v);
                List<Double> side = DotNet.orderBy(sideIn, v -> sign * v);
                double gate = side.size() >= 2 ? side.get(side.size() - 2) : side.size() == 1 ? side.get(0) : edge;
                boolean touched = sign * (ext - gate) >= 0;
                boolean pastEm = fillBands == 0 && k == 0 && sign * (ext - edge) > 0;
                if (!touched && !pastEm) break;
                double outer = side.size() > 0 ? side.get(side.size() - 1) : (sign * (spot - edge) > 0 ? spot : edge);
                List<SW> band = new ArrayList<>();
                for (SW w : pool) if (sign * (w.Strike - outer) > 0 && sign * (w.Strike - outer) <= arena.Step) band.add(w);
                List<Double> got = take.apply(band, Math.min(R.ReserveWalls, perSide));
                if (got.size() == 0) break;
                res.Reserve.addAll(got);
            }
        }
        return res;
    }

    // ── chartLevels.ts ───────────────────────────────────────────────────────────────────────────────
    private static final class Entry
    {
        double Strike; String Label, Display, Color; double LineWidth; int LineStyle;
        Entry(String label, String color, double lineWidth, int lineStyle) { Label = label; Color = color; LineWidth = lineWidth; LineStyle = lineStyle; }
    }

    private static final Set<String> SystemLabels = new HashSet<>(Arrays.asList("ZERO GAMMA", "Max Pain", "Delta Flip", "EM High Globex", "EM Low Globex", "EM High RTH", "EM Low RTH", "Vol High", "Vol Low"));
    private static final Set<String> PaLabels = new HashSet<>(Arrays.asList("PDH", "PDL", "PWH", "PWL", "PMH", "PML"));

    /** The published walls plus the band's, each strike once, the published copy winning (bandLevels.withBand). */
    public static List<GexWall> withBand(LevelPayload p)
    {
        if (p.Band.size() == 0) return new ArrayList<>(p.Walls);
        Set<Long> at = new HashSet<>(); for (GexWall w : p.Walls) at.add(k(w.Strike));
        List<GexWall> o = new ArrayList<>(p.Walls);
        for (GexWall b : p.Band) if (!at.contains(k(b.Strike))) o.add(b);
        return o;
    }

    public static ChartSelection chart(LevelPayload p, LevelVisibility vis, int levelCount, String levelsBy, Double rangeHigh, Double rangeLow, Double rangePct)
    {
        return chart(p, vis, levelCount, levelsBy, rangeHigh, rangeLow, rangePct, 0, "#22d3ee", "#f472b6");
    }

    public static ChartSelection chart(LevelPayload p, LevelVisibility vis, int levelCount, String levelsBy, Double rangeHigh, Double rangeLow, Double rangePct, int userLineStyle)
    {
        return chart(p, vis, levelCount, levelsBy, rangeHigh, rangeLow, rangePct, userLineStyle, "#22d3ee", "#f472b6");
    }

    /**
     * selectChartLevels: the lines the chart draws and their titles. `levelsBy` is the view's criterion ("net" for NET GEX,
     * "both" for TOT GEX + QUANT), `rangeHigh/Low` the high and low traded since the snapshot (touchedRange), `rangePct` the
     * viewer's range (null = EM). lineStyle: 0 solid, 2 dashed, 4 dotted (the user's level line style).
     */
    public static ChartSelection chart(LevelPayload p, LevelVisibility vis, int levelCount, String levelsBy, Double rangeHigh, Double rangeLow,
        Double rangePct, int userLineStyle, String skinBull, String skinBear)
    {
        LevelRules R = p.Rules; SystemLevels sys = p.System;
        List<GexWall> levels = withBand(p);
        Double filterSpot = p.Spot;

        // deduplicateLevels
        List<Double> order = new ArrayList<>(); Map<Double, Entry> map = new HashMap<>();
        java.util.function.BiConsumer<Double, Entry> set = (s, e) -> { e.Strike = s; if (!map.containsKey(DotNet.key(s))) order.add(s); map.put(DotNet.key(s), e); };
        boolean rthEm = sys.EmHighRth != null || sys.EmLowRth != null;
        String preEmColor = rthEm ? "#6d5b9c" : "#8b5cf6"; double preEmWidth = rthEm ? 1 : 2;
        if (vis.ZeroGamma && sys.ZeroGamma != null) set.accept(sys.ZeroGamma, new Entry("ZERO GAMMA", "#ffffff", 2, userLineStyle));
        if (vis.MaxPain && sys.MaxPain != null) set.accept(sys.MaxPain, new Entry("Max Pain", "#ef4444", 2, userLineStyle));
        if (vis.DeltaFlip && sys.DeltaFlip != null) set.accept(sys.DeltaFlip, new Entry("Delta Flip", "#f59e0b", 2, userLineStyle));
        if (vis.Em && sys.EmHigh != null) set.accept(sys.EmHigh, new Entry("EM High Globex", preEmColor, preEmWidth, userLineStyle));
        if (vis.Em && sys.EmLow != null) set.accept(sys.EmLow, new Entry("EM Low Globex", preEmColor, preEmWidth, userLineStyle));
        if (vis.Em && sys.EmHighRth != null) set.accept(sys.EmHighRth, new Entry("EM High RTH", "#8b5cf6", 2, userLineStyle));
        if (vis.Em && sys.EmLowRth != null) set.accept(sys.EmLowRth, new Entry("EM Low RTH", "#8b5cf6", 2, userLineStyle));
        if (vis.VolBands && sys.VolBandHigh != null) set.accept(sys.VolBandHigh, new Entry("Vol High", "#94a3b8", 1, userLineStyle));
        if (vis.VolBands && sys.VolBandLow != null) set.accept(sys.VolBandLow, new Entry("Vol Low", "#94a3b8", 1, userLineStyle));
        for (GexWall level : levels)
        {
            double s = level.Strike;
            if (isZeroGammaLabel(level.Label)) continue;
            if (map.containsKey(DotNet.key(s))) { Entry held = map.get(DotNet.key(s)); held.Display = (held.Display != null ? held.Display : held.Label) + " · " + axisTitle(level); continue; }
            String lbl = upper(level.Label != null ? level.Label : "");
            String color = "#9ca3af";
            if (lbl.contains("CALL WALL") || lbl.contains("CW")) color = skinBear;
            else if (lbl.contains("PUT WALL") || lbl.contains("PW")) color = skinBull;
            else if (lbl.contains("MAGNET") || lbl.contains("MAG")) color = "#4ade80";
            else if ("resistance".equals(level.State)) color = skinBear;
            else if ("support".equals(level.State)) color = skinBull;
            set.accept(s, new Entry(axisTitle(level), color, 1, userLineStyle));
        }
        List<Entry> allLevels = new ArrayList<>(); for (double s : order) allLevels.add(map.get(DotNet.key(s)));

        double currentSpot = filterSpot != null && filterSpot != 0 ? filterSpot : 0;
        int halfCount = (int) Math.ceil(levelCount / 2.0);
        List<Entry> systemPA = new ArrayList<>(), gexOnly = new ArrayList<>();
        for (Entry l : allLevels) if (SystemLabels.contains(l.Label) || PaLabels.contains(l.Label)) systemPA.add(l);
        for (Entry l : allLevels) if (!SystemLabels.contains(l.Label) && !PaLabels.contains(l.Label)) gexOnly.add(l);
        Map<Double, GexWall> rawAt = new HashMap<>();
        for (GexWall l : levels) rawAt.put(DotNet.key(l.Strike), l);

        java.util.function.Function<Double, Double> firstStrike = o ->
        {
            if (o == null) return null;
            GexWall hit = null;
            for (GexWall l : levels) if (Math.abs(l.Strike - o) < 0.01) { hit = l; break; }
            return hit != null ? hit.Strike : o;
        };
        Double pw1 = firstStrike.apply(sys.PutWall1), cw1 = firstStrike.apply(sys.CallWall1);
        DoublePredicate isFirst = s -> (pw1 != null && s == pw1.doubleValue()) || (cw1 != null && s == cw1.doubleValue());
        List<Entry> firstWalls = new ArrayList<>();
        for (Entry l : gexOnly) if (isFirst.test(l.Strike)) firstWalls.add(l);
        Object[][] firstDefs = { { pw1, "Put Wall", skinBull }, { cw1, "Call Wall", skinBear } };
        for (Object[] f : firstDefs)
        {
            Double fs = (Double) f[0];
            if (fs == null) continue;
            boolean any = false; for (Entry l : allLevels) if (l.Strike == fs.doubleValue()) { any = true; break; }
            if (any) continue;
            Entry e = new Entry((String) f[1], (String) f[2], 1, 0); e.Strike = fs;
            firstWalls.add(e);
        }

        Arena arena = viewArena(sys, filterSpot, rangePct, R);
        List<Double> firstList = new ArrayList<>(); if (pw1 != null) firstList.add(pw1); if (cw1 != null) firstList.add(cw1);
        List<Entry> sel = new ArrayList<>(); for (Entry l : gexOnly) if (!isFirst.test(l.Strike)) sel.add(l);
        BiFunction<String, List<Double>, Picked> run = (by, gate) ->
        {
            List<SW> ws = new ArrayList<>();
            for (Entry l : sel) { GexWall raw = rawAt.get(DotNet.key(l.Strike)); ws.add(new SW(l.Strike, raw != null ? levelMass(raw.Call, raw.Put, by) : 0)); }
            return selectSession(ws, currentSpot, halfCount, arena, rangeHigh, rangeLow, firstList, gate, R);
        };
        Picked picked = selectForView(levelsBy, run, R.AdjacentGap,
            s -> { GexWall raw = rawAt.get(DotNet.key(s)); return raw != null ? levelMass(raw.Call, raw.Put, "total") : 0; },
            s -> { GexWall raw = rawAt.get(DotNet.key(s)); return raw != null && raw.IsBalanced; });
        Set<Double> firstSet = setOf(picked.First);
        Set<Double> newAt = setOf(picked.Reserve);
        List<Entry> gexAbove = new ArrayList<>(), gexBelow = new ArrayList<>(), gexReserve = new ArrayList<>();
        for (Entry l : gexOnly) if (firstSet.contains(DotNet.key(l.Strike)) && l.Strike >= currentSpot) gexAbove.add(l);
        for (Entry l : gexOnly) if (firstSet.contains(DotNet.key(l.Strike)) && l.Strike < currentSpot) gexBelow.add(l);
        for (double s : picked.Reserve)
        {
            Entry hit = null;
            for (Entry l : gexOnly) if (l.Strike == s) { hit = l; break; }
            if (hit == null) throw new java.util.NoSuchElementException("Sequence contains no matching element");
            gexReserve.add(hit);
        }

        Map<Double, String> kindAt = new HashMap<>();
        for (GexWall l : levels) kindAt.put(DotNet.key(l.Strike), l.Label != null ? l.Label : "");
        for (Entry l : concat(firstWalls, gexReserve)) if (!kindAt.containsKey(DotNet.key(l.Strike))) kindAt.put(DotNet.key(l.Strike), l.Label);
        java.util.function.Predicate<Entry> switchedOff = l ->
        {
            String kind = kindAt.get(DotNet.key(l.Strike));
            return ("Call Wall".equals(kind) && !vis.CallWall) || ("Put Wall".equals(kind) && !vis.PutWall);
        };
        List<Entry> loadedEntries = concat(firstWalls, gexAbove, gexBelow, gexReserve);
        List<Entry> filtered = new ArrayList<>();
        for (Entry l : loadedEntries) if (!switchedOff.test(l)) filtered.add(l);
        filtered.addAll(systemPA);

        Map<Double, GexWall> wallAt = new HashMap<>();
        for (GexWall l : levels) if (!isZeroGammaLabel(l.Label)) wallAt.put(DotNet.key(l.Strike), l);
        List<Double> loadedAt = new ArrayList<>(); for (Entry l : loadedEntries) loadedAt.add(l.Strike);
        Set<Double> yielded = new HashSet<>();
        for (Entry l : systemPA) if (wallAt.containsKey(DotNet.key(l.Strike)) && !isFirst.test(l.Strike) && inZoneOf(l.Strike, loadedAt, R.ZoneGap)) yielded.add(DotNet.key(l.Strike));
        List<GexWall> loadedWalls = new ArrayList<>();
        List<Entry> lwIn = concat(gexAbove, gexBelow, gexReserve);
        for (Entry l : systemPA) if (!yielded.contains(DotNet.key(l.Strike))) lwIn.add(l);
        for (Entry l : lwIn) if (wallAt.containsKey(DotNet.key(l.Strike))) loadedWalls.add(wallAt.get(DotNet.key(l.Strike)));

        // rankWalls over the loaded walls but the Max ones; the published PW 1 / CW 1 are always 'max'.
        Map<Double, Integer> ranks = new HashMap<>();
        for (String kind : new String[] { "CW", "PW" })
        {
            int i = 0;
            List<GexWall> ofKind = new ArrayList<>();
            for (GexWall w : loadedWalls) if (!isFirst.test(w.Strike) && kind.equals(wallKind(w))) ofKind.add(w);
            for (GexWall w : DotNet.orderByDescending(ofKind, w -> Math.abs(w.Call + w.Put)))
                ranks.put(DotNet.key(w.Strike), ++i);
        }

        List<Double> lkIn = new ArrayList<>();
        for (Entry f : firstWalls) lkIn.add(r2(f.Strike));
        for (GexWall w : loadedWalls) lkIn.add(r2(w.Strike));
        List<Double> loadedKey = DotNet.orderBy(distinct(lkIn), v -> v);

        java.util.function.Function<Entry, String> nameOf = l ->
        {
            String n = yielded.contains(DotNet.key(l.Strike)) ? l.Label : (l.Display != null ? l.Display : l.Label);
            return n != null ? n : "";
        };
        java.util.function.Function<Entry, String> titleOf = l ->
        {
            Integer r = ranks.get(DotNet.key(l.Strike));
            return rankedWallTitle(shortSystemTitle(nameOf.apply(l)), r, isFirst.test(l.Strike));
        };
        Set<Double> topLoaded = new HashSet<>();
        for (String kind : new String[] { "Call Wall", "Put Wall" })
        {
            Double bestS = null; double bestR = 0;
            for (Entry l : concat(gexAbove, gexBelow, gexReserve))
            {
                GexWall w = wallAt.get(DotNet.key(l.Strike));
                if (w == null || !kind.equals(w.Label)) continue;
                Integer r = ranks.get(DotNet.key(w.Strike));
                double rr = r != null && !isFirst.test(w.Strike) ? (double) r : Double.POSITIVE_INFINITY;
                if (bestS == null || DotNet.compare(rr, bestR) < 0) { bestS = w.Strike; bestR = rr; }   // OrderBy(x => x.r).FirstOrDefault()
            }
            if (bestS != null) topLoaded.add(DotNet.key(bestS));
        }

        ChartSelection outSel = new ChartSelection(); outSel.LoadedStrikes = loadedKey;
        for (Entry level : filtered)
        {
            boolean top = topLoaded.contains(DotNet.key(level.Strike)) && !SystemLabels.contains(level.Label) && !PaLabels.contains(level.Label);
            boolean max = isFirst.test(level.Strike);
            ChartLine line = new ChartLine();
            line.Price = level.Strike; line.Color = level.Color; line.LineWidth = level.LineWidth;
            line.LineStyle = max ? 2 : top ? 0 : level.LineStyle;
            line.Title = newAt.contains(DotNet.key(level.Strike)) ? titleOf.apply(level) + " · NEW" : titleOf.apply(level);
            outSel.Lines.add(line);
        }
        return outSel;
    }

    // ── analysisLevels.ts ────────────────────────────────────────────────────────────────────────────
    private static final int[] AnalysisCounts = { 2, 4, 6, 10, 16, 20 };
    public static int analysisCountFor(int displayCount)
    {
        int best = AnalysisCounts[0];
        for (int c : AnalysisCounts) if (c <= displayCount) best = c;
        return best;
    }

    private static List<RadarLevel> take(List<RadarLevel> sorted, int n) { return new ArrayList<>(sorted.subList(0, Math.max(0, Math.min(n, sorted.size())))); }

    private static List<RadarLevel> pool(List<RadarLevel> levels, double spot, Double volLow, int perSide)
    {
        // poolIndices; the radar levels carry no Zero Gamma (filtered out before) and a finite strike.
        List<RadarLevel> aboveIn = new ArrayList<>(), belowIn = new ArrayList<>();
        for (RadarLevel l : levels) if (l.Strike >= spot) aboveIn.add(l);
        for (RadarLevel l : levels) if (l.Strike < spot) belowIn.add(l);
        List<RadarLevel> o = concat(take(DotNet.orderByDescending(aboveIn, l -> l.Mass), perSide), take(DotNet.orderByDescending(belowIn, l -> l.Mass), perSide));
        if (volLow != null)
        {
            boolean any = false; for (RadarLevel l : o) if (l.Strike < volLow) { any = true; break; }
            if (!any)
            {
                List<RadarLevel> under = new ArrayList<>(); for (RadarLevel l : levels) if (l.Strike < volLow) under.add(l);
                List<RadarLevel> sorted = DotNet.orderByDescending(under, l -> l.Mass);
                RadarLevel keeper = sorted.size() > 0 ? sorted.get(0) : null;
                if (keeper != null) o.add(keeper);
            }
        }
        return o;
    }

    // ── guideContext.ts: radarLevels ─────────────────────────────────────────────────────────────────
    private static RadarLevel mapLevel(GexWall l, String levelsBy)
    {
        double callAbs = Math.abs(l.Call), putAbs = Math.abs(l.Put);
        String type = isZeroGammaLabel(l.Label) ? "ZG" : callAbs + putAbs < 1e6 ? "MAGNET" : l.IsBalanced ? "MAGNET" : "WALL";
        RadarLevel r = new RadarLevel();
        r.Strike = l.Strike; r.Type = type;
        r.Label = type.equals("MAGNET") ? "Magnet" : (callAbs >= putAbs ? "Call Wall" : "Put Wall");
        r.Mass = levelMass(l.Call, l.Put, "net".equals(levelsBy) ? "net" : "total"); r.Net = levelMass(l.Call, l.Put, "net"); r.Tot = levelMass(l.Call, l.Put, "total");
        r.Side = callAbs >= putAbs ? "call" : "put"; r.HoldV2 = l.HoldV2; r.BreakV2 = l.BreakV2;
        return r;
    }

    private static boolean near(double a, double b) { return Math.abs(a - b) < 0.01; }

    /** The levels the analysis works on: the chart's own (guideContext radarLevels, chartLevelCount given).
     * `levelsBy` as for Chart; `liveSpot` the price now. Null when the terminal's radarLevels is null. */
    public static Radar radarLevels(LevelPayload p, int levelCount, String levelsBy, Double liveSpot, Double rangeHigh, Double rangeLow, Double rangePct)
    {
        LevelRules R = p.Rules; SystemLevels sgl = p.System;
        if (p.Walls.size() == 0) return null;
        Double spotV = liveSpot != null ? liveSpot : p.Spot;
        List<RadarLevel> mapped = new ArrayList<>();
        for (GexWall w : p.Walls) { RadarLevel x = mapLevel(w, levelsBy); if (!x.Type.equals("ZG")) mapped.add(x); }
        List<RadarLevel> mappedBand = new ArrayList<>();
        for (GexWall w : p.Band)
        {
            RadarLevel x = mapLevel(w, levelsBy);
            if (x.Type.equals("ZG")) continue;
            boolean any = false; for (RadarLevel m : mapped) if (Math.abs(m.Strike - x.Strike) < 0.01) { any = true; break; }
            if (!any) mappedBand.add(x);
        }
        Arena arena = viewArena(sgl, p.Spot, rangePct, R);
        List<RadarLevel> candidates;
        if (arena != null) { candidates = new ArrayList<>(); for (RadarLevel l : mapped) if (l.Strike >= arena.Lo && l.Strike <= arena.Hi) candidates.add(l); }
        else candidates = mapped;
        int analysisCount = analysisCountFor(levelCount);
        List<RadarLevel> pool = spotV == null ? take(DotNet.orderByDescending(candidates, l -> l.Mass), analysisCount * 2)
            : pool(candidates, spotV, sgl.VolBandLow, analysisCount);
        if (pool.size() == 0) return null;
        Radar rl = new Radar(); rl.Pool = pool; rl.Spot = spotV;
        if (p.Spot == null) return rl;   // no snapshot spot: the terminal's `loaded` is undefined

        double snapSpot = p.Spot;
        List<Double> pinnedAt = systemStrikes(sgl);
        if (sgl.PutWall1 != null) pinnedAt.add(sgl.PutWall1);
        if (sgl.CallWall1 != null) pinnedAt.add(sgl.CallWall1);
        DoublePredicate isPinned = s -> { for (double x : pinnedAt) if (near(x, s)) return true; return false; };
        List<RadarLevel> withBandL = concat(mapped, mappedBand);
        List<RadarLevel> pinned = new ArrayList<>(), rest = new ArrayList<>();
        for (RadarLevel l : withBandL) if (isPinned.test(l.Strike)) pinned.add(l);
        for (RadarLevel l : withBandL) if (!isPinned.test(l.Strike)) rest.add(l);
        List<Double> firstAt = new ArrayList<>(); if (sgl.PutWall1 != null) firstAt.add(sgl.PutWall1); if (sgl.CallWall1 != null) firstAt.add(sgl.CallWall1);
        int perSide = (int) Math.ceil(levelCount / 2.0);
        BiFunction<String, List<Double>, Picked> run = (by, gate) ->
        {
            List<SW> ws = new ArrayList<>();
            for (RadarLevel l : rest) ws.add(new SW(l.Strike, "net".equals(by) ? l.Net : l.Tot));
            return selectSession(ws, snapSpot, perSide, arena, rangeHigh, rangeLow, firstAt, gate, R);
        };
        java.util.function.DoubleFunction<RadarLevel> firstOrDefault = s -> { for (RadarLevel x : rest) if (x.Strike == s) return x; return null; };
        Picked picked = selectForView(levelsBy, run, R.AdjacentGap,
            s -> { RadarLevel l = firstOrDefault.apply(s); return l != null ? l.Tot : 0; },
            s -> { RadarLevel l = firstOrDefault.apply(s); return l != null && "MAGNET".equals(l.Type); });
        java.util.function.DoubleFunction<RadarLevel> byStrike = s ->
        {
            RadarLevel l = firstOrDefault.apply(s);
            if (l == null) throw new java.util.NoSuchElementException("Sequence contains no matching element");
            return l;
        };
        List<Double> loadedAt = concat(picked.First, picked.Reserve, firstAt);
        List<RadarLevel> pinnedKept = new ArrayList<>();
        for (RadarLevel l : pinned)
        {
            boolean isFirst = false; for (double f : firstAt) if (near(f, l.Strike)) { isFirst = true; break; }
            if (isFirst || !inZoneOf(l.Strike, loadedAt, R.ZoneGap)) pinnedKept.add(l);
        }
        List<Double> counted = concat(picked.First, picked.Reserve);
        if (arena != null)
        {
            List<Double> far = new ArrayList<>();
            for (double f : firstAt)
            {
                boolean anyGe = false, anyLe = false;
                for (double kk : counted) { if (kk >= f) anyGe = true; if (kk <= f) anyLe = true; }
                if ((f > arena.Hi && !anyGe) || (f < arena.Lo && !anyLe)) far.add(f);
            }
            rl.FarFirst = far;
        }
        List<RadarLevel> loaded = new ArrayList<>(pinnedKept);
        for (double s : picked.First) loaded.add(byStrike.apply(s));
        for (double s : picked.Reserve) loaded.add(byStrike.apply(s));
        rl.Loaded = loaded;
        return rl;
    }

    // ── guideContext.ts: fieldLevels, fieldGeometry, buildBattlefieldArrows ─────────────────────────
    private static List<RadarLevel> fieldLevels(List<RadarLevel> loaded, LevelRules R)
    {
        List<RadarLevel> kept = new ArrayList<>();
        for (RadarLevel l : DotNet.orderByDescending(loaded, x -> x.Tot))
        {
            boolean any = false;
            for (RadarLevel kk : kept) if (Math.abs(kk.Strike - l.Strike) >= 0.01 && Math.abs(kk.Strike - l.Strike) <= R.AdjacentGap) { any = true; break; }
            if (!any) kept.add(l);
        }
        List<RadarLevel> o = new ArrayList<>();
        for (RadarLevel l : loaded) if (kept.contains(l)) o.add(l);   // reference equality, as the C# class
        return o;
    }

    /**
     * buildBattlefieldArrows: the Gamma range, the Daily elapsed range, the stages and the sectors. `liveSpot` the price
     * now, `dayHigh/dayLow` the futures day's high and low (asiaRead.dayHigh / dayLow). Null when the terminal draws none.
     */
    public static Field battlefieldArrows(LevelPayload p, Radar rl, Double liveSpot, Double dayHigh, Double dayLow)
    {
        LevelRules R = p.Rules;
        if (rl == null || rl.Pool.size() == 0) return null;
        // The ratio of the display scale to the published one: 1 on ES/NQ, where both spots are the live price.
        Double ctxSpot = liveSpot != null ? liveSpot : p.Spot;
        double factor = (ctxSpot != null && ctxSpot != 0 && rl.Spot != null && rl.Spot != 0) ? rl.Spot / ctxSpot : 1;
        if (p.System.VolBandHigh == null || p.System.VolBandLow == null) return null;
        double volHi = p.System.VolBandHigh * factor, volLo = p.System.VolBandLow * factor;
        Double zeroGamma = p.System.ContextZeroGamma != null ? (Double) (p.System.ContextZeroGamma * factor) : null;
        double spot = rl.Spot != null ? rl.Spot : 0;
        List<RadarLevel> loaded = fieldLevels(rl.Loaded, R);
        double minGap = spot * 0.002, snapWin = spot * 0.003;
        List<Double> strikeCandidates = new ArrayList<>();
        for (RadarLevel l : rl.Pool) if (l.Strike > 0) strikeCandidates.add(l.Strike);
        DoubleUnaryOperator snapToStrike = edge ->
        {
            List<Double> nearIn = new ArrayList<>();
            for (double s : strikeCandidates) if (Math.abs(s - edge) <= snapWin) nearIn.add(s);
            List<Double> nearS = DotNet.orderBy(nearIn, s -> Math.abs(s - edge));
            return nearS.size() > 0 ? nearS.get(0) : edge;
        };
        double gLo = snapToStrike.applyAsDouble(volLo), gHi = snapToStrike.applyAsDouble(volHi);
        if (gLo > gHi) { double t = gLo; gLo = gHi; gHi = t; }
        if (gHi - gLo < minGap) { gLo = volLo; gHi = volHi; }
        double curHi = dayHigh != null ? dayHigh : spot, curLo = dayLow != null ? dayLow : spot;

        List<FieldArrow> arrows = new ArrayList<>();
        boolean merged = dayHigh != null && dayLow != null && Math.abs(curHi - gHi) < 1 && Math.abs(curLo - gLo) < 1;
        arrows.add(new FieldArrow("range", gLo, gHi));
        if (!merged && dayHigh != null && dayLow != null && curHi > curLo) arrows.add(new FieldArrow("daily", curLo, curHi));

        Set<Double> far = new HashSet<>(); for (double f : rl.FarFirst) far.add(DotNet.key(r2(f)));
        double minTarget = Math.min(R.MinTargetPts, spot * R.MinTargetPct);
        boolean confirmedNeg = spot < volLo;
        List<Double> reentryIn = new ArrayList<>();
        for (RadarLevel l : loaded) if (l.Strike > spot && l.Strike >= gLo) reentryIn.add(l.Strike);
        List<Double> reentryL = DotNet.orderBy(reentryIn, s -> s);
        if (confirmedNeg) chain(arrows, loaded, far, minGap, minTarget, "up", spot, reentryL.size() > 0 ? reentryL.get(0) : gLo, curHi, zeroGamma);
        chain(arrows, loaded, far, minGap, minTarget, "up", Math.max(gHi, curHi), null, null, null);
        chain(arrows, loaded, far, minGap, minTarget, "down", Math.min(gLo, curLo), null, null, null);

        Field field = new Field(); field.GLo = gLo; field.GHi = gHi; field.CurLo = curLo; field.CurHi = curHi; field.Arrows = arrows;
        if (dayHigh != null && dayLow != null && curHi > curLo)
        {
            final double eps = 0.01;
            List<Double> insideIn = new ArrayList<>();
            List<Double> r2s = new ArrayList<>(); for (RadarLevel l : loaded) r2s.add(r2(l.Strike));
            for (double s : distinct(r2s)) if (s > curLo + eps && s < curHi - eps) insideIn.add(s);
            List<Double> inside = DotNet.orderBy(insideIn, s -> s);
            double minStage = minTarget, top = curHi, bottom = curLo;
            List<FieldArrow> rest = new ArrayList<>();
            for (FieldArrow a : arrows)
            {
                if (a.Kind.equals("range") || a.Kind.equals("daily")) { rest.add(a); continue; }
                double lo = Math.min(a.From, a.To), hi = Math.max(a.From, a.To);
                if (lo >= curLo - eps && hi <= curHi + eps) continue;
                if (!a.Kind.equals("down") && lo < curHi - eps)
                {
                    if (hi - curHi >= minStage - 0.01) rest.add(new FieldArrow("up", curHi, hi)); else top = Math.max(top, hi);
                    continue;
                }
                if (a.Kind.equals("down") && hi > curLo + eps)
                {
                    if (curLo - lo >= minStage - 0.01) rest.add(new FieldArrow(a.Kind, curLo, lo)); else bottom = Math.min(bottom, lo);
                    continue;
                }
                rest.add(a.Kind.equals("reclaim") ? new FieldArrow("up", a.From, a.To) : a);
            }
            List<Double> edges = new ArrayList<>(); edges.add(bottom); edges.addAll(inside); edges.add(top);
            for (int i = 0; i < edges.size() - 1; i++)
            {
                double a = edges.get(i), b = edges.get(i + 1);
                FieldArrow s = new FieldArrow("sector", a, b); s.Side = b <= spot ? "down" : a >= spot ? "up" : "mid";
                rest.add(s);
            }
            field.Arrows = rest;
        }
        return field;
    }

    // buildBattlefieldArrows' chain (a closure over arrows, loaded, far, minGap, minTarget in the C#)
    private static void chain(List<FieldArrow> arrows, List<RadarLevel> loaded, Set<Double> far, double minGap, double minTarget,
        String dir, double anchor, Double bound, Double reclaimTo, Double cap)
    {
        DoublePredicate within = s -> bound == null || (dir.equals("up") ? s <= bound : s >= bound);
        List<Double> beyond = new ArrayList<>();
        for (RadarLevel l : loaded) if ((dir.equals("up") ? l.Strike > anchor : l.Strike < anchor) && within.test(l.Strike)) beyond.add(r2(l.Strike));
        List<Double> notFar = new ArrayList<>(); for (double x : beyond) if (!far.contains(DotNet.key(x))) notFar.add(x);
        List<Double> targets = distinct(notFar);
        double prev = anchor;
        double stageEps = minGap * 0.2;
        for (double pp : (dir.equals("up") ? DotNet.orderBy(targets, x -> x) : DotNet.orderByDescending(targets, x -> x)))
        {
            if (Math.abs(pp - prev) < stageEps) continue;
            if (reclaimTo != null && prev == anchor && pp <= reclaimTo) { prev = pp; continue; }
            boolean reclaim = reclaimTo != null && prev != anchor && prev <= reclaimTo && (cap == null || prev < cap);
            double to = reclaim && cap != null && pp > cap ? cap : pp;
            if (Math.abs(to - prev) >= minTarget - 0.01) arrows.add(new FieldArrow(reclaim ? "reclaim" : dir, prev, to));
            prev = pp;
        }
        Double end = cap != null ? cap : bound;
        if (reclaimTo != null && end != null && prev != anchor && end - prev >= minTarget - 0.01 && (bound == null || prev < bound - 0.01))
            arrows.add(new FieldArrow("reclaim", prev, end));
    }

    // ── The payload ──────────────────────────────────────────────────────────────────────────────────
    private static Double num(Map<String, Object> o, String k) { Object v; return o != null && (v = o.get(k)) instanceof Double ? (Double) v : null; }

    @SuppressWarnings("unchecked")
    private static GexWall wallOf(Map<String, Object> w)
    {
        Object v;
        GexWall g = new GexWall();
        Double s = num(w, "strike"); g.Strike = s != null ? s : 0;
        g.Label = (v = w.get("label")) instanceof String ? (String) v : null; g.State = (v = w.get("state")) instanceof String ? (String) v : null;
        g.IsBalanced = (v = w.get("isBalanced")) instanceof Boolean && (Boolean) v; g.Spring = (v = w.get("spring")) instanceof Boolean && (Boolean) v;
        Double c = num(w, "callGex"), p = num(w, "putGex");
        g.Call = c != null ? c : 0; g.Put = p != null ? p : 0; g.HoldV2 = num(w, "holdV2"); g.BreakV2 = num(w, "breakV2");
        return g;
    }

    /** DateTime.TryParse(s, InvariantCulture, AdjustToUniversal | AssumeUniversal) for the ISO 8601 shapes the payload
     * carries ("2026-12-07T08:03:11.632Z"; an offset converted to UTC; no zone = UTC; a date alone = its 00:00 UTC), then
     * (long)(pub - epoch).TotalMilliseconds. Null when it does not parse. */
    static Long parsePublishedAtMs(String s)
    {
        String t = s.trim();
        java.time.Instant inst = null;
        try { inst = OffsetDateTime.parse(t, DateTimeFormatter.ISO_OFFSET_DATE_TIME).toInstant(); }
        catch (DateTimeParseException e1)
        {
            try { inst = LocalDateTime.parse(t, DateTimeFormatter.ISO_LOCAL_DATE_TIME).toInstant(ZoneOffset.UTC); }
            catch (DateTimeParseException e2)
            {
                try { inst = LocalDate.parse(t, DateTimeFormatter.ISO_LOCAL_DATE).atStartOfDay().toInstant(ZoneOffset.UTC); }
                catch (DateTimeParseException e3) { return null; }
            }
        }
        long ticks = inst.getEpochSecond() * 10000000L + inst.getNano() / 100;   // DateTime ticks since the epoch
        return (long) ((double) ticks / 10000);
    }

    /** The payload v3 as MiniJson parses it. */
    @SuppressWarnings("unchecked")
    public static LevelPayload fromJson(Map<String, Object> p)
    {
        Object v;
        LevelPayload o = new LevelPayload();
        o.Ticker = (v = p.get("ticker")) instanceof String ? (String) v : null; o.DateId = (v = p.get("dateId")) instanceof String ? (String) v : null;
        o.SessionId = (v = p.get("sessionId")) instanceof String ? (String) v : null; o.Spot = num(p, "spot");
        if ((v = p.get("publishedAt")) instanceof String)
        {
            Long pub = parsePublishedAtMs((String) v);
            if (pub != null) o.PublishedAtMs = pub;
        }
        Object so = DotNet.at(p, "system");
        Map<String, Object> s = so instanceof Map ? (Map<String, Object>) so : null;
        SystemLevels sl = new SystemLevels();
        sl.ZeroGamma = num(s, "zeroGamma"); sl.MaxPain = num(s, "maxPain"); sl.DeltaFlip = num(s, "deltaFlip"); sl.EmHigh = num(s, "emHigh"); sl.EmLow = num(s, "emLow");
        sl.EmHighRth = num(s, "emHighRth"); sl.EmLowRth = num(s, "emLowRth"); sl.VolBandHigh = num(s, "volBandHigh"); sl.VolBandLow = num(s, "volBandLow");
        sl.PutWall1 = num(s, "putWall1"); sl.CallWall1 = num(s, "callWall1"); sl.ContextZeroGamma = num(s, "contextZeroGamma");
        sl.EmRangeRth = num(s, "emRangeRth");
        o.System = sl;
        Map<String, Object> cm = (v = s.get("charmMagnet")) instanceof Map ? (Map<String, Object>) v : null;
        if (cm != null) { o.System.CharmMagnet = num(cm, "strike"); o.System.CharmMagnetKind = (v = cm.get("tipo")) instanceof String ? (String) v : null; }
        for (Object w : (List<Object>) DotNet.at(p, "walls")) o.Walls.add(wallOf((Map<String, Object>) w));
        if ((v = p.get("band")) instanceof List) for (Object w : (List<Object>) v) o.Band.add(wallOf((Map<String, Object>) w));
        Map<String, Object> r = (v = p.get("rules")) instanceof Map ? (Map<String, Object>) v : null;
        if (r != null)
        {
            Map<String, Object> cs = (v = r.get("CHART_SELECTION")) instanceof Map ? (Map<String, Object>) v : null;
            LevelRules lr = new LevelRules();
            lr.AdjacentGap = or(num(r, "ADJACENT_GAP"), 6); lr.ZoneGap = or(num(cs, "zoneGap"), 11); lr.FillBands = (int) or(num(cs, "fillBands"), 2);
            lr.ArenaBufferEm = or(num(r, "ARENA_BUFFER_EM"), 0.25); lr.ReserveStepEm = or(num(r, "RESERVE_STEP_EM"), 0.5); lr.ReserveWalls = (int) or(num(r, "RESERVE_WALLS"), 2);
            lr.MinTargetPts = or(num(r, "MIN_TARGET_PTS"), 10); lr.MinTargetPct = or(num(r, "MIN_TARGET_PCT"), 0.00135);
            o.Rules = lr;
        }
        return o;
    }

    private static double or(Double v, double d) { return v != null ? v : d; }
}
