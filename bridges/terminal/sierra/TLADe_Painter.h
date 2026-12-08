// TLADe Terminal — the picture, in GDI+ (C++), for the Sierra Chart study (TLADe_Terminal.cpp) and its offline smoke render.
//
// A port of ATAS's OnRender (tools/indicatorV3/atas/TLADeTerminalATAS.cs) by way of the Quantower painter
// (tools/indicatorV3/quantower/TLADeTerminalQT.cs, TLADeQtPainter), which is the same picture in System.Drawing = GDI+:
// the same order, colours, alphas, widths, dashes, fonts and texts. It knows no ACSIL type: a Graphics, a rectangle, a
// ViewState and two coordinate functions, so it can be run on a memory bitmap.
//
// Every clip is Graphics::Save / IntersectClip / Restore: no clip outlives the block that set it (MotiveWave's lesson: a
// cumulative clip with no restore made the column texts vanish). The two columns are opaque and painted last.
#pragma once

#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <objidl.h>
#include <gdiplus.h>

#include <algorithm>
#include <cmath>
#include <functional>
#include <map>
#include <memory>
#include <string>
#include <utility>
#include <vector>

#include "calc/tlade_calc.h"

namespace tlade_paint {

using namespace tlade;
namespace G = Gdiplus;

enum class ViewTab { TotalGex = 0, NetGex = 1 };

/// UTF-8 → UTF-16 (GDI+ draws wide strings; the calc library's texts are UTF-8).
inline std::wstring W(const std::string& s)
{
    if (s.empty()) return std::wstring();
    int n = MultiByteToWideChar(CP_UTF8, 0, s.data(), (int)s.size(), nullptr, 0);
    std::wstring w(n, L'\0');
    MultiByteToWideChar(CP_UTF8, 0, s.data(), (int)s.size(), &w[0], n);
    return w;
}

/// .NET's (int)Math.Round(float): to nearest, ties to even.
inline int R(float v) { return (int)std::nearbyint(v); }

/// ToString("0.00", InvariantCulture) — .NET's own steps (the calc library's format00).
inline std::string F2(double v) { return dn::format00(v); }

/// ToString("0") / ToString("0.0"), InvariantCulture, for the mass labels: half away from zero on the decimal digits.
inline std::string FN(double v, int decimals)
{
    double m = decimals == 0 ? 1 : 10;
    double r = dn::roundAwayFromZero(v * m) / m;
    char buf[64];
    std::snprintf(buf, sizeof buf, decimals == 0 ? "%.0f" : "%.1f", r);
    return buf;
}

class Painter
{
public:
    // What the indicator's settings say, set before each paint (ATAS's properties).
    ViewTab View = ViewTab::TotalGex;
    int GexColumnWidth = 140, AnalysisColumnWidth = 190;
    bool ShowLevelLines = true, ShowWorldlines = true, ShowBreakouts = false, ShowFvg = false, ShowSessionAvwap = false,
         ShowSessionBoxes = false, ShowPaLevels = false;
    bool ShowCharmMagnet = true, ShowDayRange = true;
    bool Fine = true;
    std::string BarsNote, Status, IdentText;
    // Where the two badges sit under the platform's own texts at the top of the plot (ATAS: 4 for both). Set by the study.
    float GexBadgeTop = 4, AnalysisBadgeTop = 4;
    double TickSize = 0.25;
    // Added to every price the picture writes (never to where it draws): a chart priced on another scale than the levels
    // (MetaTrader 5's cash CFDs: the futures price less the spread). 0 on the futures platforms.
    double PriceShift = 0;

    ~Painter() { Release(); }

    /// Frees the GDI+ objects held between paints (fonts, the string format): call it before GdiplusShutdown.
    void Release() { _fonts.clear(); _typo.reset(); }

    /// ATAS's OnRender: the whole picture. Y: price → y pixel. X: Unix ms → x pixel (NaN: no chart bars; far left: before
    /// the first bar). firstVisibleMs: an hour before the first visible bar.
    void Paint(G::Graphics& g, const G::Rect& region, const ViewState& v,
               const std::function<float(double)>& Y, const std::function<float(int64_t)>& X, int64_t firstVisibleMs)
    {
        _g = &g; _v = &v; _x = &X; _firstVisible = firstVisibleMs;
        _font = Font(L"Segoe UI", 11, true);
        G::GraphicsState outer = g.Save();
        float panelX = (float)region.X, panelY = (float)region.Y, panelW = (float)region.Width, H = (float)region.Height;
        try
        {
            g.SetSmoothingMode(G::SmoothingModeNone);
            g.SetPixelOffsetMode(G::PixelOffsetModeNone);
            g.SetTextRenderingHint(G::TextRenderingHintAntiAliasGridFit);
            g.SetInterpolationMode(G::InterpolationModeBilinear);
            float gexW = (float)GexColumnWidth, anaW = (float)AnalysisColumnWidth;
            float gexX = panelX, anaX = panelX + panelW - anaW;   // GEX column on the left, Analysis on the right (LWChart.tsx:6120, :6243)
            float x0 = gexX + gexW, x1 = anaX;                     // the chart between the two columns
            float top = panelY, bottom = panelY + H;
            bool fine = Fine;

            if (!Status.empty() || v.Profile.empty())
            {
                Text("TLADe v3: " + (Status.empty() ? std::string("no profile") : Status), panelX + 10, panelY + GexBadgeTop + 8, false, RgbDown);
                g.Restore(outer);
                return;
            }

            Clipped(G::RectF(x0, top, x1 - x0, H), [&]()
            {
                // The Quantum field (TOT GEX view): shade and glow under the level lines, the mass labels over them.
                if (View == ViewTab::TotalGex) DrawField(x0, x1 - x0, top, bottom, Y, false);
                if (fine && ShowSessionBoxes) DrawSessionBoxes(x0, x1, top, bottom, Y);
                if (fine && ShowFvg) DrawFvg(Y);

                // The chart's level lines across the price panel, up to the Analysis column, in their colour and style.
                if (ShowLevelLines)
                    for (auto& l : v.Loaded)
                    {
                        float y = Y(l.Price);
                        if (y < top || y > bottom) continue;
                        float d44[] = { 4, 4 };
                        Line(x0, y, x1, y, l.Rgb, 1, l.Width, l.Dashed ? d44 : nullptr, 2);
                    }
                // LWChart.tsx's own price lines beside the levels: the Charm Magnet (orange, 2px, solid) and Day High / Day
                // Low (dotted 1px, bull and bear colours). They are not level lines: they do not continue across the columns.
                std::vector<ViewLevel> dayLines;
                if (ShowCharmMagnet && v.HasCharmMagnet)
                {
                    dayLines.push_back(v.CharmMagnet);
                    float yc = Y(v.CharmMagnet.Price);
                    if (yc >= top && yc <= bottom) Line(x0, yc, x1, yc, v.CharmMagnet.Rgb, 1, v.CharmMagnet.Width);
                }
                if (ShowDayRange && v.HasDayRange)
                {
                    ViewLevel hi; hi.Price = v.DayRange[0]; hi.Title = "Day High"; Set(hi.Rgb, RgbBull); hi.Width = 1;
                    ViewLevel lo; lo.Price = v.DayRange[1]; lo.Title = "Day Low"; Set(lo.Rgb, RgbBear); lo.Width = 1;
                    for (auto* l : { &hi, &lo })
                    {
                        dayLines.push_back(*l);
                        float yd = Y(l->Price);
                        float d11[] = { 1, 1 };
                        if (yd >= top && yd <= bottom) Line(x0, yd, x1, yd, l->Rgb, 1, 1, d11, 2);
                    }
                }

                if (fine && ShowSessionAvwap) DrawSessionAvwap(x0, x1, top, bottom, Y);
                if (fine && ShowPaLevels) DrawPaLevels(x0, x1, top, bottom, Y);
                if (fine && ShowBreakouts) DrawBreakouts(x0, x1, top, bottom, Y);
                if (fine && ShowWorldlines) DrawWorldlines(x0, x1, top, bottom, Y);
                if (View == ViewTab::TotalGex) DrawField(x0, x1 - x0, top, bottom, Y, true);

                // The titles, as the terminal's left price axis shows them: the price on a plate of the line's colour, then
                // the title. A plate that would overlap the one above it moves down to clear it.
                if (ShowLevelLines || !dayLines.empty())
                {
                    std::vector<std::pair<float, const ViewLevel*>> shown;
                    if (ShowLevelLines)
                        for (auto& l : v.Loaded) { float y0 = Y(l.Price); if (y0 >= top && y0 <= bottom) shown.emplace_back(y0, &l); }
                    for (auto& l : dayLines) { float y0 = Y(l.Price); if (y0 >= top && y0 <= bottom) shown.emplace_back(y0, &l); }
                    // List.Sort by y (unstable in .NET; equal y are equal plates in any order but their titles).
                    std::stable_sort(shown.begin(), shown.end(), [](const auto& a, const auto& b) { return a.first < b.first; });
                    float last = -INFINITY;
                    for (auto& kv : shown)
                    {
                        const ViewLevel& l = *kv.second;
                        float y = std::max(kv.first, last + 16);
                        last = y;
                        // Dark text on a light plate, white on a dark one (as LightweightCharts picks its label text).
                        const int* ink = (0.299 * l.Rgb[0] + 0.587 * l.Rgb[1] + 0.114 * l.Rgb[2]) > 160 ? Ink : White;
                        // The price axis label of a LightweightCharts price line: always two decimals ("Day High 7331.00").
                        std::string price = F2(dn::round((l.Price + PriceShift) * 100) / 100);
                        float pw = TextW(price) + 8, tw = TextW(l.Title) + 8, h = 15;
                        Fill(x0 + 2, y - h / 2, pw, h, l.Rgb, 1);
                        Text(price, x0 + 6, y, false, ink);
                        Fill(x0 + 2 + pw + 2, y - h / 2, tw, h, l.Rgb, 1);
                        Text(l.Title, x0 + 2 + pw + 6, y, false, ink);
                    }
                }
                if (!BarsNote.empty()) Text(BarsNote, x0 + 10, bottom - 12, false, RgbDaily, 0.9);
            });

            // The two columns, last, over the price bars: an opaque ground and the level lines continuing across them,
            // thin and light (alpha .55).
            const float cols[2][2] = { { anaX, anaW }, { gexX, gexW } };
            for (auto& col : cols)
            {
                Fill(col[0], top, col[1], H, Ink, 1);
                float edge = col[0] == gexX ? col[0] + col[1] - 1 : col[0];   // the border on the chart's side
                const int border[3] = { 51, 65, 85 };
                Line(edge, top, edge, bottom, border, 1, 1);
                for (auto& l : v.Loaded)
                {
                    float y = Y(l.Price);
                    if (y < top || y > bottom) continue;
                    Line(col[0], y, col[0] + col[1], y, l.Rgb, 0.55, l.Width);
                }
            }

            Clipped(G::RectF(anaX, top, anaW, H), [&]() { DrawAnalysis(anaX, anaW, top, bottom, Y); });
            Clipped(G::RectF(gexX, top, gexW, H), [&]() { DrawGex(gexX, gexW, top, bottom, Y); });
        }
        catch (const std::exception& e)
        {
            try { Text(std::string("TLADe v3: ") + e.what(), panelX + 10, panelY + GexBadgeTop + 8, false, RgbDown); } catch (...) { }
        }
        g.Restore(outer);
        _g = nullptr; _v = nullptr; _x = nullptr;
    }

private:
    // ── The terminal's constants (LWChart.tsx) ────────────────────────────────────────────────────────────
    static constexpr float RangeLine = 4, StagesX = 27;                // ANALYSIS_RANGE_LINE, ANALYSIS_STAGES_X
    static constexpr int RgbBull[3] = { 34, 211, 238 };               // GexProfilePrimitive._bullColor
    static constexpr int RgbBear[3] = { 244, 114, 182 };              // GexProfilePrimitive._bearColor
    static constexpr int RgbSlate[3] = { 148, 163, 184 };             // inactive strikes
    static constexpr int RgbRange[3] = { 255, 255, 255 };             // FIELD_RGB
    static constexpr int RgbDaily[3] = { 245, 158, 11 };
    static constexpr int RgbPinch[3] = { 148, 163, 184 };
    static constexpr int RgbUp[3] = { 34, 197, 94 };
    static constexpr int RgbDown[3] = { 239, 68, 68 };
    static constexpr int RgbBadgeText[3] = { 203, 213, 225 };
    static constexpr int RgbPreEu[3] = { 251, 191, 36 }, RgbPre[3] = { 168, 85, 247 }, RgbPa[3] = { 156, 163, 175 };   // #fbbf24 #a855f7 #9ca3af
    static constexpr int RgbBoBull[3] = { 34, 197, 94 }, RgbBoBear[3] = { 239, 68, 68 };                  // #22c55e / #ef4444
    static constexpr int RgbAsia[3] = { 255, 152, 0 }, RgbEu[3] = { 38, 166, 154 }, RgbUs[3] = { 41, 98, 255 };  // #FF9800 #26A69A #2962FF
    static constexpr int Ink[3] = { 10, 14, 23 }, White[3] = { 255, 255, 255 };

    G::Graphics* _g = nullptr;
    const ViewState* _v = nullptr;
    G::Font* _font = nullptr;
    const std::function<float(int64_t)>* _x = nullptr;
    int64_t _firstVisible = 0;
    std::map<std::wstring, std::unique_ptr<G::Font>> _fonts;

    static void Set(int dst[3], const int src[3]) { dst[0] = src[0]; dst[1] = src[1]; dst[2] = src[2]; }

    std::unique_ptr<G::StringFormat> _typo;

    // Tight boxes (no GDI+ padding), trailing spaces counted, one line, never clipped by the layout box.
    G::StringFormat& Typo()
    {
        if (!_typo)
        {
            _typo.reset(G::StringFormat::GenericTypographic()->Clone());
            _typo->SetFormatFlags(_typo->GetFormatFlags() | G::StringFormatFlagsMeasureTrailingSpaces | G::StringFormatFlagsNoWrap | G::StringFormatFlagsNoClip);
        }
        return *_typo;
    }

    // ── Painting helpers ──────────────────────────────────────────────────────────────────────────────────
    G::Font* Font(const wchar_t* family, float px, bool bold)
    {
        std::wstring k = std::wstring(family) + L"|" + std::to_wstring(px) + (bold ? L"b" : L"");
        auto it = _fonts.find(k);
        if (it != _fonts.end()) return it->second.get();
        auto f = std::make_unique<G::Font>(family, px, bold ? G::FontStyleBold : G::FontStyleRegular, G::UnitPixel);
        G::Font* p = f.get();
        _fonts[k] = std::move(f);
        return p;
    }
    G::Font* Mono(float px) { return Font(L"Consolas", px, true); }

    static G::Color C(const int rgb[3], double a)
    {
        int alpha = (int)std::nearbyint(std::max(0.0, std::min(1.0, a)) * 255);
        return G::Color((BYTE)alpha, (BYTE)rgb[0], (BYTE)rgb[1], (BYTE)rgb[2]);
    }

    // GDI+ counts the dash pattern in pen widths, as ATAS's RenderPen and System.Drawing's Pen.DashPattern.
    static std::unique_ptr<G::Pen> Pen(const int rgb[3], double a, float width, const float* dash = nullptr, int n = 0)
    {
        auto p = std::make_unique<G::Pen>(C(rgb, a), width);
        if (dash) p->SetDashPattern(dash, n);
        return p;
    }

    float TextW(const std::string& t, G::Font* font = nullptr)
    {
        if (t.empty()) return 0;
        std::wstring w = W(t);
        G::RectF box;
        _g->MeasureString(w.c_str(), (INT)w.size(), font ? font : _font, G::PointF(0, 0), &Typo(), &box);
        return box.Width;
    }

    // textBaseline 'middle', textAlign left or right
    // The publication's name under the GEX badge, wrapped on spaces to the column's width: a long session name
    // ("SPX 2026-12-07 OPENING_RANGE", or the API note after it) is not cut at the column's edge.
    void IdentLines(const std::string& t, float right, float maxW, float y)
    {
        std::vector<std::string> lines;
        std::string cur;
        size_t a = 0;
        for (;;)
        {
            size_t b = t.find(' ', a);
            std::string word = t.substr(a, b == std::string::npos ? std::string::npos : b - a);
            std::string cand = cur.empty() ? word : cur + " " + word;
            if (!cur.empty() && TextW(cand) > maxW) { lines.push_back(cur); cur = word; } else cur = cand;
            if (b == std::string::npos) break;
            a = b + 1;
        }
        lines.push_back(cur);
        for (size_t i = 0; i < lines.size(); i++) Text(lines[i], right, y + (float)i * 14, true, RgbSlate);
    }

    void Text(const std::string& t, float x, float y, bool right, const int rgb[3], double a = 1, G::Font* font = nullptr)
    {
        if (t.empty()) return;
        G::Font* f = font ? font : _font;
        std::wstring w = W(t);
        G::RectF sz;
        _g->MeasureString(w.c_str(), (INT)w.size(), f, G::PointF(0, 0), &Typo(), &sz);
        G::SolidBrush b(C(rgb, a));
        _g->DrawString(w.c_str(), (INT)w.size(), f, G::PointF((float)R(right ? x - sz.Width : x), (float)R(y - sz.Height / 2.0f)), &Typo(), &b);
    }

    void Fill(float x, float y, float w, float h, const int rgb[3], double a)
    {
        if (w <= 0 || h <= 0) return;
        G::SolidBrush b(C(rgb, a));
        _g->FillRectangle(&b, G::Rect(R(x), R(y), std::max(1, R(w)), std::max(1, R(h))));
    }

    void Stroke(float x, float y, float w, float h, const int rgb[3], double a, const float* dash = nullptr, int n = 0)
    {
        if (w <= 0 || h <= 0) return;
        auto p = Pen(rgb, a, 1, dash, n);
        _g->DrawRectangle(p.get(), G::Rect(R(x), R(y), std::max(1, R(w)), std::max(1, R(h))));
    }

    void Line(float x0, float y0, float x1, float y1, const int rgb[3], double a, float width, const float* dash = nullptr, int n = 0)
    {
        auto p = Pen(rgb, a, width, dash, n);
        _g->DrawLine(p.get(), R(x0), R(y0), R(x1), R(y1));
    }

    void Polyline(const std::vector<G::Point>& pts, const int rgb[3], double a, float width, const float* dash, int n)
    {
        if (pts.size() < 2) return;
        G::SmoothingMode mode = _g->GetSmoothingMode();
        _g->SetSmoothingMode(G::SmoothingModeAntiAlias);
        auto p = Pen(rgb, a, width, dash, n);
        p->SetLineJoin(G::LineJoinRound);
        _g->DrawLines(p.get(), pts.data(), (INT)pts.size());
        _g->SetSmoothingMode(mode);
    }

    void Ellipse(const G::Color& c, const G::Rect& r)
    {
        G::SmoothingMode mode = _g->GetSmoothingMode();
        _g->SetSmoothingMode(G::SmoothingModeAntiAlias);
        G::SolidBrush b(c);
        _g->FillEllipse(&b, r);
        _g->SetSmoothingMode(mode);
    }

    static void Rounded(G::GraphicsPath& path, const G::Rect& r, float radius)
    {
        float d = radius * 2;
        path.AddArc((float)r.X, (float)r.Y, d, d, 180, 90);
        path.AddArc((float)(r.X + r.Width) - d, (float)r.Y, d, d, 270, 90);
        path.AddArc((float)(r.X + r.Width) - d, (float)(r.Y + r.Height) - d, d, d, 0, 90);
        path.AddArc((float)r.X, (float)(r.Y + r.Height) - d, d, d, 90, 90);
        path.CloseFigure();
    }

    // LWChart.tsx columnBadge: a dark rounded tag in the column's top corner.
    void Badge(float x0, float w, const std::string& text, const int rgb[3], bool rightSide, float y)
    {
        float pad = 5, h = 15, total = TextW(text) + pad * 2;
        float x = rightSide ? x0 + w - total - 10 : x0 + 10;
        G::Rect rect(R(x), R(y), R(total), R(h));
        G::SmoothingMode mode = _g->GetSmoothingMode();
        _g->SetSmoothingMode(G::SmoothingModeAntiAlias);
        {
            G::GraphicsPath path;
            Rounded(path, rect, 3);
            const int fill[3] = { 15, 23, 42 }, border[3] = { 100, 116, 139 };
            G::SolidBrush b(C(fill, 0.9));
            auto p = Pen(border, 0.55, 1);
            _g->FillPath(&b, &path);
            _g->DrawPath(p.get(), &path);
        }
        _g->SetSmoothingMode(mode);
        Text(text, x + pad, y + h / 2 + 1, false, rgb);
    }

    std::string Fmt(double p) const { return TerminalView::fmt(p + PriceShift); }
    std::string P2(double p) const { return F2(p + PriceShift); }

    float XAt(int64_t ms) const { return (*_x)(ms); }
    int64_t FirstVisibleMs() const { return _firstVisible; }

    // A clip that ends with its block: Save, intersect, Restore. Nothing set here outlives it.
    template <class F> void Clipped(const G::RectF& r, F draw)
    {
        G::GraphicsState st = _g->Save();
        try { _g->IntersectClip(r); draw(); }
        catch (...) { _g->Restore(st); throw; }
        _g->Restore(st);
    }

    // LWChart.tsx worldline effect: colour bull/bear, alpha by intensity (STRONG .95, REGULAR .75, WEAK .5; dead .55), width
    // by intensity (3/2/1), dashed when dead. A live line: the dotted ray to "H1 <value> check point" at the chart's right
    // edge and the dot on its last point. Its holds: ▲ 4 ticks under the low (long), ▼ over the high (short).
    void DrawWorldlines(float x0, float x1, float top, float bottom, const std::function<float(double)>& Y)
    {
        auto& list = _v->Wl;
        if (list.empty()) return;
        int64_t firstVisible = FirstVisibleMs();
        double tick = TickSize;
        G::Font* lab = Mono(10);
        G::Font* mark = Font(L"Segoe UI Symbol", 10, false);
        for (auto& w : list)
        {
            const int* rgb = w.Bull ? RgbBull : RgbBear;
            double alpha = !w.Alive ? 0.55 : w.Intensity == "STRONG" ? 0.95 : w.Intensity == "REGULAR" ? 0.75 : 0.50;
            float width = w.Intensity == "STRONG" ? 3.0f : w.Intensity == "REGULAR" ? 2.0f : 1.0f;
            std::vector<G::Point> pts;
            for (size_t k = 0; k < w.Series.size(); k++)
            {
                auto& p = w.Series[k];
                if (p.Ts < firstVisible && !(k + 1 < w.Series.size() && w.Series[k + 1].Ts >= firstVisible)) continue;
                pts.emplace_back(R(XAt(p.Ts)), R(Y(p.Value)));
            }
            // LightweightCharts LineStyle.Dashed: dashes of twice the width (counted in widths).
            float d22[] = { 2, 2 };
            Polyline(pts, rgb, alpha, width, w.Alive ? nullptr : d22, 2);
            if (!w.Alive || w.Series.empty()) continue;

            auto& last = w.Series.back();
            float ax = XAt(last.Ts), ay = Y(last.Value);
            if (ay >= top && ay <= bottom)
            {
                if (ax >= x0 && ax <= x1)
                {
                    Ellipse(C(rgb, 0.25), G::Rect(R(ax - 6), R(ay - 6), 12, 12));
                    Ellipse(C(rgb, 1), G::Rect(R(ax - 3), R(ay - 3), 6, 6));
                }
                EdgeLabel("H1 " + P2(last.Value) + " check point", ax, ay, rgb, x0, x1, lab);
            }
            for (auto& h : w.Holds)
            {
                float hx = XAt(h.Ts);
                if (hx < x0 || hx > x1) continue;
                float hy = w.Bull ? Y(h.Low - 4 * tick) : Y(h.High + 4 * tick);
                std::string m = w.Bull ? u8"▲" : u8"▼";
                Text(m, hx - TextW(m, mark) / 2, hy, false, w.Bull ? RgbUp : RgbDown, 1, mark);
            }
        }
    }

    // AvwapLabelPrimitive: from the last point a dotted ray (2,3) at alpha .7 to the label at the chart's right edge; with
    // no room, the label right after the point, kept inside the chart.
    void EdgeLabel(const std::string& text, float ax, float ay, const int rgb[3], float x0, float x1, G::Font* font)
    {
        float lw = TextW(text, font), pad = 6, lineEnd = x1 - lw - pad * 2;
        float from = std::max(ax, x0);
        if (lineEnd > from)
        {
            float d23[] = { 2, 3 };
            Line(from, ay, lineEnd, ay, rgb, 0.7, 1, d23, 2);
            Text(text, lineEnd + pad, ay, false, rgb, 1, font);
        }
        else
            Text(text, std::max(x0, std::min(from + pad, x1 - lw - pad)), ay, false, rgb, 1, font);
    }

    // LWChart.tsx session AVWAP: four lines of width 2 — Asia #FF9800, EU #26A69A, US and US PD #2962FF — and their labels.
    void DrawSessionAvwap(float x0, float x1, float top, float bottom, const std::function<float(double)>& Y)
    {
        if (!_v->HasAv) return;
        auto& av = _v->Av;
        int64_t firstVisible = FirstVisibleMs();
        G::Font* lab = Mono(10);
        struct Cur { const std::vector<AvwapPoint>* s; const int* rgb; const char* name; };
        Cur curs[4] = { { &av.Asia, RgbAsia, "Asia" }, { &av.Eu, RgbEu, "EU" }, { &av.Us, RgbUs, "US" }, { &av.Prev, RgbUs, "US PD" } };
        for (auto& cur : curs)
        {
            auto& s = *cur.s;
            if (s.empty()) continue;
            std::vector<G::Point> pts;
            for (size_t k = 0; k < s.size(); k++)
            {
                int64_t ms = s[k].T * 1000LL;
                if (ms < firstVisible && !(k + 1 < s.size() && s[k + 1].T * 1000LL >= firstVisible)) continue;
                pts.emplace_back(R(XAt(ms)), R(Y(s[k].V)));
            }
            Polyline(pts, cur.rgb, 1, 2, nullptr, 0);
            auto& last = s.back();
            float ay = Y(last.V);
            if (ay >= top && ay <= bottom)
                EdgeLabel(std::string(cur.name) + " " + P2(last.V), XAt(last.T * 1000LL), ay, cur.rgb, x0, x1, lab);
        }
    }

    // LWChart.tsx breakout rays: from the bar that made the level to the label at the right edge, "▲ BO L H1 +FVG 7339.25".
    void DrawBreakouts(float x0, float x1, float top, float bottom, const std::function<float(double)>& Y)
    {
        auto& list = _v->Bo;
        if (list.empty()) return;
        G::Font* lab = Mono(10);
        for (auto& bo : list)
        {
            float y = Y(bo.Price);
            if (y < top || y > bottom) continue;
            float ax = std::max(x0, XAt(bo.Time));
            if (ax >= x1 - 4) continue;
            int n = bo.Tf == "D" ? 3 : bo.Tf == "H4" ? 2 : 1;
            std::string tri;
            for (int i = 0; i < n; i++) tri += bo.Bull ? u8"▲" : u8"▼";
            std::string text = tri + " BO " + (bo.Bull ? "L" : "S") + " " + bo.Tf + (bo.HasFvg ? " +FVG" : "") + " " + P2(bo.Price);
            LevelRay(text, ax, y, bo.Bull ? RgbBoBull : RgbBoBear, x1, lab);
        }
    }

    // LevelRayPrimitive: solid ray, width 1, alpha .9, the label on a dark plate in the line's colour. No room: nothing.
    void LevelRay(const std::string& text, float ax, float y, const int rgb[3], float x1, G::Font* lab)
    {
        float lw = TextW(text, lab), pad = 6, lineEnd = x1 - lw - pad * 2;
        if (lineEnd <= ax) return;
        Line(ax, y, lineEnd, y, rgb, 0.9, 1);
        const int plate[3] = { 13, 17, 23 };
        Fill(lineEnd + pad / 2, y - 8, lw + pad, 16, plate, 0.85);
        Text(text, lineEnd + pad, y, false, rgb, 1, lab);
    }

    // LWChart.tsx PA rays: "PDH 7400.25" in #9ca3af, from the previous day's (week's) bar.
    void DrawPaLevels(float x0, float x1, float top, float bottom, const std::function<float(double)>& Y)
    {
        auto& list = _v->Pa;
        if (list.empty()) return;
        G::Font* lab = Mono(10);
        for (auto& l : list)
        {
            if (!l.AnchorSec || *l.AnchorSec <= 0) continue;
            float y = Y(l.Price);
            if (y < top || y > bottom) continue;
            float ax = std::max(x0, XAt(*l.AnchorSec * 1000LL));
            if (ax >= x1 - 4) continue;
            LevelRay(l.Label + " " + P2(l.Price), ax, y, RgbPa, x1, lab);
        }
    }

    // LWChart.tsx SessionBoxPrimitive: fill .10, dashed border (3,3) .6, the session's name at the top right, alpha .8.
    void DrawSessionBoxes(float x0, float x1, float top, float bottom, const std::function<float(double)>& Y)
    {
        auto& list = _v->Boxes;
        if (list.empty()) return;
        int64_t firstVisible = FirstVisibleMs();
        G::Font* lab = Mono(9);
        for (auto& b : list)
        {
            if (b.End < firstVisible) continue;
            const int* rgb = b.Session == "Asia" ? RgbAsia : b.Session == "PreEU" ? RgbPreEu : b.Session == "EU" ? RgbEu : b.Session == "Pre" ? RgbPre : RgbUs;
            float l = XAt(b.Start), r = XAt(b.End), ya = Y(b.High), yb = Y(b.Low);
            float left = std::min(l, r), right = std::max(l, r), t = std::min(ya, yb), bt = std::max(ya, yb);
            Fill(left, t, right - left, bt - t, rgb, 0.10);
            float d33[] = { 3, 3 };
            Stroke(left, t, right - left, bt - t, rgb, 0.6, d33, 2);
            Text(b.Session, right - 4, t + 11, true, rgb, 0.8, lab);
        }
    }

    // LWChart.tsx FVGBoxPrimitive: from the pattern's first bar to the last bar, fill .22 and dotted border .55 (mitigated .08 / .25).
    void DrawFvg(const std::function<float(double)>& Y)
    {
        auto& list = _v->Bo;
        if (list.empty()) return;
        G::Font* lab = Mono(8);
        for (auto& bo : list)
        {
            if (!bo.HasFvg || !bo.FvgTop || !bo.FvgBottom || !bo.FvgTime) continue;
            float l = XAt(*bo.FvgTime), r = XAt(_v->LastBarMs);
            float ya = Y(*bo.FvgTop), yb = Y(*bo.FvgBottom);
            float left = std::min(l, r), right = std::max(l, r), t = std::min(ya, yb), bt = std::max(ya, yb);
            const int* rgb = bo.Bull ? RgbBoBull : RgbBoBear;
            Fill(left, t, right - left, bt - t, rgb, bo.FvgMitigated ? 0.08 : 0.22);
            float d23[] = { 2, 3 };
            Stroke(left, t, right - left, bt - t, rgb, bo.FvgMitigated ? 0.25 : 0.55, d23, 2);
            Text("FVG " + bo.Tf + (bo.FvgMitigated ? u8"·m" : ""), right - 3, t + 9, true, rgb, bo.FvgMitigated ? 0.4 : 0.75, lab);
        }
    }

    // LWChart.tsx QuantumRadarPrimitive: in the left 48% of the chart, per node a bar as wide as its mass, shaded from its
    // strike to its Lagrange points, a glow on the strike, and "<mass> wall|magnet" on a dark plate. Two passes.
    void DrawField(float fx, float Wd, float top, float bottom, const std::function<float(double)>& Y, bool labels)
    {
        auto& nodes = _v->Nodes;
        if (nodes.empty()) return;
        float fieldW = Wd * 0.48f;
        double maxMass = 0;
        for (auto& n : nodes) if (n.Mass > maxMass) maxMass = n.Mass;
        if (maxMass <= 0) return;
        if (!labels)
        {
            G::Font* hdr = Mono(9);
            const int amber[3] = { 251, 191, 36 };
            std::string q = u8"Ψ QUANT";
            Text(q, fx + fieldW * 0.45f - TextW(q, hdr) / 2, top + 14, false, amber, 0.18, hdr);
            float d36[] = { 3, 6 };
            Line(fx + fieldW, top, fx + fieldW, bottom, White, 0.06, 1, d36, 2);
        }
        for (auto& n : nodes)
        {
            float yCtr = Y(n.Price);
            if (yCtr < top - 40 || yCtr > bottom + 40) continue;
            const int* rgb = n.Wall ? RgbBear : RgbBull;
            double massRatio = n.Mass / maxMass;
            float barW = (float)std::max(12.0, massRatio * fieldW * 0.40), barX = fx + fieldW * 0.5f - barW / 2;
            if (!labels)
            {
                if (n.LagUp && n.LagDown)
                {
                    // The terminal's five stops (0, peak .3, peak, peak .3, 0) are four linear pieces: four two-stop fills.
                    float yUp = Y(*n.LagUp), yDown = Y(*n.LagDown);
                    float yA = std::min(yUp, yDown), bandH = std::max(2.0f, std::fabs(yDown - yUp));
                    double at = std::min(1.0, std::max(0.0, (double)(yCtr - yA) / bandH)), peakA = 0.45;
                    double pos[5] = { 0, at / 2, at, at + (1 - at) / 2, 1 }, alp[5] = { 0, peakA * 0.3, peakA, peakA * 0.3, 0 };
                    for (int i = 0; i < 4; i++)
                    {
                        int y0 = R(yA + (float)(pos[i] * bandH)), y1 = R(yA + (float)(pos[i + 1] * bandH));
                        if (y1 <= y0) continue;
                        // The brush spans the piece; flipped tiling keeps GDI+'s wrapped edge pixel at the end colour.
                        G::LinearGradientBrush b(G::RectF((float)R(barX), y0 - 0.5f, (float)R(barW), y1 - y0 + 1.0f), C(rgb, alp[i]), C(rgb, alp[i + 1]), G::LinearGradientModeVertical);
                        b.SetWrapMode(G::WrapModeTileFlipXY);
                        _g->FillRectangle(&b, G::Rect(R(barX), y0, R(barW), y1 - y0));
                    }
                }
                // The radial glow: alpha glowA at the centre, .45 of it at 45% of the radius, 0 at the edge — the terminal's
                // own radial gradient (GDI+ path gradient), as NinjaTrader, MotiveWave and Quantower draw it; ATAS uses rings.
                double glowA = std::min(0.95, 0.40 + massRatio * 0.55 + 0.2);
                float ry = (float)std::max(3.0, 3 + massRatio * 3), rx = std::max(ry, barW * 0.6f), cx = fx + fieldW * 0.5f;
                G::SmoothingMode mode = _g->GetSmoothingMode();
                _g->SetSmoothingMode(G::SmoothingModeAntiAlias);
                {
                    G::GraphicsPath path;
                    path.AddEllipse(cx - rx, yCtr - ry, 2 * rx, 2 * ry);
                    G::PathGradientBrush pb(&path);
                    pb.SetCenterPoint(G::PointF(cx, yCtr));
                    // Positions run from the edge (0) to the centre (1): 45% of the radius from the centre is 0.55.
                    G::Color colors[3] = { C(rgb, 0), C(rgb, glowA * 0.45), C(rgb, glowA) };
                    G::REAL positions[3] = { 0.0f, 0.55f, 1.0f };
                    pb.SetInterpolationColors(colors, positions, 3);
                    _g->FillPath(&pb, &path);
                }
                _g->SetSmoothingMode(mode);
            }
            else
            {
                std::string mass = n.Mass >= 1e6 ? FN(n.Mass / 1e6, 1) + "M" : n.Mass >= 1e3 ? FN(n.Mass / 1e3, 0) + "K" : FN(n.Mass, 0);
                std::string role = n.Wall ? "wall" : "magnet";
                float massPx = (float)dn::round(10 + massRatio * 6), x = barX + barW + 5;
                G::Font* fm = Mono(massPx); G::Font* fr = Mono(10);
                float mw = TextW(mass, fm), rw = TextW(role, fr), plateH = std::max(16.0f, massPx + 5);
                Fill(x - 3, yCtr - plateH / 2, mw + rw + 11, plateH, Ink, 0.82);
                Text(mass, x, yCtr + 0.5f, false, White, 1, fm);
                Text(role, x + mw + 5, yCtr + 0.5f, false, rgb, 1, fr);
            }
        }
    }

    // LWChart.tsx cpBars / netBars with fromLeft = true: the main column, left of the chart, bars from its left edge.
    // Active bars = the chart's loaded walls; the others slate at 40%.
    void DrawGex(float x0, float w, float top, float bottom, const std::function<float(double)>& Y)
    {
        auto& profile = _v->Profile;
        std::vector<const ViewStrike*> shown;
        for (auto& d : profile) { float y = Y(d.Price); if (y >= top - 20 && y <= bottom + 20) shown.push_back(&d); }
        float bh = shown.size() > 50 ? 4.0f : shown.size() > 25 ? 7.0f : 11.0f;
        double mx = 0;
        if (View == ViewTab::TotalGex)
        {
            for (auto& d : profile) mx = std::max(mx, std::max(std::fabs(d.Call), std::fabs(d.Put)));
            if (mx <= 0) return;
            float half = std::max(2.0f, bh / 2);
            for (auto* d : shown)
            {
                float y = Y(d->Price);
                bool active = _v->isActive(d->Price); double aMul = active ? 1 : 0.4;
                auto bar = [&](double val, float t, const int colour[3])
                {
                    if (val == 0) return;
                    double share = std::fabs(val) / mx; float barW = (float)std::max(2.0, share * (w - 2));
                    const int* rgb = active ? colour : RgbSlate;
                    Fill(x0, t, barW, half, rgb, (0.4 + share * 0.45) * aMul);
                    Stroke(x0, t, barW, half, rgb, 0.8 * aMul);
                };
                bar(d->Call, y - half, RgbBear);
                bar(d->Put, y, RgbBull);
            }
            Badge(x0, w, "TOT GEX (C/P)", RgbBadgeText, true, top + GexBadgeTop); IdentLines(IdentText, x0 + w - 10, w - 14, top + GexBadgeTop + 26);
        }
        else
        {
            for (auto& d : profile) mx = std::max(mx, std::fabs(d.Call + d.Put));
            if (mx <= 0) return;
            for (auto* d : shown)
            {
                double net = d->Call + d->Put;
                if (net == 0) continue;
                float y = Y(d->Price);
                double share = std::fabs(net) / mx; float barW = (float)std::max(2.0, share * (w - 2));
                bool active = _v->isActive(d->Price);
                const int* rgb = active ? (net > 0 ? RgbBear : RgbBull) : RgbSlate;
                double aMul = active ? 1 : 0.4;
                Fill(x0, y - bh / 2, barW, bh, rgb, (0.4 + share * 0.45) * aMul);
                Stroke(x0, y - bh / 2, barW, bh, rgb, 0.8 * aMul);
            }
            Badge(x0, w, "NET GEX", RgbBadgeText, true, top + GexBadgeTop); IdentLines(IdentText, x0 + w - 10, w - 14, top + GexBadgeTop + 26);
        }
    }

    // LWChart.tsx drawAnalysisColumn.
    void DrawAnalysis(float x0, float w, float top0, float bottom0, const std::function<float(double)>& Yabs)
    {
        float H = bottom0 - top0;
        auto Y = [&](double p) { return Yabs(p) - top0; };          // column-relative, as the terminal's canvas
        float dash[] = { 4, 3 };
        float dots[] = { 1.5f, 3 };
        for (auto& it : _v->Items)
        {
            float ya = Y(it.Hi), yb = Y(it.Lo);
            float top = std::min(ya, yb), h = std::max(2.0f, std::fabs(yb - ya));
            if (top > H || top + h < 0) continue;
            bool range = it.Kind == "range" || it.Kind == "daily" || it.Kind == "pinch";
            const int* rgb = it.Kind == "range" ? RgbRange : it.Kind == "daily" ? RgbDaily : it.Kind == "pinch" ? RgbPinch
                : it.Kind == "reclaim" || it.Kind == "sector" ? RgbDaily : it.Kind == "down" ? RgbDown : RgbUp;
            float x = x0 + (range ? 3 + (it.Kind == "pinch" ? 0 : it.Kind == "range" ? 1 : 2) * (RangeLine + 3) : StagesX);
            float bw = range ? RangeLine : std::max(8.0f, w - StagesX - 2);
            const opti& b = it.BreakPct;
            int step = !b ? 1 : *b < 45 ? 0 : *b < 50 ? 1 : *b < 55 ? 2 : 3;
            bool amber = it.Kind == "sector" || it.Kind == "reclaim";
            static const double stagesA[4] = { 0.05, 0.08, 0.11, 0.14 }, stagesN[4] = { 0.18, 0.27, 0.36, 0.45 };
            double stageFill = (amber ? stagesA : stagesN)[step];
            Fill(x, top0 + top, bw, h, rgb, range ? 0.9 : stageFill);
            if (range) continue;
            Stroke(x, top0 + top, bw - 1, h - 1, rgb, amber ? 0.55 : 0.8, dash, 2);

            float room = bw - 8;
            bool up = it.Kind == "sector" ? it.Side.value_or("") != "down" : it.Kind != "down";
            float bottom = top + h, right = x + bw - 4;
            std::string targetNum = Fmt(up ? it.To : it.From), targetTxt = "Target " + targetNum;
            auto holdAt = [&](const opti& pct, const std::string& arrow, bool level) -> std::vector<std::string>
            {
                if (!level) return { "" };
                if (pct) return { "If Hold " + arrow + "  H " + std::to_string(100 - *pct) + "%", "If Hold " + arrow, "" };
                return { "If Hold " + arrow, "" };
            };
            std::string upA = u8"↑", downA = u8"↓";
            std::string brkBare = "If Break " + (up ? upA : downA), brk = it.BreakPct ? brkBare + "  B " + std::to_string(*it.BreakPct) + "%" : brkBare;
            float seenTop = std::max(top, top < 20 ? 20.0f : 0.0f), seenBot = std::min(bottom, H), seen = seenBot - seenTop;
            float leaveY = up ? seenBot - 6.5f : seenTop + 7.5f;
            float targetY = up ? seenTop + 7.5f : seenBot - 6.5f;
            auto row = [&](float yy, const std::vector<std::string>& left, const std::vector<std::string>& rights)
            {
                for (auto& r : rights) for (auto& l : left)
                {
                    if (TextW(l) + TextW(r) + (!l.empty() && !r.empty() ? 8 : 0) > room) continue;
                    Text(l, x + 4, top0 + yy, false, White);
                    Text(r, right, top0 + yy, true, White);
                    return;
                }
                Text(rights.back(), right, top0 + yy, true, White);
            };
            if (it.Side && *it.Side == "mid")
            {
                if (seen >= 26)
                {
                    row(seenTop + 7.5f, { Fmt(it.To) }, holdAt(it.BreakPct, downA, _v->isLevel(it.To)));
                    row(seenBot - 6.5f, { Fmt(it.From) }, holdAt(it.BreakPctLo, upA, _v->isLevel(it.From)));
                }
                else if (seen >= 11) Text(Fmt(it.From) + u8"  –  " + Fmt(it.To), x + 4, top0 + (seenTop + seenBot) / 2 + 0.5f, false, White);
            }
            else if (seen >= 26)
            {
                bool arrowed = std::fabs(targetY - leaveY) >= 24;
                if (arrowed)
                {
                    std::string plain = it.BreakPct ? "If Break  B " + std::to_string(*it.BreakPct) + "%" : "If Break";
                    row(leaveY, { plain, "If Break" }, { "" });
                    float ax = (float)dn::round(x + 4 + TextW("If Break") / 2), dir = up ? -1.0f : 1.0f, y0 = leaveY + dir * 8, y1 = targetY - dir * 8;
                    Line(ax, top0 + y0, ax, top0 + y1 - dir * 4, White, 0.85, 1, dots, 2);
                    G::SmoothingMode mode = _g->GetSmoothingMode();
                    _g->SetSmoothingMode(G::SmoothingModeAntiAlias);
                    G::SolidBrush br(C(White, 0.85));
                    G::Point tri[3] = { G::Point(R(ax), R(top0 + y1)), G::Point(R(ax - 3.5f), R(top0 + y1 - dir * 5)), G::Point(R(ax + 3.5f), R(top0 + y1 - dir * 5)) };
                    _g->FillPolygon(&br, tri, 3);
                    _g->SetSmoothingMode(mode);
                }
                else row(leaveY, { brk, brkBare }, { "" });
                row(targetY, { targetTxt, targetNum }, holdAt(it.BreakPctFar, up ? downA : upA, _v->isLevel(up ? it.To : it.From)));
            }
            else if (seen >= 11)
            {
                std::string arrow = u8"  →  ";
                std::string one = brk + arrow + targetNum, bare = brkBare + arrow + targetNum;
                Text(TextW(one) <= room ? one : TextW(bare) <= room ? bare : targetNum, x + 4, top0 + (seenTop + seenBot) / 2 + 0.5f, false, White);
            }
        }
        Badge(x0, w, "ANALYSIS", RgbBadgeText, false, top0 + AnalysisBadgeTop);
    }
};

} // namespace tlade_paint
