// TLADe Terminal 1.0.0 — ATAS — reads payload v3 (docs/PAYLOAD_V3_SPEC.md), 4 December 2026; released with NinjaTrader's.
//
// The ATAS twin of tools/indicatorV3/nt8/TLADeTerminalNT.cs: the same view, the same settings, the same calculations.
// Everything between the payload and the picture is the shared .NET half (tools/indicatorV3/calc: TLADeView.cs,
// TLADeLevels.cs, TLADeStructure.cs, TLADeWorldlines.cs, TLADeHoldBreak.cs), checked against the terminal's golden cases; this file only
// reads ATAS's candles, runs the timer and paints with ATAS's RenderContext.
//
// What differs from NinjaTrader, because ATAS has no secondary series:
//   - the 5m bars are the chart's own candles bucketed to 5 minutes (TerminalView.To5m): exact on a 1m to 5m time chart,
//     approximate on tick, range or volume bars, wrong above 5m (the status says so and the 5m drawings stay off);
//   - the daily bars are the same candles grouped by futures day (TerminalView.DailyFrom), so the daily breakout and
//     PWH/PWL see only the days the chart has loaded (NinjaTrader reads a year of daily bars, as the terminal);
//   - ATAS paints with integer coordinates and two-stop gradients: the Quantum shade is drawn as its four linear pieces
//     (exact), the glow as rings (an approximation of the radial gradient).
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.IO;
using System.Linq;
using ATAS.Indicators;
using OFT.Rendering.Context;
using OFT.Rendering.Settings;
using OFT.Rendering.Tools;
using TLADe.Calc;
using DColor = System.Drawing.Color;
using DRect = System.Drawing.Rectangle;
using DPoint = System.Drawing.Point;
using DashStyle = System.Drawing.Drawing2D.DashStyle;
using FontStyle = System.Drawing.FontStyle;
using GraphicsUnit = System.Drawing.GraphicsUnit;

namespace ATAS.Indicators.Technical
{
    /// <summary>The terminal's two tabs: TOT GEX (call / put bars) and NET GEX.</summary>
    public enum TLADeAtasView { TotalGex, NetGex }
    /// <summary>The terminal's level range: the expected-move arena, or plus and minus a percent of the snapshot's spot.</summary>
    public enum TLADeAtasRange { ExpectedMove, Pct3, Pct5, Pct8, Pct10 }

    [DisplayName("TLADe Terminal")]
    [Description("TLADe Terminal 1.0.0 — the TLADe terminal on your chart: GEX column TOT/NET, GEX levels, Analysis column with Hold/Break, H1 lines.")]
    public class TLADeTerminalATAS : Indicator
    {
        // ── The terminal's constants (LWChart.tsx) ─────────────────────────────────────────────────────────
        private const float RangeLine = 4f, StagesX = 27f;                 // ANALYSIS_RANGE_LINE, ANALYSIS_STAGES_X
        private static readonly int[] RgbBull = { 34, 211, 238 };         // GexProfilePrimitive._bullColor
        private static readonly int[] RgbBear = { 244, 114, 182 };        // GexProfilePrimitive._bearColor
        private static readonly int[] RgbSlate = { 148, 163, 184 };       // inactive strikes
        private static readonly int[] RgbRange = { 255, 255, 255 };       // FIELD_RGB
        private static readonly int[] RgbDaily = { 245, 158, 11 };
        private static readonly int[] RgbPinch = { 148, 163, 184 };
        private static readonly int[] RgbUp = { 34, 197, 94 };
        private static readonly int[] RgbDown = { 239, 68, 68 };
        private static readonly int[] RgbBadgeText = { 203, 213, 225 };
        private static readonly int[] RgbPreEu = { 251, 191, 36 }, RgbPre = { 168, 85, 247 }, RgbPa = { 156, 163, 175 };   // #fbbf24 #a855f7 #9ca3af
        private static readonly int[] RgbBoBull = { 34, 197, 94 }, RgbBoBear = { 239, 68, 68 };                 // #22c55e / #ef4444
        private static readonly int[] RgbAsia = { 255, 152, 0 }, RgbEu = { 38, 166, 154 }, RgbUs = { 41, 98, 255 }; // #FF9800 #26A69A #2962FF
        private static readonly int[] Ink = { 10, 14, 23 }, White = { 255, 255, 255 };
        private const float BadgeTop = 4;

        // The payload and everything computed from it: the shared half (TLADeView.cs). OnRender reads the lists it finds.
        private readonly TerminalView _v = new TerminalView();
        private volatile List<Bar5> _bars5;
        private volatile List<Bar5> _daily;
        private volatile string _status = "";
        private volatile string _apiNote = "";
        private volatile string _barsNote = "";
        private System.Threading.Timer _fetchTimer;
        private string _sourceKey = "", _settingsKey = "";
        private long _lastBucket = long.MinValue;
        private int _lastCount = -1;
        // The chart's candles, start times in Unix ms (UTC): the x of a time is the candle that holds it.
        private volatile long[] _candleMs = new long[0];
        private bool _fine = true;                                     // the chart's candles are 5 minutes or shorter

        private string IdentText { get { return _apiNote == "" ? _v.Ident : _v.Ident + " | API: " + _apiNote; } }

        public TLADeTerminalATAS() : base(true)
        {
            DenyToChangePanel = true;
            EnableCustomDrawing = true;
            SubscribeToDrawingEvents(DrawingLayouts.Final);
            Panel = IndicatorDataProvider.CandlesPanel;
            DataSeries[0].IsHidden = true;
        }

        // ── Properties: the same as the NinjaTrader indicator ──────────────────────────────────────────────
        [Display(Name = "Auto-fetch from TLADe API", GroupName = "TLADe connection", Order = 1)]
        public bool AutoFetch { get; set; } = true;

        [Display(Name = "API key (from TLADe Terminal)", GroupName = "TLADe connection", Order = 2)]
        public string ApiKey { get; set; } = "";

        [Display(Name = "Payload override", Description = "A v3 payload file, or the JSON itself. When set, it is used instead of the API.", GroupName = "TLADe connection", Order = 3)]
        public string PayloadOverride { get; set; } = "";

        [Display(Name = "View", Description = "TOT GEX (call / put) or NET GEX, as the terminal's two tabs", GroupName = "TLADe view", Order = 2)]
        public TLADeAtasView View { get; set; } = TLADeAtasView.TotalGex;

        [Range(60, 600)]
        [Display(Name = "GEX column width", GroupName = "TLADe view", Order = 3)]
        public int GexColumnWidth { get; set; } = 140;

        [Range(100, 600)]
        [Display(Name = "Analysis column width", GroupName = "TLADe view", Order = 4)]
        public int AnalysisColumnWidth { get; set; } = 190;

        [Display(Name = "Level lines", GroupName = "TLADe view", Order = 5)]
        public bool ShowLevelLines { get; set; } = true;

        [Display(Name = "H1 displacement lines", Description = "The terminal's H1 AVWAP displacement lines (worldlines), computed on 5m bars", GroupName = "TLADe view", Order = 6)]
        public bool ShowWorldlines { get; set; } = true;

        // Off by default: the GEX view and the H1 lines are the indicator; the rest is the trader's choice (Stefano, 4/12/2026).
        [Display(Name = "Breakouts", Description = "The terminal's breakouts H1/H4/D, the last long and short per timeframe", GroupName = "TLADe view", Order = 7)]
        public bool ShowBreakouts { get; set; }

        [Display(Name = "FVG boxes", Description = "The fair value gaps of those breakouts", GroupName = "TLADe view", Order = 8)]
        public bool ShowFvg { get; set; }

        [Display(Name = "Session AVWAP", Description = "Asia, EU, US and the previous day's US, on 5m bars", GroupName = "TLADe view", Order = 9)]
        public bool ShowSessionAvwap { get; set; }

        [Display(Name = "Session boxes", Description = "Asia, PreEU, EU, Pre and US ranges of each futures day, on 5m bars", GroupName = "TLADe view", Order = 10)]
        public bool ShowSessionBoxes { get; set; }

        [Display(Name = "PDH / PDL / PWH / PWL", Description = "Previous day's and previous week's high and low", GroupName = "TLADe view", Order = 11)]
        public bool ShowPaLevels { get; set; }

        // The terminal chart's own level settings (ChartSection: Levels, range, the legend's switches).
        [Range(2, 30)]
        [Display(Name = "Levels", Description = "How many GEX levels the chart loads: 2, 4, 6, 10, 16, 20 or 30 (half above the snapshot's price, half below)", GroupName = "TLADe levels", Order = 1)]
        public int LevelCount { get; set; } = 6;

        [Display(Name = "Range", Description = "Where the levels are taken from: the expected-move arena, or plus and minus a percent of the snapshot's price", GroupName = "TLADe levels", Order = 2)]
        public TLADeAtasRange LevelRange { get; set; } = TLADeAtasRange.ExpectedMove;

        [Display(Name = "Zero Gamma", GroupName = "TLADe levels", Order = 3)] public bool ShowZeroGamma { get; set; } = true;
        [Display(Name = "Max Pain", GroupName = "TLADe levels", Order = 4)] public bool ShowMaxPain { get; set; } = true;
        [Display(Name = "Delta Flip", GroupName = "TLADe levels", Order = 5)] public bool ShowDeltaFlip { get; set; } = true;
        [Display(Name = "Vol Bands", GroupName = "TLADe levels", Order = 6)] public bool ShowVolBands { get; set; } = true;
        [Display(Name = "Expected Move", GroupName = "TLADe levels", Order = 7)] public bool ShowEm { get; set; } = true;
        [Display(Name = "Call Walls", GroupName = "TLADe levels", Order = 8)] public bool ShowCallWalls { get; set; } = true;
        [Display(Name = "Put Walls", GroupName = "TLADe levels", Order = 9)] public bool ShowPutWalls { get; set; } = true;
        // ChartSection's legend: Charm Magnet and Day High / Low, on by default (Day High / Low: Stefano, 18/11/2026).
        [Display(Name = "Charm Magnet", Description = "The snapshot's charm magnet line (CM), as the terminal's legend switch", GroupName = "TLADe levels", Order = 10)] public bool ShowCharmMagnet { get; set; } = true;
        [Display(Name = "Day High / Low", Description = "The futures day's high and low so far, as the terminal's legend switch", GroupName = "TLADe levels", Order = 11)] public bool ShowDayRange { get; set; } = true;

        // ── Lifecycle ─────────────────────────────────────────────────────────────────────────────────────
        protected override void OnDispose()
        {
            if (_fetchTimer != null) { _fetchTimer.Dispose(); _fetchTimer = null; }
            base.OnDispose();
        }

        protected override void OnCalculate(int bar, decimal value)
        {
            // ATAS calls this for every loaded candle, then on every tick of the last one: the work runs on the last
            // candle only, and only when a candle has closed (a new one has opened) or the settings moved.
            if (bar != CurrentBar - 1) return;
            EnsureSource();
            if (CurrentBar == _lastCount) return;
            _lastCount = CurrentBar;
            ReadBars();
        }

        // The chart's closed candles → 5m bars (the last bucket only when the candle after it has opened) → the calculations.
        private void ReadBars()
        {
            int n = CurrentBar;                 // candles 0..n-1, the last one still forming
            if (n < 2) return;
            var candles = new List<Bar5>(n);
            var ms = new long[n];
            for (int i = 0; i < n; i++)
            {
                var c = GetCandle(i);
                long t = UnixMs(c.Time);
                ms[i] = t;
                if (i < n - 1) candles.Add(new Bar5(t, (double)c.Open, (double)c.High, (double)c.Low, (double)c.Close, (double)c.Volume));
            }
            _candleMs = ms;
            // The chart's own step: the median gap between candle starts. Above 5 minutes a candle holds several 5m bars.
            var gaps = new List<long>();
            for (int i = Math.Max(1, n - 200); i < n; i++) gaps.Add(ms[i] - ms[i - 1]);
            gaps.Sort();
            _fine = gaps.Count == 0 || gaps[gaps.Count / 2] <= 300000L;
            _barsNote = _fine ? "" : "the chart's candles are longer than 5 minutes: use a 1m to 5m chart for the H1 lines and the structures";

            var five = TerminalView.To5m(candles);
            // The last 5m bucket is closed when the forming candle opened at or after its end.
            if (five.Count > 0 && five[five.Count - 1].T + 300000L > ms[n - 1]) five.RemoveAt(five.Count - 1);
            if (five.Count == 0) return;
            long last = five[five.Count - 1].T;
            if (last == _lastBucket && _bars5 != null) return;
            _lastBucket = last;
            var bars = TerminalView.LastDays(five, 5);
            _bars5 = bars;
            _daily = TerminalView.DailyFrom(five);
            Recompute();
            Structures();
            RedrawChart();
        }

        private void Structures()
        {
            var bars = _bars5;
            if (bars == null || bars.Count == 0) return;
            bool st = _fine && (ShowBreakouts || ShowFvg || ShowSessionAvwap || ShowSessionBoxes || ShowPaLevels);
            _v.ComputeStructures(bars, _daily, UnixMs(DateTime.UtcNow), _fine && ShowWorldlines, st);
        }

        private static long UnixMs(DateTime utc)
        {
            return (long)(DateTime.SpecifyKind(utc, DateTimeKind.Utc) - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        }

        // ── Loading ───────────────────────────────────────────────────────────────────────────────────────
        // The source: the override when there is one (a file path, or the JSON itself), else the TLADe API with the key.
        // Read again whenever the source settings change (ATAS keeps the indicator alive across a settings edit).
        private void EnsureSource()
        {
            string key = (PayloadOverride ?? "").Trim() + "|" + AutoFetch + "|" + (ApiKey ?? "").Trim() + "|" + (InstrumentInfo == null ? "" : InstrumentInfo.Instrument);
            if (key == _sourceKey) return;
            _sourceKey = key;
            if (_fetchTimer != null) { _fetchTimer.Dispose(); _fetchTimer = null; }
            string ov = (PayloadOverride ?? "").Trim();
            if (ov.Length > 0)
            {
                try { Apply(ov.StartsWith("{") ? ov : File.ReadAllText(ov)); }
                catch (Exception e) { _status = "override not read: " + e.Message; }
                return;
            }
            if (!AutoFetch) { _status = "no data: set the API key, or a payload override"; return; }
            if (string.IsNullOrWhiteSpace(ApiKey)) { _status = "no API key (TLADe terminal > API key)"; return; }
            string ticker = TerminalView.TickerOf(RootOf(InstrumentInfo == null ? "" : InstrumentInfo.Instrument));
            if (ticker == null) { _status = "TLADe levels exist for ES / MES (SPX) and NQ / MNQ (NDX)"; return; }
            _status = "loading " + ticker + "...";
            string apiKey = ApiKey.Trim();
            _fetchTimer = new System.Threading.Timer(_ => Fetch(ticker, apiKey), null, 0, TerminalView.FetchEverySec * 1000);
        }

        // ATAS names a futures contract with its month and year (ESZ6, MNQH27): the root is the letters before them.
        private static string RootOf(string instrument)
        {
            string s = (instrument ?? "").Trim().ToUpperInvariant();
            int i = 0;
            while (i < s.Length && s[i] >= 'A' && s[i] <= 'Z') i++;
            string letters = s.Substring(0, i);
            bool digitsFollow = i < s.Length && char.IsDigit(s[i]);
            if (digitsFollow && letters.Length > 1 && "FGHJKMNQUVXZ".IndexOf(letters[letters.Length - 1]) >= 0)
                letters = letters.Substring(0, letters.Length - 1);
            return letters;
        }

        private void Fetch(string ticker, string apiKey)
        {
            string err;
            string json = TerminalView.Fetch(ticker, apiKey, out err);
            if (json != null) { Apply(json); RedrawChart(); return; }
            // The last payload read stays on the chart; the error is said, not hidden.
            if (_v.Payload == null) _status = "API: " + err; else _apiNote = err;
            RedrawChart();
        }

        private void Apply(string json)
        {
            string r = _v.Apply(json);
            if (r == "same") { _apiNote = ""; _status = ""; return; }
            if (r != null) { _status = r; return; }
            _apiNote = "";
            _status = "";
            Recompute();
            // A payload that arrives after the bars (the API answers later): its Expected Move draws the H1 lines now.
            var bars = _bars5;
            if (bars != null && bars.Count > 0) _v.ComputeStructures(bars, null, 0, _fine && ShowWorldlines, false);
        }

        private string SettingsKey()
        {
            return string.Join("|", View, LevelCount, LevelRange, ShowZeroGamma, ShowMaxPain, ShowDeltaFlip, ShowVolBands, ShowEm, ShowCallWalls, ShowPutWalls,
                ShowWorldlines, ShowBreakouts, ShowFvg, ShowSessionAvwap, ShowSessionBoxes, ShowPaLevels);
        }

        private void Recompute()
        {
            _settingsKey = SettingsKey();
            double? range = LevelRange == TLADeAtasRange.Pct3 ? 3 : LevelRange == TLADeAtasRange.Pct5 ? 5 : LevelRange == TLADeAtasRange.Pct8 ? 8 : LevelRange == TLADeAtasRange.Pct10 ? 10 : (double?)null;
            _v.Recompute(_bars5, new ViewSettings
            {
                NetView = View == TLADeAtasView.NetGex,
                LevelCount = LevelCount,
                RangePct = range,
                Visibility = new LevelVisibility { ZeroGamma = ShowZeroGamma, MaxPain = ShowMaxPain, DeltaFlip = ShowDeltaFlip, VolBands = ShowVolBands, Em = ShowEm, CallWall = ShowCallWalls, PutWall = ShowPutWalls },
            }, _daily, UnixMs(DateTime.UtcNow));   // the Hold/Break's confluences read the daily breakouts and PDH/PDL/PWH/PWL, and the clock
        }

        // ── Painting helpers ──────────────────────────────────────────────────────────────────────────────
        private RenderContext _ctx;
        private RenderFont _font;
        private readonly Dictionary<string, RenderFont> _fonts = new Dictionary<string, RenderFont>();

        private RenderFont Font(string family, float px, bool bold)
        {
            string k = family + px + bold;
            RenderFont f;
            if (!_fonts.TryGetValue(k, out f)) { f = new RenderFont(family, px, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel); _fonts[k] = f; }
            return f;
        }
        private RenderFont Mono(float px) { return Font("Consolas", px, true); }

        private static DColor C(int[] rgb, double a)
        {
            return DColor.FromArgb((int)Math.Round(Math.Max(0, Math.Min(1, a)) * 255), rgb[0], rgb[1], rgb[2]);
        }
        private static int R(float v) { return (int)Math.Round(v); }

        private RenderPen Pen(int[] rgb, double a, float width, float[] dash = null)
        {
            var p = new RenderPen(C(rgb, a), width);
            if (dash != null) { p.DashStyle = DashStyle.Custom; p.DashPattern = dash; }
            return p;
        }

        private float TextW(string t, RenderFont font = null)
        {
            if (string.IsNullOrEmpty(t)) return 0;
            return _ctx.MeasureString(t, font ?? _font).Width;
        }

        // textBaseline 'middle', textAlign left or right
        // The publication's name under the GEX badge, wrapped on spaces to the column's width: a long session name
        // ("SPX 2026-12-07 OPENING_RANGE", or the API note after it) is not cut at the column's edge.
        private void IdentLines(string t, float right, float maxW, float y)
        {
            var lines = new System.Collections.Generic.List<string>();
            string cur = "";
            foreach (var word in t.Split(' '))
            {
                string cand = cur.Length == 0 ? word : cur + " " + word;
                if (cur.Length > 0 && TextW(cand) > maxW) { lines.Add(cur); cur = word; } else cur = cand;
            }
            lines.Add(cur);
            for (int i = 0; i < lines.Count; i++) Text(lines[i], right, y + i * 14, true, RgbSlate);
        }

        private void Text(string t, float x, float y, bool right, int[] rgb, double a = 1, RenderFont font = null)
        {
            if (string.IsNullOrEmpty(t)) return;
            var f = font ?? _font;
            var sz = _ctx.MeasureString(t, f);
            _ctx.DrawString(t, f, C(rgb, a), R(right ? x - sz.Width : x), R(y - sz.Height / 2f));
        }

        private void Fill(float x, float y, float w, float h, int[] rgb, double a)
        {
            if (w <= 0 || h <= 0) return;
            _ctx.FillRectangle(C(rgb, a), new DRect(R(x), R(y), Math.Max(1, R(w)), Math.Max(1, R(h))));
        }

        private void Stroke(float x, float y, float w, float h, int[] rgb, double a, float[] dash = null)
        {
            if (w <= 0 || h <= 0) return;
            _ctx.DrawRectangle(Pen(rgb, a, 1f, dash), new DRect(R(x), R(y), Math.Max(1, R(w)), Math.Max(1, R(h))));
        }

        private void Line(float x0, float y0, float x1, float y1, int[] rgb, double a, float width, float[] dash = null)
        {
            _ctx.DrawLine(Pen(rgb, a, width, dash), R(x0), R(y0), R(x1), R(y1));
        }

        private void Polyline(List<DPoint> pts, int[] rgb, double a, float width, float[] dash)
        {
            if (pts.Count < 2) return;
            _ctx.DrawLines(Pen(rgb, a, width, dash), pts.ToArray());
        }

        // LWChart.tsx columnBadge: a dark rounded tag in the column's top corner.
        private void Badge(float x0, float w, string text, int[] rgb, bool rightSide, float y)
        {
            float pad = 5, h = 15, total = TextW(text) + pad * 2;
            float x = rightSide ? x0 + w - total - 10 : x0 + 10;
            var rect = new DRect(R(x), R(y), R(total), R(h));
            _ctx.FillRectangle(C(new[] { 15, 23, 42 }, 0.9), rect, 3);
            _ctx.DrawRectangle(Pen(new[] { 100, 116, 139 }, 0.55, 1f), rect, 3);
            Text(text, x + pad, y + h / 2 + 1, false, rgb);
        }

        private static string Fmt(double p) { return TerminalView.Fmt(p); }

        // x of a time (Unix ms): the candle that holds it. Left of the first candle: the chart's left edge.
        private float XAt(long ms)
        {
            var arr = _candleMs;
            if (arr.Length == 0) return float.NaN;
            int lo = 0, hi = arr.Length - 1, k = -1;
            while (lo <= hi) { int mid = (lo + hi) / 2; if (arr[mid] <= ms) { k = mid; lo = mid + 1; } else hi = mid - 1; }
            if (k < 0) return -100000f;
            return ChartInfo.PriceChartContainer.GetXByBar(k, false);
        }

        // An hour before the first visible candle, Unix ms: points older than this are not drawn.
        private long FirstVisibleMs()
        {
            var arr = _candleMs;
            int i = Math.Max(0, Math.Min(arr.Length - 1, ChartInfo.PriceChartContainer.FirstVisibleBarNumber));
            return arr.Length == 0 ? 0 : arr[i] - 3600000L;
        }

        // ── OnRender ──────────────────────────────────────────────────────────────────────────────────────
        protected override void OnRender(RenderContext context, DrawingLayouts layout)
        {
            if (layout != DrawingLayouts.Final || ChartInfo == null) return;
            // A settings edit: ATAS keeps the indicator; the view follows at the next paint.
            if (_v.Payload != null && SettingsKey() != _settingsKey) { Recompute(); Structures(); }
            _ctx = context;
            _font = Font("Segoe UI", 11, true);
            try
            {
                var region = ChartInfo.PriceChartContainer.Region;
                float panelX = region.X, panelY = region.Y, panelW = region.Width, H = region.Height;
                float gexW = GexColumnWidth, anaW = AnalysisColumnWidth;
                float gexX = panelX, anaX = panelX + panelW - anaW;   // GEX column on the left, Analysis on the right (LWChart.tsx:6120, :6243)
                float x0 = gexX + gexW, x1 = anaX;                     // the chart between the two columns
                Func<double, float> Y = price => ChartInfo.PriceChartContainer.GetYByPrice((decimal)price, false);
                float top = panelY, bottom = panelY + H;

                if (!string.IsNullOrEmpty(_status) || _v.Profile.Count == 0)
                {
                    Text("TLADe v3: " + (_status == "" ? "no profile" : _status), panelX + 10, panelY + 14, false, RgbDown);
                    return;
                }

                context.SetClip(new DRect(R(x0), R(top), R(x1 - x0), R(H)));
                try
                {
                    // The Quantum field (TOT GEX view): shade and glow under the level lines, the mass labels over them.
                    if (View == TLADeAtasView.TotalGex) DrawField(x0, x1 - x0, top, bottom, Y, false);
                    if (_fine && ShowSessionBoxes) DrawSessionBoxes(x0, x1, top, bottom, Y);
                    if (_fine && ShowFvg) DrawFvg(Y);

                    // The chart's level lines across the price panel, up to the Analysis column, in their colour and style.
                    if (ShowLevelLines)
                        foreach (var l in _v.Loaded)
                        {
                            float y = Y(l.Price);
                            if (y < top || y > bottom) continue;
                            Line(x0, y, x1, y, l.Rgb, 1, l.Width, l.Dashed ? new[] { 4f, 4f } : null);
                        }
                    // LWChart.tsx's own price lines beside the levels: the Charm Magnet (orange, 2px, solid) and Day High / Day
                    // Low (dotted 1px, bull and bear colours). Titled on the left axis like the levels; they are not level lines,
                    // so they do not continue across the two columns.
                    var dayLines = new List<ViewLevel>();
                    var cmLine = _v.CharmMagnet;
                    if (ShowCharmMagnet && cmLine != null)
                    {
                        dayLines.Add(cmLine);
                        float yc = Y(cmLine.Price);
                        if (yc >= top && yc <= bottom) Line(x0, yc, x1, yc, cmLine.Rgb, 1, cmLine.Width);
                    }
                    var dr = _v.DayRange;
                    if (ShowDayRange && dr != null)
                        foreach (var l in new[] { new ViewLevel { Price = dr[0], Title = "Day High", Rgb = RgbBull, Width = 1 },
                                                  new ViewLevel { Price = dr[1], Title = "Day Low", Rgb = RgbBear, Width = 1 } })
                        {
                            dayLines.Add(l);
                            float yd = Y(l.Price);
                            if (yd >= top && yd <= bottom) Line(x0, yd, x1, yd, l.Rgb, 1, 1f, new[] { 1f, 1f });
                        }

                    if (_fine && ShowSessionAvwap) DrawSessionAvwap(x0, x1, top, bottom, Y);
                    if (_fine && ShowPaLevels) DrawPaLevels(x0, x1, top, bottom, Y);
                    if (_fine && ShowBreakouts) DrawBreakouts(x0, x1, top, bottom, Y);
                    if (_fine && ShowWorldlines) DrawWorldlines(x0, x1, top, bottom, Y);
                    if (View == TLADeAtasView.TotalGex) DrawField(x0, x1 - x0, top, bottom, Y, true);

                    // The titles, as the terminal's left price axis shows them: the price on a plate of the line's colour,
                    // then the title. A plate that would overlap the one above it moves down to clear it.
                    if (ShowLevelLines || dayLines.Count > 0)
                    {
                        var shown = new List<KeyValuePair<float, ViewLevel>>();
                        foreach (var l in (ShowLevelLines ? _v.Loaded : new List<ViewLevel>()).Concat(dayLines)) { float y0 = Y(l.Price); if (y0 >= top && y0 <= bottom) shown.Add(new KeyValuePair<float, ViewLevel>(y0, l)); }
                        shown.Sort((p1, p2) => p1.Key.CompareTo(p2.Key));
                        float last = float.NegativeInfinity;
                        foreach (var kv in shown)
                        {
                            var l = kv.Value;
                            float y = Math.Max(kv.Key, last + 16);
                            last = y;
                            // Dark text on a light plate, white on a dark one (as LightweightCharts picks its label text).
                            int[] ink = (0.299 * l.Rgb[0] + 0.587 * l.Rgb[1] + 0.114 * l.Rgb[2]) > 160 ? Ink : White;
                            // The price axis label of a LightweightCharts price line: always two decimals ("Day High 7331.00").
                            string price = (Math.Round(l.Price * 100) / 100).ToString("0.00", CultureInfo.InvariantCulture);
                            float pw = TextW(price) + 8, tw = TextW(l.Title) + 8, h = 15;
                            Fill(x0 + 2, y - h / 2, pw, h, l.Rgb, 1);
                            Text(price, x0 + 6, y, false, ink);
                            Fill(x0 + 2 + pw + 2, y - h / 2, tw, h, l.Rgb, 1);
                            Text(l.Title, x0 + 2 + pw + 6, y, false, ink);
                        }
                    }
                    if (_barsNote != "") Text(_barsNote, x0 + 10, bottom - 12, false, RgbDaily, 0.9);
                }
                finally { context.ResetClip(); }

                // The two columns: an opaque ground and the level lines continuing across them, thin and light (alpha .55).
                foreach (var col in new[] { new[] { anaX, anaW }, new[] { gexX, gexW } })
                {
                    Fill(col[0], top, col[1], H, Ink, 1);
                    float edge = col[0] == gexX ? col[0] + col[1] - 1 : col[0];   // the border on the chart's side
                    Line(edge, top, edge, bottom, new[] { 51, 65, 85 }, 1, 1f);
                    foreach (var l in _v.Loaded)
                    {
                        float y = Y(l.Price);
                        if (y < top || y > bottom) continue;
                        Line(col[0], y, col[0] + col[1], y, l.Rgb, 0.55, l.Width);
                    }
                }

                context.SetClip(new DRect(R(anaX), R(top), R(anaW), R(H)));
                try { DrawAnalysis(anaX, anaW, top, bottom, Y); } finally { context.ResetClip(); }
                context.SetClip(new DRect(R(gexX), R(top), R(gexW), R(H)));
                try { DrawGex(gexX, gexW, top, bottom, Y); } finally { context.ResetClip(); }
            }
            catch (Exception e)
            {
                try { Text("TLADe v3: " + e.GetType().Name + ": " + e.Message, 10, 14, false, RgbDown); } catch { }
            }
            finally { _ctx = null; }
        }

        // LWChart.tsx worldline effect: colour bull/bear, alpha by intensity (STRONG .95, REGULAR .75, WEAK .5; dead .55),
        // width by intensity (3/2/1), dashed when dead. A live line: the dotted ray to "H1 <value> check point" at the chart's
        // right edge and the dot on its last point. Its holds: ▲ 4 ticks under the low (long), ▼ over the high (short).
        private void DrawWorldlines(float x0, float x1, float top, float bottom, Func<double, float> Y)
        {
            var list = _v.Wl;
            if (list == null || list.Count == 0) return;
            long firstVisible = FirstVisibleMs();
            double tick = InstrumentInfo == null ? 0.25 : (double)InstrumentInfo.TickSize;
            var lab = Mono(10);
            var mark = Font("Segoe UI Symbol", 10, false);
            foreach (var w in list)
            {
                int[] rgb = w.Bull ? RgbBull : RgbBear;
                double alpha = !w.Alive ? 0.55 : w.Intensity == "STRONG" ? 0.95 : w.Intensity == "REGULAR" ? 0.75 : 0.50;
                float width = w.Intensity == "STRONG" ? 3 : w.Intensity == "REGULAR" ? 2 : 1;
                var pts = new List<DPoint>();
                for (int k = 0; k < w.Series.Count; k++)
                {
                    var p = w.Series[k];
                    if (p.Ts < firstVisible && !(k + 1 < w.Series.Count && w.Series[k + 1].Ts >= firstVisible)) continue;
                    pts.Add(new DPoint(R(XAt(p.Ts)), R(Y(p.Value))));
                }
                // LightweightCharts LineStyle.Dashed: dashes of twice the width (counted in widths).
                Polyline(pts, rgb, alpha, width, w.Alive ? null : new[] { 2f, 2f });
                if (!w.Alive || w.Series.Count == 0) continue;

                var last = w.Series[w.Series.Count - 1];
                float ax = XAt(last.Ts), ay = Y(last.Value);
                if (ay >= top && ay <= bottom)
                {
                    if (ax >= x0 && ax <= x1)
                    {
                        _ctx.FillEllipse(C(rgb, 0.25), new DRect(R(ax - 6), R(ay - 6), 12, 12));
                        _ctx.FillEllipse(C(rgb, 1), new DRect(R(ax - 3), R(ay - 3), 6, 6));
                    }
                    EdgeLabel("H1 " + last.Value.ToString("0.00", CultureInfo.InvariantCulture) + " check point", ax, ay, rgb, x0, x1, lab);
                }
                foreach (var h in w.Holds)
                {
                    float hx = XAt(h.Ts);
                    if (hx < x0 || hx > x1) continue;
                    float hy = w.Bull ? Y(h.Low - 4 * tick) : Y(h.High + 4 * tick);
                    string m = w.Bull ? "▲" : "▼";
                    Text(m, hx - TextW(m, mark) / 2, hy, false, w.Bull ? RgbUp : RgbDown, 1, mark);
                }
            }
        }

        // AvwapLabelPrimitive: from the last point a dotted ray (2,3) at alpha .7 to the label at the chart's right edge;
        // with no room, the label right after the point, kept inside the chart.
        private void EdgeLabel(string text, float ax, float ay, int[] rgb, float x0, float x1, RenderFont font)
        {
            float lw = TextW(text, font), pad = 6, lineEnd = x1 - lw - pad * 2;
            float from = Math.Max(ax, x0);
            if (lineEnd > from)
            {
                Line(from, ay, lineEnd, ay, rgb, 0.7, 1f, new[] { 2f, 3f });
                Text(text, lineEnd + pad, ay, false, rgb, 1, font);
            }
            else
                Text(text, Math.Max(x0, Math.Min(from + pad, x1 - lw - pad)), ay, false, rgb, 1, font);
        }

        // LWChart.tsx session AVWAP: four lines of width 2 — Asia #FF9800, EU #26A69A, US and US PD #2962FF — and their labels.
        private void DrawSessionAvwap(float x0, float x1, float top, float bottom, Func<double, float> Y)
        {
            var av = _v.Av;
            if (av == null) return;
            long firstVisible = FirstVisibleMs();
            var lab = Mono(10);
            foreach (var cur in new[] { Tuple.Create(av.Asia, RgbAsia, "Asia"), Tuple.Create(av.Eu, RgbEu, "EU"), Tuple.Create(av.Us, RgbUs, "US"), Tuple.Create(av.Prev, RgbUs, "US PD") })
            {
                var s = cur.Item1;
                if (s.Count == 0) continue;
                var pts = new List<DPoint>();
                for (int k = 0; k < s.Count; k++)
                {
                    long ms = s[k].T * 1000L;
                    if (ms < firstVisible && !(k + 1 < s.Count && s[k + 1].T * 1000L >= firstVisible)) continue;
                    pts.Add(new DPoint(R(XAt(ms)), R(Y(s[k].V))));
                }
                Polyline(pts, cur.Item2, 1, 2, null);
                var last = s[s.Count - 1];
                float ay = Y(last.V);
                if (ay >= top && ay <= bottom)
                    EdgeLabel(cur.Item3 + " " + last.V.ToString("0.00", CultureInfo.InvariantCulture), XAt(last.T * 1000L), ay, cur.Item2, x0, x1, lab);
            }
        }

        // LWChart.tsx breakout rays: from the bar that made the level to the label at the right edge, "▲ BO L H1 +FVG 7339.25".
        private void DrawBreakouts(float x0, float x1, float top, float bottom, Func<double, float> Y)
        {
            var list = _v.Bo;
            if (list == null || list.Count == 0) return;
            var lab = Mono(10);
            foreach (var bo in list)
            {
                float y = Y(bo.Price);
                if (y < top || y > bottom) continue;
                float ax = Math.Max(x0, XAt(bo.Time));
                if (ax >= x1 - 4) continue;
                string tri = new string(bo.Bull ? '▲' : '▼', bo.Tf == "D" ? 3 : bo.Tf == "H4" ? 2 : 1);
                string text = tri + " BO " + (bo.Bull ? "L" : "S") + " " + bo.Tf + (bo.HasFvg ? " +FVG" : "") + " " + bo.Price.ToString("0.00", CultureInfo.InvariantCulture);
                LevelRay(text, ax, y, bo.Bull ? RgbBoBull : RgbBoBear, x1, lab);
            }
        }

        // LevelRayPrimitive: solid ray, width 1, alpha .9, the label on a dark plate in the line's colour. No room: nothing.
        private void LevelRay(string text, float ax, float y, int[] rgb, float x1, RenderFont lab)
        {
            float lw = TextW(text, lab), pad = 6, lineEnd = x1 - lw - pad * 2;
            if (lineEnd <= ax) return;
            Line(ax, y, lineEnd, y, rgb, 0.9, 1f);
            Fill(lineEnd + pad / 2, y - 8, lw + pad, 16, new[] { 13, 17, 23 }, 0.85);
            Text(text, lineEnd + pad, y, false, rgb, 1, lab);
        }

        // LWChart.tsx PA rays: "PDH 7400.25" in #9ca3af, from the previous day's (week's) bar.
        private void DrawPaLevels(float x0, float x1, float top, float bottom, Func<double, float> Y)
        {
            var list = _v.Pa;
            if (list == null || list.Count == 0) return;
            var lab = Mono(10);
            foreach (var l in list)
            {
                if (l.AnchorSec == null || l.AnchorSec.Value <= 0) continue;
                float y = Y(l.Price);
                if (y < top || y > bottom) continue;
                float ax = Math.Max(x0, XAt(l.AnchorSec.Value * 1000L));
                if (ax >= x1 - 4) continue;
                LevelRay(l.Label + " " + l.Price.ToString("0.00", CultureInfo.InvariantCulture), ax, y, RgbPa, x1, lab);
            }
        }

        // LWChart.tsx SessionBoxPrimitive: fill .10, dashed border (3,3) .6, the session's name at the top right, alpha .8.
        // The right edge is the end of the session's last 5m bar: the next candle's x.
        private void DrawSessionBoxes(float x0, float x1, float top, float bottom, Func<double, float> Y)
        {
            var list = _v.Boxes;
            if (list == null || list.Count == 0) return;
            long firstVisible = FirstVisibleMs();
            var lab = Mono(9);
            foreach (var b in list)
            {
                if (b.End < firstVisible) continue;
                int[] rgb = b.Session == "Asia" ? RgbAsia : b.Session == "PreEU" ? RgbPreEu : b.Session == "EU" ? RgbEu : b.Session == "Pre" ? RgbPre : RgbUs;
                float l = XAt(b.Start), r = XAt(b.End), ya = Y(b.High), yb = Y(b.Low);
                float left = Math.Min(l, r), right = Math.Max(l, r), t = Math.Min(ya, yb), bt = Math.Max(ya, yb);
                Fill(left, t, right - left, bt - t, rgb, 0.10);
                Stroke(left, t, right - left, bt - t, rgb, 0.6, new[] { 3f, 3f });
                Text(b.Session, right - 4, t + 11, true, rgb, 0.8, lab);
            }
        }

        // LWChart.tsx FVGBoxPrimitive: from the pattern's first bar to the last bar, fill .22 and dotted border .55 (mitigated .08 / .25).
        private void DrawFvg(Func<double, float> Y)
        {
            var list = _v.Bo;
            if (list == null || list.Count == 0) return;
            var lab = Mono(8);
            foreach (var bo in list)
            {
                if (!bo.HasFvg || bo.FvgTop == null || bo.FvgBottom == null || bo.FvgTime == null) continue;
                float l = XAt(bo.FvgTime.Value), r = XAt(_v.LastBarMs);
                float ya = Y(bo.FvgTop.Value), yb = Y(bo.FvgBottom.Value);
                float left = Math.Min(l, r), right = Math.Max(l, r), t = Math.Min(ya, yb), bt = Math.Max(ya, yb);
                int[] rgb = bo.Bull ? RgbBoBull : RgbBoBear;
                Fill(left, t, right - left, bt - t, rgb, bo.FvgMitigated ? 0.08 : 0.22);
                Stroke(left, t, right - left, bt - t, rgb, bo.FvgMitigated ? 0.25 : 0.55, new[] { 2f, 3f });
                Text("FVG " + bo.Tf + (bo.FvgMitigated ? "·m" : ""), right - 3, t + 9, true, rgb, bo.FvgMitigated ? 0.4 : 0.75, lab);
            }
        }

        // LWChart.tsx QuantumRadarPrimitive: in the left 48% of the chart, per node a bar as wide as its mass, shaded from its
        // strike to its Lagrange points, a glow on the strike, and "<mass> wall|magnet" on a dark plate. Two passes.
        private void DrawField(float fx, float W, float top, float bottom, Func<double, float> Y, bool labels)
        {
            var nodes = _v.Nodes;
            if (nodes.Count == 0) return;
            float fieldW = W * 0.48f, H = bottom - top;
            double maxMass = 0;
            foreach (var n in nodes) if (n.Mass > maxMass) maxMass = n.Mass;
            if (maxMass <= 0) return;
            if (!labels)
            {
                var hdr = Mono(9);
                Text("Ψ QUANT", fx + fieldW * 0.45f - TextW("Ψ QUANT", hdr) / 2, top + 14, false, new[] { 251, 191, 36 }, 0.18, hdr);
                Line(fx + fieldW, top, fx + fieldW, bottom, White, 0.06, 1f, new[] { 3f, 6f });
            }
            foreach (var n in nodes)
            {
                float yCtr = Y(n.Price);
                if (yCtr < top - 40 || yCtr > bottom + 40) continue;
                int[] rgb = n.Wall ? RgbBear : RgbBull;
                double massRatio = n.Mass / maxMass;
                float barW = (float)Math.Max(12, massRatio * fieldW * 0.40), barX = fx + fieldW * 0.5f - barW / 2;
                if (!labels)
                {
                    if (n.LagUp.HasValue && n.LagDown.HasValue)
                    {
                        // The terminal's five stops (0, peak .3, peak, peak .3, 0) are four linear pieces: four two-stop fills.
                        float yUp = Y(n.LagUp.Value), yDown = Y(n.LagDown.Value);
                        float yA = Math.Min(yUp, yDown), bandH = Math.Max(2, Math.Abs(yDown - yUp));
                        double at = Math.Min(1, Math.Max(0, (yCtr - yA) / bandH)), peakA = 0.45;
                        double[] pos = { 0, at / 2, at, at + (1 - at) / 2, 1 }, alp = { 0, peakA * 0.3, peakA, peakA * 0.3, 0 };
                        for (int i = 0; i < 4; i++)
                        {
                            int y0 = R(yA + (float)(pos[i] * bandH)), y1 = R(yA + (float)(pos[i + 1] * bandH));
                            if (y1 <= y0) continue;
                            _ctx.FillRectangle(C(rgb, alp[i]), C(rgb, alp[i + 1]), new DRect(R(barX), y0, R(barW), y1 - y0), true);
                        }
                    }
                    // The radial glow (alpha glowA at the centre, .45 of it at 45%, 0 at the edge) as rings from the edge in.
                    double glowA = Math.Min(0.95, 0.40 + massRatio * 0.55 + 0.2);
                    float ry = (float)Math.Max(3, 3 + massRatio * 3), rx = Math.Max(ry, barW * 0.6f), cx = fx + fieldW * 0.5f;
                    const int rings = 6;
                    double drawn = 0;
                    for (int i = 0; i < rings; i++)
                    {
                        double f = 1 - (double)i / rings;                              // the ring's radius, as a share
                        double target = f > 0.45 ? glowA * 0.45 * (1 - f) / 0.55 : glowA * (0.45 + 0.55 * (0.45 - f) / 0.45);
                        double a = drawn >= 1 ? 0 : Math.Max(0, (target - drawn) / (1 - drawn));   // alpha over what is under it
                        drawn = drawn + (1 - drawn) * a;
                        _ctx.FillEllipse(C(rgb, a), new DRect(R(cx - (float)(rx * f)), R(yCtr - (float)(ry * f)), Math.Max(1, R((float)(2 * rx * f))), Math.Max(1, R((float)(2 * ry * f)))));
                    }
                }
                else
                {
                    string mass = n.Mass >= 1e6 ? (n.Mass / 1e6).ToString("0.0", CultureInfo.InvariantCulture) + "M"
                        : n.Mass >= 1e3 ? (n.Mass / 1e3).ToString("0", CultureInfo.InvariantCulture) + "K" : n.Mass.ToString("0", CultureInfo.InvariantCulture);
                    string role = n.Wall ? "wall" : "magnet";
                    float massPx = (float)Math.Round(10 + massRatio * 6), x = barX + barW + 5;
                    var fm = Mono(massPx); var fr = Mono(10);
                    float mw = TextW(mass, fm), rw = TextW(role, fr), plateH = Math.Max(16, massPx + 5);
                    Fill(x - 3, yCtr - plateH / 2, mw + rw + 11, plateH, Ink, 0.82);
                    Text(mass, x, yCtr + 0.5f, false, White, 1, fm);
                    Text(role, x + mw + 5, yCtr + 0.5f, false, rgb, 1, fr);
                }
            }
        }

        // LWChart.tsx cpBars / netBars with fromLeft = true: the main column, left of the chart, bars from its left edge.
        // Active bars = the chart's loaded walls; the others slate at 40%.
        private void DrawGex(float x0, float w, float top, float bottom, Func<double, float> Y)
        {
            var profile = _v.Profile; var activeSet = _v.Active;
            var shown = profile.FindAll(d => { float y = Y(d.Price); return y >= top - 20 && y <= bottom + 20; });
            float bh = shown.Count > 50 ? 4 : shown.Count > 25 ? 7 : 11;
            Func<double, bool> isActive = s => activeSet.Contains(Math.Round(s * 100) / 100);
            double max = 0;
            if (View == TLADeAtasView.TotalGex)
            {
                foreach (var d in profile) max = Math.Max(max, Math.Max(Math.Abs(d.Call), Math.Abs(d.Put)));
                if (max <= 0) return;
                float half = Math.Max(2, bh / 2);
                foreach (var d in shown)
                {
                    float y = Y(d.Price);
                    bool active = isActive(d.Price); double aMul = active ? 1 : 0.4;
                    Action<double, float, int[]> bar = (v, t, colour) =>
                    {
                        if (v == 0) return;
                        double share = Math.Abs(v) / max; float barW = (float)Math.Max(2, share * (w - 2));
                        int[] rgb = active ? colour : RgbSlate;
                        Fill(x0, t, barW, half, rgb, (0.4 + share * 0.45) * aMul);
                        Stroke(x0, t, barW, half, rgb, 0.8 * aMul);
                    };
                    bar(d.Call, y - half, RgbBear);
                    bar(d.Put, y, RgbBull);
                }
                Badge(x0, w, "TOT GEX (C/P)", RgbBadgeText, true, top + BadgeTop); IdentLines(IdentText, x0 + w - 10, w - 14, top + BadgeTop + 26);
            }
            else
            {
                foreach (var d in profile) max = Math.Max(max, Math.Abs(d.Call + d.Put));
                if (max <= 0) return;
                foreach (var d in shown)
                {
                    double net = d.Call + d.Put;
                    if (net == 0) continue;
                    float y = Y(d.Price);
                    double share = Math.Abs(net) / max; float barW = (float)Math.Max(2, share * (w - 2));
                    bool active = isActive(d.Price);
                    int[] rgb = active ? (net > 0 ? RgbBear : RgbBull) : RgbSlate;
                    double aMul = active ? 1 : 0.4;
                    Fill(x0, y - bh / 2, barW, bh, rgb, (0.4 + share * 0.45) * aMul);
                    Stroke(x0, y - bh / 2, barW, bh, rgb, 0.8 * aMul);
                }
                Badge(x0, w, "NET GEX", RgbBadgeText, true, top + BadgeTop); IdentLines(IdentText, x0 + w - 10, w - 14, top + BadgeTop + 26);
            }
        }

        // LWChart.tsx drawAnalysisColumn.
        private void DrawAnalysis(float x0, float w, float top0, float bottom0, Func<double, float> Yabs)
        {
            float H = bottom0 - top0;
            Func<double, float> Y = p => Yabs(p) - top0;              // column-relative, as the terminal's canvas
            var dash = new[] { 4f, 3f };
            var dots = new[] { 1.5f, 3f };
            foreach (var it in _v.Items)
            {
                float ya = Y(it.Hi), yb = Y(it.Lo);
                float top = Math.Min(ya, yb), h = Math.Max(2, Math.Abs(yb - ya));
                if (top > H || top + h < 0) continue;
                bool range = it.Kind == "range" || it.Kind == "daily" || it.Kind == "pinch";
                int[] rgb = it.Kind == "range" ? RgbRange : it.Kind == "daily" ? RgbDaily : it.Kind == "pinch" ? RgbPinch
                    : it.Kind == "reclaim" || it.Kind == "sector" ? RgbDaily : it.Kind == "down" ? RgbDown : RgbUp;
                float x = x0 + (range ? 3 + (it.Kind == "pinch" ? 0 : it.Kind == "range" ? 1 : 2) * (RangeLine + 3) : StagesX);
                float bw = range ? RangeLine : Math.Max(8, w - StagesX - 2);
                int? b = it.BreakPct;
                int step = b == null ? 1 : b < 45 ? 0 : b < 50 ? 1 : b < 55 ? 2 : 3;
                bool amber = it.Kind == "sector" || it.Kind == "reclaim";
                double stageFill = (amber ? new[] { 0.05, 0.08, 0.11, 0.14 } : new[] { 0.18, 0.27, 0.36, 0.45 })[step];
                Fill(x, top0 + top, bw, h, rgb, range ? 0.9 : stageFill);
                if (range) continue;
                Stroke(x, top0 + top, bw - 1, h - 1, rgb, amber ? 0.55 : 0.8, dash);

                float room = bw - 8;
                bool up = it.Kind == "sector" ? it.Side != "down" : it.Kind != "down";
                float bottom = top + h, right = x + bw - 4;
                string targetNum = Fmt(up ? it.To : it.From), targetTxt = "Target " + targetNum;
                Func<int?, string, bool, string[]> holdAt = (pct, arrow, level) => !level ? new[] { "" }
                    : pct != null ? new[] { "If Hold " + arrow + "  H " + (100 - pct) + "%", "If Hold " + arrow, "" } : new[] { "If Hold " + arrow, "" };
                string brkBare = "If Break " + (up ? "↑" : "↓"), brk = it.BreakPct != null ? brkBare + "  B " + it.BreakPct + "%" : brkBare;
                float seenTop = Math.Max(top, top < 20 ? 20 : 0), seenBot = Math.Min(bottom, H), seen = seenBot - seenTop;
                float leaveY = up ? seenBot - 6.5f : seenTop + 7.5f;
                float targetY = up ? seenTop + 7.5f : seenBot - 6.5f;
                Action<float, string[], string[]> row = (yy, left, rights) =>
                {
                    foreach (var r in rights) foreach (var l in left)
                        {
                            if (TextW(l) + TextW(r) + (l != "" && r != "" ? 8 : 0) > room) continue;
                            Text(l, x + 4, top0 + yy, false, White);
                            Text(r, right, top0 + yy, true, White);
                            return;
                        }
                    Text(rights[rights.Length - 1], right, top0 + yy, true, White);
                };
                if (it.Side == "mid")
                {
                    if (seen >= 26)
                    {
                        row(seenTop + 7.5f, new[] { Fmt(it.To) }, holdAt(it.BreakPct, "↓", _v.IsLevel(it.To)));
                        row(seenBot - 6.5f, new[] { Fmt(it.From) }, holdAt(it.BreakPctLo, "↑", _v.IsLevel(it.From)));
                    }
                    else if (seen >= 11) Text(Fmt(it.From) + "  –  " + Fmt(it.To), x + 4, top0 + (seenTop + seenBot) / 2 + 0.5f, false, White);
                }
                else if (seen >= 26)
                {
                    bool arrowed = Math.Abs(targetY - leaveY) >= 24;
                    if (arrowed)
                    {
                        string plain = it.BreakPct != null ? "If Break  B " + it.BreakPct + "%" : "If Break";
                        row(leaveY, new[] { plain, "If Break" }, new[] { "" });
                        float ax = (float)Math.Round(x + 4 + TextW("If Break") / 2), dir = up ? -1 : 1, y0 = leaveY + dir * 8, y1 = targetY - dir * 8;
                        Line(ax, top0 + y0, ax, top0 + y1 - dir * 4, White, 0.85, 1f, dots);
                        _ctx.FillPolygon(C(White, 0.85), new[] {
                            new DPoint(R(ax), R(top0 + y1)), new DPoint(R(ax - 3.5f), R(top0 + y1 - dir * 5)), new DPoint(R(ax + 3.5f), R(top0 + y1 - dir * 5)) });
                    }
                    else row(leaveY, new[] { brk, brkBare }, new[] { "" });
                    row(targetY, new[] { targetTxt, targetNum }, holdAt(it.BreakPctFar, up ? "↓" : "↑", _v.IsLevel(up ? it.To : it.From)));
                }
                else if (seen >= 11)
                {
                    string one = brk + "  →  " + targetNum, bare = brkBare + "  →  " + targetNum;
                    Text(TextW(one) <= room ? one : TextW(bare) <= room ? bare : targetNum, x + 4, top0 + (seenTop + seenBot) / 2 + 0.5f, false, White);
                }
            }
            Badge(x0, w, "ANALYSIS", RgbBadgeText, false, top0 + 4);
        }
    }
}
