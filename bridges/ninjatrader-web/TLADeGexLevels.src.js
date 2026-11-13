// TLADe 0DTE GEX Levels — NinjaTrader Web / Tradovate custom indicator — release 1.0.0
// Port of the TradingView 0DTE GEX Levels script (same levels, names, colours, wall rule, panel).
// Futures only: ES, MES, NQ, MNQ. The data string is pasted by hand: the platform runs custom
// indicators in a sandbox with no network access (fetch, XMLHttpRequest and WebSocket are absent).
//
// Build: node build.cjs  →  TLADeGexLevels.js (this file with the sample data strings inlined).
// The sample strings are __SAMPLE_SP__ / __SAMPLE_NQ__ below, filled from the TradingView scripts
// in bridges/tradingview, so the indicator draws something the moment it is added to a chart.

const predef = require("./tools/predef");
const meta = require("./tools/meta");
const { px, du, op } = require("./tools/graphics");

// ── Colours: the terminal's (LWChart.tsx) ────────────────────────────────────────────────────
const C = {
    CALL: "#f472b6", PUT: "#22d3ee", CALL_CLASSIC: "#ef4444", PUT_CLASSIC: "#22c55e",
    ZG: "#ffffff", MP: "#ef4444", DF: "#f59e0b", EM: "#8b5cf6", EM_DIM: "#6d5b9c",
    VOL: "#94a3b8", CM: "#f97316", INK: "#e5e7eb", MUTED: "#8b93a1", PANEL: "#0b0f17",
    FRAME: "#263042", ALERT: "#dc2626"
};
const SOLID = 1, DOTTED = 3, DASHED = 4;          // DashLineStyle: Solid, TwoTwo, FiveTwo

const X_OFF = 6;        // the profile starts six bars right of the last candle
const PROF_W = 40;      // the longest profile bar, in bars
const NEAR_PCT = 4.0;   // profile strikes within 4% of price

const NAMES = { CW: "Call Wall", PW: "Put Wall", ZG: "Zero Gamma", MP: "Max Pain", EH: "EM High Globex",
    EL: "EM Low Globex", VH: "Vol High", VL: "Vol Low", CM: "Charm Magnet", DF: "Delta Flip" };

// ── Data: the only block that knows the string's format ──────────────────────────────────────
// TradingView on iOS stores a pasted string URL-encoded; a copy pasted from there still reads.
function decode(raw) {
    let s = String(raw || "").trim();
    if (/%7C|%3A/i.test(s)) {
        try { s = decodeURIComponent(s.replace(/\+/g, "%2B")); } catch (e) { /* keep as is */ }
        const p = s.indexOf("|");
        if (p > 0 && isFinite(Number(s.substring(0, p)))) s = "S:" + s;
    }
    if (s.startsWith("s:")) s = "S:" + s.substring(2);
    return s;
}

function parse(raw) {
    const out = { levels: [], prof: [], spread: 0, ratio: NaN, pubDate: "", pubSess: "", pubHhmm: "", has: false };
    let rest = decode(raw);
    if (!rest) return out;
    out.has = true;
    for (const tag of ["S:", "R:"]) {
        if (rest.startsWith(tag)) {
            const e = rest.indexOf("|");
            if (e < 0) break;
            const v = Number(rest.substring(2, e));
            if (isFinite(v) && v > 0) { if (tag === "S:") out.spread = v; else out.ratio = v; }
            rest = rest.substring(e + 1);
        }
    }
    let lvlPart = "", profPart = rest;
    const pp = rest.indexOf("|P:");
    if (pp >= 0) { lvlPart = rest.substring(0, pp); profPart = rest.substring(pp + 3); }
    if (lvlPart.startsWith("L:")) lvlPart = lvlPart.substring(2);
    for (const item of lvlPart.split(";")) {
        const f = item.split(",");
        if (f.length < 3) continue;
        const price = Number(f[0]);
        if (!isFinite(price)) continue;
        out.levels.push({ price, code: f[1], name: f[2], mag: f.length >= 5 ? (Number(f[4]) || 0) : 0 });
    }
    for (const item of profPart.replace(/\n/g, "").split(";")) {
        if (item.startsWith("T:")) {
            const t = item.substring(2).split(",");
            if (t.length === 3) { out.pubDate = t[0]; out.pubSess = t[1]; out.pubHhmm = t[2]; }
            continue;
        }
        const f = item.split(",");
        if (f.length !== 3) continue;
        const k = Number(f[0]), g = Number(f[1]), sg = Number(f[2]);
        if (isFinite(k) && isFinite(g)) out.prof.push({ k, g, sign: isFinite(sg) ? sg : (g >= 0 ? 1 : -1) });
    }
    return out;
}

// ── Clock: Eastern Time without Intl (US DST: 2nd Sunday of March → 1st Sunday of November) ──
function etParts(ms) {
    const y = new Date(ms).getUTCFullYear();
    const marDow = new Date(Date.UTC(y, 2, 1)).getUTCDay();
    const dstStart = Date.UTC(y, 2, 1 + ((7 - marDow) % 7) + 7, 7);   // 02:00 EST
    const novDow = new Date(Date.UTC(y, 10, 1)).getUTCDay();
    const dstEnd = Date.UTC(y, 10, 1 + ((7 - novDow) % 7), 6);         // 02:00 EDT
    const off = (ms >= dstStart && ms < dstEnd) ? -4 : -5;
    const d = new Date(ms + off * 3600000);
    return { y: d.getUTCFullYear(), mo: d.getUTCMonth(), day: d.getUTCDate(), dow: d.getUTCDay(),
        mins: d.getUTCHours() * 60 + d.getUTCMinutes(), dayNum: Math.floor((ms + off * 3600000) / 86400000) };
}

function tsOf(d) {
    const t = d.timestamp();
    return t instanceof Date ? t.getTime() : Number(t);
}

// ── Publication age: STALE when a newer publication should exist ─────────────────────────────
// PUBLICATION SCHEDULE, ET — A COPY. Canonical: C:\TLADe\config\sessionConfig.ts. Same schedule as
// the TradingView and NT8 scripts: ASIA 18:01 the evening before · EUROPE 03:15 · PRE_OPEN 08:00 ·
// RTH_OPEN 09:30 · OPENING_RANGE 10:30 · CLOSE 13:00. Holidays are not modelled.
const PUB = ["ASIA", "EUROPE", "PRE_OPEN", "RTH_OPEN", "OPENING_RANGE", "CLOSE"];
const PUB_NAME = { ASIA: "Asia", EUROPE: "Europe", PRE_OPEN: "Pre-open", RTH_OPEN: "RTH open", OPENING_RANGE: "Opening range", CLOSE: "Close" };
const GRACE = 10;
const MONTHS = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

function dayNumOf(dateId) {
    const p = String(dateId).split("-").map(Number);
    if (p.length !== 3 || p.some(x => !isFinite(x))) return NaN;
    return Math.floor(Date.UTC(p[0], p[1] - 1, p[2]) / 86400000);
}

function pubKey(dateId, sess) {
    const r = PUB.indexOf(sess), dn = dayNumOf(dateId);
    return r < 0 || !isFinite(dn) ? NaN : dn * 8 + r;
}

function expectedKey(nowMs) {
    const e = etParts(nowMs);
    let day = e.dayNum, s = "ASIA";
    if (e.dow === 6) { day -= 1; s = "CLOSE"; }
    else if (e.dow === 0) {
        if (e.mins >= 18 * 60 + 1 + GRACE) { day += 1; s = "ASIA"; } else { day -= 2; s = "CLOSE"; }
    }
    else if (e.mins >= 18 * 60 + 1 + GRACE) { if (e.dow === 5) s = "CLOSE"; else { day += 1; s = "ASIA"; } }
    else if (e.mins >= 13 * 60 + GRACE) s = "CLOSE";
    else if (e.mins >= 10 * 60 + 30 + GRACE) s = "OPENING_RANGE";
    else if (e.mins >= 9 * 60 + 30 + GRACE) s = "RTH_OPEN";
    else if (e.mins >= 8 * 60 + GRACE) s = "PRE_OPEN";
    else if (e.mins >= 3 * 60 + 15 + GRACE) s = "EUROPE";
    return day * 8 + PUB.indexOf(s);
}

// ── Formatting ───────────────────────────────────────────────────────────────────────────────
const fmt = p => (Math.round(p * 100) / 100).toString();
const dist = d => (d >= 0 ? "+" : "−") + Math.abs(d).toFixed(1);

class TLADeGexLevels {
    init() {
        this.initError = "";
        this.dayStart = null;      // index of the first bar of the last futures day (18:00 ET)
        this.prevDayKey = null;
        this.rthOpen = NaN;        // open of the 09:30 ET bar of the last day
        try {
            const ci = this.contractInfo || {};
            this.product = String(ci.product || "");
            this.family = /^(NQ|MNQ)$/.test(this.product) ? "NQ" : /^(ES|MES)$/.test(this.product) ? "SP" : "";
            const sp = this.props.dataSP, nq = this.props.dataNQ;
            const raw = this.family === "NQ" ? nq : this.family === "SP" ? sp : (sp || nq);
            this.field = this.family === "NQ" ? "Nasdaq data" : this.family === "SP" ? "S&P data" : "S&P data or Nasdaq data";
            this.data = parse(raw);
            this.tick = ci.tickSize || 0.25;
            // Silent above 1H. A chart the platform does not describe is treated as intraday.
            const cd = this.chartDescription;
            this.tfActive = !!this.props.aboveH1 || !cd || cd.underlyingType === "Tick"
                || (cd.underlyingType === "MinuteBar" && (cd.elementSize || 1) <= 60)
                || (cd.underlyingType !== "MinuteBar" && cd.underlyingType !== "DailyBar");
        } catch (e) {
            this.initError = e && e.message ? e.message : String(e);
        }
    }

    // A failure is written on the chart, never swallowed: an indicator that silently draws
    // nothing looks like "no levels today".
    map(d, i) {
        try {
            if (this.initError) throw new Error("init: " + this.initError);
            return this.step(d, i);
        } catch (e) {
            if (!d.isLast()) return {};
            return { graphics: { items: [{ tag: "Text", key: "err", global: true,
                point: { x: op(du(i), "-", px(20)), y: du(d.close()) },
                text: "0DTE GEX error: " + (e && e.message ? e.message : String(e)),
                style: { fontSize: 13, fill: C.ALERT }, textAlignment: "rightMiddle" }] } };
        }
    }

    step(d, i) {
        const ms = tsOf(d);
        const e = etParts(ms);
        // futures day runs 18:00 → 17:00 ET: the day key moves forward at 18:00
        const dayKey = e.mins >= 18 * 60 ? e.dayNum + 1 : e.dayNum;
        if (dayKey !== this.prevDayKey) { this.dayStart = i; this.prevDayKey = dayKey; this.rthOpen = NaN; }
        if (e.mins === 9 * 60 + 30) this.rthOpen = d.open();
        if (!d.isLast()) return {};
        return { graphics: { items: this.draw(d, i) } };
    }

    draw(d, i) {
        const items = [];
        const close = d.close();
        const D = this.data;
        const font = this.props.fontSize;
        const x = du(i);

        if (!D.has) {
            this.text(items, "onb1", op(x, "-", px(320)), op(du(close), "-", px(40)), "0DTE GEX Levels", C.INK, font + 6);
            this.text(items, "onb2", op(x, "-", px(320)), op(du(close), "-", px(18)), "Paste today's data to see the levels", C.INK, font + 1);
            this.text(items, "onb3", op(x, "-", px(320)), du(close), "Open this indicator's settings and paste the data into " + this.field, C.MUTED, font);
            return items;
        }

        // what is wrong with the data, if anything
        const zgL = D.levels.find(l => l.code === "ZG");
        const refPx = zgL ? zgL.price : (D.levels[0] ? D.levels[0].price : NaN);
        const mismatch = isFinite(refPx) && Math.abs(refPx - close) / close > 0.15;
        const unreadable = D.levels.length === 0 && D.prof.length === 0;
        const problem = mismatch ? "This data is not for " + this.product + " — paste the one for this index"
            : unreadable ? "The data cannot be read — paste it again" : "";
        const drawOk = this.tfActive && !problem;

        const full = this.props.view === "full";
        const callC = this.props.theme === "classic" ? C.CALL_CLASSIC : C.CALL;
        const putC = this.props.theme === "classic" ? C.PUT_CLASSIC : C.PUT;
        const L = [];   // { p, name, color, width, style, opacity }
        const add = (p, name, color, width, style, opacity) => {
            const f = L.find(o => Math.abs(o.p - p) < this.tick / 2);
            if (f) f.name += " · " + name;
            else L.push({ p, name, color, width, style, opacity: opacity == null ? 100 : opacity });
        };

        let zgPx = NaN, emHi = NaN, emLo = NaN, emTag = "Expected Move";
        if (drawOk) {
            let emRthW = NaN;
            for (const l of D.levels) {
                if (l.code === "ZG") zgPx = l.price;
                else if (l.code === "EH") emHi = l.price;
                else if (l.code === "EL") emLo = l.price;
                else if (l.code === "EMR") emRthW = l.price;
            }
            const rthBand = isFinite(this.rthOpen) && isFinite(emRthW) && emRthW > 0;
            if (rthBand) { emHi = this.rthOpen + emRthW / 2; emLo = this.rthOpen - emRthW / 2; emTag = "EM RTH"; }

            // system levels first: they keep their colour when a wall shares the price
            for (const l of D.levels) {
                const nm = NAMES[l.code] || l.name;
                if (l.code === "ZG") add(l.price, nm, C.ZG, 2, SOLID);
                else if (l.code === "MP") add(l.price, nm, C.MP, 1, DASHED);
                else if (l.code === "DF" && full) add(l.price, nm, C.DF, 1, DASHED);
            }
            if (rthBand) {
                add(emHi, "EM High RTH", C.EM, 2, DASHED);
                add(emLo, "EM Low RTH", C.EM, 2, DASHED);
            }
            for (const l of D.levels) {
                const nm = NAMES[l.code] || l.name;
                if (l.code === "EH" || l.code === "EL") add(l.price, nm, rthBand ? C.EM_DIM : C.EM, rthBand ? 1 : 2, DASHED);
                else if ((l.code === "VH" || l.code === "VL") && full) add(l.price, nm, C.VOL, 1, DOTTED);
                else if (l.code === "CM" && full) add(l.price, nm, C.CM, 1, SOLID);
            }

            // walls: the terminal's rule — half of N above price and half below, the heaviest on each
            // side by |call GEX| + |put GEX| (5th field). Canonical copy: terminal/services/
            // ladderSelection.ts (selectLadderLevels) and the chart filter in LWChart.tsx.
            const half = Math.ceil(Number(this.props.walls) / 2);
            const walls = D.levels.filter(l => l.code === "CW" || l.code === "PW");
            for (const side of [walls.filter(l => l.price >= close), walls.filter(l => l.price < close)]) {
                side.slice().sort((a, b) => b.mag - a.mag).slice(0, half).forEach((l, rank) => {
                    const isCall = l.code === "CW";
                    // per side, the heaviest is drawn bolder; the rest recede
                    add(l.price, isCall ? "Call Wall" : "Put Wall", isCall ? callC : putC,
                        rank < 1 ? 2 : 1, SOLID, rank < 1 ? 100 : rank < 3 ? 65 : 45);
                });
            }

            const showProf = this.props.profile && D.prof.length > 0;
            const xProf = i + X_OFF;
            const xLbl = xProf + (showProf ? PROF_W : 0) + 2;
            const xLeft = this.dayStart != null ? Math.max(this.dayStart, i - 4000) : i - 100;
            L.forEach((o, n) => {
                items.push({ tag: "LineSegments", key: "lv" + n, global: true,
                    lines: [{ tag: "Line", a: { x: du(xLeft), y: du(o.p) }, b: { x: du(xLbl), y: du(o.p) } }],
                    lineStyle: { lineWidth: o.width, color: o.color, lineStyle: o.style, opacity: o.opacity } });
                this.text(items, "lb" + n, op(du(xLbl), "+", px(4)), du(o.p), fmt(o.p) + "   " + o.name, o.color, font);
            });

            // GEX profile: one bar per strike, calls pink and puts cyan, stronger = more opaque
            if (showProf) {
                let maxF = 0;
                for (const r of D.prof) maxF = Math.max(maxF, Math.abs(r.g));
                if (maxF > 0) {
                    const bars = { call: [], put: [] };
                    for (const r of D.prof) {
                        if (Math.abs(r.k - close) / close * 100 > NEAR_PCT) continue;
                        const inten = Math.abs(r.g) / maxF;
                        const len = Math.max(1, Math.round(inten * PROF_W));
                        bars[r.sign >= 0 ? "call" : "put"].push({ tag: "Line", a: { x: du(xProf), y: du(r.k) }, b: { x: du(xProf + len), y: du(r.k) } });
                    }
                    if (bars.call.length) items.push({ tag: "LineSegments", key: "pc", global: true, lines: bars.call, lineStyle: { lineWidth: 4, color: callC, opacity: 55 } });
                    if (bars.put.length) items.push({ tag: "LineSegments", key: "pp", global: true, lines: bars.put, lineStyle: { lineWidth: 4, color: putC, opacity: 55 } });
                }
            }
        }

        // ── Panel ──
        if (this.props.panel) {
            const rows = [["0DTE GEX", this.product, C.INK, C.MUTED]];
            if (problem) rows.push([problem, "", "#ffffff", C.ALERT]);
            else if (!this.tfActive) rows.push(["Hidden above 1H (settings → Draw above 1H)", "", C.MUTED, C.MUTED]);
            else {
                const held = pubKey(D.pubDate, D.pubSess);
                const stale = isFinite(held) && held < expectedKey(Date.now());
                const dn = dayNumOf(D.pubDate);
                const pubTxt = !isFinite(held) ? "Publication unknown"
                    : new Date(dn * 86400000).getUTCDate() + " " + MONTHS[new Date(dn * 86400000).getUTCMonth()] + " · "
                      + (PUB_NAME[D.pubSess] || D.pubSess) + " " + D.pubHhmm + " ET";
                rows.push(["Data", pubTxt + (stale ? " · STALE" : ""), C.MUTED, stale ? C.ALERT : C.INK]);
                if (stale) rows.push(["A newer session is out: paste its data in the settings", "", C.ALERT, C.ALERT]);
                if (isFinite(zgPx)) rows.push(["Zero Gamma", fmt(zgPx) + "   " + dist(zgPx - close), C.ZG, C.INK]);
                let up = null, dn2 = null;
                for (const o of L) {
                    if (o.p > close && (!up || o.p < up.p)) up = o;
                    if (o.p <= close && (!dn2 || o.p > dn2.p)) dn2 = o;
                }
                if (up) rows.push(["Above", up.name + "  " + fmt(up.p) + "   " + dist(up.p - close), C.MUTED, up.color]);
                if (dn2) rows.push(["Below", dn2.name + "  " + fmt(dn2.p) + "   " + dist(dn2.p - close), C.MUTED, dn2.color]);
                if (isFinite(emHi) && isFinite(emLo)) rows.push([emTag, fmt(emLo) + " – " + fmt(emHi), C.EM, C.INK]);
            }
            this.panel(items, rows, font);
        }
        return items;
    }

    text(items, key, x, y, txt, color, size) {
        items.push({ tag: "Text", key, global: true, point: { x, y }, text: txt,
            style: { fontSize: size, fill: color }, textAlignment: "leftMiddle" });
    }

    // The panel lives in screen space, anchored to the chosen corner of the chart frame.
    panel(items, rows, font) {
        const corner = this.props.corner;   // "br" | "bl" | "tr" | "tl"
        const right = corner === "br" || corner === "tr";
        const bottom = corner === "br" || corner === "bl";
        const lineH = font + 7, w = 430, pad = 10;
        const h = rows.length * lineH + pad * 2;
        const origin = { cs: "frame", h: right ? "right" : "left", v: bottom ? "bottom" : "top" };
        const x0 = 12, y0 = 12;
        items.push({ tag: "Shapes", key: "pbg", global: true, origin,
            primitives: [{ tag: "Rectangle", position: { x: px(x0), y: px(y0) }, size: { width: px(w), height: px(h) } }],
            fillStyle: { color: C.PANEL, opacity: 92 } });
        rows.forEach((r, n) => {
            const y = px(y0 + pad + n * lineH + lineH / 2);
            items.push({ tag: "Text", key: "pl" + n, global: true, origin, point: { x: px(x0 + pad), y },
                text: r[0], style: { fontSize: n === 0 ? font + 2 : font, fill: r[2] }, textAlignment: "leftMiddle" });
            if (r[1]) items.push({ tag: "Text", key: "pr" + n, global: true, origin, point: { x: px(x0 + w - pad), y },
                text: r[1], style: { fontSize: font, fill: r[3] }, textAlignment: "rightMiddle" });
        });
    }
}

module.exports = {
    name: "tladeGexLevels",
    description: "0DTE GEX Levels",
    calculator: TLADeGexLevels,
    params: {
        dataSP: predef.paramSpecs.text(__SAMPLE_SP__),
        dataNQ: predef.paramSpecs.text(__SAMPLE_NQ__),
        view: predef.paramSpecs.enum({ clean: "Clean", full: "Full" }, "clean"),
        walls: predef.paramSpecs.enum({ 6: "6", 10: "10", 16: "16", 20: "20", 30: "30" }, "6"),
        profile: predef.paramSpecs.bool(true),
        panel: predef.paramSpecs.bool(true),
        corner: predef.paramSpecs.enum({ br: "Bottom right", bl: "Bottom left", tr: "Top right", tl: "Top left" }, "br"),
        theme: predef.paramSpecs.enum({ default: "Default", classic: "Classic" }, "default"),
        fontSize: predef.paramSpecs.number(11, 1, 8),
        aboveH1: predef.paramSpecs.bool(false)
    },
    inputType: meta.InputType.BARS,
    tags: ["Drawings"]
};
