// TLADe — C++ copy of MiniJson (tools/indicatorV3/calc/TLADeLevels.cs). See tlade_json.h.
#include "tlade_json.h"

#include <charconv>
#include <cstring>

namespace tlade {

void JVal::free()
{
    switch (t)
    {
        case Str: delete s; break;
        case Arr: delete a; break;
        case Obj: delete o; break;
        default: break;
    }
    t = Null; n = 0;
}

const JVal* JVal::get(const std::string& k) const
{
    if (t != Obj) return nullptr;
    for (auto& kv : *o) if (kv.first == k) return &kv.second;
    return nullptr;
}

const JVal& JVal::at(const std::string& k) const
{
    const JVal* v = get(k);
    if (!v) throw std::out_of_range("The given key '" + k + "' was not present in the dictionary.");
    return *v;
}

namespace MiniJson {

std::optional<double> num(const JVal* o, const std::string& k)
{
    if (!o) return std::nullopt;
    const JVal* v = o->get(k);
    if (v && v->isNum()) return v->n;
    return std::nullopt;
}

namespace {

struct P
{
    const std::string& s;
    size_t i = 0;
    explicit P(const std::string& src) : s(src) { }

    char at(size_t k) const { if (k >= s.size()) throw std::out_of_range("Index was outside the bounds of the array."); return s[k]; }

    // char.IsWhiteSpace on the bytes of UTF-8 text: the ASCII white space (a JSON file has no other outside its strings).
    static bool isWs(char c) { return c == ' ' || (c >= '\t' && c <= '\r'); }
    void ws() { while (i < s.size() && isWs(s[i])) i++; }

    // string.CompareOrdinal(s, i, word, 0, word.Length) == 0
    bool word(const char* w) const { size_t n = std::strlen(w); return i + n <= s.size() && s.compare(i, n, w) == 0; }

    static void utf8(std::string& o, uint32_t cp)
    {
        if (cp < 0x80) o += (char)cp;
        else if (cp < 0x800) { o += (char)(0xC0 | (cp >> 6)); o += (char)(0x80 | (cp & 0x3F)); }
        else if (cp < 0x10000) { o += (char)(0xE0 | (cp >> 12)); o += (char)(0x80 | ((cp >> 6) & 0x3F)); o += (char)(0x80 | (cp & 0x3F)); }
        else { o += (char)(0xF0 | (cp >> 18)); o += (char)(0x80 | ((cp >> 12) & 0x3F)); o += (char)(0x80 | ((cp >> 6) & 0x3F)); o += (char)(0x80 | (cp & 0x3F)); }
    }

    static int hex4(const std::string& h)
    {
        int v = 0;
        for (char c : h)
        {
            v <<= 4;
            if (c >= '0' && c <= '9') v |= c - '0';
            else if (c >= 'a' && c <= 'f') v |= c - 'a' + 10;
            else if (c >= 'A' && c <= 'F') v |= c - 'A' + 10;
            else throw std::invalid_argument("Could not find any recognizable digits.");
        }
        return v;
    }

    std::string str()
    {
        std::string sb; i++;   // opening quote
        uint32_t pendingHigh = 0;
        auto flush = [&]() { if (pendingHigh) { utf8(sb, pendingHigh); pendingHigh = 0; } };
        while (at(i) != '"')
        {
            if (s[i] == '\\')
            {
                i++;
                char e = at(i);
                if (e == 'u')
                {
                    if (i + 5 > s.size()) throw std::out_of_range("Index and length must refer to a location within the string.");
                    uint32_t u = (uint32_t)hex4(s.substr(i + 1, 4)); i += 4;
                    if (u >= 0xDC00 && u <= 0xDFFF && pendingHigh) { utf8(sb, 0x10000 + ((pendingHigh - 0xD800) << 10) + (u - 0xDC00)); pendingHigh = 0; }
                    else { flush(); if (u >= 0xD800 && u <= 0xDBFF) pendingHigh = u; else utf8(sb, u); }
                }
                else { flush(); sb += e == 'n' ? '\n' : e == 't' ? '\t' : e == 'r' ? '\r' : e == 'b' ? '\b' : e == 'f' ? '\f' : e; }
            }
            else { flush(); sb += s[i]; }
            i++;
        }
        flush();
        i++;
        return sb;
    }

    // double.Parse(t, NumberStyles.Float, CultureInfo.InvariantCulture) for the characters scanned (+-0123456789.eE):
    // correctly rounded, as from_chars is.
    static double parseDouble(const std::string& t)
    {
        if (t.empty()) throw std::invalid_argument("The input string '' was not in a correct format.");
        const char* b = t.data(); const char* e = b + t.size();
        bool neg = false;
        if (*b == '+' || *b == '-') { neg = *b == '-'; b++; }
        if (b < e && (*b == '+' || *b == '-')) throw std::invalid_argument("The input string '" + t + "' was not in a correct format.");
        double v = 0;
        auto r = std::from_chars(b, e, v, std::chars_format::general);
        if (r.ec == std::errc::result_out_of_range)
        {
            // .NET: overflow to infinity, underflow to zero
            std::string m(b, e);
            v = std::strtod(m.c_str(), nullptr);
        }
        else if (r.ec != std::errc() || r.ptr != e) throw std::invalid_argument("The input string '" + t + "' was not in a correct format.");
        return neg ? -v : v;
    }

    JVal value()
    {
        ws();
        char c = at(i);
        if (c == '{')
        {
            JVal o = JVal::obj(); i++; ws();
            if (at(i) == '}') { i++; return o; }
            while (true)
            {
                ws(); std::string k = str(); ws(); i++;   // ':'
                JVal v = value();
                bool found = false;
                for (auto& kv : *o.o) if (kv.first == k) { kv.second = std::move(v); found = true; break; }
                if (!found) o.o->emplace_back(std::move(k), std::move(v));
                ws();
                if (at(i++) == '}') return o;
            }
        }
        if (c == '[')
        {
            JVal a = JVal::arr(); i++; ws();
            if (at(i) == ']') { i++; return a; }
            while (true)
            {
                a.a->push_back(value()); ws();
                if (at(i++) == ']') return a;
            }
        }
        if (c == '"') return JVal::str(str());
        if (word("true")) { i += 4; return JVal::boolean(true); }
        if (word("false")) { i += 5; return JVal::boolean(false); }
        if (word("null")) { i += 4; return JVal(); }
        size_t st = i;
        while (i < s.size() && std::strchr("+-0123456789.eE", s[i]) && s[i] != 0) i++;
        return JVal(parseDouble(s.substr(st, i - st)));
    }
};

} // namespace

JVal parse(const std::string& s)
{
    // File.ReadAllText drops a UTF-8 byte-order mark.
    if (s.size() >= 3 && (unsigned char)s[0] == 0xEF && (unsigned char)s[1] == 0xBB && (unsigned char)s[2] == 0xBF)
    {
        std::string t = s.substr(3);
        P p(t); return p.value();
    }
    P p(s); return p.value();
}

} // namespace MiniJson
} // namespace tlade
