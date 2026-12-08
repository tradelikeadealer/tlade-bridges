// TLADe — the .NET semantics the C# calc library relies on, written once for its C++ copy (Sierra Chart, ACSIL).
//
// Not a port of a terminal file: the C# files (tools/indicatorV3/calc/*.cs) read these behaviours from the .NET runtime
// (net10.0, where their golden harnesses run), and the C++ copy must reproduce them exactly. The model is the Java copy's
// DotNet.java (tools/indicatorV3/mw/calc/tlade/calc), already checked 0-diff against the C#:
//   - double.CompareTo / double.Equals / Dictionary<double,..> keys (-0.0 == 0.0, NaN == NaN, NaN sorts first);
//   - Math.Round (banker's rounding, MidpointRounding.ToEven) and MidpointRounding.AwayFromZero;
//   - List<T>.Sort(Comparison<T>): the runtime's introspective sort, which is NOT stable (ArraySortHelper<T>);
//   - LINQ OrderBy / OrderByDescending: stable;
//   - DateTime arithmetic on the proleptic Gregorian calendar, UTC (no time-zone data anywhere);
//   - double.ToString() (shortest round-trip, invariant) and ToString("0.00").
// Plain C++17, no platform headers: used by the Sierra study and by the console harnesses alike.
#pragma once

#include <cmath>
#include <cstdint>
#include <cstring>
#include <algorithm>
#include <stdexcept>
#include <string>
#include <vector>

namespace tlade { namespace dn {

// ── double comparison and equality as .NET ──────────────────────────────────────────────────────────────
/// double.CompareTo: -0.0 equals 0.0, NaN is less than every number and equal to NaN.
inline int compare(double a, double b)
{
    if (a < b) return -1;
    if (a > b) return 1;
    if (a == b) return 0;
    if (std::isnan(a)) return std::isnan(b) ? 0 : -1;
    return 1;
}

/// double.Equals (EqualityComparer<double>.Default): == plus NaN equal to NaN.
inline bool equal(double a, double b) { return a == b || (std::isnan(a) && std::isnan(b)); }

/// A double as a hash key with .NET's equality: -0.0 folded into 0.0, every NaN one key.
inline uint64_t key(double x)
{
    if (x == 0.0) x = 0.0;
    if (std::isnan(x)) return 0x7FF8000000000000ULL;
    uint64_t u; std::memcpy(&u, &x, 8); return u;
}

/// List<double>.Contains.
inline bool contains(const std::vector<double>& list, double v) { for (double d : list) if (equal(d, v)) return true; return false; }

/// List<double>.IndexOf.
inline int indexOf(const std::vector<double>& list, double v) { for (size_t i = 0; i < list.size(); i++) if (equal(list[i], v)) return (int)i; return -1; }

// ── rounding ────────────────────────────────────────────────────────────────────────────────────────────
/// Math.Round(x): to the nearest integer, ties to even (the FPU's default rounding mode).
inline double round(double x) { return std::nearbyint(x); }

/// Math.Round(x, digits): .NET scales by 10^digits, rounds to even, scales back (when |x| < 1e16).
inline double round(double x, int digits)
{
    static const double p10[] = { 1, 10, 100, 1000, 10000, 100000, 1e6, 1e7, 1e8, 1e9, 1e10, 1e11, 1e12, 1e13, 1e14, 1e15 };
    if (std::fabs(x) < 1e16)
    {
        double power10 = p10[digits];
        x *= power10;
        x = std::nearbyint(x);
        x /= power10;
    }
    return x;
}

/// Math.Round(x, MidpointRounding.AwayFromZero).
inline double roundAwayFromZero(double x)
{
    if (std::isnan(x) || std::isinf(x)) return x;
    double f = std::floor(x), diff = x - f;     // exact for every double
    if (diff > 0.5) return f + 1;
    if (diff < 0.5) return f;
    return x > 0 ? f + 1 : f;
}

// ── sorting ─────────────────────────────────────────────────────────────────────────────────────────────
/// LINQ OrderBy(key) on a double key: stable, .NET's double ordering.
template <class T, class F> std::vector<T> orderBy(std::vector<T> o, F key)
{
    std::stable_sort(o.begin(), o.end(), [&](const T& a, const T& b) { return compare(key(a), key(b)) < 0; });
    return o;
}

/// LINQ OrderByDescending(key) on a double key: stable (equal keys keep their order).
template <class T, class F> std::vector<T> orderByDescending(std::vector<T> o, F key)
{
    std::stable_sort(o.begin(), o.end(), [&](const T& a, const T& b) { return compare(key(b), key(a)) < 0; });
    return o;
}

/// LINQ OrderBy / OrderByDescending on a long key: stable.
template <class T, class F> std::vector<T> orderByLong(std::vector<T> o, F key, bool descending)
{
    if (descending) std::stable_sort(o.begin(), o.end(), [&](const T& a, const T& b) { return key(b) < key(a); });
    else std::stable_sort(o.begin(), o.end(), [&](const T& a, const T& b) { return key(a) < key(b); });
    return o;
}

namespace detail {
    inline int log2i(int v) { int r = 0; while (v >>= 1) r++; return r; }

    template <class T, class C> void swapIfGreater(std::vector<T>& k, C& cmp, int i, int j) { if (cmp(k[i], k[j]) > 0) std::swap(k[i], k[j]); }

    template <class T, class C> void insertionSort(std::vector<T>& k, int lo, int length, C& cmp)
    {
        for (int i = 0; i < length - 1; i++)
        {
            T t = k[lo + i + 1];
            int j = i;
            while (j >= 0 && cmp(t, k[lo + j]) < 0) { k[lo + j + 1] = k[lo + j]; j--; }
            k[lo + j + 1] = t;
        }
    }

    template <class T, class C> void downHeap(std::vector<T>& k, int lo, int i, int n, C& cmp)
    {
        T d = k[lo + i - 1];
        while (i <= n / 2)
        {
            int child = 2 * i;
            if (child < n && cmp(k[lo + child - 1], k[lo + child]) < 0) child++;
            if (!(cmp(d, k[lo + child - 1]) < 0)) break;
            k[lo + i - 1] = k[lo + child - 1];
            i = child;
        }
        k[lo + i - 1] = d;
    }

    template <class T, class C> void heapSort(std::vector<T>& k, int lo, int n, C& cmp)
    {
        for (int i = n >> 1; i >= 1; i--) downHeap(k, lo, i, n, cmp);
        for (int i = n; i > 1; i--) { std::swap(k[lo], k[lo + i - 1]); downHeap(k, lo, 1, i - 1, cmp); }
    }

    template <class T, class C> int pickPivotAndPartition(std::vector<T>& k, int lo, int length, C& cmp)
    {
        int hi = length - 1;
        int middle = hi >> 1;
        swapIfGreater(k, cmp, lo, lo + middle);
        swapIfGreater(k, cmp, lo, lo + hi);
        swapIfGreater(k, cmp, lo + middle, lo + hi);
        T pivot = k[lo + middle];
        std::swap(k[lo + middle], k[lo + hi - 1]);
        int left = 0, right = hi - 1;
        while (left < right)
        {
            while (cmp(k[lo + ++left], pivot) < 0) { }
            while (cmp(pivot, k[lo + --right]) < 0) { }
            if (left >= right) break;
            std::swap(k[lo + left], k[lo + right]);
        }
        if (left != hi - 1) std::swap(k[lo + left], k[lo + hi - 1]);
        return left;
    }

    template <class T, class C> void introSort(std::vector<T>& k, int lo, int length, int depthLimit, C& cmp)
    {
        int partitionSize = length;
        while (partitionSize > 1)
        {
            if (partitionSize <= 16)
            {
                if (partitionSize == 2) { swapIfGreater(k, cmp, lo, lo + 1); return; }
                if (partitionSize == 3)
                {
                    swapIfGreater(k, cmp, lo, lo + 1);
                    swapIfGreater(k, cmp, lo, lo + 2);
                    swapIfGreater(k, cmp, lo + 1, lo + 2);
                    return;
                }
                insertionSort(k, lo, partitionSize, cmp);
                return;
            }
            if (depthLimit == 0) { heapSort(k, lo, partitionSize, cmp); return; }
            depthLimit--;
            int p = pickPivotAndPartition(k, lo, partitionSize, cmp);
            introSort(k, lo + p + 1, partitionSize - (p + 1), depthLimit, cmp);
            partitionSize = p;
        }
    }
}

/// List<T>.Sort(Comparison<T>) exactly as the .NET runtime does it (ArraySortHelper<T>.IntrospectiveSort): insertion sort
/// up to 16 elements, median-of-three quicksort, heapsort past the depth limit. Not stable. cmp returns <0, 0, >0.
template <class T, class C> void listSort(std::vector<T>& list, C cmp)
{
    int n = (int)list.size();
    if (n > 1) detail::introSort(list, 0, n, 2 * (detail::log2i(n) + 1), cmp);
}

// ── DateTime, UTC, proleptic Gregorian: pure arithmetic ─────────────────────────────────────────────────
const int64_t DAY_MS = 86400000LL;

inline int64_t floorDiv(int64_t a, int64_t b) { int64_t q = a / b; if ((a % b != 0) && ((a < 0) != (b < 0))) q--; return q; }
inline int64_t floorMod(int64_t a, int64_t b) { return a - floorDiv(a, b) * b; }

/// Days since 1970-01-01 of a civil date (month 1-12).
inline int64_t daysFromCivil(int y, int m, int d)
{
    y -= m <= 2 ? 1 : 0;
    int64_t era = floorDiv(y, 400);
    int64_t yoe = y - era * 400;
    int64_t doy = (153LL * (m + (m > 2 ? -3 : 9)) + 2) / 5 + d - 1;
    int64_t doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
    return era * 146097 + doe - 719468;
}

struct Civil { int y, m, d; };

/// { year, month 1-12, day } of a day count since 1970-01-01.
inline Civil civilFromDays(int64_t z)
{
    z += 719468;
    int64_t era = floorDiv(z, 146097);
    int64_t doe = z - era * 146097;
    int64_t yoe = (doe - doe / 1460 + doe / 36524 - doe / 146096) / 365;
    int64_t y = yoe + era * 400;
    int64_t doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    int64_t mp = (5 * doy + 2) / 153;
    int64_t d = doy - (153 * mp + 2) / 5 + 1;
    int64_t m = mp < 10 ? mp + 3 : mp - 9;
    return Civil{ (int)(y + (m <= 2 ? 1 : 0)), (int)m, (int)d };
}

inline bool isLeap(int y) { return (y % 4 == 0 && y % 100 != 0) || y % 400 == 0; }

inline int daysInMonth(int y, int m)
{
    switch (m) { case 2: return isLeap(y) ? 29 : 28; case 4: case 6: case 9: case 11: return 30; default: return 31; }
}

/// new DateTime(y, m, d, h, 0, 0, DateTimeKind.Utc) - Epoch, in ms; throws as the constructor on an invalid date.
inline int64_t utcMs(int y, int m, int d, int h)
{
    if (y < 1 || y > 9999 || m < 1 || m > 12 || d < 1 || d > daysInMonth(y, m) || h < 0 || h > 23)
        throw std::invalid_argument("Year, Month, and Day parameters describe an un-representable DateTime.");
    return daysFromCivil(y, m, d) * DAY_MS + h * 3600000LL;
}

/// DateTime.DayOfWeek of a day count since 1970-01-01: Sunday = 0.
inline int dayOfWeek(int64_t days) { return (int)floorMod(days + 4, 7); }

/// DateTime.ToString("yyyy-MM-dd").
inline std::string formatDate(int y, int m, int d)
{
    char c[10];
    c[0] = (char)('0' + (y / 1000) % 10); c[1] = (char)('0' + (y / 100) % 10); c[2] = (char)('0' + (y / 10) % 10); c[3] = (char)('0' + y % 10);
    c[4] = '-'; c[5] = (char)('0' + m / 10); c[6] = (char)('0' + m % 10);
    c[7] = '-'; c[8] = (char)('0' + d / 10); c[9] = (char)('0' + d % 10);
    return std::string(c, 10);
}

inline std::string formatDays(int64_t days) { Civil c = civilFromDays(days); return formatDate(c.y, c.m, c.d); }

/// DateTime.ParseExact(s, "yyyy-MM-dd", ...) as a day count since 1970-01-01; throws on any other shape.
inline int64_t parseDate(const std::string& s)
{
    auto bad = [&]() { return std::invalid_argument("String '" + s + "' was not recognized as a valid DateTime."); };
    if (s.size() != 10 || s[4] != '-' || s[7] != '-') throw bad();
    for (int i = 0; i < 10; i++) if (i != 4 && i != 7 && (s[i] < '0' || s[i] > '9')) throw bad();
    int y = std::stoi(s.substr(0, 4)), m = std::stoi(s.substr(5, 2)), d = std::stoi(s.substr(8, 2));
    if (y < 1 || m < 1 || m > 12 || d < 1 || d > daysInMonth(y, m)) throw bad();
    return daysFromCivil(y, m, d);
}

// ── number formatting ───────────────────────────────────────────────────────────────────────────────────
/// double.ToString() with the invariant culture (or another decimal separator): the shortest round-trip digits, "E+XX"
/// past 17 integer digits or below 1e-4 (net10.0, as DotNet.java measured).
std::string doubleToString(double d, char decimalSeparator = '.');

/// double.ToString("0.00", CultureInfo.InvariantCulture): 15 significant digits, then two decimals half away from zero.
std::string format00(double v);

/// string.ToUpperInvariant on the ASCII letters (the labels the calc reads are ASCII; other bytes are kept).
inline std::string upper(const std::string& s)
{
    std::string o = s;
    for (auto& c : o) if (c >= 'a' && c <= 'z') c = (char)(c - 'a' + 'A');
    return o;
}

inline bool contains(const std::string& s, const char* sub) { return s.find(sub) != std::string::npos; }
inline bool startsWith(const std::string& s, const char* p) { size_t n = std::strlen(p); return s.size() >= n && s.compare(0, n, p) == 0; }
inline bool endsWith(const std::string& s, const char* p) { size_t n = std::strlen(p); return s.size() >= n && s.compare(s.size() - n, n, p) == 0; }

}} // namespace tlade::dn
