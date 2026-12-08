// TLADe Terminal 1.0.0 — MotiveWave — reads payload v3 (docs/PAYLOAD_V3_SPEC.md), 7 December 2026.
//
// The MotiveWave twin of tools/indicatorV3/atas/TLADeTerminalATAS.cs and tools/indicatorV3/nt8/TLADeTerminalNT.cs:
// the same view, the same settings, the same calculations. Everything between the payload and the picture is the
// shared calc library (tools/indicatorV3/mw/calc/tlade/calc: the Java copy of tools/indicatorV3/calc/*.cs, checked
// against the C# on the terminal's golden cases); this file only reads MotiveWave's bars, runs the fetch thread and
// paints with Java2D in one Figure.
//
// Data, as ATAS (its own 5m candles, days from them), but with MotiveWave's own 5-minute series:
//   - the 5m bars are DataContext.getDataSeries(BarSize.minute(5)), whatever the chart's bar size (the terminal
//     always computes on 5m bars), only the closed ones (start + 5 minutes <= the data clock);
//   - the daily bars are those 5m bars grouped by futures day (TerminalView.dailyFrom), as ATAS: the daily breakout and
//     PWH/PWL see only the days loaded (setMinBars asks for about 40 weekdays of 5m bars);
//   - the 5m drawings (H1 lines and the structures) stay off on a chart whose candles are longer than 5 minutes, with
//     the same notice as ATAS: the rule is the chart's median gap between candle starts, as ATAS measures it.
// Painting: Java2D has float coordinates and real gradients, so the Quantum shade and glow are the terminal's own
// (as NinjaTrader's Direct2D draws them), not ATAS's rings.
// Threading: the TLADe API is called on a daemon thread of this study, never on MotiveWave's calc or draw thread;
// the figure reads only the lists the calc library replaces whole.
package tlade.mw;

import java.awt.BasicStroke;
import java.awt.Color;
import java.awt.Font;
import java.awt.FontMetrics;
import java.awt.GradientPaint;
import java.awt.Graphics2D;
import java.awt.GraphicsEnvironment;
import java.awt.MultipleGradientPaint;
import java.awt.RadialGradientPaint;
import java.awt.Rectangle;
import java.awt.RenderingHints;
import java.awt.Shape;
import java.awt.geom.AffineTransform;
import java.awt.geom.Ellipse2D;
import java.awt.geom.Line2D;
import java.awt.geom.Path2D;
import java.awt.geom.Point2D;
import java.awt.geom.Rectangle2D;
import java.awt.geom.RoundRectangle2D;
import java.math.BigDecimal;
import java.math.MathContext;
import java.math.RoundingMode;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Paths;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.Executors;
import java.util.concurrent.ScheduledExecutorService;
import java.util.concurrent.ScheduledFuture;
import java.util.concurrent.TimeUnit;

import com.motivewave.platform.sdk.common.BarSize;
import com.motivewave.platform.sdk.common.DataContext;
import com.motivewave.platform.sdk.common.DataSeries;
import com.motivewave.platform.sdk.common.Defaults;
import com.motivewave.platform.sdk.common.DrawContext;
import com.motivewave.platform.sdk.common.Instrument;
import com.motivewave.platform.sdk.common.NVP;
import com.motivewave.platform.sdk.common.Settings;
import com.motivewave.platform.sdk.common.desc.BarSizeDescriptor;
import com.motivewave.platform.sdk.common.desc.BooleanDescriptor;
import com.motivewave.platform.sdk.common.desc.DiscreteDescriptor;
import com.motivewave.platform.sdk.common.desc.IntegerDescriptor;
import com.motivewave.platform.sdk.common.desc.SettingDescriptor;
import com.motivewave.platform.sdk.common.desc.SettingGroup;
import com.motivewave.platform.sdk.common.desc.SettingsDescriptor;
import com.motivewave.platform.sdk.common.desc.StringDescriptor;
import com.motivewave.platform.sdk.draw.Figure;
import com.motivewave.platform.sdk.study.Study;
import com.motivewave.platform.sdk.study.StudyHeader;

import tlade.calc.Bar5;
import tlade.calc.Breakout;
import tlade.calc.LevelVisibility;
import tlade.calc.PaLevel;
import tlade.calc.SessionAvwap;
import tlade.calc.SessionBox;
import tlade.calc.AvwapPoint;
import tlade.calc.TerminalView;
import tlade.calc.ViewItem;
import tlade.calc.ViewLevel;
import tlade.calc.ViewNode;
import tlade.calc.ViewSettings;
import tlade.calc.ViewStrike;
import tlade.calc.WlHold;
import tlade.calc.WlPoint;
import tlade.calc.Worldline;

@StudyHeader(
    namespace = "com.tlade",
    id = "TLADE_TERMINAL",
    name = "TLADe Terminal",
    label = "TLADe Terminal",
    desc = "TLADe Terminal 1.0.0 — the TLADe terminal on your chart: GEX column TOT/NET, GEX levels, Analysis column with Hold/Break, H1 lines.",
    menu = "TLADe",
    overlay = true,
    studyOverlay = true,
    supportsBarUpdates = true,
    barUpdatesByDefault = true)
public class TLADeTerminalMW extends Study
{
    static final String VERSION = "1.0.0";

    // ── The terminal's constants (LWChart.tsx), as ATAS / NinjaTrader ───────────────────────────────────
    private static final float RangeLine = 4f, StagesX = 27f;                 // ANALYSIS_RANGE_LINE, ANALYSIS_STAGES_X
    private static final int[] RgbBull = { 34, 211, 238 };                    // GexProfilePrimitive._bullColor
    private static final int[] RgbBear = { 244, 114, 182 };                   // GexProfilePrimitive._bearColor
    private static final int[] RgbSlate = { 148, 163, 184 };                  // inactive strikes
    private static final int[] RgbRange = { 255, 255, 255 };                  // FIELD_RGB
    private static final int[] RgbDaily = { 245, 158, 11 };
    private static final int[] RgbPinch = { 148, 163, 184 };
    private static final int[] RgbUp = { 34, 197, 94 };
    private static final int[] RgbDown = { 239, 68, 68 };
    private static final int[] RgbBadgeText = { 203, 213, 225 };
    private static final int[] RgbPreEu = { 251, 191, 36 }, RgbPre = { 168, 85, 247 }, RgbPa = { 156, 163, 175 };   // #fbbf24 #a855f7 #9ca3af
    private static final int[] RgbBoBull = { 34, 197, 94 }, RgbBoBear = { 239, 68, 68 };                 // #22c55e / #ef4444
    private static final int[] RgbAsia = { 255, 152, 0 }, RgbEu = { 38, 166, 154 }, RgbUs = { 41, 98, 255 }; // #FF9800 #26A69A #2962FF
    private static final int[] Ink = { 10, 14, 23 }, White = { 255, 255, 255 };
    // MotiveWave writes the studies' labels in the price plot's top-left corner, where the GEX column's badge sits:
    // below them. MotiveWave's legend is two rows (instrument and bar size, then the study's label) and ends about 50 px
    // down (seen on chart 7/12/2026: at 22, as NinjaTrader, it covered the badge); ATAS, which writes nothing there, uses 4.
    private static final float BadgeTop = 54;

    // ── Setting keys: the ATAS / NinjaTrader property names ──────────────────────────────────────────────
    static final String AUTO_FETCH = "AutoFetch", API_KEY = "ApiKey", PAYLOAD_OVERRIDE = "PayloadOverride";
    static final String VIEW = "View", GEX_W = "GexColumnWidth", ANA_W = "AnalysisColumnWidth";
    static final String SHOW_LEVEL_LINES = "ShowLevelLines", SHOW_WORLDLINES = "ShowWorldlines", SHOW_BREAKOUTS = "ShowBreakouts",
        SHOW_FVG = "ShowFvg", SHOW_SESSION_AVWAP = "ShowSessionAvwap", SHOW_SESSION_BOXES = "ShowSessionBoxes", SHOW_PA = "ShowPaLevels";
    static final String LEVEL_COUNT = "LevelCount", LEVEL_RANGE = "LevelRange";
    static final String SHOW_ZG = "ShowZeroGamma", SHOW_MP = "ShowMaxPain", SHOW_DF = "ShowDeltaFlip", SHOW_VB = "ShowVolBands",
        SHOW_EM = "ShowEm", SHOW_CW = "ShowCallWalls", SHOW_PW = "ShowPutWalls", SHOW_CM = "ShowCharmMagnet", SHOW_DAY = "ShowDayRange";
    static final String BAR5 = "Bars5m";                                    // invisible: asks MotiveWave for the 5m series
    static final String VIEW_TOT = "TotalGex", VIEW_NET = "NetGex";
    static final String RANGE_EM = "ExpectedMove";

    private static final BarSize FIVE = BarSize.minute(5);
    // The 5m history asked for: about 40 weekdays (the terminal's daily breakout reads 40 weekdays of archived 5m bars).
    private static final int MIN_5M_BARS = 12000;

    // The payload and everything computed from it: the shared calc library. The figure reads the lists it finds.
    private final TerminalView _v = new TerminalView();
    private volatile List<Bar5> _bars5;
    private volatile List<Bar5> _daily;
    private volatile String _status = "";
    private volatile String _apiNote = "";
    private volatile String _barsNote = "";
    private volatile boolean _fine = true;                                   // the chart's candles are 5 minutes or shorter
    private final Object _calc = new Object();                              // one calculation at a time: bars, settings, payload
    private volatile ScheduledExecutorService _exec;
    private ScheduledFuture<?> _fetchTask;
    private String _sourceKey;
    private volatile String _settingsKey = "";
    private long _lastBucket = Long.MIN_VALUE;

    private String identText() { String n = _apiNote; return n.isEmpty() ? _v.Ident : _v.Ident + " | API: " + n; }

    // ── Settings: the same as the ATAS / NinjaTrader properties, group by group, in their order ──────────
    @Override
    public void initialize(Defaults defaults)
    {
        SettingsDescriptor sd = createSD();

        SettingGroup con = sd.addTab("TLADe connection").addGroup("TLADe connection");
        con.addRow(new BooleanDescriptor(AUTO_FETCH, "Auto-fetch from TLADe API", true));
        con.addRow(new StringDescriptor(API_KEY, "API key (from TLADe Terminal)", ""));
        con.addRow(desc(new StringDescriptor(PAYLOAD_OVERRIDE, "Payload override", ""),
            "A v3 payload file, or the JSON itself. When set, it is used instead of the API."));

        SettingGroup view = sd.addTab("TLADe view").addGroup("TLADe view");
        view.addRow(desc(new DiscreteDescriptor(VIEW, "View", VIEW_TOT, Arrays.asList(new NVP(VIEW_TOT, VIEW_TOT), new NVP(VIEW_NET, VIEW_NET))),
            "TOT GEX (call / put) or NET GEX, as the terminal's two tabs"));
        view.addRow(new IntegerDescriptor(GEX_W, "GEX column width", 140, 60, 600, 1));
        view.addRow(new IntegerDescriptor(ANA_W, "Analysis column width", 190, 100, 600, 1));
        view.addRow(new BooleanDescriptor(SHOW_LEVEL_LINES, "Level lines", true));
        view.addRow(desc(new BooleanDescriptor(SHOW_WORLDLINES, "H1 displacement lines", true),
            "The terminal's H1 AVWAP displacement lines (worldlines), computed on 5m bars"));
        // Off by default: the GEX view and the H1 lines are the indicator; the rest is the trader's choice (Stefano, 4/12/2026).
        view.addRow(desc(new BooleanDescriptor(SHOW_BREAKOUTS, "Breakouts", false), "The terminal's breakouts H1/H4/D, the last long and short per timeframe"));
        view.addRow(desc(new BooleanDescriptor(SHOW_FVG, "FVG boxes", false), "The fair value gaps of those breakouts"));
        view.addRow(desc(new BooleanDescriptor(SHOW_SESSION_AVWAP, "Session AVWAP", false), "Asia, EU, US and the previous day's US, on 5m bars"));
        view.addRow(desc(new BooleanDescriptor(SHOW_SESSION_BOXES, "Session boxes", false), "Asia, PreEU, EU, Pre and US ranges of each futures day, on 5m bars"));
        view.addRow(desc(new BooleanDescriptor(SHOW_PA, "PDH / PDL / PWH / PWL", false), "Previous day's and previous week's high and low"));

        // The terminal chart's own level settings (ChartSection: Levels, range, the legend's switches).
        SettingGroup lv = sd.addTab("TLADe levels").addGroup("TLADe levels");
        lv.addRow(desc(new IntegerDescriptor(LEVEL_COUNT, "Levels", 6, 2, 30, 1),
            "How many GEX levels the chart loads: 2, 4, 6, 10, 16, 20 or 30 (half above the snapshot's price, half below)"));
        lv.addRow(desc(new DiscreteDescriptor(LEVEL_RANGE, "Range", RANGE_EM, Arrays.asList(new NVP(RANGE_EM, RANGE_EM),
                new NVP("Pct3", "Pct3"), new NVP("Pct5", "Pct5"), new NVP("Pct8", "Pct8"), new NVP("Pct10", "Pct10"))),
            "Where the levels are taken from: the expected-move arena, or plus and minus a percent of the snapshot's price"));
        lv.addRow(new BooleanDescriptor(SHOW_ZG, "Zero Gamma", true));
        lv.addRow(new BooleanDescriptor(SHOW_MP, "Max Pain", true));
        lv.addRow(new BooleanDescriptor(SHOW_DF, "Delta Flip", true));
        lv.addRow(new BooleanDescriptor(SHOW_VB, "Vol Bands", true));
        lv.addRow(new BooleanDescriptor(SHOW_EM, "Expected Move", true));
        lv.addRow(new BooleanDescriptor(SHOW_CW, "Call Walls", true));
        lv.addRow(new BooleanDescriptor(SHOW_PW, "Put Walls", true));
        // ChartSection's legend: Charm Magnet and Day High / Low, on by default (Day High / Low: Stefano, 18/11/2026).
        lv.addRow(desc(new BooleanDescriptor(SHOW_CM, "Charm Magnet", true), "The snapshot's charm magnet line (CM), as the terminal's legend switch"));
        lv.addRow(desc(new BooleanDescriptor(SHOW_DAY, "Day High / Low", true), "The futures day's high and low so far, as the terminal's legend switch"));

        // The terminal computes on 5m bars whatever the chart's bar size: the 5m series, declared as a (hidden) bar size
        // setting so that Study.getBarSizes() names it to MotiveWave, and its history.
        sd.addInvisibleSetting(new BarSizeDescriptor(BAR5, "5m bars", FIVE));
        setMinBars(MIN_5M_BARS, FIVE);

        createRD();
    }

    private static <T extends SettingDescriptor> T desc(T d, String text) { d.setDescription(text); return d; }

    /** The bar sizes this study reads: the chart's own (the base class's list) and always the 5m series. */
    @Override
    public List getBarSizes()
    {
        @SuppressWarnings("unchecked") List<Object> l = new ArrayList<Object>(super.getBarSizes());
        if (!l.contains(FIVE)) l.add(FIVE);
        return l;
    }

    // ── Settings access (null-safe: a study can be drawn before MotiveWave hands it its settings) ─────────
    boolean bool(String k, boolean d) { Settings s = getSettings(); return s == null ? d : s.getBoolean(k, d); }
    int integer(String k, int d) { Settings s = getSettings(); return s == null ? d : s.getInteger(k, d); }
    String str(String k, String d) { Settings s = getSettings(); String v = s == null ? null : s.getString(k, d); return v == null ? d : v; }
    private boolean netView() { return VIEW_NET.equals(str(VIEW, VIEW_TOT)); }

    // ── Lifecycle ─────────────────────────────────────────────────────────────────────────────────────
    // calculateValues: the full pass (a chart opened, a workspace re-opened — MotiveWave rebuilds a saved study without
    // onLoad —, the data reloaded, a setting edited: onSettingsUpdated → recalculate). The bars are read again whole.
    @Override
    protected void calculateValues(DataContext ctx)
    {
        synchronized (_calc)
        {
            ensureSource(ctx);
            boolean read = readBars(ctx, true);
            if (!read && _v.Payload != null && !settingsKey().equals(_settingsKey)) { recompute(); structures(); }
        }
        clearFigures();
        addFigure(new TerminalFigure());
    }

    // The per-bar calculation of the base class: nothing here, the whole view is computed from the 5m series.
    @Override
    protected void calculate(int index, DataContext ctx) { }

    // Live: on every update the cheap check of the 5m series; the work runs only when a 5m bar has closed.
    @Override
    public void onBarUpdate(DataContext ctx)
    {
        super.onBarUpdate(ctx);
        live(ctx);
    }

    @Override
    public void onBarClose(DataContext ctx)
    {
        super.onBarClose(ctx);
        live(ctx);
    }

    private void live(DataContext ctx)
    {
        boolean changed;
        synchronized (_calc)
        {
            ensureSource(ctx);
            changed = readBars(ctx, false);
        }
        if (changed) notifyRedraw();
    }

    @Override
    public void onSettingsUpdated(DataContext ctx)
    {
        super.onSettingsUpdated(ctx);
        if (ctx != null) recalculate(ctx);
    }

    @Override
    public void destroy()
    {
        synchronized (_calc)
        {
            cancelFetch();
            ScheduledExecutorService e = _exec;
            _exec = null;
            if (e != null) e.shutdownNow();
        }
        super.destroy();
    }

    // The 5m series' closed bars (start + 5 minutes at or before the data clock) → the calculations. Returns true when
    // something was recomputed. Without force, nothing is done until a new 5m bar has closed.
    private boolean readBars(DataContext ctx, boolean force)
    {
        DataSeries s5 = ctx.getDataSeries(FIVE);
        if (s5 == null) return false;
        int n5 = s5.size();
        if (n5 == 0) return false;
        long now = ctx.getCurrentTime();
        int k = n5 - 1;
        if (now > 0) { while (k >= 0 && s5.getStartTime(k) + 300000L > now) k--; }
        else k = n5 - 2;                                                     // no clock: the last bar is the forming one
        if (k < 0) return false;
        long last = s5.getStartTime(k);
        if (!force && last == _lastBucket && _bars5 != null) return false;

        // The chart's own step: the median gap between candle starts. Above 5 minutes a candle holds several 5m bars.
        DataSeries chart = ctx.getDataSeries();
        boolean fine = true;
        if (chart != null && chart.size() > 1)
        {
            int n = chart.size();
            List<Long> gaps = new ArrayList<>();
            for (int i = Math.max(1, n - 200); i < n; i++) gaps.add(chart.getStartTime(i) - chart.getStartTime(i - 1));
            Collections.sort(gaps);
            fine = gaps.isEmpty() || gaps.get(gaps.size() / 2) <= 300000L;
        }
        // MotiveWave hands a study only the chart's own session: on an RTH chart the 5m series has no Globex hours
        // (seen in MotiveWave's log, 7/12/2026: "barSize: 5 rth: true"), so the sessions, the AVWAP and the daily bars
        // would be built on part of the day. Same treatment as candles longer than 5 minutes, with its own notice.
        boolean rth = ctx.isRTH();
        _fine = fine && !rth;
        _barsNote = rth ? "the chart is set to RTH: switch it to the full session (ETH) for the H1 lines and the structures"
                  : fine ? "" : "the chart's candles are longer than 5 minutes: use a 1m to 5m chart for the H1 lines and the structures";

        List<Bar5> candles = new ArrayList<>(k + 1);
        for (int i = 0; i <= k; i++)
            candles.add(new Bar5(s5.getStartTime(i), s5.getOpen(i), s5.getHigh(i), s5.getLow(i), s5.getClose(i), s5.getVolume(i)));
        // Already 5m bars: To5m only puts each on its 5-minute bucket, as ATAS's candles are put.
        List<Bar5> five = TerminalView.to5m(candles);
        if (five.isEmpty()) return false;
        _lastBucket = last;
        _bars5 = TerminalView.lastDays(five, 5);
        _daily = TerminalView.dailyFrom(five);
        recompute();
        structures();
        return true;
    }

    private void structures()
    {
        List<Bar5> bars = _bars5;
        if (bars == null || bars.isEmpty()) return;
        boolean st = _fine && (bool(SHOW_BREAKOUTS, false) || bool(SHOW_FVG, false) || bool(SHOW_SESSION_AVWAP, false)
            || bool(SHOW_SESSION_BOXES, false) || bool(SHOW_PA, false));
        _v.computeStructures(bars, _daily, System.currentTimeMillis(), _fine && bool(SHOW_WORLDLINES, true), st);
    }

    // ── Loading ───────────────────────────────────────────────────────────────────────────────────────
    // The source: the override when there is one (a file path, or the JSON itself), else the TLADe API with the key.
    // Read again whenever the source settings or the instrument change.
    private void ensureSource(DataContext ctx)
    {
        Instrument instr = ctx == null ? null : ctx.getInstrument();
        String ov = str(PAYLOAD_OVERRIDE, "").trim(), key = str(API_KEY, "").trim();
        boolean auto = bool(AUTO_FETCH, true);
        String sk = ov + "|" + auto + "|" + key + "|" + instrumentId(instr);
        if (sk.equals(_sourceKey)) return;
        _sourceKey = sk;
        cancelFetch();
        if (ov.length() > 0)
        {
            try { apply(ov.startsWith("{") ? ov : new String(Files.readAllBytes(Paths.get(ov)), StandardCharsets.UTF_8)); }
            catch (Exception e) { _status = "override not read: " + e.getMessage(); }
            return;
        }
        if (!auto) { _status = "no data: set the API key, or a payload override"; return; }
        if (key.isEmpty()) { _status = "no API key (TLADe terminal > API key)"; return; }
        String ticker = tickerOf(instr);
        if (ticker == null) { _status = "TLADe levels exist for ES / MES (SPX) and NQ / MNQ (NDX)"; return; }
        _status = "loading " + ticker + "...";
        // On a daemon thread, never on MotiveWave's calc or draw thread. The first call 1.5 s after the start: on macOS
        // (Java 25) a fetch started inside MotiveWave's first render pass of a re-opened workspace was seen to hang in the
        // HTTPS layer (TLADeGexDashboard 1.3.4, 2/7/2026).
        final String t = ticker, k = key;
        _fetchTask = exec().scheduleWithFixedDelay(() -> {
            try { fetch(t, k); }
            catch (Throwable e) { _apiNote = e.getClass().getSimpleName(); notifyRedraw(); }   // a throw would end the schedule
        }, 1500L, TerminalView.FetchEverySec * 1000L, TimeUnit.MILLISECONDS);
    }

    private ScheduledExecutorService exec()
    {
        ScheduledExecutorService e = _exec;
        if (e == null)
        {
            e = Executors.newSingleThreadScheduledExecutor(r -> { Thread th = new Thread(r, "TLADe-Terminal-fetch"); th.setDaemon(true); return th; });
            _exec = e;
        }
        return e;
    }

    private void cancelFetch()
    {
        if (_fetchTask != null) { _fetchTask.cancel(false); _fetchTask = null; }
    }

    private static String instrumentId(Instrument in)
    {
        if (in == null) return "";
        try { return in.getSymbol(); } catch (Exception e) { return ""; }
    }

    /** The TLADe index of the chart's instrument: its underlying first, then its symbol (ESZ26, MNQH27, ES 12-26). */
    private static String tickerOf(Instrument in)
    {
        if (in == null) return null;
        String[] names = new String[2];
        try { names[0] = in.getUnderlying(); } catch (Exception e) { }
        try { names[1] = in.getSymbol(); } catch (Exception e) { }
        for (String s : names)
        {
            String t = TerminalView.tickerOf(rootOf(s));
            if (t != null) return t;
        }
        return null;
    }

    // As ATAS's RootOf: a futures contract is named with its month and year (ESZ6, MNQH27); the root is the letters before
    // them. Leading non-letters (@ES, /ES) are skipped.
    static String rootOf(String instrument)
    {
        String s = (instrument == null ? "" : instrument).trim().toUpperCase(java.util.Locale.ROOT);
        int a = 0;
        while (a < s.length() && !(s.charAt(a) >= 'A' && s.charAt(a) <= 'Z')) a++;
        s = s.substring(a);
        int i = 0;
        while (i < s.length() && s.charAt(i) >= 'A' && s.charAt(i) <= 'Z') i++;
        String letters = s.substring(0, i);
        boolean digitsFollow = i < s.length() && Character.isDigit(s.charAt(i));
        if (digitsFollow && letters.length() > 1 && "FGHJKMNQUVXZ".indexOf(letters.charAt(letters.length() - 1)) >= 0)
            letters = letters.substring(0, letters.length() - 1);
        return letters;
    }

    private void fetch(String ticker, String apiKey)
    {
        String[] err = new String[1];
        String json = TerminalView.fetch(ticker, apiKey, err);
        if (json != null) { synchronized (_calc) { apply(json); } notifyRedraw(); return; }
        // The last payload read stays on the chart; the error is said, not hidden.
        if (_v.Payload == null) _status = "API: " + err[0]; else _apiNote = err[0] == null ? "" : err[0];
        notifyRedraw();
    }

    void apply(String json)
    {
        synchronized (_calc)
        {
            String r = _v.apply(json);
            if ("same".equals(r)) { _apiNote = ""; _status = ""; return; }
            if (r != null) { _status = r; return; }
            _apiNote = "";
            _status = "";
            recompute();
            // A payload that arrives after the bars (the API answers later): its Expected Move draws the H1 lines now.
            List<Bar5> bars = _bars5;
            if (bars != null && !bars.isEmpty()) _v.computeStructures(bars, null, 0, _fine && bool(SHOW_WORLDLINES, true), false);
        }
    }

    private String settingsKey()
    {
        return String.join("|", str(VIEW, VIEW_TOT), String.valueOf(integer(LEVEL_COUNT, 6)), str(LEVEL_RANGE, RANGE_EM),
            String.valueOf(bool(SHOW_ZG, true)), String.valueOf(bool(SHOW_MP, true)), String.valueOf(bool(SHOW_DF, true)),
            String.valueOf(bool(SHOW_VB, true)), String.valueOf(bool(SHOW_EM, true)), String.valueOf(bool(SHOW_CW, true)),
            String.valueOf(bool(SHOW_PW, true)), String.valueOf(bool(SHOW_WORLDLINES, true)), String.valueOf(bool(SHOW_BREAKOUTS, false)),
            String.valueOf(bool(SHOW_FVG, false)), String.valueOf(bool(SHOW_SESSION_AVWAP, false)), String.valueOf(bool(SHOW_SESSION_BOXES, false)),
            String.valueOf(bool(SHOW_PA, false)));
    }

    private void recompute()
    {
        _settingsKey = settingsKey();
        String rg = str(LEVEL_RANGE, RANGE_EM);
        Double range = "Pct3".equals(rg) ? (Double) 3.0 : "Pct5".equals(rg) ? (Double) 5.0 : "Pct8".equals(rg) ? (Double) 8.0 : "Pct10".equals(rg) ? (Double) 10.0 : null;
        ViewSettings s = new ViewSettings();
        s.NetView = netView();
        s.LevelCount = integer(LEVEL_COUNT, 6);
        s.RangePct = range;
        LevelVisibility vis = new LevelVisibility();
        vis.ZeroGamma = bool(SHOW_ZG, true); vis.MaxPain = bool(SHOW_MP, true); vis.DeltaFlip = bool(SHOW_DF, true); vis.VolBands = bool(SHOW_VB, true);
        vis.Em = bool(SHOW_EM, true); vis.CallWall = bool(SHOW_CW, true); vis.PutWall = bool(SHOW_PW, true);
        s.Visibility = vis;
        // The Hold/Break's confluences read the daily breakouts and PDH/PDL/PWH/PWL, and the clock.
        _v.recompute(_bars5, s, _daily, System.currentTimeMillis());
    }

    // ── Numbers as .NET prints them ───────────────────────────────────────────────────────────────────
    /** double.ToString("0.00" / "0.0" / "0", CultureInfo.InvariantCulture): 15 significant digits, then rounded half away
     * from zero to the decimals. The canonical copy of this rule is TerminalView.format00 (private to the calc library). */
    static String fixed(double v, int decimals)
    {
        if (Double.isNaN(v)) return "NaN";
        if (Double.isInfinite(v)) return v > 0 ? "Infinity" : "-Infinity";
        boolean neg = v < 0 || (v == 0 && 1 / v < 0);
        BigDecimal b = new BigDecimal(Math.abs(v));
        if (b.signum() != 0) b = b.round(new MathContext(15, RoundingMode.HALF_UP));
        String s = b.setScale(decimals, RoundingMode.HALF_UP).toPlainString();
        return neg ? "-" + s : s;
    }

    private static String fmt(double p) { return TerminalView.fmt(p); }

    // ── Fonts: the ATAS / NinjaTrader families where the system has them (Windows), else Java's logical ones ──
    private static volatile Set<String> _families;
    private static String family(String want, String fallback)
    {
        Set<String> f = _families;
        if (f == null)
        {
            f = new HashSet<>();
            try { f.addAll(Arrays.asList(GraphicsEnvironment.getLocalGraphicsEnvironment().getAvailableFontFamilyNames())); } catch (Throwable e) { }
            _families = f;
        }
        return f.contains(want) ? want : fallback;
    }

    // ── The figure: everything is painted here, from the lists the calc library replaced last ──────────
    private final class TerminalFigure extends Figure
    {
        @Override public boolean isVisible(DrawContext ctx) { return true; }

        @Override
        public void draw(Graphics2D g0, DrawContext ctx)
        {
            Rectangle b = ctx.getBounds();
            if (b == null) return;
            Graphics2D g = (Graphics2D) g0.create();   // its own clip, stroke and hints: MotiveWave's are left untouched
            try { new Painter(g, ctx).render(b); }
            finally { g.dispose(); }
        }
    }

    /** One paint: ATAS's OnRender and its helpers, on Java2D. */
    private final class Painter
    {
        private final Graphics2D g;
        private final DrawContext dc;
        private final Map<String, Font> fonts = new HashMap<>();
        private Font font;
        private final long chartFirstMs, firstVisibleMs;

        Painter(Graphics2D g, DrawContext dc)
        {
            this.g = g; this.dc = dc;
            g.setRenderingHint(RenderingHints.KEY_ANTIALIASING, RenderingHints.VALUE_ANTIALIAS_ON);
            g.setRenderingHint(RenderingHints.KEY_TEXT_ANTIALIASING, RenderingHints.VALUE_TEXT_ANTIALIAS_ON);
            g.setRenderingHint(RenderingHints.KEY_STROKE_CONTROL, RenderingHints.VALUE_STROKE_NORMALIZE);
            long first = Long.MIN_VALUE, vis = 0;
            try
            {
                DataContext c = dc.getDataContext();
                DataSeries s = c == null ? null : c.getDataSeries();
                if (s != null && s.size() > 0) { first = s.getStartTime(0); vis = s.getVisibleStartTime() - 3600000L; }
            }
            catch (Exception e) { }
            chartFirstMs = first; firstVisibleMs = vis;
        }

        Font font(String fam, String fallback, float px, boolean bold)
        {
            String k = fam + px + bold;
            Font f = fonts.get(k);
            if (f == null) { f = new Font(family(fam, fallback), bold ? Font.BOLD : Font.PLAIN, 1).deriveFont(px); fonts.put(k, f); }
            return f;
        }
        Font mono(float px) { return font("Consolas", Font.MONOSPACED, px, true); }

        Color c(int[] rgb, double a) { return new Color(rgb[0], rgb[1], rgb[2], (int) Math.round(Math.max(0, Math.min(1, a)) * 255)); }
        int R(float v) { return Math.round(v); }

        // Dash patterns counted in line widths, as ATAS's (GDI+) and NinjaTrader's (Direct2D) pens count them.
        BasicStroke pen(float width, float[] dash)
        {
            if (dash == null) return new BasicStroke(width, BasicStroke.CAP_BUTT, BasicStroke.JOIN_MITER, 10f);
            float u = Math.max(1f, width);
            float[] d = new float[dash.length];
            for (int i = 0; i < d.length; i++) d[i] = dash[i] * u;
            return new BasicStroke(width, BasicStroke.CAP_BUTT, BasicStroke.JOIN_MITER, 10f, d, 0f);
        }

        float textW(String t, Font f)
        {
            if (t == null || t.isEmpty()) return 0;
            return (float) g.getFontMetrics(f == null ? font : f).getStringBounds(t, g).getWidth();
        }
        float textW(String t) { return textW(t, null); }

        // textBaseline 'middle', textAlign left or right
        // The publication's name under the GEX badge, wrapped on spaces to the column's width: a long session name
        // ("SPX 2026-12-07 OPENING_RANGE", or the API note after it) is not cut at the column's edge.
        void identLines(String t, float right, float maxW, float y)
        {
            java.util.List<String> lines = new java.util.ArrayList<>();
            String cur = "";
            for (String word : t.split(" ", -1))
            {
                String cand = cur.isEmpty() ? word : cur + " " + word;
                if (!cur.isEmpty() && textW(cand) > maxW) { lines.add(cur); cur = word; } else cur = cand;
            }
            lines.add(cur);
            for (int i = 0; i < lines.size(); i++) text(lines.get(i), right, y + i * 14, true, RgbSlate);
        }

        void text(String t, float x, float y, boolean right, int[] rgb, double a, Font f)
        {
            if (t == null || t.isEmpty()) return;
            Font ff = f == null ? font : f;
            FontMetrics fm = g.getFontMetrics(ff);
            float w = (float) fm.getStringBounds(t, g).getWidth();
            g.setFont(ff);
            g.setColor(c(rgb, a));
            g.drawString(t, right ? x - w : x, y + (fm.getAscent() - fm.getDescent()) / 2f);
        }
        void text(String t, float x, float y, boolean right, int[] rgb) { text(t, x, y, right, rgb, 1, null); }

        void fill(float x, float y, float w, float h, int[] rgb, double a)
        {
            if (w <= 0 || h <= 0) return;
            g.setColor(c(rgb, a));
            g.fillRect(R(x), R(y), Math.max(1, R(w)), Math.max(1, R(h)));
        }

        void stroke(float x, float y, float w, float h, int[] rgb, double a, float[] dash)
        {
            if (w <= 0 || h <= 0) return;
            g.setColor(c(rgb, a));
            g.setStroke(pen(1f, dash));
            g.drawRect(R(x), R(y), Math.max(1, R(w)), Math.max(1, R(h)));
        }

        void line(float x0, float y0, float x1, float y1, int[] rgb, double a, float width, float[] dash)
        {
            g.setColor(c(rgb, a));
            g.setStroke(pen(width, dash));
            g.draw(new Line2D.Float(R(x0), R(y0), R(x1), R(y1)));
        }

        void polyline(List<float[]> pts, int[] rgb, double a, float width, float[] dash)
        {
            if (pts.size() < 2) return;
            Path2D.Float p = new Path2D.Float();
            p.moveTo(pts.get(0)[0], pts.get(0)[1]);
            for (int i = 1; i < pts.size(); i++) p.lineTo(pts.get(i)[0], pts.get(i)[1]);
            g.setColor(c(rgb, a));
            g.setStroke(pen(width, dash));
            g.draw(p);
        }

        // No clipping on MotiveWave (seen on chart 7/12/2026): its Graphics2D (FXGraphics2D, over a JavaFX canvas) turns
        // clip()/setClip() into GraphicsContext.clip() with no save/restore, so every clip intersects the previous one and
        // nothing can widen it again: after the chart area's clip the two columns lost their texts. The columns are drawn
        // after the chart area with an opaque ground, which covers whatever the chart area draws past its edges.
        void clip(float x, float y, float w, float h) { }

        // LWChart.tsx columnBadge: a dark rounded tag in the column's top corner.
        void badge(float x0, float w, String text, int[] rgb, boolean rightSide, float y)
        {
            float pad = 5, h = 15, total = textW(text) + pad * 2;
            float x = rightSide ? x0 + w - total - 10 : x0 + 10;
            RoundRectangle2D.Float rr = new RoundRectangle2D.Float(R(x), R(y), R(total), R(h), 6, 6);
            g.setColor(c(new int[] { 15, 23, 42 }, 0.9));
            g.fill(rr);
            g.setColor(c(new int[] { 100, 116, 139 }, 0.55));
            g.setStroke(pen(1f, null));
            g.draw(rr);
            text(text, x + pad, y + h / 2 + 1, false, rgb);
        }

        float Y(double price) { return (float) dc.translateValueD(price); }

        // x of a time (Unix ms) on the chart. Left of the chart's first candle: far left, as ATAS's XAt.
        float X(long ms)
        {
            if (chartFirstMs == Long.MIN_VALUE) return Float.NaN;
            if (ms < chartFirstMs) return -100000f;
            return (float) dc.translateTimeD(ms);
        }

        // ── render: ATAS's OnRender ────────────────────────────────────────────────────────────────────
        void render(Rectangle region)
        {
            font = font("Segoe UI", Font.SANS_SERIF, 11, true);
            float panelX = region.x, panelY = region.y, panelW = region.width, H = region.height;
            try
            {
                boolean tot = !netView();
                float gexW = integer(GEX_W, 140), anaW = integer(ANA_W, 190);
                float gexX = panelX, anaX = panelX + panelW - anaW;   // GEX column on the left, Analysis on the right (LWChart.tsx:6120, :6243)
                float x0 = gexX + gexW, x1 = anaX;                     // the chart between the two columns
                float top = panelY, bottom = panelY + H;
                boolean fine = _fine;

                String status = _status;
                if (!status.isEmpty() || _v.Profile.isEmpty())
                {
                    text("TLADe v3: " + (status.isEmpty() ? "no profile" : status), panelX + 10, panelY + 14, false, RgbDown);
                    return;
                }

                clip(x0, top, x1 - x0, H);
                try
                {
                    // The Quantum field (TOT GEX view): shade and glow under the level lines, the mass labels over them.
                    if (tot) drawField(x0, x1 - x0, top, bottom, false);
                    if (fine && bool(SHOW_SESSION_BOXES, false)) drawSessionBoxes(x0, x1, top, bottom);
                    if (fine && bool(SHOW_FVG, false)) drawFvg();

                    boolean showLines = bool(SHOW_LEVEL_LINES, true);
                    List<ViewLevel> loaded = _v.Loaded;
                    // The chart's level lines across the price panel, up to the Analysis column, in their colour and style.
                    if (showLines)
                        for (ViewLevel l : loaded)
                        {
                            float y = Y(l.Price);
                            if (y < top || y > bottom) continue;
                            line(x0, y, x1, y, l.Rgb, 1, l.Width, l.Dashed ? new float[] { 4f, 4f } : null);
                        }
                    // LWChart.tsx's own price lines beside the levels: the Charm Magnet (orange, 2px, solid) and Day High / Day
                    // Low (dotted 1px, bull and bear colours). Titled on the left axis like the levels; they are not level
                    // lines, so they do not continue across the two columns.
                    List<ViewLevel> dayLines = new ArrayList<>();
                    ViewLevel cmLine = _v.CharmMagnet;
                    if (bool(SHOW_CM, true) && cmLine != null)
                    {
                        dayLines.add(cmLine);
                        float yc = Y(cmLine.Price);
                        if (yc >= top && yc <= bottom) line(x0, yc, x1, yc, cmLine.Rgb, 1, cmLine.Width, null);
                    }
                    double[] dr = _v.DayRange;
                    if (bool(SHOW_DAY, true) && dr != null)
                        for (ViewLevel l : new ViewLevel[] { level(dr[0], "Day High", RgbBull), level(dr[1], "Day Low", RgbBear) })
                        {
                            dayLines.add(l);
                            float yd = Y(l.Price);
                            if (yd >= top && yd <= bottom) line(x0, yd, x1, yd, l.Rgb, 1, 1f, new float[] { 1f, 1f });
                        }

                    if (fine && bool(SHOW_SESSION_AVWAP, false)) drawSessionAvwap(x0, x1, top, bottom);
                    if (fine && bool(SHOW_PA, false)) drawPaLevels(x0, x1, top, bottom);
                    if (fine && bool(SHOW_BREAKOUTS, false)) drawBreakouts(x0, x1, top, bottom);
                    if (fine && bool(SHOW_WORLDLINES, true)) drawWorldlines(x0, x1, top, bottom);
                    if (tot) drawField(x0, x1 - x0, top, bottom, true);

                    // The titles, as the terminal's left price axis shows them: the price on a plate of the line's colour,
                    // then the title. A plate that would overlap the one above it moves down to clear it.
                    if (showLines || !dayLines.isEmpty())
                    {
                        List<Object[]> shown = new ArrayList<>();
                        List<ViewLevel> all = new ArrayList<>(showLines ? loaded : Collections.<ViewLevel>emptyList());
                        all.addAll(dayLines);
                        for (ViewLevel l : all) { float y0 = Y(l.Price); if (y0 >= top && y0 <= bottom) shown.add(new Object[] { y0, l }); }
                        shown.sort((p1, p2) -> Float.compare((Float) p1[0], (Float) p2[0]));
                        float last = Float.NEGATIVE_INFINITY;
                        for (Object[] kv : shown)
                        {
                            ViewLevel l = (ViewLevel) kv[1];
                            float y = Math.max((Float) kv[0], last + 16);
                            last = y;
                            // Dark text on a light plate, white on a dark one (as LightweightCharts picks its label text).
                            int[] ink = (0.299 * l.Rgb[0] + 0.587 * l.Rgb[1] + 0.114 * l.Rgb[2]) > 160 ? Ink : White;
                            // The price axis label of a LightweightCharts price line: always two decimals ("Day High 7331.00").
                            String price = fixed(Math.rint(l.Price * 100) / 100, 2);
                            float pw = textW(price) + 8, tw = textW(l.Title) + 8, h = 15;
                            fill(x0 + 2, y - h / 2, pw, h, l.Rgb, 1);
                            text(price, x0 + 6, y, false, ink);
                            fill(x0 + 2 + pw + 2, y - h / 2, tw, h, l.Rgb, 1);
                            text(l.Title, x0 + 2 + pw + 6, y, false, ink);
                        }
                    }
                    String note = _barsNote;
                    if (!note.isEmpty()) text(note, x0 + 10, bottom - 12, false, RgbDaily, 0.9, null);
                }
                finally { }

                // The two columns: an opaque ground and the level lines continuing across them, thin and light (alpha .55).
                for (float[] col : new float[][] { { anaX, anaW }, { gexX, gexW } })
                {
                    fill(col[0], top, col[1], H, Ink, 1);
                    float edge = col[0] == gexX ? col[0] + col[1] - 1 : col[0];   // the border on the chart's side
                    line(edge, top, edge, bottom, new int[] { 51, 65, 85 }, 1, 1f, null);
                    for (ViewLevel l : _v.Loaded)
                    {
                        float y = Y(l.Price);
                        if (y < top || y > bottom) continue;
                        line(col[0], y, col[0] + col[1], y, l.Rgb, 0.55, l.Width, null);
                    }
                }

                clip(anaX, top, anaW, H);
                drawAnalysis(anaX, anaW, top, bottom);
                clip(gexX, top, gexW, H);
                drawGex(gexX, gexW, top, bottom, tot);
            }
            catch (Exception e)
            {
                try { text("TLADe v3: " + e.getClass().getSimpleName() + ": " + e.getMessage(), panelX + 10, panelY + 14, false, RgbDown); } catch (Exception ignore) { }
            }
        }

        ViewLevel level(double price, String title, int[] rgb)
        {
            ViewLevel l = new ViewLevel(); l.Price = price; l.Title = title; l.Rgb = rgb; l.Width = 1;
            return l;
        }

        // LWChart.tsx worldline effect: colour bull/bear, alpha by intensity (STRONG .95, REGULAR .75, WEAK .5; dead .55),
        // width by intensity (3/2/1), dashed when dead. A live line: the dotted ray to "H1 <value> check point" at the chart's
        // right edge and the dot on its last point. Its holds: ▲ 4 ticks under the low (long), ▼ over the high (short).
        void drawWorldlines(float x0, float x1, float top, float bottom)
        {
            List<Worldline> list = _v.Wl;
            if (list == null || list.isEmpty()) return;
            long firstVisible = firstVisibleMs;
            double tick = 0.25;
            try { Instrument in = dc.getDataContext().getInstrument(); if (in != null && in.getTickSize() > 0) tick = in.getTickSize(); } catch (Exception e) { }
            Font lab = mono(10);
            Font mark = font("Segoe UI Symbol", Font.DIALOG, 10, false);
            for (Worldline w : list)
            {
                int[] rgb = w.Bull ? RgbBull : RgbBear;
                double alpha = !w.Alive ? 0.55 : "STRONG".equals(w.Intensity) ? 0.95 : "REGULAR".equals(w.Intensity) ? 0.75 : 0.50;
                float width = "STRONG".equals(w.Intensity) ? 3 : "REGULAR".equals(w.Intensity) ? 2 : 1;
                List<float[]> pts = new ArrayList<>();
                for (int k = 0; k < w.Series.size(); k++)
                {
                    WlPoint p = w.Series.get(k);
                    if (p.Ts < firstVisible && !(k + 1 < w.Series.size() && w.Series.get(k + 1).Ts >= firstVisible)) continue;
                    pts.add(new float[] { X(p.Ts), Y(p.Value) });
                }
                // LightweightCharts LineStyle.Dashed: dashes of twice the width (counted in widths).
                polyline(pts, rgb, alpha, width, w.Alive ? null : new float[] { 2f, 2f });
                if (!w.Alive || w.Series.isEmpty()) continue;

                WlPoint last = w.Series.get(w.Series.size() - 1);
                float ax = X(last.Ts), ay = Y(last.Value);
                if (ay >= top && ay <= bottom)
                {
                    if (ax >= x0 && ax <= x1)
                    {
                        g.setColor(c(rgb, 0.25)); g.fill(new Ellipse2D.Float(ax - 6, ay - 6, 12, 12));
                        g.setColor(c(rgb, 1)); g.fill(new Ellipse2D.Float(ax - 3, ay - 3, 6, 6));
                    }
                    edgeLabel("H1 " + fixed(last.Value, 2) + " check point", ax, ay, rgb, x0, x1, lab);
                }
                for (WlHold h : w.Holds)
                {
                    float hx = X(h.Ts);
                    if (hx < x0 || hx > x1) continue;
                    float hy = w.Bull ? Y(h.Low - 4 * tick) : Y(h.High + 4 * tick);
                    String m = w.Bull ? "▲" : "▼";
                    text(m, hx - textW(m, mark) / 2, hy, false, w.Bull ? RgbUp : RgbDown, 1, mark);
                }
            }
        }

        // AvwapLabelPrimitive: from the last point a dotted ray (2,3) at alpha .7 to the label at the chart's right edge;
        // with no room, the label right after the point, kept inside the chart.
        void edgeLabel(String text, float ax, float ay, int[] rgb, float x0, float x1, Font f)
        {
            float lw = textW(text, f), pad = 6, lineEnd = x1 - lw - pad * 2;
            float from = Math.max(ax, x0);
            if (lineEnd > from)
            {
                line(from, ay, lineEnd, ay, rgb, 0.7, 1f, new float[] { 2f, 3f });
                text(text, lineEnd + pad, ay, false, rgb, 1, f);
            }
            else
                text(text, Math.max(x0, Math.min(from + pad, x1 - lw - pad)), ay, false, rgb, 1, f);
        }

        // LWChart.tsx session AVWAP: four lines of width 2 — Asia #FF9800, EU #26A69A, US and US PD #2962FF — and their labels.
        void drawSessionAvwap(float x0, float x1, float top, float bottom)
        {
            SessionAvwap av = _v.Av;
            if (av == null) return;
            long firstVisible = firstVisibleMs;
            Font lab = mono(10);
            Object[][] curves = { { av.Asia, RgbAsia, "Asia" }, { av.Eu, RgbEu, "EU" }, { av.Us, RgbUs, "US" }, { av.Prev, RgbUs, "US PD" } };
            for (Object[] cur : curves)
            {
                @SuppressWarnings("unchecked") List<AvwapPoint> s = (List<AvwapPoint>) cur[0];
                int[] rgb = (int[]) cur[1];
                if (s == null || s.isEmpty()) continue;
                List<float[]> pts = new ArrayList<>();
                for (int k = 0; k < s.size(); k++)
                {
                    long ms = s.get(k).T * 1000L;
                    if (ms < firstVisible && !(k + 1 < s.size() && s.get(k + 1).T * 1000L >= firstVisible)) continue;
                    pts.add(new float[] { X(ms), Y(s.get(k).V) });
                }
                polyline(pts, rgb, 1, 2, null);
                AvwapPoint last = s.get(s.size() - 1);
                float ay = Y(last.V);
                if (ay >= top && ay <= bottom)
                    edgeLabel(cur[2] + " " + fixed(last.V, 2), X(last.T * 1000L), ay, rgb, x0, x1, lab);
            }
        }

        // LWChart.tsx breakout rays: from the bar that made the level to the label at the right edge, "▲ BO L H1 +FVG 7339.25".
        void drawBreakouts(float x0, float x1, float top, float bottom)
        {
            List<Breakout> list = _v.Bo;
            if (list == null || list.isEmpty()) return;
            Font lab = mono(10);
            for (Breakout bo : list)
            {
                float y = Y(bo.Price);
                if (y < top || y > bottom) continue;
                float ax = Math.max(x0, X(bo.Time));
                if (ax >= x1 - 4) continue;
                String tri = String.valueOf(bo.Bull ? '▲' : '▼').repeat("D".equals(bo.Tf) ? 3 : "H4".equals(bo.Tf) ? 2 : 1);
                String text = tri + " BO " + (bo.Bull ? "L" : "S") + " " + bo.Tf + (bo.HasFvg ? " +FVG" : "") + " " + fixed(bo.Price, 2);
                levelRay(text, ax, y, bo.Bull ? RgbBoBull : RgbBoBear, x1, lab);
            }
        }

        // LevelRayPrimitive: solid ray, width 1, alpha .9, the label on a dark plate in the line's colour. No room: nothing.
        void levelRay(String text, float ax, float y, int[] rgb, float x1, Font lab)
        {
            float lw = textW(text, lab), pad = 6, lineEnd = x1 - lw - pad * 2;
            if (lineEnd <= ax) return;
            line(ax, y, lineEnd, y, rgb, 0.9, 1f, null);
            fill(lineEnd + pad / 2, y - 8, lw + pad, 16, new int[] { 13, 17, 23 }, 0.85);
            text(text, lineEnd + pad, y, false, rgb, 1, lab);
        }

        // LWChart.tsx PA rays: "PDH 7400.25" in #9ca3af, from the previous day's (week's) bar.
        void drawPaLevels(float x0, float x1, float top, float bottom)
        {
            List<PaLevel> list = _v.Pa;
            if (list == null || list.isEmpty()) return;
            Font lab = mono(10);
            for (PaLevel l : list)
            {
                if (l.AnchorSec == null || l.AnchorSec <= 0) continue;
                float y = Y(l.Price);
                if (y < top || y > bottom) continue;
                float ax = Math.max(x0, X(l.AnchorSec * 1000L));
                if (ax >= x1 - 4) continue;
                levelRay(l.Label + " " + fixed(l.Price, 2), ax, y, RgbPa, x1, lab);
            }
        }

        // LWChart.tsx SessionBoxPrimitive: fill .10, dashed border (3,3) .6, the session's name at the top right, alpha .8.
        void drawSessionBoxes(float x0, float x1, float top, float bottom)
        {
            List<SessionBox> list = _v.Boxes;
            if (list == null || list.isEmpty()) return;
            long firstVisible = firstVisibleMs;
            Font lab = mono(9);
            for (SessionBox b : list)
            {
                if (b.End < firstVisible) continue;
                int[] rgb = "Asia".equals(b.Session) ? RgbAsia : "PreEU".equals(b.Session) ? RgbPreEu : "EU".equals(b.Session) ? RgbEu : "Pre".equals(b.Session) ? RgbPre : RgbUs;
                float l = X(b.Start), r = X(b.End), ya = Y(b.High), yb = Y(b.Low);
                float left = Math.min(l, r), right = Math.max(l, r), t = Math.min(ya, yb), bt = Math.max(ya, yb);
                fill(left, t, right - left, bt - t, rgb, 0.10);
                stroke(left, t, right - left, bt - t, rgb, 0.6, new float[] { 3f, 3f });
                text(b.Session, right - 4, t + 11, true, rgb, 0.8, lab);
            }
        }

        // LWChart.tsx FVGBoxPrimitive: from the pattern's first bar to the last bar, fill .22 and dotted border .55 (mitigated .08 / .25).
        void drawFvg()
        {
            List<Breakout> list = _v.Bo;
            if (list == null || list.isEmpty()) return;
            Font lab = mono(8);
            for (Breakout bo : list)
            {
                if (!bo.HasFvg || bo.FvgTop == null || bo.FvgBottom == null || bo.FvgTime == null) continue;
                float l = X(bo.FvgTime), r = X(_v.LastBarMs);
                float ya = Y(bo.FvgTop), yb = Y(bo.FvgBottom);
                float left = Math.min(l, r), right = Math.max(l, r), t = Math.min(ya, yb), bt = Math.max(ya, yb);
                int[] rgb = bo.Bull ? RgbBoBull : RgbBoBear;
                fill(left, t, right - left, bt - t, rgb, bo.FvgMitigated ? 0.08 : 0.22);
                stroke(left, t, right - left, bt - t, rgb, bo.FvgMitigated ? 0.25 : 0.55, new float[] { 2f, 3f });
                text("FVG " + bo.Tf + (bo.FvgMitigated ? "·m" : ""), right - 3, t + 9, true, rgb, bo.FvgMitigated ? 0.4 : 0.75, lab);
            }
        }

        // LWChart.tsx QuantumRadarPrimitive: in the left 48% of the chart, per node a bar as wide as its mass, shaded from its
        // strike to its Lagrange points, a glow on the strike, and "<mass> wall|magnet" on a dark plate. Two passes.
        void drawField(float fx, float W, float top, float bottom, boolean labels)
        {
            List<ViewNode> nodes = _v.Nodes;
            if (nodes.isEmpty()) return;
            float fieldW = W * 0.48f;
            double maxMass = 0;
            for (ViewNode n : nodes) if (n.Mass > maxMass) maxMass = n.Mass;
            if (maxMass <= 0) return;
            if (!labels)
            {
                Font hdr = mono(9);
                text("Ψ QUANT", fx + fieldW * 0.45f - textW("Ψ QUANT", hdr) / 2, top + 14, false, new int[] { 251, 191, 36 }, 0.18, hdr);
                line(fx + fieldW, top, fx + fieldW, bottom, White, 0.06, 1f, new float[] { 3f, 6f });
            }
            for (ViewNode n : nodes)
            {
                float yCtr = Y(n.Price);
                if (yCtr < top - 40 || yCtr > bottom + 40) continue;
                int[] rgb = n.Wall ? RgbBear : RgbBull;
                double massRatio = n.Mass / maxMass;
                float barW = (float) Math.max(12, massRatio * fieldW * 0.40), barX = fx + fieldW * 0.5f - barW / 2;
                if (!labels)
                {
                    if (n.LagUp != null && n.LagDown != null)
                    {
                        // The terminal's five stops (0, peak .3, peak, peak .3, 0): four linear pieces, each its own gradient.
                        float yUp = Y(n.LagUp), yDown = Y(n.LagDown);
                        float yA = Math.min(yUp, yDown), bandH = Math.max(2, Math.abs(yDown - yUp));
                        double at = Math.min(1, Math.max(0, (yCtr - yA) / bandH)), peakA = 0.45;
                        double[] pos = { 0, at / 2, at, at + (1 - at) / 2, 1 }, alp = { 0, peakA * 0.3, peakA, peakA * 0.3, 0 };
                        for (int i = 0; i < 4; i++)
                        {
                            float y0 = yA + (float) (pos[i] * bandH), y1 = yA + (float) (pos[i + 1] * bandH);
                            if (y1 - y0 < 0.01f) continue;
                            g.setPaint(new GradientPaint(0, y0, c(rgb, alp[i]), 0, y1, c(rgb, alp[i + 1])));
                            g.fill(new Rectangle2D.Float(barX, y0, barW, y1 - y0));
                        }
                    }
                    // The radial glow: glowA at the centre, .45 of it at 45%, 0 at the edge (NinjaTrader's RadialGradientBrush).
                    double glowA = Math.min(0.95, 0.40 + massRatio * 0.55 + 0.2);
                    float ry = (float) Math.max(3, 3 + massRatio * 3), rx = Math.max(ry, barW * 0.6f), cx = fx + fieldW * 0.5f;
                    AffineTransform at = new AffineTransform();
                    at.translate(cx, yCtr);
                    at.scale(rx, ry);
                    g.setPaint(new RadialGradientPaint(new Point2D.Float(0, 0), 1f, new Point2D.Float(0, 0), new float[] { 0f, 0.45f, 1f },
                        new Color[] { c(rgb, glowA), c(rgb, glowA * 0.45), c(rgb, 0) },
                        MultipleGradientPaint.CycleMethod.NO_CYCLE, MultipleGradientPaint.ColorSpaceType.SRGB, at));
                    g.fill(new Ellipse2D.Float(cx - rx, yCtr - ry, 2 * rx, 2 * ry));
                }
                else
                {
                    String mass = n.Mass >= 1e6 ? fixed(n.Mass / 1e6, 1) + "M" : n.Mass >= 1e3 ? fixed(n.Mass / 1e3, 0) + "K" : fixed(n.Mass, 0);
                    String role = n.Wall ? "wall" : "magnet";
                    float massPx = (float) Math.rint(10 + massRatio * 6), x = barX + barW + 5;
                    Font fm = mono(massPx), fr = mono(10);
                    float mw = textW(mass, fm), rw = textW(role, fr), plateH = Math.max(16, massPx + 5);
                    fill(x - 3, yCtr - plateH / 2, mw + rw + 11, plateH, Ink, 0.82);
                    text(mass, x, yCtr + 0.5f, false, White, 1, fm);
                    text(role, x + mw + 5, yCtr + 0.5f, false, rgb, 1, fr);
                }
            }
        }

        // LWChart.tsx cpBars / netBars with fromLeft = true: the main column, left of the chart, bars from its left edge.
        // Active bars = the chart's loaded walls; the others slate at 40%.
        void drawGex(float x0, float w, float top, float bottom, boolean tot)
        {
            List<ViewStrike> profile = _v.Profile;
            Set<Double> activeSet = _v.Active;
            List<ViewStrike> shown = new ArrayList<>();
            for (ViewStrike d : profile) { float y = Y(d.Price); if (y >= top - 20 && y <= bottom + 20) shown.add(d); }
            float bh = shown.size() > 50 ? 4 : shown.size() > 25 ? 7 : 11;
            double max = 0;
            if (tot)
            {
                for (ViewStrike d : profile) max = Math.max(max, Math.max(Math.abs(d.Call), Math.abs(d.Put)));
                if (max <= 0) return;
                float half = Math.max(2, bh / 2);
                for (ViewStrike d : shown)
                {
                    float y = Y(d.Price);
                    boolean active = activeSet.contains(Math.rint(d.Price * 100) / 100);
                    gexBar(d.Call, y - half, RgbBear, active, max, x0, w, half);
                    gexBar(d.Put, y, RgbBull, active, max, x0, w, half);
                }
                badge(x0, w, "TOT GEX (C/P)", RgbBadgeText, true, top + BadgeTop);
                identLines(identText(), x0 + w - 10, w - 14, top + BadgeTop + 26);
            }
            else
            {
                for (ViewStrike d : profile) max = Math.max(max, Math.abs(d.Call + d.Put));
                if (max <= 0) return;
                for (ViewStrike d : shown)
                {
                    double net = d.Call + d.Put;
                    if (net == 0) continue;
                    float y = Y(d.Price);
                    double share = Math.abs(net) / max; float barW = (float) Math.max(2, share * (w - 2));
                    boolean active = activeSet.contains(Math.rint(d.Price * 100) / 100);
                    int[] rgb = active ? (net > 0 ? RgbBear : RgbBull) : RgbSlate;
                    double aMul = active ? 1 : 0.4;
                    fill(x0, y - bh / 2, barW, bh, rgb, (0.4 + share * 0.45) * aMul);
                    stroke(x0, y - bh / 2, barW, bh, rgb, 0.8 * aMul, null);
                }
                badge(x0, w, "NET GEX", RgbBadgeText, true, top + BadgeTop);
                identLines(identText(), x0 + w - 10, w - 14, top + BadgeTop + 26);
            }
        }

        void gexBar(double v, float t, int[] colour, boolean active, double max, float x0, float w, float half)
        {
            if (v == 0) return;
            double aMul = active ? 1 : 0.4;
            double share = Math.abs(v) / max; float barW = (float) Math.max(2, share * (w - 2));
            int[] rgb = active ? colour : RgbSlate;
            fill(x0, t, barW, half, rgb, (0.4 + share * 0.45) * aMul);
            stroke(x0, t, barW, half, rgb, 0.8 * aMul, null);
        }

        // LWChart.tsx drawAnalysisColumn.
        void drawAnalysis(float x0, float w, float top0, float bottom0)
        {
            float H = bottom0 - top0;
            float[] dash = { 4f, 3f }, dots = { 1.5f, 3f };
            for (ViewItem it : _v.Items)
            {
                float ya = Y(it.Hi) - top0, yb = Y(it.Lo) - top0;   // column-relative, as the terminal's canvas
                float top = Math.min(ya, yb), h = Math.max(2, Math.abs(yb - ya));
                if (top > H || top + h < 0) continue;
                String kind = it.Kind;
                boolean range = "range".equals(kind) || "daily".equals(kind) || "pinch".equals(kind);
                int[] rgb = "range".equals(kind) ? RgbRange : "daily".equals(kind) ? RgbDaily : "pinch".equals(kind) ? RgbPinch
                    : "reclaim".equals(kind) || "sector".equals(kind) ? RgbDaily : "down".equals(kind) ? RgbDown : RgbUp;
                float x = x0 + (range ? 3 + ("pinch".equals(kind) ? 0 : "range".equals(kind) ? 1 : 2) * (RangeLine + 3) : StagesX);
                float bw = range ? RangeLine : Math.max(8, w - StagesX - 2);
                Integer b = it.BreakPct;
                int step = b == null ? 1 : b < 45 ? 0 : b < 50 ? 1 : b < 55 ? 2 : 3;
                boolean amber = "sector".equals(kind) || "reclaim".equals(kind);
                double stageFill = (amber ? new double[] { 0.05, 0.08, 0.11, 0.14 } : new double[] { 0.18, 0.27, 0.36, 0.45 })[step];
                fill(x, top0 + top, bw, h, rgb, range ? 0.9 : stageFill);
                if (range) continue;
                stroke(x, top0 + top, bw - 1, h - 1, rgb, amber ? 0.55 : 0.8, dash);

                float room = bw - 8;
                boolean up = "sector".equals(kind) ? !"down".equals(it.Side) : !"down".equals(kind);
                float bottom = top + h, right = x + bw - 4;
                String targetNum = fmt(up ? it.To : it.From), targetTxt = "Target " + targetNum;
                String brkBare = "If Break " + (up ? "↑" : "↓"), brk = it.BreakPct != null ? brkBare + "  B " + it.BreakPct + "%" : brkBare;
                float seenTop = Math.max(top, top < 20 ? 20 : 0), seenBot = Math.min(bottom, H), seen = seenBot - seenTop;
                float leaveY = up ? seenBot - 6.5f : seenTop + 7.5f;
                float targetY = up ? seenTop + 7.5f : seenBot - 6.5f;
                if ("mid".equals(it.Side))
                {
                    if (seen >= 26)
                    {
                        row(x, right, room, top0, seenTop + 7.5f, new String[] { fmt(it.To) }, holdAt(it.BreakPct, "↓", _v.isLevel(it.To)));
                        row(x, right, room, top0, seenBot - 6.5f, new String[] { fmt(it.From) }, holdAt(it.BreakPctLo, "↑", _v.isLevel(it.From)));
                    }
                    else if (seen >= 11) text(fmt(it.From) + "  –  " + fmt(it.To), x + 4, top0 + (seenTop + seenBot) / 2 + 0.5f, false, White);
                }
                else if (seen >= 26)
                {
                    boolean arrowed = Math.abs(targetY - leaveY) >= 24;
                    if (arrowed)
                    {
                        String plain = it.BreakPct != null ? "If Break  B " + it.BreakPct + "%" : "If Break";
                        row(x, right, room, top0, leaveY, new String[] { plain, "If Break" }, new String[] { "" });
                        float ax = (float) Math.rint(x + 4 + textW("If Break") / 2), dir = up ? -1 : 1, y0 = leaveY + dir * 8, y1 = targetY - dir * 8;
                        line(ax, top0 + y0, ax, top0 + y1 - dir * 4, White, 0.85, 1f, dots);
                        Path2D.Float tri = new Path2D.Float();
                        tri.moveTo(R(ax), R(top0 + y1));
                        tri.lineTo(R(ax - 3.5f), R(top0 + y1 - dir * 5));
                        tri.lineTo(R(ax + 3.5f), R(top0 + y1 - dir * 5));
                        tri.closePath();
                        g.setColor(c(White, 0.85));
                        g.fill(tri);
                    }
                    else row(x, right, room, top0, leaveY, new String[] { brk, brkBare }, new String[] { "" });
                    row(x, right, room, top0, targetY, new String[] { targetTxt, targetNum }, holdAt(it.BreakPctFar, up ? "↓" : "↑", _v.isLevel(up ? it.To : it.From)));
                }
                else if (seen >= 11)
                {
                    String one = brk + "  →  " + targetNum, bare = brkBare + "  →  " + targetNum;
                    text(textW(one) <= room ? one : textW(bare) <= room ? bare : targetNum, x + 4, top0 + (seenTop + seenBot) / 2 + 0.5f, false, White);
                }
            }
            badge(x0, w, "ANALYSIS", RgbBadgeText, false, top0 + 4);
        }

        String[] holdAt(Integer pct, String arrow, boolean level)
        {
            if (!level) return new String[] { "" };
            return pct != null ? new String[] { "If Hold " + arrow + "  H " + (100 - pct) + "%", "If Hold " + arrow, "" } : new String[] { "If Hold " + arrow, "" };
        }

        // The first (left, right) pair that fits the box, the rights tried in order; none fits: the last right alone.
        void row(float x, float right, float room, float top0, float yy, String[] left, String[] rights)
        {
            for (String r : rights)
                for (String l : left)
                {
                    if (textW(l) + textW(r) + (!l.isEmpty() && !r.isEmpty() ? 8 : 0) > room) continue;
                    text(l, x + 4, top0 + yy, false, White);
                    text(r, right, top0 + yy, true, White);
                    return;
                }
            text(rights[rights.length - 1], right, top0 + yy, true, White);
        }
    }
}
