// TLADe Terminal 1.0.0 — Quantower — reads payload v3 (docs/PAYLOAD_V3_SPEC.md), 7 December 2026.
//
// The Quantower twin of tools/indicatorV3/atas/TLADeTerminalATAS.cs (and of the NinjaTrader and MotiveWave ones): the same
// view, the same settings, the same calculations. Everything between the payload and the picture is the shared .NET half
// (tools/indicatorV3/calc, compiled in unchanged); this file only reads Quantower's bars, runs the timer and paints with
// GDI+ on the Graphics Quantower hands to OnPaintChart.
//
// Data, as MotiveWave (ATAS's rules, with a 5-minute series of the platform's own):
//   - the 5m bars are a history request of their own (Symbol.GetHistory, 5 minutes, about 40 weekdays back), whatever
//     the chart's timeframe, only the closed ones (start + 5 minutes at or before the clock);
//   - the daily bars are those 5m bars grouped by futures day (TerminalView.DailyFrom), as ATAS: the daily breakout and
//     PWH/PWL see only the days loaded;
//   - the 5m drawings (H1 lines and the structures) stay off on a chart whose candles are longer than 5 minutes, with
//     ATAS's notice (the chart's median gap between candle starts, as ATAS measures it), and on a chart that shows only
//     the regular session, or when the 5m history itself came without the Globex hours, each with its own notice.
// Painting: all of it in OnPaintChart, in ATAS's order, by a painter (TLADeQtPainter) that knows only System.Drawing and
// two coordinate functions, so it can be run off the platform. Every clip is a Graphics.Save / IntersectClip / Restore,
// so no clip outlives the block that set it. The two columns are opaque and painted last.
// Threading: the TLADe API is called on a timer thread, the 5m history is requested on a pool thread; the calculations
// run under one lock; the painter reads only the lists the calc library replaces whole.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TLADe.Calc;
using TradingPlatform.BusinessLayer;

namespace TLADe.Quantower
{
    /// <summary>The terminal's two tabs: TOT GEX (call / put bars) and NET GEX.</summary>
    public enum TLADeQtView { TotalGex, NetGex }
    /// <summary>The terminal's level range: the expected-move arena, or plus and minus a percent of the snapshot's spot.</summary>
    public enum TLADeQtRange { ExpectedMove, Pct3, Pct5, Pct8, Pct10 }

    public class TLADeTerminalQT : Indicator
    {
        // Quantower writes the chart's legend (the symbol line, then one line per indicator) in the plot's top-left corner,
        // where the GEX column's badge sits: below it. Chosen as MotiveWave's two-row legend; to be checked on a live chart.
        private const float GexBadgeTop = 54;
        private const long FiveMs = 300000L;

        // The payload and everything computed from it: the shared half (TLADeView.cs). OnPaintChart reads the lists it finds.
        private TerminalView _v = new TerminalView();
        private readonly object _calc = new object();
        private volatile List<Bar5> _bars5;
        private volatile List<Bar5> _daily;
        private volatile string _status = "";
        private volatile string _apiNote = "";
        private volatile string _barsNote = "";
        private System.Threading.Timer _fetchTimer;
        private string _sourceKey = "", _settingsKey = "";
        private long _lastBucket = long.MinValue;
        private volatile bool _fine = true;                            // the 5m drawings can be placed on this chart

        // The 5-minute series, requested apart from the chart's own.
        private HistoricalData _h5;
        private int _h5Generation;
        private long _lastReloadMs;
        // The chart's candles, start times in Unix ms (UTC): the first one, and the last ones (for the step and the session).
        private volatile int _chartCount;
        private long _chartFirstMs = long.MinValue;
        private volatile long[] _chartTail = new long[0];

        private readonly TLADeQtPainter _painter = new TLADeQtPainter();

        // Errors into Quantower's own log (Logs\Serilog), once per message: Quantower swallows what an indicator throws.
        private readonly HashSet<string> _logged = new HashSet<string>();
        private void LogError(string where, Exception e)
        {
            string m = where + ": " + e.GetType().Name + ": " + e.Message;
            lock (_logged) { if (!_logged.Add(m)) return; }
            try { Core.Instance.Loggers.Log(new Exception("TLADe Terminal " + m, e)); } catch { }
        }

        // The clock: Quantower's own, synchronized with the server (its log: "Time was synchronized. Current offset (ms): 1090",
        // 7/12/2026). On Windows' clock the 5m bar that had just closed was still "forming" when the new one arrived, so the
        // Day Low and the H1 lines lagged a minute behind the terminal.
        private static DateTime NowUtc { get { try { return Core.Instance.TimeUtils.DateTimeUtcNow; } catch { return DateTime.UtcNow; } } }

        private string IdentText { get { return _apiNote == "" ? _v.Ident : _v.Ident + " | API: " + _apiNote; } }

        public TLADeTerminalQT() : base()
        {
            Name = "TLADe Terminal";
            Description = "TLADe Terminal 1.0.0 — the TLADe terminal on your chart: GEX column TOT/NET, GEX levels, Analysis column with Hold/Break, H1 lines.";
            SeparateWindow = false;
            OnBackGround = false;          // painted over the price bars: the columns cover them
            AllowFitAuto = false;          // the levels do not stretch the chart's price scale
            // One hidden series, as ATAS's DataSeries[0] (and the community Quantower indicator): nothing is plotted on it.
            AddLineSeries("TLADe", Color.Transparent, 1, LineStyle.Solid);
        }

        // ── Settings: the same as the ATAS indicator (names, labels, defaults, ranges, groups, order) ────────
        // Quantower lists input parameters by sort index; the groups and the descriptions are put on in Settings below.
        // TLADe connection 1..3, TLADe view 102..111, TLADe levels 201..211 (ATAS: the group's Order).
        [InputParameter("Auto-fetch from TLADe API", 1)]
        public bool AutoFetch { get; set; } = true;

        [InputParameter("API key (from TLADe Terminal)", 2)]
        public string ApiKey { get; set; } = "";

        [InputParameter("Payload override", 3)]
        public string PayloadOverride { get; set; } = "";

        [InputParameter("View", 102, variants: new object[] { "TotalGex", TLADeQtView.TotalGex, "NetGex", TLADeQtView.NetGex })]
        public TLADeQtView View { get; set; } = TLADeQtView.TotalGex;

        [InputParameter("GEX column width", 103, 60, 600, 1, 0)]
        public int GexColumnWidth { get; set; } = 140;

        [InputParameter("Analysis column width", 104, 100, 600, 1, 0)]
        public int AnalysisColumnWidth { get; set; } = 190;

        [InputParameter("Level lines", 105)]
        public bool ShowLevelLines { get; set; } = true;

        [InputParameter("H1 displacement lines", 106)]
        public bool ShowWorldlines { get; set; } = true;

        // Off by default: the GEX view and the H1 lines are the indicator; the rest is the trader's choice (Stefano, 4/12/2026).
        [InputParameter("Breakouts", 107)]
        public bool ShowBreakouts { get; set; }

        [InputParameter("FVG boxes", 108)]
        public bool ShowFvg { get; set; }

        [InputParameter("Session AVWAP", 109)]
        public bool ShowSessionAvwap { get; set; }

        [InputParameter("Session boxes", 110)]
        public bool ShowSessionBoxes { get; set; }

        [InputParameter("PDH / PDL / PWH / PWL", 111)]
        public bool ShowPaLevels { get; set; }

        // The terminal chart's own level settings (ChartSection: Levels, range, the legend's switches).
        [InputParameter("Levels", 201, 2, 30, 1, 0)]
        public int LevelCount { get; set; } = 6;

        [InputParameter("Range", 202, variants: new object[] { "ExpectedMove", TLADeQtRange.ExpectedMove, "Pct3", TLADeQtRange.Pct3, "Pct5", TLADeQtRange.Pct5, "Pct8", TLADeQtRange.Pct8, "Pct10", TLADeQtRange.Pct10 })]
        public TLADeQtRange LevelRange { get; set; } = TLADeQtRange.ExpectedMove;

        [InputParameter("Zero Gamma", 203)] public bool ShowZeroGamma { get; set; } = true;
        [InputParameter("Max Pain", 204)] public bool ShowMaxPain { get; set; } = true;
        [InputParameter("Delta Flip", 205)] public bool ShowDeltaFlip { get; set; } = true;
        [InputParameter("Vol Bands", 206)] public bool ShowVolBands { get; set; } = true;
        [InputParameter("Expected Move", 207)] public bool ShowEm { get; set; } = true;
        [InputParameter("Call Walls", 208)] public bool ShowCallWalls { get; set; } = true;
        [InputParameter("Put Walls", 209)] public bool ShowPutWalls { get; set; } = true;
        // ChartSection's legend: Charm Magnet and Day High / Low, on by default (Day High / Low: Stefano, 18/11/2026).
        [InputParameter("Charm Magnet", 210)] public bool ShowCharmMagnet { get; set; } = true;
        [InputParameter("Day High / Low", 211)] public bool ShowDayRange { get; set; } = true;

        // ATAS's descriptions, by the parameter's label.
        private static readonly Dictionary<string, string> Descriptions = new Dictionary<string, string>
        {
            { "Payload override", "A v3 payload file, or the JSON itself. When set, it is used instead of the API." },
            { "View", "TOT GEX (call / put) or NET GEX, as the terminal's two tabs" },
            { "H1 displacement lines", "The terminal's H1 AVWAP displacement lines (worldlines), computed on 5m bars" },
            { "Breakouts", "The terminal's breakouts H1/H4/D, the last long and short per timeframe" },
            { "FVG boxes", "The fair value gaps of those breakouts" },
            { "Session AVWAP", "Asia, EU, US and the previous day's US, on 5m bars" },
            { "Session boxes", "Asia, PreEU, EU, Pre and US ranges of each futures day, on 5m bars" },
            { "PDH / PDL / PWH / PWL", "Previous day's and previous week's high and low" },
            { "Levels", "How many GEX levels the chart loads: 2, 4, 6, 10, 16, 20 or 30 (half above the snapshot's price, half below)" },
            { "Range", "Where the levels are taken from: the expected-move arena, or plus and minus a percent of the snapshot's price" },
            { "Charm Magnet", "The snapshot's charm magnet line (CM), as the terminal's legend switch" },
            { "Day High / Low", "The futures day's high and low so far, as the terminal's legend switch" },
        };

        public override IList<SettingItem> Settings
        {
            get
            {
                IList<SettingItem> settings = base.Settings;
                var connection = new SettingItemSeparatorGroup("TLADe connection", 0) { DefaultExpandedState = true };
                var view = new SettingItemSeparatorGroup("TLADe view", 1) { DefaultExpandedState = true };
                var levels = new SettingItemSeparatorGroup("TLADe levels", 2) { DefaultExpandedState = true };
                var mine = new HashSet<string>(GetType().GetProperties()
                    .Select(p => p.GetCustomAttributes(typeof(InputParameterAttribute), true).OfType<InputParameterAttribute>().FirstOrDefault())
                    .Where(a => a != null).Select(a => a.Name));
                foreach (var s in settings)
                {
                    if (s == null || s.Text == null || !mine.Contains(s.Text)) continue;
                    s.SeparatorGroup = s.SortIndex < 100 ? connection : s.SortIndex < 200 ? view : levels;
                    string d;
                    if (Descriptions.TryGetValue(s.Text, out d)) s.Description = d;
                }
                return settings;
            }
            set { base.Settings = value; }
        }

        // ── Lifecycle ─────────────────────────────────────────────────────────────────────────────────────
        protected override void OnInit()
        {
            base.OnInit();
            try { ReadChart(); EnsureSource(); RequestFive(); }
            catch (Exception e) { LogError("OnInit", e); }
        }

        protected override void OnUpdate(UpdateArgs args)
        {
            // Quantower calls this for every loaded bar (HistoricalBar), then on every tick and on every new bar. The work
            // runs only when a chart candle has opened: the 5m series has its own event, this is the second trigger.
            if (args == null || args.Reason == UpdateReason.HistoricalBar) return;
            if (args.Reason != UpdateReason.NewBar && Count == _chartCount) return;
            ReadChart();
            EnsureSource();
            if (ReadBars(false)) RedrawChart();
        }

        protected override void OnSettingsUpdated()
        {
            base.OnSettingsUpdated();
            EnsureSource();
            if (_v.Payload != null) { lock (_calc) { Recompute(); Structures(); } }
            RedrawChart();
        }

        protected override void OnClear()
        {
            Stop();
            base.OnClear();
        }

        public override void Dispose()
        {
            Stop();
            _painter.Dispose();
            base.Dispose();
        }

        // Everything a Clear or a Dispose ends. A new OnInit starts from scratch: the payload is read again from its source.
        private void Stop()
        {
            if (_fetchTimer != null) { _fetchTimer.Dispose(); _fetchTimer = null; }
            DropFive();
            lock (_calc)
            {
                _sourceKey = "";
                _settingsKey = "";
                _lastBucket = long.MinValue;
                _bars5 = null;
                _daily = null;
                _status = "";
                _apiNote = "";
                _v = new TerminalView();
            }
        }

        // ── The bars ──────────────────────────────────────────────────────────────────────────────────────
        // The 5-minute history, apart from the chart's: from 40 weekdays back (the terminal's archived 5m files) to now,
        // with no session template given, and its live bars. Requested on a pool thread: GetHistory waits for the download.
        private void RequestFive()
        {
            var sym = Symbol;
            if (sym == null) return;
            int gen;
            lock (_calc) { gen = ++_h5Generation; }
            _lastReloadMs = UnixMs(NowUtc);
            DateTime from = NowUtc.Date;
            for (int weekdays = 0; weekdays < 40; )
            {
                from = from.AddDays(-1);
                if (from.DayOfWeek != DayOfWeek.Saturday && from.DayOfWeek != DayOfWeek.Sunday) weekdays++;
            }
            from = from.AddDays(-1);   // the first weekday's Globex open is the evening before
            Task.Run(() =>
            {
                try
                {
                    var agg = new HistoryAggregationTime(Period.MIN5, sym.HistoryType);
                    var h = sym.GetHistory(agg, from);
                    lock (_calc)
                    {
                        if (gen != _h5Generation || h == null) { if (h != null) h.Dispose(); return; }
                        DropFiveLocked();
                        _h5 = h;
                        h.NewHistoryItem += OnFiveBar;
                    }
                    if (ReadBars(true)) RedrawChart();
                }
                catch (Exception e) { _barsNote = "5m history not read: " + e.Message; RedrawChart(); }
            });
        }

        private void OnFiveBar(object sender, HistoryEventArgs e)
        {
            if (ReadBars(false)) RedrawChart();
        }

        private void DropFive()
        {
            lock (_calc) { _h5Generation++; DropFiveLocked(); }
        }

        private void DropFiveLocked()
        {
            var h = _h5;
            _h5 = null;
            if (h == null) return;
            try { h.NewHistoryItem -= OnFiveBar; h.Dispose(); } catch { }
        }

        // The chart's own candles: the first start (left of it nothing is drawn) and the last 2000 (the step, the session).
        private void ReadChart()
        {
            var hd = HistoricalData;
            if (hd == null) return;
            // HistoricalData's own lock (itemsLocker) is protected: the count is read once and a read that races a change
            // of the series is dropped; the next new bar reads again.
            try
            {
                int n = hd.Count;
                _chartCount = Count;
                if (n == 0) return;
                long a = UnixMs(hd[0, SeekOriginHistory.Begin].TimeLeft);
                long b = UnixMs(hd[n - 1, SeekOriginHistory.Begin].TimeLeft);
                int k = Math.Min(n, 2000);
                var tail = new long[k];
                for (int i = 0; i < k; i++) tail[i] = UnixMs(hd[n - k + i, SeekOriginHistory.Begin].TimeLeft);
                // Oldest first, whichever way the platform counts.
                if (a > b) { long t = a; a = b; b = t; Array.Reverse(tail); }
                _chartFirstMs = a;
                _chartTail = tail;
            }
            catch (Exception) { }
        }

        // The 5m series' closed bars → 5m buckets → the last 5 days and the daily bars → the calculations.
        // Returns true when something was recomputed. Without force, nothing is done until a new 5m bar has closed.
        private bool ReadBars(bool force)
        {
            lock (_calc)
            {
                var h = _h5;
                if (h == null) return false;
                long now = UnixMs(NowUtc);
                var candles = new List<Bar5>();
                try
                {
                    int n = h.Count;
                    for (int i = 0; i < n; i++)
                    {
                        var it = h[i, SeekOriginHistory.Begin] as HistoryItemBar;
                        if (it == null) continue;
                        long t = UnixMs(it.TimeLeft);
                        if (t + FiveMs > now) continue;                        // still forming
                        candles.Add(new Bar5(t, it.Open, it.High, it.Low, it.Close, it.Volume));
                    }
                }
                catch (Exception) { return false; }   // the series changed under the read (its lock is protected): the next bar reads again
                if (candles.Count == 0) return false;
                candles.Sort((p, q) => p.T.CompareTo(q.T));
                long last = candles[candles.Count - 1].T;

                // A history that does not grow live: asked again when the chart has moved 10 minutes past it (once per 5 minutes).
                var tail = _chartTail;
                if (tail.Length > 0 && tail[tail.Length - 1] > last + 2 * FiveMs && now - (last + FiveMs) > 3 * FiveMs && now - _lastReloadMs > FiveMs)
                    RequestFive();

                if (!force && last == _lastBucket && _bars5 != null) return false;

                // The chart's own step: the median gap between candle starts. Above 5 minutes a candle holds several 5m bars.
                var gaps = new List<long>();
                for (int i = Math.Max(1, tail.Length - 200); i < tail.Length; i++) gaps.Add(tail[i] - tail[i - 1]);
                gaps.Sort();
                bool fine = gaps.Count == 0 || gaps[gaps.Count / 2] <= FiveMs;

                var five = TerminalView.To5m(candles);   // already 5m bars: each is put on its 5-minute bucket, as ATAS's candles
                var bars = TerminalView.LastDays(five, 5);
                // The regular session only, on the chart or in the 5m history: the sessions, the AVWAP, the H1 lines and the
                // daily bars would be built on part of the day (MotiveWave's lesson, 7/12/2026). Read from the data, not a setting.
                bool fiveRth = RthOnly(bars.Select(x => x.T).ToArray());
                bool chartRth = !fiveRth && RthOnly(tail);
                _fine = fine && !fiveRth && !chartRth;
                _barsNote = chartRth ? "the chart is set to RTH: switch it to the full session (ETH) for the H1 lines and the structures"
                          : fiveRth ? "the 5m history has no Globex hours: the H1 lines and the structures need the full session (ETH)"
                          : fine ? "" : "the chart's candles are longer than 5 minutes: use a 1m to 5m chart for the H1 lines and the structures";

                _lastBucket = last;
                _bars5 = bars;
                _daily = TerminalView.DailyFrom(five);
                Recompute();
                Structures();
                return true;
            }
        }

        // True when bar starts spanning more than a day all fall in 09:30–16:15 ET: no Globex hour at all.
        private static bool RthOnly(long[] starts)
        {
            if (starts == null || starts.Length < 2 || starts[starts.Length - 1] - starts[0] < 26 * 3600000L) return false;
            foreach (long t in starts)
            {
                int m; string d;
                Worldlines.EtMinutes(t, out m, out d);
                if (m < 570 || m >= 975) return false;
            }
            return true;
        }

        private void Structures()
        {
            var bars = _bars5;
            if (bars == null || bars.Count == 0) return;
            bool st = _fine && (ShowBreakouts || ShowFvg || ShowSessionAvwap || ShowSessionBoxes || ShowPaLevels);
            _v.ComputeStructures(bars, _daily, UnixMs(NowUtc), _fine && ShowWorldlines, st);
        }

        private static long UnixMs(DateTime utc)
        {
            return (long)(DateTime.SpecifyKind(utc, DateTimeKind.Utc) - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        }

        private static DateTime FromUnixMs(long ms)
        {
            return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(ms);
        }

        private void RedrawChart()
        {
            try { var c = CurrentChart; if (c != null) c.RedrawBuffer(); } catch { }
        }

        // ── Loading ───────────────────────────────────────────────────────────────────────────────────────
        // The source: the override when there is one (a file path, or the JSON itself), else the TLADe API with the key.
        // Read again whenever the source settings change.
        private void EnsureSource()
        {
            var sym = Symbol;
            string key = (PayloadOverride ?? "").Trim() + "|" + AutoFetch + "|" + (ApiKey ?? "").Trim() + "|" + (sym == null ? "" : sym.Name);
            lock (_calc)
            {
                if (key == _sourceKey) return;
                _sourceKey = key;
            }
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
            string ticker = TerminalView.TickerOf(RootOf(sym == null ? "" : sym.Root));
            if (ticker == null) ticker = TerminalView.TickerOf(RootOf(sym == null ? "" : sym.Name));
            if (ticker == null) { _status = "TLADe levels exist for ES / MES (SPX) and NQ / MNQ (NDX)"; return; }
            _status = "loading " + ticker + "...";
            string apiKey = ApiKey.Trim();
            _fetchTimer = new System.Threading.Timer(_ => Fetch(ticker, apiKey), null, 0, TerminalView.FetchEverySec * 1000);
        }

        // ATAS's rule: a futures contract named with its month and year (ESZ6, MNQH27): the root is the letters before them.
        // Quantower gives Symbol.Root (the root itself for a futures contract) first, the name second.
        private static string RootOf(string instrument)
        {
            // Quantower's dxFeed names a future "/NQ:XCME" (seen 7/12/2026): a leading '/' or '@', and the exchange after ':'
            // (the letters loop stops there).
            string s = (instrument ?? "").Trim().ToUpperInvariant().TrimStart('/', '@');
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
            lock (_calc)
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
        }

        private string SettingsKey()
        {
            return string.Join("|", View, LevelCount, LevelRange, ShowZeroGamma, ShowMaxPain, ShowDeltaFlip, ShowVolBands, ShowEm, ShowCallWalls, ShowPutWalls,
                ShowWorldlines, ShowBreakouts, ShowFvg, ShowSessionAvwap, ShowSessionBoxes, ShowPaLevels);
        }

        private void Recompute()
        {
            _settingsKey = SettingsKey();
            double? range = LevelRange == TLADeQtRange.Pct3 ? 3 : LevelRange == TLADeQtRange.Pct5 ? 5 : LevelRange == TLADeQtRange.Pct8 ? 8 : LevelRange == TLADeQtRange.Pct10 ? 10 : (double?)null;
            _v.Recompute(_bars5, new ViewSettings
            {
                NetView = View == TLADeQtView.NetGex,
                LevelCount = LevelCount,
                RangePct = range,
                Visibility = new LevelVisibility { ZeroGamma = ShowZeroGamma, MaxPain = ShowMaxPain, DeltaFlip = ShowDeltaFlip, VolBands = ShowVolBands, Em = ShowEm, CallWall = ShowCallWalls, PutWall = ShowPutWalls },
            }, _daily, UnixMs(NowUtc));   // the Hold/Break's confluences read the daily breakouts and PDH/PDL/PWH/PWL, and the clock
        }

        // ── OnPaintChart ──────────────────────────────────────────────────────────────────────────────────
        public override void OnPaintChart(PaintChartEventArgs args)
        {
            base.OnPaintChart(args);
            try { PaintTerminal(args); }
            catch (Exception e) { LogError("OnPaintChart", e); }
        }

        private void PaintTerminal(PaintChartEventArgs args)
        {
            var chart = CurrentChart;
            if (args == null || args.Graphics == null || chart == null || chart.MainWindow == null) return;
            var win = chart.MainWindow;
            var conv = win.CoordinatesConverter;
            if (conv == null) return;
            // A settings edit: the view follows at the next paint, as ATAS.
            if (_v.Payload != null && SettingsKey() != _settingsKey) { lock (_calc) { Recompute(); Structures(); } }

            var p = _painter;
            p.View = View; p.GexColumnWidth = GexColumnWidth; p.AnalysisColumnWidth = AnalysisColumnWidth;
            p.ShowLevelLines = ShowLevelLines; p.ShowWorldlines = ShowWorldlines; p.ShowBreakouts = ShowBreakouts; p.ShowFvg = ShowFvg;
            p.ShowSessionAvwap = ShowSessionAvwap; p.ShowSessionBoxes = ShowSessionBoxes; p.ShowPaLevels = ShowPaLevels;
            p.ShowCharmMagnet = ShowCharmMagnet; p.ShowDayRange = ShowDayRange;
            p.Fine = _fine; p.BarsNote = _barsNote ?? ""; p.Status = _status ?? ""; p.IdentText = IdentText; p.GexBadgeTop = GexBadgeTop;
            p.TickSize = Symbol != null && Symbol.TickSize > 0 ? Symbol.TickSize : 0.25;

            Rectangle region = win.ClientRectangle;
            long firstMs = _chartFirstMs;
            // An hour before the time at the chart's left edge, Unix ms: points older than this are not drawn.
            long firstVisible;
            try { firstVisible = UnixMs(conv.GetTime(region.Left)) - 3600000L; } catch { firstVisible = 0; }
            Func<double, float> Y = price => (float)conv.GetChartY(price);
            // x of a time (Unix ms) on the chart. Left of the chart's first candle: far left, as ATAS's XAt.
            Func<long, float> X = ms => firstMs == long.MinValue ? float.NaN : ms < firstMs ? -100000f : (float)conv.GetChartX(FromUnixMs(ms));
            p.Paint(args.Graphics, region, _v, Y, X, firstVisible);
        }
    }

    /// <summary>ATAS's OnRender in GDI+: the whole picture from a TerminalView, a rectangle and two coordinate functions.
    /// Knows no Quantower type, so it can be run on a Bitmap.</summary>
    public sealed class TLADeQtPainter : IDisposable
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

        // What the indicator's settings say, set before each paint.
        public TLADeQtView View = TLADeQtView.TotalGex;
        public int GexColumnWidth = 140, AnalysisColumnWidth = 190;
        public bool ShowLevelLines = true, ShowWorldlines = true, ShowBreakouts, ShowFvg, ShowSessionAvwap, ShowSessionBoxes, ShowPaLevels;
        public bool ShowCharmMagnet = true, ShowDayRange = true;
        public bool Fine = true;
        public string BarsNote = "", Status = "", IdentText = "";
        public float GexBadgeTop = 54;
        // Quantower writes a bar-info row (B: D: T: O: H: L: C: … V: QV: Oi:) across the plot's top, about 24 px (seen 7/12/2026):
        // the Analysis badge goes under it (ATAS: 4), and the status line under the legend, beside the GEX badge.
        public float AnalysisBadgeTop = 28;
        public double TickSize = 0.25;

        private Graphics _g;
        private TerminalView _v;
        private Font _font;
        private Func<long, float> _x;
        private long _firstVisible;
        private readonly Dictionary<string, Font> _fonts = new Dictionary<string, Font>();
        private static readonly StringFormat Typo = MakeTypo();

        private static StringFormat MakeTypo()
        {
            // Tight boxes (no GDI+ padding), trailing spaces counted, one line, never clipped by the layout box.
            var f = (StringFormat)StringFormat.GenericTypographic.Clone();
            f.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap | StringFormatFlags.NoClip;
            return f;
        }

        public void Dispose()
        {
            lock (_fonts) { foreach (var f in _fonts.Values) f.Dispose(); _fonts.Clear(); }
        }

        // ── Painting helpers ──────────────────────────────────────────────────────────────────────────────
        private Font Font(string family, float px, bool bold)
        {
            string k = family + px + bold;
            Font f;
            lock (_fonts)
            {
                if (!_fonts.TryGetValue(k, out f)) { f = new Font(family, px, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel); _fonts[k] = f; }
            }
            return f;
        }
        private Font Mono(float px) { return Font("Consolas", px, true); }

        private static Color C(int[] rgb, double a)
        {
            return Color.FromArgb((int)Math.Round(Math.Max(0, Math.Min(1, a)) * 255), rgb[0], rgb[1], rgb[2]);
        }
        private static int R(float v) { return (int)Math.Round(v); }

        private static Pen Pen(int[] rgb, double a, float width, float[] dash = null)
        {
            var p = new Pen(C(rgb, a), width);
            if (dash != null) p.DashPattern = dash;      // GDI+ counts the pattern in pen widths, as ATAS's RenderPen
            return p;
        }

        private float TextW(string t, Font font = null)
        {
            if (string.IsNullOrEmpty(t)) return 0;
            return _g.MeasureString(t, font ?? _font, PointF.Empty, Typo).Width;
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

        private void Text(string t, float x, float y, bool right, int[] rgb, double a = 1, Font font = null)
        {
            if (string.IsNullOrEmpty(t)) return;
            var f = font ?? _font;
            var sz = _g.MeasureString(t, f, PointF.Empty, Typo);
            using (var b = new SolidBrush(C(rgb, a)))
                _g.DrawString(t, f, b, R(right ? x - sz.Width : x), R(y - sz.Height / 2f), Typo);
        }

        private void Fill(float x, float y, float w, float h, int[] rgb, double a)
        {
            if (w <= 0 || h <= 0) return;
            using (var b = new SolidBrush(C(rgb, a)))
                _g.FillRectangle(b, new Rectangle(R(x), R(y), Math.Max(1, R(w)), Math.Max(1, R(h))));
        }

        private void Stroke(float x, float y, float w, float h, int[] rgb, double a, float[] dash = null)
        {
            if (w <= 0 || h <= 0) return;
            using (var p = Pen(rgb, a, 1f, dash))
                _g.DrawRectangle(p, new Rectangle(R(x), R(y), Math.Max(1, R(w)), Math.Max(1, R(h))));
        }

        private void Line(float x0, float y0, float x1, float y1, int[] rgb, double a, float width, float[] dash = null)
        {
            using (var p = Pen(rgb, a, width, dash))
                _g.DrawLine(p, R(x0), R(y0), R(x1), R(y1));
        }

        private void Polyline(List<Point> pts, int[] rgb, double a, float width, float[] dash)
        {
            if (pts.Count < 2) return;
            var mode = _g.SmoothingMode;
            _g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var p = Pen(rgb, a, width, dash)) { p.LineJoin = LineJoin.Round; _g.DrawLines(p, pts.ToArray()); }
            _g.SmoothingMode = mode;
        }

        private void Ellipse(Color c, Rectangle r)
        {
            var mode = _g.SmoothingMode;
            _g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(c)) _g.FillEllipse(b, r);
            _g.SmoothingMode = mode;
        }

        private static GraphicsPath Rounded(Rectangle r, float radius)
        {
            var path = new GraphicsPath();
            float d = radius * 2;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        // LWChart.tsx columnBadge: a dark rounded tag in the column's top corner.
        private void Badge(float x0, float w, string text, int[] rgb, bool rightSide, float y)
        {
            float pad = 5, h = 15, total = TextW(text) + pad * 2;
            float x = rightSide ? x0 + w - total - 10 : x0 + 10;
            var rect = new Rectangle(R(x), R(y), R(total), R(h));
            var mode = _g.SmoothingMode;
            _g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Rounded(rect, 3))
            using (var b = new SolidBrush(C(new[] { 15, 23, 42 }, 0.9)))
            using (var p = Pen(new[] { 100, 116, 139 }, 0.55, 1f))
            {
                _g.FillPath(b, path);
                _g.DrawPath(p, path);
            }
            _g.SmoothingMode = mode;
            Text(text, x + pad, y + h / 2 + 1, false, rgb);
        }

        private static string Fmt(double p) { return TerminalView.Fmt(p); }

        private float XAt(long ms) { return _x(ms); }
        private long FirstVisibleMs() { return _firstVisible; }

        // A clip that ends with its block: Save, intersect, Restore. Nothing set here outlives it.
        private void Clipped(RectangleF r, Action draw)
        {
            var st = _g.Save();
            try { _g.IntersectClip(r); draw(); }
            finally { _g.Restore(st); }
        }

        // ── Paint: ATAS's OnRender ────────────────────────────────────────────────────────────────────────
        public void Paint(Graphics g, Rectangle region, TerminalView v, Func<double, float> Y, Func<long, float> X, long firstVisibleMs)
        {
            _g = g; _v = v; _x = X; _firstVisible = firstVisibleMs;
            _font = Font("Segoe UI", 11, true);
            var outer = g.Save();
            try
            {
                g.SmoothingMode = SmoothingMode.None;
                g.PixelOffsetMode = PixelOffsetMode.None;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.InterpolationMode = InterpolationMode.Bilinear;
                float panelX = region.X, panelY = region.Y, panelW = region.Width, H = region.Height;
                float gexW = GexColumnWidth, anaW = AnalysisColumnWidth;
                float gexX = panelX, anaX = panelX + panelW - anaW;   // GEX column on the left, Analysis on the right (LWChart.tsx:6120, :6243)
                float x0 = gexX + gexW, x1 = anaX;                     // the chart between the two columns
                float top = panelY, bottom = panelY + H;
                bool fine = Fine;

                if (!string.IsNullOrEmpty(Status) || v.Profile.Count == 0)
                {
                    Text("TLADe v3: " + (string.IsNullOrEmpty(Status) ? "no profile" : Status), panelX + 10, panelY + GexBadgeTop + 8, false, RgbDown);
                    return;
                }

                Clipped(new RectangleF(x0, top, x1 - x0, H), () =>
                {
                    // The Quantum field (TOT GEX view): shade and glow under the level lines, the mass labels over them.
                    if (View == TLADeQtView.TotalGex) DrawField(x0, x1 - x0, top, bottom, Y, false);
                    if (fine && ShowSessionBoxes) DrawSessionBoxes(x0, x1, top, bottom, Y);
                    if (fine && ShowFvg) DrawFvg(Y);

                    // The chart's level lines across the price panel, up to the Analysis column, in their colour and style.
                    if (ShowLevelLines)
                        foreach (var l in v.Loaded)
                        {
                            float y = Y(l.Price);
                            if (y < top || y > bottom) continue;
                            Line(x0, y, x1, y, l.Rgb, 1, l.Width, l.Dashed ? new[] { 4f, 4f } : null);
                        }
                    // LWChart.tsx's own price lines beside the levels: the Charm Magnet (orange, 2px, solid) and Day High / Day
                    // Low (dotted 1px, bull and bear colours). Titled on the left axis like the levels; they are not level lines,
                    // so they do not continue across the two columns.
                    var dayLines = new List<ViewLevel>();
                    var cmLine = v.CharmMagnet;
                    if (ShowCharmMagnet && cmLine != null)
                    {
                        dayLines.Add(cmLine);
                        float yc = Y(cmLine.Price);
                        if (yc >= top && yc <= bottom) Line(x0, yc, x1, yc, cmLine.Rgb, 1, cmLine.Width);
                    }
                    var dr = v.DayRange;
                    if (ShowDayRange && dr != null)
                        foreach (var l in new[] { new ViewLevel { Price = dr[0], Title = "Day High", Rgb = RgbBull, Width = 1 },
                                                  new ViewLevel { Price = dr[1], Title = "Day Low", Rgb = RgbBear, Width = 1 } })
                        {
                            dayLines.Add(l);
                            float yd = Y(l.Price);
                            if (yd >= top && yd <= bottom) Line(x0, yd, x1, yd, l.Rgb, 1, 1f, new[] { 1f, 1f });
                        }

                    if (fine && ShowSessionAvwap) DrawSessionAvwap(x0, x1, top, bottom, Y);
                    if (fine && ShowPaLevels) DrawPaLevels(x0, x1, top, bottom, Y);
                    if (fine && ShowBreakouts) DrawBreakouts(x0, x1, top, bottom, Y);
                    if (fine && ShowWorldlines) DrawWorldlines(x0, x1, top, bottom, Y);
                    if (View == TLADeQtView.TotalGex) DrawField(x0, x1 - x0, top, bottom, Y, true);

                    // The titles, as the terminal's left price axis shows them: the price on a plate of the line's colour,
                    // then the title. A plate that would overlap the one above it moves down to clear it.
                    if (ShowLevelLines || dayLines.Count > 0)
                    {
                        var shown = new List<KeyValuePair<float, ViewLevel>>();
                        foreach (var l in (ShowLevelLines ? v.Loaded : new List<ViewLevel>()).Concat(dayLines)) { float y0 = Y(l.Price); if (y0 >= top && y0 <= bottom) shown.Add(new KeyValuePair<float, ViewLevel>(y0, l)); }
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
                    if (BarsNote != "") Text(BarsNote, x0 + 10, bottom - 12, false, RgbDaily, 0.9);
                });

                // The two columns, last, over the price bars: an opaque ground and the level lines continuing across them,
                // thin and light (alpha .55).
                foreach (var col in new[] { new[] { anaX, anaW }, new[] { gexX, gexW } })
                {
                    Fill(col[0], top, col[1], H, Ink, 1);
                    float edge = col[0] == gexX ? col[0] + col[1] - 1 : col[0];   // the border on the chart's side
                    Line(edge, top, edge, bottom, new[] { 51, 65, 85 }, 1, 1f);
                    foreach (var l in v.Loaded)
                    {
                        float y = Y(l.Price);
                        if (y < top || y > bottom) continue;
                        Line(col[0], y, col[0] + col[1], y, l.Rgb, 0.55, l.Width);
                    }
                }

                Clipped(new RectangleF(anaX, top, anaW, H), () => DrawAnalysis(anaX, anaW, top, bottom, Y));
                Clipped(new RectangleF(gexX, top, gexW, H), () => DrawGex(gexX, gexW, top, bottom, Y));
            }
            catch (Exception e)
            {
                try { Text("TLADe v3: " + e.GetType().Name + ": " + e.Message, region.X + 10, region.Y + GexBadgeTop + 8, false, RgbDown); } catch { }
            }
            finally
            {
                g.Restore(outer);
                _g = null; _v = null; _x = null;
            }
        }

        // LWChart.tsx worldline effect: colour bull/bear, alpha by intensity (STRONG .95, REGULAR .75, WEAK .5; dead .55),
        // width by intensity (3/2/1), dashed when dead. A live line: the dotted ray to "H1 <value> check point" at the chart's
        // right edge and the dot on its last point. Its holds: ▲ 4 ticks under the low (long), ▼ over the high (short).
        private void DrawWorldlines(float x0, float x1, float top, float bottom, Func<double, float> Y)
        {
            var list = _v.Wl;
            if (list == null || list.Count == 0) return;
            long firstVisible = FirstVisibleMs();
            double tick = TickSize;
            var lab = Mono(10);
            var mark = Font("Segoe UI Symbol", 10, false);
            foreach (var w in list)
            {
                int[] rgb = w.Bull ? RgbBull : RgbBear;
                double alpha = !w.Alive ? 0.55 : w.Intensity == "STRONG" ? 0.95 : w.Intensity == "REGULAR" ? 0.75 : 0.50;
                float width = w.Intensity == "STRONG" ? 3 : w.Intensity == "REGULAR" ? 2 : 1;
                var pts = new List<Point>();
                for (int k = 0; k < w.Series.Count; k++)
                {
                    var p = w.Series[k];
                    if (p.Ts < firstVisible && !(k + 1 < w.Series.Count && w.Series[k + 1].Ts >= firstVisible)) continue;
                    pts.Add(new Point(R(XAt(p.Ts)), R(Y(p.Value))));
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
                        Ellipse(C(rgb, 0.25), new Rectangle(R(ax - 6), R(ay - 6), 12, 12));
                        Ellipse(C(rgb, 1), new Rectangle(R(ax - 3), R(ay - 3), 6, 6));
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
        private void EdgeLabel(string text, float ax, float ay, int[] rgb, float x0, float x1, Font font)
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
                var pts = new List<Point>();
                for (int k = 0; k < s.Count; k++)
                {
                    long ms = s[k].T * 1000L;
                    if (ms < firstVisible && !(k + 1 < s.Count && s[k + 1].T * 1000L >= firstVisible)) continue;
                    pts.Add(new Point(R(XAt(ms)), R(Y(s[k].V))));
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
        private void LevelRay(string text, float ax, float y, int[] rgb, float x1, Font lab)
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
            float fieldW = W * 0.48f;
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
                            // The brush spans the piece; flipped tiling keeps GDI+'s wrapped edge pixel at the end colour.
                            using (var b = new LinearGradientBrush(new RectangleF(R(barX), y0 - 0.5f, R(barW), y1 - y0 + 1f), C(rgb, alp[i]), C(rgb, alp[i + 1]), LinearGradientMode.Vertical))
                            {
                                b.WrapMode = WrapMode.TileFlipXY;
                                _g.FillRectangle(b, new Rectangle(R(barX), y0, R(barW), y1 - y0));
                            }
                        }
                    }
                    // The radial glow: alpha glowA at the centre, .45 of it at 45% of the radius, 0 at the edge. GDI+ has the
                    // radial gradient (a path gradient on the ellipse), so the terminal's own, as NinjaTrader and MotiveWave
                    // draw it; ATAS approximates it with rings.
                    double glowA = Math.Min(0.95, 0.40 + massRatio * 0.55 + 0.2);
                    float ry = (float)Math.Max(3, 3 + massRatio * 3), rx = Math.Max(ry, barW * 0.6f), cx = fx + fieldW * 0.5f;
                    var mode = _g.SmoothingMode;
                    _g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var path = new GraphicsPath())
                    {
                        path.AddEllipse(cx - rx, yCtr - ry, 2 * rx, 2 * ry);
                        using (var pb = new PathGradientBrush(path))
                        {
                            pb.CenterPoint = new PointF(cx, yCtr);
                            // Positions run from the edge (0) to the centre (1): 45% of the radius from the centre is 0.55.
                            pb.InterpolationColors = new ColorBlend
                            {
                                Colors = new[] { C(rgb, 0), C(rgb, glowA * 0.45), C(rgb, glowA) },
                                Positions = new[] { 0f, 0.55f, 1f },
                            };
                            _g.FillPath(pb, path);
                        }
                    }
                    _g.SmoothingMode = mode;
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
            if (View == TLADeQtView.TotalGex)
            {
                foreach (var d in profile) max = Math.Max(max, Math.Max(Math.Abs(d.Call), Math.Abs(d.Put)));
                if (max <= 0) return;
                float half = Math.Max(2, bh / 2);
                foreach (var d in shown)
                {
                    float y = Y(d.Price);
                    bool active = isActive(d.Price); double aMul = active ? 1 : 0.4;
                    Action<double, float, int[]> bar = (val, t, colour) =>
                    {
                        if (val == 0) return;
                        double share = Math.Abs(val) / max; float barW = (float)Math.Max(2, share * (w - 2));
                        int[] rgb = active ? colour : RgbSlate;
                        Fill(x0, t, barW, half, rgb, (0.4 + share * 0.45) * aMul);
                        Stroke(x0, t, barW, half, rgb, 0.8 * aMul);
                    };
                    bar(d.Call, y - half, RgbBear);
                    bar(d.Put, y, RgbBull);
                }
                Badge(x0, w, "TOT GEX (C/P)", RgbBadgeText, true, top + GexBadgeTop); IdentLines(IdentText, x0 + w - 10, w - 14, top + GexBadgeTop + 26);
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
                Badge(x0, w, "NET GEX", RgbBadgeText, true, top + GexBadgeTop); IdentLines(IdentText, x0 + w - 10, w - 14, top + GexBadgeTop + 26);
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
                        var mode = _g.SmoothingMode;
                        _g.SmoothingMode = SmoothingMode.AntiAlias;
                        using (var br = new SolidBrush(C(White, 0.85)))
                            _g.FillPolygon(br, new[] {
                                new Point(R(ax), R(top0 + y1)), new Point(R(ax - 3.5f), R(top0 + y1 - dir * 5)), new Point(R(ax + 3.5f), R(top0 + y1 - dir * 5)) });
                        _g.SmoothingMode = mode;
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
            Badge(x0, w, "ANALYSIS", RgbBadgeText, false, top0 + AnalysisBadgeTop);
        }
    }
}
