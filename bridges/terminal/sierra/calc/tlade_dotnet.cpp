// TLADe — the .NET number formatting the C# calc and its harnesses rely on. See tlade_dotnet.h.
#include "tlade_dotnet.h"

#include <charconv>
#include <cstdio>
#include <cstdlib>

namespace tlade { namespace dn {

// The shortest round-trip digits of |d| (no leading/trailing zeros) and the position of the decimal point after
// `scale` digits: |d| = 0.digits * 10^scale.
static void shortest(double a, std::string& digits, int& scale)
{
    char buf[64];
    auto r = std::to_chars(buf, buf + sizeof buf, a, std::chars_format::scientific);   // d.ddddde+XX, shortest round-trip
    std::string t(buf, r.ptr);
    size_t e = t.find('e');
    std::string mant = t.substr(0, e);
    int exp = std::atoi(t.c_str() + e + 1);
    digits.clear();
    for (char c : mant) if (c != '.') digits += c;
    while (digits.size() > 1 && digits.back() == '0') digits.pop_back();
    scale = exp + 1;
}

std::string doubleToString(double d, char decimalSeparator)
{
    if (std::isnan(d)) return "NaN";
    if (std::isinf(d)) return d > 0 ? "Infinity" : "-Infinity";
    if (d == 0) return std::signbit(d) ? "-0" : "0";
    std::string digits; int scale;
    shortest(std::fabs(d), digits, scale);
    std::string sb;
    if (d < 0) sb += '-';
    int nMax = std::max((int)digits.size(), 17);    // net10.0: 1E+16 prints in full, 1E+17 does not (DotNet.java)
    if (scale > nMax || scale < -3)
    {
        sb += digits[0];
        if (digits.size() > 1) { sb += decimalSeparator; sb.append(digits, 1, std::string::npos); }
        int e = scale - 1;
        sb += 'E'; sb += e < 0 ? '-' : '+';
        std::string es = std::to_string(std::abs(e));
        if (es.size() < 2) sb += '0';
        sb += es;
    }
    else if (scale <= 0)
    {
        sb += '0'; sb += decimalSeparator;
        for (int i = 0; i < -scale; i++) sb += '0';
        sb += digits;
    }
    else if (scale >= (int)digits.size())
    {
        sb += digits;
        for (int i = (int)digits.size(); i < scale; i++) sb += '0';
    }
    else { sb.append(digits, 0, scale); sb += decimalSeparator; sb.append(digits, scale, std::string::npos); }
    return sb;
}

// Round a digit string (no point) half up at `keep` digits; returns true when it carried into a new leading digit.
static bool roundHalfUp(std::string& digits, size_t keep)
{
    if (digits.size() <= keep) return false;
    bool up = digits[keep] >= '5';
    digits.resize(keep);
    if (!up) return false;
    for (size_t i = keep; i-- > 0;)
    {
        if (digits[i] == '9') { digits[i] = '0'; continue; }
        digits[i]++;
        return false;
    }
    digits.insert(digits.begin(), '1');
    return true;
}

std::string format00(double v)
{
    if (std::isnan(v)) return "NaN";
    if (std::isinf(v)) return v > 0 ? "Infinity" : "-Infinity";
    bool neg = std::signbit(v);
    double a = std::fabs(v);
    std::string intPart, frac;
    if (a == 0) { intPart = "0"; frac = "00"; }
    else
    {
        // The exact decimal expansion (to 40 significant digits: far past any tie that matters), then 15 significant
        // digits half up, then two decimals half up — the steps .NET takes for "0.00".
        char buf[128];
        std::snprintf(buf, sizeof buf, "%.40e", a);
        std::string t(buf);
        size_t e = t.find('e');
        int exp = std::atoi(t.c_str() + e + 1);
        std::string digits;
        for (size_t i = 0; i < e; i++) if (t[i] != '.') digits += t[i];
        if (roundHalfUp(digits, 15)) exp++;
        // digits d0 d1 ... with the point after exp + 1 digits
        int pointAt = exp + 1;
        std::string all;   // digits with the point at `pointAt`, padded
        if (pointAt <= 0) { all = std::string(-pointAt + 1, '0') + digits; pointAt = 1; }
        else all = digits;
        while ((int)all.size() < pointAt + 3) all += '0';
        std::string keep = all.substr(0, pointAt + 2);
        bool carry = all[pointAt + 2] >= '5';
        if (carry)
        {
            int i = (int)keep.size() - 1;
            while (i >= 0 && keep[i] == '9') { keep[i] = '0'; i--; }
            if (i >= 0) keep[i]++; else { keep.insert(keep.begin(), '1'); pointAt++; }
        }
        intPart = keep.substr(0, pointAt);
        frac = keep.substr(pointAt, 2);
        size_t nz = intPart.find_first_not_of('0');
        intPart = nz == std::string::npos ? "0" : intPart.substr(nz);
    }
    std::string s = intPart + "." + frac;
    return neg ? "-" + s : s;
}

}} // namespace tlade::dn
