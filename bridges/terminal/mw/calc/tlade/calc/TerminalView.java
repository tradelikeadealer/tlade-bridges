// TLADe terminal view — the platform-neutral half of every .NET indicator (NinjaTrader 8, ATAS, Quantower), 4 December 2026.
// Java copy of tools/indicatorV3/calc/TLADeView.cs (for MotiveWave), line for line; checked against the C#
// (tools/indicatorV3/mw/calc/test). ViewStrike, ViewWall, ViewLevel, ViewNode, ViewItem and ViewSettings, public classes
// of the same C# file, are in their own files as Java requires. `volatile` fields stay volatile, `lock` is synchronized.
//
// What an indicator needs between the v3 payload and its own drawing code, written once (Regola #12):
//   - loading: the TLADe API call (indicatorData ?v=3) and the payload's own lists (GEX profile, walls, Quantum nodes);
//   - the terminal's chart and Analysis column for the chart's bars and the user's settings (TLADeLevels.cs);
//   - the structures from the 5m bars (TLADeWorldlines.cs, TLADeStructure.cs);
//   - the bars themselves when a platform has no 5m series of its own: its candles bucketed to 5m, days from them.
// A platform file keeps only what its API owns: reading its bars, its timer, its properties and its painting.
// Every list here is replaced whole, never edited in place: a render thread reads the reference it finds.
// Plain C# 5: NinjaTrader 8 compiles these files with its own compiler.
package tlade.calc;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.math.BigDecimal;
import java.math.MathContext;
import java.math.RoundingMode;
import java.net.HttpURLConnection;
import java.net.URI;
import java.nio.charset.StandardCharsets;
import java.time.LocalDate;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;

public final class TerminalView
{
    // The TLADe API (functions/src/indicatorData.ts, ?v=3). 60 requests an hour per key, shared with the other TLADe
    // indicators and charts on the same key: one every 10 minutes per chart leaves room for several (Stefano, 6/12/2026);
    // a new publication (6 a day) reaches the chart within 10 minutes.
    public static final String ApiUrl = "https://europe-west1-omggex.cloudfunctions.net/indicatorData";
    public static final int FetchEverySec = 600;

    // What the payload brings (replaced whole when a new payload arrives).
    public volatile List<ViewStrike> Profile = new ArrayList<>();
    public volatile List<ViewWall> Walls = new ArrayList<>();
    public volatile List<ViewNode> NodeRows = new ArrayList<>();   // every node: the published ones, then the band's
    public volatile LevelPayload Payload;
    public double Em = Double.NaN;                                     // the H1 lines' Expected Move (system.expectedRange)
    public volatile String Ident = "";
    private String _key = "";
    private Double _pubEmHighRth, _pubEmLowRth;                        // the payload's own RTH band (normally none)
    private List<ViewWall> _pubWalls = new ArrayList<>();              // the walls as published, before the chart moves them

    // What is computed from it with the chart's bars and the settings (replaced whole at each recompute).
    public volatile List<ViewLevel> Loaded = new ArrayList<>();
    /** Strikes rounded to the cent, stored with .NET's double equality (DotNet.key: -0.0 folded into 0.0). */
    public volatile Set<Double> Active = new HashSet<>();
    public volatile List<ViewNode> Nodes = new ArrayList<>();
    public volatile List<ViewItem> Items = new ArrayList<>();
    /** LWChart.tsx Day High / Day Low: the elapsed range of the last bar's futures day (elapsedDayRange); [high, low], null without bars. */
    public volatile double[] DayRange;
    /** The Charm Magnet line of the payload (null when it has none), set when the payload is applied. */
    public volatile ViewLevel CharmMagnet;
    public volatile List<Worldline> Wl = new ArrayList<>();
    public volatile List<Breakout> Bo = new ArrayList<>();
    public volatile SessionAvwap Av;
    public volatile List<SessionBox> Boxes = new ArrayList<>();
    public volatile List<PaLevel> Pa = new ArrayList<>();
    public long LastBarMs;
    private final Object _lock = new Object();

    // ── Loading ───────────────────────────────────────────────────────────────────────────────────────
    /** The TLADe index of a chart's instrument root: ES / MES → SPX, NQ / MNQ → NDX, else null. */
    public static String tickerOf(String root)
    {
        switch (upper((root != null ? root : "").trim()))
        {
            case "ES": case "MES": return "SPX";
            case "NQ": case "MNQ": return "NDX";
            default: return null;
        }
    }

    private static String upper(String s) { char[] c = s.toCharArray(); for (int i = 0; i < c.length; i++) c[i] = Character.toUpperCase(c[i]); return new String(c); }

    /** The v3 payload from the TLADe API. Null with the reason in <code>error[0]</code> when it fails (C#: out string error). */
    public static String fetch(String ticker, String apiKey, String[] error)
    {
        error[0] = null;
        HttpURLConnection req = null;
        try
        {
            // The C# raises ServicePointManager.SecurityProtocol to TLS 1.2 for .NET Framework; the JDK negotiates it by default.
            req = (HttpURLConnection) URI.create(ApiUrl + "?ticker=" + ticker + "&v=3").toURL().openConnection();
            req.setRequestMethod("GET");
            req.setConnectTimeout(8000);
            req.setReadTimeout(8000);
            req.setRequestProperty("X-API-Key", apiKey);
            int code = req.getResponseCode();
            if (code >= 400)
            {
                InputStream es = req.getErrorStream();
                error[0] = code + " " + (es != null ? readAll(es) : "");
                return null;
            }
            try (InputStream in = req.getInputStream()) { return readAll(in); }
        }
        catch (Exception e) { error[0] = e.getMessage(); }
        finally { if (req != null) req.disconnect(); }
        return null;
    }

    private static String readAll(InputStream in) throws IOException
    {
        ByteArrayOutputStream b = new ByteArrayOutputStream();
        byte[] buf = new byte[8192]; int n;
        while ((n = in.read(buf)) > 0) b.write(buf, 0, n);
        String s = b.toString(StandardCharsets.UTF_8);
        return s.startsWith("﻿") ? s.substring(1) : s;   // StreamReader drops a UTF-8 BOM
    }

    /** Reads a payload (a sample file's { payload, golden } too). Returns null when applied, "same" when it is the
     * publication already held, else the reason it was not read. */
    @SuppressWarnings("unchecked")
    public String apply(String json)
    {
        Object rootO = MiniJson.parse(json);
        Map<String, Object> root = rootO instanceof Map ? (Map<String, Object>) rootO : null;
        if (root == null) return "not JSON";
        // A sample file is { payload, golden }: its payload. Its golden block is the terminal's answer, not read here.
        Map<String, Object> p;
        if (root.containsKey("payload")) { Object po = root.get("payload"); p = po instanceof Map ? (Map<String, Object>) po : null; }
        else p = root;
        Double v = MiniJson.num(p, "v");
        if (v == null || v != 3) return "not a v3 payload";
        String key = DotNet.toStr(DotNet.at(p, "ticker")) + "|" + DotNet.toStr(DotNet.at(p, "dateId")) + "|" + DotNet.toStr(DotNet.at(p, "sessionId")) + "|"
            + DotNet.toStr(p.containsKey("publishedAt") ? p.get("publishedAt") : "");
        if (key.equals(_key) && Payload != null) return "same";
        List<ViewStrike> profile = new ArrayList<>();
        for (Object o : (List<Object>) DotNet.at(p, "profile"))
        {
            List<Object> a = (List<Object>) o;
            ViewStrike s = new ViewStrike(); s.Price = DotNet.toDouble(a.get(0)); s.Call = DotNet.toDouble(a.get(1)); s.Put = DotNet.toDouble(a.get(2));
            profile.add(s);
        }
        List<ViewWall> walls = new ArrayList<>();
        for (String k : new String[] { "walls", "band" })
            for (Object o : (List<Object>) DotNet.at(p, k))
            {
                Map<String, Object> w = (Map<String, Object>) o;
                ViewWall vw = new ViewWall(); Double st = MiniJson.num(w, "strike");
                vw.Price = st != null ? st : 0; vw.HoldV2 = MiniJson.num(w, "holdV2"); vw.Hot = k.equals("walls");
                walls.add(vw);
            }
        // The Quantum nodes: published first, then the band file's for strikes not published (terminal/services/bandLevels.ts withBand).
        List<ViewNode> rows = new ArrayList<>(); Set<Long> seen = new HashSet<>();
        for (String k : new String[] { "nodes", "bandNodes" })
            for (Object o : (List<Object>) DotNet.at(p, k))
            {
                List<Object> a = (List<Object>) o;
                double s = DotNet.toDouble(a.get(0));
                if (!seen.add((long) DotNet.round(s * 100)) || !(a.get(4) instanceof Double)) continue;
                ViewNode n = new ViewNode();
                n.Price = s; n.LagUp = a.get(1) instanceof Double ? (Double) a.get(1) : null; n.LagDown = a.get(2) instanceof Double ? (Double) a.get(2) : null;
                n.Wall = "REPULSOR".equals(a.get(3) instanceof String ? (String) a.get(3) : null); n.Mass = (Double) a.get(4);
                rows.add(n);
            }
        // Without it the terminal draws no H1 line at all, live or dead (ChartSection computedWorldlines).
        Object sysO = DotNet.at(p, "system");
        Double er = MiniJson.num(sysO instanceof Map ? (Map<String, Object>) sysO : null, "expectedRange");
        Em = er != null ? er : Double.NaN;
        Profile = profile; Walls = walls; _pubWalls = walls; NodeRows = rows;
        Payload = Levels.fromJson(p);
        // ChartSection.tsx charmMagnet → LWChart.tsx CHARM MAGNET LINE: orange #f97316, 2px, solid, titled
        // shortSystemTitle("Charm Magnet (<kind>)"). The kind is the published one: the terminal's translateMotherTerm only
        // renames the Italian labels of snapshots older than 2/6/2026, which the live payload never carries.
        Double cmS = Payload.System.CharmMagnet;
        if (cmS != null && cmS > 0)
        {
            ViewLevel cm = new ViewLevel(); cm.Price = cmS; cm.Rgb = new int[] { 249, 115, 22 }; cm.Width = 2;
            String kind = Payload.System.CharmMagnetKind;
            cm.Title = Levels.shortSystemTitle(kind == null || kind.isEmpty() ? "Charm Magnet" : "Charm Magnet (" + kind + ")");
            CharmMagnet = cm;
        }
        else CharmMagnet = null;
        _pubEmHighRth = Payload.System.EmHighRth; _pubEmLowRth = Payload.System.EmLowRth;
        _key = key;
        Ident = DotNet.toStr(DotNet.at(p, "ticker")) + " " + DotNet.toStr(DotNet.at(p, "dateId")) + " " + DotNet.toStr(DotNet.at(p, "sessionId"));
        return null;
    }

    // ── The terminal's chart and Analysis column ──────────────────────────────────────────────────────
    public void recompute(List<Bar5> bars, ViewSettings s) { recompute(bars, s, null, 0); }

    public void recompute(List<Bar5> bars, ViewSettings s, List<Bar5> daily) { recompute(bars, s, daily, 0); }

    /** The levels and the Analysis column for the payload, the chart's 5m bars (closed, oldest first) and the settings:
     * the price now is the last close, touchedRange the bars since the publication, elapsedDayRange the last bar's futures day.
     * daily: the daily series as for ComputeStructures (null = days from the bars); nowMs: the clock the terminal's
     * Hold/Break reads (0 = the end of the last bar). */
    public void recompute(List<Bar5> bars, ViewSettings s, List<Bar5> daily, long nowMs)
    {
        LevelPayload p = Payload;
        if (p == null || s == null) return;
        synchronized (_lock)
        {
            Double live = null, rHi = null, rLo = null, dHi = null, dLo = null;
            if (bars != null && bars.size() > 0)
            {
                live = bars.get(bars.size() - 1).C;
                String day = Structure.futuresDay(bars.get(bars.size() - 1).T);
                for (Bar5 b : bars)
                {
                    if (p.PublishedAtMs != null && b.T >= p.PublishedAtMs)
                    { if (rHi == null || b.H > rHi) rHi = b.H; if (rLo == null || b.L < rLo) rLo = b.L; }
                    if (Structure.futuresDay(b.T).equals(day))
                    { if (dHi == null || b.H > dHi) dHi = b.H; if (dLo == null || b.L < dLo) dLo = b.L; }
                }
            }
            // The RTH expected-move band, anchored on these bars and written into the system levels before anything reads
            // them, as App.tsx does with computeEmRthLevels ("L'EM RTH ANCORATO DAL TERMINALE"): the arena, the selection,
            // the numbering and the EM RTH lines all read it. Without it (before 09:30) the payload's own stays.
            double[] rthBand = Structure.emRth(bars, p.System.EmRangeRth != null ? p.System.EmRangeRth : 0);
            p.System.EmHighRth = rthBand != null ? (Double) rthBand[0] : _pubEmHighRth;
            p.System.EmLowRth = rthBand != null ? (Double) rthBand[1] : _pubEmLowRth;
            // The Hold/Break the terminal prints: the published one moved by the wall's state today and the confluences
            // on these bars (App.tsx enrichedSnapshot), on the published walls only. Without bars it stays as published.
            Walls = enrichWalls(_pubWalls, bars, daily, nowMs, p.System);
            String by = s.NetView ? "net" : "both";
            int count = displayCount(s.LevelCount);
            ChartSelection chart = Levels.chart(p, s.Visibility, count, by, rHi, rLo, s.RangePct);
            Radar rl = Levels.radarLevels(p, count, by, live, rHi, rLo, s.RangePct);
            Field field = Levels.battlefieldArrows(p, rl, live, dHi, dLo);

            List<ViewLevel> loaded = new ArrayList<>();
            for (ChartLine l : chart.Lines)
            {
                ViewLevel vl = new ViewLevel(); vl.Price = l.Price; vl.Title = l.Title; vl.Rgb = hex(l.Color); vl.Dashed = l.LineStyle == 2; vl.Width = (float) l.LineWidth;
                loaded.add(vl);
            }
            // LWChart.tsx visibleStrikeSet = the chart's loaded walls: the active GEX bars and the Quantum nodes.
            Set<Double> active = new HashSet<>();
            for (double v : chart.LoadedStrikes) active.add(DotNet.key(DotNet.round(v * 100) / 100));
            List<ViewNode> nodes = new ArrayList<>();
            for (ViewNode n : NodeRows) if (active.contains(DotNet.key(DotNet.round(n.Price * 100) / 100))) nodes.add(n);
            List<ViewItem> items = new ArrayList<>();
            if (field != null)
                // fieldBoxes.ts keeps the box's prices low-first (field.from = min, field.to = max) and LWChart's analysisItems
                // read them so: a "down" box (7255.93 > 7225.93) is left from its top and targets its base.
                for (FieldArrow a : field.Arrows)
                {
                    ViewItem it = new ViewItem();
                    it.Kind = a.Kind; it.Side = "sector".equals(a.Kind) ? (a.Side != null ? a.Side : "mid") : null;
                    it.From = Math.min(a.From, a.To); it.To = Math.max(a.From, a.To); it.Lo = Math.min(a.From, a.To); it.Hi = Math.max(a.From, a.To);
                    items.add(it);
                }
            // LWChart.tsx analysisItems: the Break share of the level a box is left from, and of its other edge.
            for (ViewItem it : items)
            {
                double leave = "down".equals(it.Kind) || "down".equals(it.Side) || "mid".equals(it.Side) ? it.To : it.From;
                it.BreakPct = pctAt(leave);
                it.BreakPctLo = "mid".equals(it.Side) ? pctAt(it.From) : null;
                it.BreakPctFar = "mid".equals(it.Side) ? null : pctAt(leave == it.From ? it.To : it.From);
            }
            Loaded = loaded; Active = active; Nodes = nodes; Items = items;
            DayRange = dHi != null && dLo != null ? new double[] { dHi, dLo } : null;
        }
    }

    /** The walls with the terminal's live Hold/Break (TLADeHoldBreak.cs): new objects, the published list untouched. */
    private List<ViewWall> enrichWalls(List<ViewWall> pub, List<Bar5> bars, List<Bar5> daily, long nowMs, SystemLevels sys)
    {
        boolean anyHot = false; for (ViewWall w : pub) if (w.Hot && w.HoldV2 != null) { anyHot = true; break; }
        if (bars == null || bars.size() == 0 || !anyHot) return pub;
        if (nowMs <= 0) nowMs = bars.get(bars.size() - 1).T + 300000L;
        List<Bar5> day = HoldBreak.dayBars(bars);
        List<HbSource> src = HoldBreak.sources(bars, daily, nowMs, Em, sys);
        List<ViewWall> o = new ArrayList<>();
        for (ViewWall w : pub)
        {
            if (!w.Hot || w.HoldV2 == null) { o.add(w); continue; }
            double h = HoldBreak.withConfluences(HoldBreak.withWallState(w.HoldV2, w.Price, day), w.Price, src);
            ViewWall n = new ViewWall(); n.Price = w.Price; n.HoldV2 = h; n.Hot = true;
            o.add(n);
        }
        return o;
    }

    /** The H1 displacement lines and the structures from the same 5m bars (and a daily series, oldest first, each bar
     * stamped 00:00 ET of its trading day, the last one still forming). <code>nowMs</code>: the clock PDH/PDL/PWH/PWL read. */
    public void computeStructures(List<Bar5> bars, List<Bar5> daily, long nowMs, boolean worldlines, boolean structures)
    {
        if (bars == null || bars.size() == 0) return;
        LastBarMs = bars.get(bars.size() - 1).T;
        // Every bar handed over is closed: "now" is the end of the last one.
        if (worldlines && !Double.isNaN(Em)) Wl = Worldlines.compute(bars, Em, bars.get(bars.size() - 1).T + 300000L);
        if (!structures) return;
        Bo = Structure.breakouts(bars, daily);
        Av = Structure.avwap(bars);
        Boxes = Structure.sessionBoxes(bars);
        Pa = Structure.paLevels(bars, daily, nowMs);
    }

    // ── The bars ──────────────────────────────────────────────────────────────────────────────────────
    /** The terminal's window: 5 days of 5m bars (fetchCandles '5d'). Here the last 5 ET calendar days in the data. */
    public static List<Bar5> lastDays(List<Bar5> all, int days)
    {
        List<String> seen = new ArrayList<>();
        for (Bar5 b : all) { String d = Worldlines.etMinutes(b.T).etDate; if (seen.size() == 0 || !seen.get(seen.size() - 1).equals(d)) seen.add(d); }
        if (seen.size() == 0) return new ArrayList<>();
        String first = seen.get(Math.max(0, seen.size() - days));
        List<Bar5> o = new ArrayList<>();
        for (Bar5 b : all) { String d = Worldlines.etMinutes(b.T).etDate; if (d.compareTo(first) >= 0) o.add(b); }   // string.CompareOrdinal
        return o;
    }

    /** A platform's candles (start time, Unix ms, oldest first) bucketed to 5m by their start: a 1m to 5m chart gives
     * the terminal's bars exactly; a tick, range or volume bar counts in the 5 minutes it opened in. */
    public static List<Bar5> to5m(List<Bar5> candles)
    {
        List<Bar5> o = new ArrayList<>();
        Bar5 cur = null;
        for (Bar5 c : candles)
        {
            long t = c.T - ((c.T % 300000L) + 300000L) % 300000L;
            if (cur == null || cur.T != t)
            {
                cur = new Bar5(t, c.O, c.H, c.L, c.C, c.V);
                o.add(cur);
            }
            else { cur.H = Math.max(cur.H, c.H); cur.L = Math.min(cur.L, c.L); cur.C = c.C; cur.V += c.V; }
        }
        return o;
    }

    /** One bar per futures day from intraday bars, stamped 00:00 ET of the trading day as the terminal's daily bars
     * (Yahoo): for a platform with no daily series of its own. The last one is still forming. */
    public static List<Bar5> dailyFrom(List<Bar5> bars)
    {
        List<Bar5> o = new ArrayList<>();
        String day = null; Bar5 cur = null;
        for (Bar5 b : bars)
        {
            String d = Structure.futuresDay(b.T);
            if (!d.equals(day))
            {
                day = d;
                long dt = DotNet.parseDate(d);
                cur = new Bar5(midnightEtMsOfDays(dt), b.O, b.H, b.L, b.C, b.V);
                o.add(cur);
            }
            else { cur.H = Math.max(cur.H, b.H); cur.L = Math.min(cur.L, b.L); cur.C = b.C; cur.V += b.V; }
        }
        return o;
    }

    /** 00:00 ET of a trading day, in Unix ms. (C#: MidnightEtMs(DateTime); the date's time of day is ignored.) */
    public static long midnightEtMs(LocalDate tradingDay) { return midnightEtMsOfDays(tradingDay.toEpochDay()); }

    private static long midnightEtMsOfDays(long days)
    {
        long d = days * DotNet.DAY_MS;
        long noon = d + 12 * 3600000L;
        return d + (Worldlines.isEdtAt(noon) ? 4 : 5) * 3600000L;
    }

    // ── Small rules the drawing reads ─────────────────────────────────────────────────────────────────
    /** The terminal's Levels counts (analysisLevels.DISPLAY_LEVEL_COUNTS); another number goes to the nearest, the higher on a tie. */
    public static int displayCount(int n)
    {
        int[] counts = { 2, 4, 6, 10, 16, 20, 30 };
        if (n <= 0) return 6;
        int best = counts[0];
        for (int c : counts) if (Math.abs(c - n) <= Math.abs(best - n)) best = c;
        return best;
    }

    public static int[] hex(String h)
    {
        if (h == null || h.isEmpty() || h.charAt(0) != '#' || h.length() < 7) return new int[] { 156, 163, 175 };
        return new int[] { Integer.parseInt(h.substring(1, 3), 16), Integer.parseInt(h.substring(3, 5), 16), Integer.parseInt(h.substring(5, 7), 16) };
    }

    /** The Break share of the wall at a price (1 - Mother's holdV2), null when the price is not a wall with one. */
    public Integer pctAt(double price)
    {
        for (ViewWall w : Walls)
            if (Math.abs(w.Price - price) < 0.02 && w.HoldV2 != null)
                return (int) DotNet.roundAwayFromZero((1 - Math.max(0, Math.min(1, w.HoldV2))) * 100);
        return null;
    }

    /** False for an edge of the day's range: it is not a level, no Hold caption. */
    public boolean isLevel(double price)
    {
        for (ViewItem o : Items)
            if ("daily".equals(o.Kind) && (Math.abs(o.From - price) < 0.02 || Math.abs(o.To - price) < 0.02)) return false;
        return true;
    }

    /** A price as the terminal prints it: two decimals, ".00" dropped, halves rounded up as JS Math.round (LWChart.tsx fmt). */
    public static String fmt(double p)
    {
        String s = format00(Math.floor(p * 100 + 0.5) / 100);
        return s.endsWith(".00") ? s.substring(0, s.length() - 3) : s;
    }

    /** double.ToString("0.00", CultureInfo.InvariantCulture): .NET takes 15 significant digits, then rounds them to two
     * decimals (half away from zero on the digits); -0 keeps its sign. */
    private static String format00(double v)
    {
        if (Double.isNaN(v)) return "NaN";
        if (Double.isInfinite(v)) return v > 0 ? "Infinity" : "-Infinity";
        boolean neg = v < 0 || (v == 0 && 1 / v < 0);
        BigDecimal b = new BigDecimal(Math.abs(v));
        if (b.signum() != 0) b = b.round(new MathContext(15, RoundingMode.HALF_UP));
        String s = b.setScale(2, RoundingMode.HALF_UP).toPlainString();
        return neg ? "-" + s : s;
    }
}
