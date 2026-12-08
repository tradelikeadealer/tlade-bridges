// TLADe Terminal 1.0.0 — NinjaTrader 8 — reads payload v3 (docs/PAYLOAD_V3_SPEC.md), 4 December 2026; released 6 December 2026.
//
// Reads the v3 payload (the TLADe API, indicatorData ?v=3, or an override: a file or the JSON itself) and draws what the terminal
// draws beside its chart (LWChart.tsx render: the GEX column first in the row, on the left; the Analysis column on the right):
//   - the main GEX column: TOT GEX (C/P) or NET GEX (terminal/components/LWChart.tsx: cpBars / netBars, fromLeft);
//   - the Analysis column: Gamma range and Daily elapsed range as 4px lines, the stages as filled boxes with their
//     Hold / Break captions (LWChart.tsx: drawAnalysisColumn; the % from LWChart.tsx analysisItems.pctAt);
//   - the chart's level lines with their titles (CW 2, VL · Max PW…) as terminal/services/chartLevels.ts draws them;
//   - from NinjaTrader's own bars, with the terminal's code ported to C#: the H1 displacement lines (TLADeWorldlines.cs),
//     the breakouts H1/H4/D with their FVG boxes, the four session AVWAP curves, the session boxes and PDH/PDL/PWH/PWL
//     (TLADeStructure.cs). All off by default but the H1 lines.
// The level selection, the line titles and the Analysis column are the terminal's own rules ported to C# (TLADeLevels.cs,
// checked against the terminal on every archived snapshot), run on the chart's own 5m bars with the user's settings: the
// Levels count, the range and the system levels shown, as the terminal's chart offers them.
// No Draw.* objects: everything is painted in OnRender.
#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Windows.Media;
using System.Xml.Serialization;

using NinjaTrader.Data;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Chart;
using NinjaTrader.NinjaScript;
#endregion

/// <summary>The terminal's two tabs: TOT GEX (call / put bars) and NET GEX.</summary>
public enum TLADeTerminalView { TotalGex, NetGex }
/// <summary>The terminal's level range (services/levelRange): the expected-move arena, or plus and minus a percent of the snapshot's spot.</summary>
public enum TLADeLevelRange { ExpectedMove, Pct3, Pct5, Pct8, Pct10 }

namespace NinjaTrader.NinjaScript.Indicators
{
    public class TLADeTerminalNT : Indicator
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

        // NT8 writes the indicators' names in the panel's top-left corner, where the GEX column's badge sits: below them.
        private const float BadgeTop = 22;

        // The payload and everything computed from it with the chart's bars and the settings: the platform-neutral half,
        // shared with the other .NET indicators (tools/indicatorV3/calc/TLADeView.cs). OnRender reads the lists it finds.
        private readonly TLADe.Calc.TerminalView _v = new TLADe.Calc.TerminalView();
        private volatile List<TLADe.Calc.Bar5> _bars5;               // the last 5m bars handed to the calculations
        private volatile List<TLADe.Calc.Bar5> _daily;               // the daily series handed with them
        private volatile string _status = "";
        private volatile string _apiNote = "";                        // the last API error while an older payload stays on the chart
        private System.Threading.Timer _fetchTimer;
        private static readonly int[] RgbPreEu = { 251, 191, 36 }, RgbPre = { 168, 85, 247 }, RgbPa = { 156, 163, 175 };   // #fbbf24 #a855f7 #9ca3af
        private static readonly int[] RgbBoBull = { 34, 197, 94 }, RgbBoBear = { 239, 68, 68 };                 // #22c55e / #ef4444
        private static readonly int[] RgbAsia = { 255, 152, 0 }, RgbEu = { 38, 166, 154 }, RgbUs = { 41, 98, 255 }; // #FF9800 #26A69A #2962FF

        private string IdentText { get { return _apiNote == "" ? _v.Ident : _v.Ident + " | API: " + _apiNote; } }

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "TLADe Terminal 1.0.0 — the TLADe terminal on your chart: GEX column TOT/NET, GEX levels, Analysis column with Hold/Break, H1 lines.";
                Name = "TLADe Terminal";
                Calculate = Calculate.OnBarClose;
                IsOverlay = true;
                DisplayInDataBox = false;
                DrawOnPricePanel = true;
                PaintPriceMarkers = false;
                IsSuspendedWhileInactive = true;
                AutoFetch = true;
                ApiKey = "";
                // No override: the indicator reads indicatorData ?v=3 with the API key (deployed 6/12/2026).
                PayloadOverride = "";
                View = TLADeTerminalView.TotalGex;
                // The terminal's defaults: analysisLevels.DEFAULT_LEVEL_COUNT, levelRange 'em', ChartSection's legend all on.
                LevelCount = 6;
                LevelRange = TLADeLevelRange.ExpectedMove;
                ShowZeroGamma = true; ShowMaxPain = true; ShowDeltaFlip = true; ShowVolBands = true; ShowEm = true; ShowCallWalls = true; ShowPutWalls = true;
                ShowCharmMagnet = true;   // ChartSection showCharmMagnet: on by default
                ShowDayRange = true;      // ChartSection showDayRange: on by default (Stefano, 18/11/2026)
                GexColumnWidth = 140;
                AnalysisColumnWidth = 190;
                ShowLevelLines = true;
                ShowWorldlines = true;
                // Off by default: the GEX view and the H1 lines are the indicator; the rest is the trader's choice (Stefano, 4/12/2026).
                ShowBreakouts = false;
                ShowFvg = false;
                ShowSessionAvwap = false;
                ShowSessionBoxes = false;
                ShowPaLevels = false;
            }
            else if (State == State.Configure)
            {
                // The terminal computes the H1 lines on 5m bars whatever the chart's timeframe (ChartSection baseCandles5m).
                AddDataSeries(BarsPeriodType.Minute, 5);
                // The daily breakouts read a daily series of a year, as the terminal (fetchDailyCandles: IB or Yahoo, 1y).
                AddDataSeries(Instrument.FullName, new BarsPeriod { BarsPeriodType = BarsPeriodType.Day, Value = 1 }, 260, null, null);
            }
            else if (State == State.DataLoaded)
            {
                StartSource();
            }
            else if (State == State.Terminated)
            {
                if (_fetchTimer != null) { _fetchTimer.Dispose(); _fetchTimer = null; }
            }
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 1) return;
            bool wl = ShowWorldlines, st = ShowBreakouts || ShowFvg || ShowSessionAvwap || ShowSessionBoxes || ShowPaLevels;
            // Historical: once, on the last CLOSED loaded bar — with OnBarClose NinjaTrader never processes the last one,
            // still forming, so Count - 2. Then at every 5m close (Calculate.OnBarClose).
            if (State == State.Historical && CurrentBars[1] < BarsArray[1].Count - 2) return;
            var tz = NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo;
            var epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var all = new List<TLADe.Calc.Bar5>();
            for (int i = 0; i <= CurrentBars[1]; i++)
            {
                // NinjaTrader stamps a bar with its END time in the platform's time zone; the terminal with its START, UTC.
                DateTime endUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(BarsArray[1].GetTime(i), DateTimeKind.Unspecified), tz);
                long t = (long)(endUtc - epoch).TotalMilliseconds - 300000L;
                all.Add(new TLADe.Calc.Bar5(t, BarsArray[1].GetOpen(i), BarsArray[1].GetHigh(i), BarsArray[1].GetLow(i), BarsArray[1].GetClose(i), BarsArray[1].GetVolume(i)));
            }
            if (all.Count == 0) return;
            var bars = TLADe.Calc.TerminalView.LastDays(all, 5);
            // The daily series: one bar per trading day, the last one still forming (detectBO skips it). Its time is
            // 00:00 ET of its trading day, as Yahoo stamps the terminal's daily bars (05:00 UTC in winter): the weeks of
            // PWH/PWL group by that ET date, and the daily breakout's ray starts there. Always read: the Hold/Break's
            // confluences use the daily breakouts and PDH/PDL/PWH/PWL even when they are not drawn.
            var daily = new List<TLADe.Calc.Bar5>();
            for (int i = 0; i < BarsArray[2].Count; i++)
                daily.Add(new TLADe.Calc.Bar5(TLADe.Calc.TerminalView.MidnightEtMs(BarsArray[2].GetTime(i).Date), BarsArray[2].GetOpen(i), BarsArray[2].GetHigh(i), BarsArray[2].GetLow(i), BarsArray[2].GetClose(i), BarsArray[2].GetVolume(i)));
            // The levels and the Analysis column: the price now, the range traded since the snapshot and the day's range.
            _daily = daily;
            _bars5 = bars;
            Recompute();
            // PDH/PDL/PWH/PWL read the clock, as the terminal reads Date.now().
            _v.ComputeStructures(bars, daily, (long)(DateTime.UtcNow - epoch).TotalMilliseconds, wl, st);
        }

        // ── Loading ───────────────────────────────────────────────────────────────────────────────────────
        // The source: the override when there is one (a file path, or the JSON itself), else the TLADe API with the key.
        private void StartSource()
        {
            string ov = (PayloadOverride ?? "").Trim();
            if (ov.Length > 0)
            {
                try { Apply(ov.StartsWith("{") ? ov : File.ReadAllText(ov), "override"); }
                catch (Exception e) { _status = "override not read: " + e.Message; }
                return;
            }
            if (!AutoFetch) { _status = "no data: set the API key, or a payload override"; return; }
            if (string.IsNullOrWhiteSpace(ApiKey)) { _status = "no API key (TLADe terminal > API key)"; return; }
            string ticker = TLADe.Calc.TerminalView.TickerOf(Instrument.MasterInstrument.Name);
            if (ticker == null) { _status = "TLADe levels exist for ES / MES (SPX) and NQ / MNQ (NDX)"; return; }
            _status = "loading " + ticker + "...";
            _fetchTimer = new System.Threading.Timer(_ => Fetch(ticker), null, 0, TLADe.Calc.TerminalView.FetchEverySec * 1000);
        }

        private void Fetch(string ticker)
        {
            string err;
            string json = TLADe.Calc.TerminalView.Fetch(ticker, ApiKey, out err);
            if (json != null) { Apply(json, "api"); return; }
            // The last payload read stays on the chart; the error is said, not hidden.
            if (_v.Payload == null) _status = "API: " + err; else _apiNote = err;
        }

        // A payload arrived: the payload's own lists, then the levels computed again. The same publication is not re-applied.
        private void Apply(string json, string from)
        {
            string r = _v.Apply(json);
            if (r == "same") { _apiNote = ""; _status = ""; return; }
            if (r != null) { _status = r; return; }
            _apiNote = "";
            _status = "";
            Recompute();
            // A payload that arrives after the bars (the API answers later): its Expected Move draws the H1 lines now.
            var bars = _bars5;
            if (bars != null && bars.Count > 0) _v.ComputeStructures(bars, null, 0, ShowWorldlines, false);
            if (from == "api") ForceRefresh();
        }

        // The terminal's chart and analysis for the payload, the chart's bars and the settings (TLADeView.cs, TLADeLevels.cs);
        // the Hold/Break moved as the terminal moves it (TLADeHoldBreak.cs), with the daily series and the clock.
        private void Recompute()
        {
            double? range = LevelRange == TLADeLevelRange.Pct3 ? 3 : LevelRange == TLADeLevelRange.Pct5 ? 5 : LevelRange == TLADeLevelRange.Pct8 ? 8 : LevelRange == TLADeLevelRange.Pct10 ? 10 : (double?)null;
            _v.Recompute(_bars5, new TLADe.Calc.ViewSettings
            {
                NetView = View == TLADeTerminalView.NetGex,
                LevelCount = LevelCount,
                RangePct = range,
                Visibility = new TLADe.Calc.LevelVisibility { ZeroGamma = ShowZeroGamma, MaxPain = ShowMaxPain, DeltaFlip = ShowDeltaFlip, VolBands = ShowVolBands, Em = ShowEm, CallWall = ShowCallWalls, PutWall = ShowPutWalls },
            }, _daily, (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds);
        }
        // ── Rendering helpers ─────────────────────────────────────────────────────────────────────────────
        private readonly List<IDisposable> _frame = new List<IDisposable>();
        private SharpDX.DirectWrite.TextFormat _font;

        private SharpDX.Direct2D1.SolidColorBrush Brush(int[] rgb, double a)
        {
            var b = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget,
                new SharpDX.Color4(rgb[0] / 255f, rgb[1] / 255f, rgb[2] / 255f, (float)Math.Max(0, Math.Min(1, a))));
            _frame.Add(b);
            return b;
        }

        private float TextW(string t, SharpDX.DirectWrite.TextFormat font = null)
        {
            if (string.IsNullOrEmpty(t)) return 0;
            using (var l = new SharpDX.DirectWrite.TextLayout(NinjaTrader.Core.Globals.DirectWriteFactory, t, font ?? _font, 2000, 50))
                return l.Metrics.WidthIncludingTrailingWhitespace;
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

        private void Text(string t, float x, float y, bool right, int[] rgb, double a = 1, SharpDX.DirectWrite.TextFormat font = null)
        {
            if (string.IsNullOrEmpty(t)) return;
            using (var l = new SharpDX.DirectWrite.TextLayout(NinjaTrader.Core.Globals.DirectWriteFactory, t, font ?? _font, 2000, 50))
            {
                float w = l.Metrics.WidthIncludingTrailingWhitespace, h = l.Metrics.Height;
                RenderTarget.DrawTextLayout(new SharpDX.Vector2(right ? x - w : x, y - h / 2), l, Brush(rgb, a));
            }
        }

        private void Fill(float x, float y, float w, float h, int[] rgb, double a)
        { RenderTarget.FillRectangle(new SharpDX.RectangleF(x, y, w, h), Brush(rgb, a)); }

        private void Stroke(float x, float y, float w, float h, int[] rgb, double a, SharpDX.Direct2D1.StrokeStyle style = null)
        {
            var r = new SharpDX.RectangleF(x, y, w, h);
            if (style != null) RenderTarget.DrawRectangle(r, Brush(rgb, a), 1f, style); else RenderTarget.DrawRectangle(r, Brush(rgb, a), 1f);
        }

        private void Line(float x0, float y0, float x1, float y1, int[] rgb, double a, float width, SharpDX.Direct2D1.StrokeStyle style = null)
        {
            var p0 = new SharpDX.Vector2(x0, y0); var p1 = new SharpDX.Vector2(x1, y1);
            if (style != null) RenderTarget.DrawLine(p0, p1, Brush(rgb, a), width, style); else RenderTarget.DrawLine(p0, p1, Brush(rgb, a), width);
        }

        private SharpDX.Direct2D1.StrokeStyle Dash(float on, float off)
        {
            var s = new SharpDX.Direct2D1.StrokeStyle(NinjaTrader.Core.Globals.D2DFactory,
                new SharpDX.Direct2D1.StrokeStyleProperties { DashStyle = SharpDX.Direct2D1.DashStyle.Custom }, new[] { on, off });
            _frame.Add(s);
            return s;
        }

        // LWChart.tsx columnBadge: a dark rounded tag in the column's top corner; each word in its bars' colour.
        private void Badge(float w, string text, int[] rgb, bool rightSide, float y = 4)
        {
            float pad = 5, h = 15, total = TextW(text) + pad * 2;
            float x = rightSide ? w - total - 10 : 10;
            var rr = new SharpDX.Direct2D1.RoundedRectangle { Rect = new SharpDX.RectangleF(x + 0.5f, y + 0.5f, total, h), RadiusX = 3, RadiusY = 3 };
            RenderTarget.FillRoundedRectangle(rr, Brush(new[] { 15, 23, 42 }, 0.9));
            RenderTarget.DrawRoundedRectangle(rr, Brush(new[] { 100, 116, 139 }, 0.55), 1f);
            Text(text, x + pad, y + h / 2 + 1, false, rgb);
        }

        private static string Fmt(double p) { return TLADe.Calc.TerminalView.Fmt(p); }

        // ── OnRender ──────────────────────────────────────────────────────────────────────────────────────
        protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
        {
            base.OnRender(chartControl, chartScale);
            if (RenderTarget == null || ChartPanel == null) return;
            var oldAA = RenderTarget.AntialiasMode;
            var oldTx = RenderTarget.Transform;
            _font = new SharpDX.DirectWrite.TextFormat(NinjaTrader.Core.Globals.DirectWriteFactory, "Segoe UI",
                SharpDX.DirectWrite.FontWeight.Bold, SharpDX.DirectWrite.FontStyle.Normal, 11f);
            try
            {
                float panelX = ChartPanel.X, panelY = ChartPanel.Y, panelW = ChartPanel.W, H = ChartPanel.H;
                float gexW = GexColumnWidth, anaW = AnalysisColumnWidth;
                float gexX = panelX, anaX = panelX + panelW - anaW;   // GEX column on the left, Analysis on the right (LWChart.tsx:6120, :6243)
                Func<double, float> Y = price => (float)(chartScale.GetYByValue(price) - panelY);   // panel-relative, as the canvas

                if (!string.IsNullOrEmpty(_status) || _v.Profile.Count == 0)
                {
                    RenderTarget.Transform = SharpDX.Matrix3x2.Translation(panelX, panelY);
                    Text("TLADe v3: " + (_status == "" ? "no profile" : _status), 10, 14, false, RgbDown);
                    return;
                }

                // The Quantum field (TOT GEX view): shade and glow under the level lines, the mass labels over them.
                float chartW = anaX - (gexX + gexW);
                if (View == TLADeTerminalView.TotalGex)
                {
                    RenderTarget.Transform = SharpDX.Matrix3x2.Translation(gexX + gexW, panelY);
                    DrawField(chartW, H, Y, false);
                }

                // The FVG boxes under everything (FVGBoxPrimitive zOrder 'bottom').
                RenderTarget.Transform = SharpDX.Matrix3x2.Translation(panelX, panelY);
                if (ShowSessionBoxes) DrawSessionBoxes(chartControl, gexW, anaX - panelX, H, Y);
                if (ShowFvg) DrawFvg(chartControl, gexW, anaX - panelX, H, Y);

                // The chart's level lines across the price panel, up to the Analysis column, in their colour and style.
                RenderTarget.Transform = SharpDX.Matrix3x2.Translation(panelX, panelY);
                var dashed = Dash(4, 4);
                if (ShowLevelLines)
                    foreach (var l in _v.Loaded)
                    {
                        float y = Y(l.Price);
                        if (y < 0 || y > H) continue;
                        Line(gexW, (float)Math.Round(y) + 0.5f, anaX - panelX, (float)Math.Round(y) + 0.5f, l.Rgb, 1, l.Width, l.Dashed ? dashed : null);
                    }
                // LWChart.tsx's own price lines beside the levels: the Charm Magnet (orange, 2px, solid) and Day High / Day Low
                // (dotted 1px, bull and bear colours). Titled on the left axis like the levels; they are not level lines, so
                // they do not continue across the two columns.
                var dayLines = new List<TLADe.Calc.ViewLevel>();
                var cmLine = _v.CharmMagnet;
                if (ShowCharmMagnet && cmLine != null)
                {
                    dayLines.Add(cmLine);
                    float y = Y(cmLine.Price);
                    if (y >= 0 && y <= H) Line(gexW, (float)Math.Round(y) + 0.5f, anaX - panelX, (float)Math.Round(y) + 0.5f, cmLine.Rgb, 1, cmLine.Width);
                }
                var dr = _v.DayRange;
                if (ShowDayRange && dr != null)
                {
                    var dotted = Dash(1, 1);
                    foreach (var l in new[] { new TLADe.Calc.ViewLevel { Price = dr[0], Title = "Day High", Rgb = RgbBull, Width = 1 },
                                              new TLADe.Calc.ViewLevel { Price = dr[1], Title = "Day Low", Rgb = RgbBear, Width = 1 } })
                    {
                        dayLines.Add(l);
                        float y = Y(l.Price);
                        if (y < 0 || y > H) continue;
                        Line(gexW, (float)Math.Round(y) + 0.5f, anaX - panelX, (float)Math.Round(y) + 0.5f, l.Rgb, 1, 1f, dotted);
                    }
                }

                RenderTarget.Transform = SharpDX.Matrix3x2.Translation(panelX, panelY);
                if (ShowSessionAvwap) DrawSessionAvwap(chartControl, gexW, anaX - panelX, H, Y);
                if (ShowPaLevels) DrawPaLevels(chartControl, gexW, anaX - panelX, H, Y);
                if (ShowBreakouts) DrawBreakouts(chartControl, gexW, anaX - panelX, H, Y);

                if (ShowWorldlines)
                {
                    RenderTarget.Transform = SharpDX.Matrix3x2.Translation(panelX, panelY);
                    DrawWorldlines(chartControl, gexW, anaX - panelX, H, Y);
                }

                if (View == TLADeTerminalView.TotalGex)
                {
                    RenderTarget.Transform = SharpDX.Matrix3x2.Translation(gexX + gexW, panelY);
                    DrawField(chartW, H, Y, true);
                }

                // The titles, as the terminal's left price axis shows them: the price on a plate of the line's colour,
                // then the title ("CW 2", "VL · Max PW", "Max CW !S!"), on top of everything in the chart.
                if (ShowLevelLines || dayLines.Count > 0)
                {
                    RenderTarget.Transform = SharpDX.Matrix3x2.Translation(gexX + gexW, panelY);
                    // Two lines a few cents apart (ZG 7393.23 and DF 7393.53) would print their plates one over the other:
                    // as the terminal's price axis, a plate that would overlap the one above it moves down to clear it.
                    var shown = new List<KeyValuePair<float, TLADe.Calc.ViewLevel>>();
                    foreach (var l in (ShowLevelLines ? _v.Loaded : new List<TLADe.Calc.ViewLevel>()).Concat(dayLines)) { float y0 = Y(l.Price); if (y0 >= 0 && y0 <= H) shown.Add(new KeyValuePair<float, TLADe.Calc.ViewLevel>(y0, l)); }
                    shown.Sort((p1, p2) => p1.Key.CompareTo(p2.Key));
                    float last = float.NegativeInfinity;
                    foreach (var kv in shown)
                    {
                        var l = kv.Value;
                        float y = Math.Max(kv.Key, last + 16);
                        last = y;
                        // Dark text on a light plate, white on a dark one (as LightweightCharts picks its label text).
                        int[] ink = (0.299 * l.Rgb[0] + 0.587 * l.Rgb[1] + 0.114 * l.Rgb[2]) > 160 ? new[] { 10, 14, 23 } : new[] { 255, 255, 255 };
                        // The price axis label of a LightweightCharts price line: always two decimals ("Day High 7331.00").
                        string price = (Math.Round(l.Price * 100) / 100).ToString("0.00", CultureInfo.InvariantCulture);
                        float pw = TextW(price) + 8, tw = TextW(l.Title) + 8, h = 15;
                        Fill(2, y - h / 2, pw, h, l.Rgb, 1);
                        Text(price, 6, y, false, ink);
                        Fill(2 + pw + 2, y - h / 2, tw, h, l.Rgb, 1);
                        Text(l.Title, 2 + pw + 6, y, false, ink);
                    }
                }

                // The two columns: an opaque ground (no candles behind, as on the terminal's own canvases) and the
                // level lines continuing across them, thin and light (openColumn: alpha .55).
                foreach (var col in new[] { new[] { anaX, anaW }, new[] { gexX, gexW } })
                {
                    RenderTarget.Transform = SharpDX.Matrix3x2.Translation(col[0], panelY);
                    Fill(0, 0, col[1], H, new[] { 10, 14, 23 }, 1);
                    float edge = col[0] == gexX ? col[1] - 0.5f : 0.5f;   // the border on the chart's side
                    Line(edge, 0, edge, H, new[] { 51, 65, 85 }, 1, 1f);
                    foreach (var l in _v.Loaded)
                    {
                        float y = Y(l.Price);
                        if (y < 0 || y > H) continue;
                        Line(0, (float)Math.Round(y) + 0.5f, col[1], (float)Math.Round(y) + 0.5f, l.Rgb, 0.55, l.Width);
                    }
                }

                RenderTarget.AntialiasMode = SharpDX.Direct2D1.AntialiasMode.Aliased;
                RenderTarget.Transform = SharpDX.Matrix3x2.Translation(anaX, panelY);
                DrawAnalysis(anaW, H, Y);
                RenderTarget.Transform = SharpDX.Matrix3x2.Translation(gexX, panelY);
                DrawGex(gexW, H, Y);
            }
            finally
            {
                RenderTarget.Transform = oldTx;
                RenderTarget.AntialiasMode = oldAA;
                foreach (var d in _frame) d.Dispose();
                _frame.Clear();
                _font.Dispose();
            }
        }

        // LWChart.tsx worldline effect: colour bull/bear, alpha by intensity (STRONG .95, REGULAR .75, WEAK .5; dead .55),
        // width by intensity (3/2/1), dashed when dead. A live line: AvwapLabelPrimitive's dotted ray from its last point
        // to "H1 <value> check point" at the chart's right edge, and the dot on its last point (pulsing on the terminal).
        // Its holds (findWorldlineHolds): ▲ green 4 ticks under the low for a long line, ▼ red over the high for a short
        // one (ChartSection.tsx rev-hold). x0..x1: the chart between the two columns, panel-relative.
        private void DrawWorldlines(ChartControl cc, float x0, float x1, float H, Func<double, float> Y)
        {
            var list = _v.Wl;
            if (list == null || list.Count == 0 || ChartBars == null) return;
            Func<long, float> X = ms => X5(cc, ms);
            long firstVisible = FirstVisibleMs();
            int[] bull = RgbBull, bear = RgbBear;

            RenderTarget.PushAxisAlignedClip(new SharpDX.RectangleF(x0, 0, x1 - x0, H), SharpDX.Direct2D1.AntialiasMode.PerPrimitive);
            try
            {
                using (var lab = new SharpDX.DirectWrite.TextFormat(NinjaTrader.Core.Globals.DirectWriteFactory, "Consolas", SharpDX.DirectWrite.FontWeight.Bold, SharpDX.DirectWrite.FontStyle.Normal, 10f))
                using (var mark = new SharpDX.DirectWrite.TextFormat(NinjaTrader.Core.Globals.DirectWriteFactory, "Segoe UI Symbol", SharpDX.DirectWrite.FontWeight.Normal, SharpDX.DirectWrite.FontStyle.Normal, 10f))
                    foreach (var w in list)
                    {
                        int[] rgb = w.Bull ? bull : bear;
                        double alpha = !w.Alive ? 0.55 : w.Intensity == "STRONG" ? 0.95 : w.Intensity == "REGULAR" ? 0.75 : 0.50;
                        float width = w.Intensity == "STRONG" ? 3 : w.Intensity == "REGULAR" ? 2 : 1;
                        var pts = new List<SharpDX.Vector2>();
                        for (int k = 0; k < w.Series.Count; k++)
                        {
                            var p = w.Series[k];
                            if (p.Ts < firstVisible && !(k + 1 < w.Series.Count && w.Series[k + 1].Ts >= firstVisible)) continue;
                            pts.Add(new SharpDX.Vector2(X(p.Ts), Y(p.Value)));
                        }
                        // LightweightCharts LineStyle.Dashed: dashes of twice the width (Direct2D counts them in widths).
                        Polyline(pts, rgb, alpha, width, w.Alive ? null : Dash(2, 2));
                        if (!w.Alive || w.Series.Count == 0) continue;

                        var last = w.Series[w.Series.Count - 1];
                        float ax = X(last.Ts), ay = Y(last.Value);
                        if (ay >= 0 && ay <= H)
                        {
                            if (ax >= x0 && ax <= x1)
                            {
                                RenderTarget.FillEllipse(new SharpDX.Direct2D1.Ellipse(new SharpDX.Vector2(ax, ay), 6, 6), Brush(rgb, 0.25));
                                RenderTarget.FillEllipse(new SharpDX.Direct2D1.Ellipse(new SharpDX.Vector2(ax, ay), 3, 3), Brush(rgb, 1));
                            }
                            EdgeLabel("H1 " + last.Value.ToString("0.00", CultureInfo.InvariantCulture) + " check point", ax, ay, rgb, x0, x1, lab);
                        }
                        foreach (var h in w.Holds)
                        {
                            float hx = X(h.Ts);
                            if (hx < x0 || hx > x1) continue;
                            float hy = w.Bull ? Y(h.Low - 4 * TickSize) : Y(h.High + 4 * TickSize);
                            using (var l = new SharpDX.DirectWrite.TextLayout(NinjaTrader.Core.Globals.DirectWriteFactory, w.Bull ? "▲" : "▼", mark, 50, 20))
                                RenderTarget.DrawTextLayout(new SharpDX.Vector2(hx - l.Metrics.Width / 2, hy - l.Metrics.Height / 2), l, Brush(w.Bull ? RgbUp : RgbDown, 1));
                        }
                    }
            }
            finally { RenderTarget.PopAxisAlignedClip(); }
        }

        // ── Shared by the chart drawings ──────────────────────────────────────────────────────────────────
        // x of a 5m bar given its START time (Unix ms): NinjaTrader stamps the bar with its end time, in the platform's zone.
        private float X5(ChartControl cc, long startMs)
        {
            var epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            return (float)(cc.GetXByTime(TimeZoneInfo.ConvertTimeFromUtc(epoch.AddMilliseconds(startMs + 300000L), NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo)) - ChartPanel.X);
        }

        // An hour before the first visible bar, Unix ms: points older than this are not drawn.
        private long FirstVisibleMs()
        {
            var epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var tz = NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo;
            return (long)(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(ChartBars.Bars.GetTime(Math.Max(0, ChartBars.FromIndex)), DateTimeKind.Unspecified), tz) - epoch).TotalMilliseconds - 3600000L;
        }

        private void Polyline(List<SharpDX.Vector2> pts, int[] rgb, double alpha, float width, SharpDX.Direct2D1.StrokeStyle style)
        {
            if (pts.Count < 2) return;
            using (var geo = new SharpDX.Direct2D1.PathGeometry(NinjaTrader.Core.Globals.D2DFactory))
            {
                using (var sink = geo.Open())
                {
                    sink.BeginFigure(pts[0], SharpDX.Direct2D1.FigureBegin.Hollow);
                    sink.AddLines(pts.Skip(1).ToArray());
                    sink.EndFigure(SharpDX.Direct2D1.FigureEnd.Open);
                    sink.Close();
                }
                if (style == null) RenderTarget.DrawGeometry(geo, Brush(rgb, alpha), width);
                else RenderTarget.DrawGeometry(geo, Brush(rgb, alpha), width, style);
            }
        }

        // AvwapLabelPrimitive: from the last point a dotted ray (2,3) at alpha .7 to the label at the chart's right edge;
        // with no room, the label right after the point, kept inside the chart.
        private void EdgeLabel(string text, float ax, float ay, int[] rgb, float x0, float x1, SharpDX.DirectWrite.TextFormat font)
        {
            float lw = TextW(text, font), pad = 6, lineEnd = x1 - lw - pad * 2;
            float from = Math.Max(ax, x0);
            if (lineEnd > from)
            {
                Line(from, ay, lineEnd, ay, rgb, 0.7, 1f, Dash(2, 3));
                Text(text, lineEnd + pad, ay, false, rgb, 1, font);
            }
            else
                Text(text, Math.Max(x0, Math.Min(from + pad, x1 - lw - pad)), ay, false, rgb, 1, font);
        }

        private SharpDX.DirectWrite.TextFormat Mono(float size)
        {
            var f = new SharpDX.DirectWrite.TextFormat(NinjaTrader.Core.Globals.DirectWriteFactory, "Consolas", SharpDX.DirectWrite.FontWeight.Bold, SharpDX.DirectWrite.FontStyle.Normal, size);
            _frame.Add(f);
            return f;
        }

        // LWChart.tsx session AVWAP: four line series of width 2 — Asia #FF9800, EU #26A69A, US and US PD #2962FF — and
        // their labels ("Asia 7345.12", AvwapLabelPrimitive) from the last point to the right edge.
        private void DrawSessionAvwap(ChartControl cc, float x0, float x1, float H, Func<double, float> Y)
        {
            var av = _v.Av;
            if (av == null || ChartBars == null) return;
            long firstVisible = FirstVisibleMs();
            var lab = Mono(10);
            RenderTarget.PushAxisAlignedClip(new SharpDX.RectangleF(x0, 0, x1 - x0, H), SharpDX.Direct2D1.AntialiasMode.PerPrimitive);
            try
            {
                foreach (var cur in new[] { Tuple.Create(av.Asia, RgbAsia, "Asia"), Tuple.Create(av.Eu, RgbEu, "EU"), Tuple.Create(av.Us, RgbUs, "US"), Tuple.Create(av.Prev, RgbUs, "US PD") })
                {
                    var s = cur.Item1;
                    if (s.Count == 0) continue;
                    var pts = new List<SharpDX.Vector2>();
                    for (int k = 0; k < s.Count; k++)
                    {
                        long ms = s[k].T * 1000L;
                        if (ms < firstVisible && !(k + 1 < s.Count && s[k + 1].T * 1000L >= firstVisible)) continue;
                        pts.Add(new SharpDX.Vector2(X5(cc, ms), Y(s[k].V)));
                    }
                    Polyline(pts, cur.Item2, 1, 2, null);
                    var last = s[s.Count - 1];
                    float ay = Y(last.V);
                    if (ay >= 0 && ay <= H)
                        EdgeLabel(cur.Item3 + " " + last.V.ToString("0.00", CultureInfo.InvariantCulture), X5(cc, last.T * 1000L), ay, cur.Item2, x0, x1, lab);
                }
            }
            finally { RenderTarget.PopAxisAlignedClip(); }
        }

        // LWChart.tsx breakout rays (LevelRayPrimitive, setBosItems): from the bar that made the level to the label at the
        // right edge, solid, width 1, alpha .9, green long / red short; the label "▲ BO L H1 +FVG 7339.25" (▲ H1, ▲▲ H4,
        // ▲▲▲ D) on a dark plate. An anchor left of the chart starts the ray at the left edge.
        private void DrawBreakouts(ChartControl cc, float x0, float x1, float H, Func<double, float> Y)
        {
            var list = _v.Bo;
            if (list == null || list.Count == 0 || ChartBars == null) return;
            var lab = Mono(10);
            foreach (var bo in list)
            {
                float y = Y(bo.Price);
                if (y < 0 || y > H) continue;
                float ax = Math.Max(x0, X5(cc, bo.Time));
                if (ax >= x1 - 4) continue;
                string tri = new string(bo.Bull ? '▲' : '▼', bo.Tf == "D" ? 3 : bo.Tf == "H4" ? 2 : 1);
                string text = tri + " BO " + (bo.Bull ? "L" : "S") + " " + bo.Tf + (bo.HasFvg ? " +FVG" : "") + " " + bo.Price.ToString("0.00", CultureInfo.InvariantCulture);
                LevelRay(text, ax, y, bo.Bull ? RgbBoBull : RgbBoBear, x1, lab);
            }
        }

        // LevelRayPrimitive: solid ray, width 1, alpha .9, from the anchor to the label at the right edge, the label on a
        // dark plate (rgba 13,17,23,.85) in the line's colour. No room for both: nothing.
        private void LevelRay(string text, float ax, float y, int[] rgb, float x1, SharpDX.DirectWrite.TextFormat lab)
        {
            float lw = TextW(text, lab), pad = 6, lineEnd = x1 - lw - pad * 2;
            if (lineEnd <= ax) return;
            Line(ax, y, lineEnd, y, rgb, 0.9, 1f);
            Fill(lineEnd + pad / 2, y - 8, lw + pad, 16, new[] { 13, 17, 23 }, 0.85);
            Text(text, lineEnd + pad, y, false, rgb, 1, lab);
        }

        // LWChart.tsx PA rays: "PDH 7400.25" in #9ca3af, from the previous day's (week's) bar; the line style is the
        // terminal user's level style, solid by default.
        private void DrawPaLevels(ChartControl cc, float x0, float x1, float H, Func<double, float> Y)
        {
            var list = _v.Pa;
            if (list == null || list.Count == 0 || ChartBars == null) return;
            var lab = Mono(10);
            foreach (var l in list)
            {
                if (l.AnchorSec == null || l.AnchorSec.Value <= 0) continue;
                float y = Y(l.Price);
                if (y < 0 || y > H) continue;
                float ax = Math.Max(x0, X5(cc, l.AnchorSec.Value * 1000L));
                if (ax >= x1 - 4) continue;
                LevelRay(l.Label + " " + l.Price.ToString("0.00", CultureInfo.InvariantCulture), ax, y, RgbPa, x1, lab);
            }
        }

        // LWChart.tsx SessionBoxPrimitive: from the session's first bar to its last, fill .10, dashed border (3,3) .6, the
        // session's name in 9px at the top right, alpha .8. Asia #FF9800, PreEU #fbbf24, EU #26A69A, Pre #a855f7, US #2962FF.
        private void DrawSessionBoxes(ChartControl cc, float x0, float x1, float H, Func<double, float> Y)
        {
            var list = _v.Boxes;
            if (list == null || list.Count == 0 || ChartBars == null) return;
            long firstVisible = FirstVisibleMs();
            var lab = Mono(9);
            RenderTarget.PushAxisAlignedClip(new SharpDX.RectangleF(x0, 0, x1 - x0, H), SharpDX.Direct2D1.AntialiasMode.PerPrimitive);
            try
            {
                foreach (var b in list)
                {
                    if (b.End < firstVisible) continue;
                    int[] rgb = b.Session == "Asia" ? RgbAsia : b.Session == "PreEU" ? RgbPreEu : b.Session == "EU" ? RgbEu : b.Session == "Pre" ? RgbPre : RgbUs;
                    float l = X5(cc, b.Start), r = X5(cc, b.End), ya = Y(b.High), yb = Y(b.Low);
                    float left = Math.Min(l, r), right = Math.Max(l, r), top = Math.Min(ya, yb), bottom = Math.Max(ya, yb);
                    Fill(left, top, right - left, bottom - top, rgb, 0.10);
                    Stroke(left, top, right - left, bottom - top, rgb, 0.6, Dash(3, 3));
                    Text(b.Session, right - 4, top + 11, true, rgb, 0.8, lab);
                }
            }
            finally { RenderTarget.PopAxisAlignedClip(); }
        }

        // LWChart.tsx FVGBoxPrimitive: from the pattern's first bar to the last bar, fill .22 and dotted border .55 (mitigated
        // .08 / .25), "FVG H1" (·m when mitigated) in 8px at the top right.
        private void DrawFvg(ChartControl cc, float x0, float x1, float H, Func<double, float> Y)
        {
            var list = _v.Bo;
            if (list == null || list.Count == 0 || ChartBars == null) return;
            var lab = Mono(8);
            RenderTarget.PushAxisAlignedClip(new SharpDX.RectangleF(x0, 0, x1 - x0, H), SharpDX.Direct2D1.AntialiasMode.PerPrimitive);
            try
            {
                foreach (var bo in list)
                {
                    if (!bo.HasFvg || bo.FvgTop == null || bo.FvgBottom == null || bo.FvgTime == null) continue;
                    float l = X5(cc, bo.FvgTime.Value), r = X5(cc, _v.LastBarMs);
                    float ya = Y(bo.FvgTop.Value), yb = Y(bo.FvgBottom.Value);
                    float left = Math.Min(l, r), right = Math.Max(l, r), top = Math.Min(ya, yb), bottom = Math.Max(ya, yb);
                    int[] rgb = bo.Bull ? RgbBoBull : RgbBoBear;
                    Fill(left, top, right - left, bottom - top, rgb, bo.FvgMitigated ? 0.08 : 0.22);
                    Stroke(left, top, right - left, bottom - top, rgb, bo.FvgMitigated ? 0.25 : 0.55, Dash(2, 3));
                    Text("FVG " + bo.Tf + (bo.FvgMitigated ? "·m" : ""), right - 3, top + 9, true, rgb, bo.FvgMitigated ? 0.4 : 0.75, lab);
                }
            }
            finally { RenderTarget.PopAxisAlignedClip(); }
        }

        private SharpDX.Direct2D1.GradientStopCollection Stops(int[] rgb, params double[] posAlpha)
        {
            var st = new SharpDX.Direct2D1.GradientStop[posAlpha.Length / 2];
            for (int i = 0; i < st.Length; i++)
                st[i] = new SharpDX.Direct2D1.GradientStop { Position = (float)posAlpha[2 * i],
                    Color = new SharpDX.Color4(rgb[0] / 255f, rgb[1] / 255f, rgb[2] / 255f, (float)posAlpha[2 * i + 1]) };
            var c = new SharpDX.Direct2D1.GradientStopCollection(RenderTarget, st);
            _frame.Add(c);
            return c;
        }

        // LWChart.tsx QuantumRadarPrimitive: in the left 48% of the chart, per node a bar as wide as its mass, shaded from
        // its strike to its Lagrange points, a glow on the strike, and "<mass> wall|magnet" on a dark plate. Wall
        // (REPULSOR) in the call colour, magnet in the put colour. Two passes, as the terminal: field, then labels.
        private void DrawField(float W, float H, Func<double, float> Y, bool labels)
        {
            if (_v.Nodes.Count == 0) return;
            float fieldW = W * 0.48f;
            double maxMass = 0;
            foreach (var n in _v.Nodes) if (n.Mass > maxMass) maxMass = n.Mass;
            if (maxMass <= 0) return;
            if (!labels)
            {
                using (var hdr = new SharpDX.DirectWrite.TextFormat(NinjaTrader.Core.Globals.DirectWriteFactory, "Consolas",
                    SharpDX.DirectWrite.FontWeight.Bold, SharpDX.DirectWrite.FontStyle.Normal, 9f))
                {
                    float hw = TextW("Ψ QUANT", hdr);
                    Text("Ψ QUANT", fieldW * 0.45f - hw / 2, 14, false, new[] { 251, 191, 36 }, 0.18, hdr);
                }
                Line(fieldW, 0, fieldW, H, new[] { 255, 255, 255 }, 0.06, 1f, Dash(3, 6));
            }
            foreach (var n in _v.Nodes)
            {
                float yCtr = Y(n.Price);
                if (yCtr < -40 || yCtr > H + 40) continue;
                int[] rgb = n.Wall ? RgbBear : RgbBull;   // every drawn node is a loaded one: active
                double massRatio = n.Mass / maxMass;
                float barW = (float)Math.Max(12, massRatio * fieldW * 0.40), barX = fieldW * 0.5f - barW / 2;
                if (!labels)
                {
                    if (n.LagUp.HasValue && n.LagDown.HasValue)
                    {
                        float yUp = Y(n.LagUp.Value), yDown = Y(n.LagDown.Value);
                        float yA = Math.Min(yUp, yDown), bandH = Math.Max(2, Math.Abs(yDown - yUp));
                        double at = Math.Min(1, Math.Max(0, (yCtr - yA) / bandH)), peakA = 0.45;
                        var shade = new SharpDX.Direct2D1.LinearGradientBrush(RenderTarget,
                            new SharpDX.Direct2D1.LinearGradientBrushProperties { StartPoint = new SharpDX.Vector2(0, yA), EndPoint = new SharpDX.Vector2(0, yA + bandH) },
                            Stops(rgb, 0, 0, at / 2, peakA * 0.3, at, peakA, at + (1 - at) / 2, peakA * 0.3, 1, 0));
                        _frame.Add(shade);
                        RenderTarget.FillRectangle(new SharpDX.RectangleF(barX, yA, barW, bandH), shade);
                    }
                    double glowA = Math.Min(0.95, 0.40 + massRatio * 0.55 + 0.2);
                    float ry = (float)Math.Max(3, 3 + massRatio * 3), rx = Math.Max(ry, barW * 0.6f);
                    var glow = new SharpDX.Direct2D1.RadialGradientBrush(RenderTarget,
                        new SharpDX.Direct2D1.RadialGradientBrushProperties { Center = new SharpDX.Vector2(fieldW * 0.5f, yCtr), GradientOriginOffset = new SharpDX.Vector2(0, 0), RadiusX = rx, RadiusY = ry },
                        Stops(rgb, 0, glowA, 0.45, glowA * 0.45, 1, 0));
                    _frame.Add(glow);
                    RenderTarget.FillEllipse(new SharpDX.Direct2D1.Ellipse(new SharpDX.Vector2(fieldW * 0.5f, yCtr), rx, ry), glow);
                }
                else
                {
                    string mass = n.Mass >= 1e6 ? (n.Mass / 1e6).ToString("0.0", CultureInfo.InvariantCulture) + "M"
                        : n.Mass >= 1e3 ? (n.Mass / 1e3).ToString("0", CultureInfo.InvariantCulture) + "K" : n.Mass.ToString("0", CultureInfo.InvariantCulture);
                    string role = n.Wall ? "wall" : "magnet";
                    float massPx = (float)Math.Round(10 + massRatio * 6), x = barX + barW + 5;
                    using (var fm = new SharpDX.DirectWrite.TextFormat(NinjaTrader.Core.Globals.DirectWriteFactory, "Consolas", SharpDX.DirectWrite.FontWeight.Bold, SharpDX.DirectWrite.FontStyle.Normal, massPx))
                    using (var fr = new SharpDX.DirectWrite.TextFormat(NinjaTrader.Core.Globals.DirectWriteFactory, "Consolas", SharpDX.DirectWrite.FontWeight.Bold, SharpDX.DirectWrite.FontStyle.Normal, 10f))
                    {
                        float mw = TextW(mass, fm), rw = TextW(role, fr), plateH = Math.Max(16, massPx + 5);
                        Fill(x - 3, yCtr - plateH / 2, mw + rw + 11, plateH, new[] { 10, 14, 23 }, 0.82);
                        Text(mass, x, yCtr + 0.5f, false, new[] { 255, 255, 255 }, 1, fm);
                        Text(role, x + mw + 5, yCtr + 0.5f, false, rgb, 1, fr);
                    }
                }
            }
        }

        // LWChart.tsx cpBars / netBars with fromLeft = true: the main column, left of the chart, bars from its left edge.
        // Active bars = the chart's loaded walls (golden.chart.loadedStrikes); the others slate at 40%.
        private void DrawGex(float w, float H, Func<double, float> Y)
        {
            var shown = _v.Profile.FindAll(d => { float y = Y(d.Price); return y >= -20 && y <= H + 20; });
            float bh = shown.Count > 50 ? 4 : shown.Count > 25 ? 7 : 11;
            Func<double, bool> isActive = s => _v.Active.Contains(Math.Round(s * 100) / 100);
            double max = 0;
            if (View == TLADeTerminalView.TotalGex)
            {
                foreach (var d in _v.Profile) max = Math.Max(max, Math.Max(Math.Abs(d.Call), Math.Abs(d.Put)));
                if (max <= 0) return;
                float half = Math.Max(2, bh / 2);
                foreach (var d in shown)
                {
                    float y = Y(d.Price);
                    bool active = isActive(d.Price); double aMul = active ? 1 : 0.4;
                    Action<double, float, int[]> bar = (v, top, colour) =>
                    {
                        if (v == 0) return;
                        double share = Math.Abs(v) / max; float barW = (float)Math.Max(2, share * (w - 2));
                        int[] rgb = active ? colour : RgbSlate;
                        Fill(0, top, barW, half, rgb, (0.4 + share * 0.45) * aMul);
                        Stroke(0.5f, top, barW - 0.5f, half, rgb, 0.8 * aMul);
                    };
                    bar(d.Call, y - half, RgbBear);
                    bar(d.Put, y, RgbBull);
                }
                Badge(w, "TOT GEX (C/P)", RgbBadgeText, true, BadgeTop); IdentLines(IdentText, w - 10, w - 14, BadgeTop + 26);
            }
            else
            {
                foreach (var d in _v.Profile) max = Math.Max(max, Math.Abs(d.Call + d.Put));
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
                    Fill(0, y - bh / 2, barW, bh, rgb, (0.4 + share * 0.45) * aMul);
                    Stroke(0.5f, y - bh / 2, barW, bh, rgb, 0.8 * aMul);
                }
                Badge(w, "NET GEX", RgbBadgeText, true, BadgeTop); IdentLines(IdentText, w - 10, w - 14, BadgeTop + 26);
            }
        }

        // LWChart.tsx drawAnalysisColumn.
        private void DrawAnalysis(float w, float H, Func<double, float> Y)
        {
            var dash = Dash(4, 3);
            var dots = Dash(1.5f, 3);
            int[] white = { 255, 255, 255 }, ink = { 10, 14, 23 };
            foreach (var it in _v.Items)
            {
                float ya = Y(it.Hi), yb = Y(it.Lo);
                float top = Math.Min(ya, yb), h = Math.Max(2, Math.Abs(yb - ya));
                if (top > H || top + h < 0) continue;
                bool range = it.Kind == "range" || it.Kind == "daily" || it.Kind == "pinch";
                int[] rgb = it.Kind == "range" ? RgbRange : it.Kind == "daily" ? RgbDaily : it.Kind == "pinch" ? RgbPinch
                    : it.Kind == "reclaim" || it.Kind == "sector" ? RgbDaily : it.Kind == "down" ? RgbDown : RgbUp;
                float x = range ? 3 + (it.Kind == "pinch" ? 0 : it.Kind == "range" ? 1 : 2) * (RangeLine + 3) : StagesX;
                float bw = range ? RangeLine : Math.Max(8, w - StagesX - 2);
                int? b = it.BreakPct;
                int step = b == null ? 1 : b < 45 ? 0 : b < 50 ? 1 : b < 55 ? 2 : 3;
                bool amber = it.Kind == "sector" || it.Kind == "reclaim";
                double stageFill = (amber ? new[] { 0.05, 0.08, 0.11, 0.14 } : new[] { 0.18, 0.27, 0.36, 0.45 })[step];
                Fill(x, top, bw, h, rgb, range ? 0.9 : stageFill);
                if (range) continue;
                Stroke(x + 0.5f, top + 0.5f, bw - 1, h - 1, rgb, amber ? 0.55 : 0.8, dash);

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
                            Text(l, x + 4, yy, false, white);
                            Text(r, right, yy, true, white);
                            return;
                        }
                    Text(rights[rights.Length - 1], right, yy, true, white);
                };
                if (it.Side == "mid")
                {
                    if (seen >= 26)
                    {
                        row(seenTop + 7.5f, new[] { Fmt(it.To) }, holdAt(it.BreakPct, "↓", _v.IsLevel(it.To)));
                        row(seenBot - 6.5f, new[] { Fmt(it.From) }, holdAt(it.BreakPctLo, "↑", _v.IsLevel(it.From)));
                    }
                    else if (seen >= 11) Text(Fmt(it.From) + "  –  " + Fmt(it.To), x + 4, (seenTop + seenBot) / 2 + 0.5f, false, white);
                }
                else if (seen >= 26)
                {
                    bool arrowed = Math.Abs(targetY - leaveY) >= 24;
                    if (arrowed)
                    {
                        string plain = it.BreakPct != null ? "If Break  B " + it.BreakPct + "%" : "If Break";
                        row(leaveY, new[] { plain, "If Break" }, new[] { "" });
                        float ax = (float)Math.Round(x + 4 + TextW("If Break") / 2) + 0.5f, dir = up ? -1 : 1, y0 = leaveY + dir * 8, y1 = targetY - dir * 8;
                        Line(ax, y0, ax, y1 - dir * 4, white, 0.85, 1f, dots);
                        using (var geo = new SharpDX.Direct2D1.PathGeometry(NinjaTrader.Core.Globals.D2DFactory))
                        {
                            using (var sink = geo.Open())
                            {
                                sink.BeginFigure(new SharpDX.Vector2(ax, y1), SharpDX.Direct2D1.FigureBegin.Filled);
                                sink.AddLine(new SharpDX.Vector2(ax - 3.5f, y1 - dir * 5));
                                sink.AddLine(new SharpDX.Vector2(ax + 3.5f, y1 - dir * 5));
                                sink.EndFigure(SharpDX.Direct2D1.FigureEnd.Closed);
                                sink.Close();
                            }
                            RenderTarget.FillGeometry(geo, Brush(white, 0.85));
                        }
                    }
                    else row(leaveY, new[] { brk, brkBare }, new[] { "" });
                    row(targetY, new[] { targetTxt, targetNum }, holdAt(it.BreakPctFar, up ? "↓" : "↑", _v.IsLevel(up ? it.To : it.From)));
                }
                else if (seen >= 11)
                {
                    string one = brk + "  →  " + targetNum, bare = brkBare + "  →  " + targetNum;
                    Text(TextW(one) <= room ? one : TextW(bare) <= room ? bare : targetNum, x + 4, (seenTop + seenBot) / 2 + 0.5f, false, white);
                }
            }
            Badge(w, "ANALYSIS", RgbBadgeText, false);
        }

        #region Properties
        // Never [NinjaScriptProperty] on the key or the override: those values would print in the indicator's label on the chart.
        [Display(Name = "Auto-fetch from TLADe API", Order = 1, GroupName = "TLADe connection")]
        public bool AutoFetch { get; set; }

        [Display(Name = "API key (from TLADe Terminal)", Order = 2, GroupName = "TLADe connection")]
        public string ApiKey { get; set; }

        [Display(Name = "Payload override", Description = "A v3 payload file, or the JSON itself. When set, it is used instead of the API.", Order = 3, GroupName = "TLADe connection")]
        public string PayloadOverride { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "View", Description = "TOT GEX (call / put) or NET GEX, as the terminal's two tabs", Order = 2, GroupName = "TLADe view")]
        public TLADeTerminalView View { get; set; }

        [Range(60, 600)]
        [NinjaScriptProperty]
        [Display(Name = "GEX column width", Order = 3, GroupName = "TLADe view")]
        public int GexColumnWidth { get; set; }

        [Range(100, 600)]
        [NinjaScriptProperty]
        [Display(Name = "Analysis column width", Order = 4, GroupName = "TLADe view")]
        public int AnalysisColumnWidth { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Level lines", Order = 5, GroupName = "TLADe view")]
        public bool ShowLevelLines { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "H1 displacement lines", Description = "The terminal's H1 AVWAP displacement lines (worldlines), computed on 5m bars", Order = 6, GroupName = "TLADe view")]
        public bool ShowWorldlines { get; set; }

        [Display(Name = "Breakouts", Description = "The terminal's breakouts H1/H4/D, the last long and short per timeframe", Order = 7, GroupName = "TLADe view")]
        public bool ShowBreakouts { get; set; }

        [Display(Name = "FVG boxes", Description = "The fair value gaps of those breakouts", Order = 8, GroupName = "TLADe view")]
        public bool ShowFvg { get; set; }

        [Display(Name = "Session AVWAP", Description = "Asia, EU, US and the previous day's US, on 5m bars", Order = 9, GroupName = "TLADe view")]
        public bool ShowSessionAvwap { get; set; }

        [Display(Name = "Session boxes", Description = "Asia, PreEU, EU, Pre and US ranges of each futures day, on 5m bars", Order = 10, GroupName = "TLADe view")]
        public bool ShowSessionBoxes { get; set; }

        [Display(Name = "PDH / PDL / PWH / PWL", Description = "Previous day's and previous week's high and low", Order = 11, GroupName = "TLADe view")]
        public bool ShowPaLevels { get; set; }

        // The terminal chart's own level settings (ChartSection: Levels, range, the legend's switches).
        [Range(2, 30)]
        [Display(Name = "Levels", Description = "How many GEX levels the chart loads: 2, 4, 6, 10, 16, 20 or 30 (half above the snapshot's price, half below)", Order = 1, GroupName = "TLADe levels")]
        public int LevelCount { get; set; }

        [Display(Name = "Range", Description = "Where the levels are taken from: the expected-move arena, or plus and minus a percent of the snapshot's price", Order = 2, GroupName = "TLADe levels")]
        public TLADeLevelRange LevelRange { get; set; }

        [Display(Name = "Zero Gamma", Order = 3, GroupName = "TLADe levels")]
        public bool ShowZeroGamma { get; set; }

        [Display(Name = "Max Pain", Order = 4, GroupName = "TLADe levels")]
        public bool ShowMaxPain { get; set; }

        [Display(Name = "Delta Flip", Order = 5, GroupName = "TLADe levels")]
        public bool ShowDeltaFlip { get; set; }

        [Display(Name = "Vol Bands", Order = 6, GroupName = "TLADe levels")]
        public bool ShowVolBands { get; set; }

        [Display(Name = "Expected Move", Order = 7, GroupName = "TLADe levels")]
        public bool ShowEm { get; set; }

        [Display(Name = "Call Walls", Order = 8, GroupName = "TLADe levels")]
        public bool ShowCallWalls { get; set; }

        [Display(Name = "Put Walls", Order = 9, GroupName = "TLADe levels")]
        public bool ShowPutWalls { get; set; }

        [Display(Name = "Charm Magnet", Description = "The snapshot's charm magnet line (CM), as the terminal's legend switch", Order = 10, GroupName = "TLADe levels")]
        public bool ShowCharmMagnet { get; set; }

        [Display(Name = "Day High / Low", Description = "The futures day's high and low so far, as the terminal's legend switch", Order = 11, GroupName = "TLADe levels")]
        public bool ShowDayRange { get; set; }
        #endregion
    }
}
