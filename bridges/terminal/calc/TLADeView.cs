// TLADe terminal view — the platform-neutral half of every .NET indicator (NinjaTrader 8, ATAS, Quantower), 4 December 2026.
//
// What an indicator needs between the v3 payload and its own drawing code, written once (Regola #12):
//   - loading: the TLADe API call (indicatorData ?v=3) and the payload's own lists (GEX profile, walls, Quantum nodes);
//   - the terminal's chart and Analysis column for the chart's bars and the user's settings (TLADeLevels.cs);
//   - the structures from the 5m bars (TLADeWorldlines.cs, TLADeStructure.cs);
//   - the bars themselves when a platform has no 5m series of its own: its candles bucketed to 5m, days from them.
// A platform file keeps only what its API owns: reading its bars, its timer, its properties and its painting.
// Every list here is replaced whole, never edited in place: a render thread reads the reference it finds.
// Plain C# 5: NinjaTrader 8 compiles these files with its own compiler.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;

namespace TLADe.Calc
{
    public sealed class ViewStrike { public double Price, Call, Put; }
    /// <summary>A wall with its Hold share: Hot = a published wall (hotLevels), which the terminal moves with the chart
    /// (TLADeHoldBreak.cs); a band file's wall keeps the published value.</summary>
    public sealed class ViewWall { public double Price; public double? HoldV2; public bool Hot; }
    public sealed class ViewLevel { public double Price; public string Title; public int[] Rgb; public bool Dashed; public float Width; }
    public sealed class ViewNode { public double Price, Mass; public double? LagUp, LagDown; public bool Wall; }
    public sealed class ViewItem
    {
        public string Kind, Side;
        public double From, To, Lo, Hi;
        public int? BreakPct, BreakPctLo, BreakPctFar;
    }

    /// <summary>The terminal chart's settings the user picks: the tab, Levels, range and the legend's switches.</summary>
    public sealed class ViewSettings
    {
        public bool NetView;                 // NET GEX tab; else TOT GEX ("both")
        public int LevelCount = 6;
        public double? RangePct;             // null = the expected-move arena; else 3, 5, 8 or 10
        public LevelVisibility Visibility = new LevelVisibility();
    }

    public sealed class TerminalView
    {
        // The TLADe API (functions/src/indicatorData.ts, ?v=3). 60 requests an hour per key, shared with the other TLADe
        // indicators and charts on the same key: one every 10 minutes per chart leaves room for several (Stefano, 6/12/2026);
        // a new publication (6 a day) reaches the chart within 10 minutes.
        public const string ApiUrl = "https://europe-west1-omggex.cloudfunctions.net/indicatorData";
        public const int FetchEverySec = 600;

        // What the payload brings (replaced whole when a new payload arrives).
        public volatile List<ViewStrike> Profile = new List<ViewStrike>();
        public volatile List<ViewWall> Walls = new List<ViewWall>();
        public volatile List<ViewNode> NodeRows = new List<ViewNode>();   // every node: the published ones, then the band's
        public volatile LevelPayload Payload;
        public double Em = double.NaN;                                     // the H1 lines' Expected Move (system.expectedRange)
        public volatile string Ident = "";
        private string _key = "";
        private double? _pubEmHighRth, _pubEmLowRth;                       // the payload's own RTH band (normally none)
        private List<ViewWall> _pubWalls = new List<ViewWall>();           // the walls as published, before the chart moves them

        // What is computed from it with the chart's bars and the settings (replaced whole at each recompute).
        public volatile List<ViewLevel> Loaded = new List<ViewLevel>();
        public volatile HashSet<double> Active = new HashSet<double>();
        public volatile List<ViewNode> Nodes = new List<ViewNode>();
        public volatile List<ViewItem> Items = new List<ViewItem>();
        /// <summary>LWChart.tsx Day High / Day Low: the elapsed range of the last bar's futures day (elapsedDayRange); [high, low], null without bars.</summary>
        public volatile double[] DayRange;
        /// <summary>The Charm Magnet line of the payload (null when it has none), set when the payload is applied.</summary>
        public volatile ViewLevel CharmMagnet;
        public volatile List<Worldline> Wl = new List<Worldline>();
        public volatile List<Breakout> Bo = new List<Breakout>();
        public volatile SessionAvwap Av;
        public volatile List<SessionBox> Boxes = new List<SessionBox>();
        public volatile List<PaLevel> Pa = new List<PaLevel>();
        public long LastBarMs;
        private readonly object _lock = new object();

        // ── Loading ───────────────────────────────────────────────────────────────────────────────────────
        /// <summary>The TLADe index of a chart's instrument root: ES / MES → SPX, NQ / MNQ → NDX, else null.</summary>
        public static string TickerOf(string root)
        {
            switch ((root ?? "").Trim().ToUpperInvariant())
            {
                case "ES": case "MES": return "SPX";
                case "NQ": case "MNQ": return "NDX";
                default: return null;
            }
        }

        /// <summary>The v3 payload from the TLADe API. Null with the reason in <paramref name="error"/> when it fails.</summary>
        public static string Fetch(string ticker, string apiKey, out string error)
        {
            error = null;
            try
            {
#pragma warning disable SYSLIB0014   // WebRequest: the one HTTP client both .NET Framework (NT8) and .NET 10 (ATAS) carry
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var req = (HttpWebRequest)WebRequest.Create(ApiUrl + "?ticker=" + ticker + "&v=3");
#pragma warning restore SYSLIB0014
                req.Method = "GET";
                req.Timeout = 8000;
                req.Headers.Add("X-API-Key", apiKey);
                using (var res = (HttpWebResponse)req.GetResponse())
                using (var rd = new StreamReader(res.GetResponseStream(), Encoding.UTF8))
                    return rd.ReadToEnd();
            }
            catch (WebException e)
            {
                var r = e.Response as HttpWebResponse;
                error = r == null ? e.Message : (int)r.StatusCode + " " + new StreamReader(r.GetResponseStream()).ReadToEnd();
            }
            catch (Exception e) { error = e.Message; }
            return null;
        }

        /// <summary>Reads a payload (a sample file's { payload, golden } too). Returns null when applied, "same" when it is the
        /// publication already held, else the reason it was not read.</summary>
        public string Apply(string json)
        {
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            if (root == null) return "not JSON";
            // A sample file is { payload, golden }: its payload. Its golden block is the terminal's answer, not read here.
            var p = root.ContainsKey("payload") ? root["payload"] as Dictionary<string, object> : root;
            if (MiniJson.Num(p, "v") != 3) return "not a v3 payload";
            string key = string.Format("{0}|{1}|{2}|{3}", p["ticker"], p["dateId"], p["sessionId"], p.ContainsKey("publishedAt") ? p["publishedAt"] : "");
            if (key == _key && Payload != null) return "same";
            var profile = new List<ViewStrike>();
            foreach (var o in (List<object>)p["profile"])
            {
                var a = (List<object>)o;
                profile.Add(new ViewStrike { Price = Convert.ToDouble(a[0]), Call = Convert.ToDouble(a[1]), Put = Convert.ToDouble(a[2]) });
            }
            var walls = new List<ViewWall>();
            foreach (var k in new[] { "walls", "band" })
                foreach (var o in (List<object>)p[k])
                {
                    var w = (Dictionary<string, object>)o;
                    walls.Add(new ViewWall { Price = MiniJson.Num(w, "strike") ?? 0, HoldV2 = MiniJson.Num(w, "holdV2"), Hot = k == "walls" });
                }
            // The Quantum nodes: published first, then the band file's for strikes not published (terminal/services/bandLevels.ts withBand).
            var rows = new List<ViewNode>(); var seen = new HashSet<long>();
            foreach (var k in new[] { "nodes", "bandNodes" })
                foreach (var o in (List<object>)p[k])
                {
                    var a = (List<object>)o;
                    double s = Convert.ToDouble(a[0]);
                    if (!seen.Add((long)Math.Round(s * 100)) || !(a[4] is double)) continue;
                    rows.Add(new ViewNode { Price = s, LagUp = a[1] as double?, LagDown = a[2] as double?, Wall = (a[3] as string) == "REPULSOR", Mass = (double)a[4] });
                }
            // Without it the terminal draws no H1 line at all, live or dead (ChartSection computedWorldlines).
            Em = MiniJson.Num(p["system"] as Dictionary<string, object>, "expectedRange") ?? double.NaN;
            Profile = profile; Walls = walls; _pubWalls = walls; NodeRows = rows;
            Payload = Levels.FromJson(p);
            // ChartSection.tsx charmMagnet → LWChart.tsx CHARM MAGNET LINE: orange #f97316, 2px, solid, titled
            // shortSystemTitle("Charm Magnet (<kind>)"). The kind is the published one: the terminal's translateMotherTerm only
            // renames the Italian labels of snapshots older than 2/6/2026, which the live payload never carries.
            var cmS = Payload.System.CharmMagnet;
            CharmMagnet = cmS.HasValue && cmS.Value > 0 ? new ViewLevel { Price = cmS.Value, Rgb = new[] { 249, 115, 22 }, Width = 2,
                Title = Levels.ShortSystemTitle(string.IsNullOrEmpty(Payload.System.CharmMagnetKind) ? "Charm Magnet" : "Charm Magnet (" + Payload.System.CharmMagnetKind + ")") } : null;
            _pubEmHighRth = Payload.System.EmHighRth; _pubEmLowRth = Payload.System.EmLowRth;
            _key = key;
            Ident = string.Format("{0} {1} {2}", p["ticker"], p["dateId"], p["sessionId"]);
            return null;
        }

        // ── The terminal's chart and Analysis column ──────────────────────────────────────────────────────
        /// <summary>The levels and the Analysis column for the payload, the chart's 5m bars (closed, oldest first) and the settings:
        /// the price now is the last close, touchedRange the bars since the publication, elapsedDayRange the last bar's futures day.
        /// daily: the daily series as for ComputeStructures (null = days from the bars); nowMs: the clock the terminal's
        /// Hold/Break reads (0 = the end of the last bar).</summary>
        public void Recompute(List<Bar5> bars, ViewSettings s, List<Bar5> daily = null, long nowMs = 0)
        {
            var p = Payload;
            if (p == null || s == null) return;
            lock (_lock)
            {
                double? live = null, rHi = null, rLo = null, dHi = null, dLo = null;
                if (bars != null && bars.Count > 0)
                {
                    live = bars[bars.Count - 1].C;
                    string day = Structure.FuturesDay(bars[bars.Count - 1].T);
                    foreach (var b in bars)
                    {
                        if (p.PublishedAtMs.HasValue && b.T >= p.PublishedAtMs.Value)
                        { if (!rHi.HasValue || b.H > rHi) rHi = b.H; if (!rLo.HasValue || b.L < rLo) rLo = b.L; }
                        if (Structure.FuturesDay(b.T) == day)
                        { if (!dHi.HasValue || b.H > dHi) dHi = b.H; if (!dLo.HasValue || b.L < dLo) dLo = b.L; }
                    }
                }
                // The RTH expected-move band, anchored on these bars and written into the system levels before anything reads
                // them, as App.tsx does with computeEmRthLevels ("L'EM RTH ANCORATO DAL TERMINALE"): the arena, the selection,
                // the numbering and the EM RTH lines all read it. Without it (before 09:30) the payload's own stays.
                var rthBand = Structure.EmRth(bars, p.System.EmRangeRth ?? 0);
                p.System.EmHighRth = rthBand != null ? rthBand[0] : _pubEmHighRth;
                p.System.EmLowRth = rthBand != null ? rthBand[1] : _pubEmLowRth;
                // The Hold/Break the terminal prints: the published one moved by the wall's state today and the confluences
                // on these bars (App.tsx enrichedSnapshot), on the published walls only. Without bars it stays as published.
                Walls = EnrichWalls(_pubWalls, bars, daily, nowMs, p.System);
                string by = s.NetView ? "net" : "both";
                int count = DisplayCount(s.LevelCount);
                var chart = Levels.Chart(p, s.Visibility, count, by, rHi, rLo, s.RangePct);
                var rl = Levels.RadarLevels(p, count, by, live, rHi, rLo, s.RangePct);
                var field = Levels.BattlefieldArrows(p, rl, live, dHi, dLo);

                var loaded = chart.Lines.Select(l => new ViewLevel { Price = l.Price, Title = l.Title, Rgb = Hex(l.Color), Dashed = l.LineStyle == 2, Width = (float)l.LineWidth }).ToList();
                // LWChart.tsx visibleStrikeSet = the chart's loaded walls: the active GEX bars and the Quantum nodes.
                var active = new HashSet<double>(chart.LoadedStrikes.Select(v => Math.Round(v * 100) / 100));
                var nodes = NodeRows.Where(n => active.Contains(Math.Round(n.Price * 100) / 100)).ToList();
                var items = new List<ViewItem>();
                if (field != null)
                    // fieldBoxes.ts keeps the box's prices low-first (field.from = min, field.to = max) and LWChart's analysisItems
                    // read them so: a "down" box (7255.93 > 7225.93) is left from its top and targets its base.
                    foreach (var a in field.Arrows)
                        items.Add(new ViewItem { Kind = a.Kind, Side = a.Kind == "sector" ? (a.Side ?? "mid") : null, From = Math.Min(a.From, a.To), To = Math.Max(a.From, a.To), Lo = Math.Min(a.From, a.To), Hi = Math.Max(a.From, a.To) });
                // LWChart.tsx analysisItems: the Break share of the level a box is left from, and of its other edge.
                foreach (var it in items)
                {
                    double leave = it.Kind == "down" || it.Side == "down" || it.Side == "mid" ? it.To : it.From;
                    it.BreakPct = PctAt(leave);
                    it.BreakPctLo = it.Side == "mid" ? PctAt(it.From) : null;
                    it.BreakPctFar = it.Side == "mid" ? null : PctAt(leave == it.From ? it.To : it.From);
                }
                Loaded = loaded; Active = active; Nodes = nodes; Items = items;
                DayRange = dHi.HasValue && dLo.HasValue ? new[] { dHi.Value, dLo.Value } : null;
            }
        }

        /// <summary>The walls with the terminal's live Hold/Break (TLADeHoldBreak.cs): new objects, the published list untouched.</summary>
        List<ViewWall> EnrichWalls(List<ViewWall> pub, List<Bar5> bars, List<Bar5> daily, long nowMs, SystemLevels sys)
        {
            if (bars == null || bars.Count == 0 || !pub.Any(w => w.Hot && w.HoldV2.HasValue)) return pub;
            if (nowMs <= 0) nowMs = bars[bars.Count - 1].T + 300000L;
            var day = HoldBreak.DayBars(bars);
            var src = HoldBreak.Sources(bars, daily, nowMs, Em, sys);
            return pub.Select(w =>
            {
                if (!w.Hot || !w.HoldV2.HasValue) return w;
                double h = HoldBreak.WithConfluences(HoldBreak.WithWallState(w.HoldV2.Value, w.Price, day), w.Price, src);
                return new ViewWall { Price = w.Price, HoldV2 = h, Hot = true };
            }).ToList();
        }

        /// <summary>The H1 displacement lines and the structures from the same 5m bars (and a daily series, oldest first, each bar
        /// stamped 00:00 ET of its trading day, the last one still forming). <paramref name="nowMs"/>: the clock PDH/PDL/PWH/PWL read.</summary>
        public void ComputeStructures(List<Bar5> bars, List<Bar5> daily, long nowMs, bool worldlines, bool structures)
        {
            if (bars == null || bars.Count == 0) return;
            LastBarMs = bars[bars.Count - 1].T;
            // Every bar handed over is closed: "now" is the end of the last one.
            if (worldlines && !double.IsNaN(Em)) Wl = Worldlines.Compute(bars, Em, bars[bars.Count - 1].T + 300000L);
            if (!structures) return;
            Bo = Structure.Breakouts(bars, daily);
            Av = Structure.Avwap(bars);
            Boxes = Structure.SessionBoxes(bars);
            Pa = Structure.PaLevels(bars, daily, nowMs);
        }

        // ── The bars ──────────────────────────────────────────────────────────────────────────────────────
        /// <summary>The terminal's window: 5 days of 5m bars (fetchCandles '5d'). Here the last 5 ET calendar days in the data.</summary>
        public static List<Bar5> LastDays(List<Bar5> all, int days)
        {
            var seen = new List<string>();
            foreach (var b in all) { int m; string d; Worldlines.EtMinutes(b.T, out m, out d); if (seen.Count == 0 || seen[seen.Count - 1] != d) seen.Add(d); }
            if (seen.Count == 0) return new List<Bar5>();
            string first = seen[Math.Max(0, seen.Count - days)];
            return all.Where(b => { int m; string d; Worldlines.EtMinutes(b.T, out m, out d); return string.CompareOrdinal(d, first) >= 0; }).ToList();
        }

        /// <summary>A platform's candles (start time, Unix ms, oldest first) bucketed to 5m by their start: a 1m to 5m chart gives
        /// the terminal's bars exactly; a tick, range or volume bar counts in the 5 minutes it opened in.</summary>
        public static List<Bar5> To5m(List<Bar5> candles)
        {
            var o = new List<Bar5>();
            Bar5 cur = null;
            foreach (var c in candles)
            {
                long t = c.T - ((c.T % 300000L) + 300000L) % 300000L;
                if (cur == null || cur.T != t)
                {
                    cur = new Bar5(t, c.O, c.H, c.L, c.C, c.V);
                    o.Add(cur);
                }
                else { cur.H = Math.Max(cur.H, c.H); cur.L = Math.Min(cur.L, c.L); cur.C = c.C; cur.V += c.V; }
            }
            return o;
        }

        /// <summary>One bar per futures day from intraday bars, stamped 00:00 ET of the trading day as the terminal's daily bars
        /// (Yahoo): for a platform with no daily series of its own. The last one is still forming.</summary>
        public static List<Bar5> DailyFrom(List<Bar5> bars)
        {
            var o = new List<Bar5>();
            string day = null; Bar5 cur = null;
            foreach (var b in bars)
            {
                string d = Structure.FuturesDay(b.T);
                if (d != day)
                {
                    day = d;
                    var dt = DateTime.ParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                    cur = new Bar5(MidnightEtMs(dt), b.O, b.H, b.L, b.C, b.V);
                    o.Add(cur);
                }
                else { cur.H = Math.Max(cur.H, b.H); cur.L = Math.Min(cur.L, b.L); cur.C = b.C; cur.V += b.V; }
            }
            return o;
        }

        /// <summary>00:00 ET of a trading day, in Unix ms.</summary>
        public static long MidnightEtMs(DateTime tradingDay)
        {
            var epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var d = DateTime.SpecifyKind(tradingDay.Date, DateTimeKind.Utc);
            long noon = (long)(d.AddHours(12) - epoch).TotalMilliseconds;
            return (long)(d.AddHours(Worldlines.IsEdtAt(noon) ? 4 : 5) - epoch).TotalMilliseconds;
        }

        // ── Small rules the drawing reads ─────────────────────────────────────────────────────────────────
        /// <summary>The terminal's Levels counts (analysisLevels.DISPLAY_LEVEL_COUNTS); another number goes to the nearest, the higher on a tie.</summary>
        public static int DisplayCount(int n)
        {
            int[] counts = { 2, 4, 6, 10, 16, 20, 30 };
            if (n <= 0) return 6;
            int best = counts[0];
            foreach (var c in counts) if (Math.Abs(c - n) <= Math.Abs(best - n)) best = c;
            return best;
        }

        public static int[] Hex(string h)
        {
            if (string.IsNullOrEmpty(h) || h[0] != '#' || h.Length < 7) return new[] { 156, 163, 175 };
            return new[] { Convert.ToInt32(h.Substring(1, 2), 16), Convert.ToInt32(h.Substring(3, 2), 16), Convert.ToInt32(h.Substring(5, 2), 16) };
        }

        /// <summary>The Break share of the wall at a price (1 - Mother's holdV2), null when the price is not a wall with one.</summary>
        public int? PctAt(double price)
        {
            foreach (var w in Walls)
                if (Math.Abs(w.Price - price) < 0.02 && w.HoldV2.HasValue)
                    return (int)Math.Round((1 - Math.Max(0, Math.Min(1, w.HoldV2.Value))) * 100, MidpointRounding.AwayFromZero);
            return null;
        }

        /// <summary>False for an edge of the day's range: it is not a level, no Hold caption.</summary>
        public bool IsLevel(double price)
        {
            foreach (var o in Items)
                if (o.Kind == "daily" && (Math.Abs(o.From - price) < 0.02 || Math.Abs(o.To - price) < 0.02)) return false;
            return true;
        }

        /// <summary>A price as the terminal prints it: two decimals, ".00" dropped, halves rounded up as JS Math.round (LWChart.tsx fmt).</summary>
        public static string Fmt(double p)
        {
            string s = (Math.Floor(p * 100 + 0.5) / 100).ToString("0.00", CultureInfo.InvariantCulture);
            return s.EndsWith(".00") ? s.Substring(0, s.Length - 3) : s;
        }
    }
}
